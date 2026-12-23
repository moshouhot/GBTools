using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GbtTemplates
{
    /// <summary>
    /// V15-S4d: content of the dockable panel. CAD-free: it reads a <see cref="GbtPaletteModel"/> and reports
    /// clicks through events; the host decides what they do.
    /// </summary>
    internal sealed class GbtPaletteView : UserControl
    {
        private const int SymbolTab = 0, ResourceTab = 1, LayerTab = 2;
        // Below this height the whole panel scrolls instead of squeezing the list away.
        private const double MinContentHeight = 580;

        private sealed class Entry
        {
            internal Entry(string key, string text, GbtPaletteResourceItem resource = null)
            {
                Key = key;
                Text = text;
                Resource = resource;
            }

            internal string Key { get; }
            internal string Text { get; }
            internal GbtPaletteResourceItem Resource { get; }

            public override string ToString() { return Text; }
        }

        private readonly Dictionary<string, Button> _buttons = new Dictionary<string, Button>();
        private readonly ComboBox _discipline = new ComboBox();
        private readonly ComboBox _paper = new ComboBox();
        private readonly ComboBox _scale = new ComboBox();
        private readonly ComboBox _align = new ComboBox();
        private readonly TextBox _search = new TextBox { Name = "SearchBox" };
        private readonly TabControl _tabs = new TabControl();
        private readonly ListBox _list = new ListBox();
        private readonly TextBlock _packName = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _packVersion = new TextBlock { Margin = new Thickness(6, 0, 0, 0) };
        private readonly TextBlock _badge = new TextBlock();
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxHeight = 48 };
        private readonly TextBlock _empty = new TextBlock { Text = "没有匹配的条目。", IsHitTestVisible = false };
        private readonly Image _image = new Image { Height = 96, Stretch = Stretch.Uniform };
        private readonly TextBlock _fallback = new TextBlock { Text = "无可用缩略图" };
        private readonly Border _preview = new Border { Height = 104, Margin = new Thickness(0, 6, 0, 0) };

        private GbtPaletteModel _model;
        private GbtStandardPack _pack;
        private string _symbolKey;
        private string _thumbnailKey;
        private bool _updating;

        internal GbtPaletteView(GbtPaletteModel model, GbtStandardPack pack, GbtColorTheme theme)
        {
            if (model == null) throw new ArgumentNullException("model");
            if (pack == null) throw new ArgumentNullException("pack");
            _model = model;
            _pack = pack;

            ApplyTheme(theme);
            MinWidth = 280;
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
            FontSize = 12;
            UseLayoutRounding = true;
            SetResourceReference(BackgroundProperty, "PanelBg");
            SetResourceReference(ForegroundProperty, "PrimaryFg");
            Content = BuildLayout();

            _discipline.SelectionChanged += (s, e) => OnDisciplineChosen();
            _paper.SelectionChanged += (s, e) => OnPaperChosen();
            _scale.SelectionChanged += (s, e) => OnScaleChosen();
            _align.SelectionChanged += (s, e) => { if (!_updating) _model.AlignDimText = _align.SelectedIndex == 1; };
            _tabs.SelectionChanged += (s, e) => { if (!_updating && e.OriginalSource == _tabs) Populate(); };
            _list.SelectionChanged += (s, e) => OnItemChosen();

            RefreshFromModel();
        }

        internal event Action<GbtCommandId> CommandRequested;
        /// <summary>The argument is the symbol key, resource id or layer name; null for quick actions.</summary>
        internal event Action<GbtPanelActionKind, string> PanelActionRequested;

        internal GbtPaletteModel Model { get { return _model; } }
        internal GbtColorTheme CurrentTheme { get; private set; }
        internal string SearchText { get { return _search.Text; } set { _search.Text = value ?? ""; } }
        internal int ActiveTab { get { return _tabs.SelectedIndex; } set { _tabs.SelectedIndex = value; } }
        internal int VisibleItemCount { get { return _list.Items.Count; } }
        internal string SelectedItemKey { get { var e = _list.SelectedItem as Entry; return e == null ? null : e.Key; } }
        internal bool ThumbnailLoaded { get { return _image.Source != null; } }
        internal bool ThumbnailFallbackShown
        {
            get { return _preview.Visibility == Visibility.Visible && _fallback.Visibility == Visibility.Visible; }
        }
        internal string StatusLine { get { return _status.Text; } }
        internal ComboBox DisciplineBox { get { return _discipline; } }
        internal ComboBox PaperBox { get { return _paper; } }
        internal ComboBox ScaleBox { get { return _scale; } }
        internal ComboBox AlignBox { get { return _align; } }

        internal void ApplyTheme(GbtColorTheme theme)
        {
            CurrentTheme = theme;
            GbtThemeResources.Apply(Resources, theme);
        }

        /// <summary>Pass the pack whenever the model was refreshed with a different one.</summary>
        internal void RefreshFromModel(GbtStandardPack pack = null)
        {
            if (pack != null) _pack = pack;
            ClearThumbnail();
            ShowPackStatus();
            SyncCombos();
            Populate();
        }

        internal void ShowNotice(string text)
        {
            _status.Text = text ?? "";
            _status.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryFg");
        }

        internal bool SelectItemForTest(string key)
        {
            foreach (Entry entry in _list.Items)
            {
                if (entry.Key != key) continue;
                _list.SelectedItem = entry;
                return true;
            }
            return false;
        }

        internal bool TriggerActionForTest(string name)
        {
            Button button;
            if (!_buttons.TryGetValue(name, out button) || !button.IsEnabled) return false;
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            return true;
        }

        // ------------------------------------------------------------------ layout

        private UIElement BuildLayout()
        {
            var dock = new DockPanel();
            Add(dock, Dock.Top, BuildHeader());
            Add(dock, Dock.Top, BuildQuickCard());
            Add(dock, Dock.Bottom, BuildFooter());

            Button primary = MakeButton("Primary", "", OnPrimary);
            primary.SetResourceReference(StyleProperty, "GbtPrimaryButton");
            primary.Margin = new Thickness(0, 6, 0, 0);
            Add(dock, Dock.Bottom, primary);

            _image.HorizontalAlignment = _fallback.HorizontalAlignment = HorizontalAlignment.Center;
            _fallback.VerticalAlignment = VerticalAlignment.Center;
            _fallback.SetResourceReference(TextBlock.ForegroundProperty, "MutedFg");
            var preview = new Grid();
            preview.Children.Add(_image);
            preview.Children.Add(_fallback);
            _preview.Child = preview;
            _preview.SetResourceReference(Border.BackgroundProperty, "CardBg");
            Add(dock, Dock.Bottom, _preview);

            var hint = new TextBlock { Text = "搜索符号、图框或专业图层...", IsHitTestVisible = false, Margin = new Thickness(7, 0, 0, 0) };
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedFg");
            var search = new Grid { Margin = new Thickness(0, 8, 0, 4) };
            search.Children.Add(_search);
            search.Children.Add(hint);
            _search.TextChanged += (s, e) =>
            {
                hint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                Populate();
            };
            Add(dock, Dock.Top, search);

            foreach (string header in new[] { "内置符号", "企业资源", "专业图层" })
                _tabs.Items.Add(new TabItem { Header = header });
            _tabs.SelectedIndex = SymbolTab;
            Add(dock, Dock.Top, _tabs);

            _empty.HorizontalAlignment = HorizontalAlignment.Center;
            _empty.VerticalAlignment = VerticalAlignment.Center;
            _empty.SetResourceReference(TextBlock.ForegroundProperty, "MutedFg");
            var list = new Grid { MinHeight = 60 };
            list.Children.Add(_list);
            list.Children.Add(_empty);
            dock.Children.Add(list);

            var root = new Border { Padding = new Thickness(8), Child = dock, Height = MinContentHeight };
            SizeChanged += (s, e) => root.Height = Math.Max(MinContentHeight, e.NewSize.Height);
            return new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = root,
            };
        }

        private UIElement BuildHeader()
        {
            var header = new StackPanel();

            var title = new DockPanel();
            Add(title, Dock.Right, MakeButton("Classic", "经典", () => Raise(GbtCommandId.Classic)));
            title.Children.Add(new TextBlock
            {
                Text = "国标工具", FontSize = 16, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center,
            });
            header.Children.Add(title);

            var pack = new DockPanel { Margin = new Thickness(0, 4, 0, 2) };
            Add(pack, Dock.Right, MakeButton("PackSync", "同步", () => Raise(GbtCommandId.PackSync)));
            var badge = new Border { Child = _badge, CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 1, 5, 1) };
            badge.VerticalAlignment = VerticalAlignment.Center;
            badge.SetResourceReference(Border.BackgroundProperty, "SelectedBg");
            Add(pack, Dock.Right, badge);
            _packVersion.VerticalAlignment = _packName.VerticalAlignment = VerticalAlignment.Center;
            _packVersion.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryFg");
            Add(pack, Dock.Right, _packVersion);
            pack.Children.Add(_packName);
            header.Children.Add(pack);

            header.Children.Add(_status);
            return header;
        }

        private UIElement BuildQuickCard()
        {
            _align.Items.Add("水平(默认)");
            _align.Items.Add("对齐尺寸线");

            var fields = new UniformGrid { Columns = 2 };
            fields.Children.Add(Field("专业", _discipline, "DisciplineCombo"));
            fields.Children.Add(Field("图幅", _paper, "PaperCombo"));
            fields.Children.Add(Field("比例", _scale, "ScaleCombo"));
            fields.Children.Add(Field("方向", _align, "AlignCombo"));

            var actions = new UniformGrid { Columns = 2, Margin = new Thickness(0, 4, 0, 0) };
            actions.Children.Add(MakeButton("InsertFrame", "插入图框", () => Raise(GbtPanelActionKind.InsertFrame, null)));
            actions.Children.Add(MakeButton("BoxFitFrame", "框选套框", () => Raise(GbtPanelActionKind.BoxFitFrame, null)));
            actions.Children.Add(MakeButton("InitializeLayers", "初始化图层", () => Raise(GbtPanelActionKind.InitializeLayers, null)));
            actions.Children.Add(MakeButton("RestyleSelection", "所选洗图", () => Raise(GbtPanelActionKind.RestyleSelection, null)));

            var stack = new StackPanel();
            stack.Children.Add(fields);
            stack.Children.Add(actions);
            var card = new Border
            {
                Child = stack, Padding = new Thickness(4), Margin = new Thickness(0, 6, 0, 0),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardBg");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            return card;
        }

        private UIElement BuildFooter()
        {
            var footer = new UniformGrid { Columns = 3, Margin = new Thickness(0, 6, 0, 0) };
            footer.Children.Add(MakeButton("Pack", "标准包", () => Raise(GbtCommandId.Pack)));
            footer.Children.Add(MakeButton("Map", "图框映射", () => Raise(GbtCommandId.Map)));
            footer.Children.Add(MakeButton("Help", "帮助", () => Raise(GbtCommandId.Help)));
            return footer;
        }

        private static UIElement Field(string label, ComboBox combo, string name)
        {
            combo.Name = name;
            var caption = new TextBlock { Text = label };
            caption.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryFg");
            var field = new StackPanel { Margin = new Thickness(2) };
            field.Children.Add(caption);
            field.Children.Add(combo);
            return field;
        }

        private static void Add(DockPanel panel, Dock dock, UIElement child)
        {
            DockPanel.SetDock(child, dock);
            panel.Children.Add(child);
        }

        private Button MakeButton(string name, string text, Action click)
        {
            var button = new Button { Content = text, Margin = new Thickness(2) };
            button.Click += (s, e) => click();
            _buttons[name] = button;
            return button;
        }

        // ------------------------------------------------------------------ state

        private void ShowPackStatus()
        {
            GbtPackStatusSummary status = _model.PackStatus;
            _packName.Text = status.PackName;
            _packName.ToolTip = status.PackName;
            _packVersion.Text = "v" + status.VersionText;
            _badge.Text = status.SourceKind == "builtin" ? "内置" : status.SourceKind == "synced" ? "已同步" : "缓存";

            bool failed = status.ErrorText.Length > 0;
            _status.Text = failed ? status.StatusText + "：" + status.ErrorText : status.StatusText;
            _status.ToolTip = _status.Text;
            _status.SetResourceReference(TextBlock.ForegroundProperty,
                failed ? "ErrorFg"
                : status.IsSyncRunning || status.HasPendingResult ? "WarningFg"
                : status.SourceKind == "synced" ? "SuccessFg"
                : "MutedFg");
        }

        private void SyncCombos()
        {
            _updating = true;
            try
            {
                Fill(_discipline, _model.DisciplineChoices, _model.Discipline);
                Fill(_paper, _model.PaperChoices, _model.Paper);
                var scales = new List<string>(_model.ScaleChoices);
                string scale = GbtCatalog.FormatScale(_model.Scale);
                if (!scales.Contains(scale)) scales.Add(scale);
                Fill(_scale, scales, scale);
                _align.SelectedIndex = _model.AlignDimText ? 1 : 0;
            }
            finally { _updating = false; }
        }

        private static void Fill(ComboBox combo, IReadOnlyList<string> choices, string current)
        {
            bool same = combo.Items.Count == choices.Count;
            for (int i = 0; same && i < choices.Count; i++) same = (string)combo.Items[i] == choices[i];
            if (!same)
            {
                combo.Items.Clear();
                foreach (string choice in choices) combo.Items.Add(choice);
            }
            combo.SelectedItem = current;
        }

        private void Populate()
        {
            _updating = true;
            try
            {
                _list.Items.Clear();
                Entry selected = null;
                if (ActiveTab == SymbolTab)
                {
                    foreach (GbtPaletteSymbolItem s in _model.FilterSymbols(_search.Text))
                    {
                        var entry = new Entry(s.Key, s.Name + "  ·  " + s.Group);
                        _list.Items.Add(entry);
                        if (s.Key == _symbolKey) selected = entry;
                    }
                }
                else if (ActiveTab == ResourceTab)
                {
                    foreach (GbtPaletteResourceItem r in _model.FilterResources(_search.Text))
                    {
                        if (r.Discipline != null && r.Discipline != _model.Discipline) continue;
                        var entry = new Entry(r.Id, (r.IsFrame ? "[图框] " : "[符号] ") + r.DisplayName, r);
                        _list.Items.Add(entry);
                        if (r.Id == _model.SelectedResourceId && r.IsFrame == _model.SelectedResourceIsFrame) selected = entry;
                    }
                }
                else if (ActiveTab == LayerTab)
                {
                    foreach (GbtPaletteLayerItem l in _model.FilterLayers(_search.Text))
                    {
                        var entry = new Entry(l.Name, l.Name + "  ·  " + l.Linetype);
                        _list.Items.Add(entry);
                        if (l.Name == _model.SelectedLayerName) selected = entry;
                    }
                }
                _list.SelectedItem = selected;
                _empty.Visibility = _list.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            finally { _updating = false; }
            ShowSelection();
        }

        private void OnItemChosen()
        {
            if (_updating) return;
            var entry = _list.SelectedItem as Entry;
            if (entry != null)
            {
                if (ActiveTab == SymbolTab) _symbolKey = entry.Key;
                else if (ActiveTab == ResourceTab) _model.SelectResource(entry.Key, entry.Resource.IsFrame);
                else _model.SelectLayer(entry.Key);
            }
            ShowSelection();
        }

        // The primary button and preview follow only what is selected and visible.
        private void ShowSelection()
        {
            var entry = _list.SelectedItem as Entry;
            Button primary = _buttons["Primary"];
            primary.Content = ActiveTab == ResourceTab ? "插入企业资源" : ActiveTab == LayerTab ? "设为当前层" : "插入选中符号";
            primary.IsEnabled = entry != null;
            ShowThumbnail(entry == null ? null : entry.Resource);
        }

        private void OnDisciplineChosen()
        {
            if (_updating || !_model.TrySetDiscipline(_discipline.SelectedItem as string)) return;
            SyncCombos();
            Populate();
        }

        private void OnPaperChosen()
        {
            if (_updating || !_model.TrySetPaper(_paper.SelectedItem as string)) return;
            SyncCombos();
        }

        private void OnScaleChosen()
        {
            if (_updating) return;
            string error;
            if (!_model.TrySetScale(_scale.SelectedItem as string, out error)) ShowNotice(error);
            SyncCombos();
        }

        // ------------------------------------------------------------------ thumbnail

        private void ClearThumbnail()
        {
            _thumbnailKey = null;
            _image.Source = null;
            _fallback.ToolTip = null;
            _fallback.Visibility = Visibility.Collapsed;
            _preview.Visibility = Visibility.Collapsed;
        }

        private void ShowThumbnail(GbtPaletteResourceItem item)
        {
            string key = item == null ? null : (item.IsFrame ? "F:" : "S:") + item.Id;
            if (key == _thumbnailKey) return;
            ClearThumbnail();
            if (item == null) return;
            _thumbnailKey = key;
            _preview.Visibility = Visibility.Visible;

            string error = "此资源没有缩略图。";
            try
            {
                byte[] bytes;
                if (!string.IsNullOrEmpty(item.ThumbnailPath) &&
                    GbtPackResources.TryReadThumbnailByPath(_pack, item.ThumbnailPath, out bytes, out error))
                {
                    _image.Source = Decode(bytes);
                    return;
                }
            }
            // A damaged image can throw almost anything from the codec; it must never take the panel down.
            catch (Exception ex) { error = ex.Message; }
            _fallback.ToolTip = error;
            _fallback.Visibility = Visibility.Visible;
        }

        // Decodes from memory so that no cache file stays open.
        private static BitmapImage Decode(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes, false))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 160;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        // ------------------------------------------------------------------ events

        private void OnPrimary()
        {
            var entry = _list.SelectedItem as Entry;
            if (entry == null) return;
            GbtPanelActionKind kind =
                ActiveTab == SymbolTab ? GbtPanelActionKind.InsertBuiltinSymbol
                : ActiveTab == LayerTab ? GbtPanelActionKind.SetCurrentLayer
                : entry.Resource.IsFrame ? GbtPanelActionKind.InsertEnterpriseFrame
                : GbtPanelActionKind.InsertEnterpriseSymbol;
            Raise(kind, entry.Key);
        }

        private void Raise(GbtCommandId command)
        {
            Action<GbtCommandId> handler = CommandRequested;
            if (handler != null) handler(command);
        }

        private void Raise(GbtPanelActionKind kind, string key)
        {
            Action<GbtPanelActionKind, string> handler = PanelActionRequested;
            if (handler != null) handler(kind, key);
        }
    }
}
