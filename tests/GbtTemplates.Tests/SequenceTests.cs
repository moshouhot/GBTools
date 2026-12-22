using System.Collections.Generic;
using Xunit;

namespace GbtTemplates.Tests
{
    public class SequenceTests
    {
        // ------------------------------------------------------------------
        // TryIncrement: supported whole-string patterns
        // ------------------------------------------------------------------

        [Theory]
        // Pure ASCII digits (zero-padding kept, expands on overflow)
        [InlineData("0", "1")]
        [InlineData("1", "2")]
        [InlineData("9", "10")]
        [InlineData("009", "010")]
        [InlineData("000", "001")]
        [InlineData("099", "100")]
        [InlineData("999", "1000")]
        [InlineData("9223372036854775807", "9223372036854775808")]
        [InlineData("99999999999999999999", "100000000000000000000")]
        [InlineData("000000000000000000000000000009", "000000000000000000000000000010")]
        // Pure ASCII uppercase (bijective base-26)
        [InlineData("A", "B")]
        [InlineData("Y", "Z")]
        [InlineData("Z", "AA")]
        [InlineData("AZ", "BA")]
        [InlineData("ZZ", "AAA")]
        [InlineData("AP", "AQ")]
        [InlineData("ZZZZZZZZZZZZZZZZZZZZ", "AAAAAAAAAAAAAAAAAAAAA")]
        // Pure ASCII lowercase
        [InlineData("a", "b")]
        [InlineData("z", "aa")]
        [InlineData("az", "ba")]
        [InlineData("zz", "aaa")]
        // Letter prefix + optional '-' + digits
        [InlineData("K1", "K2")]
        [InlineData("N1", "N2")]
        [InlineData("N9", "N10")]
        [InlineData("V-101", "V-102")]
        [InlineData("PI-009", "PI-010")]
        [InlineData("PI-101", "PI-102")]
        [InlineData("v-099", "v-100")]
        [InlineData("Ab-99", "Ab-100")]
        [InlineData("TIC-99999999999999999999", "TIC-100000000000000000000")]
        public void TryIncrement_SupportedPatterns(string value, string expected)
        {
            string next;
            Assert.True(GbtSequence.TryIncrement(value, out next));
            Assert.Equal(expected, next);
        }

        [Theory]
        [InlineData((string)null)]
        [InlineData("")]
        [InlineData(" ")]
        [InlineData("\t")]
        [InlineData(" 009")]
        [InlineData("009 ")]
        [InlineData(" A")]
        [InlineData("K1 ")]
        [InlineData("±0.000")]
        [InlineData("+3.500")]
        [InlineData("-1.200")]
        [InlineData("-1")]
        [InlineData("+1")]
        [InlineData("0.02")]
        [InlineData("1.5")]
        [InlineData("Ra 3.2")]
        [InlineData("X=0.000")]
        [InlineData("Y=12.300")]
        [InlineData("X=100")]
        [InlineData("1%")]
        [InlineData("1:100")]
        [InlineData("V-101A")]
        [InlineData("A1B2")]
        [InlineData("A--001")]
        [InlineData("A-")]
        [InlineData("-A1")]
        [InlineData("1A")]
        [InlineData("Aa")]
        [InlineData("aZ")]
        [InlineData("AP-")]
        [InlineData("０１２")]
        [InlineData("Ａ")]
        [InlineData("水位")]
        [InlineData("测点一")]
        [InlineData("自由文字123")]
        [InlineData("⊥")]
        [InlineData("A\n")]
        [InlineData("K1\r\n")]
        [InlineData("1\n2")]
        public void TryIncrement_RejectsUnsupported_KeepsValue(string value)
        {
            string next;
            Assert.False(GbtSequence.TryIncrement(value, out next));
            Assert.Same(value, next);
        }

        [Fact]
        public void TryIncrement_IsRepeatable()
        {
            string v = "098";
            for (int i = 0; i < 3; i++) Assert.True(GbtSequence.TryIncrement(v, out v));
            Assert.Equal("101", v);

            v = "Y";
            for (int i = 0; i < 3; i++) Assert.True(GbtSequence.TryIncrement(v, out v));
            Assert.Equal("AB", v);
        }

        // ------------------------------------------------------------------
        // CreateValues
        // ------------------------------------------------------------------

