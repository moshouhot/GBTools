using System;
using System.Collections.Generic;
using Xunit;

namespace GbtTemplates.Tests
{
    public class SymbolGeometryTests
    {
        private const double Eps = 1e-9;
        private static readonly string[] V2Keys = { "valve", "sprinkler" };
        private static readonly string[] StaticTextKeys = { "north", "centerline" };

        // Independent V14 frozen contract: key, tag, prompt, default, x, y, height, centered, incrementable.
        private static readonly object[][] ExpectedAttributes =
        {
            new object[] { "index", "DETAIL_NO", "详图编号", "1", 0.0, 2.2, 2.8, true, true },
            new object[] { "index", "SHEET_NO", "图纸编号", "A", 0.0, -2.2, 2.8, true, false },
            new object[] { "elevation", "ELEVATION", "标高", "±0.000", 4.5, 4.5, 2.8, false, false },
            new object[] { "datum", "DATUM", "基准代号", "A", 3.0, 3.0, 3.2, true, true },
            new object[] { "roughness", "ROUGHNESS", "表面粗糙度", "Ra 3.2", 8.0, 8.0, 2.8, false, false },
            new object[] { "tolerance", "TOL_TYPE", "公差特征符号", "⊥", 5.0, 3.5, 3.4, true, false },
            new object[] { "tolerance", "TOL_VALUE", "公差值", "0.02", 17.0, 3.5, 2.8, true, false },
            new object[] { "tolerance", "TOL_DATUM", "基准代号", "A", 31.0, 3.5, 3.0, true, false },
            new object[] { "section", "SECTION_NO", "剖切编号", "1", 7.0, 10.0, 3.2, false, true },
            new object[] { "coord", "COORD_X", "X坐标", "X=0.000", 4.0, 2.4, 2.6, false, false },
            new object[] { "coord", "COORD_Y", "Y坐标", "Y=0.000", 4.0, -2.4, 2.6, false, false },
            new object[] { "axis", "AXIS_NO", "轴号", "1", 0.0, 0.0, 3.4, true, true },
            new object[] { "equip_tag", "EQUIP_TAG", "设备位号", "V-101", 0.0, 0.0, 3.2, true, true },
            new object[] { "weld", "WELD_SIZE", "焊缝尺寸", "6", 15.0, 1.2, 2.8, false, false },
            new object[] { "instrument", "INSTR_TAG", "仪表位号", "PI-101", 0.0, 0.0, 2.8, true, true },
            new object[] { "distribution_box", "BOX_TAG", "配电箱代号", "AP", 0.0, 0.0, 3.0, true, false },
            new object[] { "water_level", "WATER_LEVEL", "水位说明", "水位", 4.5, 4.5, 2.8, false, false },
            new object[] { "slope", "SLOPE", "坡度", "1%", 3.0, 4.0, 2.8, false, false },
            new object[] { "nozzle", "NOZZLE_NO", "管口编号", "N1", 0.0, 5.5, 2.8, false, true },
            new object[] { "survey_point", "POINT_NO", "测量控制点编号", "K1", 5.0, 1.5, 2.8, false, true },
            new object[] { "pile", "PILE_NO", "桩位编号", "1", 5.2, 2.5, 2.8, false, true },
        };

        private static readonly string[] V3Keys =
        {
            "index", "elevation", "datum", "roughness", "tolerance", "section", "coord", "axis", "equip_tag",
            "weld", "instrument", "distribution_box", "water_level", "slope", "nozzle", "survey_point", "pile",
        };

        private static readonly string[] IncrementableSlots =
        {
            "index.DETAIL_NO", "datum.DATUM", "section.SECTION_NO", "axis.AXIS_NO", "equip_tag.EQUIP_TAG",
            "instrument.INSTR_TAG", "nozzle.NOZZLE_NO", "survey_point.POINT_NO", "pile.PILE_NO",
        };

        private static int ExpectedVersion(string key)
        {
            if (Array.IndexOf(V3Keys, key) >= 0) return 3;
            return Array.IndexOf(V2Keys, key) >= 0 ? 2 : 1;
        }

        public static IEnumerable<object[]> AttributeRows() { return ExpectedAttributes; }

        public static IEnumerable<object[]> AllSymbolKeys()
        {
            foreach (SymbolSpec s in GbtCatalog.Symbols) yield return new object[] { s.Key };
        }

