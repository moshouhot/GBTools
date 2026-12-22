using System.Reflection;
using Xunit;

namespace GbtTemplates.Tests
{
    public class NormalizeTests
    {
        public static TheoryData<string, double, double> DoubleBounds()
        {
            return new TheoryData<string, double, double>
            {
                { "MarginLeft", GbtValidation.MarginMin, GbtValidation.MarginMax },
                { "MarginRight", GbtValidation.MarginMin, GbtValidation.MarginMax },
                { "MarginTop", GbtValidation.MarginMin, GbtValidation.MarginMax },
                { "MarginBottom", GbtValidation.MarginMin, GbtValidation.MarginMax },
                { "TitleTextHeight", GbtValidation.TitleTextHeightMin, GbtValidation.TitleTextHeightMax },
                { "DimTextHeight", GbtValidation.DimSizeMin, GbtValidation.DimSizeMax },
                { "DimArrowSize", GbtValidation.DimSizeMin, GbtValidation.DimSizeMax },
                { "DimExtendBeyond", GbtValidation.DimGapMin, GbtValidation.DimGapMax },
                { "DimOffsetFromOrigin", GbtValidation.DimGapMin, GbtValidation.DimGapMax },
                { "DimTextGap", GbtValidation.DimGapMin, GbtValidation.DimGapMax },
                { "DimTickSize", GbtValidation.DimGapMin, GbtValidation.DimGapMax },
            };
        }

        [Fact]
        public void Constants_MatchSpecification()
        {
            double[] actual =
            {
                GbtValidation.MarginMin, GbtValidation.MarginMax,
                GbtValidation.TitleTextHeightMin, GbtValidation.TitleTextHeightMax,
                GbtValidation.DimSizeMin, GbtValidation.DimSizeMax,
                GbtValidation.DimGapMin, GbtValidation.DimGapMax,
                GbtValidation.DimDecimalsMin, GbtValidation.DimDecimalsMax,
                GbtValidation.ScaleMin, GbtValidation.ScaleMax,
            };
            Assert.Equal(new[] { 0.0, 250.0, 1.5, 7.5, 0.5, 50.0, 0.0, 50.0, 0.0, 8.0, 0.001, 100000.0 }, actual);
        }

        [Theory]
        [MemberData(nameof(DoubleBounds))]
        public void DoubleField_IsClampedDeterministically(string property, double min, double max)
        {
            Assert.Equal(min, NormalizeWith(property, min - 0.1));
            Assert.Equal(min, NormalizeWith(property, min));
            Assert.Equal(max, NormalizeWith(property, max));
            Assert.Equal(max, NormalizeWith(property, max + 0.1));
            Assert.Equal(max, NormalizeWith(property, 1e12));
            foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                double v = NormalizeWith(property, bad);
                Assert.InRange(v, min, max);
                Assert.Equal(v, NormalizeWith(property, bad)); // deterministic
            }
        }

        [Fact]
        public void SpecificOutOfRangeValues_ClampToBounds()
        {
            Assert.Equal(250, NormalizeWith("MarginLeft", 251));
            Assert.Equal(50, NormalizeWith("DimTickSize", 75));
            Assert.Equal(7.5, NormalizeWith("TitleTextHeight", 8));
            Assert.Equal(0.5, NormalizeWith("DimTextHeight", 0.1));
        }

        [Theory]
        [InlineData(-1, 0)]
        [InlineData(0, 0)]
        [InlineData(8, 8)]
        [InlineData(9, 8)]
        [InlineData(int.MaxValue, 8)]
        [InlineData(int.MinValue, 0)]
        public void DimDecimals_IsClamped(int input, int expected)
        {
            var s = new GbtSettings { DimDecimals = input };
            s.Normalize();
            Assert.Equal(expected, s.DimDecimals);
        }

        [Theory]
        [InlineData(double.NaN, 1)]
        [InlineData(double.PositiveInfinity, 1)]
        [InlineData(double.NegativeInfinity, 1)]
        [InlineData(0, 1)]
        [InlineData(-5, 1)]
        [InlineData(0.0001, 0.001)]
        [InlineData(1e9, 100000)]
        [InlineData(12.3456, 12.346)]
        [InlineData(50, 50)]
        public void Scale_IsNormalized(double input, double expected)
        {
            var s = new GbtSettings { Scale = input };
            s.Normalize();
            Assert.Equal(expected, s.Scale);
            double reparsed;
            string error;
            Assert.True(GbtCatalog.TryParseScale(GbtCatalog.FormatScale(s.Scale), out reparsed, out error), error);
            Assert.Equal(s.Scale, reparsed);
        }

        // S1-R1-01: Normalize / FormatScale / TryParseScale agree on decimal midpoints.
        [Theory]
        [InlineData(1.0005, "1:1.0005", 1.001, "1:1.001")]
        [InlineData(1.2345, "1:1.2345", 1.235, "1:1.235")]
        public void ScaleMidpoint_IsConsistentAcrossEntrypoints(double input, string text, double expected, string expectedText)
        {
            var s = new GbtSettings { Scale = input };
            s.Normalize();
            Assert.Equal(expected, s.Scale);
            Assert.Equal(expected, GbtValidation.NormalizeScale(input));
            Assert.Equal(expectedText, GbtCatalog.FormatScale(input));

            double parsed;
            string error;
            Assert.True(GbtCatalog.TryParseScale(text, out parsed, out error), error);
            Assert.Equal(s.Scale, parsed);
        }

