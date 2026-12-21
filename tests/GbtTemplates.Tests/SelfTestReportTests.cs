using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace GbtTemplates.Tests
{
    public sealed class SelfTestReportTests : IDisposable
    {
        private readonly string _dir;

        public SelfTestReportTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "GBTools_Tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        [Fact]
        public void Header_ContainsAllFreshnessKeys_AndRunIdsDiffer()
        {
            GbtSelfTestMetadata a = GbtSelfTestMetadata.Create("AutoCAD", "R24.3", null);
            GbtSelfTestMetadata b = GbtSelfTestMetadata.Create("AutoCAD", "R24.3", null);
            List<string> lines = GbtSelfTestReport.FormatHeaderLines(a);

            Assert.StartsWith("GBTools 自检 ", lines[0]);
            foreach (string key in new[] { "run_id=", "host=", "host_version=", "target_framework=", "assembly=", "candidate=" })
                Assert.Contains(lines, l => l.StartsWith(key, StringComparison.Ordinal));
            Assert.Contains("host=AutoCAD", lines);
            Assert.Contains("host_version=R24.3", lines);
            Assert.Contains("target_framework=" + GbtSelfTestReport.CurrentTargetFramework, lines);
            Assert.Equal(32, a.RunId.Length);
            Assert.NotEqual(a.RunId, b.RunId);
        }

        [Fact]
        public void Header_NullMetadata_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => GbtSelfTestReport.FormatHeaderLines(null));
        }

        [Fact]
        public void CurrentTargetFramework_MatchesBuild()
        {
#if NETFRAMEWORK
            Assert.Equal("net48", GbtSelfTestReport.CurrentTargetFramework);
#else
            Assert.Equal("net8.0-windows", GbtSelfTestReport.CurrentTargetFramework);
#endif
        }

        [Fact]
        public void Fingerprint_ExistingFile_IsIndependentSha256WithSizeAndMtime()
        {
            string path = Path.Combine(_dir, "candidate.dll");
            byte[] bytes = Encoding.UTF8.GetBytes("GBTools candidate 国标");
            File.WriteAllBytes(path, bytes);

            string fp = GbtSelfTestReport.ComputeCandidateFingerprint(path);

            string expected;
            using (SHA256 sha = SHA256.Create())
                expected = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            Assert.StartsWith("sha256:" + expected + " ", fp);
            Assert.Equal(64, expected.Length);
            Assert.Contains(" bytes:" + bytes.Length + " ", fp);
            Assert.Contains(" mtime:", fp);
            Assert.EndsWith("Z", fp);
        }

        [Fact]
        public void Fingerprint_ChangesWhenCandidateChanges()
        {
            string path = Path.Combine(_dir, "candidate.dll");
            File.WriteAllText(path, "v1");
            string first = GbtSelfTestReport.ComputeCandidateFingerprint(path);
            File.WriteAllText(path, "v2-rebuilt");
            string second = GbtSelfTestReport.ComputeCandidateFingerprint(path);
            Assert.NotEqual(first, second);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void Fingerprint_BlankPath_IsUnbacked(string path)
        {
            Assert.Equal("unbacked:unknown", GbtSelfTestReport.ComputeCandidateFingerprint(path));
        }

        [Fact]
        public void Fingerprint_MissingFile_IsUnbacked()
        {
            string path = Path.Combine(_dir, "missing.dll");
            Assert.Equal("unbacked:" + path, GbtSelfTestReport.ComputeCandidateFingerprint(path));
        }

        [Fact]
        public void WriteReport_CreatesDirectories_WritesUtf8WithoutBomVerbatim()
        {
            string path = Path.Combine(_dir, "nested", "deeper", "selftest.txt");
            string content = "GBTools 自检 2026-12-21\r\nrun_id=abc\r\nRESULT=PASS failures=0";

            GbtSelfTestReport.WriteReport(path, content);

            byte[] written = File.ReadAllBytes(path);
            Assert.False(written.Length >= 3 && written[0] == 0xEF && written[1] == 0xBB && written[2] == 0xBF);
            Assert.Equal(content, new UTF8Encoding(false).GetString(written));
        }

        [Fact]
        public void WriteReport_OverwritesStaleReport()
        {
            string path = Path.Combine(_dir, "selftest.txt");
            File.WriteAllText(path, "stale RESULT=PASS from an older run");
            GbtSelfTestReport.WriteReport(path, "RESULT=FAIL failures=1");
            Assert.Equal("RESULT=FAIL failures=1", File.ReadAllText(path));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void WriteReport_BlankPath_Throws(string path)
        {
            Assert.Throws<ArgumentException>(() => GbtSelfTestReport.WriteReport(path, "x"));
        }

        [Fact]
        public void WriteReport_ParentIsAFile_ThrowsIOException()
        {
            string file = Path.Combine(_dir, "not-a-directory");
            File.WriteAllText(file, "x");
            string path = Path.Combine(file, "selftest.txt");

            Assert.Throws<IOException>(() => GbtSelfTestReport.WriteReport(path, "report"));
        }

        [Fact]
        public void WriteReport_TargetIsADirectory_FailsLoudly()
        {
            string path = Path.Combine(_dir, "selftest.txt");
            Directory.CreateDirectory(path);

            Exception ex = Record.Exception(() => GbtSelfTestReport.WriteReport(path, "report"));

            Assert.NotNull(ex);
            Assert.True(ex is UnauthorizedAccessException || ex is IOException, ex.GetType().FullName);
            Assert.Contains(path, ex.Message);
        }

        [Fact]
        public void Preflight_CleanDrawing_HasNoConflicts()
        {
            List<string> conflicts = GbtSelfTestReport.FindPreflightConflicts(0, new[] { "Standard" },
                new[] { "*Model_Space", "*Paper_Space", "_Model_Space" }, new[] { "0", "Defpoints" });
            Assert.Empty(conflicts);
        }

        [Fact]
        public void Preflight_NullInputs_DoNotThrow()
        {
            Assert.Empty(GbtSelfTestReport.FindPreflightConflicts(0, null, null, null));
            Assert.Empty(GbtSelfTestReport.FindPreflightConflicts(0, new string[] { null }, new string[] { null }, new string[] { null }));
        }

        [Fact]
        public void Preflight_GbtDimStyles_AreConflicts_CaseInsensitive()
        {
            List<string> conflicts = GbtSelfTestReport.FindPreflightConflicts(0, new[] { "Standard", "GBT-机械-A4", "gbt-custom" }, null, null);
            Assert.Equal(new[] { "dimstyle:GBT-机械-A4", "dimstyle:gbt-custom" }, conflicts);
        }

        [Fact]
        public void Preflight_LayoutEntities_AreConflicts()
        {
            Assert.Contains("existingLayoutEntities=1", GbtSelfTestReport.FindPreflightConflicts(1, null, null, null));
        }

        [Theory]
        [InlineData("GBT_TB_MECH_A3_T28_GEN_v3")]
        [InlineData("GBT_SYM_VALVE_v1")]
        public void Preflight_GbtBlocks_AreConflicts(string block)
        {
            List<string> conflicts = GbtSelfTestReport.FindPreflightConflicts(0, null, new[] { "*Model_Space", block }, null);
            Assert.Equal(new[] { "block:" + block }, conflicts);
        }

        [Theory]
        [InlineData("GBT-图框")]
        [InlineData("GBT-SELFTEST-LOCKED")]
        public void Preflight_GbtLayers_AreConflicts(string layer)
        {
            List<string> conflicts = GbtSelfTestReport.FindPreflightConflicts(0, null, null, new[] { "0", layer });
            Assert.Equal(new[] { "layer:" + layer }, conflicts);
        }

        private const string TitleBlock = "GBT_TB_MECH_A3_T28_GEN_v3";

        [Fact]
        public void FrameReadback_PositiveControl_Passes()
        {
            string detail;
            Assert.True(GbtSelfTestReport.EvaluateFrameReadback(4, 4, true, TitleBlock, TitleBlock, 1.0, 1.0, 12, 12, out detail));
            Assert.Equal("outer=4/4 inner=4/4 block=" + TitleBlock + " scale=1/1 attrs=12/12", detail);
        }

        [Theory]
        [InlineData(3, 4, true, TitleBlock, 1.0, 12, "outer=3/4")]
        [InlineData(4, 3, true, TitleBlock, 1.0, 12, "inner=3/4")]
        [InlineData(4, 4, false, null, 0.0, 0, "block=(missing)")]
        [InlineData(4, 4, true, "GBT_TB_MECH_A3_T28_GEN_v3_1", 1.0, 12, "expected=" + TitleBlock)]
        [InlineData(4, 4, true, TitleBlock, 2.5, 12, "scale=2.5/1")]
        [InlineData(4, 4, true, TitleBlock, 1.0, 11, "attrs=11/12")]
        public void FrameReadback_NegativeControls_Fail(int outer, int inner, bool found, string name, double scale, int attrs, string expectedDetail)
        {
            string detail;
            Assert.False(GbtSelfTestReport.EvaluateFrameReadback(outer, inner, found, name, TitleBlock, scale, 1.0, attrs, 12, out detail));
            Assert.Contains(expectedDetail, detail);
        }
    }
}
