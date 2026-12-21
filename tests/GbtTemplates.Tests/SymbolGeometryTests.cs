using System;
using System.Collections.Generic;
using Xunit;

namespace GbtTemplates.Tests
{
    public class SymbolGeometryTests
    {
        private const double Eps = 1e-9;
        private static readonly string[] FixedKeys = { "valve", "sprinkler", "pile" };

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
        public void BlockVersion_IsV2OnlyForFixedSymbols(string key)
        {
            bool isFixed = Array.IndexOf(FixedKeys, key) >= 0;
            int expected = isFixed ? 2 : 1;
            Assert.Equal(expected, GbtSymbolGeometry.GetBlockVersion(key));
            Assert.Equal("GBT_SYM_" + key.ToUpperInvariant() + "_v" + expected, GbtSymbolGeometry.GetBlockName(key));
        }

        [Fact]
        public void BlockVersion_Counts_3V2_31V1()
        {
            int v1 = 0, v2 = 0;
            foreach (SymbolSpec s in GbtCatalog.Symbols)
            {
                int v = GbtSymbolGeometry.GetBlockVersion(s.Key);
                if (v == 1) v1++;
                else if (v == 2) v2++;
            }
            Assert.Equal(31, v1);
            Assert.Equal(3, v2);
        }

        [Theory]
        [InlineData("valve", "GBT_SYM_VALVE_v2")]
        [InlineData("VALVE", "GBT_SYM_VALVE_v2")]
        [InlineData("sprinkler", "GBT_SYM_SPRINKLER_v2")]
        [InlineData("Sprinkler", "GBT_SYM_SPRINKLER_v2")]
        [InlineData("pile", "GBT_SYM_PILE_v2")]
        [InlineData("PiLe", "GBT_SYM_PILE_v2")]
        [InlineData("index", "GBT_SYM_INDEX_v1")]
        [InlineData("Air_Outlet", "GBT_SYM_AIR_OUTLET_v1")]
        [InlineData(null, "GBT_SYM_INDEX_v1")]
        [InlineData("", "GBT_SYM_INDEX_v1")]
        [InlineData("no_such_symbol", "GBT_SYM_INDEX_v1")]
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

            GbtSymbolText t = Assert.Single(def.Texts);
            Assert.Equal("1", t.Text);
            Assert.False(t.Centered);
            Assert.Equal(5.2, t.X, 9);
            Assert.Equal(2.5, t.Y, 9);
            Assert.Equal(2.8, t.Height, 9);

            // Generous text box: left-bottom insertion, each glyph at most one text height wide.
            double xMin = t.X, yMin = t.Y;
            double xMax = t.X + t.Height * t.Text.Length, yMax = t.Y + t.Height;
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
            Assert.Equal(2, index.Texts.Count);

            GbtSymbolArc arc = Assert.Single(GbtSymbolGeometry.GetDefinition("socket").Arcs);
            Assert.Equal(5.5, arc.Radius, 9);
            Assert.Equal(0, arc.StartDeg, 9);
            Assert.Equal(180, arc.EndDeg, 9);

            Assert.Equal(6, GbtSymbolGeometry.GetDefinition("tolerance").Lines.Count);
            Assert.Equal(8, GbtSymbolGeometry.GetDefinition("air_outlet").Lines.Count);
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
