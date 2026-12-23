using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace GbtTemplates
{
    public sealed class GbtForm : Form
    {
        private GbtSettings _settings;
        private bool _loading = true;

        private ComboBox _cboDiscipline;
        private ComboBox _cboPaper;
        private ComboBox _cboOrientation;
        private ComboBox _cboScale;
        private string _lastWarnedScaleText;

        private NumericUpDown _nudLeft, _nudRight, _nudTop, _nudBottom, _nudTitleTextHeight;
        private CheckBox _chkOuter, _chkTitle;
        private CheckBox _chkBinding;
        private CheckBox _chkPaperViewport;
        private ComboBox _cboTitleLayout;
        private DataGridView _gridFields;
        private Label _lblFields;

        private NumericUpDown _nudDimTextHeight, _nudDimArrowSize, _nudDimExtendBeyond;
        private NumericUpDown _nudDimOffsetFromOrigin, _nudDimTextGap, _nudDimDecimals, _nudDimTickSize;
        private CheckBox _chkSetCurrent;
        private CheckBox _chkSuppressTrailingZeros;
        private CheckBox _chkAlignDimText;
        private ComboBox _cboFontMode, _cboTtfFont, _cboShxFont, _cboBigFont;
        private Label _lblStyleName, _lblDimScale;

        private ListView _lvSymbols;
        private Label _lblSymTitle, _lblSymNextPreview;
        private Panel _pnlSymAttrs;
        private CheckBox _chkSymContinuous, _chkSymAutoInc;
        private readonly List<TextBox> _symBoxes = new List<TextBox>();
        // Per-symbol attribute drafts for this dialog session only (never persisted).
        private readonly Dictionary<string, Dictionary<string, string>> _symbolDrafts =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        private string _symPanelKey;

        private ListBox _lstProfiles;
        private TextBox _txtProfileName;
        private Dictionary<string, GbtSettings> _profiles;
        private string _profilesLoadError;
        private Label _lblProfileStatus;

        private TabControl _tabs;
        private GbtPreview _preview;

        public GbtSettings ResultSettings { get; private set; }
        public GbtAction ResultAction { get; private set; }
        /// <summary>InsertSymbol only: full tag -> value map for the first insertion.</summary>
        public Dictionary<string, string> ResultSymbolValues { get; private set; }
        public bool ResultContinuous { get; private set; }
        public bool ResultAutoIncrement { get; private set; }
        /// <summary>True when "框选智能套框…" closed the dialog (ResultAction is InsertFrame).</summary>
        public bool ResultBoxFit { get; private set; }
        /// <summary>Frame actions only: also create a 1:N native viewport when inserting into a layout's paper space.</summary>
        public bool ResultCreateViewport { get; private set; }
        /// <summary>V15-S1c: non-null when the initial settings named a discipline the active standard pack lacks.</summary>
        public string PackNotice { get; private set; }

        public GbtForm(GbtSettings settings, string initialTab)
        {
            // V15-S1c: always edit a working copy. A persisted discipline the active pack lacks becomes a
            // temporary pack-default working copy; the caller's object and stored state are never modified.
            string packNotice;
            _settings = GbtSettings.CreateWorkingSettings(settings, GbtPackRuntime.EffectivePack, out packNotice);
            PackNotice = packNotice;
            GbtLoadResult<Dictionary<string, GbtSettings>> loaded = GbtStateStore.Default.LoadProfilesDetailed();
            if (loaded.Success) _profiles = loaded.Value;
            else
            {
                // Never treat an unreadable/corrupt profiles.json as empty on disk; show the problem instead.
                _profiles = new Dictionary<string, GbtSettings>(StringComparer.Ordinal);
                _profilesLoadError = loaded.Error;
                GbtLog.Warn(loaded.Error);
            }

            Text = "GBTools · 国标标注模板";
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            ClientSize = new Size(850, 680);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            KeyPreview = true;

            BuildUi();
            PopulateFromSettings(_settings);
            SelectTab(initialTab);
            _loading = false;
        }

        private static Label LabelAt(string text, int x, int y, int w, int h = 24)
        {
            return new Label { Text = text, Location = new Point(x, y), Size = new Size(w, h), TextAlign = ContentAlignment.MiddleLeft };
        }

        private static NumericUpDown NumericAt(double value, double min, double max, int decimals, int x, int y, int w)
        {
            var nud = new NumericUpDown
            {
                Minimum = (decimal)min,
                Maximum = (decimal)max,
                DecimalPlaces = decimals,
                Increment = decimals > 0 ? 0.1m : 1m,
                Location = new Point(x, y),
                Size = new Size(w, 25),
                TextAlign = HorizontalAlignment.Right,
            };
            SetNud(nud, value);
            return nud;
        }

        /// <summary>Assigns a value clamped to the control range; NaN/Infinity become Minimum (never throws).</summary>
        private static void SetNud(NumericUpDown nud, double value)
        {
            double min = (double)nud.Minimum, max = (double)nud.Maximum;
            nud.Value = (decimal)GbtValidation.Clamp(value, min, max, min);
        }

        private static Button ButtonAt(string text, int x, int y, int w, int h)
        {
            return new Button { Text = text, Location = new Point(x, y), Size = new Size(w, h), UseVisualStyleBackColor = true };
        }

        private void BuildUi()
        {
            var title = new Label
            {
                Text = "GBTools · 国标标注模板",
                Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold),
                Location = new Point(14, 8),
                Size = new Size(380, 32),
                ForeColor = Color.FromArgb(28, 58, 96),
            };
            Controls.Add(title);
            DisciplineSpec[] activeDisciplines = GbtCatalog.GetActiveDisciplines();
            Controls.Add(LabelAt(string.Format("{0} 个行业 · A4–A0 及加长图幅 · 原生图框 / 标题栏 / 标注 / 符号", activeDisciplines.Length), 400, 16, 440, 22));

            // --- Top selection bar (x 16..806, inside the 830px tab width) ---
            Controls.Add(LabelAt("行业", 16, 50, 36));
            _cboDiscipline = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(54, 48), Size = new Size(102, 26) };
            foreach (DisciplineSpec d in activeDisciplines) _cboDiscipline.Items.Add(d.Name);
            Controls.Add(_cboDiscipline);

            Controls.Add(LabelAt("图幅", 168, 50, 36));
            _cboPaper = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(206, 48), Size = new Size(92, 26) };
            foreach (PaperSpec p in GbtCatalog.GetActiveFramePapers()) _cboPaper.Items.Add(p.Name);
            Controls.Add(_cboPaper);

            Controls.Add(LabelAt("方向", 308, 50, 36));
            _cboOrientation = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(346, 48), Size = new Size(70, 26) };
            _cboOrientation.Items.Add("横向");
            _cboOrientation.Items.Add("纵向");
            Controls.Add(_cboOrientation);

            Controls.Add(LabelAt("比例", 426, 50, 36));
            _cboScale = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Location = new Point(464, 48), Size = new Size(88, 26) };
            foreach (double n in GbtCatalog.GetActiveRecommendedScales()) _cboScale.Items.Add(GbtCatalog.FormatScale(n));
            Controls.Add(_cboScale);

            _chkBinding = new CheckBox { Text = "留装订边", Location = new Point(562, 49), AutoSize = true };
            Controls.Add(_chkBinding);
            Controls.Add(LabelAt("版式", 652, 50, 36));
            _cboTitleLayout = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(690, 48), Size = new Size(116, 26) };
            _cboTitleLayout.Items.AddRange(new object[] { "工程通用", "GB四区" });
            Controls.Add(_cboTitleLayout);

            _tabs = new TabControl { Location = new Point(10, 82), Size = new Size(830, 552) };
            Controls.Add(_tabs);

            var tabFrame = new TabPage("图框 / 标题栏");
            var tabDim = new TabPage("标注样式");
            var tabSymbol = new TabPage("常用符号");
            var tabProfiles = new TabPage("方案 / 自定义");
            _tabs.TabPages.AddRange(new[] { tabFrame, tabDim, tabSymbol, tabProfiles });

            BuildFrameTab(tabFrame);
            BuildDimTab(tabDim);
            BuildSymbolTab(tabSymbol);
            BuildProfileTab(tabProfiles);

            var btnApplyAll = ButtonAt("一键应用：图框 + 标注样式", 14, 641, 270, 31);
            btnApplyAll.Font = new Font(Font, FontStyle.Bold);
            btnApplyAll.Click += delegate { Finish(GbtAction.ApplyAll); };
            Controls.Add(btnApplyAll);

            var btnClose = ButtonAt("关闭", 742, 641, 92, 31);
            btnClose.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(btnClose);

            _cboDiscipline.SelectedIndexChanged += delegate { OnDisciplineChanged(); };
            _cboPaper.SelectedIndexChanged += delegate { OnPaperChanged(); };
            _cboOrientation.SelectedIndexChanged += delegate { OnOrientationChanged(); };
            _cboScale.SelectedIndexChanged += delegate { OnScaleChanged(); };
            _cboScale.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    OnScaleChanged();
                    e.SuppressKeyPress = true;
                    e.Handled = true;
                }
            };
            _cboScale.Leave += delegate { OnScaleChanged(); };
            // Live preview/label update while typing (no MessageBox; _settings.Scale is untouched).
            _cboScale.TextChanged += delegate { if (!_loading) RefreshDerived(); };
            _chkBinding.CheckedChanged += delegate { OnBindingMarginChanged(); };
            _cboTitleLayout.SelectedIndexChanged += delegate { OnTitleLayoutChanged(); };
        }

        private void BuildFrameTab(TabPage page)
        {
            var gb = new GroupBox { Text = "图框边距 (打印 mm)", Location = new Point(10, 8), Size = new Size(806, 62) };
            page.Controls.Add(gb);

            gb.Controls.Add(LabelAt("左", 10, 24, 18));
            const double mMin = GbtValidation.MarginMin, mMax = GbtValidation.MarginMax;
            _nudLeft = NumericAt(25, mMin, mMax, 1, 28, 22, 58); gb.Controls.Add(_nudLeft);
            gb.Controls.Add(LabelAt("右", 96, 24, 18));
            _nudRight = NumericAt(5, mMin, mMax, 1, 114, 22, 58); gb.Controls.Add(_nudRight);
            gb.Controls.Add(LabelAt("上", 182, 24, 18));
            _nudTop = NumericAt(5, mMin, mMax, 1, 200, 22, 58); gb.Controls.Add(_nudTop);
            gb.Controls.Add(LabelAt("下", 268, 24, 18));
            _nudBottom = NumericAt(5, mMin, mMax, 1, 286, 22, 58); gb.Controls.Add(_nudBottom);

            _chkOuter = new CheckBox { Text = "画外边界", Location = new Point(370, 20), AutoSize = true };
            _chkTitle = new CheckBox { Text = "画标题栏", Location = new Point(460, 20), AutoSize = true };
            gb.Controls.Add(_chkOuter);
            gb.Controls.Add(_chkTitle);

            gb.Controls.Add(LabelAt("标题栏字高", 550, 24, 86));
            _nudTitleTextHeight = NumericAt(2.5, GbtValidation.TitleTextHeightMin, GbtValidation.TitleTextHeightMax, 1, 634, 22, 60);
            gb.Controls.Add(_nudTitleTextHeight);

            _lblFields = LabelAt(GbtTitleBlockModel.GetFieldsHeader(GbtTitleBlockModel.LayoutGeneric), 14, 80, 780);
            page.Controls.Add(_lblFields);
            _gridFields = new DataGridView
            {
                Location = new Point(14, 106),
                Size = new Size(486, 397),
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = SystemColors.Window,
                BorderStyle = BorderStyle.FixedSingle,
                EditMode = DataGridViewEditMode.EditOnEnter,
            };
            _gridFields.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "栏目", ReadOnly = true, FillWeight = 33 });
            _gridFields.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "内容", FillWeight = 67 });
            page.Controls.Add(_gridFields);

            page.Controls.Add(LabelAt("图框预览", 516, 80, 250));
            _preview = new GbtPreview { Location = new Point(516, 106), Size = new Size(290, 186), BackColor = Color.White };
            page.Controls.Add(_preview);

            var btnInsert = ButtonAt("插入图框", 516, 304, 290, 36);
            btnInsert.Font = new Font(Font, FontStyle.Bold);
            btnInsert.Click += delegate { InsertFrame(); };
            page.Controls.Add(btnInsert);

            var btnBoxFit = ButtonAt("框选智能套框…", 516, 346, 290, 32);
            btnBoxFit.Click += delegate { BoxFit(); };
            page.Controls.Add(btnBoxFit);

            // Only used when the command runs in a layout's paper space; default off, never persisted.
            _chkPaperViewport = new CheckBox { Text = "布局纸空间同时创建比例视口", Location = new Point(516, 384), Size = new Size(294, 22), Checked = false };
            page.Controls.Add(_chkPaperViewport);

            var note = new Label
            {
                Text = "说明：图框以左下角为插入点。模型空间比例 1:N 表示图框放大 N 倍、打印时选 1:N；布局纸空间按 1:1 绘制，可选同时创建 1:N 视口。框选智能套框按所选图形自动推荐图幅、方向和比例并居中插入。",
                Location = new Point(516, 410),
                Size = new Size(294, 93),
                ForeColor = Color.FromArgb(85, 95, 108),
            };
            page.Controls.Add(note);

            _nudLeft.ValueChanged += delegate { OnFrameStyleInputChanged(); };
            _nudRight.ValueChanged += delegate { OnFrameStyleInputChanged(); };
            _nudTop.ValueChanged += delegate { OnFrameStyleInputChanged(); };
            _nudBottom.ValueChanged += delegate { OnFrameStyleInputChanged(); };
            _nudTitleTextHeight.ValueChanged += delegate { OnFrameStyleInputChanged(); };
            _chkOuter.CheckedChanged += delegate { OnFrameStyleInputChanged(); };
            _chkTitle.CheckedChanged += delegate { OnFrameStyleInputChanged(); };
        }

        private void BuildDimTab(TabPage page)
        {
            _lblStyleName = new Label
            {
                AutoSize = false,
                Location = new Point(16, 14),
                Size = new Size(760, 28),
                Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold),
                ForeColor = Color.FromArgb(28, 58, 96),
            };
            page.Controls.Add(_lblStyleName);

            var gb = new GroupBox { Text = "标注变量（按打印毫米；与图框比例联动）", Location = new Point(12, 50), Size = new Size(780, 286) };
            page.Controls.Add(gb);

            gb.Controls.Add(LabelAt("文字高度  DIMTXT (mm)", 18, 30, 200));
            const double sMin = GbtValidation.DimSizeMin, sMax = GbtValidation.DimSizeMax;
            const double gMin = GbtValidation.DimGapMin, gMax = GbtValidation.DimGapMax;
            _nudDimTextHeight = NumericAt(2.5, sMin, sMax, 1, 222, 28, 80); gb.Controls.Add(_nudDimTextHeight);
            gb.Controls.Add(LabelAt("箭头大小  DIMASZ (mm)", 18, 66, 200));
            _nudDimArrowSize = NumericAt(2.5, sMin, sMax, 1, 222, 64, 80); gb.Controls.Add(_nudDimArrowSize);
            gb.Controls.Add(LabelAt("尺寸界线超出  DIMEXE (mm)", 18, 102, 200));
            _nudDimExtendBeyond = NumericAt(1.5, gMin, gMax, 1, 222, 100, 80); gb.Controls.Add(_nudDimExtendBeyond);
            gb.Controls.Add(LabelAt("尺寸界线偏移  DIMEXO (mm)", 18, 138, 200));
            _nudDimOffsetFromOrigin = NumericAt(1.3, gMin, gMax, 1, 222, 136, 80); gb.Controls.Add(_nudDimOffsetFromOrigin);
            gb.Controls.Add(LabelAt("文字与尺寸线间距  DIMGAP (mm)", 18, 174, 230));
            _nudDimTextGap = NumericAt(0.9, gMin, gMax, 1, 222, 172, 80); gb.Controls.Add(_nudDimTextGap);
            gb.Controls.Add(LabelAt("小数位数  DIMDEC", 18, 210, 200));
            _nudDimDecimals = NumericAt(2, GbtValidation.DimDecimalsMin, GbtValidation.DimDecimalsMax, 0, 222, 208, 80); gb.Controls.Add(_nudDimDecimals);
            gb.Controls.Add(LabelAt("斜线终端 DIMTSZ (0=箭头)", 18, 246, 200));
            _nudDimTickSize = NumericAt(0, gMin, gMax, 1, 222, 244, 80); gb.Controls.Add(_nudDimTickSize);

            _chkSetCurrent = new CheckBox { Text = "套用后设为当前标注样式", Location = new Point(367, 24), AutoSize = true };
            gb.Controls.Add(_chkSetCurrent);
            _chkSuppressTrailingZeros = new CheckBox { Text = "抑制小数尾零 (DIMZIN=8；取消保留 25.00)", Location = new Point(367, 50), AutoSize = true };
            gb.Controls.Add(_chkSuppressTrailingZeros);
            _chkAlignDimText = new CheckBox { Text = "文字沿尺寸线排列（DIMTIH / DIMTOH = 0）", Location = new Point(367, 76), AutoSize = true };
            gb.Controls.Add(_chkAlignDimText);

            // V14-S4 font controls: drafts only (no CAD access here); availability is probed when the style is written.
            gb.Controls.Add(LabelAt("文字字体模式", 367, 111, 100));
            _cboFontMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(475, 108), Size = new Size(290, 26) };
            _cboFontMode.Items.AddRange(new object[] { "TTF 中文字体", "SHX + 中文大字体" });
            gb.Controls.Add(_cboFontMode);
            gb.Controls.Add(LabelAt("TTF 字体", 367, 143, 100));
            _cboTtfFont = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Location = new Point(475, 140), Size = new Size(290, 26) };
            _cboTtfFont.Items.AddRange(new object[] { "simfang.ttf", "simsun.ttc", "simhei.ttf" });
            gb.Controls.Add(_cboTtfFont);
            gb.Controls.Add(LabelAt("SHX 主字体", 367, 175, 100));
            _cboShxFont = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Location = new Point(475, 172), Size = new Size(290, 26) };
            _cboShxFont.Items.AddRange(new object[] { "simplex.shx", "txt.shx" });
            gb.Controls.Add(_cboShxFont);
            gb.Controls.Add(LabelAt("SHX 大字体", 367, 207, 100));
            _cboBigFont = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Location = new Point(475, 204), Size = new Size(290, 26) };
            _cboBigFont.Items.AddRange(new object[] { "gbcbig.shx", "hztxt.shx" });
            gb.Controls.Add(_cboBigFont);
            var note = LabelAt("使用本机可用字体，缺字自动安全回退且不改写已有样式。", 367, 238, 398, 40);
            note.ForeColor = Color.FromArgb(85, 95, 108);
            gb.Controls.Add(note);
            // Mode switch only toggles availability of the SHX inputs; typed text is never cleared.
            // The TTF input stays enabled in both modes (it is the safe fallback of the SHX route).
            _cboFontMode.SelectedIndexChanged += delegate { UpdateFontControls(); };

            _lblDimScale = LabelAt("", 18, 342, 770, 24);
            page.Controls.Add(_lblDimScale);

            var btnReset = ButtonAt("恢复预设", 18, 376, 138, 34);
            btnReset.Click += delegate { ApplyDimPreset(); };
            page.Controls.Add(btnReset);

            var btnApply = ButtonAt("创建 / 更新标注样式", 175, 376, 190, 34);
            btnApply.Font = new Font(Font, FontStyle.Bold);
            btnApply.Click += delegate { Finish(GbtAction.ApplyDimStyle); };
            page.Controls.Add(btnApply);

            var btnBuildAll = ButtonAt("一键建全部行业样式", 384, 376, 186, 34);
            btnBuildAll.Click += delegate { Finish(GbtAction.BuildAllDimStyles); };
            page.Controls.Add(btnBuildAll);

            var btnLayers = ButtonAt("初始化当前行业图层", 589, 376, 196, 34);
            btnLayers.Click += delegate { Finish(GbtAction.InitializeLayers); };
            page.Controls.Add(btnLayers);

            var help = new Label
            {
                Text = "初始化图层只补建当前行业缺失的基础图层，已有图层（颜色/线型/线宽/状态）与当前图层保持不变。更新已存在的标注样式时，引用该样式的标注会随之更新。" +
                       "国标尺寸注法要点：尺寸线、尺寸界线用细线；尺寸数字按图幅给出 2.5–4.0mm 预设；机械/化工/电气等默认实心箭头，建筑/土木/结构等默认 45°斜线终端。",
                Location = new Point(18, 420),
                Size = new Size(770, 84),
                ForeColor = Color.FromArgb(85, 95, 108),
            };
            page.Controls.Add(help);
        }

        private bool IsShxFontModeSelected
        {
            get { return _cboFontMode != null && _cboFontMode.SelectedIndex == 1; }
        }

        private void UpdateFontControls()
        {
            if (_cboFontMode == null) return;
            bool shx = IsShxFontModeSelected;
            _cboShxFont.Enabled = shx;
            _cboBigFont.Enabled = shx;
            _cboTtfFont.Enabled = true;
        }

        private void BuildSymbolTab(TabPage page)
        {
            page.Controls.Add(LabelAt("内置符号库：离线原生块，使用本机可用字体（TTF / SHX），可在同一图纸中重复插入。", 14, 12, 790));
            _lvSymbols = new ListView
            {
                Location = new Point(14, 40),
                Size = new Size(462, 396),
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                HideSelection = false,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
            };
            _lvSymbols.Columns.Add("行业", 84);
            _lvSymbols.Columns.Add("符号名称", 356);
            foreach (SymbolSpec s in GbtCatalog.Symbols)
            {
                var item = new ListViewItem(s.Group);
                item.SubItems.Add(s.Name);
                item.Tag = s.Key;
                _lvSymbols.Items.Add(item);
            }
            page.Controls.Add(_lvSymbols);

            var group = new GroupBox { Text = "符号属性与连续插入", Location = new Point(486, 40), Size = new Size(318, 396) };
            _lblSymTitle = new Label { Location = new Point(12, 24), Size = new Size(294, 24), Font = new Font(Font, FontStyle.Bold) };
            _pnlSymAttrs = new Panel { Location = new Point(12, 54), Size = new Size(294, 150) };
            _chkSymContinuous = new CheckBox { Text = "连续插入（Enter / Esc 结束）", Location = new Point(12, 214), Size = new Size(294, 24) };
            _chkSymAutoInc = new CheckBox { Text = "自动递增编号（每次成功插入后）", Location = new Point(12, 242), Size = new Size(294, 24), Enabled = false };
            _lblSymNextPreview = new Label { Location = new Point(12, 272), Size = new Size(294, 60), ForeColor = Color.FromArgb(85, 95, 108) };
            group.Controls.Add(_lblSymTitle);
            group.Controls.Add(_pnlSymAttrs);
            group.Controls.Add(_chkSymContinuous);
            group.Controls.Add(_chkSymAutoInc);
            group.Controls.Add(_lblSymNextPreview);
            page.Controls.Add(group);
            _chkSymContinuous.CheckedChanged += delegate { UpdateSymbolOptions(); };
            _chkSymAutoInc.CheckedChanged += delegate { UpdateSymbolOptions(); };
            _lvSymbols.SelectedIndexChanged += delegate { if (!_loading) RefreshSymbolPanel(); };

            var btn = ButtonAt("插入所选符号", 14, 446, 210, 34);
            btn.Font = new Font(Font, FontStyle.Bold);
            btn.Click += delegate { InsertSymbol(); };
            page.Controls.Add(btn);

            var hint = LabelAt("步骤：选中一行 → 在右侧填写属性 → 点击“插入所选符号” → 在图纸上单击放置点（Esc 取消）。符号大小跟随当前比例 1:N。", 236, 446, 568, 40);
            hint.ForeColor = Color.FromArgb(85, 95, 108);
            page.Controls.Add(hint);

            _lvSymbols.DoubleClick += delegate { InsertSymbol(); };
        }

        /// <summary>Rebuilds the attribute rows for the selected symbol, keeping per-symbol drafts.</summary>
        private void RefreshSymbolPanel()
        {
            SaveSymbolDraft();
            for (int i = _pnlSymAttrs.Controls.Count - 1; i >= 0; i--) _pnlSymAttrs.Controls[i].Dispose();
            _symBoxes.Clear();
            SymbolSpec sym = SelectedSymbol();
            _symPanelKey = sym == null ? null : sym.Key;
            _lblSymTitle.Text = sym == null ? "未选择符号" : sym.Name;
            if (sym != null)
            {
                GbtSymbolDefinition def = GbtSymbolGeometry.GetDefinition(sym.Key);
                Dictionary<string, string> draft;
                _symbolDrafts.TryGetValue(sym.Key, out draft);
                Dictionary<string, string> values = GbtSequence.CreateValues(def, draft);
                if (def.Attributes.Count == 0) _pnlSymAttrs.Controls.Add(LabelAt("此符号无可编辑属性", 0, 0, 290));
                int y = 0;
                foreach (GbtSymbolAttribute a in def.Attributes)
                {
                    _pnlSymAttrs.Controls.Add(LabelAt(a.Prompt, 0, y, 110));
                    var box = new TextBox { Location = new Point(114, y), Size = new Size(176, 25), Text = values[a.Tag], Tag = a.Tag };
                    box.TextChanged += delegate { SaveSymbolDraft(); UpdateSymbolOptions(); };
                    _pnlSymAttrs.Controls.Add(box);
                    _symBoxes.Add(box);
                    y += 34;
                }
            }
            UpdateSymbolOptions();
        }

        private Dictionary<string, string> ReadSymbolValues()
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (TextBox box in _symBoxes)
                values[(string)box.Tag] = (box.Text ?? "").Replace("\r", "").Replace("\n", "");
            return values;
        }

        private void SaveSymbolDraft()
        {
            if (_symPanelKey != null && _symBoxes.Count > 0) _symbolDrafts[_symPanelKey] = ReadSymbolValues();
        }

        private void UpdateSymbolOptions()
        {
            SymbolSpec sym = SelectedSymbol();
            GbtSymbolDefinition def = sym == null ? null : GbtSymbolGeometry.GetDefinition(sym.Key);
            bool incrementable = false;
            if (def != null) foreach (GbtSymbolAttribute a in def.Attributes) incrementable |= a.Incrementable;
            bool enable = _chkSymContinuous.Checked && incrementable;
            if (enable && !_chkSymAutoInc.Enabled) _chkSymAutoInc.Checked = true; // default on when it becomes available
            _chkSymAutoInc.Enabled = enable;
            string preview;
            if (!enable || !_chkSymAutoInc.Checked) _lblSymNextPreview.Text = "";
            else if (GbtSequence.CanIncrementAny(def, ReadSymbolValues(), out preview)) _lblSymNextPreview.Text = "下一编号：" + preview;
            else _lblSymNextPreview.Text = "当前值不支持自动编号，将保持原值";
        }

        private void BuildProfileTab(TabPage page)
        {
            page.Controls.Add(LabelAt("个性方案保存在 %AppData%\\GBTools\\profiles.json；每次“应用/插入”也会记住上次设置。", 14, 12, 790));
            _lstProfiles = new ListBox { Location = new Point(14, 40), Size = new Size(320, 390), IntegralHeight = false };
            page.Controls.Add(_lstProfiles);

            page.Controls.Add(LabelAt("方案名称", 356, 40, 90));
            _txtProfileName = new TextBox { Location = new Point(448, 38), Size = new Size(340, 25) };
            page.Controls.Add(_txtProfileName);

            var btnSave = ButtonAt("保存当前设置为方案", 356, 76, 430, 34);
            btnSave.Click += delegate { SaveProfile(); };
            page.Controls.Add(btnSave);

            var btnLoad = ButtonAt("载入所选方案到界面", 356, 118, 430, 34);
            btnLoad.Click += delegate { LoadProfile(); };
            page.Controls.Add(btnLoad);

            var btnDelete = ButtonAt("删除所选方案", 356, 160, 430, 34);
            btnDelete.Click += delegate { DeleteProfile(); };
            page.Controls.Add(btnDelete);

            var btnResetAll = ButtonAt("恢复出厂默认（机械 · A4 · 横向 · 1:1）", 356, 212, 430, 34);
            btnResetAll.Click += delegate { LoadSettingsIntoForm(GbtSettings.CreateDefault()); };
            page.Controls.Add(btnResetAll);

            var help = new Label
            {
                Text = "自定义思路：\r\n1. 在上方选行业 / 图幅 / 方向 / 比例；\r\n2. 在“图框 / 标题栏”里改边距、字高和每个栏目内容；\r\n3. 在“标注样式”里精细调整 DIM 变量；\r\n4. 回到这里起个名字保存。\r\n以后载入方案即可复用整套自定义设置。",
                Location = new Point(356, 264),
                Size = new Size(430, 164),
                ForeColor = Color.FromArgb(85, 95, 108),
            };
            page.Controls.Add(help);

            _lstProfiles.SelectedIndexChanged += delegate
            {
                string s = _lstProfiles.SelectedItem as string;
                if (!_loading && s != null) _txtProfileName.Text = s;
            };

            _lblProfileStatus = new Label
            {
                Location = new Point(14, 436),
                Size = new Size(772, 44),
                ForeColor = Color.FromArgb(200, 30, 30),
            };
            page.Controls.Add(_lblProfileStatus);

            ReloadProfileList(null);
            UpdateProfileStatus();
        }

        private void UpdateProfileStatus()
        {
            _lblProfileStatus.Text = _profilesLoadError == null ? "" : "方案文件读取失败（原文件已保留）：" + _profilesLoadError;
            _lblProfileStatus.Visible = _profilesLoadError != null;
        }

        private void ReloadProfileList(string select)
        {
            _lstProfiles.Items.Clear();
            var names = new List<string>(_profiles.Keys);
            names.Sort(StringComparer.CurrentCultureIgnoreCase);
            foreach (string n in names) _lstProfiles.Items.Add(n);
            if (!string.IsNullOrEmpty(select))
            {
                int idx = _lstProfiles.Items.IndexOf(select);
                if (idx >= 0) _lstProfiles.SelectedIndex = idx;
            }
        }

        // ------------------------------------------------------------------
        // Load / save UI state
        // ------------------------------------------------------------------

        private void PopulateFromSettings(GbtSettings s)
        {
            bool oldLoading = _loading;
            _loading = true;
            try
            {
                _settings = s;
                // V15-S1c: a valid paper/discipline the active pack does not list is still shown (never silently lost).
                if (!string.IsNullOrEmpty(s.Discipline) && !_cboDiscipline.Items.Contains(s.Discipline)) _cboDiscipline.Items.Add(s.Discipline);
                if (!string.IsNullOrEmpty(s.Paper) && !_cboPaper.Items.Contains(s.Paper)) _cboPaper.Items.Add(s.Paper);
                _cboDiscipline.SelectedItem = s.Discipline;
                _cboPaper.SelectedItem = s.Paper;
                _cboOrientation.SelectedIndex = s.Landscape ? 0 : 1;
                _cboScale.Text = GbtCatalog.FormatScale(s.Scale);

                SetNud(_nudLeft, s.MarginLeft);
                SetNud(_nudRight, s.MarginRight);
                SetNud(_nudTop, s.MarginTop);
                SetNud(_nudBottom, s.MarginBottom);
                SetNud(_nudTitleTextHeight, s.TitleTextHeight);
                _chkOuter.Checked = s.ShowOuterBorder;
                _chkTitle.Checked = s.ShowTitleBlock;
                _chkBinding.Checked = s.BindingMargin;
                _cboTitleLayout.SelectedItem = s.TitleBlockLayout;
                if (_cboTitleLayout.SelectedIndex < 0) _cboTitleLayout.SelectedIndex = 0;

                SetNud(_nudDimTextHeight, s.DimTextHeight);
                SetNud(_nudDimArrowSize, s.DimArrowSize);
                SetNud(_nudDimExtendBeyond, s.DimExtendBeyond);
                SetNud(_nudDimOffsetFromOrigin, s.DimOffsetFromOrigin);
                SetNud(_nudDimTextGap, s.DimTextGap);
                SetNud(_nudDimDecimals, s.DimDecimals);
                SetNud(_nudDimTickSize, s.DimTickSize);
                _chkSetCurrent.Checked = s.SetDimStyleCurrent;
                _chkSuppressTrailingZeros.Checked = s.DimSuppressTrailingZeros;
                _chkAlignDimText.Checked = s.AlignDimTextWithDimensionLine;
                _cboFontMode.SelectedIndex = GbtValidation.NormalizeFontMode(s.FontMode) == GbtValidation.FontModeShx ? 1 : 0;
                _cboTtfFont.Text = s.TtfFontFile ?? GbtValidation.DefaultTtfFontFile;
                _cboShxFont.Text = s.ShxFontFile ?? GbtValidation.DefaultShxFontFile;
                _cboBigFont.Text = s.BigFontFile ?? GbtValidation.DefaultBigFontFile;
                UpdateFontControls();

                // Grid rows = exactly the slots of the current discipline + layout (no stale keys).
                _lblFields.Text = GbtTitleBlockModel.GetFieldsHeader(s.TitleBlockLayout);
                _gridFields.Rows.Clear();
                foreach (TitleBlockSlot slot in GbtTitleBlockModel.ResolveSlots(s))
                {
                    int rowIndex = _gridFields.Rows.Add(slot.Label, slot.Value ?? "");
                    if (slot.IsDerivedScale) _gridFields.Rows[rowIndex].ReadOnly = true; // follows 比例 selector
                }

                bool symbolFound = false;
                foreach (ListViewItem item in _lvSymbols.Items)
                {
                    if ((string)item.Tag == s.LastSymbol) { item.Selected = true; item.EnsureVisible(); symbolFound = true; break; }
                }
                if (!symbolFound && _lvSymbols.Items.Count > 0) _lvSymbols.Items[0].Selected = true;
                RefreshSymbolPanel(); // unconditional: SelectedIndexChanged is ignored while _loading

                RefreshDerived();
            }
            finally { _loading = oldLoading; }
        }

        // Draft only: loading a profile or resetting never persists anything.
        private void LoadSettingsIntoForm(GbtSettings s)
        {
            string ignored;
            LoadSettingsIntoForm(s, out ignored);
        }

        /// <summary>V15-S1c: loads a working copy (CreateWorkingSettings); <paramref name="s"/> itself is never modified.</summary>
        private void LoadSettingsIntoForm(GbtSettings s, out string packNotice)
        {
            PopulateFromSettings(GbtSettings.CreateWorkingSettings(s, GbtPackRuntime.EffectivePack, out packNotice));
        }

        private bool CaptureControls()
        {
            if (_loading) return false;
            _gridFields.EndEdit();
            // Discipline/Paper are NOT read here: the grid still shows the previous discipline's rows,
            // so OnDisciplineChanged/OnPaperChanged apply them through GbtTitleBlockModel transitions.
            _settings.Landscape = _cboOrientation.SelectedIndex == 0;
            // Invalid scale text never silently becomes 1:1: keep the last valid scale here;
            // submit paths call TryReadScale() and block with a warning instead.
            double scale;
            string scaleError;
            if (GbtCatalog.TryParseScale(_cboScale.Text, out scale, out scaleError)) _settings.Scale = scale;

            _settings.MarginLeft = (double)_nudLeft.Value;
            _settings.MarginRight = (double)_nudRight.Value;
            _settings.MarginTop = (double)_nudTop.Value;
            _settings.MarginBottom = (double)_nudBottom.Value;
            _settings.TitleTextHeight = (double)_nudTitleTextHeight.Value;
            _settings.ShowOuterBorder = _chkOuter.Checked;
            _settings.ShowTitleBlock = _chkTitle.Checked;
            _settings.BindingMargin = _chkBinding.Checked;
            _settings.TitleBlockLayout = GbtTitleBlockModel.NormalizeLayout(_cboTitleLayout.SelectedItem as string);

            _settings.DimTextHeight = (double)_nudDimTextHeight.Value;
            _settings.DimArrowSize = (double)_nudDimArrowSize.Value;
            _settings.DimExtendBeyond = (double)_nudDimExtendBeyond.Value;
            _settings.DimOffsetFromOrigin = (double)_nudDimOffsetFromOrigin.Value;
            _settings.DimTextGap = (double)_nudDimTextGap.Value;
            _settings.DimDecimals = (int)_nudDimDecimals.Value;
            _settings.DimTickSize = (double)_nudDimTickSize.Value;
            _settings.SetDimStyleCurrent = _chkSetCurrent.Checked;
            _settings.DimSuppressTrailingZeros = _chkSuppressTrailingZeros.Checked;
            _settings.AlignDimTextWithDimensionLine = _chkAlignDimText.Checked;
            // All three file names are kept whatever the mode (Normalize falls back to defaults for invalid text).
            _settings.FontMode = IsShxFontModeSelected ? GbtValidation.FontModeShx : GbtValidation.FontModeTtf;
            _settings.TtfFontFile = (_cboTtfFont.Text ?? "").Trim();
            _settings.ShxFontFile = (_cboShxFont.Text ?? "").Trim();
            _settings.BigFontFile = (_cboBigFont.Text ?? "").Trim();

            var edits = new List<KeyValuePair<string, string>>();
            foreach (DataGridViewRow row in _gridFields.Rows)
            {
                string label = Convert.ToString(row.Cells[0].Value);
                if (!string.IsNullOrEmpty(label))
                    edits.Add(new KeyValuePair<string, string>(label, Convert.ToString(row.Cells[1].Value) ?? ""));
            }
            // Valid keys of the current discipline only; values of the hidden layout are kept; 比例 synced to Scale.
            GbtTitleBlockModel.CaptureFieldEdits(_settings, edits);

            SymbolSpec sym = SelectedSymbol();
            if (sym != null) _settings.LastSymbol = sym.Key;
            _settings.SymbolScale = _settings.Scale;
            _settings.Normalize();
            return true;
        }

        private void OnDisciplineChanged()
        {
            if (_loading) return;
            if (!CaptureControls()) return; // grid edits go to the OLD discipline before switching
            string selected = _cboDiscipline.SelectedItem as string;
            if (string.IsNullOrEmpty(selected)) return;
            GbtTitleBlockModel.ApplyDisciplineSwitch(_settings, selected);
            _settings.Normalize();
            PopulateFromSettings(_settings);
        }

        private void OnPaperChanged()
        {
            if (_loading) return;
            if (!CaptureControls()) return;
            string selected = _cboPaper.SelectedItem as string;
            if (string.IsNullOrEmpty(selected)) return;
            GbtTitleBlockModel.ApplyPaperChange(_settings, selected);
            _settings.Normalize();
            PopulateFromSettings(_settings);
        }

        private void OnOrientationChanged()
        {
            if (_loading) return;
            if (!CaptureControls()) return;
            PopulateFromSettings(_settings);
        }

        private void OnBindingMarginChanged()
        {
            if (_loading) return;
            if (!CaptureControls()) return;
            GbtTitleBlockModel.ApplyBindingMarginChange(_settings, _chkBinding.Checked);
            PopulateFromSettings(_settings);
        }

        private void OnTitleLayoutChanged()
        {
            if (_loading) return;
            if (!CaptureControls()) return; // edits of the old layout's rows are kept in Fields
            GbtTitleBlockModel.ApplyLayoutChange(_settings, _cboTitleLayout.SelectedItem as string);
            PopulateFromSettings(_settings); // grid now shows the new layout's slots
        }

        private void OnScaleChanged()
        {
            if (_loading) return;
            // Warn once per distinct invalid text (Enter and Leave may both fire); keep the text for correction.
            string text = _cboScale.Text;
            if (!TryReadScale(text != _lastWarnedScaleText))
            {
                _lastWarnedScaleText = text;
                RefreshDerived(); // preview shows the invalid-scale warning; _settings.Scale keeps the last valid value
                return;
            }
            _lastWarnedScaleText = null;
            if (!CaptureControls()) return;
            GbtTitleBlockModel.ApplyScaleChange(_settings, _settings.Scale);
            PopulateFromSettings(_settings);
        }

        private void OnFrameStyleInputChanged()
        {
            if (_loading) return;
            if (!CaptureControls()) return;
            RefreshDerived();
        }

        private void ApplyDimPreset()
        {
            if (!CaptureControls()) return;
            bool applyDimStyle = _settings.ApplyDimStyle; // the button only reloads values
            GbtTitleBlockModel.LoadDimPreset(_settings);
            _settings.ApplyDimStyle = applyDimStyle;
            PopulateFromSettings(_settings);
        }

        private void RefreshDerived()
        {
            DisciplineSpec d = GbtCatalog.GetDiscipline(_settings.Discipline);
            PaperSpec p = GbtCatalog.GetPaper(_settings.Paper);
            _lblStyleName.Text = GbtDrawing.GetDimStyleName(_settings);
            string scaleText = _cboScale.Text ?? "";
            double liveScale;
            string scaleError;
            if (GbtCatalog.TryParseScale(scaleText, out liveScale, out scaleError))
                _lblDimScale.Text = "DIMSCALE = " + liveScale.ToString("0.###", CultureInfo.InvariantCulture) +
                    "（整体比例与上方 1:N 联动）；当前图幅预设字高 " +
                    GbtCatalog.GetDimPreset(d, p, liveScale).TextHeight.ToString("0.0", CultureInfo.InvariantCulture) + " mm";
            else
                _lblDimScale.Text = "比例无效：" + scaleError;
            _preview.SetSettings(_settings, scaleText);
        }

        private SymbolSpec SelectedSymbol()
        {
            if (_lvSymbols.SelectedItems.Count == 0) return null;
            string key = _lvSymbols.SelectedItems[0].Tag as string;
            return GbtCatalog.GetSymbol(key);
        }

        /// <summary>Validates the scale combo text; on failure optionally warns and returns false (no fallback).</summary>
        private bool TryReadScale(bool showError = true)
        {
            double scale;
            string error;
            if (GbtCatalog.TryParseScale(_cboScale.Text, out scale, out error)) return true;
            if (showError)
                MessageBox.Show(this, "比例格式无效：" + error + "\r\n请输入 1:N 或 N（N 在 0.001～100000 之间）。",
                    "GBTools", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        private void InsertFrame()
        {
            if (_loading) return;
            Finish(GbtAction.InsertFrame);
        }

        /// <summary>
        /// Box-fit picks paper, orientation and scale itself, so the current scale text and paper/margin layout
        /// are not validated here (an invalid scale text keeps the last valid value as the template's scale).
        /// </summary>
        private void BoxFit()
        {
            if (_loading) return;
            if (!CaptureControls()) return;
            ResultBoxFit = true;
            ResultSettings = _settings.Clone();
            ResultAction = GbtAction.InsertFrame;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void InsertSymbol()
        {
            if (_loading) return;
            if (!TryReadScale()) return;
            if (!CaptureControls()) return;
            SymbolSpec sym = SelectedSymbol();
            if (sym == null) { MessageBox.Show(this, "请先在列表中选择一个符号。", "GBTools", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            _settings.LastSymbol = sym.Key;
            GbtSymbolDefinition def = GbtSymbolGeometry.GetDefinition(sym.Key);
            ResultSymbolValues = GbtSequence.CreateValues(def, _symPanelKey == sym.Key ? ReadSymbolValues() : null);
            ResultContinuous = _chkSymContinuous.Checked;
            ResultAutoIncrement = _chkSymAutoInc.Enabled && _chkSymAutoInc.Checked;
            Finish(GbtAction.InsertSymbol);
        }

        private void Finish(GbtAction action)
        {
            // Layer init and the built-in style library do not use the 1:N scale: an unrelated invalid scale
            // text must not block them (CaptureControls keeps the last valid scale).
            bool needsScale = action != GbtAction.InitializeLayers && action != GbtAction.BuildAllDimStyles;
            if (needsScale && !TryReadScale()) return;
            if (!CaptureControls()) return;
            if (action == GbtAction.InsertFrame || action == GbtAction.ApplyAll)
            {
                GbtFrameLayout layout;
                string error;
                if (!GbtValidation.TryValidateFrameLayout(_settings, out layout, out error))
                {
                    // Keep the dialog open; nothing is saved until the user fixes the input.
                    MessageBox.Show(this, error, "GBTools", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            ResultSettings = _settings.Clone();
            ResultAction = action;
            ResultCreateViewport = (action == GbtAction.InsertFrame || action == GbtAction.ApplyAll) &&
                _chkPaperViewport != null && _chkPaperViewport.Checked;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void SaveProfile()
        {
            if (!TryReadScale()) return;
            if (!CaptureControls()) return;
            string name = (_txtProfileName.Text ?? "").Trim();
            if (name.Length == 0) { MessageBox.Show(this, "请先输入方案名称。", "GBTools", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            GbtProfileMutationResult res = GbtStateStore.Default.UpsertProfile(name, _settings.Clone());
            if (!ApplyProfileMutation(res, name)) return;
            MessageBox.Show(this, "方案“" + name + "”已保存。", "GBTools", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // Only a successful store mutation changes the in-memory list (it returns the merged on-disk set).
        private bool ApplyProfileMutation(GbtProfileMutationResult res, string select)
        {
            if (!res.Success)
            {
                if (res.IsCorrupt) { _profilesLoadError = res.Error; UpdateProfileStatus(); }
                MessageBox.Show(this, res.Error, "GBTools", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            _profiles = res.Profiles;
            _profilesLoadError = null;
            ReloadProfileList(select);
            UpdateProfileStatus();
            return true;
        }

        private void LoadProfile()
        {
            string name = _lstProfiles.SelectedItem as string;
            GbtSettings saved;
            if (name == null || !_profiles.TryGetValue(name, out saved) || saved == null) { MessageBox.Show(this, "请先选择要载入的方案。", "GBTools", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            string packNotice;
            LoadSettingsIntoForm(saved, out packNotice);
            string message = "已载入方案“" + name + "”。";
            if (!string.IsNullOrEmpty(packNotice)) message += "\n\n" + packNotice;
            MessageBox.Show(this, message, "GBTools", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void DeleteProfile()
        {
            string name = _lstProfiles.SelectedItem as string;
            if (name == null) return;
            if (MessageBox.Show(this, "删除方案“" + name + "”？", "GBTools", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            ApplyProfileMutation(GbtStateStore.Default.DeleteProfile(name), null);
        }

        private void SelectTab(string initialTab)
        {
            if (initialTab == "dim") _tabs.SelectedIndex = 1;
            else if (initialTab == "symbol") _tabs.SelectedIndex = 2;
            else if (initialTab == "profiles") _tabs.SelectedIndex = 3;
            else _tabs.SelectedIndex = 0;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
        }
    }

    /// <summary>Small native preview of the current paper, margins and title block.</summary>
    internal sealed class GbtPreview : Control
    {
        private GbtSettings _settings; // null = defaults (GbtPreviewLayout.Build falls back)
        private string _scaleText;     // raw scale combo text; null = use _settings.Scale as is

        public GbtPreview()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        /// <summary>Stores a snapshot of the settings and repaints (GB-20: geometry comes from GbtPreviewLayout).</summary>
        public void SetSettings(GbtSettings settings, string scaleText = null)
        {
            _settings = settings == null ? null : settings.Clone();
            _scaleText = scaleText;
            Invalidate();
        }

        private static RectangleF ToF(GbtPreviewRect r)
        {
            return new RectangleF((float)r.X, (float)r.Y, (float)r.Width, (float)r.Height);
        }

        private static void DrawRect(Graphics g, Pen pen, RectangleF r)
        {
            g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.Clear(Color.FromArgb(238, 242, 247));
            g.SmoothingMode = SmoothingMode.AntiAlias;

            GbtPreviewModel model = _scaleText != null
                ? GbtPreviewLayout.BuildForFormInput(_settings, _scaleText, Width, Height)
                : GbtPreviewLayout.Build(_settings, Width, Height);
            Color danger = Color.FromArgb(200, 35, 35);
            RectangleF paper = ToF(model.PaperRect);

            using (var paperBrush = new SolidBrush(Color.White))
                g.FillRectangle(paperBrush, paper);
            if (model.ShowOuterBorder)
            {
                using (var pen = new Pen(Color.FromArgb(60, 72, 88), 1.2f))
                    DrawRect(g, pen, paper);
            }
            else
            {
                // Paper-edge guide only: visibly different from a drawn outer border.
                using (var pen = new Pen(Color.FromArgb(185, 193, 204), 1f) { DashStyle = DashStyle.Dot })
                    DrawRect(g, pen, paper);
            }

            if (!model.IsInnerCollapsed)
            {
                using (var framePen = model.IsValid
                    ? new Pen(Color.FromArgb(10, 70, 130), 1.8f)
                    : new Pen(danger, 1.6f) { DashStyle = DashStyle.Dash })
                    DrawRect(g, framePen, ToF(model.InnerRect));
            }

            if (model.HasTitleBlockRect)
            {
                // True-scale 180×56 mm: clip to the drawing area only, so an overflow stays visible.
                GraphicsState state = g.Save();
                g.SetClip(new Rectangle(2, 22, Math.Max(0, Width - 4), Math.Max(0, Height - 24)));
                bool overflow = model.IsTitleBlockOverflow;
                RectangleF tb = ToF(model.TitleBlockRect);
                using (var tbBrush = new SolidBrush(overflow ? Color.FromArgb(255, 226, 226) : Color.FromArgb(255, 247, 224)))
                    g.FillRectangle(tbBrush, tb);
                using (var tbPen = new Pen(overflow ? danger : Color.FromArgb(10, 70, 130), 1f))
                {
                    DrawRect(g, tbPen, tb);
                    foreach (GbtPreviewLine line in model.TitleBlockGridLines)
                        g.DrawLine(tbPen, (float)line.X1, (float)line.Y1, (float)line.X2, (float)line.Y2);
                }
                g.Restore(state);
            }

            TextRenderer.DrawText(g, model.HeaderText, Font, new Rectangle(4, 2, Width - 8, 20),
                Color.FromArgb(52, 65, 83), TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            if (!model.IsValid && !string.IsNullOrEmpty(model.WarningMessage))
            {
                var bar = new Rectangle(6, Height - 26, Math.Max(0, Width - 12), 22);
                using (var barBrush = new SolidBrush(Color.FromArgb(235, 255, 235, 235)))
                    g.FillRectangle(barBrush, bar);
                using (var barPen = new Pen(danger, 1f))
                    g.DrawRectangle(barPen, bar);
                TextRenderer.DrawText(g, model.WarningMessage, Font, bar, Color.FromArgb(175, 25, 25),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            }
        }
    }
}