        [Fact]
        public void ScaleMidpoint_FlowsIntoFrameLayout()
        {
            double scale;
            string error;
            Assert.True(GbtCatalog.TryParseScale("1:1.0005", out scale, out error), error);
            var s = new GbtSettings { Paper = "A4", Landscape = true, Scale = scale };
            s.Normalize();

            GbtFrameLayout layout;
            Assert.True(GbtValidation.TryValidateFrameLayout(s, out layout, out error), error);
            Assert.Equal(1.001, layout.Scale);
            Assert.Equal(297.297, layout.ModelWidth, 9);
            Assert.Equal(210.21, layout.ModelHeight, 9);
        }

        [Fact]
        public void Normalize_IsIdempotent()
        {
            var s = new GbtSettings { MarginLeft = double.NaN, DimTickSize = 75, Scale = 2.5 };
            s.Normalize();
            string first = GbtJson.SerializeSettings(s);
            s.Normalize();
            Assert.Equal(first, GbtJson.SerializeSettings(s));
        }

        private static double NormalizeWith(string property, double value)
        {
            var s = new GbtSettings();
            PropertyInfo prop = typeof(GbtSettings).GetProperty(property);
            prop.SetValue(s, value, null);
            s.Normalize();
            return (double)prop.GetValue(s, null);
        }

        // ---------------- V14-S4: font settings ----------------

        [Theory]
        [InlineData("TTF", "TTF")]
        [InlineData("SHX", "SHX")]
        [InlineData("shx", "SHX")]
        [InlineData("  Shx ", "SHX")]
        [InlineData("ttf", "TTF")]
        [InlineData("", "TTF")]
        [InlineData(null, "TTF")]
        [InlineData("OTF", "TTF")]
        [InlineData("SHX2", "TTF")]
        public void NormalizeFontMode_OnlyShxSelectsShx(string input, string expected)
        {
            Assert.Equal(expected, GbtValidation.NormalizeFontMode(input));
            var s = new GbtSettings { FontMode = input };
            s.Normalize();
            Assert.Equal(expected, s.FontMode);
        }

        [Theory]
        [InlineData("simhei.ttf", "simhei.ttf")]
        [InlineData("  simsun.ttc  ", "simsun.ttc")]
        [InlineData("SIMFANG.TTF", "SIMFANG.TTF")]
        [InlineData("仿宋_GB2312.ttf", "仿宋_GB2312.ttf")]
        public void NormalizeFontFileName_ValidTtf_KeptTrimmed(string input, string expected)
        {
            Assert.Equal(expected, GbtValidation.NormalizeFontFileName(input, "simfang.ttf", ".ttf", ".ttc"));
            var s = new GbtSettings { TtfFontFile = input };
            s.Normalize();
            Assert.Equal(expected, s.TtfFontFile);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(".ttf")]
        [InlineData("simfang")]
        [InlineData("simfang.shx")]
        [InlineData("simfang.otf")]
        [InlineData("C:\\Windows\\Fonts\\simfang.ttf")]
        [InlineData("Fonts/simfang.ttf")]
        [InlineData("..\\simfang.ttf")]
        [InlineData("a..b.ttf")]
        [InlineData("C:simfang.ttf")]
        [InlineData("sim\tfang.ttf")]
        [InlineData("sim*fang.ttf")]
        [InlineData("sim\"fang.ttf")]
        public void NormalizeFontFileName_InvalidTtf_FallsBackToDefault(string input)
        {
            Assert.Equal("simfang.ttf", GbtValidation.NormalizeFontFileName(input, "simfang.ttf", ".ttf", ".ttc"));
            var s = new GbtSettings { TtfFontFile = input };
            s.Normalize();
            Assert.Equal("simfang.ttf", s.TtfFontFile);
        }

        [Theory]
        [InlineData("txt.shx", "txt.shx", "hztxt.shx", "hztxt.shx")]
        [InlineData(" GBENOR.SHX ", "GBENOR.SHX", "GBCBIG.SHX", "GBCBIG.SHX")]
        [InlineData("simplex.ttf", "simplex.shx", "gbcbig.ttf", "gbcbig.shx")]
        [InlineData("fonts\\txt.shx", "simplex.shx", "../hztxt.shx", "gbcbig.shx")]
        [InlineData(null, "simplex.shx", "", "gbcbig.shx")]
        public void NormalizeShxAndBigFont(string shx, string expectedShx, string big, string expectedBig)
        {
            var s = new GbtSettings { ShxFontFile = shx, BigFontFile = big };
            s.Normalize();
            Assert.Equal(expectedShx, s.ShxFontFile);
            Assert.Equal(expectedBig, s.BigFontFile);
        }

        [Fact]
        public void Normalize_IsIdempotent_WithFontFieldsAndAlign()
        {
            var s = new GbtSettings
            {
                AlignDimTextWithDimensionLine = true,
                FontMode = " shx ",
                TtfFontFile = " simhei.ttf ",
                ShxFontFile = "C:\\x.shx",
                BigFontFile = "hztxt.shx",
            };
            s.Normalize();
            string first = GbtJson.SerializeSettings(s);
            s.Normalize();
            Assert.Equal(first, GbtJson.SerializeSettings(s));
            Assert.True(s.AlignDimTextWithDimensionLine);
            Assert.Equal("SHX", s.FontMode);
            Assert.Equal("simhei.ttf", s.TtfFontFile);
            Assert.Equal("simplex.shx", s.ShxFontFile);
            Assert.Equal("hztxt.shx", s.BigFontFile);
        }
    }
}
