using System;
using System.Collections.Generic;
using Xunit;

namespace GbtTemplates.Tests
{
    public class ExtendedPaperTests
    {
        [Fact]
        public void BasePapers_StayExactlyFive_InHistoricOrder()
        {
            Assert.Equal(new[] { "A4", "A3", "A2", "A1", "A0" }, Array.ConvertAll(GbtCatalog.Papers, p => p.Name));
            foreach (PaperSpec p in GbtCatalog.Papers)
            {
                Assert.Equal(p.Name, p.BasePaper);
                Assert.Equal(p.Name, p.CadKey);
                Assert.True(GbtCatalog.IsBasePaper(p));
            }
        }

        [Fact]
        public void FramePapers_StartWithBaseInstances_ThenTenExtended()
        {
            Assert.Equal(15, GbtCatalog.FramePapers.Length);
            for (int i = 0; i < GbtCatalog.Papers.Length; i++)
                Assert.Same(GbtCatalog.Papers[i], GbtCatalog.FramePapers[i]);
            for (int i = GbtCatalog.Papers.Length; i < GbtCatalog.FramePapers.Length; i++)
                Assert.False(GbtCatalog.IsBasePaper(GbtCatalog.FramePapers[i]));
        }

        [Theory]
        [InlineData("A0+1/4", 1486, 841, "A0", "A0_P1_4")]
        [InlineData("A0+1/2", 1783, 841, "A0", "A0_P1_2")]
        [InlineData("A1+1/4", 1051, 594, "A1", "A1_P1_4")]
        [InlineData("A1+1/2", 1261, 594, "A1", "A1_P1_2")]
        [InlineData("A2+1/2", 891, 420, "A2", "A2_P1_2")]
        [InlineData("A3×3", 891, 420, "A2", "A3_X3")]
        [InlineData("A3×4", 1189, 420, "A2", "A3_X4")]
        [InlineData("A4×3", 630, 297, "A3", "A4_X3")]
        [InlineData("A4×4", 841, 297, "A3", "A4_X4")]
        [InlineData("A4×5", 1051, 297, "A3", "A4_X5")]
        public void ExtendedPaper_HasTabulatedSize_BaseAndCadKey(string name, double w, double h, string basePaper, string cadKey)
        {
            PaperSpec p;
            Assert.True(GbtCatalog.TryGetFramePaper(name, out p));
            Assert.Equal(name, p.Name);
            Assert.Equal(w, p.Width);
            Assert.Equal(h, p.Height);
            Assert.Equal(basePaper, p.BasePaper);
            Assert.Equal(cadKey, p.CadKey);
            Assert.Same(GbtCatalog.GetPaper(basePaper), GbtCatalog.GetBasePaper(p));
            Assert.Equal(GbtCatalog.GetBasePaper(p).BaseTextHeight, p.BaseTextHeight);
            Assert.Same(p, GbtCatalog.GetPaper(name));
            Assert.Same(p, GbtCatalog.GetFramePaper(name));
        }

