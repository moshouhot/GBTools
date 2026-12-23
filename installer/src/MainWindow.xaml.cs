using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace GBToolsInstaller
{
    /// <summary>Chinese installer window. Every registry read/write goes through <see cref="InstallerService"/>.</summary>
    internal partial class MainWindow : Window
    {
        private const string Caption = "GBTools 安装器";
        private const string RestartHint = "操作已完成，请重启对应 AutoCAD 实例以生效。";
        private readonly InstallerService _service;
        private readonly ObservableCollection<InstanceRowViewModel> _rows = new ObservableCollection<InstanceRowViewModel>();
        private bool _busy;

        public MainWindow(InstallerService service)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            InitializeComponent();
            bool demo = service.DemoDir != null;
            SubtitleText.Text = "安装器版本 " + ManagedPayload.InstallerVersion + " · " + (demo ? "隔离演示模式" : "当前目录外置 DLL 模式");
            BaseDirText.Text = "插件目录：" + service.BaseDir + (demo ? "    演示目录：" + service.DemoDir : "");
            InstanceGrid.ItemsSource = _rows;
            RefreshInstances();
        }

        internal IReadOnlyList<InstanceRowViewModel> Rows => _rows;
        internal bool RecoveryRequired { get; private set; }

        /// <summary>Re-reads payloads, instances, receipts and pending.json. All rows start unchecked.</summary>
        internal void RefreshInstances()
        {
            string selectedId = (InstanceGrid.SelectedItem as InstanceRowViewModel)?.Id;
            _rows.Clear();
            MessageText.Text = "";
            try
            {
                List<PayloadInfo> payloads = _service.GetInfo();
                foreach (CadInstance i in _service.DiscoverInstances())
                    _rows.Add(new InstanceRowViewModel(i, payloads.FirstOrDefault(p => string.Equals(p.TargetId, i.TargetId, StringComparison.OrdinalIgnoreCase))));
                if (_rows.Count == 0)
                    MessageText.Text = _service.DemoDir != null ? "演示目录中没有实例（请先运行 --demo-dir <目录> demo-init）。" : "未发现 AutoCAD 2015–2026 实例。";
            }
            catch (Exception ex) { MessageText.Text = "读取实例失败：" + ex.Message; }
            try { RecoveryRequired = _service.State.PendingExists; } catch (Exception) { RecoveryRequired = true; }
            InstanceGrid.SelectedItem = _rows.FirstOrDefault(r => r.Id == selectedId) ?? _rows.FirstOrDefault();
            RecoveryBanner.Visibility = RecoveryRequired ? Visibility.Visible : Visibility.Collapsed;
            RefreshPackStatus();
            UpdateButtons();
        }

        private void RefreshPackStatus()
        {
            const string scope = "适用于当前用户所有受管实例";
            PackStatusText.ToolTip = null;
            try
            {
                PackBindingRecord b = _service.GetPackBinding();
                PackStatusText.Text = b == null ? scope : "当前绑定：" + b.PackName + "（" + b.PackId + " " + b.Version + "），" + scope;
                PackStatusText.ToolTip = b?.BoundSourceRoot;
            }
            catch (Exception ex) { PackStatusText.Text = "读取院标包绑定失败：" + ex.Message; }
        }

        private void UpdateButtons()
        {
            RefreshButton.IsEnabled = InstanceGrid.IsEnabled = !_busy;
            InstallButton.IsEnabled = UninstallButton.IsEnabled = !_busy && !RecoveryRequired;
            RecoverButton.IsEnabled = BannerRecoverButton.IsEnabled = !_busy && RecoveryRequired;
            PackPathBox.IsEnabled = PackFolderButton.IsEnabled = PackFileButton.IsEnabled = ClearPackButton.IsEnabled = !_busy;
        }

        private void OnPickPackFolderClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "选择院标包发布目录", ShowNewFolderButton = false })
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) PackPathBox.Text = dialog.SelectedPath;
        }

        private void OnPickPackFileClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "GBTools 院标包 (*.gbtpack)|*.gbtpack", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true) PackPathBox.Text = dialog.FileName;
        }

        private void OnClearPackClick(object sender, RoutedEventArgs e) { if (!_busy) PackPathBox.Clear(); }

        private static string PackText(PackPlanSummary pack) => pack == null ? "" :
            "\n\n院标包：" + pack.PackName + "（" + pack.PackId + " " + pack.Version + "）\n来源：" + pack.InputPath + "\n" + pack.UserScopeNote;

        private void OnRefreshClick(object sender, RoutedEventArgs e) { if (!_busy) RefreshInstances(); }

        private async void OnInstallClick(object sender, RoutedEventArgs e)
        {
            List<string> ids = SelectedIds();
            if (ids == null) return;
            string packPath = PackPathBox.Text?.Trim();
            if (string.IsNullOrEmpty(packPath)) packPath = null;
            OperationPlan plan = _service.PlanInstall(ids, false, packPath);
            bool replace = false;
            if (!plan.Ok)
            {
                if (plan.Pack != null && !plan.Pack.Allowed) { ShowErrors("无法安装，未做任何修改。", plan.Error, plan.Targets); return; }
                // Only unreceipted "conflict" may be replaced. Drift (receipted, externally modified) or any other refusal:
                // show the service's refusal directly — no replace prompt, no backup promise.
                List<PlanTarget> needReplace = plan.Targets.Where(t => !t.Allowed && t.Status == "conflict").ToList();
                if (needReplace.Count == 0 || plan.Targets.Any(t => !t.Allowed && !needReplace.Contains(t)))
                { ShowErrors("无法安装，未做任何修改。", plan.Error, plan.Targets); return; }
                var sb = new StringBuilder("以下实例的 Applications\\GBTools 注册项不是由本安装器写入：\n");
                foreach (PlanTarget t in needReplace)
                    sb.Append("\n• ").Append(t.InstanceId)
                      .Append("\n    当前 LOADER：").Append(_rows.FirstOrDefault(r => r.Id == t.InstanceId)?.RegisteredLoaderText ?? "（未知）")
                      .Append("\n    新的 DLL：").Append(t.Loader ?? "（缺失）");
                sb.Append("\n\n选择“是”将备份原注册项并替换为 GBTools；卸载时会完整恢复原注册项。\n是否确认替换？");
                if (!Confirm(sb.ToString(), MessageBoxImage.Warning)) return;
                replace = true;
                plan = _service.PlanInstall(ids, true, packPath);
                if (!plan.Ok) { ShowErrors("无法安装，未做任何修改。", plan.Error, plan.Targets); return; }
                // With only conflicting targets the first plan never inspects the pack, so it is confirmed here.
                if (plan.Pack != null && !Confirm("同时将绑定以下院标包：" + PackText(plan.Pack) + "\n\n是否继续？", MessageBoxImage.Question)) return;
            }
            else if (!Confirm("将为以下实例安装或更新 GBTools：\n\n" + Lines(plan.Targets, t => t.InstanceId + "  →  " + t.Loader)
                              + PackText(plan.Pack) + "\n\n是否继续？", MessageBoxImage.Question))
                return;
            Report(await RunBusy("正在安装…", () => _service.ApplyInstall(ids, replace, packPath)));
        }

        private async void OnUninstallClick(object sender, RoutedEventArgs e)
        {
            List<string> ids = SelectedIds();
            if (ids == null) return;
            OperationPlan plan = _service.PlanUninstall(ids);
            if (!plan.Ok) { ShowErrors("无法卸载，未做任何修改。", plan.Error, plan.Targets); return; }
            if (!Confirm("将从以下实例移除 GBTools 注册项，并恢复安装前的原始注册项：\n\n" + Lines(plan.Targets, t => t.InstanceId)
                         + "\n\n插件 DLL 和 %AppData%\\GBTools 不会被删除。是否继续？", MessageBoxImage.Question))
                return;
            Report(await RunBusy("正在卸载…", () => _service.ApplyUninstall(ids)));
        }

        private async void OnRecoverClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            OperationPlan plan = _service.PlanRecover();
            if (!plan.Ok) { ShowErrors("无法自动恢复，未做任何修改。", plan.Error, plan.Targets); return; }
            if (!plan.RecoveryRequired) { MessageBox.Show(this, "没有需要恢复的未完成操作。", Caption); RefreshInstances(); return; }
            if (!Confirm("将恢复未完成的事务：\n\n" + Lines(plan.Targets, t => t.InstanceId + "  （" + t.Action + "）") + "\n\n是否继续？", MessageBoxImage.Question))
                return;
            Report(await RunBusy("正在恢复…", () => _service.ApplyRecover()));
        }

        private List<string> SelectedIds()
        {
            if (_busy) return null;
            List<string> ids = _rows.Where(r => r.Selected).Select(r => r.Id).ToList();
            if (ids.Count > 0) return ids;
            MessageBox.Show(this, "请先勾选至少一个 AutoCAD 实例。", Caption, MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        /// <summary>Runs one service operation off the UI thread; buttons stay disabled until it finishes, then state is re-read.</summary>
        private async Task<OperationResult> RunBusy(string label, Func<OperationResult> op)
        {
            _busy = true;
            UpdateButtons();
            MessageText.Text = label;
            try { return await Task.Run(op); }
            catch (Exception ex) { return new OperationResult { Ok = false, Error = ex.Message }; }
            finally { _busy = false; RefreshInstances(); }
        }

        private void Report(OperationResult r)
        {
            if (!r.Ok) { ShowErrors("操作失败。", r.Error, r.Targets); return; }
            string text = RestartHint + (string.IsNullOrEmpty(r.Error) ? "" : "\n\n注意：" + r.Error);
            MessageBox.Show(this, text, Caption, MessageBoxButton.OK, r.RecoveryRequired ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }

        private void ShowErrors(string title, string error, IEnumerable<PlanTarget> targets)
        {
            var sb = new StringBuilder(title);
            if (!string.IsNullOrEmpty(error)) sb.Append("\n\n").Append(error);
            foreach (PlanTarget t in (targets ?? Enumerable.Empty<PlanTarget>()).Where(t => !t.Allowed && !string.IsNullOrEmpty(t.Reason)))
                sb.Append("\n\n• ").Append(t.InstanceId).Append("：").Append(t.Reason);
            MessageBox.Show(this, sb.ToString(), Caption, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private bool Confirm(string text, MessageBoxImage icon) =>
            MessageBox.Show(this, text, Caption, MessageBoxButton.YesNo, icon, MessageBoxResult.No) == MessageBoxResult.Yes;

        private static string Lines(IEnumerable<PlanTarget> targets, Func<PlanTarget, string> line) =>
            string.Join("\n", targets.Select(t => "• " + line(t)));
    }

    /// <summary>One DataGrid row. Display strings only; Selected is the sole editable state and always starts false.</summary>
    public sealed class InstanceRowViewModel : INotifyPropertyChanged
    {
        private static readonly Dictionary<string, string> StatusNames = new Dictionary<string, string>
        {
            ["not_installed"] = "未安装", ["registered"] = "已安装", ["update_available"] = "可更新", ["conflict"] = "注册冲突",
            ["drift"] = "外部已修改", ["damaged"] = "加载文件无效", ["uninitialized"] = "尚未初始化", ["residual"] = "残留注册",
        };
        private bool _selected;

        internal InstanceRowViewModel(CadInstance i, PayloadInfo payload)
        {
            Id = i.Id;
            Status = i.Status;
            CadVersion = (i.Year > 0 ? "AutoCAD " + i.Year : "AutoCAD") + " (" + i.Series + ")";
            ProductName = i.ProductName ?? "未知产品";
            ProductText = ProductName + "  ·  " + i.Id;
            TargetId = i.TargetId ?? "—";
            SourceVersion = i.PayloadVersion;
            StatusText = i.Status != null && StatusNames.TryGetValue(i.Status, out string s) ? s : i.Status;
            RegisteredLoader = i.RegisteredLoader;
            RegisteredVersion = i.RegisteredVersion;
            ReceiptVersion = i.ReceiptVersion;
            PayloadPath = i.PayloadPath;
            DetailReason = BuildReason(i, payload);
        }

        public string Id { get; }
        public string Status { get; }
        public string CadVersion { get; }
        public string ProductName { get; }
        public string ProductText { get; }
        public string TargetId { get; }
        public string SourceVersion { get; }
        public string SourceVersionText => SourceVersion ?? "缺失/无效";
        public string StatusText { get; }
        public string RegisteredLoader { get; }
        public string RegisteredLoaderText => RegisteredLoader ?? "（未注册）";
        public string RegisteredVersion { get; }
        public string RegisteredVersionText => RegisteredVersion ?? "—";
        public string ReceiptVersion { get; }
        public string ReceiptVersionText => ReceiptVersion ?? "（无安装回执）";
        public string PayloadPath { get; }
        public string PayloadPathText => PayloadPath ?? "—";
        public string DetailReason { get; }

        public bool Selected
        {
            get { return _selected; }
            set
            {
                if (_selected == value) return;
                _selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private static string BuildReason(CadInstance i, PayloadInfo payload)
        {
            var parts = new List<string>();
            switch (i.Status)
            {
                case "not_installed": parts.Add("尚未安装 GBTools。"); break;
                case "registered": parts.Add("已安装，注册项与安装回执一致。"); break;
                case "uninitialized": parts.Add("该 AutoCAD 尚未为当前 Windows 用户初始化：请先正常启动并退出一次该 AutoCAD，然后点击“刷新实例”。"); break;
                case "conflict": parts.Add("存在非本安装器写入的 Applications\\GBTools：安装前需明确确认替换，原注册项会被备份并在卸载时完整恢复。"); break;
                case "drift": parts.Add("注册项在安装后被外部修改：安装（包括替换）和卸载都会被拒绝，以保护外部修改；请人工检查该注册项。"); break;
            }
            if (!string.IsNullOrEmpty(i.Reason) && !parts.Contains(i.Reason)) parts.Add(i.Reason);
            if (i.PayloadVersion == null)
                parts.Add("源插件不可用：" + (payload?.Reason ?? "未找到对应目标框架的插件 DLL。") + (i.PayloadPath == null ? "" : "（" + i.PayloadPath + "）"));
            return string.Join(" ", parts);
        }
    }
}
