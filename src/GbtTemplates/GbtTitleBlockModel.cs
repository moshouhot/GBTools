using System;
using System.Collections.Generic;
using System.Globalization;

namespace GbtTemplates
{
    /// <summary>One attribute slot of a title block: tag F01.., label/prompt, and the value to insert.</summary>
    public sealed class TitleBlockSlot
    {
        public string Tag;
        public string Label;
        public string Value;
        public bool IsDerivedScale;
    }

    /// <summary>
    /// CAD-free, deterministic title block field model (single source of truth for the block
    /// definition, the inserted attribute values and the dialog grid). Slot labels depend only on
    /// (discipline, layout); values are read only from keys valid for the current discipline, so
    /// stale keys left in <see cref="GbtSettings.Fields"/> by another discipline can never leak.
    /// The Apply* transitions are shared by GbtForm and the unit tests.
    /// </summary>
    public static class GbtTitleBlockModel
    {
        public const string LayoutGeneric = "工程通用";
        public const string LayoutGb4 = "GB四区";
        public const string ScaleLabel = "比例";
        public const string PaperLabel = "图幅";

        // GB四区 slot F01..F10: first candidate present in DisciplineSpec.Fields wins.
        private static readonly string[][] Gb4Candidates =
        {
            new[] { "设计", "测量" },
            new[] { "校对", "校核", "绘图" },
            new[] { "审核", "检查" },
            new[] { "批准", "审定" },
            new[] { "单位名称", "设计单位", "勘察单位", "测绘单位", "制造单位" },
            new[] { "工程名称", "项目名称", "产品名称", "矿山名称" },
            new[] { "图样名称", "图名" },
            new[] { "图样代号", "图号" },
            new[] { ScaleLabel },
            new[] { "日期" },
        };

        // Used when a discipline has none of the candidates (建筑 has neither 批准 nor 审定 → 审定).
        private static readonly string[] Gb4Fallbacks =
        {
            "设计", "校对", "审核", "审定", "单位名称", "工程名称", "图名", "图号", ScaleLabel, "日期"
        };

        public static string NormalizeLayout(string layout)
        {
            return layout == LayoutGb4 ? LayoutGb4 : LayoutGeneric;
        }

        public static string SlotTag(int index)
        {
            return "F" + (index + 1).ToString("00", CultureInfo.InvariantCulture);
        }

        /// <summary>Exact labels (in tag order F01..) of the slots of <paramref name="layout"/> for discipline <paramref name="d"/>.</summary>
        public static List<string> GetEditableFieldLabels(DisciplineSpec d, string layout)
        {
            if (d == null) d = ActiveDefaultDiscipline();
            var labels = new List<string>();
            if (NormalizeLayout(layout) == LayoutGeneric)
            {
                for (int i = 0; i < d.Fields.Length && i < GbtCatalog.FieldCount; i++) labels.Add(d.Fields[i]);
                return labels;
            }
            for (int i = 0; i < Gb4Candidates.Length; i++)
            {
                string label = Gb4Fallbacks[i];
                foreach (string c in Gb4Candidates[i])
                {
                    if (Array.IndexOf(d.Fields, c) >= 0) { label = c; break; }
                }
                labels.Add(label);
            }
            return labels;
        }

        /// <summary>All field keys valid for a discipline: its 12 generic fields plus extra GB四区 labels (e.g. 建筑 审定, 化工 比例).</summary>
        public static List<string> GetValidFieldLabels(DisciplineSpec d)
        {
            if (d == null) d = ActiveDefaultDiscipline();
            var labels = new List<string>(d.Fields);
            foreach (string label in GetEditableFieldLabels(d, LayoutGb4))
                if (!labels.Contains(label)) labels.Add(label);
            return labels;
        }

        /// <summary>Catalog defaults plus defaults for extra GB四区 slots (比例 = current scale, others empty).</summary>
        public static Dictionary<string, string> CreateDefaultFields(DisciplineSpec d, PaperSpec p, double scale)
        {
            if (d == null) d = ActiveDefaultDiscipline();
            if (p == null) p = GbtCatalog.Papers[0];
            Dictionary<string, string> fields = GbtCatalog.CreateDefaultFields(d, p, scale);
            foreach (string label in GetEditableFieldLabels(d, LayoutGb4))
                if (!fields.ContainsKey(label)) fields[label] = label == ScaleLabel ? GbtCatalog.FormatScale(scale) : "";
            return fields;
        }

