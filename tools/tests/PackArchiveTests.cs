using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GbtTemplates;
using Xunit;

namespace GBToolsPackStudio.Tests
{
    /// <summary>V15-S3c: STUDIO-02 (directory ↔ .gbtpack byte identity), STUDIO-07 (hostile archives fail closed), CLI archive paths.</summary>
    public sealed class PackArchiveTests : IDisposable
    {
        private const string Id = "example-institute";
        private static readonly byte[] PngMagic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        private readonly string _root;

        public PackArchiveTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "gbt-studio-archive-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        // ------------------------------------------------------------------ helpers

        private string P(params string[] parts) => Path.Combine(new[] { _root }.Concat(parts).ToArray());

        private static void WriteBytes(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, bytes);
        }

        private static byte[] FakeDwg() => Encoding.ASCII.GetBytes("AC1032").Concat(new byte[64]).ToArray();

        private static string Describe(StudioResult r) => string.Join("; ", r.Errors.Select(e => e.Code + " " + e.File + " " + e.Message));

        private static List<string> Codes(StudioResult r) => r.Errors.Select(e => e.Code).ToList();

        private static List<string> RelativeFiles(string dir) =>
            Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                .Select(f => f.Substring(dir.Length + 1).Replace('\\', '/'))
                .OrderBy(f => f, StringComparer.Ordinal).ToList();

        /// <summary>New project with V2 frame/symbol/thumbnail resources.</summary>
        private string NewProject()
        {
            string dir = P("proj");
            StudioResult r = StudioService.NewProject(new NewProjectRequest { Id = Id, Name = "示例设计院", OutputDirectory = dir });
            Assert.True(r.Ok, Describe(r));
            WriteBytes(Path.Combine(dir, "frames", "A1.dwg"), FakeDwg());
            WriteBytes(Path.Combine(dir, "symbols", "s1.dwg"), FakeDwg());
            WriteBytes(Path.Combine(dir, "thumbnails", "A1.png"), PngMagic.Concat(new byte[] { 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 }).ToArray());
            WriteBytes(Path.Combine(dir, "titleblocks.json"), new UTF8Encoding(false).GetBytes(
                "{\"mappingVersion\":2,\"metadata\":{},\"customFields\":[],\"items\":[{\"id\":\"A1\",\"discipline\":\"建筑\"," +
                "\"framePath\":\"frames/A1.dwg\",\"thumbnailPath\":\"thumbnails/A1.png\",\"priority\":10}]," +
                "\"symbols\":[{\"id\":\"s1\",\"name\":\"索引符号\",\"symbolPath\":\"symbols/s1.dwg\"}]}\n"));
            return dir;
        }

        private static StudioResult Build(string project, string output, string archive) =>
            StudioService.BuildPack(new PackBuildRequest { ProjectRoot = project, OutputDirectory = output, ArchivePath = archive });

        private string NewRelease()
        {
            StudioResult r = Build(NewProject(), P("release"), null);
            Assert.True(r.Ok, Describe(r));
            return P("release");
        }

        /// <summary>manifest.json first, then every release file in ordinal order — the layout TryCreateArchive writes.</summary>
        private static List<KeyValuePair<string, byte[]>> Entries(string release) =>
            new[] { "manifest.json" }.Concat(RelativeFiles(release).Where(f => f != "manifest.json"))
                .Select(f => new KeyValuePair<string, byte[]>(f, File.ReadAllBytes(Path.Combine(release, f.Replace('/', '\\'))))).ToList();

        private static void WriteZip(string path, IEnumerable<KeyValuePair<string, byte[]>> entries, string symlinkEntry = null)
        {
            using (var fs = new FileStream(path, FileMode.CreateNew))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                foreach (KeyValuePair<string, byte[]> e in entries)
                {
                    ZipArchiveEntry entry = zip.CreateEntry(e.Key, CompressionLevel.Optimal);
                    if (e.Key == symlinkEntry) entry.ExternalAttributes = unchecked((int)0xA1FF0000);
                    using (Stream s = entry.Open()) s.Write(e.Value, 0, e.Value.Length);
                }
        }

        private static KeyValuePair<string, byte[]> E(string name, byte[] data) => new KeyValuePair<string, byte[]>(name, data);

