using Xunit;

namespace GbtTemplates.Tests
{
    public class ScaleParseTests
    {
        [Theory]
        [InlineData("1:1", 1.0)]
        [InlineData("1:2.5", 2.5)]
        [InlineData("1：50", 50.0)]
        [InlineData("50", 50.0)]
        [InlineData("1:0.001", 0.001)]
        [InlineData("1:100000", 100000.0)]
        [InlineData(" 1 : 100 ", 100.0)]
        [InlineData("1:12.3456", 12.346)]
        public void ValidScale_ParsesAndRoundTrips(string text, double expected)
        {
            double value;
            string error;
            Assert.True(GbtCatalog.TryParseScale(text, out value, out error), error);
            Assert.Null(error);
            Assert.Equal(expected, value);
            Assert.Equal(expected, GbtCatalog.ParseScale(text));

            string formatted = GbtCatalog.FormatScale(value);
            double again;
            Assert.True(GbtCatalog.TryParseScale(formatted, out again, out error), error);
            Assert.Equal(value, again);
            Assert.Equal(formatted, GbtCatalog.FormatScale(again));
        }

        [Theory]
        [InlineData("2:5")]
        [InlineData("abc:5")]
        [InlineData("0:5")]
        [InlineData(":5")]
        [InlineData("1:")]
        [InlineData("1:0")]
        [InlineData("1:0.0004")]
        [InlineData("1:-5")]
        [InlineData("1:100001")]
        [InlineData("1:2:3")]
        [InlineData("1:NaN")]
        [InlineData("1:Infinity")]
        [InlineData("1:abc")]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(null)]
        public void InvalidScale_IsRejectedWithError(string text)
        {
            double value;
            string error;
            Assert.False(GbtCatalog.TryParseScale(text, out value, out error));
            Assert.False(string.IsNullOrEmpty(error));
            Assert.Equal(0.0, value);
        }

        // S1-R1-01: decimal midpoints must round AwayFromZero (binary doubles would round them down).
        [Theory]
        [InlineData("1:1.0005", 1.001, "1:1.001")]
        [InlineData("1:1.2345", 1.235, "1:1.235")]
        [InlineData("1:2.3455", 2.346, "1:2.346")]
        [InlineData("1:0.0015", 0.002, "1:0.002")]
        [InlineData("1:1.0004", 1.0, "1:1")]
        [InlineData("1:1.0006", 1.001, "1:1.001")]
        [InlineData("1:1.2344", 1.234, "1:1.234")]
        [InlineData("1:1.2346", 1.235, "1:1.235")]
        public void Midpoints_RoundAwayFromZero(string text, double expected, string expectedText)
        {
            double value;
            string error;
            Assert.True(GbtCatalog.TryParseScale(text, out value, out error), error);
            Assert.Equal(expected, value);
            Assert.Equal(expected, GbtCatalog.ParseScale(text));
            Assert.Equal(expectedText, GbtCatalog.FormatScale(value));
        }

        [Theory]
        [InlineData("1:0.0009")]
        [InlineData("1:100000.001")]
        [InlineData("1:99999999999999999999999999999999999999")] // decimal overflow: rejected, never throws
        public void OutOfRangeNeighbours_AreRejected(string text)
        {
            double value;
            string error;
            Assert.False(GbtCatalog.TryParseScale(text, out value, out error));
            Assert.Equal("比例分母必须在 0.001 到 100000 之间。", error);
            Assert.Equal(0.0, value);
        }

        [Theory]
        [InlineData(1.0, "1:1")]
        [InlineData(2.5, "1:2.5")]
        [InlineData(50.0, "1:50")]
        [InlineData(0.001, "1:0.001")]
        [InlineData(100000.0, "1:100000")]
        public void FormatScale_IsCanonical(double value, string expected)
        {
            Assert.Equal(expected, GbtCatalog.FormatScale(value));
        }
    }
}