        [Fact]
        public void CadKeys_AreUniqueAndSymbolTableSafe()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PaperSpec p in GbtCatalog.FramePapers)
            {
                Assert.True(seen.Add(p.CadKey), "duplicate CadKey " + p.CadKey);
                Assert.Equal(-1, p.CadKey.IndexOfAny(new[] { '/', '+', '×', ' ', '\\', ':', '*', '?', '"', '<', '>', '|' }));
            }
        }

        [Fact]
        public void RecommendedScales_AreTheProjectList()
        {
            Assert.Equal(new double[] { 1, 2, 2.5, 5, 10, 20, 25, 50, 100, 200, 500, 1000 }, GbtCatalog.RecommendedScales);
        }

        [Theory]
        [InlineData("a3x4", "A3×4")]
        [InlineData("  A3X4 ", "A3×4")]
        [InlineData("a4×5", "A4×5")]
        [InlineData("A2×3", "A1+1/2")]
        [InlineData("a2x3", "A1+1/2")]
        [InlineData("A1×3", "A0+1/2")]
        [InlineData("A1X3", "A0+1/2")]
        [InlineData("a0+1/4", "A0+1/4")]
        [InlineData(" a3 ", "A3")]
        public void TryGetFramePaper_AcceptsCaseWhitespaceXAndAliases(string input, string expected)
        {
            PaperSpec p;
            Assert.True(GbtCatalog.TryGetFramePaper(input, out p));
            Assert.Equal(expected, p.Name);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("B5")]
        [InlineData("A3×2")]
        [InlineData("A3*4")]
        [InlineData("A0+1/3")]
        public void TryGetFramePaper_RejectsUnknown_GetPaperFallsBackToA4(string input)
        {
            PaperSpec p;
            Assert.False(GbtCatalog.TryGetFramePaper(input, out p));
            Assert.Null(p);
            Assert.Same(GbtCatalog.Papers[0], GbtCatalog.GetPaper(input));
            Assert.Same(GbtCatalog.Papers[0], GbtCatalog.GetFramePaper(input));
        }

        [Fact]
        public void GetBasePaper_NullFallsBackToA4()
        {
            Assert.Same(GbtCatalog.Papers[0], GbtCatalog.GetBasePaper(null));
            Assert.False(GbtCatalog.IsBasePaper(null));
        }

        [Fact]
        public void Normalize_KeepsExtendedPaperAndCustomMargins()
        {
            var s = new GbtSettings { Paper = " a3x4 ", MarginLeft = 33, MarginRight = 7, MarginTop = 8, MarginBottom = 9 };
            s.Normalize();
            Assert.Equal("A3×4", s.Paper);
            Assert.Equal(33, s.MarginLeft);
            Assert.Equal(7, s.MarginRight);
            Assert.Equal(8, s.MarginTop);
            Assert.Equal(9, s.MarginBottom);
            Assert.Equal(GbtSettings.CurrentSettingsVersion, s.SettingsVersion);

            string before = GbtJson.SerializeSettings(s);
            s.Normalize();
            Assert.Equal(before, GbtJson.SerializeSettings(s));
        }

        [Fact]
        public void Json_RoundTripsExtendedPaper()
        {
            GbtSettings s = GbtSettings.CreateDefault();
            GbtTitleBlockModel.ApplyPaperChange(s, "A0+1/2");
            s.MarginLeft = 31;
            GbtSettings back = GbtJson.DeserializeSettings(GbtJson.SerializeSettings(s));
            back.Normalize();
            Assert.Equal("A0+1/2", back.Paper);
            Assert.Equal(31, back.MarginLeft);
            Assert.Equal(s.MarginRight, back.MarginRight);
            Assert.Equal(s.MarginTop, back.MarginTop);
            Assert.Equal(s.MarginBottom, back.MarginBottom);
            Assert.Equal("A0+1/2", back.Fields[GbtTitleBlockModel.PaperLabel]);
        }

        [Fact]
        public void ApplyPaperChange_ExtendedPaper_SetsMarginsFieldAndInheritedPreset()
        {
            GbtSettings s = GbtSettings.CreateDefault();
            s.Discipline = "机械";
            s.Normalize();
            GbtTitleBlockModel.ApplyPaperChange(s, "a4x3");
            Assert.Equal("A4×3", s.Paper);
            Assert.Equal("A4×3", s.Fields[GbtTitleBlockModel.PaperLabel]);
            Assert.Equal(25, s.MarginLeft);
            Assert.Equal(5, s.MarginRight);
            Assert.Equal(2.8, s.DimTextHeight, 9);
            Assert.Equal(2.8, s.TitleTextHeight, 9);

            s.BindingMargin = false;
            GbtTitleBlockModel.ApplyPaperChange(s, "A0+1/4");
            Assert.Equal(20, s.MarginLeft);
            Assert.Equal(20, s.MarginRight);
            Assert.Equal(20, s.MarginTop);
            Assert.Equal(20, s.MarginBottom);
            Assert.Equal(4.0, s.DimTextHeight, 9);
        }

        [Theory]
        [InlineData("A0+1/4", 4.0, "GBT_TB_MECH_A0_P1_4_T40_GEN_v3")]
        [InlineData("A1+1/2", 3.5, "GBT_TB_MECH_A1_P1_2_T35_GEN_v3")]
        [InlineData("A2+1/2", 3.0, "GBT_TB_MECH_A2_P1_2_T30_GEN_v3")]
        [InlineData("A3×4", 3.0, "GBT_TB_MECH_A3_X4_T30_GEN_v3")]
        [InlineData("A4×5", 2.8, "GBT_TB_MECH_A4_X5_T28_GEN_v3")]
        [InlineData("A3", 3.5, "GBT_TB_MECH_A3_T35_GEN_v3")]
        [InlineData("A4", 2.5, "GBT_TB_MECH_A4_T25_GEN_v3")]
        public void TitleBlockName_UsesCadKey(string paper, double textHeight, string expected)
        {
            var s = new GbtSettings { Discipline = "机械", Paper = paper, TitleTextHeight = textHeight };
            s.Normalize();
            string name = GbtTitleBlockModel.GetTitleBlockName(s);
            Assert.Equal(expected, name);
            Assert.Equal(-1, name.IndexOfAny(new[] { '/', '+', '×' }));
        }

        public static IEnumerable<object[]> FramePaperCombos()
        {
            foreach (PaperSpec p in GbtCatalog.FramePapers)
                foreach (bool landscape in new[] { true, false })
                    foreach (bool binding in new[] { true, false })
                        foreach (bool title in new[] { true, false })
                            yield return new object[] { p.Name, landscape, binding, title };
        }

        [Theory]
        [MemberData(nameof(FramePaperCombos))]
        public void EveryFramePaper_DefaultMarginsValidate_AndPreviewAgrees(string paper, bool landscape, bool binding, bool title)
        {
            GbtSettings s = GbtSettings.CreateDefault();
            s.Landscape = landscape;
            s.BindingMargin = binding;
            s.ShowTitleBlock = title;
            GbtTitleBlockModel.ApplyPaperChange(s, paper);
            Assert.Equal(paper, s.Paper);

            GbtFrameLayout layout;
            string error;
            bool ok = GbtValidation.TryValidateFrameLayout(s, out layout, out error);
            Assert.True(ok, error);
            PaperSpec p = GbtCatalog.GetPaper(paper);
            Assert.Equal(landscape ? p.Width : p.Height, layout.PaperWidthMm, 9);
            Assert.Equal(landscape ? p.Height : p.Width, layout.PaperHeightMm, 9);

            GbtPreviewModel preview = GbtPreviewLayout.Build(s, 400, 300);
            Assert.Equal(ok, preview.IsValid);
        }
    }
}
