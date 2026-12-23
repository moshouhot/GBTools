using System;
using System.Collections.Generic;
using System.IO;

namespace GbtTemplates
{
    internal enum GbtPackSourceKind
    {
        Directory,
        Archive,
    }

    /// <summary>Result of <see cref="GbtPackSource.TryInspect"/>. For archives <see cref="Pack"/> is detached: its extraction was removed.</summary>
    internal sealed class GbtPackSourceInspection
    {
        public GbtPackSourceKind Kind { get; internal set; }
        public string NormalizedPath { get; internal set; }
        public GbtPackManifest Manifest { get; internal set; }
        public GbtStandardPack Pack { get; internal set; }
        /// <summary>manifest.json + declared files.</summary>
        public int FileCount { get; internal set; }
        /// <summary>Files (or links) present in a directory source but not declared; always empty for archives (enforced 1:1).</summary>
        public IList<string> UndeclaredFiles { get; internal set; }
    }

    /// <summary>
    /// V15-S3c: one precheck/materialize contract for both release directories and .gbtpack archives. Only manifest.json
    /// and the declared files are ever published, whichever the source kind.
    /// </summary>
    internal static class GbtPackSource
    {
        public static bool TryInspect(string sourcePath, Version pluginVersion, out GbtPackSourceInspection inspection, out string error)
        {
            inspection = null;
            error = null;
            string temp = null;
            try
            {
                if (!TryClassify(sourcePath, out string full, out GbtPackSourceKind kind, out error)) return false;
                string root = full;
                GbtStandardPack pack;
                if (kind == GbtPackSourceKind.Archive)
                {
                    temp = NewTempDirectory("gbtools-pack-inspect-");
                    if (!GbtPackArchive.TryExtractAndLoad(full, temp, pluginVersion, out pack, out _, out error)) return false;
                    root = temp;
                }
                else if (!GbtPackLoader.TryLoad(full, pluginVersion, out pack, out error)) return false;

                inspection = new GbtPackSourceInspection
                {
                    Kind = kind,
                    NormalizedPath = full,
                    Manifest = pack.Manifest,
                    Pack = pack,
                    FileCount = pack.Manifest.Files.Count + 1,
                    UndeclaredFiles = FindUndeclaredFiles(root, pack.Manifest),
                };
                return true;
            }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { return GbtPackArchive.Fail("Reading pack source failed: " + ex.Message, out error); }
            finally { GbtPackArchive.TryDeleteDirectory(temp); }
        }

        /// <summary>
        /// Publishes manifest.json + declared files into a missing or empty <paramref name="targetDirectory"/> (CreateNew only)
        /// and loads the copy. On failure everything this call created is removed.
        /// </summary>
        public static bool TryMaterializeToDirectory(string sourcePath, string targetDirectory, Version pluginVersion,
            out GbtStandardPack pack, out GbtPackManifest manifest, out string error)
        {
            pack = null;
            manifest = null;
            error = null;
            if (!TryClassify(sourcePath, out string full, out GbtPackSourceKind kind, out error)) return false;
            if (kind == GbtPackSourceKind.Archive) return GbtPackArchive.TryExtractAndLoad(full, targetDirectory, pluginVersion, out pack, out manifest, out error);

            GbtPackTargetWriter writer = null;
            bool ok = false;
            try
            {
                if (!GbtPackLoader.TryLoad(full, pluginVersion, out GbtStandardPack source, out error)) return false;
                if (string.IsNullOrWhiteSpace(targetDirectory)) return GbtPackArchive.Fail("Target directory is required.", out error);
                string a = full.TrimEnd('\\', '/') + "\\", b = Path.GetFullPath(targetDirectory).TrimEnd('\\', '/') + "\\";
                if (a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase))
                    return GbtPackArchive.Fail("Source and target directories must not overlap.", out error);

                var names = new List<string> { GbtPackLoader.ManifestFileName };
                foreach (GbtPackFile f in source.Manifest.Files) names.Add(f.Path);
                writer = GbtPackTargetWriter.Open(targetDirectory);
                foreach (string name in names)
                {
                    if (!GbtPackLoader.TryResolveFile(full, name, out string src, out error)) return false;
                    using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (FileStream output = writer.CreateFile(name))
                        input.CopyTo(output);
                }
                if (!GbtPackLoader.TryLoad(writer.Root, pluginVersion, out pack, out error)) return false;
                manifest = pack.Manifest;
                ok = true;
                return true;
            }
            catch (GbtPackSourceException ex) { return GbtPackArchive.Fail(ex.Message, out error); }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { return GbtPackArchive.Fail("Copying pack failed: " + ex.Message, out error); }
            finally
            {
                if (!ok)
                {
                    pack = null;
                    manifest = null;
                    writer?.Rollback();
                }
            }
        }

        /// <summary>Ordinal-sorted '/' paths of files and links under <paramref name="root"/> that the manifest does not declare.</summary>
        internal static List<string> FindUndeclaredFiles(string root, GbtPackManifest manifest)
        {
            string full = Path.GetFullPath(root).TrimEnd('\\', '/');
            var declared = new HashSet<string>(StringComparer.Ordinal) { GbtPackLoader.ManifestFileName };
            foreach (GbtPackFile f in manifest.Files) declared.Add(f.Path);
            var result = new List<string>();
            var pending = new Stack<string>();
            pending.Push(full);
            while (pending.Count > 0)
            {
                string dir = pending.Pop();
                foreach (string f in Directory.GetFiles(dir))
                {
                    string rel = f.Substring(full.Length + 1).Replace('\\', '/');
                    if (!declared.Contains(rel) || IsReparse(f)) result.Add(rel);
                }
                foreach (string d in Directory.GetDirectories(dir))
                    if (IsReparse(d)) result.Add(d.Substring(full.Length + 1).Replace('\\', '/') + "/");
                    else pending.Push(d);
            }
            result.Sort(StringComparer.Ordinal);
            return result;
        }

        private static bool TryClassify(string sourcePath, out string full, out GbtPackSourceKind kind, out string error)
        {
            full = null;
            kind = GbtPackSourceKind.Directory;
            error = null;
            try
            {
                if (string.IsNullOrWhiteSpace(sourcePath)) return GbtPackArchive.Fail("Pack source path is required.", out error);
                full = Path.GetFullPath(sourcePath);
                if (File.Exists(full))
                {
                    if (!full.EndsWith(GbtPackArchive.Extension, StringComparison.OrdinalIgnoreCase)) return GbtPackArchive.Fail("Pack source file must be a " + GbtPackArchive.Extension + " archive: " + full, out error);
                    kind = GbtPackSourceKind.Archive;
                    return true;
                }
                if (Directory.Exists(full)) return true;
                return GbtPackArchive.Fail("Pack source not found: " + full, out error);
            }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { return GbtPackArchive.Fail("Pack source path is invalid: " + ex.Message, out error); }
        }

        private static string NewTempDirectory(string prefix) => Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));

        private static bool IsReparse(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }
}
