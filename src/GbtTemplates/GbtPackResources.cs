using System;
using System.Collections.Generic;
using System.IO;

namespace GbtTemplates
{
    /// <summary>V15-S2b: kind of a pack resource file.</summary>
    internal enum GbtResourceKind
    {
        Frame,
        Symbol,
        Thumbnail,
    }

    /// <summary>V15-S2b: immutable catalog entry for a declared pack resource (paths are manifest-relative, '/' separated).</summary>
    internal sealed class GbtPackResourceRef
    {
        internal GbtPackResourceRef(GbtResourceKind kind, string id, string name, string discipline, string relativePath,
            string thumbnailPath, GbtMappingRule rule)
        {
            Kind = kind;
            Id = id;
            Name = name;
            Discipline = discipline;
            RelativePath = relativePath;
            ThumbnailPath = thumbnailPath;
            Rule = rule;
        }

        public GbtResourceKind Kind { get; private set; }
        public string Id { get; private set; }
        public string Name { get; private set; }
        /// <summary>Frames backed by a titleblocks.json item: that item's discipline (null = any).</summary>
        public string Discipline { get; private set; }
        public string RelativePath { get; private set; }
        public string ThumbnailPath { get; private set; }
        /// <summary>Frames backed by a titleblocks.json item: its mapping rule; otherwise null.</summary>
        public GbtMappingRule Rule { get; private set; }
    }

    /// <summary>
    /// V15-S2b: builds the resource catalog and resolves resources fail-closed. A resource is only ever served from
    /// the pack's verified cache snapshot (<see cref="GbtStandardPack.SnapshotRoot"/>): it must be declared in the
    /// manifest, sit in the directory/extension of its kind and match its manifest SHA-256 at read time. There is no
    /// fallback to the source directory, a UNC share or another snapshot. Pure BCL.
    /// </summary>
    internal static class GbtPackResources
    {
        private static readonly byte[] PngMagic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        // ------------------------------------------------------------------ catalog

        /// <summary>
        /// Frames: one entry per titleblocks item with a frames/ path (several disciplines may share a file), then
        /// manifest-only frames/*.dwg. Symbols: titleblocks symbols, then manifest-only symbols/*.dwg.
        /// Thumbnails: every thumbnails/*.png.
        /// </summary>
        internal static List<GbtPackResourceRef> BuildCatalog(GbtPackManifest manifest, IEnumerable<GbtMappingRule> rules,
            IEnumerable<GbtPackSymbolRef> symbols)
        {
            var list = new List<GbtPackResourceRef>();
            var usedFrames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var usedSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (rules != null)
                foreach (GbtMappingRule r in rules)
                {
                    if (r == null || r.FramePath == null || !Fits(r.FramePath, GbtResourceKind.Frame)) continue;
                    usedFrames.Add(r.FramePath);
                    list.Add(new GbtPackResourceRef(GbtResourceKind.Frame, r.Id, NameOf(r.FramePath), r.Discipline, r.FramePath, r.ThumbnailPath, r));
                }
            foreach (GbtPackFile f in manifest.Files)
                if (Fits(f.Path, GbtResourceKind.Frame) && !usedFrames.Contains(f.Path))
                    list.Add(new GbtPackResourceRef(GbtResourceKind.Frame, f.Path, NameOf(f.Path), null, f.Path, null, null));

            if (symbols != null)
                foreach (GbtPackSymbolRef s in symbols)
                {
                    if (s == null || s.SymbolPath == null || !Fits(s.SymbolPath, GbtResourceKind.Symbol)) continue;
                    usedSymbols.Add(s.SymbolPath);
                    list.Add(new GbtPackResourceRef(GbtResourceKind.Symbol, s.Id, string.IsNullOrEmpty(s.Name) ? NameOf(s.SymbolPath) : s.Name,
                        null, s.SymbolPath, s.ThumbnailPath, null));
                }
            foreach (GbtPackFile f in manifest.Files)
                if (Fits(f.Path, GbtResourceKind.Symbol) && !usedSymbols.Contains(f.Path))
                    list.Add(new GbtPackResourceRef(GbtResourceKind.Symbol, f.Path, NameOf(f.Path), null, f.Path, null, null));

            foreach (GbtPackFile f in manifest.Files)
                if (Fits(f.Path, GbtResourceKind.Thumbnail))
                    list.Add(new GbtPackResourceRef(GbtResourceKind.Thumbnail, f.Path, NameOf(f.Path), null, f.Path, null, null));
            return list;
        }

