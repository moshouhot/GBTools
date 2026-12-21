using System;
using System.Collections.Generic;
using Xunit;

namespace GbtTemplates.Tests
{
    public class PreviewLayoutTests
    {
        private const int P = 9;
        private const double W = 400, H = 300;

        // ---------------- Outer border flag ----------------

        [Fact]
        public void OuterBorderToggle_ChangesFlagAndHeader_ButNotGeometry()
        {
            GbtSettings on = Make("A4", true, true);
            GbtSettings off = Make("A4", true, true);
            off.ShowOuterBorder = false;

            GbtPreviewModel a = GbtPreviewLayout.Build(on, W, H);
            GbtPreviewModel b = GbtPreviewLayout.Build(off, W, H);

            Assert.True(a.ShowOuterBorder);
            Assert.False(b.ShowOuterBorder);
            Assert.NotEqual(a.HeaderText, b.HeaderText);
            Assert.Contains("无外边界", b.HeaderText);
            Assert.DoesNotContain("无外边界", a.HeaderText);

            Assert.True(a.IsValid);
            Assert.True(b.IsValid);
            Assert.Equal(a.PaperWidthMm, b.PaperWidthMm, P);
            Assert.Equal(a.PaperHeightMm, b.PaperHeightMm, P);
            Assert.Equal(a.PixelsPerMm, b.PixelsPerMm, P);
            AssertRectEqual(a.PaperRect, b.PaperRect);
            AssertRectEqual(a.InnerRect, b.InnerRect);
            AssertRectEqual(a.TitleBlockRect, b.TitleBlockRect);
            Assert.Equal(a.TitleBlockGridLines.Count, b.TitleBlockGridLines.Count);
        }

        // ---------------- Title block grids ----------------

        [Fact]
        public void GenericLayout_Has6EqualRowsAndThreeColumns()
        {
            GbtSettings s = Make("A3", true, true);
            s.TitleBlockLayout = GbtTitleBlockModel.LayoutGeneric;
            GbtPreviewModel m = GbtPreviewLayout.Build(s, W, H);

            Assert.True(m.IsValid);
            Assert.False(m.IsGbLayout);
            Assert.True(m.HasTitleBlockRect);
            Assert.Equal(6, m.GenericRowCount);
            GbtPreviewRect tb = m.TitleBlockRect;
            Assert.Equal(8, m.TitleBlockGridLines.Count);

            List<GbtPreviewLine> hs = Horizontals(m.TitleBlockGridLines);
            List<GbtPreviewLine> vs = Verticals(m.TitleBlockGridLines);
            Assert.Equal(5, hs.Count);
            Assert.Equal(3, vs.Count);

            hs.Sort((x, y) => x.Y1.CompareTo(y.Y1));
            for (int i = 0; i < hs.Count; i++)
            {
                Assert.Equal(tb.Y + tb.Height * (i + 1) / 6.0, hs[i].Y1, P);
                Assert.Equal(tb.X, Math.Min(hs[i].X1, hs[i].X2), P);
                Assert.Equal(tb.Right, Math.Max(hs[i].X1, hs[i].X2), P);
            }

            double[] cols = { 24, 90, 114 };
            vs.Sort((x, y) => x.X1.CompareTo(y.X1));
            for (int i = 0; i < cols.Length; i++)
            {
                Assert.Equal(tb.X + tb.Width * cols[i] / 180.0, vs[i].X1, P);
                Assert.Equal(tb.Y, Math.Min(vs[i].Y1, vs[i].Y2), P);
                Assert.Equal(tb.Bottom, Math.Max(vs[i].Y1, vs[i].Y2), P);
            }
        }