        private void AssertRejected(string archive)
        {
            string target = P("target");
            Assert.False(GbtPackArchive.TryExtractAndLoad(archive, target, GbtStandardPack.CurrentPluginVersion, out GbtStandardPack pack, out GbtPackManifest manifest, out string error));
            Assert.Null(pack);
            Assert.Null(manifest);
            Assert.False(string.IsNullOrEmpty(error));
            Assert.False(Directory.Exists(target), "target must be removed: " + error);
            Assert.False(File.Exists(P("escape.txt")));
            Assert.False(File.Exists(P("evil.dwg")));
        }

        // ------------------------------------------------------------------ STUDIO-02 round trip

        [Fact]
        public async Task DualBuild_ArchiveRoundTrip_ByteIdentical_AndSyncsThroughCache()
        {
            string project = NewProject();
            string release = P("out", "release"), archive = P("dist", "pack.gbtpack");
            StudioResult r = Build(project, release, archive);
            Assert.True(r.Ok, Describe(r));
            Assert.Equal(release, r.OutputDirectory);
            Assert.Equal(archive, r.ArchivePath);
            Assert.Equal(9, r.FileCount);
            Assert.Equal(new[] { "pack.gbtpack" }, Directory.GetFileSystemEntries(P("dist")).Select(Path.GetFileName).ToArray());
            Assert.Equal(new[] { "release" }, Directory.GetFileSystemEntries(P("out")).Select(Path.GetFileName).ToArray());

            List<string> files = RelativeFiles(release);
            using (var zip = new ZipArchive(File.OpenRead(archive), ZipArchiveMode.Read))
                Assert.Equal(new[] { "manifest.json" }.Concat(files.Where(f => f != "manifest.json")), zip.Entries.Select(e => e.FullName));

            string extracted = P("extracted");
            Assert.True(GbtPackArchive.TryExtractAndLoad(archive, extracted, GbtStandardPack.CurrentPluginVersion, out GbtStandardPack pack, out GbtPackManifest manifest, out string err), err);
            Assert.Equal(Id, manifest.Id);
            Assert.Equal(Id, pack.Manifest.Id);
            Assert.Equal(files, RelativeFiles(extracted));
            foreach (string f in files)
                Assert.Equal(GbtPackLoader.ComputeSha256(Path.Combine(release, f)), GbtPackLoader.ComputeSha256(Path.Combine(extracted, f)));

            var cache = new GbtPackCache(P("cache"), GbtStandardPack.CurrentPluginVersion);
            GbtPackSyncResult sync = await cache.SyncAsync(extracted, Id, TimeSpan.FromMinutes(1), CancellationToken.None);
            Assert.True(sync.Succeeded, sync.Status + " " + sync.Error);
            Assert.True(cache.TryLoadCurrent(Id, out GbtStandardPack cached, out _, out bool fellBack, out err), err);
            Assert.False(fellBack);
            Assert.True(GbtPackResources.TryReadThumbnailByPath(cached, "thumbnails/A1.png", out _, out err), err);
        }

        [Fact]
        public void ArchiveOnlyBuild_ValidatesAndInspects()
        {
            string project = NewProject();
            string archive = P("dist", "pack.gbtpack");
            StudioResult r = Build(project, null, archive);
            Assert.True(r.Ok, Describe(r));
            Assert.Null(r.OutputDirectory);
            Assert.Equal(archive, r.ArchivePath);
            Assert.Equal(new[] { "pack.gbtpack" }, Directory.GetFileSystemEntries(P("dist")).Select(Path.GetFileName).ToArray());

            StudioResult v = StudioService.Validate(archive);
            Assert.True(v.Ok, Describe(v));
            Assert.Equal("archive", v.Data["kind"]);
            Assert.Equal(Id, v.PackId);

            var o = new StringWriter();
            Assert.Equal(CommandLine.ExitOk, CommandLine.Run(new[] { "--validate", archive }, o, new StringWriter()));
            Assert.Equal(CommandLine.ExitOk, CommandLine.Run(new[] { "--build-pack", project, "--archive", P("cli.gbtpack") }, o, new StringWriter()));
            Assert.True(File.Exists(P("cli.gbtpack")));

            Assert.True(GbtPackSource.TryInspect(archive, GbtStandardPack.CurrentPluginVersion, out GbtPackSourceInspection info, out string err), err);
            Assert.Equal(GbtPackSourceKind.Archive, info.Kind);
            Assert.Equal(9, info.FileCount);
            Assert.Empty(info.UndeclaredFiles);
            Assert.Equal(archive, info.NormalizedPath);
        }