        /// <summary>
        /// Resolves the title block slots for the current discipline + layout. Only keys valid for the
        /// current discipline are read; 比例 is always derived from <see cref="GbtSettings.Scale"/>.
        /// </summary>
        public static List<TitleBlockSlot> ResolveSlots(GbtSettings settings)
        {
            if (settings == null) throw new ArgumentNullException("settings");
            DisciplineSpec d = GbtCatalog.GetDiscipline(settings.Discipline);
            PaperSpec p = GbtCatalog.GetPaper(settings.Paper);
            List<string> labels = GetEditableFieldLabels(d, settings.TitleBlockLayout);
            Dictionary<string, string> defaults = null;
            var slots = new List<TitleBlockSlot>(labels.Count);
            for (int i = 0; i < labels.Count; i++)
            {
                string label = labels[i];
                bool derived = label == ScaleLabel;
                string value;
                if (derived)
                {
                    value = GbtCatalog.FormatScale(settings.Scale);
                }
                else if (settings.Fields == null || !settings.Fields.TryGetValue(label, out value) || value == null)
                {
                    if (defaults == null) defaults = CreateDefaultFields(d, p, settings.Scale);
                    if (!defaults.TryGetValue(label, out value) || value == null) value = "";
                }
                slots.Add(new TitleBlockSlot { Tag = SlotTag(i), Label = label, Value = value, IsDerivedScale = derived });
            }
            return slots;
        }

        /// <summary>Canonical block name GBT_TB_&lt;CODE&gt;_&lt;PAPER&gt;_T&lt;TENTH&gt;_GEN|GB4_v3 (a conflicting definition gets _1, _2, ... in GbtDrawing).</summary>
        public static string GetTitleBlockName(GbtSettings settings)
        {
            if (settings == null) throw new ArgumentNullException("settings");
            DisciplineSpec d = GbtCatalog.GetDiscipline(settings.Discipline);
            PaperSpec p = GbtCatalog.GetPaper(settings.Paper);
            int tenth = (int)Math.Round(Math.Max(1.5, settings.TitleTextHeight) * 10.0);
            string layoutCode = NormalizeLayout(settings.TitleBlockLayout) == LayoutGb4 ? "GB4" : "GEN";
            // CadKey == Name for the five base papers (historic names unchanged); extended papers use a
            // symbol-table safe key (A0+1/4 -> A0_P1_4) so no '/', '+' or '×' reaches the block name.
            string paperKey = string.IsNullOrEmpty(p.CadKey) ? p.Name : p.CadKey;
            return "GBT_TB_" + d.Code + "_" + paperKey + "_T" + tenth.ToString(CultureInfo.InvariantCulture) +
                "_" + layoutCode + "_v3";
        }

        public static string GetFieldsHeader(string layout)
        {
            return NormalizeLayout(layout) == LayoutGb4
                ? "标题栏内容（当前版式：GB四区 10 项；切回工程通用保留原 12 栏内容）"
                : "标题栏内容（当前版式：工程通用 12 项；“内容”列可直接编辑，插入后可双击块属性修改）";
        }

        // ------------------------------------------------------------------
        // State transitions (shared by GbtForm and tests)
        // ------------------------------------------------------------------

        /// <summary>
        /// Switches discipline: snapshots the old discipline's valid fields, rebuilds clean defaults for the
        /// new one, overlays only that discipline's own saved entries, refreshes 图幅/比例, optionally resets
        /// margins to the paper default and reloads the dim/title-text preset for (discipline, paper, scale).
        /// </summary>
        public static void ApplyDisciplineSwitch(GbtSettings s, string newDiscipline, bool resetMarginsToPaperDefault = true)
        {
            if (s == null) throw new ArgumentNullException("s");
            EnsureContainers(s);
            DisciplineSpec oldD = GbtCatalog.GetDiscipline(s.Discipline);
            DisciplineSpec newD = GbtCatalog.GetDiscipline(newDiscipline);
            PaperSpec p = GbtCatalog.GetPaper(s.Paper);
            s.Paper = p.Name;
            s.Scale = GbtValidation.NormalizeScale(s.Scale);

            s.DisciplineFields[oldD.Name] = ExtractValidFields(s.Fields, oldD);

            Dictionary<string, string> fields = CreateDefaultFields(newD, p, s.Scale);
            Dictionary<string, string> saved;
            if (s.DisciplineFields.TryGetValue(newD.Name, out saved) && saved != null)
            {
                foreach (KeyValuePair<string, string> kv in saved)
                    if (kv.Value != null && fields.ContainsKey(kv.Key)) fields[kv.Key] = kv.Value;
            }
            if (fields.ContainsKey(PaperLabel)) fields[PaperLabel] = p.Name;
            if (fields.ContainsKey(ScaleLabel)) fields[ScaleLabel] = GbtCatalog.FormatScale(s.Scale);

            s.Discipline = newD.Name;
            s.Fields = fields;
            if (resetMarginsToPaperDefault) ApplyPaperMargins(s, p);
            LoadDimPreset(s);
        }

