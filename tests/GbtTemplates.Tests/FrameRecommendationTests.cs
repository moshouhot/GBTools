using System;
using System.Collections.Generic;
using Xunit;

namespace GbtTemplates.Tests
{
    public class FrameRecommendationTests
    {
        private static GbtSettings A3Template(bool landscape = true, bool title = true)
        {
            GbtSettings s = GbtSettings.CreateDefault();
            s.Landscape = landscape;
            s.ShowTitleBlock = title;
            GbtTitleBlockModel.ApplyPaperChange(s, "A3");
            return s;
        }

        private static GbtFrameFitRequest A3Request(double w, double h, double scale = 1, bool title = true,
            GbtFrameOrientation orientation = GbtFrameOrientation.Landscape)
        {
            return new GbtFrameFitRequest
            {
                Width = w,
                Height = h,
                Template = A3Template(true, title),
                Orientation = orientation,
                AllowedPapers = new[] { "A3" },
                AllowedScales = new[] { scale },
            };
        }

        private static GbtFrameFitResult Fit(GbtFrameFitRequest request)
        {
            GbtFrameFitResult result;
            string error;
            Assert.True(GbtFrameRecommendation.TryRecommend(request, out result, out error), error);
            Assert.Null(error);
            Assert.NotNull(result);
            return result;
        }

        private static string Fail(GbtFrameFitRequest request)
        {
            GbtFrameFitResult result;
            string error;
            Assert.False(GbtFrameRecommendation.TryRecommend(request, out result, out error));
            Assert.Null(result);
            Assert.False(string.IsNullOrEmpty(error));
            return error;
        }

        private static void AssertRect(GbtPaperRect r, double x, double y, double w, double h)
        {
            Assert.Equal(x, r.X, 9);
            Assert.Equal(y, r.Y, 9);
            Assert.Equal(w, r.Width, 9);
            Assert.Equal(h, r.Height, 9);
        }

        // ------------------------------------------------------------------
        // Drawable regions
        // ------------------------------------------------------------------

        [Fact]
        public void Regions_A3LandscapeWithTitle_AreAboveAndLeftOfTitle()
        {
            GbtSettings s = A3Template();
            GbtFrameLayout layout;
            string error;
            Assert.True(GbtValidation.TryValidateFrameLayout(s, out layout, out error), error);

            List<GbtDrawableRegion> regions = GbtFrameRecommendation.GetDrawableRegions(s, layout);
            Assert.Equal(2, regions.Count);
            Assert.Equal(GbtFrameRegion.AboveTitle, regions[0].Region);
            AssertRect(regions[0].Rect, 27, 63, 386, 227);
            Assert.Equal(220, regions[0].Rect.CenterX, 9);
            Assert.Equal(176.5, regions[0].Rect.CenterY, 9);
            Assert.Equal(GbtFrameRegion.LeftOfTitle, regions[1].Region);
            AssertRect(regions[1].Rect, 27, 7, 206, 283);
            Assert.Equal(130, regions[1].Rect.CenterX, 9);
            Assert.Equal(148.5, regions[1].Rect.CenterY, 9);
        }

        [Fact]
        public void Regions_WithoutTitle_IsSingleFullRegion()
        {
            GbtSettings s = A3Template(true, false);
            GbtFrameLayout layout;
            string error;
            Assert.True(GbtValidation.TryValidateFrameLayout(s, out layout, out error), error);
            List<GbtDrawableRegion> regions = GbtFrameRecommendation.GetDrawableRegions(s, layout, 0);
            Assert.Single(regions);
            Assert.Equal(GbtFrameRegion.Full, regions[0].Region);
            AssertRect(regions[0].Rect, 25, 5, 390, 287);
        }

        [Fact]
        public void Regions_InvalidInput_IsEmpty()
        {
            GbtSettings s = A3Template();
            GbtFrameLayout layout;
            string error;
            Assert.True(GbtValidation.TryValidateFrameLayout(s, out layout, out error), error);
            Assert.Empty(GbtFrameRecommendation.GetDrawableRegions(null, layout));
            Assert.Empty(GbtFrameRecommendation.GetDrawableRegions(s, null));
            Assert.Empty(GbtFrameRecommendation.GetDrawableRegions(s, layout, double.NaN));
            Assert.Empty(GbtFrameRecommendation.GetDrawableRegions(s, layout, -1));
            // A clearance that swallows the whole inner frame leaves no region.
            Assert.Empty(GbtFrameRecommendation.GetDrawableRegions(s, layout, 200));
        }

        // ------------------------------------------------------------------
        // Plan samples (A3 landscape, title block, C = 2)
        // ------------------------------------------------------------------

