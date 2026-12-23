using System;
using System.Collections.Generic;

namespace GbtTemplates
{
    /// <summary>V14-S4: one GBT-* layer definition (pure data; no CAD types).</summary>
    public sealed class GbtLayerSpec
    {
        public string Name { get; set; }
        /// <summary>AutoCAD Color Index (1-255).</summary>
        public short Aci { get; set; }
        public string Linetype { get; set; }
        /// <summary>Line weight in 0.01 mm (e.g. 50 = 0.50 mm), matching the CAD LineWeight enum values.</summary>
        public int LineWeightHundredthsMm { get; set; }
        public bool IsPlottable { get; set; }

        public GbtLayerSpec Clone()
        {
            return new GbtLayerSpec
            {
                Name = Name,
                Aci = Aci,
                Linetype = Linetype,
                LineWeightHundredthsMm = LineWeightHundredthsMm,
                IsPlottable = IsPlottable,
            };
        }
    }

    /// <summary>
    /// V14-S4 GBTLAYERS catalog: 8 common layers plus 2 add-on layers for 机械/建筑/结构/电气/给排水/暖通空调.
    /// Frame/title/symbol layers (GBT-图框, GBT-辅助, GBT-标题栏, GBT-符号) are owned by the drawing code and
    /// intentionally not defined here. Every accessor returns fresh clones.
    /// </summary>
    public static class GbtLayerCatalog
    {
        public const string Continuous = "Continuous";
        public const string Center = "CENTER";
        public const string Dashed = "DASHED";

        private static readonly string[] Reserved = { "GBT-图框", "GBT-辅助", "GBT-标题栏", "GBT-符号" };

        private static readonly GbtLayerSpec[] Common =
        {
            L("GBT-粗实线", 7, Continuous, 50, true),
            L("GBT-细实线", 2, Continuous, 25, true),
            L("GBT-中心线", 1, Center, 25, true),
            L("GBT-虚线", 3, Dashed, 25, true),
            L("GBT-标注", 4, Continuous, 25, true),
            L("GBT-文字", 7, Continuous, 25, true),
            L("GBT-填充", 8, Continuous, 18, true),
            L("GBT-构造线", 9, Continuous, 13, false),
        };

        private static readonly Dictionary<string, GbtLayerSpec[]> AddOns = new Dictionary<string, GbtLayerSpec[]>(StringComparer.Ordinal)
        {
            { "机械", new[] { L("GBT-机械-轮廓", 7, Continuous, 50, true), L("GBT-机械-隐藏线", 3, Dashed, 25, true) } },
            { "建筑", new[] { L("GBT-建筑-墙体", 7, Continuous, 50, true), L("GBT-建筑-门窗", 3, Continuous, 25, true) } },
            { "结构", new[] { L("GBT-结构-梁柱", 1, Continuous, 50, true), L("GBT-结构-钢筋", 6, Continuous, 35, true) } },
            { "电气", new[] { L("GBT-电气-线路", 1, Continuous, 25, true), L("GBT-电气-设备", 3, Continuous, 35, true) } },
            { "给排水", new[] { L("GBT-给排水-给水", 5, Continuous, 35, true), L("GBT-给排水-排水", 3, Continuous, 35, true) } },
            { "暖通空调", new[] { L("GBT-暖通-风管", 4, Continuous, 35, true), L("GBT-暖通-设备", 6, Continuous, 35, true) } },
        };

        /// <summary>Layer names owned elsewhere; never part of this catalog.</summary>
        public static IList<string> ReservedLayerNames { get { return Array.AsReadOnly(Reserved); } }

        /// <summary>Disciplines (by <see cref="DisciplineSpec.Name"/>) that have add-on layers.</summary>
        public static IList<string> DisciplinesWithAddOns
        {
            get { return new List<string>(AddOns.Keys).AsReadOnly(); }
        }

        /// <summary>Common layers of the active standard pack (builtin-gb: the 8 historical layers).</summary>
        public static List<GbtLayerSpec> GetCommonLayers()
        {
            GbtStandardPack pack = GbtPackRuntime.EffectivePack;
            return pack.IsBuiltin ? GetBuiltinCommonLayers() : pack.GetCommonLayers();
        }

        /// <summary>
        /// Common layers followed by the discipline add-ons of the active standard pack. The discipline is resolved
        /// through <see cref="GbtCatalog.GetDiscipline(string)"/>, so unknown names follow the catalog's fallback.
        /// </summary>
        public static List<GbtLayerSpec> GetLayers(string discipline)
        {
            GbtStandardPack pack = GbtPackRuntime.EffectivePack;
            if (!pack.IsBuiltin) return pack.GetLayers(discipline);
            return GetBuiltinLayers(GbtCatalog.GetDiscipline(discipline).Name);
        }

        /// <summary>V15-S1c: disciplines of the active pack that have add-on layers (pack discipline order).</summary>
        internal static string[] GetActiveDisciplinesWithAddOns()
        {
            GbtStandardPack pack = GbtPackRuntime.EffectivePack;
            return pack.IsBuiltin ? GetBuiltinDisciplinesWithAddOns() : pack.GetDisciplinesWithAddOns();
        }

        /// <summary>V15-S1a: builtin-gb baseline (fresh clones of the 8 common layers).</summary>
        internal static List<GbtLayerSpec> GetBuiltinCommonLayers()
        {
            return CloneAll(Common, null);
        }

        /// <summary>
        /// V15-S1a: builtin-gb baseline for an exact built-in discipline name (ordinal, no fallback):
        /// common layers plus its add-ons; unknown names get the common layers only.
        /// </summary>
        internal static List<GbtLayerSpec> GetBuiltinLayers(string discipline)
        {
            GbtLayerSpec[] extra;
            AddOns.TryGetValue(discipline ?? "", out extra);
            return CloneAll(Common, extra);
        }

        /// <summary>V15-S1a: built-in disciplines that have add-on layers, in built-in discipline order.</summary>
        internal static string[] GetBuiltinDisciplinesWithAddOns()
        {
            var names = new List<string>();
            foreach (DisciplineSpec d in GbtCatalog.Disciplines)
                if (AddOns.ContainsKey(d.Name)) names.Add(d.Name);
            return names.ToArray();
        }

        private static List<GbtLayerSpec> CloneAll(GbtLayerSpec[] first, GbtLayerSpec[] second)
        {
            var list = new List<GbtLayerSpec>(first.Length + (second != null ? second.Length : 0));
            foreach (GbtLayerSpec s in first) list.Add(s.Clone());
            if (second != null)
                foreach (GbtLayerSpec s in second) list.Add(s.Clone());
            return list;
        }

        private static GbtLayerSpec L(string name, short aci, string linetype, int lineWeight, bool plottable)
        {
            return new GbtLayerSpec { Name = name, Aci = aci, Linetype = linetype, LineWeightHundredthsMm = lineWeight, IsPlottable = plottable };
        }
    }
}