        [Fact]
        public void CreateValues_NoOverrides_UsesDefaults()
        {
            Dictionary<string, string> v = GbtSequence.CreateValues(Def("tolerance"));
            Assert.Equal(3, v.Count);
            Assert.Equal("⊥", v["TOL_TYPE"]);
            Assert.Equal("0.02", v["TOL_VALUE"]);
            Assert.Equal("A", v["TOL_DATUM"]);
        }

        [Fact]
        public void CreateValues_AppliesOverrides_IgnoresUnknown_NormalizesNull()
        {
            var overrides = new Dictionary<string, string>
            {
                { "DETAIL_NO", "7" },
                { "SHEET_NO", null },
                { "UNKNOWN", "x" },
                { "detail_no", "lowercase tag is a different key" },
            };
            Dictionary<string, string> v = GbtSequence.CreateValues(Def("index"), overrides);
            Assert.Equal(2, v.Count);
            Assert.Equal("7", v["DETAIL_NO"]);
            Assert.Equal("A", v["SHEET_NO"]);
            Assert.False(v.ContainsKey("UNKNOWN"));
            Assert.False(v.ContainsKey("detail_no"));
            Assert.Equal(4, overrides.Count);
            Assert.Null(overrides["SHEET_NO"]);
        }

        [Fact]
        public void CreateValues_PreservesExplicitEmpty()
        {
            var overrides = new Dictionary<string, string> { { "PILE_NO", "" } };
            Dictionary<string, string> v = GbtSequence.CreateValues(Def("pile"), overrides);
            Assert.Equal("", v["PILE_NO"]);
        }

        [Fact]
        public void CreateValues_ReturnsFreshDictionary()
        {
            GbtSymbolDefinition def = Def("datum");
            Dictionary<string, string> a = GbtSequence.CreateValues(def);
            a["DATUM"] = "mutated";
            Assert.Equal("A", GbtSequence.CreateValues(def)["DATUM"]);
            Assert.Equal("A", def.Attributes[0].DefaultValue);
        }

        [Theory]
        [InlineData("flow")]
        [InlineData("valve")]
        [InlineData("north")]
        [InlineData("centerline")]
        public void PureGeometrySymbol_YieldsEmptyValues(string key)
        {
            var current = new Dictionary<string, string> { { "ANY", "1" } };
            Assert.Empty(GbtSequence.CreateValues(Def(key), current));
            Assert.Empty(GbtSequence.NextValues(Def(key), current));
            string summary;
            Assert.False(GbtSequence.CanIncrementAny(Def(key), current, out summary));
            Assert.Equal("", summary);
        }

        // ------------------------------------------------------------------
        // NextValues: business-level positive and negative controls
        // ------------------------------------------------------------------

        [Fact]
        public void Index_IncrementsDetailOnly_KeepsSheet()
        {
            Dictionary<string, string> next = GbtSequence.NextValues(Def("index"), Values("DETAIL_NO", "1", "SHEET_NO", "A"));
            Assert.Equal("2", next["DETAIL_NO"]);
            Assert.Equal("A", next["SHEET_NO"]);

            next = GbtSequence.NextValues(Def("index"), next);
            Assert.Equal("3", next["DETAIL_NO"]);
            Assert.Equal("A", next["SHEET_NO"]);
        }

        [Fact]
        public void Index_FromDefaults_WhenCurrentIsNull()
        {
            Dictionary<string, string> next = GbtSequence.NextValues(Def("index"), null);
            Assert.Equal("2", next["DETAIL_NO"]);
            Assert.Equal("A", next["SHEET_NO"]);
        }

        [Theory]
        [InlineData("datum", "DATUM", "Z", "AA")]
        [InlineData("datum", "DATUM", "A", "B")]
        [InlineData("section", "SECTION_NO", "9", "10")]
        [InlineData("axis", "AXIS_NO", "099", "100")]
        [InlineData("axis", "AXIS_NO", "C", "D")]
        [InlineData("equip_tag", "EQUIP_TAG", "V-101", "V-102")]
        [InlineData("instrument", "INSTR_TAG", "PI-009", "PI-010")]
        [InlineData("nozzle", "NOZZLE_NO", "N1", "N2")]
        [InlineData("survey_point", "POINT_NO", "K1", "K2")]
        [InlineData("pile", "PILE_NO", "1", "2")]
        public void IncrementableSlot_Advances(string key, string tag, string value, string expected)
        {
            Dictionary<string, string> next = GbtSequence.NextValues(Def(key), Values(tag, value));
            Assert.Equal(expected, next[tag]);
        }