        [Fact]
        public void Catalog_Has34Symbols_EachWithDefinition()
        {
            Assert.Equal(34, GbtCatalog.Symbols.Length);
            foreach (SymbolSpec s in GbtCatalog.Symbols)
            {
                GbtSymbolDefinition def = GbtSymbolGeometry.GetDefinition(s.Key);
                Assert.NotNull(def);
                Assert.Equal(s.Key, def.Key);
            }
        }

        [Theory]
        [MemberData(nameof(AllSymbolKeys))]
        public void Definition_IsWellFormed(string key)
        {
            GbtSymbolDefinition def = GbtSymbolGeometry.GetDefinition(key);
            Assert.NotNull(def.Lines);
            Assert.NotNull(def.Circles);
            Assert.NotNull(def.Arcs);
            Assert.NotNull(def.Texts);
            Assert.True(def.Lines.Count + def.Circles.Count + def.Arcs.Count > 0, key + " has no geometry");
            Assert.Equal(GbtSymbolGeometry.GetBlockName(key), def.BlockName);
            Assert.Equal(GbtSymbolGeometry.GetBlockVersion(key), def.Version);

            foreach (GbtSymbolLine l in def.Lines)
            {
                Assert.True(Finite(l.X1) && Finite(l.Y1) && Finite(l.X2) && Finite(l.Y2), key + " line not finite");
                Assert.True(Length(l) > Eps, key + " has a zero-length line");
            }
            foreach (GbtSymbolCircle c in def.Circles)
            {
                Assert.True(Finite(c.Cx) && Finite(c.Cy) && Finite(c.Radius), key + " circle not finite");
                Assert.True(c.Radius > 0, key + " circle radius must be positive");
            }
            foreach (GbtSymbolArc a in def.Arcs)
            {
                Assert.True(Finite(a.Cx) && Finite(a.Cy) && Finite(a.Radius) && Finite(a.StartDeg) && Finite(a.EndDeg), key + " arc not finite");
                Assert.True(a.Radius > 0, key + " arc radius must be positive");
            }
            foreach (GbtSymbolText t in def.Texts)
            {
                Assert.True(Finite(t.X) && Finite(t.Y) && Finite(t.Height), key + " text not finite");
                Assert.True(t.Height > 0, key + " text height must be positive");
                Assert.False(string.IsNullOrEmpty(t.Text), key + " has empty text");
            }
            Assert.NotNull(def.Attributes);
            foreach (GbtSymbolAttribute a in def.Attributes)
            {
                Assert.True(Finite(a.X) && Finite(a.Y) && Finite(a.Height), key + " attribute not finite");
                Assert.True(a.Height > 0, key + " attribute height must be positive");
                Assert.False(string.IsNullOrEmpty(a.Tag), key + " has empty attribute tag");
                Assert.False(string.IsNullOrEmpty(a.Prompt), key + " has empty attribute prompt");
                Assert.False(string.IsNullOrEmpty(a.DefaultValue), key + " has empty attribute default");
            }
        }

        [Theory]
        [MemberData(nameof(AllSymbolKeys))]
        public void Definition_HasNoDuplicateOrCollinearOverlappingLines(string key)
        {
            IReadOnlyList<GbtSymbolLine> lines = GbtSymbolGeometry.GetDefinition(key).Lines;
            for (int i = 0; i < lines.Count; i++)
                for (int j = i + 1; j < lines.Count; j++)
                    Assert.False(Overlaps(lines[i], lines[j]),
                        key + ": line " + i + " overlaps line " + j);
        }

        [Fact]
        public void OverlapHelper_DetectsKnownBadGeometry()
        {
            // Negative controls: the legacy v1 valve and sprinkler overlaps must be detected.
            Assert.True(Overlaps(new GbtSymbolLine(0, 4, 0, -4), new GbtSymbolLine(0, 0, 0, 7)));
            Assert.True(Overlaps(new GbtSymbolLine(0, 0, 0, 9), new GbtSymbolLine(0, 9, 0, 5)));
            Assert.True(Overlaps(new GbtSymbolLine(1, 1, 3, 3), new GbtSymbolLine(3, 3, 1, 1)));
            // Collinear but only touching at an end point is not an overlap.
            Assert.False(Overlaps(new GbtSymbolLine(-3, 3, 3, 3), new GbtSymbolLine(3, 3, 22, 3)));
            Assert.False(Overlaps(new GbtSymbolLine(0, 0, 1, 0), new GbtSymbolLine(0, 1, 1, 1)));
        }