        [Fact]
        public void Wide_380x220_GoesAboveTitle()
        {
            GbtFrameFitResult r = Fit(A3Request(380, 220));
            Assert.Equal(GbtFrameRegion.AboveTitle, r.Region);
            AssertRect(r.ContentRect, 27, 63, 386, 227);
            Assert.Equal("A3", r.Settings.Paper);
            Assert.True(r.Settings.Landscape);
            Assert.Equal(1, r.Settings.Scale);
        }

        [Fact]
        public void Tall_200x275_GoesLeftOfTitle_WhenLandscapeIsForced()
        {
            GbtFrameFitResult r = Fit(A3Request(200, 275));
            Assert.Equal(GbtFrameRegion.LeftOfTitle, r.Region);
            AssertRect(r.ContentRect, 27, 7, 206, 283);
        }

        [Fact]
        public void Tall_200x275_Auto_PrefersPortraitWithMoreSlack()
        {
            // Portrait A3 AboveTitle is 263×350: slack 0.214 beats landscape LeftOfTitle (0.029).
            GbtFrameFitResult r = Fit(A3Request(200, 275, orientation: GbtFrameOrientation.Auto));
            Assert.False(r.Settings.Landscape);
            Assert.Equal(GbtFrameRegion.AboveTitle, r.Region);
            AssertRect(r.ContentRect, 27, 63, 263, 350);
        }

        [Fact]
        public void Big_380x275_FailsWithTitle_FitsWithoutTitle()
        {
            Assert.Equal(GbtFrameRecommendation.NoFitMessage, Fail(A3Request(380, 275)));

            GbtFrameFitResult r = Fit(A3Request(380, 275, title: false));
            Assert.Equal(GbtFrameRegion.Full, r.Region);
            AssertRect(r.ContentRect, 27, 7, 386, 283);
        }

        [Fact]
        public void Boundary_ExactRegionFits_SlightlyLargerFails()
        {
            Assert.Equal(GbtFrameRegion.AboveTitle, Fit(A3Request(386, 227)).Region);
            Fail(A3Request(386.01, 227));
            Fail(A3Request(386, 227.01));
        }

        [Fact]
        public void Centre_AtOneToTen_GivesExpectedOrigin()
        {
            GbtFrameFitResult r = Fit(A3Request(3800, 2200, scale: 10));
            Assert.Equal(GbtFrameRegion.AboveTitle, r.Region);
            Assert.Equal(10, r.Settings.Scale);
            Assert.Equal("1:10", r.Settings.Fields[GbtTitleBlockModel.ScaleLabel]);
            Assert.Equal(-2200, r.OffsetX, 9);
            Assert.Equal(-1765, r.OffsetY, 9);

            double ox, oy;
            GbtFrameFitResult.ComputeFrameOrigin(10000, 5000, r.ContentRect, r.Settings.Scale, out ox, out oy);
            Assert.Equal(7800, ox, 9);
            Assert.Equal(3235, oy, 9);
            Assert.Equal(10000 + r.OffsetX, ox, 9);
            Assert.Equal(5000 + r.OffsetY, oy, 9);

            // Model box (380×220 paper mm) is centred in the content rect (centre 220, 176.5).
            Assert.Equal(30, (10000 - 1900 - ox) / 10, 9);
            Assert.Equal(410, (10000 + 1900 - ox) / 10, 9);
            Assert.Equal(66.5, (5000 - 1100 - oy) / 10, 9);
            Assert.Equal(286.5, (5000 + 1100 - oy) / 10, 9);
        }

        [Fact]
        public void ComputeFrameOrigin_NullRect_Throws()
        {
            double x, y;
            Assert.Throws<ArgumentNullException>(() => GbtFrameFitResult.ComputeFrameOrigin(0, 0, null, 1, out x, out y));
        }

        // ------------------------------------------------------------------
        // Ranking
        // ------------------------------------------------------------------

        [Fact]
        public void Default_SmallBox_PicksA4OneToOneLandscape()
        {
            GbtFrameFitResult r = Fit(new GbtFrameFitRequest { Width = 100, Height = 50 });
            Assert.Equal("A4", r.Settings.Paper);
            Assert.Equal(1, r.Settings.Scale);
            Assert.True(r.Settings.Landscape);
            Assert.Equal(GbtFrameRegion.AboveTitle, r.Region);
        }

