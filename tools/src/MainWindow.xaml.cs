using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GbtTemplates;
using Microsoft.Win32;

namespace GBToolsPackStudio
{
    /// <summary>One row of the diagnostics grid; Location is "sheet!cell" or the file.</summary>
    internal sealed class DiagnosticRow
    {
        public DiagnosticRow(StudioDiagnostic d)
        {
            Severity = d.Severity == StudioDiagnostic.Error ? "错误" : "警告";
            Code = d.Code;
            Message = d.Message;
            if (string.IsNullOrEmpty(d.Cell)) Location = d.Sheet ?? d.File ?? "";
            else Location = d.Cell.IndexOf('!') >= 0 || string.IsNullOrEmpty(d.Sheet) ? d.Cell : d.Sheet + "!" + d.Cell;
        }

        public string Severity { get; }
        public string Code { get; }
        public string Location { get; }
        public string Message { get; }
    }

    /// <summary>Studio window: a thin view over <see cref="StudioService"/>; every pack rule lives behind it.</summary>
    internal partial class MainWindow : Window
    {
        private const string AutoChoice = "（自动）";

        private bool _busy;
        private string _projectRoot;
        private PackProjectMetadata _loaded;

        public MainWindow()
        {
            InitializeComponent();
            HeaderText.Text = "GBTools 院标管理器 v" + CommandLine.StudioVersion;
            var disciplines = GbtStandardPack.CreateBuiltin().Manifest.Disciplines;
            DisciplineBox.ItemsSource = disciplines;
            TargetDisciplineBox.ItemsSource = disciplines;
            FillDefaults();
            ResetSnapshotChoices();

            LoadButton.Click += (s, e) => LoadProjectFromPath(Clean(ProjectDirBox));
            NewButton.Click += async (s, e) => await RunNewProjectAsync();
            SaveButton.Click += (s, e) => SaveProjectMetadata();
            ExportButton.Click += async (s, e) => await RunExportXlsxAsync();
            ImportXlsxButton.Click += async (s, e) => await RunImportXlsxAsync();
            InspectButton.Click += async (s, e) => await RunInspectDwgAsync();
            ImportDwgButton.Click += async (s, e) => await RunImportDwgAsync();
            ValidateButton.Click += async (s, e) => await RunValidateAsync();
            BuildButton.Click += async (s, e) => await RunBuildAsync();
            SnapshotDirBox.TextChanged += (s, e) => ResetSnapshotChoices();

            // New outputs must not exist yet, so folder pickers choose the parent and a new child name is appended.
            BrowseProjectButton.Click += (s, e) => PickFolder(ProjectDirBox, null);
            BrowseSnapshotButton.Click += (s, e) => PickFolder(SnapshotDirBox, null);
            BrowseXlsxDirButton.Click += (s, e) => PickFolder(XlsxNewDirBox, Suggest("-xlsx"));
            BrowseDwgDirButton.Click += (s, e) => PickFolder(DwgNewDirBox, Suggest("-dwg"));
            BrowseReleaseButton.Click += (s, e) => PickFolder(ReleaseDirBox, Suggest(""));
            BrowseXlsxOutButton.Click += (s, e) => PickFile(XlsxOutBox, new SaveFileDialog { OverwritePrompt = false, FileName = Suggest(".xlsx") }, "Excel 工作簿|*.xlsx");
            BrowseXlsxInButton.Click += (s, e) => PickFile(XlsxInBox, new OpenFileDialog(), "Excel 工作簿|*.xlsx");
            BrowseArchiveButton.Click += (s, e) => PickFile(ArchiveBox, new SaveFileDialog { OverwritePrompt = false, FileName = Suggest(".gbtpack") }, "院标包|*.gbtpack");

            // Closing mid-operation would strand staging directories.
            Closing += (s, e) =>
            {
                if (!_busy) return;
                e.Cancel = true;
                StatusText.Text = "操作进行中，请等待完成后再关闭。";
            };
            UpdateState();
        }

        internal bool IsBusy => _busy;

        internal IReadOnlyList<DiagnosticRow> Diagnostics
            => DiagnosticsGrid.ItemsSource as IReadOnlyList<DiagnosticRow> ?? Array.Empty<DiagnosticRow>();

        // ------------------------------------------------------------------ project

        internal void LoadProjectFromPath(string dir)
        {
            if (!_busy) ShowResult("加载项目", LoadProject(dir));
        }