        [Theory]
        [InlineData("equip_tag", "EQUIP_TAG", "V-101A")]
        [InlineData("instrument", "INSTR_TAG", "自由文字123")]
        [InlineData("axis", "AXIS_NO", "1/A")]
        [InlineData("pile", "PILE_NO", "")]
        public void IncrementableSlot_UnsupportedValue_KeptVerbatim(string key, string tag, string value)
        {
            Assert.Equal(value, GbtSequence.NextValues(Def(key), Values(tag, value))[tag]);
        }

        [Fact]
        public void Weld_NotIncrementable_KeepsSix()
        {
            Assert.Equal("6", GbtSequence.NextValues(Def("weld"), Values("WELD_SIZE", "6"))["WELD_SIZE"]);
        }

        [Fact]
        public void Tolerance_AllThreeUnchanged()
        {
            Dictionary<string, string> current = Values("TOL_TYPE", "⊥", "TOL_VALUE", "1", "TOL_DATUM", "A");
            Dictionary<string, string> next = GbtSequence.NextValues(Def("tolerance"), current);
            Assert.Equal("⊥", next["TOL_TYPE"]);
            Assert.Equal("1", next["TOL_VALUE"]);
            Assert.Equal("A", next["TOL_DATUM"]);
        }

        [Fact]
        public void DistributionBox_ApUnchanged()
        {
            Assert.Equal("AP", GbtSequence.NextValues(Def("distribution_box"), null)["BOX_TAG"]);
        }

        [Fact]
        public void Coord_Unchanged()
        {
            Dictionary<string, string> next = GbtSequence.NextValues(Def("coord"), Values("COORD_X", "X=100", "COORD_Y", "Y=12.300"));
            Assert.Equal("X=100", next["COORD_X"]);
            Assert.Equal("Y=12.300", next["COORD_Y"]);
        }

        [Theory]
        [InlineData("elevation", "ELEVATION", "1")]
        [InlineData("roughness", "ROUGHNESS", "A")]
        [InlineData("water_level", "WATER_LEVEL", "1")]
        [InlineData("slope", "SLOPE", "2")]
        [InlineData("index", "SHEET_NO", "A")]
        public void NonIncrementableSlot_NeverAdvances_EvenIfPatternMatches(string key, string tag, string value)
        {
            Assert.Equal(value, GbtSequence.NextValues(Def(key), Values(tag, value))[tag]);
        }

        [Fact]
        public void NextValues_DoesNotMutateInput()
        {
            Dictionary<string, string> current = Values("DETAIL_NO", "5", "SHEET_NO", "B", "EXTRA", "x");
            Dictionary<string, string> next = GbtSequence.NextValues(Def("index"), current);
            Assert.NotSame(current, next);
            Assert.Equal(3, current.Count);
            Assert.Equal("5", current["DETAIL_NO"]);
            Assert.Equal("B", current["SHEET_NO"]);
            Assert.Equal("x", current["EXTRA"]);
            Assert.Equal("6", next["DETAIL_NO"]);
            Assert.False(next.ContainsKey("EXTRA"));
        }

        [Fact]
        public void CanIncrementAny_ReportsPreview()
        {
            string summary;
            Assert.True(GbtSequence.CanIncrementAny(Def("index"), Values("DETAIL_NO", "9"), out summary));
            Assert.Equal("DETAIL_NO: 9 → 10", summary);

            Assert.False(GbtSequence.CanIncrementAny(Def("weld"), null, out summary));
            Assert.Equal("", summary);

            Assert.False(GbtSequence.CanIncrementAny(Def("equip_tag"), Values("EQUIP_TAG", "V-101A"), out summary));
        }

        [Fact]
        public void EveryIncrementableDefault_CanIncrement()
        {
            int slots = 0;
            foreach (SymbolSpec s in GbtCatalog.Symbols)
                foreach (GbtSymbolAttribute a in Def(s.Key).Attributes)
                {
                    if (!a.Incrementable) continue;
                    slots++;
                    string next;
                    Assert.True(GbtSequence.TryIncrement(a.DefaultValue, out next), s.Key + "." + a.Tag);
                    Assert.NotEqual(a.DefaultValue, next);
                }
            Assert.Equal(9, slots);
        }

        // ------------------------------------------------------------------

        private static GbtSymbolDefinition Def(string key) { return GbtSymbolGeometry.GetDefinition(key); }

        private static Dictionary<string, string> Values(params string[] pairs)
        {
            var d = new Dictionary<string, string>();
            for (int i = 0; i + 1 < pairs.Length; i += 2) d[pairs[i]] = pairs[i + 1];
            return d;
        }
    }
}
