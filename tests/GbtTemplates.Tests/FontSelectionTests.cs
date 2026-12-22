using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>V14-S4: pure font candidate order and fallback rules (no file system, no CAD).</summary>
    public sealed class FontSelectionTests
    {
        private static Func<string, bool> Only(params string[] names)
        {
            var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            return n => set.Contains(n);
        }

        private static readonly Func<string, bool> None = n => false;

        private static GbtSettings Settings(string mode, string ttf = null, string shx = null, string big = null)
        {
            var s = new GbtSettings { FontMode = mode };
            if (ttf != null) s.TtfFontFile = ttf;
            if (shx != null) s.ShxFontFile = shx;
            if (big != null) s.BigFontFile = big;
            return s;
        }

        // ---------------- candidate lists ----------------

        [Fact]
        public void TtfCandidates_DefaultOrder_Deduplicated()
        {
            Assert.Equal(new[] { "simfang.ttf", "simsun.ttc", "simhei.ttf" }, GbtFontSelection.GetTtfCandidates("simfang.ttf"));
            Assert.Equal(new[] { "SimFang.TTF", "simsun.ttc", "simhei.ttf" }, GbtFontSelection.GetTtfCandidates("SimFang.TTF"));
            Assert.Equal(new[] { "simhei.ttf", "simfang.ttf", "simsun.ttc" }, GbtFontSelection.GetTtfCandidates("simhei.ttf"));
            Assert.Equal(new[] { "msyh.ttc", "simfang.ttf", "simsun.ttc", "simhei.ttf" }, GbtFontSelection.GetTtfCandidates("msyh.ttc"));
            Assert.Equal(new[] { "simfang.ttf", "simsun.ttc", "simhei.ttf" }, GbtFontSelection.GetTtfCandidates(null));
        }

        [Fact]
        public void BigFontCandidates_DefaultOrder_Deduplicated()
        {
            Assert.Equal(new[] { "gbcbig.shx", "hztxt.shx" }, GbtFontSelection.GetBigFontCandidates("gbcbig.shx"));
            Assert.Equal(new[] { "hztxt.shx", "gbcbig.shx" }, GbtFontSelection.GetBigFontCandidates("HZTXT.shx").Select(x => x.ToLowerInvariant()));
            Assert.Equal(new[] { "chineset.shx", "gbcbig.shx", "hztxt.shx" }, GbtFontSelection.GetBigFontCandidates("chineset.shx"));
        }

        [Fact]
        public void BuiltInFallbackLists_AreFixedAndReadOnly()
        {
            Assert.Equal(new[] { "simfang.ttf", "simsun.ttc", "simhei.ttf" }, GbtFontSelection.BuiltInTtfFallbacks);
            Assert.Equal(new[] { "gbcbig.shx", "hztxt.shx" }, GbtFontSelection.BuiltInBigFontFallbacks);
            Assert.True(GbtFontSelection.BuiltInTtfFallbacks.IsReadOnly);
            Assert.True(GbtFontSelection.BuiltInBigFontFallbacks.IsReadOnly);

            List<string> c = GbtFontSelection.GetTtfCandidates("simfang.ttf");
            c.Clear();
            Assert.Equal(3, GbtFontSelection.GetTtfCandidates("simfang.ttf").Count);
        }

        // ---------------- TTF mode ----------------

        [Fact]
        public void Ttf_Requested_Available_NoFallback()
        {
            GbtResolvedFont r = GbtFontSelection.Resolve(Settings("TTF"), Only("simfang.ttf", "simsun.ttc"), None);
            Assert.True(r.Resolved);
            Assert.Equal("TTF", r.RequestedMode);
            Assert.Equal("TTF", r.ActualMode);
            Assert.Equal("simfang.ttf", r.PrimaryFont);
            Assert.Equal("", r.BigFont);
            Assert.False(r.UsedFallback);
            Assert.Equal("", r.Diagnostic);
            Assert.Equal("", r.Error);
        }

        [Fact]
        public void Ttf_Requested_Missing_FallsBackInOrder()
        {
            GbtResolvedFont r = GbtFontSelection.Resolve(Settings("TTF", ttf: "msyh.ttc"), Only("simhei.ttf", "simsun.ttc"), None);
            Assert.True(r.Resolved);
            Assert.Equal("TTF", r.ActualMode);
            Assert.Equal("simsun.ttc", r.PrimaryFont);
            Assert.True(r.UsedFallback);
            Assert.Contains("msyh.ttc", r.Diagnostic);
            Assert.Contains("simsun.ttc", r.Diagnostic);
            Assert.Contains("原字体设置已保留", r.Diagnostic);
        }

        [Fact]
        public void Ttf_CaseInsensitiveMatch_IsNotFallback()
        {
            GbtResolvedFont r = GbtFontSelection.Resolve(Settings("TTF", ttf: "SimFang.TTF"), Only("simfang.ttf"), None);
            Assert.True(r.Resolved);
            Assert.Equal("SimFang.TTF", r.PrimaryFont);
            Assert.False(r.UsedFallback);
        }

        [Fact]
        public void Ttf_LastFallback_SimHei()
        {
            GbtResolvedFont r = GbtFontSelection.Resolve(Settings("TTF"), Only("simhei.ttf"), None);
            Assert.Equal("simhei.ttf", r.PrimaryFont);
            Assert.True(r.UsedFallback);
        }

        [Fact]
        public void Ttf_NothingAvailable_FailsWithError()
        {
            GbtResolvedFont r = GbtFontSelection.Resolve(Settings("TTF"), None, Only("simplex.shx", "gbcbig.shx"));
            Assert.False(r.Resolved);
            Assert.Equal("TTF", r.RequestedMode);
            Assert.Equal("", r.ActualMode);
            Assert.Equal("", r.PrimaryFont);
            Assert.Equal("未找到可用的中文字体，已取消本次操作，图纸未修改。", r.Error);
            Assert.Equal(GbtFontSelection.NoFontError, r.Error);
        }

        // ---------------- SHX mode ----------------

        [Fact]
        public void Shx_PrimaryAndBigFontAvailable_NoFallback()
        {
            GbtResolvedFont r = GbtFontSelection.Resolve(Settings("SHX"), None, Only("simplex.shx", "gbcbig.shx", "hztxt.shx"));
            Assert.True(r.Resolved);
            Assert.Equal("SHX", r.RequestedMode);
            Assert.Equal("SHX", r.ActualMode);
            Assert.Equal("simplex.shx", r.PrimaryFont);
            Assert.Equal("gbcbig.shx", r.BigFont);
            Assert.False(r.UsedFallback);
            Assert.Equal("", r.Diagnostic);
        }

        [Fact]
        public void Shx_BigFontMissing_UsesNextBigFont()
        {
            GbtResolvedFont r = GbtFontSelection.Resolve(Settings("SHX", big: "gbcbig.shx"), None, Only("simplex.shx", "hztxt.shx"));
            Assert.True(r.Resolved);
            Assert.Equal("SHX", r.ActualMode);
            Assert.Equal("hztxt.shx", r.BigFont);
            Assert.True(r.UsedFallback);
            Assert.Equal("未找到大字体 gbcbig.shx，已使用 hztxt.shx。", r.Diagnostic);
        }

        [Fact]
        public void Shx_CustomBigFontMissing_FallsBackToGbcbig()
        {
            GbtResolvedFont r = GbtFontSelection.Resolve(Settings("SHX", shx: "txt.shx", big: "chineset.shx"), None, Only("txt.shx", "gbcbig.shx"));
            Assert.Equal("SHX", r.ActualMode);
            Assert.Equal("txt.shx", r.PrimaryFont);
            Assert.Equal("gbcbig.shx", r.BigFont);
            Assert.True(r.UsedFallback);
        }

        [Fact]
        public void Shx_PrimaryMissing_UsesTtfChain()
        {
            GbtResolvedFont r = GbtFontSelection.Resolve(Settings("SHX"), Only("simsun.ttc"), Only("gbcbig.shx"));
            Assert.True(r.Resolved);
            Assert.Equal("SHX", r.RequestedMode);
            Assert.Equal("TTF", r.ActualMode);
            Assert.Equal("simsun.ttc", r.PrimaryFont);
            Assert.Equal("", r.BigFont);
            Assert.True(r.UsedFallback);
            Assert.Equal("未找到可用的 SHX 中文字体组合，本次改用 simsun.ttc（原字体设置已保留）。", r.Diagnostic);
        }

        [Fact]
        public void Shx_NoBigFont_UsesTtfChain_EvenIfRequestedTtfAvailable()
        {
            GbtResolvedFont r = GbtFontSelection.Resolve(Settings("SHX"), Only("simfang.ttf"), Only("simplex.shx"));
            Assert.Equal("TTF", r.ActualMode);
            Assert.Equal("simfang.ttf", r.PrimaryFont);
            Assert.True(r.UsedFallback); // the requested mode was SHX
        }

        [Fact]
        public void Shx_NothingAvailable_FailsWithError()
        {
            GbtResolvedFont r = GbtFontSelection.Resolve(Settings("SHX"), None, Only("simplex.shx"));
            Assert.False(r.Resolved);
            Assert.Equal("SHX", r.RequestedMode);
            Assert.Equal(GbtFontSelection.NoFontError, r.Error);
        }

        // ---------------- input handling ----------------

        [Fact]
        public void Resolve_NormalizesInputs_AndDoesNotMutateSettings()
        {
            var s = new GbtSettings { FontMode = " shx ", ShxFontFile = "C:\\fonts\\x.shx", BigFontFile = "bad.ttf", TtfFontFile = "..\\a.ttf" };
            var probed = new List<string>();
            GbtResolvedFont r = GbtFontSelection.Resolve(s,
                n => { probed.Add(n); return false; },
                n => { probed.Add(n); return n == "simplex.shx" || n == "gbcbig.shx"; });
            Assert.Equal("SHX", r.RequestedMode);
            Assert.Equal("simplex.shx", r.PrimaryFont);
            Assert.Equal("gbcbig.shx", r.BigFont);
            Assert.False(r.UsedFallback);
            Assert.DoesNotContain(probed, p => p.Contains("\\") || p.Contains("/"));

            Assert.Equal(" shx ", s.FontMode);
            Assert.Equal("C:\\fonts\\x.shx", s.ShxFontFile);
            Assert.Equal("bad.ttf", s.BigFontFile);
            Assert.Equal("..\\a.ttf", s.TtfFontFile);
        }

        [Fact]
        public void Resolve_ThrowingProbe_TreatedAsUnavailable()
        {
            GbtResolvedFont r = GbtFontSelection.Resolve(Settings("TTF"),
                n => { if (n == "simfang.ttf") throw new InvalidOperationException(); return n == "simsun.ttc"; }, None);
            Assert.True(r.Resolved);
            Assert.Equal("simsun.ttc", r.PrimaryFont);
        }

        [Fact]
        public void Resolve_NullArguments_Throw()
        {
            Assert.Throws<ArgumentNullException>(() => GbtFontSelection.Resolve((GbtSettings)null, None, None));
            Assert.Throws<ArgumentNullException>(() => GbtFontSelection.Resolve(new GbtSettings(), null, None));
            Assert.Throws<ArgumentNullException>(() => GbtFontSelection.Resolve(new GbtSettings(), None, null));
        }

        [Fact]
        public void Resolve_DefaultSettings_PrefersSimFang()
        {
            GbtResolvedFont r = GbtFontSelection.Resolve(GbtSettings.CreateDefault(), Only("simfang.ttf", "simsun.ttc", "simhei.ttf"), Only("simplex.shx", "gbcbig.shx"));
            Assert.Equal("TTF", r.ActualMode);
            Assert.Equal("simfang.ttf", r.PrimaryFont);
            Assert.False(r.UsedFallback);
        }
    }
}