        [Fact]
        public void Gb4Layout_HasDividerSevenLeftRowsFourRightRows()
        {
            GbtSettings s = Make("A3", true, true);
            s.TitleBlockLayout = GbtTitleBlockModel.LayoutGb4;
            GbtPreviewModel m = GbtPreviewLayout.Build(s, W, H);

            Assert.True(m.IsValid);
            Assert.True(m.IsGbLayout);
            Assert.True(m.HasTitleBlockRect);
            Assert.Equal(0, m.GenericRowCount);
            GbtPreviewRect tb = m.TitleBlockRect;
            Assert.Equal(12, m.TitleBlockGridLines.Count);

            GbtPreviewLine divider = Assert.Single(Verticals(m.TitleBlockGridLines));
            double lx = tb.X + tb.Width * 62 / 180.0;
            Assert.Equal(lx, divider.X1, P);
            Assert.Equal(tb.Y, Math.Min(divider.Y1, divider.Y2), P);
            Assert.Equal(tb.Bottom, Math.Max(divider.Y1, divider.Y2), P);

            var left = new List<GbtPreviewLine>();
            var right = new List<GbtPreviewLine>();
            foreach (GbtPreviewLine l in Horizontals(m.TitleBlockGridLines))
            {
                if (Math.Max(l.X1, l.X2) <= lx + 1e-9) left.Add(l);
                else right.Add(l);
            }
            Assert.Equal(7, left.Count);
            Assert.Equal(4, right.Count);

            foreach (GbtPreviewLine l in left)
            {
                Assert.Equal(tb.X, Math.Min(l.X1, l.X2), P);
                Assert.Equal(lx, Math.Max(l.X1, l.X2), P);
            }

            double[] rowsFromBottom = { 8, 18, 32, 46 };
            right.Sort((x, y) => y.Y1.CompareTo(x.Y1)); // bottom-most first
            for (int i = 0; i < rowsFromBottom.Length; i++)
            {
                Assert.Equal(tb.Bottom - tb.Height * rowsFromBottom[i] / 56.0, right[i].Y1, P);
                Assert.Equal(lx, Math.Min(right[i].X1, right[i].X2), P);
                Assert.Equal(tb.Right, Math.Max(right[i].X1, right[i].X2), P);
            }
        }

        // ---------------- Invalid layouts ----------------

        [Fact]
        public void A4PortraitBinding_TitleBlockOverflowsWidth_AtTrueScale()
        {
            GbtSettings s = Make("A4", false, true);
            s.BindingMargin = true;
            s.MarginLeft = 25;
            s.MarginRight = 10;
            s.MarginTop = 5;
            s.MarginBottom = 5;
            GbtPreviewModel m = GbtPreviewLayout.Build(s, W, H);

            Assert.Equal(175, m.InnerWidthMm, P);
            Assert.False(m.IsValid);
            Assert.True(m.IsTitleBlockOverflow);
            Assert.False(m.IsInnerCollapsed);
            Assert.False(string.IsNullOrEmpty(m.WarningMessage));
            Assert.True(m.HasTitleBlockRect);
            Assert.Equal(180 * m.PixelsPerMm, m.TitleBlockRect.Width, P);
            Assert.Equal(56 * m.PixelsPerMm, m.TitleBlockRect.Height, P);
            Assert.True(m.TitleBlockRect.X < m.InnerRect.X, "title block must stick out of the inner frame");
            Assert.Equal(m.InnerRect.Right, m.TitleBlockRect.Right, P);
            Assert.Equal(m.InnerRect.Bottom, m.TitleBlockRect.Bottom, P);
            AssertModelFinite(m);
        }

        [Fact]
        public void InnerHeight50_TitleBlockOverflowsHeight_AtTrueScale()
        {
            GbtSettings s = Make("A4", true, true);
            s.MarginLeft = 25;
            s.MarginRight = 5;
            s.MarginTop = 80;
            s.MarginBottom = 80;
            GbtPreviewModel m = GbtPreviewLayout.Build(s, W, H);

            Assert.Equal(50, m.InnerHeightMm, P);
            Assert.False(m.IsValid);
            Assert.True(m.IsTitleBlockOverflow);
            Assert.False(string.IsNullOrEmpty(m.WarningMessage));
            Assert.Equal(56 * m.PixelsPerMm, m.TitleBlockRect.Height, P);
            Assert.True(m.TitleBlockRect.Y < m.InnerRect.Y, "title block must stick out above the inner frame");
            AssertModelFinite(m);
        }

        [Fact]
        public void NoTitleBlock_InnerWidth15_IsInvalidWithoutOverflow()
        {
            GbtSettings s = Make("A4", false, false);
            s.MarginLeft = 100;
            s.MarginRight = 95;
            s.MarginTop = 5;
            s.MarginBottom = 5;
            GbtPreviewModel m = GbtPreviewLayout.Build(s, W, H);

            Assert.Equal(15, m.InnerWidthMm, P);
            Assert.False(m.IsValid);
            Assert.False(m.IsTitleBlockOverflow);
            Assert.False(m.IsInnerCollapsed);
            Assert.False(string.IsNullOrEmpty(m.WarningMessage));
            Assert.False(m.HasTitleBlockRect);
            Assert.Empty(m.TitleBlockGridLines);
            AssertModelFinite(m);
        }