        private StudioResult LoadProject(string dir)
        {
            var r = new StudioResult { Command = "load-project" };
            // A folder with a broken project.json still becomes current, so it can be validated and repaired.
            _projectRoot = ProjectRootOrNull(dir);
            r.Ok = PackProjectMetadata.TryLoadMetadata(dir, out PackProjectMetadata m, out List<StudioDiagnostic> errors);
            r.Errors.AddRange(errors);
            _loaded = r.Ok ? m : null;
            if (_projectRoot != null)
            {
                ProjectDirBox.Text = _projectRoot;
                if (r.Ok) Fill(m.Id, m.Name, m.Version, m.MinPluginVersion, m.DefaultDiscipline);
                else FillDefaults();
            }
            CurrentProjectText.Text = _projectRoot == null ? "尚未加载项目" : "当前项目：" + _projectRoot;
            RefreshResources();
            UpdateState();
            return r;
        }

        private static string ProjectRootOrNull(string dir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dir)) return null;
                string full = Path.GetFullPath(dir);
                return File.Exists(Path.Combine(full, PackProjectMetadata.FileName)) ? full : null;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException) { return null; }
        }

        private void FillDefaults()
        {
            var d = new NewProjectRequest();
            Fill("", "", d.Version, d.MinPluginVersion, d.DefaultDiscipline);
        }

        private void Fill(string id, string name, string version, string minPlugin, string discipline)
        {
            IdBox.Text = id;
            NameBox.Text = name;
            VersionBox.Text = version;
            MinPluginBox.Text = minPlugin;
            DisciplineBox.Text = discipline;
        }

        private bool MetadataDirty => _loaded != null && (IdBox.Text != _loaded.Id || NameBox.Text != _loaded.Name ||
            VersionBox.Text != _loaded.Version || MinPluginBox.Text != _loaded.MinPluginVersion || DisciplineBox.Text != _loaded.DefaultDiscipline);

        internal StudioResult SaveProjectMetadata()
        {
            const string command = "save-metadata";
            if (_busy) return StudioResult.Fail(command, "busy", "Another operation is still running.");
            var r = new StudioResult { Command = command };
            var m = new PackProjectMetadata
            {
                Id = IdBox.Text, Name = NameBox.Text, Version = VersionBox.Text, MinPluginVersion = MinPluginBox.Text, DefaultDiscipline = DisciplineBox.Text,
            };
            if (_projectRoot == null) r = StudioResult.Fail(command, "project_missing", "请先加载项目。");
            else r.Errors.AddRange(PackProjectMetadata.ValidateMetadata(m));
            if (r.Errors.Count == 0)
            {
                try
                {
                    PackProjectMetadata.SaveMetadata(_projectRoot, m);
                    _loaded = m;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    r.Errors.Add(StudioDiagnostic.NewError("io_error", PackProjectMetadata.FileName, null, ex.Message));
                }
            }
            r.Ok = r.Errors.Count == 0;
            ShowResult("保存元数据", r);
            return r;
        }

        internal Task<StudioResult> RunNewProjectAsync()
        {
            var request = new NewProjectRequest
            {
                Id = IdBox.Text, Name = NameBox.Text, OutputDirectory = Clean(ProjectDirBox),
                Version = VersionBox.Text, MinPluginVersion = MinPluginBox.Text, DefaultDiscipline = DisciplineBox.Text,
            };
            return RunOperationAsync("新建项目", () => StudioService.NewProject(request), r => { if (r.Ok) LoadProject(r.OutputDirectory); });
        }

        private void RefreshResources()
        {
            var files = new List<string>();
            if (_projectRoot != null)
                foreach (string folder in new[] { "frames", "symbols", "thumbnails" })
                {
                    try
                    {
                        var dir = new DirectoryInfo(Path.Combine(_projectRoot, folder));
                        if (dir.Exists) files.AddRange(dir.GetFiles().Select(f => folder + "/" + f.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { files.Add(folder + "/（无法读取）"); }
                }
            ResourceList.ItemsSource = files;
        }

        // ------------------------------------------------------------------ Excel

        internal Task<StudioResult> RunExportXlsxAsync()
        {
            string project = _projectRoot, output = Clean(XlsxOutBox);
            XlsxSummaryText.Text = "";
            return RunOperationAsync("导出 Excel 模板", () => StudioService.ExportXlsx(project, output), r =>
            {
                if (r.Ok) XlsxSummaryText.Text = "已导出：" + output + "\n" + SheetCounts(r);
            });
        }

        internal Task<StudioResult> RunImportXlsxAsync()
        {
            string xlsx = Clean(XlsxInBox), project = _projectRoot, output = Clean(XlsxNewDirBox);
            XlsxSummaryText.Text = "";
            return RunOperationAsync("导入 Excel", () => StudioService.ImportXlsx(xlsx, project, output), r =>
            {
                if (r.Ok) XlsxSummaryText.Text = "已导入到新项目：" + r.OutputDirectory + "\n" + SheetCounts(r) + "\n请在“院标项目”页加载新项目后再发布。";
            });
        }

        private static string SheetCounts(StudioResult r)
            => r.Data.TryGetValue("sheets", out object v) && v is IDictionary<string, object> sheets
                ? string.Join("；", sheets.Select(p => p.Key + "：" + p.Value + " 行")) : "";

        // ------------------------------------------------------------------ DWG snapshot

        private void ResetSnapshotChoices()
        {
            SetChoices(TextStyleBox, Enumerable.Empty<string>());
            SetChoices(DimStyleBox, Enumerable.Empty<string>());
            DwgSummaryBox.Text = "";
        }

        private static void SetChoices(ComboBox box, IEnumerable<string> names)
        {
            box.ItemsSource = new[] { AutoChoice }.Concat(names).ToList();
            box.SelectedIndex = 0;
        }

        private static string Choice(ComboBox box) => box.SelectedIndex > 0 ? (string)box.SelectedItem : null;

        internal Task<StudioResult> RunInspectDwgAsync()
        {
            string snapshot = Clean(SnapshotDirBox);
            ResetSnapshotChoices();
            return RunOperationAsync("扫描 DWG 快照", () => StudioService.InspectDwg(snapshot), r =>
            {
                if (!r.Ok || snapshot != Clean(SnapshotDirBox)) return;
                SetChoices(TextStyleBox, Eligible(r, "textStyleCandidates"));
                SetChoices(DimStyleBox, Eligible(r, "dimStyleCandidates"));
                DwgSummaryBox.Text = DescribeSnapshot(r);
            });
        }

        internal Task<StudioResult> RunImportDwgAsync()
        {
            var request = new DwgImportRequest
            {
                SnapshotRoot = Clean(SnapshotDirBox), ProjectRoot = _projectRoot, OutputProjectDir = Clean(DwgNewDirBox),
                TextStyleName = Choice(TextStyleBox), DimStyleName = Choice(DimStyleBox), TargetDiscipline = TargetDisciplineBox.Text.Trim(),
            };
            return RunOperationAsync("导入 DWG 快照", () => StudioService.ImportDwg(request), r =>
            {
                if (!r.Ok) return;
                DwgSummaryBox.Text = "已导入到新项目：" + r.OutputDirectory +
                    "\n图层：" + r.Data["importedLayers"] + "，跳过：" + Items(r.Data["skippedLayers"]).Count() +
                    "，新增图签规则：" + Items(r.Data["addedTitleBlocks"]).Count() +
                    "\n请在“院标项目”页加载新项目后再发布。";
            });
        }

        private static IEnumerable<object> Items(object list) => (list as IEnumerable)?.Cast<object>() ?? Enumerable.Empty<object>();

        private static IEnumerable<KeyValuePair<string, object>[]> Rows(object list) => Items(list).OfType<KeyValuePair<string, object>[]>();

        private static object Value(KeyValuePair<string, object>[] row, string key) => row.FirstOrDefault(p => p.Key == key).Value;

        private static IEnumerable<string> Eligible(StudioResult r, string key)
            => Rows(r.Data[key]).Where(c => (bool)Value(c, "eligible")).Select(c => (string)Value(c, "name"));

        private static string DescribeSnapshot(StudioResult r)
        {
            var layers = Rows(r.Data["layers"]).ToList();
            var skipped = Rows(r.Data["skippedLayers"]).ToList();
            var blocks = Rows(r.Data["blockCandidates"]).ToList();
            var lines = new List<string>
            {
                "图纸：" + r.Data["drawingName"],
                "可导入图层（" + layers.Count + "）：" + string.Join("，", layers.Select(l => Value(l, "name"))),
                "跳过图层（" + skipped.Count + "）：",
            };
            lines.AddRange(skipped.Select(l => "  " + Value(l, "name") + "：" + Value(l, "reason")));
            lines.Add("图块映射建议（" + blocks.Count + "）：");
            foreach (var block in blocks)
            {
                lines.Add("  " + Value(block, "name") + " [" + Value(block, "status") + "]：" +
                    string.Join("，", Rows(Value(block, "recommendedMapping")).Select(f => Value(f, "field") + "←" + Value(f, "tag"))));
                string duplicates = string.Join("，", Items(Value(block, "duplicateTags")));
                string unmapped = string.Join("，", Items(Value(block, "unmappedTags")));
                if (duplicates.Length > 0) lines.Add("    重复标签（需确认）：" + duplicates);
                if (unmapped.Length > 0) lines.Add("    未映射标签：" + unmapped);
            }
            return string.Join("\n", lines);
        }

        // ------------------------------------------------------------------ validate / publish

        internal Task<StudioResult> RunValidateAsync()
        {
            string project = _projectRoot;
            return RunOperationAsync("校验", () => StudioService.Validate(project));
        }

        internal Task<StudioResult> RunBuildAsync()
        {
            // The build reads project.json from disk, so unsaved edits (e.g. a new version number) would be silently ignored.
            if (!_busy && MetadataDirty)
            {
                var unsaved = StudioResult.Fail("build-pack", "metadata_unsaved", "元数据已修改但未保存，请先在“院标项目”页保存。");
                ShowResult("校验并打包", unsaved);
                return Task.FromResult(unsaved);
            }
            var request = new PackBuildRequest { ProjectRoot = _projectRoot, OutputDirectory = Clean(ReleaseDirBox), ArchivePath = Clean(ArchiveBox) };
            return RunOperationAsync("校验并打包", () => StudioService.BuildPack(request));
        }

        // ------------------------------------------------------------------ shared

        /// <summary>Runs one service call off the UI thread; a second call while busy is refused, never queued.</summary>
        internal async Task<StudioResult> RunOperationAsync(string title, Func<StudioResult> operation, Action<StudioResult> onDone = null)
        {
            if (_busy) return StudioResult.Fail("gui", "busy", "Another operation is still running.");
            _busy = true;
            UpdateState();
            StatusText.Text = title + "…";
            StudioResult result;
            try { result = await Task.Run(operation); }
            catch (Exception ex) { result = StudioResult.Fail("gui", "operation_failed", ex.Message); }
            finally
            {
                _busy = false;
                UpdateState();
            }
            ShowResult(title, result);
            onDone?.Invoke(result);
            return result;
        }

        private void ShowResult(string title, StudioResult r)
        {
            DiagnosticsGrid.ItemsSource = r.Errors.Concat(r.Warnings).Select(d => new DiagnosticRow(d)).ToList();
            string counts = "错误 " + r.Errors.Count + "，警告 " + r.Warnings.Count;
            if (r.Ok) StatusText.Text = title + "成功" + (r.Warnings.Count > 0 ? "（" + counts + "，见“校验与发布”页）" : "");
            else
            {
                StudioDiagnostic first = r.Errors.FirstOrDefault();
                StatusText.Text = title + "失败：" + (first == null ? "" : first.Code + " " + first.Message) + "（详见“校验与发布”页）";
            }
            string summary = title + (r.Ok ? "成功" : "失败") + "：" + counts;
            if (r.Ok && r.PackId != null) summary += "；" + r.PackId + " " + r.Version;
            if (r.Ok && r.OutputDirectory != null) summary += "\n目录：" + r.OutputDirectory;
            if (r.Ok && r.ArchivePath != null) summary += "\n归档：" + r.ArchivePath;
            SummaryText.Text = summary;
        }

        private void UpdateState()
        {
            foreach (Button b in new[] { LoadButton, NewButton, InspectButton }) b.IsEnabled = !_busy;
            foreach (Button b in new[] { SaveButton, ExportButton, ImportXlsxButton, ImportDwgButton, ValidateButton, BuildButton })
                b.IsEnabled = !_busy && _projectRoot != null;
            BusyBar.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        }

        private static string Clean(TextBox box) => box.Text.Trim().Trim('"');

        private string Suggest(string suffix) => (_loaded == null ? "pack" : _loaded.Id + "-" + _loaded.Version) + suffix;

        private static void PickFolder(TextBox target, string newChild)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                string current = Clean(target);
                if (Directory.Exists(current)) dialog.SelectedPath = current;
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                target.Text = newChild == null ? dialog.SelectedPath : Path.Combine(dialog.SelectedPath, newChild);
            }
        }

        private static void PickFile(TextBox target, FileDialog dialog, string filter)
        {
            dialog.Filter = filter;
            if (dialog.ShowDialog() == true) target.Text = dialog.FileName;
        }
    }
}