        [Fact]
        public void Ranking_SmallerScaleBeatsSmallerPaper()
        {
            // 420×250 does not fit A4 or A3 at 1:1 but A3 at 1:2; any larger paper at 1:1 wins.
            GbtFrameFitResult r = Fit(new GbtFrameFitRequest { Width = 420, Height = 250 });
            Assert.Equal(1, r.Settings.Scale);
            Assert.NotEqual("A3", r.Settings.Paper);
            Assert.NotEqual("A4", r.Settings.Paper);
        }

        [Fact]
        public void Ranking_SameScale_SmallerAreaWins()
        {
            // Fits A4×3 (630×297) above the title block at 1:1, also A2, A1 ...
            GbtFrameFitResult r = Fit(new GbtFrameFitRequest { Width = 560, Height = 150, AllowedScales = new double[] { 1 } });
            Assert.Equal("A4×3", r.Settings.Paper);
        }

        [Fact]
        public void Ranking_IsIndependentOfAllowedListOrder()
        {
            var a = new GbtFrameFitRequest { Width = 800, Height = 300, AllowedPapers = new[] { "A1", "A3×3", "A2+1/2" }, AllowedScales = new double[] { 5, 1 } };
            var b = new GbtFrameFitRequest { Width = 800, Height = 300, AllowedPapers = new[] { "A2+1/2", "A1", "A3×3" }, AllowedScales = new double[] { 1, 5 } };
            GbtFrameFitResult ra = Fit(a), rb = Fit(b);
            Assert.Equal(ra.Settings.Paper, rb.Settings.Paper);
            Assert.Equal(ra.Settings.Scale, rb.Settings.Scale);
            Assert.Equal(ra.Region, rb.Region);
            // Same size, both extended: catalog order puts A2+1/2 first.
            Assert.Equal("A2+1/2", ra.Settings.Paper);
        }

        [Fact]
        public void DuplicateSize_DefaultsToA3x3_UnlessTemplateUsesA2Half()
        {
            var request = new GbtFrameFitRequest { Width = 800, Height = 300, AllowedScales = new double[] { 1 } };
            GbtFrameFitResult r = Fit(request);
            Assert.Equal("A3×3", r.Settings.Paper);
            Assert.Equal(GbtFrameRegion.AboveTitle, r.Region);
            AssertRect(r.ContentRect, 27, 68, 852, 340);

            GbtSettings template = GbtSettings.CreateDefault();
            GbtTitleBlockModel.ApplyPaperChange(template, "A2+1/2");
            request.Template = template;
            Assert.Equal("A2+1/2", Fit(request).Settings.Paper);
        }

        [Fact]
        public void Orientation_ForcedPortrait_OnlyReturnsPortrait()
        {
            GbtFrameFitResult r = Fit(new GbtFrameFitRequest { Width = 100, Height = 50, Orientation = GbtFrameOrientation.Portrait });
            Assert.False(r.Settings.Landscape);
            Assert.Equal(GbtFrameRegion.AboveTitle, r.Region);
        }

        [Fact]
        public void Orientation_Tie_PrefersTemplateOrientation()
        {
            // No title block, 10 mm margins on A4: Full region 273×186 vs 186×273. A tiny square has
            // exactly equal slack in both orientations, so the template orientation decides.
            GbtSettings template = GbtSettings.CreateDefault();
            template.Landscape = false;
            template.ShowTitleBlock = false;
            GbtTitleBlockModel.ApplyBindingMarginChange(template, false);
            var request = new GbtFrameFitRequest { Width = 1e-4, Height = 1e-4, Template = template };
            GbtFrameFitResult r = Fit(request);
            Assert.False(r.Settings.Landscape);

            template.Landscape = true;
            Assert.True(Fit(request).Settings.Landscape);
        }

        // ------------------------------------------------------------------
        // Margin modes
        // ------------------------------------------------------------------

        [Fact]
        public void KeepTemplateMargins_UsesCustomMargins()
        {
            GbtSettings template = A3Template();
            template.MarginLeft = 30;
            template.MarginRight = 15;
            template.MarginTop = 15;
            template.MarginBottom = 15;
            var request = new GbtFrameFitRequest
            {
                Width = 100, Height = 50, Template = template, UsePaperDefaultMargins = false,
                Orientation = GbtFrameOrientation.Landscape,
                AllowedPapers = new[] { "A3" }, AllowedScales = new double[] { 1 },
            };
            GbtFrameFitResult r = Fit(request);
            Assert.Equal(30, r.Settings.MarginLeft);
            Assert.Equal(15, r.Settings.MarginRight);
            Assert.Equal(15, r.Settings.MarginTop);
            Assert.Equal(15, r.Settings.MarginBottom);
            Assert.Equal(GbtFrameRegion.AboveTitle, r.Region);
            AssertRect(r.ContentRect, 32, 73, 371, 207);

            request.UsePaperDefaultMargins = true;
            r = Fit(request);
            Assert.Equal(25, r.Settings.MarginLeft);
            Assert.Equal(5, r.Settings.MarginRight);
            AssertRect(r.ContentRect, 27, 63, 386, 227);
        }