        [Fact]
        public void HugeMargins_CollapseInnerFrame_WithoutNaN()
        {
            GbtSettings s = Make("A4", true, true);
            s.MarginLeft = 150;
            s.MarginRight = 150;
            GbtPreviewModel m = GbtPreviewLayout.Build(s, W, H);

            Assert.False(m.IsValid);
            Assert.True(m.IsInnerCollapsed);
            Assert.False(m.HasTitleBlockRect);
            Assert.Empty(m.TitleBlockGridLines);
            Assert.False(string.IsNullOrEmpty(m.WarningMessage));
            AssertModelFinite(m);
        }

        [Fact]
        public void OutOfRangeMargin_UsesValidatorMessage_AndStaysFinite()
        {
            GbtSettings s = Make("A4", true, true);
            s.MarginRight = double.NaN;
            GbtFrameLayout layout;
            string error;
            Assert.False(GbtValidation.TryValidateFrameLayout(s, out layout, out error));

            GbtPreviewModel m = GbtPreviewLayout.Build(s, W, H);
            Assert.False(m.IsValid);
            Assert.Equal(error, m.WarningMessage);
            AssertModelFinite(m);
        }

        // ---------------- Parity with GbtValidation ----------------

        public static IEnumerable<object[]> ParityMatrix()
        {
            double[][] margins =
            {
                new double[] { 25, 5, 5, 5 },
                new double[] { 0, 0, 0, 0 },
                new double[] { 25, 10, 5, 5 },
                new double[] { 5, 5, 80, 80 },
                new double[] { 100, 95, 5, 5 },
                new double[] { 150, 150, 5, 5 },
                new double[] { 250, 250, 250, 250 },
                new double[] { -1, 5, 5, 5 },
                new double[] { 25, 251, 5, 5 },
                new double[] { 25, 5, double.NaN, 5 },
                new double[] { 25, 5, 5, double.PositiveInfinity },
            };
            foreach (PaperSpec p in GbtCatalog.Papers)
                foreach (bool landscape in new[] { true, false })
                    foreach (bool title in new[] { true, false })
                        foreach (double[] mg in margins)
                            yield return new object[] { p.Name, landscape, title, mg[0], mg[1], mg[2], mg[3], 1.0 };
            yield return new object[] { "A4", true, true, 25.0, 5.0, 5.0, 5.0, 0.0 };
            yield return new object[] { "A4", true, false, 25.0, 5.0, 5.0, 5.0, double.NaN };
        }

        [Theory]
        [MemberData(nameof(ParityMatrix))]
        public void IsValid_MatchesTryValidateFrameLayout(string paper, bool landscape, bool title,
            double ml, double mr, double mt, double mb, double scale)
        {
            GbtSettings s = Make(paper, landscape, title);
            s.MarginLeft = ml;
            s.MarginRight = mr;
            s.MarginTop = mt;
            s.MarginBottom = mb;
            s.Scale = scale;

            GbtFrameLayout layout;
            string error;
            bool expected = GbtValidation.TryValidateFrameLayout(s, out layout, out error);
            GbtPreviewModel m = GbtPreviewLayout.Build(s, 290, 186);

            Assert.Equal(expected, m.IsValid);
            Assert.Equal(m.IsValid, string.IsNullOrEmpty(m.WarningMessage));
            AssertModelFinite(m);
        }

        // ---------------- Degenerate control sizes ----------------

        [Theory]
        [InlineData(0.0, 0.0)]
        [InlineData(10.0, 10.0)]
        [InlineData(-50.0, -50.0)]
        [InlineData(double.NaN, double.PositiveInfinity)]
        public void TinyOrBrokenControlSize_DoesNotThrowOrProduceNaN(double w, double h)
        {
            GbtSettings valid = Make("A4", true, true);
            GbtSettings invalid = Make("A4", false, true);
            invalid.MarginRight = 10;
            GbtSettings collapsed = Make("A4", true, true);
            collapsed.MarginLeft = 150;
            collapsed.MarginRight = 150;

            foreach (GbtSettings s in new[] { valid, invalid, collapsed, null })
            {
                GbtPreviewModel m = GbtPreviewLayout.Build(s, w, h);
                Assert.True(m.PixelsPerMm > 0);
                AssertModelFinite(m);
            }
        }

        [Fact]
        public void NullSettings_FallsBackToDefaults()
        {
            GbtPreviewModel m = GbtPreviewLayout.Build(null, W, H);
            Assert.True(m.IsValid);
            Assert.Null(m.WarningMessage);
            Assert.Equal(297, m.PaperWidthMm, P);
            Assert.Equal(210, m.PaperHeightMm, P);
            Assert.True(m.HasTitleBlockRect);
        }

