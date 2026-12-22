using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace GbtTemplates
{
    /// <summary>Freshness metadata written at the top of every GBTSELFTEST report (CAD-free).</summary>
    public sealed class GbtSelfTestMetadata
    {
        public GbtSelfTestMetadata()
        {
            RunId = Guid.NewGuid().ToString("N");
            Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            Host = "unknown";
            HostVersion = "unknown";
            TargetFramework = GbtSelfTestReport.CurrentTargetFramework;
            AssemblyPath = "unknown";
            Candidate = GbtSelfTestReport.ComputeCandidateFingerprint(null);
        }

        public string RunId { get; set; }
        public string Timestamp { get; set; }
        public string Host { get; set; }
        public string HostVersion { get; set; }
        public string TargetFramework { get; set; }
        public string AssemblyPath { get; set; }
        public string Candidate { get; set; }

        /// <summary>New metadata with a fresh run id/timestamp and the candidate fingerprint of <paramref name="assemblyPath"/>.</summary>
        public static GbtSelfTestMetadata Create(string host, string hostVersion, string assemblyPath)
        {
            return new GbtSelfTestMetadata
            {
                Host = string.IsNullOrWhiteSpace(host) ? "unknown" : host,
                HostVersion = string.IsNullOrWhiteSpace(hostVersion) ? "unknown" : hostVersion,
                AssemblyPath = string.IsNullOrWhiteSpace(assemblyPath) ? "unknown" : assemblyPath,
                Candidate = GbtSelfTestReport.ComputeCandidateFingerprint(assemblyPath),
            };
        }
    }

    /// <summary>
    /// Pure report logic shared by GbtSelfTest and the unit tests: freshness header, candidate
    /// fingerprint, and a report writer that never swallows IO/permission/path failures.
    /// </summary>
    public static class GbtSelfTestReport
    {
        public static string CurrentTargetFramework
        {
            get
            {
#if NETFRAMEWORK
                return "net48";
#else
                return "net8.0-windows";
#endif
            }
        }

        /// <summary>
        /// "sha256:&lt;hex&gt; bytes:&lt;n&gt; mtime:&lt;utc&gt;" for an existing file, otherwise "unbacked:&lt;path&gt;".
        /// Never throws for a null/empty/missing path; an existing but unreadable file yields "unreadable:...".
        /// </summary>
        public static string ComputeCandidateFingerprint(string assemblyPath)
        {
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
                return "unbacked:" + (string.IsNullOrWhiteSpace(assemblyPath) ? "unknown" : assemblyPath);
            try
            {
                byte[] hash;
                long length;
                using (var stream = new FileStream(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (SHA256 sha = SHA256.Create())
                {
                    hash = sha.ComputeHash(stream);
                    length = stream.Length;
                }
                var hex = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) hex.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                string mtime = File.GetLastWriteTimeUtc(assemblyPath).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
                return "sha256:" + hex + " bytes:" + length.ToString(CultureInfo.InvariantCulture) + " mtime:" + mtime;
            }
            catch (IOException ex)
            {
                return "unreadable:" + assemblyPath + " (" + ex.GetType().Name + ")";
            }
            catch (UnauthorizedAccessException ex)
            {
                return "unreadable:" + assemblyPath + " (" + ex.GetType().Name + ")";
            }
        }

        public static List<string> FormatHeaderLines(GbtSelfTestMetadata meta)
        {
            if (meta == null) throw new ArgumentNullException("meta");
            return new List<string>
            {
                "GBTools 自检 " + meta.Timestamp,
                "run_id=" + meta.RunId,
                "host=" + meta.Host,
                "host_version=" + meta.HostVersion,
                "target_framework=" + meta.TargetFramework,
                "assembly=" + meta.AssemblyPath,
                "candidate=" + meta.Candidate,
            };
        }

        /// <summary>
        /// Clean-drawing guard: conflicts that make GBTSELFTEST refuse before any database write
        /// (layout entities, GBT-* dimstyles, GBT_* blocks, GBT-* layers). Empty list = clean drawing.
        /// </summary>
        public static List<string> FindPreflightConflicts(int existingLayoutEntities, IEnumerable<string> dimStyleNames,
            IEnumerable<string> blockNames, IEnumerable<string> layerNames)
        {
            var conflicts = new List<string>();
            if (existingLayoutEntities > 0) conflicts.Add("existingLayoutEntities=" + existingLayoutEntities.ToString(CultureInfo.InvariantCulture));
            AddPrefixed(conflicts, dimStyleNames, "GBT-", "dimstyle:");
            AddPrefixed(conflicts, blockNames, "GBT_", "block:");
            AddPrefixed(conflicts, layerNames, "GBT-", "layer:");
            return conflicts;
        }

        private static void AddPrefixed(List<string> conflicts, IEnumerable<string> names, string prefix, string kind)
        {
            if (names == null) return;
            foreach (string name in names)
                if (name != null && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) conflicts.Add(kind + name);
        }

        /// <summary>
        /// Committed frame read-back verdict: both rectangles complete (4/4 lines), the title block reference
        /// found with the expected name, scale and attribute count. <paramref name="detail"/> lists every value.
        /// </summary>
        public static bool EvaluateFrameReadback(int outerLineCount, int innerLineCount, bool blockRefFound,
            string actualBlockName, string expectedBlockName, double actualScale, double expectedScale,
            int actualAttrCount, int expectedAttrCount, out string detail)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            bool nameOk = string.Equals(actualBlockName, expectedBlockName, StringComparison.Ordinal);
            detail = "outer=" + outerLineCount.ToString(inv) + "/4 inner=" + innerLineCount.ToString(inv) + "/4 block=" +
                (blockRefFound ? actualBlockName ?? "(null)" : "(missing)") + (nameOk ? "" : " expected=" + expectedBlockName) +
                " scale=" + actualScale.ToString("0.###", inv) + "/" + expectedScale.ToString("0.###", inv) +
                " attrs=" + actualAttrCount.ToString(inv) + "/" + expectedAttrCount.ToString(inv);
            return outerLineCount == 4 && innerLineCount == 4 && blockRefFound && nameOk &&
                Math.Abs(actualScale - expectedScale) < 0.0011 && actualAttrCount == expectedAttrCount;
        }

        private static bool NearAbs(double actual, double expected, double tol)
        {
            return GbtValidation.IsFinite(actual) && GbtValidation.IsFinite(expected) && Math.Abs(actual - expected) <= tol;
        }

        /// <summary>Absolute 0.0011 floor, otherwise 1e-6 relative (model-unit values grow with N).</summary>
        private static bool NearRel(double actual, double expected)
        {
            double tol = Math.Max(0.0011, Math.Abs(expected) * 1e-6);
            return NearAbs(actual, expected, tol);
        }

        private static string Num(double v)
        {
            return v.ToString("0.######", CultureInfo.InvariantCulture);
        }

        private static string Flag(bool v)
        {
            return v ? "1" : "0";
        }

        /// <summary>
        /// GBTOOLS XData identity read-back verdict (V14-S3). Recognized, paper name (ordinal), orientation, plot scale N,
        /// space flag and the outer / title-block / viewport flags must all match. An expected title block or viewport must
        /// also resolve to a live object; when not expected, the flag must be off (resolution is then irrelevant).
        /// </summary>
        public static bool EvaluateFrameIdentityReadback(bool recognized, string actualPaper, string expectedPaper,
            bool actualLandscape, bool expectedLandscape, double actualScale, double expectedScale,
            bool actualIsPaperSpace, bool expectedIsPaperSpace, bool actualHasOuter, bool expectedHasOuter,
            bool actualHasTitle, bool expectedHasTitle, bool titleResolved,
            bool actualHasViewport, bool expectedHasViewport, bool viewportResolved, out string detail)
        {
            bool paperOk = string.Equals(actualPaper, expectedPaper, StringComparison.Ordinal);
            bool scaleOk = NearAbs(actualScale, expectedScale, 0.0011) && expectedScale > 0;
            bool titleOk = expectedHasTitle ? actualHasTitle && titleResolved : !actualHasTitle;
            bool viewportOk = expectedHasViewport ? actualHasViewport && viewportResolved : !actualHasViewport;
            detail = "recognized=" + Flag(recognized) +
                " paper=" + (actualPaper ?? "(null)") + "/" + (expectedPaper ?? "(null)") +
                " landscape=" + Flag(actualLandscape) + "/" + Flag(expectedLandscape) +
                " scale=" + Num(actualScale) + "/" + Num(expectedScale) +
                " paperSpace=" + Flag(actualIsPaperSpace) + "/" + Flag(expectedIsPaperSpace) +
                " outer=" + Flag(actualHasOuter) + "/" + Flag(expectedHasOuter) +
                " title=" + Flag(actualHasTitle) + "/" + Flag(expectedHasTitle) + " titleResolved=" + Flag(titleResolved) +
                " viewport=" + Flag(actualHasViewport) + "/" + Flag(expectedHasViewport) + " viewportResolved=" + Flag(viewportResolved);
            return recognized && paperOk && actualLandscape == expectedLandscape && scaleOk &&
                actualIsPaperSpace == expectedIsPaperSpace && actualHasOuter == expectedHasOuter && titleOk && viewportOk;
        }

        /// <summary>
        /// Native paper-space viewport read-back verdict (V14-S3 §5.4). Paper centre/size within 0.0011 mm;
        /// CustomScale = 1/N; ViewHeight = Height × N; ViewTarget = model centre; ViewCenter = (0,0); viewport on.
        /// </summary>
        public static bool EvaluateViewportReadback(bool found, double actualCenterX, double actualCenterY,
            double expectedCenterX, double expectedCenterY, double actualWidth, double actualHeight,
            double expectedWidth, double expectedHeight, double actualCustomScale, double plotScale, double actualViewHeight,
            double actualTargetX, double actualTargetY, double expectedTargetX, double expectedTargetY,
            double actualViewCenterX, double actualViewCenterY, bool isOn, out string detail)
        {
            bool scaleValid = GbtValidation.IsFinite(plotScale) && plotScale > 0;
            double expectedCustom = scaleValid ? 1.0 / plotScale : double.NaN;
            double expectedViewHeight = scaleValid ? expectedHeight * plotScale : double.NaN;
            detail = "found=" + Flag(found) +
                " center=(" + Num(actualCenterX) + "," + Num(actualCenterY) + ")/(" + Num(expectedCenterX) + "," + Num(expectedCenterY) + ")" +
                " size=" + Num(actualWidth) + "x" + Num(actualHeight) + "/" + Num(expectedWidth) + "x" + Num(expectedHeight) +
                " customScale=" + Num(actualCustomScale) + "/" + Num(expectedCustom) +
                " viewHeight=" + Num(actualViewHeight) + "/" + Num(expectedViewHeight) +
                " target=(" + Num(actualTargetX) + "," + Num(actualTargetY) + ")/(" + Num(expectedTargetX) + "," + Num(expectedTargetY) + ")" +
                " viewCenter=(" + Num(actualViewCenterX) + "," + Num(actualViewCenterY) + ")/(0,0)" +
                " on=" + Flag(isOn);
            if (!found || !scaleValid || !isOn) return false;
            return NearAbs(actualCenterX, expectedCenterX, 0.0011) && NearAbs(actualCenterY, expectedCenterY, 0.0011) &&
                NearAbs(actualWidth, expectedWidth, 0.0011) && NearAbs(actualHeight, expectedHeight, 0.0011) &&
                NearAbs(actualCustomScale, expectedCustom, Math.Max(1e-9, expectedCustom * 1e-6)) &&
                NearRel(actualViewHeight, expectedViewHeight) &&
                NearRel(actualTargetX, expectedTargetX) && NearRel(actualTargetY, expectedTargetY) &&
                NearAbs(actualViewCenterX, 0, 0.0011) && NearAbs(actualViewCenterY, 0, 0.0011);
        }

        /// <summary>
        /// Writes the report as UTF-8 without BOM, creating the parent directory. Fails loudly: IO and
        /// permission errors are rethrown (with the report path added, inner exception preserved).
        /// </summary>
        public static void WriteReport(string reportPath, string content)
        {
            if (string.IsNullOrWhiteSpace(reportPath))
                throw new ArgumentException("Self-test report path must not be empty.", "reportPath");
            try
            {
                string dir = Path.GetDirectoryName(reportPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(reportPath, content ?? "", new UTF8Encoding(false));
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new UnauthorizedAccessException("写入自检报告失败: " + reportPath + " (" + ex.Message + ")", ex);
            }
            catch (IOException ex)
            {
                throw new IOException("写入自检报告失败: " + reportPath + " (" + ex.Message + ")", ex);
            }
        }
    }
}