        [Fact]
        public void KeepTemplateMargins_StillSyncsPaperFieldAndPreset()
        {
            GbtSettings template = A3Template();
            template.MarginLeft = 30;
            var request = new GbtFrameFitRequest
            {
                Width = 100, Height = 50, Template = template, UsePaperDefaultMargins = false,
                AllowedPapers = new[] { "A0+1/4" }, AllowedScales = new double[] { 1 },
            };
            GbtFrameFitResult r = Fit(request);
            Assert.Equal("A0+1/4", r.Settings.Paper);
            Assert.Equal("A0+1/4", r.Settings.Fields[GbtTitleBlockModel.PaperLabel]);
            Assert.Equal(30, r.Settings.MarginLeft);
            Assert.Equal(4.0, r.Settings.DimTextHeight, 9);
        }

        [Fact]
        public void PaperDefaultMargins_WithoutBinding_UseNoBindingMargin()
        {
            GbtSettings template = A3Template();
            GbtTitleBlockModel.ApplyBindingMarginChange(template, false);
            var request = new GbtFrameFitRequest
            {
                Width = 100, Height = 50, Template = template,
                Orientation = GbtFrameOrientation.Landscape,
                AllowedPapers = new[] { "A3" }, AllowedScales = new double[] { 1 },
            };
            GbtFrameFitResult r = Fit(request);
            Assert.Equal(10, r.Settings.MarginLeft);
            AssertRect(r.ContentRect, 12, 68, 396, 217);
        }

        // ------------------------------------------------------------------
        // Invariants
        // ------------------------------------------------------------------

        [Fact]
        public void TemplateIsNeverMutated()
        {
            GbtSettings template = A3Template();
            template.MarginLeft = 33;
            string before = GbtJson.SerializeSettings(template);
            Fit(new GbtFrameFitRequest { Width = 5000, Height = 3000, Template = template, UsePaperDefaultMargins = true });
            Fit(new GbtFrameFitRequest { Width = 5000, Height = 3000, Template = template, UsePaperDefaultMargins = false });
            Assert.Equal(before, GbtJson.SerializeSettings(template));
        }

        public static IEnumerable<object[]> FitSamples()
        {
            double[] sizes = { 1, 37, 150, 386, 999, 2500, 12000, 85000 };
            foreach (double w in sizes)
                foreach (double h in sizes)
                    foreach (bool keepMargins in new[] { false, true })
                        yield return new object[] { w, h, keepMargins };
        }

        [Theory]
        [MemberData(nameof(FitSamples))]
        public void Result_ContentInsideFrame_NeverOverlapsTitleBlock(double w, double h, bool keepMargins)
        {
            GbtSettings template = GbtSettings.CreateDefault();
            var request = new GbtFrameFitRequest { Width = w, Height = h, Template = template, UsePaperDefaultMargins = !keepMargins };
            GbtFrameFitResult r;
            string error;
            if (!GbtFrameRecommendation.TryRecommend(request, out r, out error))
            {
                Assert.Equal(GbtFrameRecommendation.NoFitMessage, error);
                return;
            }

            GbtSettings s = r.Settings;
            GbtFrameLayout layout;
            Assert.True(GbtValidation.TryValidateFrameLayout(s, out layout, out error), error);
            Assert.Equal(layout.PaperWidthMm, r.Layout.PaperWidthMm, 9);
            Assert.Equal(layout.PaperHeightMm, r.Layout.PaperHeightMm, 9);
            Assert.Equal(s.Scale, r.Layout.Scale, 9);

            // Selection centred at an arbitrary model point, mapped back to paper mm.
            const double cx = 123456.5, cy = -9876.25;
            double ox = cx + r.OffsetX, oy = cy + r.OffsetY;
            double n = s.Scale;
            double x0 = (cx - w / 2 - ox) / n, x1 = (cx + w / 2 - ox) / n;
            double y0 = (cy - h / 2 - oy) / n, y1 = (cy + h / 2 - oy) / n;
            const double tol = 1e-6;

            // Inside the inner frame, clearance included.
            double c = GbtFrameRecommendation.DefaultClearanceMm;
            Assert.True(x0 >= s.MarginLeft + c - tol);
            Assert.True(y0 >= s.MarginBottom + c - tol);
            Assert.True(x1 <= layout.PaperWidthMm - s.MarginRight - c + tol);
            Assert.True(y1 <= layout.PaperHeightMm - s.MarginTop - c + tol);

            // Inside the reported content rect.
            Assert.True(x0 >= r.ContentRect.X - tol && x1 <= r.ContentRect.Right + tol);
            Assert.True(y0 >= r.ContentRect.Y - tol && y1 <= r.ContentRect.Top + tol);

            if (s.ShowTitleBlock)
            {
                double tx0 = layout.PaperWidthMm - s.MarginRight - GbtCatalog.TitleBlockWidth;
                double tx1 = layout.PaperWidthMm - s.MarginRight;
                double ty0 = s.MarginBottom, ty1 = s.MarginBottom + GbtCatalog.TitleBlockHeight;
                bool overlaps = x0 < tx1 - tol && x1 > tx0 + tol && y0 < ty1 - tol && y1 > ty0 + tol;
                Assert.False(overlaps, "content overlaps title block");
            }
        }