        [Fact]
        public void ValidLayout_PaperFitsInsideControl()
        {
            GbtPreviewModel m = GbtPreviewLayout.Build(Make("A4", true, true), W, H);
            Assert.True(m.PaperRect.X >= 0 && m.PaperRect.Y >= 0);
            Assert.True(m.PaperRect.Right <= W + 1e-9 && m.PaperRect.Bottom <= H + 1e-9);
            Assert.True(m.InnerRect.X >= m.PaperRect.X && m.InnerRect.Right <= m.PaperRect.Right + 1e-9);
            Assert.True(m.TitleBlockRect.X >= m.InnerRect.X - 1e-9 && m.TitleBlockRect.Y >= m.InnerRect.Y - 1e-9);
        }

        // ---------------- Live form input (S5-R1-01) ----------------

        [Fact]
        public void FormInput_ScaleSequence_100_0_EditMargins_50()
        {
            GbtSettings s = GbtSettings.CreateDefault(); // A4 landscape, 25/5/5/5
            GbtTitleBlockModel.ApplyScaleChange(s, 100);
            Assert.Equal("A4", s.Paper);
            Assert.True(s.Landscape);

            // 1. valid 1:100
            GbtPreviewModel m = GbtPreviewLayout.BuildForFormInput(s, "1:100", W, H);
            Assert.True(m.IsValid);
            Assert.Null(m.WarningMessage);

            // 2. typed 1:0 -> invalid, caller's last valid scale untouched
            m = GbtPreviewLayout.BuildForFormInput(s, "1:0", W, H);
            Assert.False(m.IsValid);
            Assert.StartsWith("比例无效：", m.WarningMessage);
            Assert.Equal(ScaleError("1:0"), m.WarningMessage.Substring("比例无效：".Length));
            Assert.Equal(100.0, s.Scale);
            AssertModelFinite(m);

            // 3. valid margin edits while the scale text is still 1:0 -> stays invalid
            s.MarginLeft = 30;
            s.MarginRight = 10;
            m = GbtPreviewLayout.BuildForFormInput(s, "1:0", W, H);
            Assert.False(m.IsValid);
            Assert.False(string.IsNullOrEmpty(m.WarningMessage));
            Assert.False(m.IsTitleBlockOverflow);
            Assert.Equal(100.0, s.Scale);
            AssertModelFinite(m);

            // 4. overflowing margins while the scale text is still 1:0 -> geometry still reported
            s.Landscape = false;
            s.MarginLeft = 25;
            s.MarginRight = 10;
            m = GbtPreviewLayout.BuildForFormInput(s, "1:0", W, H);
            Assert.False(m.IsValid);
            Assert.True(m.IsTitleBlockOverflow);
            Assert.True(m.HasTitleBlockRect);
            Assert.False(string.IsNullOrEmpty(m.WarningMessage));
            Assert.Equal(100.0, s.Scale);
            AssertModelFinite(m);

            // 5. valid 1:50 applied the way OnScaleChanged does, margins restored
            double scale;
            string error;
            Assert.True(GbtCatalog.TryParseScale("1:50", out scale, out error));
            GbtTitleBlockModel.ApplyScaleChange(s, scale);
            s.Landscape = true;
            s.MarginLeft = 25;
            s.MarginRight = 5;
            m = GbtPreviewLayout.BuildForFormInput(s, "1:50", W, H);
            Assert.True(m.IsValid);
            Assert.Null(m.WarningMessage);
            Assert.Equal(50.0, s.Scale);
            Assert.Equal("1:50", s.Fields[GbtTitleBlockModel.ScaleLabel]);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("1:abc")]
        [InlineData("2:10")]
        [InlineData("1:100001")]
        [InlineData("1:0")]
        public void FormInput_InvalidScaleText_IsInvalidAndDoesNotMutate(string scaleText)
        {
            GbtSettings s = GbtSettings.CreateDefault();
            GbtTitleBlockModel.ApplyScaleChange(s, 100);
            string before = Snapshot(s);

            GbtPreviewModel m = GbtPreviewLayout.BuildForFormInput(s, scaleText, W, H);

            Assert.False(m.IsValid);
            Assert.False(string.IsNullOrEmpty(m.WarningMessage));
            Assert.Equal("比例无效：" + ScaleError(scaleText), m.WarningMessage);
            Assert.False(m.IsInnerCollapsed);
            Assert.True(m.HasTitleBlockRect);
            AssertModelFinite(m);
            Assert.Equal(before, Snapshot(s));
        }

