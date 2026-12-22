using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>V14-S4: GBTLAYERS catalog (pure data).</summary>
    public sealed class GbtLayerCatalogTests
    {
        private static readonly string[] CommonNames =
        {
            "GBT-粗实线", "GBT-细实线", "GBT-中心线", "GBT-虚线", "GBT-标注", "GBT-文字", "GBT-填充", "GBT-构造线",
        };

        private static readonly string[] AddOnDisciplines = { "机械", "建筑", "结构", "电气", "给排水", "暖通空调" };

        private static void AssertLayer(GbtLayerSpec l, string name, int aci, string linetype, int lw, bool plot)
        {
            Assert.Equal(name, l.Name);
            Assert.Equal(aci, (int)l.Aci);
            Assert.Equal(linetype, l.Linetype);
            Assert.Equal(lw, l.LineWeightHundredthsMm);
            Assert.Equal(plot, l.IsPlottable);
        }

        [Fact]
        public void CommonLayers_ExactDefinitions()
        {
            List<GbtLayerSpec> c = GbtLayerCatalog.GetCommonLayers();
            Assert.Equal(8, c.Count);
            AssertLayer(c[0], "GBT-粗实线", 7, "Continuous", 50, true);
            AssertLayer(c[1], "GBT-细实线", 2, "Continuous", 25, true);
            AssertLayer(c[2], "GBT-中心线", 1, "CENTER", 25, true);
            AssertLayer(c[3], "GBT-虚线", 3, "DASHED", 25, true);
            AssertLayer(c[4], "GBT-标注", 4, "Continuous", 25, true);
            AssertLayer(c[5], "GBT-文字", 7, "Continuous", 25, true);
            AssertLayer(c[6], "GBT-填充", 8, "Continuous", 18, true);
            AssertLayer(c[7], "GBT-构造线", 9, "Continuous", 13, false);
        }

        [Theory]
        [InlineData("机械", "GBT-机械-轮廓", 7, "Continuous", 50, "GBT-机械-隐藏线", 3, "DASHED", 25)]
        [InlineData("建筑", "GBT-建筑-墙体", 7, "Continuous", 50, "GBT-建筑-门窗", 3, "Continuous", 25)]
        [InlineData("结构", "GBT-结构-梁柱", 1, "Continuous", 50, "GBT-结构-钢筋", 6, "Continuous", 35)]
        [InlineData("电气", "GBT-电气-线路", 1, "Continuous", 25, "GBT-电气-设备", 3, "Continuous", 35)]
        [InlineData("给排水", "GBT-给排水-给水", 5, "Continuous", 35, "GBT-给排水-排水", 3, "Continuous", 35)]
        [InlineData("暖通空调", "GBT-暖通-风管", 4, "Continuous", 35, "GBT-暖通-设备", 6, "Continuous", 35)]
        public void AddOnDisciplines_HaveTenLayers(string discipline,
            string n1, int a1, string lt1, int w1, string n2, int a2, string lt2, int w2)
        {
            List<GbtLayerSpec> layers = GbtLayerCatalog.GetLayers(discipline);
            Assert.Equal(10, layers.Count);
            Assert.Equal(CommonNames, layers.Take(8).Select(l => l.Name));
            AssertLayer(layers[8], n1, a1, lt1, w1, true);
            AssertLayer(layers[9], n2, a2, lt2, w2, true);
        }

        [Fact]
        public void AllThirtyDisciplines_Resolve()
        {
            Assert.Equal(30, GbtCatalog.Disciplines.Length);
            foreach (DisciplineSpec d in GbtCatalog.Disciplines)
            {
                List<GbtLayerSpec> layers = GbtLayerCatalog.GetLayers(d.Name);
                int expected = AddOnDisciplines.Contains(d.Name) ? 10 : 8;
                Assert.True(expected == layers.Count, d.Name + ": " + layers.Count);
                Assert.Equal(CommonNames, layers.Take(8).Select(l => l.Name));
                foreach (GbtLayerSpec l in layers.Skip(8))
                    Assert.StartsWith("GBT-", l.Name);
            }
            Assert.Equal(AddOnDisciplines.OrderBy(x => x, StringComparer.Ordinal),
                GbtLayerCatalog.DisciplinesWithAddOns.OrderBy(x => x, StringComparer.Ordinal));
        }

        [Fact]
        public void OtherDisciplines_GetCommonLayersOnly()
        {
            foreach (string d in new[] { "土木", "化工", "通用", "消防", "测绘", "装配式" })
                Assert.Equal(CommonNames, GbtLayerCatalog.GetLayers(d).Select(l => l.Name));
        }

        [Fact]
        public void UnknownDiscipline_FollowsCatalogFallback()
        {
            string fallback = GbtCatalog.GetDiscipline("不存在的专业").Name;
            Assert.Equal(GbtLayerCatalog.GetLayers(fallback).Select(l => l.Name),
                GbtLayerCatalog.GetLayers("不存在的专业").Select(l => l.Name));
            Assert.Equal(GbtLayerCatalog.GetLayers(fallback).Count, GbtLayerCatalog.GetLayers(null).Count);
        }

        [Fact]
        public void NoDuplicates_NoReservedNames_ValidValues()
        {
            var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DisciplineSpec d in GbtCatalog.Disciplines)
            {
                List<GbtLayerSpec> layers = GbtLayerCatalog.GetLayers(d.Name);
                Assert.Equal(layers.Count, layers.Select(l => l.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
                foreach (GbtLayerSpec l in layers)
                {
                    all.Add(l.Name);
                    Assert.DoesNotContain(l.Name, GbtLayerCatalog.ReservedLayerNames);
                    Assert.InRange(l.Aci, (short)1, (short)255);
                    Assert.Contains(l.Linetype, new[] { "Continuous", "CENTER", "DASHED" });
                    Assert.Contains(l.LineWeightHundredthsMm, new[] { 13, 18, 25, 35, 50 });
                }
            }
            Assert.Equal(8 + 12, all.Count);
            foreach (string reserved in new[] { "GBT-图框", "GBT-辅助", "GBT-标题栏", "GBT-符号" })
            {
                Assert.Contains(reserved, GbtLayerCatalog.ReservedLayerNames);
                Assert.False(all.Contains(reserved), reserved);
            }
        }

        [Fact]
        public void ReturnedItems_CannotMutateCatalog()
        {
            List<GbtLayerSpec> first = GbtLayerCatalog.GetLayers("机械");
            first[0].Name = "HACKED";
            first[0].Aci = 1;
            first[0].LineWeightHundredthsMm = 0;
            first[8].IsPlottable = false;
            first.Clear();

            List<GbtLayerSpec> second = GbtLayerCatalog.GetLayers("机械");
            Assert.Equal(10, second.Count);
            AssertLayer(second[0], "GBT-粗实线", 7, "Continuous", 50, true);
            Assert.True(second[8].IsPlottable);

            List<GbtLayerSpec> common = GbtLayerCatalog.GetCommonLayers();
            common[7].IsPlottable = true;
            Assert.False(GbtLayerCatalog.GetCommonLayers()[7].IsPlottable);
            Assert.NotSame(GbtLayerCatalog.GetLayers("建筑"), GbtLayerCatalog.GetLayers("建筑"));
            Assert.NotSame(GbtLayerCatalog.GetLayers("建筑")[0], GbtLayerCatalog.GetLayers("建筑")[0]);
        }

        [Fact]
        public void Clone_CopiesAllFields()
        {
            var s = new GbtLayerSpec { Name = "X", Aci = 5, Linetype = "DASHED", LineWeightHundredthsMm = 35, IsPlottable = false };
            GbtLayerSpec c = s.Clone();
            Assert.NotSame(s, c);
            AssertLayer(c, "X", 5, "DASHED", 35, false);
        }
    }
}