        [Theory]
        [MemberData(nameof(AllSymbolKeys))]
        public void BlockVersion_MatchesExpectedTable(string key)
        {
            int expected = ExpectedVersion(key);
            Assert.Equal(expected, GbtSymbolGeometry.GetBlockVersion(key));
            Assert.Equal("GBT_SYM_" + key.ToUpperInvariant() + "_v" + expected, GbtSymbolGeometry.GetBlockName(key));
            Assert.Equal(expected == 3, GbtSymbolGeometry.GetDefinition(key).Attributes.Count > 0);
        }

        [Fact]
        public void BlockVersion_Counts_17V3_2V2_15V1()
        {
            int v1 = 0, v2 = 0, v3 = 0;
            var v2Keys = new List<string>();
            foreach (SymbolSpec s in GbtCatalog.Symbols)
            {
                int v = GbtSymbolGeometry.GetBlockVersion(s.Key);
                if (v == 1) v1++;
                else if (v == 2) { v2++; v2Keys.Add(s.Key); }
                else if (v == 3) v3++;
            }
            Assert.Equal(15, v1);
            Assert.Equal(2, v2);
            Assert.Equal(17, v3);
            Assert.Equal(new[] { "valve", "sprinkler" }, v2Keys.ToArray());
            Assert.Equal(17, V3Keys.Length);
        }

        [Theory]
        [InlineData("valve", "GBT_SYM_VALVE_v2")]
        [InlineData("VALVE", "GBT_SYM_VALVE_v2")]
        [InlineData("sprinkler", "GBT_SYM_SPRINKLER_v2")]
        [InlineData("Sprinkler", "GBT_SYM_SPRINKLER_v2")]
        [InlineData("pile", "GBT_SYM_PILE_v3")]
        [InlineData("PiLe", "GBT_SYM_PILE_v3")]
        [InlineData("index", "GBT_SYM_INDEX_v3")]
        [InlineData("Equip_Tag", "GBT_SYM_EQUIP_TAG_v3")]
        [InlineData("north", "GBT_SYM_NORTH_v1")]
        [InlineData("Air_Outlet", "GBT_SYM_AIR_OUTLET_v1")]
        [InlineData(null, "GBT_SYM_INDEX_v3")]
        [InlineData("", "GBT_SYM_INDEX_v3")]
        [InlineData("no_such_symbol", "GBT_SYM_INDEX_v3")]
        public void BlockName_IsNormalizedAndVersioned(string key, string expected)
        {
            Assert.Equal(expected, GbtSymbolGeometry.GetBlockName(key));
            Assert.Equal(expected, GbtSymbolGeometry.GetDefinition(key).BlockName);
        }

        [Theory]
        [InlineData(null, "index")]
        [InlineData("", "index")]
        [InlineData("unknown", "index")]
        [InlineData("VALVE", "valve")]
        [InlineData("Survey_Point", "survey_point")]
        public void NormalizeKey_MatchesCatalog(string key, string expected)
        {
            Assert.Equal(expected, GbtSymbolGeometry.NormalizeKey(key));
            Assert.Equal(GbtCatalog.GetSymbol(key).Key, GbtSymbolGeometry.NormalizeKey(key));
        }

        [Fact]
        public void Valve_IsClosedMirrorSymmetricBowtie()
        {
            GbtSymbolDefinition def = GbtSymbolGeometry.GetDefinition("valve");
            Assert.Equal(10, def.Lines.Count);
            Assert.Empty(def.Circles);
            Assert.Empty(def.Arcs);
            Assert.Empty(def.Texts);

            AssertClosedTriangle(def.Lines, -5, -4, -5, 4, 0, 0);
            AssertClosedTriangle(def.Lines, 5, -4, 5, 4, 0, 0);
            Assert.True(HasSegment(def.Lines, -12, 0, -5, 0), "left pipe stem");
            Assert.True(HasSegment(def.Lines, 5, 0, 12, 0), "right pipe stem");
            Assert.True(HasSegment(def.Lines, 0, 0, 0, 7), "valve stem");
            Assert.True(HasSegment(def.Lines, -3, 7, 3, 7), "handle");
            Assert.False(HasSegment(def.Lines, 0, 4, 0, -4), "legacy v1 overlapping segment must be gone");

            AssertMirrorSymmetric(def.Lines);
            AssertNoOverlaps(def.Lines);
        }

