using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace GbtTemplates
{
    /// <summary>
    /// V15-S2c: lightweight WinForms wizard for GBTMAP (pick legacy titleblock -> inspect/edit semantic mapping ->
    /// export canonical V2 titleblocks.json). Holds only pure-BCL snapshots/strings; never touches the CAD Database.
    /// </summary>
    internal sealed class GbtMappingForm : Form
    {
        private const string UnmappedLabel = "(不映射)";

        private readonly GbtBlockSnapshot _snapshot;
        private readonly GbtMappingResult _recommended;
        private readonly GbtStandardPack _pack;
        private readonly string _cacheRoot;
        private readonly IReadOnlyList<GbtSemanticFieldDef> _fields;
        private readonly Dictionary<string, List<GbtAttributeSample>> _samplesByTag;

        private TextBox _txtRuleId;
        private ComboBox _cboDiscipline;
        private NumericUpDown _nudPriority;
        private Label _lblDiagnostics;
        private DataGridView _grid;
        private bool _updating;

        public string ExportedFilePath { get; private set; }
        public string ExportedRuleId { get; private set; }

        public GbtMappingForm(GbtBlockSnapshot snapshot, GbtMappingResult recommended, GbtStandardPack pack,
            string defaultDiscipline, string cacheRoot)
        {
            _snapshot = snapshot ?? throw new ArgumentNullException("snapshot");
            _recommended = recommended;
            _pack = pack ?? GbtStandardPack.CreateBuiltin();
            _cacheRoot = cacheRoot;
            _fields = GbtSemanticFields.WithCustom(_pack.CustomFields);
            _samplesByTag = IndexSamples(snapshot);

            Text = "GBTools · 老图框属性映射向导";
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            ClientSize = new Size(780, 560);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;

            BuildUi(defaultDiscipline);
            ApplyRecommended();
        }

        private static Dictionary<string, List<GbtAttributeSample>> IndexSamples(GbtBlockSnapshot snapshot)
        {
            var map = new Dictionary<string, List<GbtAttributeSample>>(StringComparer.OrdinalIgnoreCase);
            foreach (GbtAttributeSample a in snapshot.Attributes)
            {
                if (string.IsNullOrEmpty(a.Tag)) continue;
                List<GbtAttributeSample> list;
                if (!map.TryGetValue(a.Tag, out list))
                {
                    list = new List<GbtAttributeSample>();
                    map[a.Tag] = list;
                }
                list.Add(a);
            }
            return map;
        }

        private void BuildUi(string defaultDiscipline)
        {
            string blockInfo = "有效块名：" + _snapshot.EffectiveName;
            if (!string.Equals(_snapshot.ActualName, _snapshot.EffectiveName, StringComparison.OrdinalIgnoreCase))
                blockInfo += "（实际匿名名：" + _snapshot.ActualName + "）";
            Controls.Add(new Label
            {
                Text = blockInfo,
                Location = new Point(16, 12),
                Size = new Size(500, 24),
                Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft,
            });

            Controls.Add(new Label { Text = "专业：", Location = new Point(530, 12), Size = new Size(46, 24), TextAlign = ContentAlignment.MiddleRight });
            _cboDiscipline = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(580, 12), Size = new Size(184, 24) };
            _cboDiscipline.Items.Add("(不限专业)");
            foreach (DisciplineSpec d in _pack.GetDisciplines()) _cboDiscipline.Items.Add(d.Name);
            int dIdx = string.IsNullOrWhiteSpace(defaultDiscipline) ? 0 : _cboDiscipline.FindStringExact(defaultDiscipline);
            _cboDiscipline.SelectedIndex = dIdx >= 0 ? dIdx : 0;
            Controls.Add(_cboDiscipline);

            Controls.Add(new Label { Text = "规则 ID：", Location = new Point(16, 46), Size = new Size(64, 24), TextAlign = ContentAlignment.MiddleLeft });
            _txtRuleId = new TextBox { Location = new Point(82, 46), Size = new Size(240, 24), Text = GbtMappingWizardCore.SuggestRuleId(_snapshot.EffectiveName) };
            Controls.Add(_txtRuleId);

            Controls.Add(new Label { Text = "优先级：", Location = new Point(340, 46), Size = new Size(56, 24), TextAlign = ContentAlignment.MiddleRight });
            _nudPriority = new NumericUpDown
            {
                Location = new Point(400, 46),
                Size = new Size(90, 24),
                Minimum = GbtMappingJson.MinPriority,
                Maximum = GbtMappingJson.MaxPriority,
                Value = 100,
                TextAlign = HorizontalAlignment.Right,
            };
            Controls.Add(_nudPriority);

            _lblDiagnostics = new Label
            {
                Location = new Point(16, 78),
                Size = new Size(748, 36),
                ForeColor = Color.FromArgb(40, 80, 130),
                TextAlign = ContentAlignment.MiddleLeft,
            };
            Controls.Add(_lblDiagnostics);

            _grid = new DataGridView
            {
                Location = new Point(16, 120),
                Size = new Size(748, 378),
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                BackgroundColor = SystemColors.Window,
                EditMode = DataGridViewEditMode.EditOnEnter,
            };

            var colField = new DataGridViewTextBoxColumn { HeaderText = "标准/自定义字段", Width = 148, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable };
            var colTag = new DataGridViewComboBoxColumn { HeaderText = "目标属性 Tag", Width = 158, SortMode = DataGridViewColumnSortMode.NotSortable, FlatStyle = FlatStyle.Flat };
            colTag.Items.Add(UnmappedLabel);
            foreach (string tag in UniqueBlockTags()) colTag.Items.Add(tag);
            var colPrompt = new DataGridViewTextBoxColumn { HeaderText = "属性提示 (Prompt)", Width = 150, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable };
            var colSample = new DataGridViewTextBoxColumn { HeaderText = "当前示例值（仅展示，不导出）", Width = 168, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable };
            var colStatus = new DataGridViewTextBoxColumn { HeaderText = "状态", Width = 104, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable };

            _grid.Columns.AddRange(new DataGridViewColumn[] { colField, colTag, colPrompt, colSample, colStatus });
            foreach (GbtSemanticFieldDef f in _fields)
            {
                string title = f.Label + " (" + f.Key + ")";
                int row = _grid.Rows.Add(title, UnmappedLabel, "—", "—", "未绑定");
                _grid.Rows[row].Tag = f.Key;
            }
            _grid.CellValueChanged += delegate { if (!_updating) RefreshRowDetails(); };
            _grid.CurrentCellDirtyStateChanged += delegate
            {
                if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            Controls.Add(_grid);

            var btnReset = new Button { Text = "恢复推荐", Location = new Point(16, 512), Size = new Size(100, 32), UseVisualStyleBackColor = true };
            btnReset.Click += delegate { ApplyRecommended(); };
            Controls.Add(btnReset);

            var btnExport = new Button { Text = "另存为 JSON…", Location = new Point(544, 512), Size = new Size(124, 32), UseVisualStyleBackColor = true };
            btnExport.Click += OnExportClick;
            Controls.Add(btnExport);

            var btnCancel = new Button { Text = "取消", Location = new Point(676, 512), Size = new Size(88, 32), UseVisualStyleBackColor = true, DialogResult = DialogResult.Cancel };
            Controls.Add(btnCancel);
            CancelButton = btnCancel;
        }

        private List<string> UniqueBlockTags()
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (GbtAttributeSample a in _snapshot.Attributes)
            {
                if (!string.IsNullOrEmpty(a.Tag) && seen.Add(a.Tag)) list.Add(a.Tag);
            }
            return list;
        }

        private void ApplyRecommended()
        {
            _updating = true;
            try
            {
                foreach (DataGridViewRow row in _grid.Rows)
                {
                    string key = row.Tag as string;
                    GbtFieldBinding binding = _recommended == null ? null : _recommended.Find(key);
                    string target = (binding != null && !string.IsNullOrEmpty(binding.Tag)) ? binding.Tag : UnmappedLabel;
                    row.Cells[1].Value = target;
                }
            }
            finally
            {
                _updating = false;
            }
            RefreshRowDetails();
        }

        private void RefreshRowDetails()
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (DataGridViewRow row in _grid.Rows)
            {
                string tag = SelectedTag(row);
                if (string.IsNullOrEmpty(tag)) continue;
                int n;
                counts.TryGetValue(tag, out n);
                counts[tag] = n + 1;
            }

            int boundCount = 0, conflictCount = 0;
            foreach (DataGridViewRow row in _grid.Rows)
            {
                string key = row.Tag as string;
                string tag = SelectedTag(row);
                if (string.IsNullOrEmpty(tag))
                {
                    row.Cells[2].Value = "—";
                    row.Cells[3].Value = "—";
                    row.Cells[4].Value = "未绑定";
                    continue;
                }

                boundCount++;
                List<GbtAttributeSample> samples;
                GbtAttributeSample first = _samplesByTag.TryGetValue(tag, out samples) && samples.Count > 0 ? samples[0] : null;
                row.Cells[2].Value = first != null && !string.IsNullOrEmpty(first.Prompt) ? first.Prompt : "—";
                row.Cells[3].Value = first != null ? (first.SampleValue ?? "") : "—";

                bool dupSelection = counts[tag] > 1;
                if (dupSelection) conflictCount++;
                string status;
                if (dupSelection) status = "冲突(重复绑定)";
                else if (first != null && first.IsConstant) status = "常量(不可写)";
                else if (samples != null && samples.Count > 1) status = "块内重复Tag";
                else
                {
                    GbtFieldBinding rec = _recommended == null ? null : _recommended.Find(key);
                    if (rec != null && string.Equals(rec.Tag, tag, StringComparison.OrdinalIgnoreCase))
                        status = rec.Source == GbtAttributeMapping.SourcePrompt ? "已推荐" : "已匹配";
                    else
                        status = "已手选";
                }
                row.Cells[4].Value = status;
            }

            string summary = "共识别 " + _snapshot.Attributes.Count + " 个属性，当前已绑定 " + boundCount + " 项。";
            if (conflictCount > 0) summary += " 存在重复 Tag 绑定，请修正后再导出。";
            else if (_recommended != null && _recommended.Diagnostics.Count > 0) summary += " " + _recommended.Diagnostics[0];
            _lblDiagnostics.Text = summary;
        }

        private static string SelectedTag(DataGridViewRow row)
        {
            string val = row.Cells[1].Value as string;
            if (string.IsNullOrWhiteSpace(val) || val == UnmappedLabel) return null;
            return val.Trim();
        }

        private void OnExportClick(object sender, EventArgs e)
        {
            var bindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DataGridViewRow row in _grid.Rows)
            {
                string key = row.Tag as string;
                string tag = SelectedTag(row);
                if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(tag)) bindings[key] = tag;
            }

            string discipline = _cboDiscipline.SelectedIndex > 0 ? (_cboDiscipline.SelectedItem as string) : null;
            GbtMappingRule rule;
            string json, error;
            if (!GbtMappingWizardCore.TryBuildAndSerializeRule(
                _snapshot, _txtRuleId.Text, discipline, (int)_nudPriority.Value, bindings, _pack.CustomFields,
                out rule, out json, out error))
            {
                MessageBox.Show(this, error, "无法导出映射规则", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = "导出属性映射规则 JSON（不修改图纸与当前标准包）";
                dlg.Filter = "JSON 规则文件 (*.json)|*.json|所有文件 (*.*)|*.*";
                dlg.FileName = rule.Id + ".titleblocks.json";
                dlg.OverwritePrompt = true;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                if (GbtMappingWizardCore.IsPathInsideProtectedCache(dlg.FileName, _pack.SnapshotRoot, _cacheRoot))
                {
                    MessageBox.Show(this, "禁止导出到当前标准包缓存目录内，请选择其他本地文件夹。", "拒绝写入受保护目录",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                try
                {
                    File.WriteAllText(dlg.FileName, json, new UTF8Encoding(false));
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "保存规则文件失败：" + ex.Message, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                ExportedFilePath = dlg.FileName;
                ExportedRuleId = rule.Id;
                DialogResult = DialogResult.OK;
                Close();
            }
        }
    }
}
