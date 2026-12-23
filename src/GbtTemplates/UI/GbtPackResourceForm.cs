using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace GbtTemplates
{
    /// <summary>
    /// V15-S2c: lightweight WinForms browser for inserting verified enterprise DWG frames and symbols from the active
    /// standard pack, with lock-free PNG thumbnail preview (Probe P-G).
    /// </summary>
    internal sealed class GbtPackResourceForm : Form
    {
        private readonly GbtStandardPack _pack;
        private readonly GbtSettings _settings;
        private readonly Dictionary<string, string> _defaultSemantics;

        private RadioButton _rdoFrames;
        private RadioButton _rdoSymbols;
        private ListBox _lstResources;
        private PictureBox _picPreview;
        private Label _lblPreviewNote;
        private Label _lblMeta;
        private NumericUpDown _nudScale;
        private NumericUpDown _nudRotation;
        private DataGridView _gridValues;
        private Button _btnInsert;

        private readonly List<GbtPackResourceRef> _visible = new List<GbtPackResourceRef>();

        public GbtPackResourceRef SelectedResource { get; private set; }
        public double SelectedScale { get; private set; }
        public double SelectedRotation { get; private set; }
        public string SelectedDiscipline { get; private set; }
        public Dictionary<string, string> SelectedSemanticValues { get; private set; }

        public GbtPackResourceForm(GbtStandardPack pack, GbtSettings workingSettings,
            GbtPackResourceRef preselected = null)
        {
            _pack = pack ?? throw new ArgumentNullException("pack");
            _settings = workingSettings ?? GbtSettings.CreateDefault();
            _defaultSemantics = GbtMappingWizardCore.BuildSemanticValuesFromSettings(_settings, _pack);

            Text = "GBTools · 企业图框与符号资源 — " + _pack.Manifest.Name;
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            ClientSize = new Size(780, 540);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;

            BuildUi();
            if (_pack.Frames.Count > 0) _rdoFrames.Checked = true;
            else _rdoSymbols.Checked = true;
            PopulateList();
            if (preselected != null) Preselect(preselected);
        }

        private void Preselect(GbtPackResourceRef item)
        {
            if (item.Kind == GbtResourceKind.Frame) _rdoFrames.Checked = true;
            else _rdoSymbols.Checked = true;
            int index = _visible.FindIndex(r => string.Equals(r.Id, item.Id, StringComparison.Ordinal));
            if (index >= 0) _lstResources.SelectedIndex = index;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ClearPreviewImage();
            base.Dispose(disposing);
        }

        private void BuildUi()
        {
            _rdoFrames = new RadioButton { Text = "企业图框 (" + _pack.Frames.Count + ")", Location = new Point(16, 12), Size = new Size(130, 24) };
            _rdoSymbols = new RadioButton { Text = "企业符号 (" + _pack.Symbols.Count + ")", Location = new Point(156, 12), Size = new Size(130, 24) };
            _rdoFrames.CheckedChanged += delegate { if (_rdoFrames.Checked) PopulateList(); };
            _rdoSymbols.CheckedChanged += delegate { if (_rdoSymbols.Checked) PopulateList(); };
            Controls.Add(_rdoFrames);
            Controls.Add(_rdoSymbols);

            _lstResources = new ListBox { Location = new Point(16, 44), Size = new Size(300, 434) };
            _lstResources.SelectedIndexChanged += delegate { OnSelectionChanged(); };
            Controls.Add(_lstResources);

            _picPreview = new PictureBox
            {
                Location = new Point(332, 44),
                Size = new Size(432, 180),
                BorderStyle = BorderStyle.FixedSingle,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(245, 247, 250),
            };
            Controls.Add(_picPreview);

            _lblPreviewNote = new Label
            {
                Location = new Point(332, 228),
                Size = new Size(432, 22),
                ForeColor = Color.DimGray,
                TextAlign = ContentAlignment.MiddleLeft,
            };
            Controls.Add(_lblPreviewNote);

            _lblMeta = new Label
            {
                Location = new Point(332, 252),
                Size = new Size(432, 22),
                TextAlign = ContentAlignment.MiddleLeft,
            };
            Controls.Add(_lblMeta);

            Controls.Add(new Label { Text = "比例：", Location = new Point(332, 282), Size = new Size(48, 24), TextAlign = ContentAlignment.MiddleLeft });
            _nudScale = new NumericUpDown
            {
                Location = new Point(384, 282),
                Size = new Size(100, 24),
                Minimum = 0.001m,
                Maximum = 100000m,
                DecimalPlaces = 3,
                Value = 1m,
                TextAlign = HorizontalAlignment.Right,
            };
            Controls.Add(_nudScale);

            Controls.Add(new Label { Text = "旋转(度)：", Location = new Point(504, 282), Size = new Size(70, 24), TextAlign = ContentAlignment.MiddleRight });
            _nudRotation = new NumericUpDown
            {
                Location = new Point(578, 282),
                Size = new Size(90, 24),
                Minimum = -360m,
                Maximum = 360m,
                DecimalPlaces = 1,
                Value = 0m,
                TextAlign = HorizontalAlignment.Right,
            };
            Controls.Add(_nudRotation);

            _gridValues = new DataGridView
            {
                Location = new Point(332, 314),
                Size = new Size(432, 164),
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                BackgroundColor = SystemColors.Window,
            };
            _gridValues.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "语义字段（可选覆盖）", Width = 175, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
            _gridValues.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "填入值（留空则保留原默认值）", Width = 236, SortMode = DataGridViewColumnSortMode.NotSortable });
            Controls.Add(_gridValues);

            _btnInsert = new Button { Text = "确定并选择插入点", Location = new Point(516, 492), Size = new Size(150, 32), UseVisualStyleBackColor = true };
            _btnInsert.Click += OnInsertClick;
            Controls.Add(_btnInsert);

            var btnCancel = new Button { Text = "取消", Location = new Point(676, 492), Size = new Size(88, 32), UseVisualStyleBackColor = true, DialogResult = DialogResult.Cancel };
            Controls.Add(btnCancel);
            CancelButton = btnCancel;
        }

        private void PopulateList()
        {
            _visible.Clear();
            _lstResources.Items.Clear();
            IReadOnlyList<GbtPackResourceRef> source = _rdoFrames.Checked ? _pack.Frames : _pack.Symbols;
            foreach (GbtPackResourceRef item in source)
            {
                _visible.Add(item);
                string label = item.Name;
                if (!string.IsNullOrEmpty(item.Discipline)) label += " [" + item.Discipline + "]";
                if (item.Rule != null && item.Rule.HasMapping) label += " (含映射)";
                _lstResources.Items.Add(label);
            }
            if (_lstResources.Items.Count > 0) _lstResources.SelectedIndex = 0;
            else OnSelectionChanged();
        }

        private void OnSelectionChanged()
        {
            ClearPreviewImage();
            _gridValues.Rows.Clear();
            int idx = _lstResources.SelectedIndex;
            if (idx < 0 || idx >= _visible.Count)
            {
                _btnInsert.Enabled = false;
                _lblPreviewNote.Text = "无预览";
                _lblMeta.Text = "当前分类没有可用资源。";
                return;
            }

            _btnInsert.Enabled = true;
            GbtPackResourceRef item = _visible[idx];
            _lblMeta.Text = "ID：" + item.Id + "  |  路径：" + item.RelativePath;

            // Load thumbnail lock-free into an independent Bitmap (Probe P-G).
            byte[] pngBytes;
            string thumbErr = null;
            if (!string.IsNullOrEmpty(item.ThumbnailPath) &&
                GbtPackResources.TryReadThumbnail(_pack, item, out pngBytes, out thumbErr))
            {
                try
                {
                    using (var ms = new MemoryStream(pngBytes))
                    using (System.Drawing.Image decoded = System.Drawing.Image.FromStream(ms))
                    {
                        _picPreview.Image = new System.Drawing.Bitmap(decoded);
                    }
                    _lblPreviewNote.Text = "预览：" + item.ThumbnailPath;
                }
                catch (Exception)
                {
                    _lblPreviewNote.Text = "无预览（缩略图解码失败，不影响 DWG 插入）";
                }
            }
            else
            {
                _lblPreviewNote.Text = string.IsNullOrEmpty(item.ThumbnailPath)
                    ? "无预览（未配置缩略图）"
                    : "无预览（" + (thumbErr ?? "无法读取缩略图") + "，不影响 DWG 插入）";
            }

            // Populate semantic overrides for frames that carry a mapping rule.
            if (item.Kind == GbtResourceKind.Frame && item.Rule != null && item.Rule.HasMapping)
            {
                IReadOnlyList<GbtSemanticFieldDef> allFields = GbtSemanticFields.WithCustom(_pack.CustomFields);
                var labelByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (GbtSemanticFieldDef f in allFields) labelByKey[f.Key] = f.Label;
                foreach (string key in GbtSemanticFields.OrderKeys(item.Rule.TagCandidates.Keys))
                {
                    string lbl;
                    if (!labelByKey.TryGetValue(key, out lbl)) lbl = key;
                    string defVal;
                    _defaultSemantics.TryGetValue(key, out defVal);
                    int r = _gridValues.Rows.Add(lbl + " (" + key + ")", defVal ?? "");
                    _gridValues.Rows[r].Tag = key;
                }
            }
        }

        private void ClearPreviewImage()
        {
            if (_picPreview != null && _picPreview.Image != null)
            {
                System.Drawing.Image old = _picPreview.Image;
                _picPreview.Image = null;
                old.Dispose();
            }
        }

        private void OnInsertClick(object sender, EventArgs e)
        {
            int idx = _lstResources.SelectedIndex;
            if (idx < 0 || idx >= _visible.Count) return;

            GbtPackResourceRef item = _visible[idx];
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DataGridViewRow row in _gridValues.Rows)
            {
                string key = row.Tag as string;
                string val = row.Cells[1].Value as string;
                if (!string.IsNullOrEmpty(key) && !string.IsNullOrWhiteSpace(val))
                    values[key] = val.Trim();
            }

            SelectedResource = item;
            SelectedScale = (double)_nudScale.Value;
            SelectedRotation = (double)_nudRotation.Value;
            SelectedDiscipline = item.Discipline ?? _settings.Discipline;
            SelectedSemanticValues = values;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
