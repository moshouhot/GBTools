using System;
using System.Collections.Generic;

namespace GbtTemplates
{
    public sealed class GbtSymbolLine
    {
        public GbtSymbolLine(double x1, double y1, double x2, double y2) { X1 = x1; Y1 = y1; X2 = x2; Y2 = y2; }
        public double X1 { get; }
        public double Y1 { get; }
        public double X2 { get; }
        public double Y2 { get; }
    }

    public sealed class GbtSymbolCircle
    {
        public GbtSymbolCircle(double cx, double cy, double radius) { Cx = cx; Cy = cy; Radius = radius; }
        public double Cx { get; }
        public double Cy { get; }
        public double Radius { get; }
    }

    public sealed class GbtSymbolArc
    {
        public GbtSymbolArc(double cx, double cy, double radius, double startDeg, double endDeg)
        {
            Cx = cx; Cy = cy; Radius = radius; StartDeg = startDeg; EndDeg = endDeg;
        }
        public double Cx { get; }
        public double Cy { get; }
        public double Radius { get; }
        public double StartDeg { get; }
        public double EndDeg { get; }
    }

    public sealed class GbtSymbolText
    {
        public GbtSymbolText(string text, double x, double y, double height, bool centered)
        {
            Text = text ?? ""; X = x; Y = y; Height = height; Centered = centered;
        }
        public string Text { get; }
        public double X { get; }
        public double Y { get; }
        public double Height { get; }
        /// <summary>true = middle-center alignment point; false = left-bottom insertion point.</summary>
        public bool Centered { get; }
    }

    /// <summary>Block attribute definition (local 1:1 mm). Incrementable = eligible for GbtSequence auto-increment.</summary>
    public sealed class GbtSymbolAttribute
    {
        public GbtSymbolAttribute(string tag, string prompt, string defaultValue, double x, double y, double height,
            bool centered, bool incrementable)
        {
            Tag = tag ?? ""; Prompt = prompt ?? ""; DefaultValue = defaultValue ?? "";
            X = x; Y = y; Height = height; Centered = centered; Incrementable = incrementable;
        }
        public string Tag { get; }
        public string Prompt { get; }
        public string DefaultValue { get; }
        public double X { get; }
        public double Y { get; }
        public double Height { get; }
        /// <summary>true = middle-center alignment point; false = left-bottom insertion point.</summary>
        public bool Centered { get; }
        public bool Incrementable { get; }
    }

    public sealed class GbtSymbolDefinition
    {
        private static readonly IReadOnlyList<GbtSymbolAttribute> NoAttributes = new GbtSymbolAttribute[0];

        public GbtSymbolDefinition(string key, string blockName, int version, IReadOnlyList<GbtSymbolLine> lines,
            IReadOnlyList<GbtSymbolCircle> circles, IReadOnlyList<GbtSymbolArc> arcs, IReadOnlyList<GbtSymbolText> texts)
            : this(key, blockName, version, lines, circles, arcs, texts, NoAttributes)
        {
        }

        public GbtSymbolDefinition(string key, string blockName, int version, IReadOnlyList<GbtSymbolLine> lines,
            IReadOnlyList<GbtSymbolCircle> circles, IReadOnlyList<GbtSymbolArc> arcs, IReadOnlyList<GbtSymbolText> texts,
            IReadOnlyList<GbtSymbolAttribute> attributes)
        {
            Key = key; BlockName = blockName; Version = version;
            Lines = lines; Circles = circles; Arcs = arcs; Texts = texts;
            Attributes = attributes ?? NoAttributes;
        }
        public string Key { get; }
        public string BlockName { get; }
        public int Version { get; }
        public IReadOnlyList<GbtSymbolLine> Lines { get; }
        public IReadOnlyList<GbtSymbolCircle> Circles { get; }
        public IReadOnlyList<GbtSymbolArc> Arcs { get; }
        public IReadOnlyList<GbtSymbolText> Texts { get; }
        public IReadOnlyList<GbtSymbolAttribute> Attributes { get; }
    }

    /// <summary>
    /// CAD-free symbol geometry (single source of truth for GbtDrawing.EnsureSymbolBlock). Versions:
    /// _v3 = symbols carrying block attributes (V14, 17 symbols, no residual static text);
    /// _v2 = GB-14 geometry fixes without attributes (valve, sprinkler); _v1 = all others.
    /// New block names guarantee older definitions stored in existing drawings are never reused or overwritten.
    /// </summary>
    public static class GbtSymbolGeometry
    {
        private static readonly Dictionary<string, GbtSymbolDefinition> Cache = BuildAll();

