using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace GbtTemplates
{
    public sealed class PaperSpec
    {
        public string Name;
        public double Width;
        public double Height;
        public double DefaultLeft;
        public double DefaultRight;
        public double DefaultTop;
        public double DefaultBottom;
        public double NoBindingMargin;
        public double BaseTextHeight;
        /// <summary>Name of the base paper (one of <see cref="GbtCatalog.Papers"/>) whose dim style this paper inherits.</summary>
        public string BasePaper;
        /// <summary>CAD symbol-table safe identifier (no '/', '+', '×'); equals Name for the five base papers.</summary>
        public string CadKey;
    }

    public sealed class DisciplineSpec
    {
        public string Name;
        public string Code;
        public string[] Fields;
        public int Decimals;
        public double TextFactor;
        public bool UseSlashTicks;
    }

    public sealed class SymbolSpec
    {
        public string Key;
        public string Name;
        public string Group;
    }

    public sealed class DimPreset
    {
        public double TextHeight;
        public double ArrowSize;
        public double ExtendBeyond;
        public double OffsetFromOrigin;
        public double TextGap;
        public int Decimals;
        public double Scale;
        public double TickSize;
    }

    /// <summary>
    /// Built-in, offline GB-oriented catalog.  All dimensions are millimetres at
    /// 1:1 print size.  "Scale" is the denominator N of a 1:N frame: geometry
    /// and text get N times larger in model space and are plotted at 1:N.
    /// </summary>
    public static class GbtCatalog
    {
        public const int FieldCount = 12;
        public const double TitleBlockWidth = 180.0;
        public const double TitleBlockHeight = 56.0;

        public static readonly PaperSpec[] Papers =
        {
            new PaperSpec { Name = "A4", Width = 297, Height = 210, DefaultLeft = 25, DefaultRight = 5, DefaultTop = 5, DefaultBottom = 5, NoBindingMargin = 10, BaseTextHeight = 2.5, BasePaper = "A4", CadKey = "A4" },
            new PaperSpec { Name = "A3", Width = 420, Height = 297, DefaultLeft = 25, DefaultRight = 5, DefaultTop = 5, DefaultBottom = 5, NoBindingMargin = 10, BaseTextHeight = 2.8, BasePaper = "A3", CadKey = "A3" },
            new PaperSpec { Name = "A2", Width = 594, Height = 420, DefaultLeft = 25, DefaultRight = 10, DefaultTop = 10, DefaultBottom = 10, NoBindingMargin = 10, BaseTextHeight = 3.0, BasePaper = "A2", CadKey = "A2" },
            new PaperSpec { Name = "A1", Width = 841, Height = 594, DefaultLeft = 25, DefaultRight = 10, DefaultTop = 10, DefaultBottom = 10, NoBindingMargin = 20, BaseTextHeight = 3.5, BasePaper = "A1", CadKey = "A1" },
            new PaperSpec { Name = "A0", Width = 1189, Height = 841, DefaultLeft = 25, DefaultRight = 10, DefaultTop = 10, DefaultBottom = 10, NoBindingMargin = 20, BaseTextHeight = 4.0, BasePaper = "A0", CadKey = "A0" },
        };

        /// <summary>
        /// Every paper selectable for a frame: the five <see cref="Papers"/> (same instances, same order)
        /// followed by the extended sizes. Millimetre values are the tabulated integers of GB/T 14689
        /// (A3×n / A4×n) and GB/T 50001 long-edge extensions (A0+1/4 ...); they are NOT derived by
        /// multiplying base sizes (A3×4 = 1189, A0+1/2 = 1783, A1+1/2 = 1261). GBTBUILD and the base
        /// self-test keep iterating <see cref="Papers"/> only.
        /// </summary>
        public static readonly PaperSpec[] FramePapers = BuildFramePapers();

        /// <summary>Project-recommended scale denominators for smart box-fit (not an exhaustive GB list).</summary>
        public static readonly double[] RecommendedScales = { 1, 2, 2.5, 5, 10, 20, 25, 50, 100, 200, 500, 1000 };

        private static PaperSpec[] BuildFramePapers()
        {
            var extended = new[]
            {
                new PaperSpec { Name = "A0+1/4", Width = 1486, Height = 841, BasePaper = "A0", CadKey = "A0_P1_4", DefaultLeft = 25, DefaultRight = 10, DefaultTop = 10, DefaultBottom = 10, NoBindingMargin = 20, BaseTextHeight = 4.0 },
                new PaperSpec { Name = "A0+1/2", Width = 1783, Height = 841, BasePaper = "A0", CadKey = "A0_P1_2", DefaultLeft = 25, DefaultRight = 10, DefaultTop = 10, DefaultBottom = 10, NoBindingMargin = 20, BaseTextHeight = 4.0 },
                new PaperSpec { Name = "A1+1/4", Width = 1051, Height = 594, BasePaper = "A1", CadKey = "A1_P1_4", DefaultLeft = 25, DefaultRight = 10, DefaultTop = 10, DefaultBottom = 10, NoBindingMargin = 20, BaseTextHeight = 3.5 },
                new PaperSpec { Name = "A1+1/2", Width = 1261, Height = 594, BasePaper = "A1", CadKey = "A1_P1_2", DefaultLeft = 25, DefaultRight = 10, DefaultTop = 10, DefaultBottom = 10, NoBindingMargin = 20, BaseTextHeight = 3.5 },
                new PaperSpec { Name = "A2+1/2", Width = 891, Height = 420, BasePaper = "A2", CadKey = "A2_P1_2", DefaultLeft = 25, DefaultRight = 10, DefaultTop = 10, DefaultBottom = 10, NoBindingMargin = 10, BaseTextHeight = 3.0 },
                new PaperSpec { Name = "A3×3", Width = 891, Height = 420, BasePaper = "A2", CadKey = "A3_X3", DefaultLeft = 25, DefaultRight = 10, DefaultTop = 10, DefaultBottom = 10, NoBindingMargin = 10, BaseTextHeight = 3.0 },
                new PaperSpec { Name = "A3×4", Width = 1189, Height = 420, BasePaper = "A2", CadKey = "A3_X4", DefaultLeft = 25, DefaultRight = 10, DefaultTop = 10, DefaultBottom = 10, NoBindingMargin = 10, BaseTextHeight = 3.0 },
                new PaperSpec { Name = "A4×3", Width = 630, Height = 297, BasePaper = "A3", CadKey = "A4_X3", DefaultLeft = 25, DefaultRight = 5, DefaultTop = 5, DefaultBottom = 5, NoBindingMargin = 10, BaseTextHeight = 2.8 },
                new PaperSpec { Name = "A4×4", Width = 841, Height = 297, BasePaper = "A3", CadKey = "A4_X4", DefaultLeft = 25, DefaultRight = 5, DefaultTop = 5, DefaultBottom = 5, NoBindingMargin = 10, BaseTextHeight = 2.8 },
                new PaperSpec { Name = "A4×5", Width = 1051, Height = 297, BasePaper = "A3", CadKey = "A4_X5", DefaultLeft = 25, DefaultRight = 5, DefaultTop = 5, DefaultBottom = 5, NoBindingMargin = 10, BaseTextHeight = 2.8 },
            };
            var all = new PaperSpec[Papers.Length + extended.Length];
            Array.Copy(Papers, all, Papers.Length);
            Array.Copy(extended, 0, all, Papers.Length, extended.Length);
            return all;
        }

        static GbtCatalog()
        {
            // GB/T 14689 / GB/T 50001: building and civil drafting commonly uses
            // 45-degree slash ticks; mechanical/chemical/electrical use arrows.
            var slash = new HashSet<string>(StringComparer.Ordinal)
            {
                "土木", "建筑", "结构", "给排水", "暖通空调", "消防", "市政道路",
                "桥梁", "隧道", "轨道交通", "水利水电", "岩土勘察", "园林景观",
                "室内装饰", "装配式"
            };
            foreach (DisciplineSpec d in Disciplines) d.UseSlashTicks = slash.Contains(d.Name);
        }

        public static readonly DisciplineSpec[] Disciplines =
        {
            new DisciplineSpec
            {
                Name = "机械", Code = "MECH", Decimals = 2, TextFactor = 1.0,
                Fields = new[] { "工程名称", "图样名称", "图样代号", "材料标记", "比例", "图幅", "设计", "校对", "审核", "批准", "日期", "单位名称" }
            },
            new DisciplineSpec
            {
                Name = "土木", Code = "CIVIL", Decimals = 0, TextFactor = 1.05,
                Fields = new[] { "工程名称", "子项名称", "图名", "图号", "专业", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "建筑", Code = "ARCH", Decimals = 0, TextFactor = 1.05,
                Fields = new[] { "工程名称", "子项名称", "图名", "图号", "专业", "阶段", "比例", "设计", "校对", "审核", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "化工", Code = "CHEM", Decimals = 1, TextFactor = 0.95,
                Fields = new[] { "项目名称", "装置/车间", "图名", "图号", "设备名称", "规格/型号", "设计", "校核", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "电气", Code = "ELEC", Decimals = 1, TextFactor = 1.0,
                Fields = new[] { "工程名称", "子项名称", "图名", "图号", "专业", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "通用", Code = "GEN", Decimals = 2, TextFactor = 1.0,
                Fields = new[] { "工程名称", "图名", "图号", "比例", "图幅", "版次", "设计", "校对", "审核", "批准", "日期", "单位名称" }
            },
            new DisciplineSpec
            {
                Name = "结构", Code = "STRUCT", Decimals = 0, TextFactor = 1.05,
                Fields = new[] { "工程名称", "子项名称", "图名", "图号", "专业", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "给排水", Code = "PLUMB", Decimals = 0, TextFactor = 1.0,
                Fields = new[] { "工程名称", "子项名称", "图名", "图号", "系统/专业", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "暖通空调", Code = "HVAC", Decimals = 0, TextFactor = 1.0,
                Fields = new[] { "工程名称", "子项名称", "图名", "图号", "系统/专业", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "消防", Code = "FIRE", Decimals = 0, TextFactor = 0.95,
                Fields = new[] { "工程名称", "子项名称", "图名", "图号", "系统", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "市政道路", Code = "ROAD", Decimals = 0, TextFactor = 1.0,
                Fields = new[] { "工程名称", "道路名称", "图名", "图号", "专业", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "桥梁", Code = "BRIDGE", Decimals = 0, TextFactor = 1.05,
                Fields = new[] { "工程名称", "桥梁名称", "图名", "图号", "专业", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "隧道", Code = "TUNNEL", Decimals = 0, TextFactor = 1.05,
                Fields = new[] { "工程名称", "隧道名称", "图名", "图号", "专业", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "轨道交通", Code = "RAIL", Decimals = 0, TextFactor = 1.0,
                Fields = new[] { "工程名称", "子项名称", "图名", "图号", "专业", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "水利水电", Code = "HYDRO", Decimals = 0, TextFactor = 1.0,
                Fields = new[] { "工程名称", "子项名称", "图名", "图号", "专业", "比例", "设计", "校核", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "岩土勘察", Code = "GEO", Decimals = 0, TextFactor = 1.0,
                Fields = new[] { "工程名称", "勘察阶段", "图名", "图号", "专业", "比例", "设计", "校核", "审核", "审定", "日期", "勘察单位" }
            },
            new DisciplineSpec
            {
                Name = "测绘", Code = "SURVEY", Decimals = 3, TextFactor = 0.95,
                Fields = new[] { "工程名称", "测区名称", "图名", "图号", "专业", "比例", "测量", "绘图", "检查", "审定", "日期", "测绘单位" }
            },
            new DisciplineSpec
            {
                Name = "通信", Code = "COMM", Decimals = 1, TextFactor = 0.95,
                Fields = new[] { "工程名称", "子项名称", "图名", "图号", "专业", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "自控仪表", Code = "CTRL", Decimals = 1, TextFactor = 0.95,
                Fields = new[] { "工程名称", "装置/车间", "图名", "图号", "专业", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "电力", Code = "POWER", Decimals = 1, TextFactor = 1.0,
                Fields = new[] { "工程名称", "子项名称", "图名", "图号", "专业", "阶段", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "工艺管道", Code = "PIPE", Decimals = 1, TextFactor = 0.95,
                Fields = new[] { "工程名称", "装置/工段", "图名", "图号", "管道号", "比例", "设计", "校核", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "石油天然气", Code = "OILGAS", Decimals = 1, TextFactor = 1.0,
                Fields = new[] { "项目名称", "装置/站场", "图名", "图号", "专业", "比例", "设计", "校核", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "压力容器", Code = "VESSEL", Decimals = 1, TextFactor = 1.0,
                Fields = new[] { "产品名称", "设备位号", "图样名称", "图样代号", "材料标记", "比例", "设计", "校核", "审核", "批准", "日期", "制造单位" }
            },
            new DisciplineSpec
            {
                Name = "钢结构", Code = "STEEL", Decimals = 0, TextFactor = 1.05,
                Fields = new[] { "工程名称", "子项名称", "图名", "图号", "专业", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "冶金", Code = "METAL", Decimals = 0, TextFactor = 1.0,
                Fields = new[] { "项目名称", "车间/工段", "图名", "图号", "专业", "比例", "设计", "校核", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "矿山", Code = "MINE", Decimals = 0, TextFactor = 1.0,
                Fields = new[] { "矿山名称", "子项名称", "图名", "图号", "专业", "比例", "设计", "校核", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "环境工程", Code = "ENV", Decimals = 1, TextFactor = 0.95,
                Fields = new[] { "项目名称", "装置/车间", "图名", "图号", "专业", "比例", "设计", "校核", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "园林景观", Code = "LAND", Decimals = 0, TextFactor = 1.0,
                Fields = new[] { "工程名称", "子项名称", "图名", "图号", "专业", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "室内装饰", Code = "INTERIOR", Decimals = 0, TextFactor = 1.0,
                Fields = new[] { "工程名称", "空间名称", "图名", "图号", "专业", "比例", "设计", "绘图", "审核", "审定", "日期", "设计单位" }
            },
            new DisciplineSpec
            {
                Name = "装配式", Code = "PREFAB", Decimals = 0, TextFactor = 1.0,
                Fields = new[] { "工程名称", "子项名称", "图名", "图号", "专业", "比例", "设计", "校对", "审核", "审定", "日期", "设计单位" }
            },
        };

        public static readonly SymbolSpec[] Symbols =
        {
            new SymbolSpec { Key = "index",      Name = "索引符号（详图编号 / 图纸编号）", Group = "通用" },
            new SymbolSpec { Key = "elevation",  Name = "标高符号 ±0.000",                Group = "通用" },
            new SymbolSpec { Key = "datum",      Name = "基准符号 A",                    Group = "机械" },
            new SymbolSpec { Key = "roughness",  Name = "表面粗糙度 Ra 3.2",              Group = "机械" },
            new SymbolSpec { Key = "tolerance",  Name = "形位公差框格 ⊥ 0.02 A",           Group = "机械" },
            new SymbolSpec { Key = "section",    Name = "剖切符号",                        Group = "通用" },
            new SymbolSpec { Key = "coord",      Name = "坐标标注 X / Y",                 Group = "土木" },
            new SymbolSpec { Key = "north",      Name = "指北针 N",                        Group = "建筑" },
            new SymbolSpec { Key = "axis",       Name = "轴号 1",                         Group = "建筑" },
            new SymbolSpec { Key = "equip_tag",  Name = "设备位号 V-101",                 Group = "化工" },
            new SymbolSpec { Key = "flow",       Name = "物料流向箭头",                    Group = "化工" },
            new SymbolSpec { Key = "valve",      Name = "阀门符号",                        Group = "化工" },
            new SymbolSpec { Key = "ground",     Name = "接地符号",                        Group = "电气" },
            new SymbolSpec { Key = "lamp",       Name = "灯具符号",                        Group = "电气" },
            new SymbolSpec { Key = "switch",     Name = "单极开关",                        Group = "电气" },
            new SymbolSpec { Key = "weld",       Name = "焊缝符号（角焊缝 6）",             Group = "机械" },
            new SymbolSpec { Key = "breakline",  Name = "折断线",                          Group = "通用" },
            new SymbolSpec { Key = "centerline", Name = "中心线符号",                      Group = "通用" },
            new SymbolSpec { Key = "manhole",    Name = "检查井",                          Group = "给排水" },
            new SymbolSpec { Key = "hydrant",    Name = "消火栓",                          Group = "消防" },
            new SymbolSpec { Key = "sprinkler",  Name = "喷淋头",                          Group = "消防" },
            new SymbolSpec { Key = "air_outlet", Name = "风口",                            Group = "暖通空调" },
            new SymbolSpec { Key = "fan",        Name = "风机",                            Group = "暖通空调" },
            new SymbolSpec { Key = "pump",       Name = "水泵",                            Group = "给排水" },
            new SymbolSpec { Key = "instrument", Name = "仪表位号 PI-101",                 Group = "自控仪表" },
            new SymbolSpec { Key = "socket",     Name = "插座",                            Group = "电气" },
            new SymbolSpec { Key = "distribution_box", Name = "配电箱",                    Group = "电气" },
            new SymbolSpec { Key = "water_level", Name = "水位符号",                       Group = "水利水电" },
            new SymbolSpec { Key = "slope",      Name = "坡度符号",                        Group = "市政道路" },
            new SymbolSpec { Key = "tree",       Name = "乔木符号",                        Group = "园林景观" },
            new SymbolSpec { Key = "shrub",      Name = "灌木符号",                        Group = "园林景观" },
            new SymbolSpec { Key = "nozzle",     Name = "管口 N1",                         Group = "压力容器" },
            new SymbolSpec { Key = "survey_point", Name = "测量控制点 K1",                 Group = "测绘" },
            new SymbolSpec { Key = "pile",       Name = "桩位 1",                          Group = "岩土勘察" },
        };

        /// <summary>
        /// Resolves a frame paper (base or extended). Unknown names fall back to A4 (historic behaviour);
        /// extended names are preserved instead of being reverted to A4.
        /// </summary>
        public static PaperSpec GetPaper(string name)
        {
            return GetFramePaper(name);
        }

        /// <summary>
        /// Strict lookup in <see cref="FramePapers"/>: trims whitespace, ignores case, accepts ASCII x/X for ×
        /// and the GB/T 14689 third-choice aliases A2×3 (= A1+1/2) and A1×3 (= A0+1/2). No expression parsing.
        /// </summary>
        public static bool TryGetFramePaper(string name, out PaperSpec paper)
        {
            paper = null;
            if (name == null) return false;
            string key = name.Trim();
            if (key.Length == 0) return false;
            key = key.Replace('x', '×').Replace('X', '×');

            if (string.Equals(key, "A2×3", StringComparison.OrdinalIgnoreCase)) key = "A1+1/2";
            else if (string.Equals(key, "A1×3", StringComparison.OrdinalIgnoreCase)) key = "A0+1/2";

            foreach (PaperSpec p in FramePapers)
            {
                if (string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase))
                {
                    paper = p;
                    return true;
                }
            }
            return false;
        }

        /// <summary><see cref="TryGetFramePaper"/> with the historic A4 fallback for unknown/empty names.</summary>
        public static PaperSpec GetFramePaper(string name)
        {
            PaperSpec p;
            return TryGetFramePaper(name, out p) ? p : Papers[0];
        }

        /// <summary>Base paper (strictly one of <see cref="Papers"/>, non-recursive); null/unknown → A4.</summary>
        public static PaperSpec GetBasePaper(PaperSpec paper)
        {
            if (paper == null) return Papers[0];
            string baseName = string.IsNullOrEmpty(paper.BasePaper) ? paper.Name : paper.BasePaper;
            foreach (PaperSpec p in Papers)
                if (string.Equals(p.Name, baseName, StringComparison.OrdinalIgnoreCase)) return p;
            return Papers[0];
        }

        public static bool IsBasePaper(PaperSpec paper)
        {
            return paper != null && string.Equals(paper.BasePaper, paper.Name, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Case-insensitive discipline lookup in the active standard pack. builtin-gb: the historical
        /// <see cref="Disciplines"/> instances with the 机械 fallback; external packs: the pack's disciplines with
        /// its default-discipline fallback.
        /// </summary>
        public static DisciplineSpec GetDiscipline(string name)
        {
            GbtStandardPack pack = GbtPackRuntime.EffectivePack;
            DisciplineSpec[] list = pack.IsBuiltin ? Disciplines : GetPackDisciplines(pack);
            foreach (DisciplineSpec d in list)
                if (string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) return d;
            if (!pack.IsBuiltin)
                foreach (DisciplineSpec d in list)
                    if (string.Equals(d.Name, pack.Manifest.DefaultDiscipline, StringComparison.OrdinalIgnoreCase)) return d;
            return list[0];
        }

        // ------------------------------------------------------------------ V15-S1c active-pack views

        // Stable per-pack discipline instances so repeated lookups under one external pack return the same objects
        // (UI lists compare by reference). Weak keys: dropped packs are collected with their table entries.
        private static readonly ConditionalWeakTable<GbtStandardPack, DisciplineSpec[]> PackDisciplines =
            new ConditionalWeakTable<GbtStandardPack, DisciplineSpec[]>();

        private static DisciplineSpec[] GetPackDisciplines(GbtStandardPack pack)
        {
            return PackDisciplines.GetValue(pack, p => p.GetDisciplines());
        }

        /// <summary>V15-S1c: disciplines of the active pack (builtin-gb: the <see cref="Disciplines"/> instances).</summary>
        internal static DisciplineSpec[] GetActiveDisciplines()
        {
            GbtStandardPack pack = GbtPackRuntime.EffectivePack;
            return (DisciplineSpec[])(pack.IsBuiltin ? Disciplines : GetPackDisciplines(pack)).Clone();
        }

        /// <summary>V15-S1c: base papers of the active pack, as the identical <see cref="Papers"/> instances.</summary>
        internal static PaperSpec[] GetActivePapers()
        {
            GbtStandardPack pack = GbtPackRuntime.EffectivePack;
            return pack.IsBuiltin ? (PaperSpec[])Papers.Clone() : MapToCatalog(pack.SupportedPapers, Papers);
        }

        /// <summary>
        /// V15-S1c: frame papers of the active pack, as the identical <see cref="FramePapers"/> instances
        /// (callers rely on <c>Array.IndexOf(FramePapers, p)</c>).
        /// </summary>
        internal static PaperSpec[] GetActiveFramePapers()
        {
            GbtStandardPack pack = GbtPackRuntime.EffectivePack;
            return pack.IsBuiltin ? (PaperSpec[])FramePapers.Clone() : MapToCatalog(pack.SupportedFramePapers, FramePapers);
        }

        /// <summary>V15-S1c: recommended scale denominators of the active pack (fresh copy).</summary>
        internal static double[] GetActiveRecommendedScales()
        {
            GbtStandardPack pack = GbtPackRuntime.EffectivePack;
            double[] scales = pack.IsBuiltin ? (double[])RecommendedScales.Clone() : pack.RecommendedScales;
            return scales.Length > 0 ? scales : (double[])RecommendedScales.Clone();
        }

        /// <summary>Maps pack papers (clones) back onto the catalog instances by name; an empty result falls back to the catalog.</summary>
        private static PaperSpec[] MapToCatalog(PaperSpec[] packPapers, PaperSpec[] catalog)
        {
            var list = new List<PaperSpec>();
            foreach (PaperSpec p in packPapers)
            {
                PaperSpec match = null;
                foreach (PaperSpec c in catalog)
                    if (string.Equals(c.Name, p.Name, StringComparison.OrdinalIgnoreCase)) { match = c; break; }
                if (match != null && !list.Contains(match)) list.Add(match);
            }
            return list.Count > 0 ? list.ToArray() : (PaperSpec[])catalog.Clone();
        }

        public static SymbolSpec GetSymbol(string key)
        {
            foreach (SymbolSpec s in Symbols)
                if (string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase)) return s;
            return Symbols[0];
        }

        public static string FormatScale(double denominator)
        {
            // Same normalization as GbtSettings.Normalize(): parse → format → parse is exact.
            denominator = GbtValidation.NormalizeScale(denominator);
            return "1:" + denominator.ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Accepts "1:N", "1：N" or bare "N" (invariant culture). N must be finite and within
        /// [0.001, 100000]; it is rounded to 3 decimals (AwayFromZero).
        /// </summary>
        public static bool TryParseScale(string text, out double denominator, out string error)
        {
            denominator = 0;
            error = null;
            string t = text == null ? "" : text.Trim().Replace('：', ':');
            if (t.Length == 0)
            {
                error = "比例不能为空，请输入如 1:50 的比例。";
                return false;
            }

            string number = t;
            int colon = t.IndexOf(':');
            if (colon >= 0)
            {
                if (t.IndexOf(':', colon + 1) >= 0)
                {
                    error = "比例只能包含一个冒号，例如 1:50。";
                    return false;
                }
                if (t.Substring(0, colon).Trim() != "1")
                {
                    error = "比例冒号左侧必须为 1，例如 1:50。";
                    return false;
                }
                number = t.Substring(colon + 1).Trim();
            }

            // Parse as decimal so text midpoints such as 1.0005 round AwayFromZero exactly.
            const NumberStyles styles = NumberStyles.AllowDecimalPoint;
            const string rangeError = "比例分母必须在 0.001 到 100000 之间。";
            decimal value;
            if (!decimal.TryParse(number, styles, CultureInfo.InvariantCulture, out value))
            {
                // decimal overflow (too many digits) is a range error, anything else is bad syntax.
                double huge;
                error = double.TryParse(number, styles, CultureInfo.InvariantCulture, out huge) && huge > 0
                    ? rangeError
                    : "比例分母不是有效的正数：" + text.Trim();
                return false;
            }
            if (value < GbtValidation.ScaleMinDecimal || value > GbtValidation.ScaleMaxDecimal)
            {
                error = rangeError;
                return false;
            }
            denominator = GbtValidation.RoundScale(value);
            return true;
        }

        /// <summary>Lenient wrapper kept for non-UI callers: invalid text yields 1.</summary>
        public static double ParseScale(string text)
        {
            double value;
            string error;
            return TryParseScale(text, out value, out error) ? value : 1;
        }

        /// <summary>Dim preset of the active standard pack (builtin-gb: the historical formula, unchanged).</summary>
        public static DimPreset GetDimPreset(DisciplineSpec discipline, PaperSpec paper, double scale)
        {
            GbtStandardPack pack = GbtPackRuntime.EffectivePack;
            if (pack.IsBuiltin) return GetBuiltinDimPreset(discipline, paper, scale);
            return pack.GetDimPreset(discipline, paper, scale);
        }

        // V15-S1a: default dim ratios of the built-in formula (shared with standard packs, never copied).
        internal const double DefaultDimexeRatio = 0.6;
        internal const double DefaultDimexoRatio = 0.5;
        internal const double DefaultDimgapRatio = 0.35;
        internal const double DefaultTickRatio = 0.7;

        /// <summary>V15-S1a: the historical built-in dim formula (builtin-gb baseline).</summary>
        internal static DimPreset GetBuiltinDimPreset(DisciplineSpec discipline, PaperSpec paper, double scale)
        {
            return ComputeDimPreset(discipline, paper, scale, null, null,
                DefaultDimexeRatio, DefaultDimexoRatio, DefaultDimgapRatio, DefaultTickRatio, null);
        }

        /// <summary>
        /// Single dim formula. Null <paramref name="textHeightScale"/>/<paramref name="arrowScale"/>/<paramref name="decimals"/>
        /// keep the exact historical expressions (no extra rounding pass), so builtin results never drift.
        /// </summary>
        internal static DimPreset ComputeDimPreset(DisciplineSpec discipline, PaperSpec paper, double scale,
            double? textHeightScale, double? arrowScale, double dimexeRatio, double dimexoRatio,
            double dimgapRatio, double tickRatio, int? decimals)
        {
            double text = textHeightScale.HasValue
                ? Math.Round(paper.BaseTextHeight * discipline.TextFactor * textHeightScale.Value, 1)
                : Math.Round(paper.BaseTextHeight * discipline.TextFactor, 1);
            if (text < 2.5) text = 2.5;
            return new DimPreset
            {
                TextHeight = text,
                ArrowSize = arrowScale.HasValue ? Math.Round(text * arrowScale.Value, 1) : text,
                ExtendBeyond = Math.Round(text * dimexeRatio, 1),
                OffsetFromOrigin = Math.Round(text * dimexoRatio, 1),
                TextGap = Math.Round(text * dimgapRatio, 1),
                Decimals = decimals.HasValue ? decimals.Value : discipline.Decimals,
                Scale = scale > 0 ? scale : 1,
                TickSize = discipline.UseSlashTicks ? Math.Round(text * tickRatio, 1) : 0,
            };
        }

        /// <summary>V15-S1a: deep copies of the post-static-constructor built-in disciplines (UseSlashTicks resolved).</summary>
        internal static DisciplineSpec[] GetBuiltinDisciplines()
        {
            var copy = new DisciplineSpec[Disciplines.Length];
            for (int i = 0; i < Disciplines.Length; i++) copy[i] = CloneDiscipline(Disciplines[i]);
            return copy;
        }

        internal static DisciplineSpec CloneDiscipline(DisciplineSpec d)
        {
            if (d == null) return null;
            return new DisciplineSpec
            {
                Name = d.Name,
                Code = d.Code,
                Fields = d.Fields == null ? null : (string[])d.Fields.Clone(),
                Decimals = d.Decimals,
                TextFactor = d.TextFactor,
                UseSlashTicks = d.UseSlashTicks,
            };
        }

        internal static PaperSpec ClonePaper(PaperSpec p)
        {
            if (p == null) return null;
            return new PaperSpec
            {
                Name = p.Name, Width = p.Width, Height = p.Height,
                DefaultLeft = p.DefaultLeft, DefaultRight = p.DefaultRight, DefaultTop = p.DefaultTop, DefaultBottom = p.DefaultBottom,
                NoBindingMargin = p.NoBindingMargin, BaseTextHeight = p.BaseTextHeight, BasePaper = p.BasePaper, CadKey = p.CadKey,
            };
        }

        public static Dictionary<string, string> CreateDefaultFields(DisciplineSpec discipline, PaperSpec paper, double scale)
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string label in discipline.Fields)
            {
                string value = "";
                switch (label)
                {
                    case "比例": value = FormatScale(scale); break;
                    case "图幅": value = paper.Name; break;
                    case "日期": value = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); break;
                    case "专业": value = discipline.Name; break;
                    case "系统":
                    case "系统/专业": value = discipline.Name; break;
                    case "阶段": value = "施工图"; break;
                    case "勘察阶段": value = "详细勘察"; break;
                    case "版次": value = "A"; break;
                    case "单位名称":
                    case "设计单位":
                    case "勘察单位":
                    case "测绘单位":
                    case "制造单位": value = "单位名称"; break;
                    case "材料标记": value = "Q235"; break;
                    case "规格/型号": value = "DN50"; break;
                    case "装置/车间": value = "装置/车间"; break;
                    case "设备名称": value = "设备名称"; break;
                    default: value = label; break;
                }
                fields[label] = value;
            }
            return fields;
        }
    }
}
