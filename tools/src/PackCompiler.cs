using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using GbtTemplates;

namespace GBToolsPackStudio
{
    internal sealed class NewProjectRequest
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string OutputDirectory { get; set; }
        public string Version { get; set; } = "1.0.0";
        public string MinPluginVersion { get; set; } = "1.5.0";
        public string DefaultDiscipline { get; set; } = "建筑";
    }

    internal sealed class PackBuildRequest
    {
        public string ProjectRoot { get; set; }
        public string OutputDirectory { get; set; }
        /// <summary>.gbtpack output (V15-S3c). OutputDirectory, ArchivePath or both; at least one is required.</summary>
        public string ArchivePath { get; set; }
    }

    /// <summary>
    /// Fail-closed standard pack compiler: project → staged release → loader + isolated cache round trip +
    /// resource checks → Directory.Move. Only temp directories created by the current run are ever deleted.
    /// </summary>
    internal static class PackCompiler
    {
        private static readonly string[] ResourceDirs = { "frames", "symbols", "thumbnails" };
        private static readonly string[] ResourceExtensions = { ".dwg", ".dwg", ".png" };
        internal static TimeSpan SyncTimeout = TimeSpan.FromMinutes(2);

        // ------------------------------------------------------------------ new project

        public static StudioResult NewProject(NewProjectRequest req)
        {
            var r = new StudioResult { Command = "new-project" };
            string staging = null;
            try
            {
                if (req == null) return Done(Error(r, "request_missing", null, null, "Request is missing."));
                var m = new PackProjectMetadata
                {
                    Id = req.Id, Name = req.Name, Version = req.Version, MinPluginVersion = req.MinPluginVersion, DefaultDiscipline = req.DefaultDiscipline,
                };
                r.Errors.AddRange(PackProjectMetadata.ValidateMetadata(m));
                GbtStandardPack builtin = GbtStandardPack.CreateBuiltin();
                if (r.Errors.Count == 0 && !builtin.Manifest.Disciplines.Contains(m.DefaultDiscipline))
                    Error(r, "default_discipline_unknown", PackProjectMetadata.FileName, "defaultDiscipline", "defaultDiscipline '" + m.DefaultDiscipline + "' is not a built-in discipline.");
                string outDir = CheckTarget(req.OutputDirectory, true, r);
                if (r.Errors.Count > 0) return Done(r);

                staging = Sibling(outDir);
                int files = Seed(staging, m, builtin);
                VerifyProject(staging, r);
                if (r.Errors.Count > 0) return Done(r);
                if (Directory.Exists(outDir)) Directory.Delete(outDir); // empty by contract; throws if something appeared meanwhile
                Directory.Move(staging, outDir);
                staging = null;
                r.PackId = m.Id;
                r.Version = m.Version;
                r.OutputDirectory = outDir;
                r.FileCount = files;
                return Done(r);
            }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { return Done(Error(r, "io_error", null, null, ex.Message)); }
            finally { TryDelete(staging); }
        }

        private static int Seed(string dir, PackProjectMetadata m, GbtStandardPack b)
        {
            Directory.CreateDirectory(dir);
            PackProjectMetadata.SaveMetadata(dir, m);
            var papers = new List<string>();
            foreach (PaperSpec p in b.SupportedPapers) papers.Add(p.Name);
            var framePapers = new List<string>();
            foreach (PaperSpec p in b.SupportedFramePapers) framePapers.Add(p.Name);
            int common = b.GetCommonLayers().Count;
            var groups = new List<KeyValuePair<string, List<GbtLayerSpec>>>();
            foreach (string d in b.GetDisciplinesWithAddOns())
            {
                List<GbtLayerSpec> all = b.GetLayers(d);
                groups.Add(new KeyValuePair<string, List<GbtLayerSpec>>(d, all.GetRange(common, all.Count - common)));
            }
            PackJsonWriter.WriteFile(Path.Combine(dir, "disciplines.json"), PackJsonWriter.Disciplines(b.GetDisciplines(), papers, framePapers, b.RecommendedScales));
            PackJsonWriter.WriteFile(Path.Combine(dir, "layers.json"), PackJsonWriter.Layers(b.GetCommonLayers(), groups));
            PackJsonWriter.WriteFile(Path.Combine(dir, "styles.json"), PackJsonWriter.Styles(b.TextStyle, null));
            PackJsonWriter.WriteFile(Path.Combine(dir, "titleblocks.json"), PackJsonWriter.TitleBlocksV2());
            PackJsonWriter.WriteFile(Path.Combine(dir, "checks.json"), PackJsonWriter.Checks());
            foreach (string rd in ResourceDirs) Directory.CreateDirectory(Path.Combine(dir, rd));
            return 1 + GbtPackLoader.CoreFiles.Length;
        }

        // ------------------------------------------------------------------ validate

        public static StudioResult Validate(string path)
        {
            var r = new StudioResult { Command = "validate" };
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return Done(Error(r, "path_missing", null, null, "A path is required."));
                string full = Path.GetFullPath(path);
                if (File.Exists(full))
                {
                    if (!full.EndsWith(GbtPackArchive.Extension, StringComparison.OrdinalIgnoreCase))
                        return Done(Error(r, "path_not_directory", null, null, "Path must be a project or release directory or a .gbtpack archive: " + full));
                    r.Data["kind"] = "archive";
                    VerifyArchive(full, null, r);
                    return Done(r);
                }
                if (!Directory.Exists(full)) return Done(Error(r, "path_not_found", null, null, "Directory not found: " + full));
                if (File.Exists(Path.Combine(full, PackProjectMetadata.FileName)))
                {
                    r.Data["kind"] = "project";
                    VerifyProject(full, r);
                }
                else if (File.Exists(Path.Combine(full, GbtPackLoader.ManifestFileName)))
                {
                    r.Data["kind"] = "release";
                    VerifyRelease(full, r);
                }
                else Error(r, "not_a_pack", null, null, "Directory contains neither project.json nor manifest.json: " + full);
                return Done(r);
            }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { return Done(Error(r, "io_error", null, null, ex.Message)); }
        }

        /// <summary>Same pipeline as Build into a private temp directory that is always removed.</summary>
        private static void VerifyProject(string projectRoot, StudioResult r)
        {
            if (!PackProjectMetadata.TryLoadMetadata(projectRoot, out PackProjectMetadata m, out List<StudioDiagnostic> errors))
            {
                r.Errors.AddRange(errors);
                return;
            }
            string temp = Path.Combine(Path.GetTempPath(), "gbtools-studio-validate-" + Guid.NewGuid().ToString("N"));
            try { if (Compile(Path.GetFullPath(projectRoot), m, temp, r)) VerifyRelease(temp, r); }
            finally { TryDelete(temp); }
        }

        /// <summary>
        /// Strict extraction (the installer's entry point) into a private temp directory, then the full release verification.
        /// When <paramref name="expectedManifestSha"/> is given the extracted manifest.json must match it byte for byte.
        /// </summary>
        private static void VerifyArchive(string archive, string expectedManifestSha, StudioResult r)
        {
            string temp = Path.Combine(Path.GetTempPath(), "gbtools-studio-archive-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (!GbtPackArchive.TryExtractAndLoad(archive, temp, GbtStandardPack.CurrentPluginVersion, out _, out _, out string err))
                {
                    Error(r, "archive_invalid", null, null, "Archive is invalid: " + err);
                    return;
                }
                if (expectedManifestSha != null && GbtPackLoader.ComputeSha256(Path.Combine(temp, GbtPackLoader.ManifestFileName)) != expectedManifestSha)
                    Error(r, "archive_invalid", GbtPackLoader.ManifestFileName, null, "Archive manifest.json differs from the staged release.");
                else VerifyRelease(temp, r);
            }
            finally { TryDelete(temp); }
        }

        // ------------------------------------------------------------------ build

        public static StudioResult Build(PackBuildRequest req)
        {
            var r = new StudioResult { Command = "build-pack" };
            string staging = null, tempArchive = null;
            try
            {
                if (req == null || string.IsNullOrWhiteSpace(req.ProjectRoot)) return Done(Error(r, "project_missing", null, null, "A project directory is required."));
                string project = Path.GetFullPath(req.ProjectRoot);
                if (!Directory.Exists(project)) return Done(Error(r, "project_not_found", null, null, "Project directory not found: " + project));
                bool wantDir = !string.IsNullOrWhiteSpace(req.OutputDirectory), wantArchive = !string.IsNullOrWhiteSpace(req.ArchivePath);
                if (!wantDir && !wantArchive) return Done(Error(r, "output_missing", null, null, "An output directory and/or an archive path is required."));
                string outDir = null, archive = null;
                if (wantDir)
                {
                    if (Overlaps(project, req.OutputDirectory))
                        return Done(Error(r, "output_overlaps_project", null, null, "Output directory and project directory must not overlap or be nested."));
                    outDir = CheckTarget(req.OutputDirectory, false, r);
                }
                if (wantArchive) archive = CheckArchive(req.ArchivePath, project, outDir, r);
                if (r.Errors.Count > 0) return Done(r);
                if (!PackProjectMetadata.TryLoadMetadata(project, out PackProjectMetadata m, out List<StudioDiagnostic> errors))
                {
                    r.Errors.AddRange(errors);
                    return Done(r);
                }

                staging = Sibling(outDir ?? archive);
                if (Compile(project, m, staging, r)) VerifyRelease(staging, r);
                if (r.Errors.Count > 0) return Done(r);
                if (archive != null)
                {
                    tempArchive = Sibling(archive);
                    if (!GbtPackArchive.TryCreateArchive(staging, tempArchive, GbtStandardPack.CurrentPluginVersion, out string err))
                        return Done(Error(r, "archive_failed", null, null, "Creating the archive failed: " + err));
                    VerifyArchive(tempArchive, GbtPackLoader.ComputeSha256(Path.Combine(staging, GbtPackLoader.ManifestFileName)), r);
                    if (r.Errors.Count > 0) return Done(r);
                }

                // Promote: directory first, then archive; if the archive cannot be promoted the new directory is removed.
                if (outDir != null)
                {
                    Directory.Move(staging, outDir);
                    staging = null;
                }
                if (archive != null)
                {
                    try { File.Move(tempArchive, archive); }
                    catch (Exception ex) when (GbtPackCache.IsIo(ex))
                    {
                        if (outDir != null) TryDelete(outDir);
                        return Done(Error(r, "promote_failed", null, null, "Archive could not be published; no output was kept: " + ex.Message));
                    }
                    tempArchive = null;
                }
                r.OutputDirectory = outDir;
                r.ArchivePath = archive;
                return Done(r);
            }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { return Done(Error(r, "io_error", null, null, ex.Message)); }
            finally
            {
                TryDelete(staging);
                GbtPackArchive.TryDeleteFile(tempArchive);
            }
        }

        /// <summary>Full .gbtpack path; refuses a bad name/extension, overlap with the project or output directory, or an existing path.</summary>
        private static string CheckArchive(string path, string project, string outDir, StudioResult r)
        {
            string full = Path.GetFullPath(path);
            if (Path.GetFileName(full).Length == 0 || string.IsNullOrEmpty(Path.GetDirectoryName(full)))
                Error(r, "archive_invalid", null, null, "Archive path must name a file: " + path);
            else if (!full.EndsWith(GbtPackArchive.Extension, StringComparison.OrdinalIgnoreCase))
                Error(r, "archive_invalid", null, null, "Archive path must end with " + GbtPackArchive.Extension + ": " + full);
            else if (Overlaps(project, full) || (outDir != null && Overlaps(outDir, full)))
                Error(r, "archive_overlaps", null, null, "Archive must not be inside (or contain) the project or output directory.");
            else if (File.Exists(full) || Directory.Exists(full))
                Error(r, "archive_exists", null, null, "Archive already exists and will not be overwritten: " + full);
            return full;
        }

        /// <summary>Stages core JSON (verbatim) + resources and writes manifest.json. False when nothing usable was staged.</summary>
        private static bool Compile(string project, PackProjectMetadata m, string staging, StudioResult r)
        {
            int before = r.Errors.Count;
            foreach (string core in GbtPackLoader.CoreFiles)
            {
                string src = Path.Combine(project, core);
                if (!File.Exists(src)) Error(r, "core_file_missing", core, null, "Required file is missing: " + core);
                else if (IsReparse(src)) Error(r, "reparse_point", core, null, "Links and mount points are not allowed.");
                else if (new FileInfo(src).Length > GbtPackLoader.MaxJsonBytes) Error(r, "file_too_large", core, null, core + " exceeds " + GbtPackLoader.MaxJsonBytes + " bytes.");
            }
            if (r.Errors.Count > before) return false;
            List<string> disciplines = ReadDisciplineNames(Path.Combine(project, "disciplines.json"), r);
            if (disciplines == null) return false;
            if (!disciplines.Contains(m.DefaultDiscipline))
                Error(r, "default_discipline_unknown", PackProjectMetadata.FileName, "defaultDiscipline", "defaultDiscipline '" + m.DefaultDiscipline + "' is not defined in disciplines.json.");
            if (r.Errors.Count > before) return false;

            Directory.CreateDirectory(staging);
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            long total = 0;
            foreach (string core in GbtPackLoader.CoreFiles)
            {
                File.Copy(Path.Combine(project, core), Path.Combine(staging, core), false);
                total += new FileInfo(Path.Combine(staging, core)).Length;
                files[core] = null;
            }
            for (int i = 0; i < ResourceDirs.Length; i++)
            {
                string srcDir = Path.Combine(project, ResourceDirs[i]);
                if (!Directory.Exists(srcDir)) continue;
                var found = new List<string>();
                var links = new List<string>();
                if (IsReparse(srcDir)) links.Add(srcDir);
                else Walk(srcDir, found, links);
                foreach (string link in links) Error(r, "reparse_point", Rel(project, link), null, "Links and mount points are not allowed.");
                foreach (string f in found)
                {
                    string rel = Rel(project, f), name = Path.GetFileName(f);
                    if (IsTemp(name) || !name.EndsWith(ResourceExtensions[i], StringComparison.OrdinalIgnoreCase))
                    {
                        r.Warnings.Add(new StudioDiagnostic { Code = "file_excluded", Severity = StudioDiagnostic.Warning, File = rel, Message = "Not a " + ResourceExtensions[i] + " resource; excluded from the release." });
                        continue;
                    }
                    if (!GbtPackLoader.TryResolveFile(staging, rel, out string target, out string err)) { Error(r, "path_invalid", rel, null, "Invalid resource path: " + err); continue; }
                    long length = new FileInfo(f).Length;
                    if (length > GbtPackLoader.MaxResourceBytes) { Error(r, "file_too_large", rel, null, rel + " exceeds " + GbtPackLoader.MaxResourceBytes + " bytes."); continue; }
                    if ((total += length) > GbtPackLoader.MaxTotalBytes) { Error(r, "pack_too_large", null, null, "Pack exceeds " + GbtPackLoader.MaxTotalBytes + " bytes."); return false; }
                    if (files.Count >= GbtPackLoader.MaxFiles) { Error(r, "too_many_files", null, null, "Pack exceeds " + GbtPackLoader.MaxFiles + " files."); return false; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Copy(f, target, false);
                    files[rel] = null;
                }
            }
            if (r.Errors.Count > before) return false;
            foreach (string rel in new List<string>(files.Keys))
                files[rel] = GbtPackLoader.ComputeSha256(Path.Combine(staging, rel.Replace('/', Path.DirectorySeparatorChar)));
            PackJsonWriter.WriteFile(Path.Combine(staging, GbtPackLoader.ManifestFileName), PackJsonWriter.Manifest(m, disciplines, files));
            return true;
        }

        private static List<string> ReadDisciplineNames(string path, StudioResult r)
        {
            if (!GbtJson.TryParsePackBytes(File.ReadAllBytes(path), out IDictionary<string, object> o, out string err))
            {
                Error(r, "json_invalid", "disciplines.json", null, "disciplines.json is not valid JSON: " + err);
                return null;
            }
            var names = new List<string>();
            if (o.TryGetValue("items", out object items) && items is List<object> list)
                foreach (object item in list)
                    if (item is IDictionary<string, object> d && d.TryGetValue("name", out object n) && n is string s) names.Add(s);
            return names;
        }

        // ------------------------------------------------------------------ release verification

        /// <summary>Loader, undeclared files, resource kinds, isolated cache sync + TryLoadCurrent, then resource reads from the snapshot.</summary>
        private static void VerifyRelease(string dir, StudioResult r)
        {
            if (!GbtPackLoader.TryLoad(dir, GbtStandardPack.CurrentPluginVersion, out GbtStandardPack pack, out string err))
            {
                Error(r, "pack_invalid", null, null, "Pack failed to load: " + err);
                return;
            }
            GbtPackManifest mf = pack.Manifest;
            r.PackId = mf.Id;
            r.Version = mf.Version.ToString(3);
            r.FileCount = mf.Files.Count + 1;

            var declared = new HashSet<string>(StringComparer.Ordinal) { GbtPackLoader.ManifestFileName };
            foreach (GbtPackFile f in mf.Files)
            {
                declared.Add(f.Path);
                if (Array.IndexOf(GbtPackLoader.CoreFiles, f.Path) < 0 && !GbtPackResources.Fits(f.Path, GbtResourceKind.Frame) &&
                    !GbtPackResources.Fits(f.Path, GbtResourceKind.Symbol) && !GbtPackResources.Fits(f.Path, GbtResourceKind.Thumbnail))
                    Error(r, "resource_kind_invalid", f.Path, null, "Resource must be frames/*.dwg, symbols/*.dwg or thumbnails/*.png.");
            }
            var found = new List<string>();
            var links = new List<string>();
            Walk(dir, found, links);
            foreach (string link in links) Error(r, "reparse_point", Rel(dir, link), null, "Links and mount points are not allowed.");
            foreach (string f in found)
                if (!declared.Contains(Rel(dir, f))) Error(r, "file_undeclared", Rel(dir, f), null, "File is not declared in manifest.json.");

            string cacheRoot = Path.Combine(Path.GetTempPath(), "gbtools-studio-cache-" + Guid.NewGuid().ToString("N"));
            try
            {
                var cache = new GbtPackCache(cacheRoot, GbtStandardPack.CurrentPluginVersion);
                GbtPackSyncResult sync = cache.SyncAsync(dir, mf.Id, SyncTimeout, CancellationToken.None).GetAwaiter().GetResult();
                if (!sync.Succeeded)
                    Error(r, "cache_sync_failed", null, null, "Isolated cache sync failed (" + sync.Status + "): " + sync.Error);
                else if (!cache.TryLoadCurrent(mf.Id, out GbtStandardPack cached, out _, out bool fellBack, out err) || fellBack || string.IsNullOrEmpty(cached.SnapshotRoot))
                    Error(r, "cache_load_failed", null, null, "Cached snapshot could not be loaded: " + (err ?? "no verified snapshot root."));
                else VerifyResources(cached, r);
            }
            finally { TryDelete(cacheRoot); }
        }

        private static void VerifyResources(GbtStandardPack pack, StudioResult r)
        {
            foreach (GbtPackResourceRef x in pack.Frames) VerifyResource(pack, x, GbtResourceKind.Frame, r);
            foreach (GbtPackResourceRef x in pack.Symbols) VerifyResource(pack, x, GbtResourceKind.Symbol, r);
            foreach (GbtPackResourceRef t in pack.Thumbnails)
                if (!GbtPackResources.TryReadThumbnailByPath(pack, t.RelativePath, out _, out string err))
                    Error(r, "thumbnail_invalid", t.RelativePath, null, err);
        }

        private static void VerifyResource(GbtStandardPack pack, GbtPackResourceRef x, GbtResourceKind kind, StudioResult r)
        {
            if (!GbtPackResources.TryResolveResource(pack, x, kind, out string full, out string err))
            {
                Error(r, "resource_invalid", x.RelativePath, null, err);
                return;
            }
            if (!HasDwgHeader(full)) Error(r, "dwg_invalid", x.RelativePath, null, "Not a DWG file (missing 'AC' version header).");
            if (x.ThumbnailPath != null && !GbtPackResources.TryReadThumbnail(pack, x, out _, out err))
                Error(r, "thumbnail_invalid", x.ThumbnailPath, null, err);
        }

        private static bool HasDwgHeader(string path)
        {
            var head = new byte[6];
            int n;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) n = fs.Read(head, 0, head.Length);
            return n == head.Length && head[0] == (byte)'A' && head[1] == (byte)'C';
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>Full output path; refuses a missing/root path, an existing file, or an existing (non-empty unless allowed) directory.</summary>
        private static string CheckTarget(string path, bool allowEmptyDirectory, StudioResult r)
        {
            if (string.IsNullOrWhiteSpace(path)) { Error(r, "output_missing", null, null, "An output directory is required."); return null; }
            string full = Path.GetFullPath(path).TrimEnd('\\', '/');
            if (Path.GetFileName(full).Length == 0 || Path.GetDirectoryName(full) == null)
                Error(r, "output_invalid", null, null, "Output directory must not be a drive root: " + path);
            else if (File.Exists(full) || (Directory.Exists(full) && (!allowEmptyDirectory || Directory.GetFileSystemEntries(full).Length > 0)))
                Error(r, "output_exists", null, null, "Output already exists and will not be overwritten: " + full);
            return full;
        }

        /// <summary>Unique temp directory next to <paramref name="target"/> (same volume, so Directory.Move is atomic).</summary>
        internal static string Sibling(string target)
        {
            string parent = Path.GetDirectoryName(target);
            Directory.CreateDirectory(parent);
            return Path.Combine(parent, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N").Substring(0, 12) + ".tmp");
        }

        internal static bool Overlaps(string a, string b)
        {
            string x = Path.GetFullPath(a).TrimEnd('\\', '/') + "\\", y = Path.GetFullPath(b).TrimEnd('\\', '/') + "\\";
            return x.StartsWith(y, StringComparison.OrdinalIgnoreCase) || y.StartsWith(x, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Recursive, ordinal-sorted listing that never descends into (and reports) reparse points.</summary>
        internal static void Walk(string dir, List<string> files, List<string> links)
        {
            string[] dirs = Directory.GetDirectories(dir), entries = Directory.GetFiles(dir);
            Array.Sort(dirs, StringComparer.Ordinal);
            Array.Sort(entries, StringComparer.Ordinal);
            foreach (string f in entries) (IsReparse(f) ? links : files).Add(f);
            foreach (string d in dirs)
                if (IsReparse(d)) links.Add(d);
                else Walk(d, files, links);
        }

        internal static bool IsReparse(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

        private static bool IsTemp(string name) => name.StartsWith("~$", StringComparison.Ordinal) || name.StartsWith(".", StringComparison.Ordinal) ||
            name.EndsWith("~", StringComparison.Ordinal) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

        private static string Rel(string root, string full) => full.Substring(root.TrimEnd('\\', '/').Length + 1).Replace('\\', '/');

        private static StudioResult Error(StudioResult r, string code, string file, string field, string message)
        {
            r.Errors.Add(StudioDiagnostic.NewError(code, file, field, message));
            return r;
        }

        private static StudioResult Done(StudioResult r)
        {
            r.Ok = r.Errors.Count == 0;
            return r;
        }

        internal static void TryDelete(string dir)
        {
            if (dir == null) return;
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { }
        }
    }
}