        // ------------------------------------------------------------------ resolution

        /// <summary>Full path of a verified resource inside the pack snapshot (live SHA-256 checked now).</summary>
        internal static bool TryResolveResource(GbtStandardPack pack, GbtPackResourceRef item, GbtResourceKind expected,
            out string fullPath, out string error)
        {
            fullPath = null;
            if (item == null) { error = "缺少资源。"; return false; }
            if (item.Kind != expected) { error = "资源“" + item.Id + "”类型为 " + item.Kind + "，需要 " + expected + "。"; return false; }
            string full, sha;
            if (!TryLocate(pack, item.RelativePath, expected, out full, out sha, out error)) return false;
            try
            {
                if (GbtPackLoader.ComputeSha256(full) != sha) { error = item.RelativePath + "：SHA-256 校验失败（缓存文件已被修改或损坏）。"; return false; }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                error = item.RelativePath + "：读取失败：" + ex.Message;
                return false;
            }
            fullPath = full;
            return true;
        }

        /// <summary>Resolves a path listed in <see cref="GbtStandardPack.Thumbnails"/>.</summary>
        internal static bool TryResolveThumbnailPath(GbtStandardPack pack, string relativePath, out string fullPath, out string error)
        {
            fullPath = null;
            GbtPackResourceRef thumb = FindThumbnail(pack, relativePath, out error);
            return thumb != null && TryResolveResource(pack, thumb, GbtResourceKind.Thumbnail, out fullPath, out error);
        }

        /// <summary>Reads a thumbnail item, or the thumbnail of a frame/symbol item.</summary>
        internal static bool TryReadThumbnail(GbtStandardPack pack, GbtPackResourceRef thumbnailOrOwner, out byte[] bytes, out string error)
        {
            bytes = null;
            if (thumbnailOrOwner == null) { error = "缺少资源。"; return false; }
            string rel = thumbnailOrOwner.Kind == GbtResourceKind.Thumbnail ? thumbnailOrOwner.RelativePath : thumbnailOrOwner.ThumbnailPath;
            if (string.IsNullOrEmpty(rel)) { error = "资源“" + thumbnailOrOwner.Id + "”没有缩略图。"; return false; }
            return TryReadThumbnailByPath(pack, rel, out bytes, out error);
        }