        public static void ApplyPaperChange(GbtSettings s, string newPaper)
        {
            if (s == null) throw new ArgumentNullException("s");
            EnsureContainers(s);
            PaperSpec p = GbtCatalog.GetPaper(newPaper);
            s.Paper = p.Name;
            ApplyPaperMargins(s, p);
            if (IsValidLabel(s, PaperLabel)) s.Fields[PaperLabel] = p.Name;
            LoadDimPreset(s);
        }

        public static void ApplyScaleChange(GbtSettings s, double newScale)
        {
            if (s == null) throw new ArgumentNullException("s");
            EnsureContainers(s);
            s.Scale = GbtValidation.NormalizeScale(newScale);
            if (IsValidLabel(s, ScaleLabel)) s.Fields[ScaleLabel] = GbtCatalog.FormatScale(s.Scale);
        }

        public static void ApplyBindingMarginChange(GbtSettings s, bool bindingMargin)
        {
            if (s == null) throw new ArgumentNullException("s");
            s.BindingMargin = bindingMargin;
            ApplyPaperMargins(s, GbtCatalog.GetPaper(s.Paper));
        }

        /// <summary>Toggles the layout; all valid fields of both layouts are kept in <see cref="GbtSettings.Fields"/>.</summary>
        public static void ApplyLayoutChange(GbtSettings s, string layout)
        {
            if (s == null) throw new ArgumentNullException("s");
            s.TitleBlockLayout = NormalizeLayout(layout);
            EnsureFields(s);
        }

        /// <summary>Writes grid edits for keys valid for the current discipline only; 比例 stays synced to Scale.</summary>
        public static void CaptureFieldEdits(GbtSettings s, IEnumerable<KeyValuePair<string, string>> edits)
        {
            if (s == null) throw new ArgumentNullException("s");
            EnsureContainers(s);
            List<string> valid = GetValidFieldLabels(GbtCatalog.GetDiscipline(s.Discipline));
            if (edits != null)
            {
                foreach (KeyValuePair<string, string> kv in edits)
                    if (kv.Key != null && valid.Contains(kv.Key)) s.Fields[kv.Key] = kv.Value ?? "";
            }
            if (valid.Contains(ScaleLabel)) s.Fields[ScaleLabel] = GbtCatalog.FormatScale(s.Scale);
        }

        public static void ApplyPaperMargins(GbtSettings s, PaperSpec p)
        {
            if (s == null) throw new ArgumentNullException("s");
            if (p == null) p = GbtCatalog.GetPaper(s.Paper);
            if (s.BindingMargin)
            {
                s.MarginLeft = p.DefaultLeft;
                s.MarginRight = p.DefaultRight;
                s.MarginTop = p.DefaultTop;
                s.MarginBottom = p.DefaultBottom;
            }
            else
            {
                s.MarginLeft = p.NoBindingMargin;
                s.MarginRight = p.NoBindingMargin;
                s.MarginTop = p.NoBindingMargin;
                s.MarginBottom = p.NoBindingMargin;
            }
        }

        /// <summary>Loads dim variables and title text height for (discipline, paper, scale).</summary>
        public static void LoadDimPreset(GbtSettings s)
        {
            if (s == null) throw new ArgumentNullException("s");
            ApplyDimPreset(s, GbtCatalog.GetDimPreset(GbtCatalog.GetDiscipline(s.Discipline), GbtCatalog.GetPaper(s.Paper), s.Scale));
        }

        /// <summary>V15-S1c: writes <paramref name="preset"/> into the dim/title-text fields (fonts untouched, text horizontal).</summary>
        internal static void ApplyDimPreset(GbtSettings s, DimPreset preset)
        {
            if (s == null) throw new ArgumentNullException("s");
            if (preset == null) throw new ArgumentNullException("preset");
            s.DimTextHeight = preset.TextHeight;
            s.DimArrowSize = preset.ArrowSize;
            s.DimExtendBeyond = preset.ExtendBeyond;
            s.DimOffsetFromOrigin = preset.OffsetFromOrigin;
            s.DimTextGap = preset.TextGap;
            s.DimDecimals = preset.Decimals;
            s.DimTickSize = preset.TickSize;
            s.DimSuppressTrailingZeros = true; // GB preset default: DIMZIN = 8
            s.AlignDimTextWithDimensionLine = false; // V14-S4: GB preset keeps horizontal text (DIMTIH/DIMTOH = 1); font fields are preserved
            s.TitleTextHeight = preset.TextHeight;
            s.ApplyDimStyle = true;
        }