        [Fact]
        public void Sprinkler_HasNoOverlappingStem()
        {
            GbtSymbolDefinition def = GbtSymbolGeometry.GetDefinition("sprinkler");
            GbtSymbolCircle c = Assert.Single(def.Circles);
            Assert.Equal(0, c.Cx, 9);
            Assert.Equal(0, c.Cy, 9);
            Assert.Equal(1.7, c.Radius, 9);
            Assert.Equal(4, def.Lines.Count);
            Assert.Empty(def.Arcs);
            Assert.Empty(def.Texts);

            Assert.True(HasSegment(def.Lines, 0, 0, 0, 9));
            Assert.True(HasSegment(def.Lines, -5, 9, 5, 9));
            Assert.True(HasSegment(def.Lines, -5, 9, -7, 4));
            Assert.True(HasSegment(def.Lines, 5, 9, 7, 4));
            Assert.False(HasSegment(def.Lines, 0, 9, 0, 5), "legacy v1 overlapping segment must be gone");

            AssertMirrorSymmetric(def.Lines);
            AssertNoOverlaps(def.Lines);
        }

        [Fact]
        public void Pile_LabelIsOutsideCircleAndCrosshair()
        {
            GbtSymbolDefinition def = GbtSymbolGeometry.GetDefinition("pile");
            GbtSymbolCircle c = Assert.Single(def.Circles);
            Assert.Equal(0, c.Cx, 9);
            Assert.Equal(0, c.Cy, 9);
            Assert.Equal(4.2, c.Radius, 9);
            Assert.Equal(2, def.Lines.Count);
            Assert.True(HasSegment(def.Lines, -4.2, 0, 4.2, 0), "horizontal crosshair");
            Assert.True(HasSegment(def.Lines, 0, -4.2, 0, 4.2), "vertical crosshair");
            Assert.Empty(def.Arcs);

            Assert.Empty(def.Texts);
            GbtSymbolAttribute t = Assert.Single(def.Attributes);
            Assert.Equal("PILE_NO", t.Tag);
            Assert.Equal("1", t.DefaultValue);
            Assert.False(t.Centered);
            Assert.Equal(5.2, t.X, 9);
            Assert.Equal(2.5, t.Y, 9);
            Assert.Equal(2.8, t.Height, 9);

            // Generous text box: left-bottom insertion, each glyph at most one text height wide; sized for a
            // 3-character incremented value (e.g. "100") so auto-increment keeps clear of the symbol.
            double xMin = t.X, yMin = t.Y;
            double xMax = t.X + t.Height * Math.Max(3, t.DefaultValue.Length), yMax = t.Y + t.Height;
            Assert.True(xMin > 0 && yMin > 0, "label must not cross x=0 or y=0");
            double nearestX = Math.Max(xMin, Math.Min(0, xMax));
            double nearestY = Math.Max(yMin, Math.Min(0, yMax));
            Assert.True(Math.Sqrt(nearestX * nearestX + nearestY * nearestY) > c.Radius, "label box must lie outside the circle");
            foreach (GbtSymbolLine l in def.Lines)
                Assert.False(SegmentIntersectsBox(l, xMin, yMin, xMax, yMax), "label box must not touch the crosshair");
        }

        [Fact]
        public void UnchangedSymbols_KeepLegacyGeometry_SpotCheck()
        {
            GbtSymbolDefinition index = GbtSymbolGeometry.GetDefinition("index");
            Assert.Equal(4.5, Assert.Single(index.Circles).Radius, 9);
            Assert.True(HasSegment(index.Lines, -4.5, 0, 4.5, 0));
            Assert.Empty(index.Texts);
            Assert.Equal(2, index.Attributes.Count);

            GbtSymbolArc arc = Assert.Single(GbtSymbolGeometry.GetDefinition("socket").Arcs);
            Assert.Equal(5.5, arc.Radius, 9);
            Assert.Equal(0, arc.StartDeg, 9);
            Assert.Equal(180, arc.EndDeg, 9);

            Assert.Equal(6, GbtSymbolGeometry.GetDefinition("tolerance").Lines.Count);
            Assert.Equal(8, GbtSymbolGeometry.GetDefinition("air_outlet").Lines.Count);
        }

