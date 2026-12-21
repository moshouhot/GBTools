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