        /// <summary>Adds any missing/null valid field of the current discipline (never overwrites) and sanitizes DisciplineFields.</summary>
        public static void EnsureFields(GbtSettings s)
        {
            if (s == null) throw new ArgumentNullException("s");
            EnsureFields(s, GbtCatalog.GetDiscipline(s.Discipline));
        }

        /// <summary>
        /// V15-S1c: <see cref="EnsureFields(GbtSettings)"/> against an explicit discipline spec. A null spec (a
        /// discipline neither the active pack nor builtin-gb knows) only sanitizes the containers: no foreign
        /// defaults are ever injected into a profile that belongs to another pack.
        /// </summary>
        internal static void EnsureFields(GbtSettings s, DisciplineSpec d)
        {
            if (s == null) throw new ArgumentNullException("s");
            EnsureContainers(s);
            if (d != null)
            {
                Dictionary<string, string> defaults = CreateDefaultFields(d, GbtCatalog.GetPaper(s.Paper), s.Scale);
                foreach (KeyValuePair<string, string> kv in defaults)
                {
                    string existing;
                    if (!s.Fields.TryGetValue(kv.Key, out existing) || existing == null) s.Fields[kv.Key] = kv.Value;
                }
            }
            s.DisciplineFields = CloneDisciplineFields(s.DisciplineFields);
        }

        /// <summary>
        /// Legacy (v1.x) files could carry stale keys of a previously selected discipline in Fields
        /// (e.g. 化工 审定 left behind on 建筑). v1.x only ever edited the discipline's 12 catalog fields,
        /// so for SettingsVersion &lt; current every other key is dropped; then the version is upgraded.
        /// </summary>
        public static void SanitizeLegacyFields(GbtSettings s)
        {
            if (s == null) throw new ArgumentNullException("s");
            if (s.SettingsVersion < GbtSettings.CurrentSettingsVersion && s.Fields != null)
            {
                var kept = new Dictionary<string, string>(StringComparer.Ordinal);
                // v1.x files only ever held builtin-gb disciplines: sanitize against builtin-gb, whatever pack is active.
                foreach (string label in GetBuiltinDiscipline(s.Discipline).Fields)
                {
                    string value;
                    if (s.Fields.TryGetValue(label, out value) && value != null) kept[label] = value;
                }
                s.Fields = kept;
            }
            s.DisciplineFields = CloneDisciplineFields(s.DisciplineFields);
            if (s.SettingsVersion < GbtSettings.CurrentSettingsVersion) s.SettingsVersion = GbtSettings.CurrentSettingsVersion;
        }

        /// <summary>Deep, ordinal copy that drops null inner dictionaries and null values.</summary>
        public static Dictionary<string, Dictionary<string, string>> CloneDisciplineFields(
            Dictionary<string, Dictionary<string, string>> source)
        {
            var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            if (source == null) return result;
            foreach (KeyValuePair<string, Dictionary<string, string>> kv in source)
            {
                if (kv.Value == null) continue;
                var inner = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, string> f in kv.Value)
                    if (f.Value != null) inner[f.Key] = f.Value;
                result[kv.Key] = inner;
            }
            return result;
        }

        /// <summary>builtin-gb lookup (case-insensitive, historical 机械 fallback) independent of the active pack.</summary>
        private static DisciplineSpec GetBuiltinDiscipline(string name)
        {
            DisciplineSpec[] builtin = GbtCatalog.GetBuiltinDisciplines();
            foreach (DisciplineSpec d in builtin)
                if (string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) return d;
            return builtin[0];
        }

        /// <summary>V15-S1c: fallback spec when a caller passes null: the active pack's default discipline.</summary>
        private static DisciplineSpec ActiveDefaultDiscipline()
        {
            return GbtCatalog.GetDiscipline(GbtPackRuntime.EffectivePack.Manifest.DefaultDiscipline);
        }

        private static Dictionary<string, string> ExtractValidFields(Dictionary<string, string> fields, DisciplineSpec d)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (fields == null) return result;
            foreach (string label in GetValidFieldLabels(d))
            {
                string value;
                if (fields.TryGetValue(label, out value) && value != null) result[label] = value;
            }
            return result;
        }

        private static bool IsValidLabel(GbtSettings s, string label)
        {
            return GetValidFieldLabels(GbtCatalog.GetDiscipline(s.Discipline)).Contains(label);
        }

        private static void EnsureContainers(GbtSettings s)
        {
            if (s.Fields == null) s.Fields = new Dictionary<string, string>(StringComparer.Ordinal);
            if (s.DisciplineFields == null)
                s.DisciplineFields = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        }
    }
}