        [Fact]
        public void DirectorySource_UndeclaredFilesReported_AndNeverPublished()
        {
            string release = NewRelease();
            WriteBytes(Path.Combine(release, "frames", "extra.dwg"), FakeDwg());
            Assert.True(GbtPackSource.TryInspect(release, GbtStandardPack.CurrentPluginVersion, out GbtPackSourceInspection info, out string err), err);
            Assert.Equal(GbtPackSourceKind.Directory, info.Kind);
            Assert.Equal(new[] { "frames/extra.dwg" }, info.UndeclaredFiles);

            Assert.False(GbtPackArchive.TryCreateArchive(release, P("x.gbtpack"), GbtStandardPack.CurrentPluginVersion, out err));
            Assert.False(File.Exists(P("x.gbtpack")));

            Assert.True(GbtPackSource.TryMaterializeToDirectory(release, P("copy"), GbtStandardPack.CurrentPluginVersion, out GbtStandardPack pack, out _, out err), err);
            Assert.Equal(Id, pack.Manifest.Id);
            Assert.DoesNotContain("frames/extra.dwg", RelativeFiles(P("copy")));
            Assert.Equal(RelativeFiles(release).Where(f => f != "frames/extra.dwg"), RelativeFiles(P("copy")));
        }

        // ------------------------------------------------------------------ STUDIO-07 hostile archives

        [Theory]
        [InlineData("../escape.txt")]
        [InlineData("frames/../../evil.dwg")]
        [InlineData("frames\\a.dwg")]
        [InlineData("/etc/passwd")]
        [InlineData("C:/a.dwg")]
        [InlineData("CON.json")]
        [InlineData("frames/a.dwg ")]
        [InlineData("frames/")]
        public void IllegalEntryName_Rejected(string name)
        {
            string release = NewRelease();
            WriteZip(P("bad.gbtpack"), Entries(release).Concat(new[] { E(name, FakeDwg()) }));
            AssertRejected(P("bad.gbtpack"));
            Assert.False(StudioService.Validate(P("bad.gbtpack")).Ok);
        }

        [Fact]
        public void CaseDuplicateEntries_Rejected()
        {
            string release = NewRelease();
            List<KeyValuePair<string, byte[]>> entries = Entries(release);
            WriteZip(P("dup.gbtpack"), entries.Concat(new[] { E("LAYERS.JSON", entries.First(e => e.Key == "layers.json").Value) }));
            AssertRejected(P("dup.gbtpack"));
            WriteZip(P("dupmanifest.gbtpack"), entries.Concat(new[] { E("Manifest.json", entries[0].Value) }));
            AssertRejected(P("dupmanifest.gbtpack"));
            WriteZip(P("collide.gbtpack"), entries.Concat(new[] { E("frames/A1.dwg/x.dwg", FakeDwg()) }));
            AssertRejected(P("collide.gbtpack"));
        }

        [Fact]
        public void UndeclaredMissingTamperedSymlink_Rejected()
        {
            string release = NewRelease();
            List<KeyValuePair<string, byte[]>> entries = Entries(release);
            WriteZip(P("extra.gbtpack"), entries.Concat(new[] { E("frames/extra.dwg", FakeDwg()) }));
            AssertRejected(P("extra.gbtpack"));

            WriteZip(P("missing.gbtpack"), entries.Where(e => e.Key != "frames/A1.dwg"));
            AssertRejected(P("missing.gbtpack"));

            WriteZip(P("tampered.gbtpack"), entries.Select(e => e.Key == "layers.json" ? E(e.Key, e.Value.Concat(new byte[] { 0x20 }).ToArray()) : e));
            AssertRejected(P("tampered.gbtpack"));

            WriteZip(P("link.gbtpack"), entries, "symbols/s1.dwg");
            AssertRejected(P("link.gbtpack"));

            WriteZip(P("nomanifest.gbtpack"), entries.Skip(1));
            AssertRejected(P("nomanifest.gbtpack"));
        }

        [Fact]
        public void ZipBomb_RejectedBeforeAndWhileExpanding()
        {
            string release = NewRelease();
            byte[] spaces = Enumerable.Repeat((byte)' ', 5 * 1024 * 1024).ToArray();
            WriteZip(P("bomb.gbtpack"), Entries(release).Select(e => e.Key == "checks.json" ? E(e.Key, spaces) : e));
            Assert.True(new FileInfo(P("bomb.gbtpack")).Length < 1024 * 1024);
            AssertRejected(P("bomb.gbtpack"));
        }