        [Fact]
        public void LongLine_ZeroHeight_IsAccepted()
        {
            // 300 mm does not fit any A4 region at 1:1 (max 263 / 283), but A3 does: scale ranks first.
            GbtFrameFitResult r = Fit(new GbtFrameFitRequest { Width = 300, Height = 0 });
            Assert.Equal(1, r.Settings.Scale);
            Assert.Equal("A3", r.Settings.Paper);
            r = Fit(new GbtFrameFitRequest { Width = 0, Height = 300 });
            Assert.Equal(1, r.Settings.Scale);
            Assert.Equal("A3", r.Settings.Paper);
        }

        [Fact]
        public void NothingFits_ReturnsNoFitMessage()
        {
            var request = new GbtFrameFitRequest { Width = 1e9, Height = 1e9 };
            Assert.Equal(GbtFrameRecommendation.NoFitMessage, Fail(request));
        }

        // ------------------------------------------------------------------
        // Input validation
        // ------------------------------------------------------------------

        [Fact]
        public void NullRequest_Fails()
        {
            Fail(null);
        }

        [Theory]
        [InlineData(double.NaN, 10)]
        [InlineData(10, double.NaN)]
        [InlineData(double.PositiveInfinity, 10)]
        [InlineData(10, double.NegativeInfinity)]
        [InlineData(-1, 10)]
        [InlineData(10, -0.5)]
        [InlineData(0, 0)]
        [InlineData(1e-7, 1e-7)]
        public void InvalidSize_Fails(double w, double h)
        {
            string error = Fail(new GbtFrameFitRequest { Width = w, Height = h });
            Assert.NotEqual(GbtFrameRecommendation.NoFitMessage, error);
        }

        [Theory]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(-0.1)]
        public void InvalidClearance_Fails(double clearance)
        {
            Fail(new GbtFrameFitRequest { Width = 10, Height = 10, ClearanceMm = clearance });
        }

        [Fact]
        public void ZeroClearance_IsAllowed()
        {
            GbtFrameFitResult r = Fit(new GbtFrameFitRequest
            {
                Width = 390, Height = 231, ClearanceMm = 0,
                Template = A3Template(), Orientation = GbtFrameOrientation.Landscape,
                AllowedPapers = new[] { "A3" }, AllowedScales = new double[] { 1 },
            });
            AssertRect(r.ContentRect, 25, 61, 390, 231);
        }

        [Fact]
        public void EmptyOrInvalidPaperList_Fails()
        {
            Fail(new GbtFrameFitRequest { Width = 10, Height = 10, AllowedPapers = new string[0] });
            Fail(new GbtFrameFitRequest { Width = 10, Height = 10, AllowedPapers = new[] { "B5", null, "", "A3*4" } });
        }

        [Fact]
        public void EmptyOrInvalidScaleList_Fails()
        {
            Fail(new GbtFrameFitRequest { Width = 10, Height = 10, AllowedScales = new double[0] });
            Fail(new GbtFrameFitRequest { Width = 10, Height = 10, AllowedScales = new[] { 0, -1, double.NaN, double.PositiveInfinity, 1e9 } });
        }

        [Fact]
        public void InvalidEntriesAreSkipped_ValidOnesUsed()
        {
            GbtFrameFitResult r = Fit(new GbtFrameFitRequest
            {
                Width = 100, Height = 50,
                AllowedPapers = new[] { "B5", "a3x4" },
                AllowedScales = new[] { double.NaN, -2, 5 },
            });
            Assert.Equal("A3×4", r.Settings.Paper);
            Assert.Equal(5, r.Settings.Scale);
        }
    }
}