        public static string NormalizeKey(string key)
        {
            return GbtCatalog.GetSymbol(key).Key;
        }

        public static int GetBlockVersion(string key)
        {
            return GetDefinition(key).Version;
        }

        public static string GetBlockName(string key)
        {
            return GetDefinition(key).BlockName;
        }

        public static GbtSymbolDefinition GetDefinition(string key)
        {
            return Cache[NormalizeKey(key)];
        }

        private static Dictionary<string, GbtSymbolDefinition> BuildAll()
        {
            var all = new Dictionary<string, GbtSymbolDefinition>(StringComparer.Ordinal);
            foreach (SymbolSpec spec in GbtCatalog.Symbols)
            {
                string key = spec.Key;
                var b = new Builder();
                Fill(key, b);
                // Derived locally: never call GetBlockVersion/GetBlockName here (Cache is not assigned yet).
                int version = b.Attributes.Count > 0 ? 3 : (key == "valve" || key == "sprinkler" ? 2 : 1);
                string blockName = "GBT_SYM_" + key.ToUpperInvariant() + "_v" + version;
                all[key] = new GbtSymbolDefinition(key, blockName, version,
                    b.Lines.AsReadOnly(), b.Circles.AsReadOnly(), b.Arcs.AsReadOnly(), b.Texts.AsReadOnly(),
                    b.Attributes.AsReadOnly());
            }
            return all;
        }

        private sealed class Builder
        {
            public readonly List<GbtSymbolLine> Lines = new List<GbtSymbolLine>();
            public readonly List<GbtSymbolCircle> Circles = new List<GbtSymbolCircle>();
            public readonly List<GbtSymbolArc> Arcs = new List<GbtSymbolArc>();
            public readonly List<GbtSymbolText> Texts = new List<GbtSymbolText>();
            public readonly List<GbtSymbolAttribute> Attributes = new List<GbtSymbolAttribute>();

            public void Attr(string tag, string prompt, string defaultValue, double x, double y, double h,
                bool centered = false, bool incrementable = false)
            {
                Attributes.Add(new GbtSymbolAttribute(tag, prompt, defaultValue, x, y, h, centered, incrementable));
            }

            public void L(double x1, double y1, double x2, double y2) { Lines.Add(new GbtSymbolLine(x1, y1, x2, y2)); }
            public void C(double cx, double cy, double r) { Circles.Add(new GbtSymbolCircle(cx, cy, r)); }
            public void A(double cx, double cy, double r, double s, double e) { Arcs.Add(new GbtSymbolArc(cx, cy, r, s, e)); }
            public void T(string text, double x, double y, double h, bool centered = false) { Texts.Add(new GbtSymbolText(text, x, y, h, centered)); }

            /// <summary>Same edge order as GbtDrawing.AddRect.</summary>
            public void Rect(double x, double y, double w, double h)
            {
                L(x, y, x + w, y);
                L(x + w, y, x + w, y + h);
                L(x + w, y + h, x, y + h);
                L(x, y + h, x, y);
            }
        }

