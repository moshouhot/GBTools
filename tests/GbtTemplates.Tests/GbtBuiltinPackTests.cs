using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>V15-S1a: builtin-gb is a 1:1 snapshot of GbtCatalog / GbtLayerCatalog.</summary>
    public sealed class GbtBuiltinPackTests
    {
        private static readonly string[] AddOnDisciplines = { "机械", "建筑", "结构", "电气", "给排水", "暖通空调" };

        private static void AssertSameLayer(GbtLayerSpec expected, GbtLayerSpec actual)
        {
            Assert.Equal(expected.Name, actual.Name);
            Assert.Equal(expected.Aci, actual.Aci);
            Assert.Equal(expected.Linetype, actual.Linetype);
            Assert.Equal(expected.LineWeightHundredthsMm, actual.LineWeightHundredthsMm);
            Assert.Equal(expected.IsPlottable, actual.IsPlottable);
        }

        [Fact]
        public void Manifest_And_TextStyle()
        {
            GbtStandardPack p = GbtStandardPack.CreateBuiltin();
            Assert.True(p.IsBuiltin);
            Assert.Equal(GbtStandardPack.BuiltinId, p.Manifest.Id);
            Assert.Equal("builtin-gb", p.Manifest.Id);
            Assert.Equal(1, p.Manifest.SchemaVersion);
            Assert.Equal(new Version(1, 5, 0), p.Manifest.Version);
            Assert.Equal(GbtCatalog.Disciplines[0].Name, p.Manifest.DefaultDiscipline);
            Assert.Equal(GbtCatalog.Disciplines.Select(d => d.Name).ToArray(), p.Manifest.Disciplines.ToArray());
            Assert.Empty(p.Manifest.Files);

            Assert.Equal(GbtValidation.FontModeTtf, p.TextStyle.FontMode);
            Assert.Equal(GbtValidation.DefaultTtfFontFile, p.TextStyle.TtfFontFile);
            Assert.Equal(GbtValidation.DefaultShxFontFile, p.TextStyle.ShxFontFile);
            Assert.Equal(GbtValidation.DefaultBigFontFile, p.TextStyle.BigFontFile);
            Assert.False(p.DimStyle.AlignDimTextWithDimensionLine);
            Assert.Empty(p.TitleBlocks);
            Assert.Empty(p.CheckRules);
        }

        [Fact]
        public void Disciplines_MatchCatalogOneToOne()
        {
            GbtStandardPack p = GbtStandardPack.CreateBuiltin();
            DisciplineSpec[] ds = p.GetDisciplines();
            Assert.Equal(30, GbtCatalog.Disciplines.Length);
            Assert.Equal(GbtCatalog.Disciplines.Length, ds.Length);
            for (int i = 0; i < ds.Length; i++)
            {
                DisciplineSpec e = GbtCatalog.Disciplines[i];
                Assert.Equal(e.Name, ds[i].Name);
                Assert.Equal(e.Code, ds[i].Code);
                Assert.Equal(GbtCatalog.FieldCount, ds[i].Fields.Length);
                Assert.Equal(e.Fields, ds[i].Fields);
                Assert.Equal(e.Decimals, ds[i].Decimals);
                Assert.Equal(e.TextFactor, ds[i].TextFactor);
                Assert.Equal(e.UseSlashTicks, ds[i].UseSlashTicks);
                Assert.True(p.HasDiscipline(e.Name));
                Assert.Equal(e.Name, p.GetDiscipline(e.Name).Name);
            }
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("不存在的专业")]
        public void UnknownDiscipline_FallsBackLikeCatalog(string name)
        {
            GbtStandardPack p = GbtStandardPack.CreateBuiltin();
            Assert.Equal(GbtCatalog.GetDiscipline(name).Name, p.GetDiscipline(name).Name);
            Assert.Equal(GbtLayerCatalog.GetLayers(name).Select(l => l.Name).ToArray(), p.GetLayers(name).Select(l => l.Name).ToArray());
        }

        [Fact]
        public void DimPresets_AllDisciplinesAndPapers_MatchCatalog()
        {
            GbtStandardPack p = GbtStandardPack.CreateBuiltin();
            double[] scales = { 1, 2.5, 50, 0 };
            int checkedCount = 0;
            foreach (DisciplineSpec d in GbtCatalog.Disciplines)
                foreach (PaperSpec paper in GbtCatalog.Papers)
                    foreach (double scale in scales)
                    {
                        DimPreset e = GbtCatalog.GetDimPreset(d, paper, scale);
                        DimPreset a = p.GetDimPreset(p.GetDiscipline(d.Name), paper, scale);
                        Assert.Equal(e.TextHeight, a.TextHeight);
                        Assert.Equal(e.ArrowSize, a.ArrowSize);
                        Assert.Equal(e.ExtendBeyond, a.ExtendBeyond);
                        Assert.Equal(e.OffsetFromOrigin, a.OffsetFromOrigin);
                        Assert.Equal(e.TextGap, a.TextGap);
                        Assert.Equal(e.Decimals, a.Decimals);
                        Assert.Equal(e.Scale, a.Scale);
                        Assert.Equal(e.TickSize, a.TickSize);
                        if (scale == 50) checkedCount++;
                    }
            Assert.Equal(30 * 5, checkedCount);
        }

        [Fact]
        public void DimPreset_NullDiscipline_UsesDefault()
        {
            GbtStandardPack p = GbtStandardPack.CreateBuiltin();
            PaperSpec a3 = GbtCatalog.GetPaper("A3");
            DimPreset e = GbtCatalog.GetDimPreset(GbtCatalog.Disciplines[0], a3, 10);
            Assert.Equal(e.TextHeight, p.GetDimPreset(null, a3, 10).TextHeight);
            Assert.Throws<ArgumentNullException>(() => p.GetDimPreset(p.GetDiscipline("机械"), null, 10));
        }

        [Fact]
        public void Layers_MatchCatalog_8_10_8()
        {
            GbtStandardPack p = GbtStandardPack.CreateBuiltin();
            List<GbtLayerSpec> common = p.GetCommonLayers();
            List<GbtLayerSpec> expectedCommon = GbtLayerCatalog.GetCommonLayers();
            Assert.Equal(8, common.Count);
            for (int i = 0; i < 8; i++) AssertSameLayer(expectedCommon[i], common[i]);

            foreach (DisciplineSpec d in GbtCatalog.Disciplines)
            {
                List<GbtLayerSpec> expected = GbtLayerCatalog.GetLayers(d.Name);
                List<GbtLayerSpec> actual = p.GetLayers(d.Name);
                Assert.Equal(AddOnDisciplines.Contains(d.Name) ? 10 : 8, actual.Count);
                Assert.Equal(expected.Count, actual.Count);
                for (int i = 0; i < expected.Count; i++) AssertSameLayer(expected[i], actual[i]);
            }

            Assert.Equal(AddOnDisciplines.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                p.GetDisciplinesWithAddOns().OrderBy(x => x, StringComparer.Ordinal).ToArray());
            Assert.Equal(GbtLayerCatalog.DisciplinesWithAddOns.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                p.GetDisciplinesWithAddOns().OrderBy(x => x, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public void PapersAndScales_MatchCatalog()
        {
            GbtStandardPack p = GbtStandardPack.CreateBuiltin();
            Assert.Equal(GbtCatalog.Papers.Select(x => x.Name).ToArray(), p.SupportedPapers.Select(x => x.Name).ToArray());
            Assert.Equal(15, p.SupportedFramePapers.Length);
            Assert.Equal(GbtCatalog.FramePapers.Select(x => x.Name).ToArray(), p.SupportedFramePapers.Select(x => x.Name).ToArray());
            Assert.Equal(GbtCatalog.RecommendedScales, p.RecommendedScales);
            PaperSpec e = GbtCatalog.FramePapers[7];
            PaperSpec a = p.SupportedFramePapers[7];
            Assert.Equal(e.Width, a.Width);
            Assert.Equal(e.Height, a.Height);
            Assert.Equal(e.BaseTextHeight, a.BaseTextHeight);
            Assert.Equal(e.BasePaper, a.BasePaper);
            Assert.Equal(e.CadKey, a.CadKey);
            Assert.Equal(e.NoBindingMargin, a.NoBindingMargin);
        }

        [Fact]
        public void ReturnedObjects_AreIsolatedClones()
        {
            GbtStandardPack p = GbtStandardPack.CreateBuiltin();
            string originalField = GbtCatalog.Disciplines[0].Fields[0];
            string originalCode = GbtCatalog.Disciplines[0].Code;

            DisciplineSpec d = p.GetDiscipline(GbtCatalog.Disciplines[0].Name);
            d.Fields[0] = "被改动";
            d.Code = "XX";
            p.GetDisciplines()[0].TextFactor = 99;
            Assert.Equal(originalField, p.GetDiscipline(d.Name).Fields[0]);
            Assert.Equal(originalCode, p.GetDiscipline(d.Name).Code);
            Assert.NotEqual(99, p.GetDisciplines()[0].TextFactor);
            Assert.Equal(originalField, GbtCatalog.Disciplines[0].Fields[0]);
            Assert.Equal(originalCode, GbtCatalog.Disciplines[0].Code);

            p.GetCommonLayers()[0].Name = "被改动";
            p.GetLayers("机械")[9].Aci = 200;
            Assert.Equal("GBT-粗实线", p.GetCommonLayers()[0].Name);
            Assert.NotEqual((short)200, p.GetLayers("机械")[9].Aci);
            Assert.Equal("GBT-粗实线", GbtLayerCatalog.GetCommonLayers()[0].Name);

            p.SupportedPapers[0].Width = 1;
            p.SupportedFramePapers[0].Name = "被改动";
            p.RecommendedScales[0] = 12345;
            Assert.NotEqual(1, p.SupportedPapers[0].Width);
            Assert.Equal(GbtCatalog.FramePapers[0].Name, p.SupportedFramePapers[0].Name);
            Assert.Equal(GbtCatalog.RecommendedScales[0], p.RecommendedScales[0]);

            // Two snapshots never share state.
            GbtStandardPack q = GbtStandardPack.CreateBuiltin();
            Assert.Equal(originalField, q.GetDiscipline(d.Name).Fields[0]);
        }

        [Fact]
        public void ApplyTextDefaults_CopiesBuiltinFonts()
        {
            GbtStandardPack p = GbtStandardPack.CreateBuiltin();
            GbtSettings s = GbtSettings.CreateDefault();
            s.FontMode = GbtValidation.FontModeShx;
            s.TtfFontFile = "other.ttf";
            p.ApplyTextDefaults(s);
            Assert.Equal(GbtValidation.FontModeTtf, s.FontMode);
            Assert.Equal(GbtValidation.DefaultTtfFontFile, s.TtfFontFile);
            Assert.Equal(GbtValidation.DefaultShxFontFile, s.ShxFontFile);
            Assert.Equal(GbtValidation.DefaultBigFontFile, s.BigFontFile);
            Assert.Throws<ArgumentNullException>(() => p.ApplyTextDefaults(null));
        }
    }
}
