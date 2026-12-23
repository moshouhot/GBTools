using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GbtTemplates;
using Xunit;

namespace GBToolsPackStudio.Tests
{
    /// <summary>V15-S3b: STUDIO-01/03/04/05/06/08 — new project, standard pack compiler, release validation, CLI.</summary>
    public sealed class PackCompilerTests : IDisposable
    {
        private const string Id = "example-institute";
        private const string Name = "示例设计院";
        private static readonly byte[] PngMagic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        private readonly string _root;

        public PackCompilerTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "gbt-studio-compiler-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        // ------------------------------------------------------------------ helpers

        private string P(params string[] parts) => Path.Combine(new[] { _root }.Concat(parts).ToArray());

        private static void WriteUtf8(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(text));
        }

        private static void WriteBytes(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, bytes);
        }

        private static byte[] FakeDwg() => Encoding.ASCII.GetBytes("AC1032").Concat(new byte[64]).ToArray();

        private static byte[] FakePng() => PngMagic.Concat(new byte[] { 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 }).ToArray();

        private static string Describe(StudioResult r) => string.Join("; ", r.Errors.Select(e => e.Code + " " + e.File + " " + e.Message));

        private static List<string> Codes(StudioResult r) => r.Errors.Select(e => e.Code).ToList();

        private string NewProject(string dirName = "proj")
        {
            string dir = P(dirName);
            StudioResult r = StudioService.NewProject(new NewProjectRequest { Id = Id, Name = Name, OutputDirectory = dir });
            Assert.True(r.Ok, Describe(r));
            return dir;
        }

        private static StudioResult Build(string project, string output) =>
            StudioService.BuildPack(new PackBuildRequest { ProjectRoot = project, OutputDirectory = output });

        private static List<string> RelativeFiles(string dir) =>
            Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                .Select(f => f.Substring(dir.Length + 1).Replace('\\', '/'))
                .OrderBy(f => f, StringComparer.Ordinal).ToList();

        private static IDictionary<string, object> ReadJson(string path)
        {
            Assert.True(GbtJson.TryParsePackBytes(File.ReadAllBytes(path), out IDictionary<string, object> o, out string err), err);
            return o;
        }

        private static void WriteV2WithResources(string project, byte[] png)
        {
            WriteBytes(Path.Combine(project, "frames", "A1.dwg"), FakeDwg());
            WriteBytes(Path.Combine(project, "symbols", "s1.dwg"), FakeDwg());
            WriteBytes(Path.Combine(project, "thumbnails", "A1.png"), png);
            WriteUtf8(Path.Combine(project, "titleblocks.json"),
                "{\"mappingVersion\":2,\"metadata\":{},\"customFields\":[],\"items\":[{\"id\":\"A1\",\"discipline\":\"建筑\"," +
                "\"framePath\":\"frames/A1.dwg\",\"thumbnailPath\":\"thumbnails/A1.png\",\"priority\":10}]," +
                "\"symbols\":[{\"id\":\"s1\",\"name\":\"索引符号\",\"symbolPath\":\"symbols/s1.dwg\"}]}\n");
        }

        // ------------------------------------------------------------------ STUDIO-01 new project → build → load

        [Fact]
        public void NewProject_SeedsBuiltinCatalogAndDefaults()
        {
            string dir = P("proj");
            StudioResult r = StudioService.NewProject(new NewProjectRequest { Id = Id, Name = Name, OutputDirectory = dir });
            Assert.True(r.Ok, Describe(r));
            Assert.Equal(Id, r.PackId);
            Assert.Equal("1.0.0", r.Version);
            Assert.Equal(6, r.FileCount);
            Assert.Equal(new[] { "checks.json", "disciplines.json", "layers.json", "project.json", "styles.json", "titleblocks.json" }, RelativeFiles(dir));
            foreach (string d in new[] { "frames", "symbols", "thumbnails" }) Assert.True(Directory.Exists(Path.Combine(dir, d)), d);

            Assert.True(PackProjectMetadata.TryLoadMetadata(dir, out PackProjectMetadata m, out List<StudioDiagnostic> errors), string.Join(";", errors.Select(e => e.Code)));
            Assert.Equal("1.5.0", m.MinPluginVersion);
            Assert.Equal("建筑", m.DefaultDiscipline);

            var items = (List<object>)ReadJson(Path.Combine(dir, "disciplines.json"))["items"];
            Assert.Equal(GbtStandardPack.CreateBuiltin().GetDisciplines().Length, items.Count);
            var first = (IDictionary<string, object>)items[0];
            Assert.True(first.ContainsKey("papers") && first.ContainsKey("framePapers") && first.ContainsKey("recommendedScales"));
            Assert.Equal(2L, ReadJson(Path.Combine(dir, "titleblocks.json"))["mappingVersion"]);

            byte[] raw = File.ReadAllBytes(Path.Combine(dir, "layers.json"));
            Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF, "UTF-8 BOM");
            Assert.DoesNotContain(Directory.GetFileSystemEntries(_root), e => Path.GetFileName(e) != "proj");
        }

        [Fact]
        public async Task NewProject_Build_LoadsAndSyncsThroughIsolatedCache()
        {
            string project = NewProject();
            string release = P("out", "release");
            StudioResult r = Build(project, release);
            Assert.True(r.Ok, Describe(r));
            Assert.Equal(release, r.OutputDirectory);
            Assert.Equal(Id, r.PackId);
            Assert.Equal(6, r.FileCount);
            Assert.Equal(new[] { "checks.json", "disciplines.json", "layers.json", "manifest.json", "styles.json", "titleblocks.json" }, RelativeFiles(release));
            Assert.Equal(new[] { "release" }, Directory.GetFileSystemEntries(P("out")).Select(e => Path.GetFileName(e)).ToArray());

            IDictionary<string, object> manifest = ReadJson(Path.Combine(release, "manifest.json"));
            string text = File.ReadAllText(Path.Combine(release, "manifest.json"), Encoding.UTF8);
            int[] keyOrder = new[] { "schemaVersion", "id", "name", "version", "minPluginVersion", "defaultDiscipline", "disciplines", "files" }
                .Select(k => text.IndexOf("\"" + k + "\"", StringComparison.Ordinal)).ToArray();
            Assert.DoesNotContain(-1, keyOrder);
            Assert.Equal(keyOrder.OrderBy(i => i), keyOrder);
            Assert.Equal(1L, manifest["schemaVersion"]);
            var files = ((List<object>)manifest["files"]).Cast<IDictionary<string, object>>().ToList();
            List<string> paths = files.Select(f => (string)f["path"]).ToList();
            Assert.Equal(paths.OrderBy(p => p, StringComparer.Ordinal), paths);
            Assert.DoesNotContain("manifest.json", paths);
            foreach (IDictionary<string, object> f in files)
                Assert.Equal(GbtPackLoader.ComputeSha256(Path.Combine(release, (string)f["path"])), f["sha256"]);

            Assert.True(GbtPackLoader.TryLoad(release, GbtStandardPack.CurrentPluginVersion, out GbtStandardPack pack, out string err), err);
            Assert.Equal(Id, pack.Manifest.Id);
            Assert.Equal("建筑", pack.Manifest.DefaultDiscipline);

            var cache = new GbtPackCache(P("cache"), GbtStandardPack.CurrentPluginVersion);
            GbtPackSyncResult sync = await cache.SyncAsync(release, Id, TimeSpan.FromMinutes(1), CancellationToken.None);
            Assert.True(sync.Succeeded, sync.Status + " " + sync.Error);
            Assert.True(cache.TryLoadCurrent(Id, out GbtStandardPack cached, out _, out bool fellBack, out err), err);
            Assert.False(fellBack);
            Assert.False(string.IsNullOrEmpty(cached.SnapshotRoot));
            Assert.True(Directory.Exists(cached.SnapshotRoot));
        }

        // ------------------------------------------------------------------ STUDIO-03 resources

        [Fact]
        public async Task V2Resources_BuildValidateAndReadFromSnapshot()
        {
            string project = NewProject();
            WriteV2WithResources(project, FakePng());
            StudioResult pv = StudioService.Validate(project);
            Assert.True(pv.Ok, Describe(pv));
            Assert.Equal("project", pv.Data["kind"]);

            string release = P("release");
            StudioResult r = Build(project, release);
            Assert.True(r.Ok, Describe(r));
            Assert.Equal(9, r.FileCount);
            Assert.Contains("frames/A1.dwg", RelativeFiles(release));
            Assert.Contains("symbols/s1.dwg", RelativeFiles(release));
            Assert.Contains("thumbnails/A1.png", RelativeFiles(release));

            StudioResult v = StudioService.Validate(release);
            Assert.True(v.Ok, Describe(v));
            Assert.Equal("release", v.Data["kind"]);

            var cache = new GbtPackCache(P("cache"), GbtStandardPack.CurrentPluginVersion);
            Assert.True((await cache.SyncAsync(release, Id, TimeSpan.FromMinutes(1), CancellationToken.None)).Succeeded);
            Assert.True(cache.TryLoadCurrent(Id, out GbtStandardPack pack, out _, out _, out string err), err);
            Assert.True(GbtPackResources.TryReadThumbnailByPath(pack, "thumbnails/A1.png", out byte[] png, out err), err);
            Assert.Equal(FakePng(), png);
        }

        [Fact]
        public void CorruptPng_FailsClosed_PublishesNothing()
        {
            string project = NewProject();
            WriteV2WithResources(project, Encoding.ASCII.GetBytes("not a png at all"));
            Directory.CreateDirectory(P("out"));
            StudioResult r = Build(project, P("out", "release"));
            Assert.False(r.Ok);
            Assert.Contains(r.Errors, e => e.Code == "thumbnail_invalid" || e.Code == "pack_invalid" || e.Code == "cache_sync_failed");
            Assert.Empty(Directory.GetFileSystemEntries(P("out")));
            Assert.False(StudioService.Validate(project).Ok);
        }

        [Fact]
        public void MissingResource_FailsClosed_PublishesNothing()
        {
            string project = NewProject();
            WriteV2WithResources(project, FakePng());
            File.Delete(Path.Combine(project, "frames", "A1.dwg"));
            Directory.CreateDirectory(P("out"));
            StudioResult r = Build(project, P("out", "release"));
            Assert.False(r.Ok);
            Assert.Contains("pack_invalid", Codes(r));
            Assert.Empty(Directory.GetFileSystemEntries(P("out")));
        }

        [Fact]
        public void NonDwgFrame_FailsClosed()
        {
            string project = NewProject();
            WriteV2WithResources(project, FakePng());
            WriteBytes(Path.Combine(project, "frames", "A1.dwg"), Encoding.ASCII.GetBytes("plain text, not a drawing"));
            StudioResult r = Build(project, P("release"));
            Assert.Contains("dwg_invalid", Codes(r));
            Assert.False(Directory.Exists(P("release")));
        }

        // ------------------------------------------------------------------ STUDIO-04 V1 titleblocks preserved

        [Fact]
        public void V1TitleBlocks_CopiedVerbatimAndLoads()
        {
            string project = NewProject();
            string v1 = "{\"items\":[{\"id\":\"legacy-a1\",\"discipline\":\"建筑\",\"mapping\":{\"图名\":\"TITLE\",\"图号\":\"DWGNO\"}}]}\n";
            WriteUtf8(Path.Combine(project, "titleblocks.json"), v1);
            StudioResult r = Build(project, P("release"));
            Assert.True(r.Ok, Describe(r));
            Assert.Equal(File.ReadAllBytes(Path.Combine(project, "titleblocks.json")), File.ReadAllBytes(P("release", "titleblocks.json")));
            Assert.True(GbtPackLoader.TryLoad(P("release"), GbtStandardPack.CurrentPluginVersion, out _, out string err), err);
        }

        // ------------------------------------------------------------------ STUDIO-05 source-only files excluded

        [Fact]
        public void SourceFiles_ExcludedFromReleaseAndManifest()
        {
            string project = NewProject();
            WriteUtf8(Path.Combine(project, "source", "foo.json"), "{}");
            WriteBytes(Path.Combine(project, "draft.xlsx"), new byte[] { 0x50, 0x4B, 3, 4 });
            WriteUtf8(Path.Combine(project, "frames", "notes.txt"), "notes");
            WriteBytes(Path.Combine(project, "frames", "~$lock.dwg"), FakeDwg());
            StudioResult r = Build(project, P("release"));
            Assert.True(r.Ok, Describe(r));
            Assert.Equal(new[] { "checks.json", "disciplines.json", "layers.json", "manifest.json", "styles.json", "titleblocks.json" }, RelativeFiles(P("release")));
            Assert.Contains(r.Warnings, w => w.Code == "file_excluded" && w.File == "frames/notes.txt");
            string manifest = File.ReadAllText(P("release", "manifest.json"), Encoding.UTF8);
            Assert.DoesNotContain("project.json", manifest);
            Assert.DoesNotContain("source/", manifest);
            Assert.DoesNotContain("xlsx", manifest);
        }

        // ------------------------------------------------------------------ STUDIO-06 fail closed

        [Theory]
        [InlineData("builtin-gb", "1.0.0", "建筑", "pack_id_reserved")]
        [InlineData("Bad Id", "1.0.0", "建筑", "pack_id_invalid")]
        [InlineData("example-institute", "1.0", "建筑", "version_invalid")]
        [InlineData("example-institute", "1.0.0", "不存在的专业", "default_discipline_unknown")]
        public void NewProject_InvalidMetadata_FailsWithoutOutput(string id, string version, string discipline, string code)
        {
            StudioResult r = StudioService.NewProject(new NewProjectRequest { Id = id, Name = Name, OutputDirectory = P("new", "p"), Version = version, DefaultDiscipline = discipline });
            Assert.False(r.Ok);
            Assert.Contains(code, Codes(r));
            Assert.False(Directory.Exists(P("new")));
        }

        [Fact]
        public void NewProject_ExistingTargets()
        {
            WriteUtf8(P("full", "keep.txt"), "x");
            StudioResult r = StudioService.NewProject(new NewProjectRequest { Id = Id, Name = Name, OutputDirectory = P("full") });
            Assert.Contains("output_exists", Codes(r));
            Assert.Equal(new[] { "keep.txt" }, RelativeFiles(P("full")));

            WriteUtf8(P("file"), "x");
            Assert.Contains("output_exists", Codes(StudioService.NewProject(new NewProjectRequest { Id = Id, Name = Name, OutputDirectory = P("file") })));

            Directory.CreateDirectory(P("empty"));
            Assert.True(StudioService.NewProject(new NewProjectRequest { Id = Id, Name = Name, OutputDirectory = P("empty") }).Ok);
            Assert.True(File.Exists(P("empty", "project.json")));
        }

        [Fact]
        public void Build_BadProjectMetadata_FailsWithoutOutput()
        {
            string project = NewProject();
            string json = File.ReadAllText(Path.Combine(project, "project.json"), Encoding.UTF8).Replace("\"1.0.0\"", "\"1.0\"");
            WriteUtf8(Path.Combine(project, "project.json"), json);
            StudioResult r = Build(project, P("release"));
            Assert.Contains("version_invalid", Codes(r));
            Assert.False(Directory.Exists(P("release")));
            Assert.Contains("version_invalid", Codes(StudioService.Validate(project)));
        }

        [Fact]
        public void Build_UnknownDefaultDiscipline_FailsWithoutOutput()
        {
            string project = NewProject();
            string json = File.ReadAllText(Path.Combine(project, "project.json"), Encoding.UTF8).Replace("\"建筑\"", "\"未定义专业\"");
            WriteUtf8(Path.Combine(project, "project.json"), json);
            StudioResult r = Build(project, P("release"));
            Assert.Contains("default_discipline_unknown", Codes(r));
            Assert.False(Directory.Exists(P("release")));
        }

        [Fact]
        public void Build_MissingCoreFile_Fails()
        {
            string project = NewProject();
            File.Delete(Path.Combine(project, "checks.json"));
            StudioResult r = Build(project, P("release"));
            Assert.Contains(r.Errors, e => e.Code == "core_file_missing" && e.File == "checks.json");
            Assert.False(Directory.Exists(P("release")));
        }

        [Fact]
        public void Build_OverlappingDirectories_Rejected()
        {
            string project = NewProject();
            Assert.Contains("output_overlaps_project", Codes(Build(project, Path.Combine(project, "release"))));
            Assert.Contains("output_overlaps_project", Codes(Build(project, project.ToUpperInvariant() + "\\")));
            Assert.Contains("output_overlaps_project", Codes(Build(project, _root)));
            Assert.False(Directory.Exists(Path.Combine(project, "release")));
            Assert.True(PackCompiler.Overlaps(@"C:\A\b", @"c:\a\B\c"));
            Assert.False(PackCompiler.Overlaps(@"C:\A\b", @"C:\A\bc"));
        }

        [Fact]
        public void Build_ExistingOutput_NotOverwritten()
        {
            string project = NewProject();
            Directory.CreateDirectory(P("release"));
            Assert.Contains("output_exists", Codes(Build(project, P("release"))));
            Assert.Empty(Directory.GetFileSystemEntries(P("release")));

            Assert.True(Build(project, P("release2")).Ok);
            byte[] before = File.ReadAllBytes(P("release2", "manifest.json"));
            Assert.Contains("output_exists", Codes(Build(project, P("release2"))));
            Assert.Equal(before, File.ReadAllBytes(P("release2", "manifest.json")));
        }

        [Fact]
        public void Validate_TamperedOrExtendedRelease_Fails()
        {
            string project = NewProject();
            Assert.True(Build(project, P("release")).Ok);
            Assert.True(StudioService.Validate(P("release")).Ok);

            File.AppendAllText(P("release", "layers.json"), " ");
            StudioResult tampered = StudioService.Validate(P("release"));
            Assert.False(tampered.Ok);
            Assert.Contains("pack_invalid", Codes(tampered));

            Assert.True(Build(project, P("release2")).Ok);
            WriteUtf8(P("release2", "extra.txt"), "x");
            Assert.Contains(StudioService.Validate(P("release2")).Errors, e => e.Code == "file_undeclared" && e.File == "extra.txt");
        }

        [Fact]
        public void Validate_UnknownPaths_Fail()
        {
            Assert.Contains("path_not_found", Codes(StudioService.Validate(P("missing"))));
            Directory.CreateDirectory(P("plain"));
            Assert.Contains("not_a_pack", Codes(StudioService.Validate(P("plain"))));
            WriteUtf8(P("x.gbtpack"), "x");
            StudioResult corrupt = StudioService.Validate(P("x.gbtpack"));
            Assert.Contains("archive_invalid", Codes(corrupt));
            Assert.Equal("archive", corrupt.Data["kind"]);
        }

        // ------------------------------------------------------------------ STUDIO-08 CLI end to end

        private static int Cli(out IDictionary<string, object> json, params string[] args)
        {
            var o = new StringWriter();
            int code = CommandLine.Run(args, o, new StringWriter());
            Assert.True(GbtJson.TryParsePackObject(o.ToString().Trim(), out json, out string err), err);
            return code;
        }

        private static string FirstCode(IDictionary<string, object> json) =>
            (string)((IDictionary<string, object>)((List<object>)json["errors"])[0])["code"];

        [Fact]
        public void Cli_NewProjectValidateBuild_EndToEnd()
        {
            string project = P("proj"), release = P("release");
            Assert.Equal(CommandLine.ExitOk, Cli(out IDictionary<string, object> json, "--new-project", "--id", Id, "--name", Name, "--out", project));
            Assert.Equal(true, json["ok"]);
            Assert.Equal("new-project", json["command"]);
            Assert.Equal(Id, json["packId"]);

            Assert.Equal(CommandLine.ExitOk, Cli(out json, "--validate", project));
            Assert.Equal(true, json["ok"]);
            Assert.Equal("project", ((IDictionary<string, object>)json["data"])["kind"]);

            Assert.Equal(CommandLine.ExitOk, Cli(out json, "--build-pack", project, "--out", release));
            Assert.Equal(true, json["ok"]);
            Assert.Equal(release, json["outputDirectory"]);
            Assert.Equal(6L, json["fileCount"]);

            Assert.Equal(CommandLine.ExitOk, Cli(out json, "--validate", release));
            Assert.Equal("release", ((IDictionary<string, object>)json["data"])["kind"]);

            Assert.Equal(CommandLine.ExitError, Cli(out json, "--build-pack", project, "--out", release));
            Assert.Equal("output_exists", FirstCode(json));
        }

        [Fact]
        public void Cli_FailuresExitOne_NoPartialOutput()
        {
            Assert.Equal(CommandLine.ExitError, Cli(out IDictionary<string, object> json, "--new-project", "--id", "builtin-gb", "--name", Name, "--out", P("bad")));
            Assert.Equal(false, json["ok"]);
            Assert.Equal("pack_id_reserved", FirstCode(json));
            Assert.False(Directory.Exists(P("bad")));

            string project = NewProject();
            WriteUtf8(P("a.gbtpack"), "keep");
            Assert.Equal(CommandLine.ExitError, Cli(out json, "--build-pack", project, "--out", P("r"), "--archive", P("a.gbtpack")));
            Assert.Equal("archive_exists", FirstCode(json));
            Assert.False(Directory.Exists(P("r")));
            Assert.Equal("keep", File.ReadAllText(P("a.gbtpack")));
            Assert.Equal(CommandLine.ExitError, Cli(out json, "--build-pack", project, "--archive", P("a.zip")));
            Assert.Equal("archive_invalid", FirstCode(json));
            Assert.False(File.Exists(P("a.zip")));

            Assert.Equal(CommandLine.ExitError, Cli(out json, "--build-pack", project, "--out", Path.Combine(project, "out")));
            Assert.Equal("output_overlaps_project", FirstCode(json));

            Assert.Equal(CommandLine.ExitError, Cli(out json, "--validate", P("nowhere")));
            Assert.Equal("path_not_found", FirstCode(json));
        }
    }
}