        // ------------------------------------------------------------------
        // V14 attribute contract (17 _v3 symbols / 21 attributes / 9 incrementable slots)
        // ------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(AttributeRows))]
        public void Attribute_MatchesFrozenContract(string key, string tag, string prompt, string defaultValue,
            double x, double y, double height, bool centered, bool incrementable)
        {
            GbtSymbolAttribute a = null;
            foreach (GbtSymbolAttribute candidate in GbtSymbolGeometry.GetDefinition(key).Attributes)
                if (candidate.Tag == tag) { Assert.Null(a); a = candidate; }
            Assert.NotNull(a);
            Assert.Equal(prompt, a.Prompt);
            Assert.Equal(defaultValue, a.DefaultValue);
            Assert.Equal(x, a.X, 9);
            Assert.Equal(y, a.Y, 9);
            Assert.Equal(height, a.Height, 9);
            Assert.Equal(centered, a.Centered);
            Assert.Equal(incrementable, a.Incrementable);
        }

        [Fact]
        public void Attributes_TotalCountsAndOrder_MatchContract()
        {
            int total = 0, inc = 0;
            var slots = new List<string>();
            var expectedTags = new List<string>();
            var actualTags = new List<string>();
            foreach (object[] row in ExpectedAttributes) expectedTags.Add((string)row[0] + "." + (string)row[1]);
            foreach (SymbolSpec s in GbtCatalog.Symbols)
                foreach (GbtSymbolAttribute a in GbtSymbolGeometry.GetDefinition(s.Key).Attributes)
                {
                    total++;
                    actualTags.Add(s.Key + "." + a.Tag);
                    if (a.Incrementable) { inc++; slots.Add(s.Key + "." + a.Tag); }
                }
            Assert.Equal(21, ExpectedAttributes.Length);
            Assert.Equal(21, total);
            Assert.Equal(9, inc);
            Assert.Equal(IncrementableSlots, slots.ToArray());
            Assert.Equal(expectedTags.ToArray(), actualTags.ToArray());
        }

        [Theory]
        [MemberData(nameof(AllSymbolKeys))]
        public void TextsAndAttributes_AreDisjointPerVersion(string key)
        {
            GbtSymbolDefinition def = GbtSymbolGeometry.GetDefinition(key);
            if (def.Version == 3)
            {
                Assert.Empty(def.Texts);
                Assert.NotEmpty(def.Attributes);
                var tags = new HashSet<string>(StringComparer.Ordinal);
                foreach (GbtSymbolAttribute a in def.Attributes)
                    Assert.True(tags.Add(a.Tag), key + ": duplicate tag " + a.Tag);
            }
            else if (Array.IndexOf(StaticTextKeys, key) >= 0)
            {
                Assert.Single(def.Texts);
                Assert.Empty(def.Attributes);
            }
            else
            {
                Assert.Empty(def.Texts);
                Assert.Empty(def.Attributes);
            }
        }

        [Fact]
        public void StaticTexts_OnlyNorthAndCenterline()
        {
            GbtSymbolText n = Assert.Single(GbtSymbolGeometry.GetDefinition("north").Texts);
            Assert.Equal("N", n.Text);
            Assert.Equal(0, n.X, 9);
            Assert.Equal(11, n.Y, 9);
            Assert.Equal(3.2, n.Height, 9);
            Assert.True(n.Centered);

            GbtSymbolText cl = Assert.Single(GbtSymbolGeometry.GetDefinition("centerline").Texts);
            Assert.Equal("CL", cl.Text);
            Assert.Equal(-3, cl.X, 9);
            Assert.Equal(4, cl.Y, 9);
            Assert.Equal(2.6, cl.Height, 9);
            Assert.False(cl.Centered);

            var withText = new List<string>();
            foreach (SymbolSpec s in GbtCatalog.Symbols)
                if (GbtSymbolGeometry.GetDefinition(s.Key).Texts.Count > 0) withText.Add(s.Key);
            Assert.Equal(new[] { "north", "centerline" }, withText.ToArray());
        }