        [Theory]
        [InlineData("1:2.5", 2.5)]
        [InlineData("1：50", 50.0)]
        [InlineData("50", 50.0)]
        public void FormInput_ValidScaleText_IsValidAndDoesNotMutate(string scaleText, double expectedScale)
        {
            GbtSettings s = GbtSettings.CreateDefault();
            GbtTitleBlockModel.ApplyScaleChange(s, 100);
            string before = Snapshot(s);

            double parsed;
            string error;
            Assert.True(GbtCatalog.TryParseScale(scaleText, out parsed, out error));
            Assert.Equal(expectedScale, parsed, P);

            GbtPreviewModel m = GbtPreviewLayout.BuildForFormInput(s, scaleText, W, H);

            Assert.True(m.IsValid);
            Assert.Null(m.WarningMessage);
            AssertModelFinite(m);
            Assert.Equal(before, Snapshot(s));
        }

        [Fact]
        public void FormInput_InvalidScaleWithCollapsedMargins_ReportsBoth()
        {
            GbtSettings s = Make("A4", true, true);
            s.MarginLeft = 150;
            s.MarginRight = 150;
            GbtPreviewModel m = GbtPreviewLayout.BuildForFormInput(s, "1:0", W, H);
            Assert.False(m.IsValid);
            Assert.True(m.IsInnerCollapsed);
            Assert.False(m.HasTitleBlockRect);
            Assert.StartsWith("比例无效：", m.WarningMessage);
            AssertModelFinite(m);
        }

        // ------------------------------------------------------------------

        private static string ScaleError(string text)
        {
            double ignored;
            string error;
            Assert.False(GbtCatalog.TryParseScale(text, out ignored, out error));
            Assert.False(string.IsNullOrEmpty(error));
            return error;
        }

        private static string Snapshot(GbtSettings s)
        {
            string scaleField;
            s.Fields.TryGetValue(GbtTitleBlockModel.ScaleLabel, out scaleField);
            return string.Join("|", new[]
            {
                s.Scale.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                s.Paper, s.Landscape.ToString(), s.ShowTitleBlock.ToString(),
                s.MarginLeft.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                s.MarginRight.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                s.MarginTop.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                s.MarginBottom.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                s.SymbolScale.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                scaleField ?? "<none>",
            });
        }

        private static GbtSettings Make(string paper, bool landscape, bool title)
        {
            return new GbtSettings { Paper = paper, Landscape = landscape, ShowTitleBlock = title };
        }

        private static List<GbtPreviewLine> Horizontals(IReadOnlyList<GbtPreviewLine> lines)
        {
            var r = new List<GbtPreviewLine>();
            foreach (GbtPreviewLine l in lines) if (l.Y1 == l.Y2 && l.X1 != l.X2) r.Add(l);
            return r;
        }

        private static List<GbtPreviewLine> Verticals(IReadOnlyList<GbtPreviewLine> lines)
        {
            var r = new List<GbtPreviewLine>();
            foreach (GbtPreviewLine l in lines) if (l.X1 == l.X2 && l.Y1 != l.Y2) r.Add(l);
            return r;
        }

        private static bool Finite(double v) { return !double.IsNaN(v) && !double.IsInfinity(v); }

        private static void AssertRectFinite(GbtPreviewRect r)
        {
            Assert.NotNull(r);
            Assert.True(Finite(r.X) && Finite(r.Y) && Finite(r.Width) && Finite(r.Height), "rect not finite");
            Assert.True(r.Width >= 0 && r.Height >= 0, "rect has negative size");
        }

        private static void AssertModelFinite(GbtPreviewModel m)
        {
            Assert.NotNull(m);
            Assert.True(Finite(m.PixelsPerMm), "PixelsPerMm not finite");
            Assert.True(Finite(m.InnerWidthMm) && Finite(m.InnerHeightMm), "inner size not finite");
            Assert.False(string.IsNullOrEmpty(m.HeaderText));
            AssertRectFinite(m.PaperRect);
            AssertRectFinite(m.InnerRect);
            AssertRectFinite(m.TitleBlockRect);
            Assert.NotNull(m.TitleBlockGridLines);
            foreach (GbtPreviewLine l in m.TitleBlockGridLines)
                Assert.True(Finite(l.X1) && Finite(l.Y1) && Finite(l.X2) && Finite(l.Y2), "grid line not finite");
        }

        private static void AssertRectEqual(GbtPreviewRect a, GbtPreviewRect b)
        {
            Assert.Equal(a.X, b.X, P);
            Assert.Equal(a.Y, b.Y, P);
            Assert.Equal(a.Width, b.Width, P);
            Assert.Equal(a.Height, b.Height, P);
        }
    }
}
