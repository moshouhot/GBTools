using System.Collections.Generic;
using Xunit;

namespace GbtTemplates.Tests
{
    public class FrameLayoutTests
    {
        private static readonly double[] Scales = { 1, 2.5, 50 };

        public static IEnumerable<object[]> LayoutCombos()
        {
            foreach (PaperSpec p in GbtCatalog.Papers)
                foreach (bool landscape in new[] { true, false })
                    foreach (bool binding in new[] { true, false })
                        foreach (double scale in Scales)
                            foreach (bool title in new[] { true, false })
                                yield return new object[] { p.Name, landscape, binding, scale, title };
        }

        [Fact]
        public void LayoutMatrix_Has120Combinations()
        {
            Assert.Equal(5, GbtCatalog.Papers.Length);
            Assert.Equal(120, new List<object[]>(LayoutCombos()).Count);
        }

        [Theory]
        [MemberData(nameof(LayoutCombos))]
        public void Layout_IsComputedInPaperMillimetres(string paper, bool landscape, bool binding, double scale, bool title)
        {
            PaperSpec p = GbtCatalog.GetPaper(paper);
            GbtSettings s = Make(paper, landscape, scale, title);
            if (binding)
            {
                s.MarginLeft = p.DefaultLeft; s.MarginRight = p.DefaultRight;
                s.MarginTop = p.DefaultTop; s.MarginBottom = p.DefaultBottom;
            }
            else
            {
                s.MarginLeft = s.MarginRight = s.MarginTop = s.MarginBottom = p.NoBindingMargin;
            }

            double paperW = landscape ? p.Width : p.Height;
            double paperH = landscape ? p.Height : p.Width;
            double innerW = paperW - s.MarginLeft - s.MarginRight;
            double innerH = paperH - s.MarginTop - s.MarginBottom;
            bool expected = title ? innerW >= 180 && innerH >= 56 : innerW >= 20 && innerH >= 20;

            GbtFrameLayout layout;
            string error;
            bool ok = GbtValidation.TryValidateFrameLayout(s, out layout, out error);

            Assert.Equal(expected, ok);
            Assert.True(ok, "Default margins must fit on every paper: " + error);
            Assert.Null(error);
            Assert.Equal(paperW, layout.PaperWidthMm, 9);
            Assert.Equal(paperH, layout.PaperHeightMm, 9);
            Assert.Equal(innerW, layout.InnerWidthMm, 9);
            Assert.Equal(innerH, layout.InnerHeightMm, 9);
            Assert.Equal(paperW * scale, layout.ModelWidth, 9);
            Assert.Equal(paperH * scale, layout.ModelHeight, 9);
            Assert.Equal(scale, layout.Scale);
        }

        // A4 portrait: paper width 210 mm. Title block needs inner width >= 180 regardless of scale.
        [Theory]
        [InlineData(1.0)]
        [InlineData(2.0)]
        [InlineData(2.5)]
        [InlineData(50.0)]
        public void TitleBlockWidthBoundary_IsScaleIndependent(double scale)
        {
            Assert.False(TitleWidth(179.9, scale));
            Assert.True(TitleWidth(180.0, scale));
            Assert.True(TitleWidth(180.1, scale));
        }

        [Theory]
        [InlineData(1.0)]
        [InlineData(2.0)]
        [InlineData(2.5)]
        [InlineData(50.0)]
        public void MinimumInnerSizeBoundary_IsScaleIndependent(double scale)
        {
            Assert.False(NoTitleWidth(19.9, scale));
            Assert.True(NoTitleWidth(20.0, scale));
            Assert.True(NoTitleWidth(20.1, scale));
            Assert.False(NoTitleHeight(19.9, scale));
            Assert.True(NoTitleHeight(20.0, scale));
            Assert.True(NoTitleHeight(20.1, scale));
        }

        [Fact]
        public void InvalidInputs_AreRejectedWithMessage()
        {
            GbtFrameLayout layout;
            string error;
            Assert.False(GbtValidation.TryValidateFrameLayout(null, out layout, out error));
            Assert.False(string.IsNullOrEmpty(error));

            GbtSettings s = Make("A4", false, 1, true);
            s.MarginRight = double.NaN;
            Assert.False(GbtValidation.TryValidateFrameLayout(s, out layout, out error));
            Assert.False(string.IsNullOrEmpty(error));

            s = Make("A4", false, 1, true);
            s.Scale = double.PositiveInfinity;
            Assert.False(GbtValidation.TryValidateFrameLayout(s, out layout, out error));
        }

        private static GbtSettings Make(string paper, bool landscape, double scale, bool title)
        {
            return new GbtSettings { Paper = paper, Landscape = landscape, Scale = scale, ShowTitleBlock = title };
        }

        private static bool TitleWidth(double innerWidth, double scale)
        {
            GbtSettings s = Make("A4", false, scale, true);
            s.MarginLeft = 25;
            s.MarginRight = 210 - 25 - innerWidth;
            s.MarginTop = 5;
            s.MarginBottom = 5;
            return Validate(s);
        }

        private static bool NoTitleWidth(double innerWidth, double scale)
        {
            GbtSettings s = Make("A4", false, scale, false);
            s.MarginLeft = 100;
            s.MarginRight = 210 - 100 - innerWidth;
            s.MarginTop = 5;
            s.MarginBottom = 5;
            return Validate(s);
        }

        private static bool NoTitleHeight(double innerHeight, double scale)
        {
            GbtSettings s = Make("A4", false, scale, false);
            s.MarginLeft = 25;
            s.MarginRight = 5;
            s.MarginTop = 250;
            s.MarginBottom = 297 - 250 - innerHeight;
            return Validate(s);
        }

        private static bool Validate(GbtSettings s)
        {
            GbtFrameLayout layout;
            string error;
            bool ok = GbtValidation.TryValidateFrameLayout(s, out layout, out error);
            Assert.Equal(ok, error == null);
            return ok;
        }
    }
}