        [Fact]
        public void LegacyConstructor_HasEmptyAttributes()
        {
            var def = new GbtSymbolDefinition("x", "GBT_SYM_X_v1", 1, new GbtSymbolLine[0], new GbtSymbolCircle[0],
                new GbtSymbolArc[0], new GbtSymbolText[0]);
            Assert.NotNull(def.Attributes);
            Assert.Empty(def.Attributes);
        }

        // ------------------------------------------------------------------

        private static bool Finite(double v) { return !double.IsNaN(v) && !double.IsInfinity(v); }

        private static double Length(GbtSymbolLine l)
        {
            double dx = l.X2 - l.X1, dy = l.Y2 - l.Y1;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>True when two segments are collinear and share a positive-length interval.</summary>
        private static bool Overlaps(GbtSymbolLine a, GbtSymbolLine b)
        {
            double len = Length(a);
            if (len <= Eps) return false;
            double ux = (a.X2 - a.X1) / len, uy = (a.Y2 - a.Y1) / len;
            double c1 = ux * (b.Y1 - a.Y1) - uy * (b.X1 - a.X1);
            double c2 = ux * (b.Y2 - a.Y1) - uy * (b.X2 - a.X1);
            if (Math.Abs(c1) > 1e-7 || Math.Abs(c2) > 1e-7) return false;
            double t1 = ux * (b.X1 - a.X1) + uy * (b.Y1 - a.Y1);
            double t2 = ux * (b.X2 - a.X1) + uy * (b.Y2 - a.Y1);
            double lo = Math.Max(0, Math.Min(t1, t2));
            double hi = Math.Min(len, Math.Max(t1, t2));
            return hi - lo > 1e-7;
        }

        private static void AssertNoOverlaps(IReadOnlyList<GbtSymbolLine> lines)
        {
            for (int i = 0; i < lines.Count; i++)
                for (int j = i + 1; j < lines.Count; j++)
                    Assert.False(Overlaps(lines[i], lines[j]), "line " + i + " overlaps line " + j);
        }

        private static bool Same(double a, double b) { return Math.Abs(a - b) <= Eps; }

        private static bool HasSegment(IReadOnlyList<GbtSymbolLine> lines, double x1, double y1, double x2, double y2)
        {
            foreach (GbtSymbolLine l in lines)
            {
                if (Same(l.X1, x1) && Same(l.Y1, y1) && Same(l.X2, x2) && Same(l.Y2, y2)) return true;
                if (Same(l.X1, x2) && Same(l.Y1, y2) && Same(l.X2, x1) && Same(l.Y2, y1)) return true;
            }
            return false;
        }

        private static void AssertClosedTriangle(IReadOnlyList<GbtSymbolLine> lines,
            double ax, double ay, double bx, double by, double cx, double cy)
        {
            Assert.True(HasSegment(lines, ax, ay, bx, by), "triangle edge A-B");
            Assert.True(HasSegment(lines, bx, by, cx, cy), "triangle edge B-C");
            Assert.True(HasSegment(lines, cx, cy, ax, ay), "triangle edge C-A");
        }

        private static void AssertMirrorSymmetric(IReadOnlyList<GbtSymbolLine> lines)
        {
            foreach (GbtSymbolLine l in lines)
                Assert.True(HasSegment(lines, -l.X1, l.Y1, -l.X2, l.Y2),
                    "missing mirror of (" + l.X1 + "," + l.Y1 + ")-(" + l.X2 + "," + l.Y2 + ")");
        }

        private static bool SegmentIntersectsBox(GbtSymbolLine l, double xMin, double yMin, double xMax, double yMax)
        {
            // Liang-Barsky clipping: any parameter range left means the segment touches the box.
            double t0 = 0, t1 = 1;
            double dx = l.X2 - l.X1, dy = l.Y2 - l.Y1;
            double[] p = { -dx, dx, -dy, dy };
            double[] q = { l.X1 - xMin, xMax - l.X1, l.Y1 - yMin, yMax - l.Y1 };
            for (int i = 0; i < 4; i++)
            {
                if (Math.Abs(p[i]) < Eps)
                {
                    if (q[i] < 0) return false;
                    continue;
                }
                double r = q[i] / p[i];
                if (p[i] < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
                else { if (r < t0) return false; if (r < t1) t1 = r; }
            }
            return true;
        }
    }
}
