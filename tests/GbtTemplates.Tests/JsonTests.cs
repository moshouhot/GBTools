using System;
using System.Collections.Generic;
using System.Reflection;
using Xunit;

namespace GbtTemplates.Tests
{
    public class JsonTests
    {
        private static GbtSettings Sample()
        {
            var s = new GbtSettings
            {
                Discipline = "建筑",
                Paper = "A2",
                Landscape = false,
                Scale = 2.5,
                ShowOuterBorder = false,
                BindingMargin = false,
                MarginLeft = 12.5,
                MarginRight = 7,
                DimDecimals = 3,
                DimTickSize = 1.8,
                DimSuppressTrailingZeros = false, // non-default: proves GB-12 flag round-trips
                TitleBlockLayout = "GB四区",
                LastSymbol = "section",
                SymbolScale = 2.5,
            };
            s.Fields["单位名称"] = "某某设计研究院";
            s.Fields["比例"] = "1:2.5";
            s.Fields["备注"] = "路径 C:\\temp\\u4e2d \"引号\" <a&b> 'x'\t换行\n结束";
            s.Fields["空值"] = null;
            return s;
        }

        [Fact]
        public void Settings_RoundTrip_PreservesAllPropertiesAndChinese()
        {
            GbtSettings original = Sample();
            string json = GbtJson.SerializeSettings(original);

            Assert.Contains("某某设计研究院", json);      // CJK is not \u-escaped on either TFM
            Assert.Contains("\"MarginLeft\"", json);       // same property names as System.Text.Json
            Assert.Contains("\"Fields\"", json);
            Assert.Contains("\"DimSuppressTrailingZeros\"", json);

            GbtSettings back = GbtJson.DeserializeSettings(json);
            AssertSettingsEqual(original, back);
            Assert.False(back.DimSuppressTrailingZeros);
        }

        [Fact]
        public void Settings_ReadIsCaseInsensitiveAndToleratesMissingFields()
        {
            GbtSettings s = GbtJson.DeserializeSettings("{\"paper\":\"A3\",\"SCALE\":50,\"Fields\":null}");
            Assert.Equal("A3", s.Paper);
            Assert.Equal(50.0, s.Scale);
            Assert.Null(s.Fields);
            Assert.Equal("机械", s.Discipline);
            Assert.True(s.DimSuppressTrailingZeros); // omitted in old JSON => DIMZIN 8 default
            s.Clone();
            s.Normalize();
            Assert.NotNull(s.Fields);
        }

        [Fact]
        public void Settings_NullOrEmptyJson_ReturnsNull()
        {
            Assert.Null(GbtJson.DeserializeSettings("null"));
            Assert.Null(GbtJson.DeserializeSettings(""));
        }

        [Fact]
        public void Profiles_RoundTrip_DropsNullEntries()
        {
            var profiles = new Dictionary<string, GbtSettings>(StringComparer.Ordinal)
            {
                { "方案一", Sample() },
                { "空方案", null },
            };
            string json = GbtJson.SerializeProfiles(profiles);
            Assert.Contains("方案一", json);

            Dictionary<string, GbtSettings> back = GbtJson.DeserializeProfiles(json);
            Assert.Single(back);
            AssertSettingsEqual(profiles["方案一"], back["方案一"]);
        }

        [Fact]
        public void Profiles_WithNullEntry_LoadsAndClonesSafely()
        {
            Dictionary<string, GbtSettings> back = GbtJson.DeserializeProfiles(
                "{\"empty\": null, \"ok\": {\"Paper\": \"A3\", \"Scale\": 50, \"Fields\": {\"单位名称\": \"测试单位\"}}}");

            Assert.Single(back);
            Assert.False(back.ContainsKey("empty"));
            GbtSettings ok = back["ok"];
            Assert.Equal("A3", ok.Paper);
            Assert.Equal(50.0, ok.Scale);
            Assert.Equal("测试单位", ok.Fields["单位名称"]);
            foreach (GbtSettings s in back.Values)
            {
                GbtSettings c = s.Clone();
                c.Normalize();
            }
        }

        [Theory]
        [InlineData("null")]
        [InlineData("")]
        [InlineData("{}")]
        [InlineData("{\"a\": null, \"b\": null}")]
        public void Profiles_EmptyOrAllNull_ReturnsEmptyDictionary(string json)
        {
            Dictionary<string, GbtSettings> back = GbtJson.DeserializeProfiles(json);
            Assert.NotNull(back);
            Assert.Empty(back);
        }

        private static void AssertSettingsEqual(GbtSettings expected, GbtSettings actual)
        {
            Assert.NotNull(actual);
            foreach (PropertyInfo prop in typeof(GbtSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (prop.PropertyType == typeof(Dictionary<string, string>)) continue;
                if (prop.PropertyType == typeof(Dictionary<string, Dictionary<string, string>>)) continue;
                Assert.True(Equals(prop.GetValue(expected, null), prop.GetValue(actual, null)), "Property mismatch: " + prop.Name);
            }
            Assert.Equal(expected.Fields.Count, actual.Fields.Count);
            foreach (KeyValuePair<string, string> kv in expected.Fields)
                Assert.Equal(kv.Value, actual.Fields[kv.Key]);
            Assert.NotNull(actual.DisciplineFields);
            Assert.Equal(expected.DisciplineFields.Count, actual.DisciplineFields.Count);
            foreach (KeyValuePair<string, Dictionary<string, string>> kv in expected.DisciplineFields)
            {
                Dictionary<string, string> inner = actual.DisciplineFields[kv.Key];
                Assert.Equal(kv.Value.Count, inner.Count);
                foreach (KeyValuePair<string, string> f in kv.Value) Assert.Equal(f.Value, inner[f.Key]);
            }
        }
    }
}