        [Fact]
        public void CorruptOrTruncatedArchive_Rejected()
        {
            WriteBytes(P("text.gbtpack"), Encoding.ASCII.GetBytes("this is not a zip archive"));
            AssertRejected(P("text.gbtpack"));
            Assert.Contains("archive_invalid", Codes(StudioService.Validate(P("text.gbtpack"))));

            Assert.True(Build(NewProject(), null, P("good.gbtpack")).Ok);
            byte[] good = File.ReadAllBytes(P("good.gbtpack"));
            WriteBytes(P("half.gbtpack"), good.Take(good.Length / 2).ToArray());
            AssertRejected(P("half.gbtpack"));
        }

        [Fact]
        public void NonEmptyTarget_Refused_AndKept()
        {
            Assert.True(Build(NewProject(), null, P("good.gbtpack")).Ok);
            WriteBytes(P("target", "keep.txt"), new byte[] { 1, 2, 3 });
            Assert.False(GbtPackArchive.TryExtractAndLoad(P("good.gbtpack"), P("target"), GbtStandardPack.CurrentPluginVersion, out _, out _, out string err));
            Assert.False(string.IsNullOrEmpty(err));
            Assert.Equal(new[] { "keep.txt" }, RelativeFiles(P("target")));
        }

        [Fact]
        public void ExistingArchiveDestination_RefusedAndUnchanged()
        {
            string project = NewProject();
            byte[] original = Encoding.ASCII.GetBytes("previous archive bytes");
            WriteBytes(P("pack.gbtpack"), original);

            Assert.Contains("archive_exists", Codes(Build(project, null, P("pack.gbtpack"))));
            Assert.Equal(original, File.ReadAllBytes(P("pack.gbtpack")));

            Assert.True(Build(project, P("release"), null).Ok);
            Assert.False(GbtPackArchive.TryCreateArchive(P("release"), P("pack.gbtpack"), GbtStandardPack.CurrentPluginVersion, out string err));
            Assert.False(string.IsNullOrEmpty(err));
            Assert.Equal(original, File.ReadAllBytes(P("pack.gbtpack")));
            Assert.False(GbtPackArchive.TryCreateArchive(P("release"), P("release", "inside.gbtpack"), GbtStandardPack.CurrentPluginVersion, out _));
            Assert.False(File.Exists(P("release", "inside.gbtpack")));
        }

        [Fact]
        public void DualBuild_Failure_PublishesNeither()
        {
            string project = NewProject();
            byte[] original = Encoding.ASCII.GetBytes("previous archive bytes");
            WriteBytes(P("dist", "pack.gbtpack"), original);

            StudioResult r = Build(project, P("out", "release"), P("dist", "pack.gbtpack"));
            Assert.False(r.Ok);
            Assert.Contains("archive_exists", Codes(r));
            Assert.False(Directory.Exists(P("out", "release")));
            Assert.Equal(original, File.ReadAllBytes(P("dist", "pack.gbtpack")));
            Assert.Equal(new[] { "pack.gbtpack" }, Directory.GetFileSystemEntries(P("dist")).Select(Path.GetFileName).ToArray());

            Assert.Contains("archive_overlaps", Codes(Build(project, P("out2"), P("out2", "pack.gbtpack"))));
            Assert.Contains("archive_overlaps", Codes(Build(project, null, Path.Combine(project, "pack.gbtpack"))));
            Assert.Contains("archive_invalid", Codes(Build(project, P("out3"), P("pack.zip"))));
            Assert.False(Directory.Exists(P("out2")));
            Assert.False(Directory.Exists(P("out3")));
            Assert.False(File.Exists(Path.Combine(project, "pack.gbtpack")));
        }

        [Fact]
        public void MinPluginVersionMismatch_RejectedByInspect()
        {
            string project = NewProject();
            Assert.True(Build(project, P("release"), P("pack.gbtpack")).Ok);
            var old = new Version(1, 4, 0);
            Assert.False(GbtPackSource.TryInspect(P("pack.gbtpack"), old, out GbtPackSourceInspection info, out string err));
            Assert.Null(info);
            Assert.False(string.IsNullOrEmpty(err));
            Assert.False(GbtPackSource.TryInspect(P("release"), old, out _, out _));
            Assert.False(GbtPackSource.TryMaterializeToDirectory(P("pack.gbtpack"), P("target"), old, out _, out _, out _));
            Assert.False(Directory.Exists(P("target")));
        }
    }
}