        private static void Fill(string key, Builder b)
        {
            switch (key)
            {
                case "index":
                    b.C(0, 0, 4.5);
                    b.L(-4.5, 0, 4.5, 0);
                    b.Attr("DETAIL_NO", "详图编号", "1", 0, 2.2, 2.8, true, true);
                    b.Attr("SHEET_NO", "图纸编号", "A", 0, -2.2, 2.8, true);
                    break;

                case "elevation":
                    b.L(0, 0, -3, 3);
                    b.L(-3, 3, 3, 3);
                    b.L(3, 3, 0, 0);
                    b.L(3, 3, 22, 3);
                    b.Attr("ELEVATION", "标高", "±0.000", 4.5, 4.5, 2.8);
                    break;

                case "datum":
                    b.Rect(0, 0, 6, 6);
                    b.Attr("DATUM", "基准代号", "A", 3, 3, 3.2, true, true);
                    b.L(3, 6, 3, 13);
                    b.L(0, 13, 6, 13);
                    break;

                case "roughness":
                    b.L(0, 8, 4, 1);
                    b.L(4, 1, 15, 15);
                    b.L(4, 6, 22, 6);
                    b.Attr("ROUGHNESS", "表面粗糙度", "Ra 3.2", 8, 8, 2.8);
                    break;

                case "tolerance":
                    b.Rect(0, 0, 38, 7);
                    b.L(10, 0, 10, 7);
                    b.L(24, 0, 24, 7);
                    b.Attr("TOL_TYPE", "公差特征符号", "⊥", 5, 3.5, 3.4, true);
                    b.Attr("TOL_VALUE", "公差值", "0.02", 17, 3.5, 2.8, true);
                    b.Attr("TOL_DATUM", "基准代号", "A", 31, 3.5, 3.0, true);
                    break;

                case "section":
                    b.L(0, 0, 0, 13);
                    b.L(1.2, 0, 1.2, 13);
                    b.L(0, 13, 5, 13);
                    b.Attr("SECTION_NO", "剖切编号", "1", 7, 10, 3.2, false, true);
                    break;

                case "coord":
                    b.C(0, 0, 1.2);
                    b.L(-3, 0, 3, 0);
                    b.L(0, -3, 0, 3);
                    b.Attr("COORD_X", "X坐标", "X=0.000", 4, 2.4, 2.6);
                    b.Attr("COORD_Y", "Y坐标", "Y=0.000", 4, -2.4, 2.6);
                    break;

                case "north":
                    b.C(0, 0, 7);
                    b.L(0, -5, 0, 8);
                    b.L(0, 8, -2.2, 3.5);
                    b.L(0, 8, 2.2, 3.5);
                    b.T("N", 0, 11, 3.2, true);
                    break;

                case "axis":
                    b.C(0, 0, 4.2);
                    b.Attr("AXIS_NO", "轴号", "1", 0, 0, 3.4, true, true);
                    b.L(0, -4.2, 0, -10);
                    break;

                case "equip_tag":
                    b.C(0, 0, 9);
                    b.Attr("EQUIP_TAG", "设备位号", "V-101", 0, 0, 3.2, true, true);
                    break;

                case "flow":
                    b.L(0, 0, 20, 0);
                    b.L(20, 0, 14, 2.4);
                    b.L(20, 0, 14, -2.4);
                    break;

                case "valve": // _v2: closed, mirror-symmetric bowtie (GB-14)
                    b.L(-12, 0, -5, 0);
                    b.L(5, 0, 12, 0);
                    b.L(-5, -4, -5, 4);
                    b.L(-5, 4, 0, 0);
                    b.L(0, 0, -5, -4);
                    b.L(5, -4, 5, 4);
                    b.L(5, 4, 0, 0);
                    b.L(0, 0, 5, -4);
                    b.L(0, 0, 0, 7);
                    b.L(-3, 7, 3, 7);
                    break;

                case "ground":
                    b.L(0, 11, 0, 0);
                    b.L(-4.5, 0, 4.5, 0);
                    b.L(-2.8, -2.2, 2.8, -2.2);
                    b.L(-1.2, -4.4, 1.2, -4.4);
                    break;

                case "lamp":
                    b.C(0, 0, 4.2);
                    b.L(-3, -3, 3, 3);
                    b.L(-3, 3, 3, -3);
                    b.L(0, 4.2, 0, 9);
                    break;

                case "switch":
                    b.L(-7, 0, -1.5, 0);
                    b.L(-1.5, 0, 4, 5);
                    b.C(-1.5, 0, 0.8);
                    b.L(4, 0, 7, 0);
                    break;

                case "weld":
                    b.L(-8, 0, 26, 0);
                    b.L(-8, 0, -15, -5);
                    b.L(-15, -5, -10, -5);
                    b.L(4, 0, 12, 5);
                    b.L(12, 5, 12, 0);
                    b.Attr("WELD_SIZE", "焊缝尺寸", "6", 15, 1.2, 2.8);
                    break;

                case "breakline":
                    b.L(-9, -5, -5, 5);
                    b.L(-5, 5, -1, -5);
                    b.L(-1, -5, 3, 5);
                    b.L(3, 5, 7, -5);
                    b.L(7, -5, 11, 5);
                    break;

                case "centerline":
                    b.L(-15, 0, -8, 0);
                    b.L(-6, 0, -5.5, 0);
                    b.L(-3, 0, 4, 0);
                    b.L(6, 0, 6.5, 0);
                    b.L(9, 0, 16, 0);
                    b.L(0, -3, 0, 3);
                    b.T("CL", -3, 4, 2.6);
                    break;

                case "manhole":
                    b.C(0, 0, 5.5);
                    b.L(-11, 0, 11, 0);
                    b.L(0, -8, 0, 8);
                    b.C(0, 0, 1.8);
                    break;

                case "hydrant":
                    b.C(0, 0, 4.5);
                    b.L(0, 4.5, 0, 12);
                    b.L(-5, 9, 5, 9);
                    b.L(-3, 12, 3, 12);
                    b.L(-3, 0, 3, 0);
                    break;

                case "sprinkler": // _v2: overlapping (0,9)->(0,5) removed (GB-14)
                    b.C(0, 0, 1.7);
                    b.L(0, 0, 0, 9);
                    b.L(-5, 9, 5, 9);
                    b.L(-5, 9, -7, 4);
                    b.L(5, 9, 7, 4);
                    break;

                case "air_outlet":
                    b.Rect(-7, -4, 14, 8);
                    b.L(-7, -4, 7, 4);
                    b.L(-7, 4, 7, -4);
                    b.L(-7, 4, -10, 8);
                    b.L(7, 4, 10, 8);
                    break;

                case "fan":
                    b.C(0, 0, 6.5);
                    b.C(0, 0, 1.4);
                    b.L(0, 1.4, 0, 6.5);
                    b.L(1.4, 0, 6.5, 0);
                    b.L(0, -1.4, 0, -6.5);
                    b.L(-1.4, 0, -6.5, 0);
                    break;

                case "pump":
                    b.C(0, 0, 6.5);
                    b.L(-8, 0, -6.5, 0);
                    b.L(6.5, 0, 9, 0);
                    b.L(-2, -3.5, 4, 0);
                    b.L(4, 0, -2, 3.5);
                    b.L(-2, 3.5, -2, -3.5);
                    break;

                case "instrument":
                    b.C(0, 0, 9.5);
                    b.Attr("INSTR_TAG", "仪表位号", "PI-101", 0, 0, 2.8, true, true);
                    break;

                case "socket":
                    b.A(0, 0, 5.5, 0, 180);
                    b.L(-5.5, 0, 5.5, 0);
                    b.L(-1.5, 0, -1.5, 4);
                    b.L(1.5, 0, 1.5, 4);
                    break;

                case "distribution_box":
                    b.Rect(-8, -4.5, 16, 9);
                    b.Attr("BOX_TAG", "配电箱代号", "AP", 0, 0, 3.0, true);
                    break;

                case "water_level":
                    b.L(-3.5, 4, 3.5, 4);
                    b.L(-3.5, 4, 0, 0);
                    b.L(0, 0, 3.5, 4);
                    b.L(-9, -1.2, 9, -1.2);
                    b.L(-7, -2.6, 7, -2.6);
                    b.L(-5, -4.0, 5, -4.0);
                    b.Attr("WATER_LEVEL", "水位说明", "水位", 4.5, 4.5, 2.8);
                    break;

                case "slope":
                    b.L(0, 0, 13, 0);
                    b.L(12, 0, 12, 3.2);
                    b.L(0, 0, 12, 3.2);
                    b.Attr("SLOPE", "坡度", "1%", 3.0, 4.0, 2.8);
                    break;

                case "tree":
                    b.C(0, 0, 6.5);
                    b.C(0, 0, 0.8);
                    b.L(-2.5, -2.5, -5.5, -5.5);
                    b.L(2.5, -2.5, 5.5, -5.5);
                    b.L(-2.5, 2.5, -5.5, 5.5);
                    b.L(2.5, 2.5, 5.5, 5.5);
                    break;

                case "shrub":
                    b.C(-3.0, 0, 3.6);
                    b.C(3.0, 0, 3.6);
                    b.C(0, -2.0, 3.8);
                    b.C(0, 2.0, 3.1);
                    break;

                case "nozzle":
                    b.C(0, 0, 3.5);
                    b.L(3.5, 0, 13, 0);
                    b.L(13, 4.5, 13, -4.5);
                    b.L(15.5, 4.5, 15.5, -4.5);
                    b.Attr("NOZZLE_NO", "管口编号", "N1", 0, 5.5, 2.8, false, true);
                    break;

                case "survey_point":
                    b.L(-4, -3, 0, 4);
                    b.L(0, 4, 4, -3);
                    b.L(4, -3, -4, -3);
                    b.C(0, -1, 0.8);
                    b.Attr("POINT_NO", "测量控制点编号", "K1", 5, 1.5, 2.8, false, true);
                    break;

                case "pile": // _v3: GB-14 label position (outside circle/crosshair) kept as attribute
                    b.C(0, 0, 4.2);
                    b.L(-4.2, 0, 4.2, 0);
                    b.L(0, -4.2, 0, 4.2);
                    b.Attr("PILE_NO", "桩位编号", "1", 5.2, 2.5, 2.8, false, true);
                    break;

                default:
                    throw new InvalidOperationException("No geometry defined for symbol '" + key + "'.");
            }
        }
    }
}
