using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace GbtTemplates
{
    /// <summary>
    /// V15-S3c: the single .gbtpack (flat ZIP) writer and strict reader shared by the pack studio and the installer.
    /// The reader validates every entry before writing anything, caps declared and streamed sizes, requires an
    /// exact 1:1 match with manifest.json, writes only new files inside the target and finishes with TryLoad.
    /// ZipFile.ExtractToDirectory is never used.
    /// </summary>
    internal static class GbtPackArchive
    {
        internal const string Extension = ".gbtpack";
        private const int MaxEntryNameLength = 240;
        /// <summary>Compressed archives may slightly exceed the raw total (stored data + headers).</summary>
        internal const long MaxArchiveBytes = GbtPackLoader.MaxTotalBytes + 8L * 1024 * 1024;
        private static readonly DateTimeOffset FixedTimestamp = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private static readonly string[] DeviceNames =
        {
            "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        // ------------------------------------------------------------------ write

        /// <summary>
        /// Packs a verified release directory (TryLoad + no undeclared files) into a new flat ZIP: manifest.json first,
        /// then the declared files in ordinal order with exact '/' names at the root. The archive is written to a temp
        /// file next to <paramref name="archivePath"/>, re-read through <see cref="TryExtractAndLoad"/>, then moved in.
        /// </summary>
        public static bool TryCreateArchive(string releaseDir, string archivePath, Version pluginVersion, out string error)
        {
            error = null;
            string temp = null, verify = null;
            try
            {
                if (string.IsNullOrWhiteSpace(releaseDir) || string.IsNullOrWhiteSpace(archivePath)) return Fail("Release directory and archive path are required.", out error);
                string root = Path.GetFullPath(releaseDir).TrimEnd('\\', '/');
                string target = Path.GetFullPath(archivePath);
                if (!GbtPackLoader.TryLoad(root, pluginVersion, out GbtStandardPack pack, out string err)) return Fail("Release is invalid: " + err, out error);
                List<string> undeclared = GbtPackSource.FindUndeclaredFiles(root, pack.Manifest);
                if (undeclared.Count > 0) return Fail("Release contains undeclared files: " + string.Join(", ", undeclared), out error);
                if (File.Exists(target) || Directory.Exists(target)) return Fail("Archive already exists and will not be overwritten: " + target, out error);
                if (target.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return Fail("Archive must not be inside the release directory.", out error);
                string parent = Path.GetDirectoryName(target);
                if (string.IsNullOrEmpty(parent) || Path.GetFileName(target).Length == 0 || !Directory.Exists(parent))
                    return Fail("Archive directory does not exist: " + target, out error);

                var names = new List<string>();
                foreach (GbtPackFile f in pack.Manifest.Files) names.Add(f.Path);
                names.Sort(StringComparer.Ordinal);
                names.Insert(0, GbtPackLoader.ManifestFileName);

                temp = Path.Combine(parent, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N").Substring(0, 12) + ".tmp");
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, true))
                        foreach (string name in names)
                        {
                            if (!GbtPackLoader.TryResolveFile(root, name, out string full, out err)) return Fail(err, out error);
                            ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                            entry.LastWriteTime = FixedTimestamp;
                            using (var src = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read))
                            using (Stream dst = entry.Open()) src.CopyTo(dst);
                        }
                    fs.Flush(true);
                }

                verify = Path.Combine(Path.GetTempPath(), "gbtools-archive-verify-" + Guid.NewGuid().ToString("N"));
                if (!TryExtractAndLoad(temp, verify, pluginVersion, out _, out _, out err)) return Fail("Archive round-trip verification failed: " + err, out error);
                if (GbtPackLoader.ComputeSha256(Path.Combine(verify, GbtPackLoader.ManifestFileName)) != GbtPackLoader.ComputeSha256(Path.Combine(root, GbtPackLoader.ManifestFileName)))
                    return Fail("Archive round-trip verification failed: manifest.json differs.", out error);
                File.Move(temp, target);
                temp = null;
                return true;
            }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { return Fail("Writing archive failed: " + ex.Message, out error); }
            finally
            {
                TryDeleteFile(temp);
                TryDeleteDirectory(verify);
            }
        }

        // ------------------------------------------------------------------ read

        /// <summary>
        /// Strictly extracts <paramref name="archivePath"/> into a missing or empty <paramref name="targetDirectory"/> and
        /// loads it. On any failure everything this call created is removed (best effort) and false is returned.
        /// </summary>
        public static bool TryExtractAndLoad(string archivePath, string targetDirectory, Version pluginVersion,
            out GbtStandardPack pack, out GbtPackManifest manifest, out string error)
        {
            pack = null;
            manifest = null;
            error = null;
            GbtPackTargetWriter writer = null;
            bool ok = false;
            try
            {
                if (string.IsNullOrWhiteSpace(archivePath)) throw new GbtPackSourceException("Archive path is required.");
                string full = Path.GetFullPath(archivePath);
                if (!File.Exists(full)) throw new GbtPackSourceException("Archive not found: " + full);
                var info = new FileInfo(full);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new GbtPackSourceException("Archive must not be a link or mount point.");
                if (info.Length > MaxArchiveBytes) throw new GbtPackSourceException("Archive exceeds " + MaxArchiveBytes + " bytes.");

                using (var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Read, false, Encoding.UTF8))
                {
                    ZipArchiveEntry manifestEntry = Scan(zip);
                    long total = 0;
                    byte[] manifestBytes;
                    using (var ms = new MemoryStream())
                    {
                        CopyCapped(manifestEntry, ms, GbtPackLoader.MaxJsonBytes, ref total);
                        manifestBytes = ms.ToArray();
                    }
                    if (!GbtPackLoader.TryParseManifestBytes(manifestBytes, pluginVersion, out GbtPackManifest parsed, out string err))
                        throw new GbtPackSourceException(err);

                    var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
                    foreach (ZipArchiveEntry e in zip.Entries)
                        if (!ReferenceEquals(e, manifestEntry)) entries[e.FullName] = e;
                    var declared = new List<string>();
                    foreach (GbtPackFile f in parsed.Files)
                    {
                        if (!entries.ContainsKey(f.Path)) throw new GbtPackSourceException("Declared file is missing from the archive: " + f.Path);
                        declared.Add(f.Path);
                    }
                    if (declared.Count != entries.Count)
                        foreach (string name in entries.Keys)
                            if (!declared.Contains(name)) throw new GbtPackSourceException("Archive entry is not declared in manifest.json: " + name);
                    declared.Sort(StringComparer.Ordinal);

                    writer = GbtPackTargetWriter.Open(targetDirectory);
                    using (FileStream m = writer.CreateFile(GbtPackLoader.ManifestFileName)) m.Write(manifestBytes, 0, manifestBytes.Length);
                    foreach (string name in declared)
                        using (FileStream dst = writer.CreateFile(name))
                            CopyCapped(entries[name], dst, CapFor(name), ref total);
                }

                if (!GbtPackLoader.TryLoad(writer.Root, pluginVersion, out pack, out string loadError)) throw new GbtPackSourceException(loadError);
                manifest = pack.Manifest;
                ok = true;
                return true;
            }
            catch (GbtPackSourceException ex) { return Fail(ex.Message, out error); }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { return Fail("Archive is unreadable or corrupt: " + ex.Message, out error); }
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

        /// <summary>Validates every entry name/kind/size and returns the single manifest.json entry. Writes nothing.</summary>
        private static ZipArchiveEntry Scan(ZipArchive zip)
        {
            if (zip.Entries.Count > GbtPackLoader.MaxFiles + 1) throw new GbtPackSourceException("Archive has more than " + (GbtPackLoader.MaxFiles + 1) + " entries.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ZipArchiveEntry manifest = null;
            long declaredTotal = 0;
            foreach (ZipArchiveEntry e in zip.Entries)
            {
                string name = e.FullName;
                string bad = CheckEntryName(name);
                if (bad != null) throw new GbtPackSourceException("Illegal archive entry '" + name + "': " + bad);
                if (((e.ExternalAttributes >> 16) & 0xF000) == 0xA000) throw new GbtPackSourceException("Symbolic link entries are not allowed: " + name);
                if (!names.Add(name) || dirs.Contains(name)) throw new GbtPackSourceException("Duplicate or colliding archive entry: " + name);
                for (int i = name.IndexOf('/'); i >= 0; i = name.IndexOf('/', i + 1))
                {
                    string prefix = name.Substring(0, i);
                    if (names.Contains(prefix)) throw new GbtPackSourceException("Archive entry collides with a directory: " + prefix);
                    dirs.Add(prefix);
                }
                if (e.Length < 0 || e.Length > CapFor(name)) throw new GbtPackSourceException(name + " exceeds " + CapFor(name) + " bytes.");
                if ((declaredTotal += e.Length) > GbtPackLoader.MaxTotalBytes) throw new GbtPackSourceException("Archive content exceeds " + GbtPackLoader.MaxTotalBytes + " bytes.");
                if (string.Equals(name, GbtPackLoader.ManifestFileName, StringComparison.Ordinal)) manifest = e;
            }
            if (manifest == null) throw new GbtPackSourceException("Archive has no root manifest.json.");
            return manifest;
        }

        private static string CheckEntryName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "empty name";
            if (name.Length > MaxEntryNameLength) return "name too long";
            if (name.IndexOf('\\') >= 0) return "'\\' separators are not allowed";
            if (name.IndexOf(':') >= 0) return "':' (drive or stream) is not allowed";
            if (name[0] == '/') return "absolute or UNC paths are not allowed";
            if (name[name.Length - 1] == '/') return "directory entries are not allowed";
            char[] invalid = Path.GetInvalidFileNameChars();
            foreach (string seg in name.Split('/'))
            {
                if (seg.Length == 0) return "empty path segment";
                if (seg == "." || seg == "..") return "'.' and '..' segments are not allowed";
                if (seg.EndsWith(".", StringComparison.Ordinal) || seg.EndsWith(" ", StringComparison.Ordinal)) return "segments must not end with '.' or space";
                if (seg.IndexOfAny(invalid) >= 0) return "invalid characters";
                int dot = seg.IndexOf('.');
                if (Array.IndexOf(DeviceNames, (dot >= 0 ? seg.Substring(0, dot) : seg).TrimEnd(' ').ToUpperInvariant()) >= 0) return "device names are not allowed";
            }
            return null;
        }

        private static long CapFor(string name) =>
            name == GbtPackLoader.ManifestFileName || Array.IndexOf(GbtPackLoader.CoreFiles, name) >= 0 ? GbtPackLoader.MaxJsonBytes : GbtPackLoader.MaxResourceBytes;

        /// <summary>Streams an entry under a hard per-entry cap and the cumulative total; the byte count must equal the declared length.</summary>
        private static void CopyCapped(ZipArchiveEntry entry, Stream dst, long cap, ref long total)
        {
            var buffer = new byte[81920];
            long copied = 0;
            using (Stream src = entry.Open())
                for (int n; (n = src.Read(buffer, 0, buffer.Length)) > 0;)
                {
                    copied += n;
                    total += n;
                    if (copied > cap || copied > entry.Length) throw new GbtPackSourceException(entry.FullName + " decompresses beyond its declared size or cap.");
                    if (total > GbtPackLoader.MaxTotalBytes) throw new GbtPackSourceException("Archive content exceeds " + GbtPackLoader.MaxTotalBytes + " bytes.");
                    dst.Write(buffer, 0, n);
                }
            if (copied != entry.Length) throw new GbtPackSourceException(entry.FullName + " is truncated.");
        }

        // ------------------------------------------------------------------ helpers

        internal static bool Fail(string message, out string error)
        {
            error = string.IsNullOrEmpty(message) ? "Standard pack archive is invalid." : message;
            return false;
        }

        internal static void TryDeleteFile(string path)
        {
            if (path == null) return;
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { }
        }

        internal static void TryDeleteDirectory(string path)
        {
            if (path == null) return;
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { }
        }
    }

    internal sealed class GbtPackSourceException : Exception
    {
        public GbtPackSourceException(string message) : base(message) { }
    }

    /// <summary>
    /// Writes new files (FileMode.CreateNew) strictly inside a target directory that was missing or empty, and can
    /// roll back exactly what it created.
    /// </summary>
    internal sealed class GbtPackTargetWriter
    {
        private readonly bool _createdRoot;
        private readonly List<string> _files = new List<string>();
        private readonly List<string> _dirs = new List<string>();

        private GbtPackTargetWriter(string root, bool createdRoot)
        {
            Root = root;
            _createdRoot = createdRoot;
        }

        public string Root { get; }

        public static GbtPackTargetWriter Open(string targetDirectory)
        {
            if (string.IsNullOrWhiteSpace(targetDirectory)) throw new GbtPackSourceException("Target directory is required.");
            string root = Path.GetFullPath(targetDirectory).TrimEnd('\\', '/');
            if (Path.GetFileName(root).Length == 0) throw new GbtPackSourceException("Target directory must not be a drive root.");
            if (File.Exists(root)) throw new GbtPackSourceException("Target is an existing file: " + root);
            if (Directory.Exists(root))
            {
                if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) throw new GbtPackSourceException("Target directory must not be a link or mount point.");
                if (Directory.GetFileSystemEntries(root).Length > 0) throw new GbtPackSourceException("Target directory is not empty: " + root);
                return new GbtPackTargetWriter(root, false);
            }
            Directory.CreateDirectory(root);
            return new GbtPackTargetWriter(root, true);
        }

        public FileStream CreateFile(string relativePath)
        {
            if (!GbtPackLoader.TryResolveFile(Root, relativePath, out string full, out string err)) throw new GbtPackSourceException(err);
            var missing = new List<string>();
            for (string d = Path.GetDirectoryName(full); d.Length > Root.Length && !Directory.Exists(d); d = Path.GetDirectoryName(d)) missing.Add(d);
            for (int i = missing.Count - 1; i >= 0; i--)
            {
                Directory.CreateDirectory(missing[i]);
                _dirs.Add(missing[i]);
            }
            var fs = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            _files.Add(full);
            return fs;
        }

        public void Rollback()
        {
            if (_createdRoot)
            {
                GbtPackArchive.TryDeleteDirectory(Root);
                return;
            }
            foreach (string f in _files) GbtPackArchive.TryDeleteFile(f);
            for (int i = _dirs.Count - 1; i >= 0; i--)
                try { if (Directory.Exists(_dirs[i])) Directory.Delete(_dirs[i], false); }
                catch (Exception ex) when (GbtPackCache.IsIo(ex)) { }
        }
    }
}