        /// <summary>
        /// Reads a declared thumbnail through one shared-read handle (closed before returning) and verifies the hash of
        /// exactly the bytes returned, a non-empty payload, the PNG signature and the 4 MB cap.
        /// </summary>
        internal static bool TryReadThumbnailByPath(GbtStandardPack pack, string relativePath, out byte[] bytes, out string error)
        {
            bytes = null;
            if (FindThumbnail(pack, relativePath, out error) == null) return false;
            string full, sha;
            if (!TryLocate(pack, relativePath, GbtResourceKind.Thumbnail, out full, out sha, out error)) return false;
            byte[] data;
            try
            {
                using (var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    long length = fs.Length;
                    if (length > GbtPackLoader.MaxJsonBytes) { error = relativePath + "：缩略图超过大小上限。"; return false; }
                    data = new byte[length];
                    int read = 0;
                    while (read < data.Length)
                    {
                        int n = fs.Read(data, read, data.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read != data.Length) { error = relativePath + "：读取不完整。"; return false; }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                error = relativePath + "：读取失败：" + ex.Message;
                return false;
            }
            if (GbtPackLoader.ComputeSha256(data) != sha) { error = relativePath + "：SHA-256 校验失败（缓存文件已被修改或损坏）。"; return false; }
            if (data.Length <= PngMagic.Length) { error = relativePath + "：不是有效的 PNG（内容为空）。"; return false; }
            for (int i = 0; i < PngMagic.Length; i++)
                if (data[i] != PngMagic[i]) { error = relativePath + "：不是有效的 PNG 文件。"; return false; }
            bytes = data;
            return true;
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>Gate shared by every read: bound pack, declared path of the right kind, safe path inside the snapshot, size cap.</summary>
        private static bool TryLocate(GbtStandardPack pack, string relativePath, GbtResourceKind kind, out string fullPath, out string sha, out string error)
        {
            fullPath = null;
            sha = null;
            error = null;
            if (pack == null) { error = "没有当前标准包。"; return false; }
            if (pack.IsBuiltin) { error = "内置国标包没有外部资源。"; return false; }
            string root = pack.SnapshotRoot;
            if (string.IsNullOrEmpty(root)) { error = "标准包未绑定已校验的本地缓存快照，拒绝读取资源（请先同步）。"; return false; }
            if (root.StartsWith(@"\\", StringComparison.Ordinal) || root.StartsWith("//", StringComparison.Ordinal))
            { error = "缓存快照位于网络路径，拒绝读取资源。"; return false; }
            if (string.IsNullOrEmpty(relativePath) || !Fits(relativePath, kind))
            { error = "资源路径“" + relativePath + "”不属于 " + kind + " 目录或扩展名不符。"; return false; }
            foreach (GbtPackFile f in pack.Manifest.Files)
                if (string.Equals(f.Path, relativePath, StringComparison.Ordinal)) { sha = f.Sha256; break; }
            if (sha == null) { error = "资源“" + relativePath + "”未在 manifest.json 中声明。"; return false; }

            string full;
            if (!GbtPackLoader.TryResolveFile(root, relativePath, out full, out error)) return false;
            try
            {
                if (!File.Exists(full)) { error = "缓存中缺少资源：" + relativePath; return false; }
                if (new FileInfo(full).Length > GbtPackLoader.MaxResourceBytes) { error = relativePath + "：文件超过大小上限。"; return false; }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                error = relativePath + "：读取失败：" + ex.Message;
                return false;
            }
            fullPath = full;
            return true;
        }

        private static GbtPackResourceRef FindThumbnail(GbtStandardPack pack, string relativePath, out string error)
        {
            error = null;
            if (pack != null && relativePath != null)
                foreach (GbtPackResourceRef t in pack.Thumbnails)
                    if (string.Equals(t.RelativePath, relativePath, StringComparison.Ordinal)) return t;
            error = pack == null ? "没有当前标准包。" : "缩略图“" + relativePath + "”不在标准包资源目录中。";
            return null;
        }

        internal static bool Fits(string relativePath, GbtResourceKind kind)
        {
            if (relativePath == null) return false;
            string dir = kind == GbtResourceKind.Frame ? "frames/" : kind == GbtResourceKind.Symbol ? "symbols/" : "thumbnails/";
            string ext = kind == GbtResourceKind.Thumbnail ? ".png" : ".dwg";
            return relativePath.Length > dir.Length + ext.Length
                && relativePath.StartsWith(dir, StringComparison.OrdinalIgnoreCase)
                && relativePath.EndsWith(ext, StringComparison.OrdinalIgnoreCase);
        }

        private static string NameOf(string relativePath)
        {
            int slash = relativePath.LastIndexOf('/');
            string file = slash >= 0 ? relativePath.Substring(slash + 1) : relativePath;
            int dot = file.LastIndexOf('.');
            return dot > 0 ? file.Substring(0, dot) : file;
        }
    }
}
