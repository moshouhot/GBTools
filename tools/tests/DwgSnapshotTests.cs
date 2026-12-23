using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GbtTemplates;
using Xunit;

namespace GBToolsPackStudio.Tests
{
    /// <summary>V15-S3g: DWG snapshot inspection and non-destructive import (GBTEXPORTPACK → new pack project → release).</summary>
    public sealed class DwgSnapshotTests : IDisposable
    {
        private const string Id = "example-institute";
        private const string BlockName = "院图框-A1";
        private const string TtfStyle = "院汉字", ShxStyle = "院工程字", DimAligned = "院标注", DimPlain = "ISO-25";

        private readonly string _root;

        public DwgSnapshotTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "gbt-studio-dwg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        // ------------------------------------------------------------------ helpers

        private string P(params string[] parts) => Path.Combine(new[] { _root }.Concat(parts).ToArray());

        private static string Describe(StudioResult r) => string.Join("; ", r.Errors.Select(e => e.Code + " " + e.File + " " + e.Message));

        private static List<string> Codes(StudioResult r) => r.Errors.Select(e => e.Code).ToList();

        private static List<string> WarningCodes(StudioResult r) => r.Warnings.Select(e => e.Code).ToList();

        private static IDictionary<string, object> Map(object o) => Assert.IsAssignableFrom<IDictionary<string, object>>(o);

        private static List<object> Items(object o) => Assert.IsType<List<object>>(o);

        private static double Num(object o) => Convert.ToDouble(o, CultureInfo.InvariantCulture);

        private static List<string> Names(object list) => Items(list).Select(i => (string)Map(i)["name"]).ToList();

        private static IDictionary<string, object> Named(object list, string name) =>
            Map(Assert.Single(Items(list), i => (string)Map(i)["name"] == name));

        private static IDictionary<string, object> ParseJson(string json)
        {
            Assert.True(GbtJson.TryParsePackObject(json, out IDictionary<string, object> o, out string err), err);
            return o;
        }

        /// <summary>The result data exactly as a CLI consumer sees it.</summary>
        private static IDictionary<string, object> Data(StudioResult r) => Map(ParseJson(StudioJson.Serialize(r.ToJson()))["data"]);

        private static IDictionary<string, object> ReadJson(params string[] path)
        {
            Assert.True(GbtJson.TryParsePackBytes(File.ReadAllBytes(Path.Combine(path)), out IDictionary<string, object> o, out string err), err);
            return o;
        }

        private static void WriteBytes(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, bytes);
        }

        /// <summary>Relative path + SHA-256 of every file, to prove a tree did not change.</summary>
        private static List<string> Fingerprint(string dir) =>
            Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                .Select(f => f.Substring(dir.Length + 1).Replace('\\', '/') + " " + GbtPackLoader.ComputeSha256(f))
                .OrderBy(f => f, StringComparer.Ordinal).ToList();

        private List<string> RootEntries() => Directory.GetFileSystemEntries(_root).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();

        /// <summary>New project with V2 title blocks and real frame / symbol / thumbnail files.</summary>
        private string NewProject()
        {
            string dir = P("base");
            StudioResult r = StudioService.NewProject(new NewProjectRequest { Id = Id, Name = "示例设计院", OutputDirectory = dir });
            Assert.True(r.Ok, Describe(r));
            byte[] dwg = Encoding.ASCII.GetBytes("AC1032").Concat(new byte[64]).ToArray();
            WriteBytes(Path.Combine(dir, "frames", "A1.dwg"), dwg);
            WriteBytes(Path.Combine(dir, "symbols", "s1.dwg"), dwg);
            WriteBytes(Path.Combine(dir, "thumbnails", "A1.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 });
            WriteBytes(Path.Combine(dir, "titleblocks.json"), new UTF8Encoding(false).GetBytes(
                "{\"mappingVersion\":2,\"metadata\":{},\"customFields\":[],\"items\":[{\"id\":\"A1\",\"discipline\":\"建筑\"," +
                "\"framePath\":\"frames/A1.dwg\",\"thumbnailPath\":\"thumbnails/A1.png\",\"priority\":10}]," +
                "\"symbols\":[{\"id\":\"s1\",\"name\":\"索引符号\",\"symbolPath\":\"symbols/s1.dwg\"}]}\n"));
            return dir;
        }

        private static double TextFactor(string project, string discipline) =>
            Num(Named(ReadJson(project, "disciplines.json")["items"], discipline)["textFactor"]);

        private static GbtDwgLayerRecord Layer(string name, int? aci = 3, string linetype = "Continuous", int weight = 25, bool dependent = false)
        {
            var l = new GbtDwgLayerRecord
            {
                Name = name, ColorMethod = aci.HasValue ? "ByAci" : "ByColor", Aci = aci, Linetype = linetype,
                LineWeightHundredthsMm = weight, IsPlottable = true, IsDependent = dependent,
            };
            l.Classify();
            return l;
        }

        private static GbtDwgTextStyleRecord Text(string name, string file, string big = "", bool shape = false, bool dependent = false) =>
            new GbtDwgTextStyleRecord { Name = name, FileName = file, BigFontFileName = big, TextSize = 0, XScale = 0.7, ObliquingAngle = 0, IsShapeFile = shape, IsDependent = dependent };

        /// <summary>Ratios to DIMTXT 2.5: arrow 1.2, dimexe 0.8, dimexo 0.6, dimgap 0.4, tick 0.6.</summary>
        private static GbtDwgDimStyleRecord Dim(string name, bool horizontal = true) => new GbtDwgDimStyleRecord
        {
            Name = name, Dimscale = 100, Dimtxt = 2.5, Dimasz = 3, Dimexe = 2, Dimexo = 1.5, Dimgap = 1, Dimtsz = 1.5, Dimdec = 1,
            Dimtih = horizontal, Dimtoh = horizontal, TextStyleName = TtfStyle, IsDependent = false,
        };

        private static GbtDwgBlockRecord Block(string name, params string[] tagsAndPrompts)
        {
            var b = new GbtDwgBlockRecord { Name = name };
            for (int i = 0; i < tagsAndPrompts.Length; i += 2)
                b.Attributes.Add(new GbtDwgAttrDefRecord { Tag = tagsAndPrompts[i], Prompt = tagsAndPrompts[i + 1], DefaultValue = "", Order = i / 2 });
            b.DuplicateTags.AddRange(b.Attributes.GroupBy(a => a.Tag, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key));
            return b;
        }

        /// <summary>Two usable text styles, two usable dimension styles, every kind of skipped layer, one title block and one plain block.</summary>
        private static GbtDwgPackSnapshot Realistic()
        {
            var s = new GbtDwgPackSnapshot { DrawingName = "院标准.dwg" };
            s.Layers.AddRange(new[]
            {
                Layer("0", 7), Layer("Defpoints", 7), Layer("GBT-图框"), Layer("院-墙体", 1, "Continuous", 50), Layer("院-轴线", 2, "center", 13),
                Layer("院-真彩", null), Layer("院-隐藏线", 4, "HIDDEN"), Layer("院-随层线宽", 5, "Continuous", -1), Layer("XREF|墙", dependent: true), Layer("坏*名"),
            });
            s.TextStyles.AddRange(new[]
            {
                Text(TtfStyle, "C:\\Windows\\Fonts\\simfang.ttf"), Text(ShxStyle, "gbenor", "gbcbig.shx"), Text("无字体", ""),
                Text("形文件", "ltypeshp.shx", shape: true), Text("XREF|字", "txt.shx", dependent: true),
            });
            s.DimStyles.AddRange(new[] { Dim(DimAligned, false), Dim(DimPlain) });
            s.Blocks.Add(Block(BlockName, "TH", "图号", "TM", "图名", "工程名称", "", "BL", "比例", "RQ", "日期", "RQ", "日期", "XYZ", "杂项"));
            s.Blocks.Add(Block("图例", "XYZ", "杂项"));
            return s;
        }

        private string WriteSnapshot(GbtDwgPackSnapshot snapshot, string name = "snapshot")
        {
            Assert.True(GbtDwgPackSnapshot.TryWrite(P(name), snapshot, out string err), err);
            return P(name);
        }

        private static StudioResult Import(string snapshot, string project, string output, string text = null, string dim = null, string discipline = null) =>
            StudioService.ImportDwg(new DwgImportRequest
            {
                SnapshotRoot = snapshot, ProjectRoot = project, OutputProjectDir = output, TextStyleName = text, DimStyleName = dim, TargetDiscipline = discipline,
            });

        private static int Cli(out IDictionary<string, object> json, params string[] args)
        {
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                int exit = CommandLine.Run(args, stdout, stderr);
                json = ParseJson(stdout.ToString().Trim());
                return exit;
            }
        }

        // ------------------------------------------------------------------ inspect

        [Fact]
        public void Inspect_ReportsUsableAndSkippedLayers()
        {
            string snapshot = WriteSnapshot(Realistic());
            List<string> before = Fingerprint(snapshot);
            StudioResult r = StudioService.InspectDwg(snapshot);
            Assert.True(r.Ok, Describe(r));
            IDictionary<string, object> data = Data(r);

            Assert.Equal("院标准.dwg", data["drawingName"]);
            Assert.Equal(new[] { "院-墙体", "院-轴线" }, Names(data["layers"]));
            Assert.Equal("CENTER", Named(data["layers"], "院-轴线")["linetype"]);
            Assert.Equal(new[]
            {
                "0=layer_system", "Defpoints=layer_system", "GBT-图框=layer_reserved", "院-真彩=layer_unsupported", "院-隐藏线=layer_unsupported",
                "院-随层线宽=layer_unsupported", "XREF|墙=layer_dependent", "坏*名=layer_name_invalid",
            }, Items(data["skippedLayers"]).Select(i => Map(i)["name"] + "=" + Map(i)["code"]));
            Assert.All(Items(data["skippedLayers"]), i => Assert.False(string.IsNullOrEmpty((string)Map(i)["reason"])));
            Assert.Equal(8, r.Warnings.Count(w => w.Code.StartsWith("layer_", StringComparison.Ordinal)));
            Assert.Equal(before, Fingerprint(snapshot));
        }

        [Fact]
        public void Inspect_AllReservedPluginLayersAreSkipped()
        {
            var s = new GbtDwgPackSnapshot { DrawingName = "a.dwg" };
            string[] reserved = { "GBT-图框", "GBT-辅助", "GBT-标题栏", "GBT-符号" };
            s.Layers.AddRange(reserved.Select(n => Layer(n)));
            IDictionary<string, object> data = Data(StudioService.InspectDwg(WriteSnapshot(s)));
            Assert.Empty(Items(data["layers"]));
            Assert.Equal(reserved, Names(data["skippedLayers"]));
            Assert.All(Items(data["skippedLayers"]), i => Assert.Equal("layer_reserved", Map(i)["code"]));
        }

        [Fact]
        public void Inspect_ReportsTextAndDimStyleCandidates()
        {
            IDictionary<string, object> data = Data(StudioService.InspectDwg(WriteSnapshot(Realistic())));

            Assert.Equal(new[] { TtfStyle, ShxStyle, "无字体" }, Names(data["textStyleCandidates"]));
            IDictionary<string, object> ttf = Named(data["textStyleCandidates"], TtfStyle);
            Assert.True((bool)ttf["eligible"]);
            Assert.Equal("TTF", ttf["fontMode"]);
            Assert.Equal("simfang.ttf", ttf["ttfFontFile"]);
            IDictionary<string, object> shx = Named(data["textStyleCandidates"], ShxStyle);
            Assert.Equal("SHX", shx["fontMode"]);
            Assert.Equal("gbenor.shx", shx["shxFontFile"]);
            Assert.Equal("gbcbig.shx", shx["bigFontFile"]);
            IDictionary<string, object> none = Named(data["textStyleCandidates"], "无字体");
            Assert.False((bool)none["eligible"]);
            Assert.False(string.IsNullOrEmpty((string)none["skipReason"]));

            Assert.Equal(new[] { DimAligned, DimPlain }, Names(data["dimStyleCandidates"]));
            IDictionary<string, object> dim = Named(data["dimStyleCandidates"], DimAligned);
            Assert.True((bool)dim["dimDirectionPreserved"]);
            Assert.False((bool)Named(data["dimStyleCandidates"], DimPlain)["dimDirectionPreserved"]);
            Assert.Equal(2.5, Num(Map(dim["raw"])["dimtxt"]), 9);
            Assert.False((bool)Map(dim["raw"])["dimtih"]);
            IDictionary<string, object> ratios = Map(dim["ratios"]);
            Assert.Equal(2.5 / 2.8, Num(ratios["textHeightScale"]), 9);
            Assert.Equal(1.2, Num(ratios["arrowScale"]), 9);
            Assert.Equal(0.8, Num(ratios["dimexeScale"]), 9);
            Assert.Equal(0.6, Num(ratios["dimexoScale"]), 9);
            Assert.Equal(0.4, Num(ratios["dimgapScale"]), 9);
            Assert.Equal(0.6, Num(ratios["tickScale"]), 9);
            Assert.Equal(1L, ratios["decimals"]);
        }

        [Fact]
        public void Inspect_RecommendsBlockMapping_AndReportsDuplicateAndUnmappedTags()
        {
            StudioResult r = StudioService.InspectDwg(WriteSnapshot(Realistic()));
            IDictionary<string, object> block = Named(Data(r)["blockCandidates"], BlockName);
            Assert.Equal(7L, block["attributeCount"]);
            Dictionary<string, string> map = Items(block["recommendedMapping"]).Select(Map).ToDictionary(b => (string)b["field"], b => (string)b["tag"]);
            Assert.Equal("TH", map["DrawingNo"]);
            Assert.Equal("TM", map["DrawingTitle"]);
            Assert.Equal("工程名称", map["ProjectName"]);
            Assert.Equal("BL", map["Scale"]);
            Assert.Equal(new object[] { "RQ" }, Items(block["duplicateTags"]));
            Assert.Contains("XYZ", Items(block["unmappedTags"]));
            Assert.DoesNotContain("TH", Items(block["unmappedTags"]));
            Assert.Contains("block_duplicate_tags", WarningCodes(r));
            Assert.Empty(Items(Named(Data(r)["blockCandidates"], "图例")["recommendedMapping"]));
        }

        [Fact]
        public void Inspect_And_Import_FailClosedOnMissingOrCorruptSnapshot()
        {
            string project = NewProject(), snapshot = WriteSnapshot(Realistic());
            Assert.Equal(new[] { "snapshot_missing" }, Codes(StudioService.InspectDwg(" ")));
            Assert.Equal(new[] { "snapshot_not_found" }, Codes(StudioService.InspectDwg(P("nowhere"))));

            File.WriteAllText(Path.Combine(snapshot, GbtDwgPackSnapshot.SnapshotFileName), "{\"snapshotVersion\":1,");
            Assert.Equal(new[] { "snapshot_invalid" }, Codes(StudioService.InspectDwg(snapshot)));
            Assert.Equal(new[] { "snapshot_invalid" }, Codes(Import(snapshot, project, P("out"), TtfStyle, DimPlain)));
            Assert.Equal(new[] { "base", "snapshot" }, RootEntries());
        }

        // ------------------------------------------------------------------ import: no guessing

        [Fact]
        public void Import_SeveralTextStyles_FailsWithCandidates_AndCreatesNothing()
        {
            string project = NewProject(), snapshot = WriteSnapshot(Realistic());
            StudioResult r = Import(snapshot, project, P("out"), dim: DimPlain);
            Assert.False(r.Ok);
            Assert.Equal(new[] { "text_style_ambiguous" }, Codes(r));
            Assert.Equal(new[] { TtfStyle, ShxStyle, "无字体" }, Names(Data(r)["textStyleCandidates"]));
            Assert.Equal(new[] { "base", "snapshot" }, RootEntries()); // no output, no staging folder
        }

        [Fact]
        public void Import_SeveralDimStyles_FailsWithCandidates_AndCreatesNothing()
        {
            string project = NewProject(), snapshot = WriteSnapshot(Realistic());
            StudioResult r = Import(snapshot, project, P("out"), TtfStyle);
            Assert.False(r.Ok);
            Assert.Equal(new[] { "dim_style_ambiguous" }, Codes(r));
            Assert.Equal(new[] { DimAligned, DimPlain }, Names(Data(r)["dimStyleCandidates"]));
            Assert.Equal(new[] { "base", "snapshot" }, RootEntries());

            // Both choices missing: one run reports both.
            Assert.Equal(new[] { "text_style_ambiguous", "dim_style_ambiguous" }, Codes(Import(snapshot, project, P("out"))));
        }

        [Fact]
        public void Import_UnknownOrIneligibleStyleName_IsRejected()
        {
            GbtDwgPackSnapshot s = Realistic();
            GbtDwgDimStyleRecord zero = Dim("零字高");
            zero.Dimtxt = 0;
            s.DimStyles.Add(zero);
            string project = NewProject(), snapshot = WriteSnapshot(s);
            Assert.Equal(new[] { "text_style_not_found", "dim_style_not_found" }, Codes(Import(snapshot, project, P("out"), "不存在", "不存在")));
            Assert.Equal(new[] { "text_style_ineligible", "dim_style_ineligible" }, Codes(Import(snapshot, project, P("out"), "无字体", "零字高")));
            Assert.Equal(new[] { "text_style_ineligible" }, Codes(Import(snapshot, project, P("out"), "形文件", DimPlain)));
            Assert.Equal(new[] { "base", "snapshot" }, RootEntries());
        }

        [Fact]
        public void Import_SingleCandidates_ArePickedAutomatically()
        {
            GbtDwgPackSnapshot s = Realistic();
            s.TextStyles.RemoveAll(t => t.Name == TtfStyle);
            s.DimStyles.RemoveAll(d => d.Name == DimAligned);
            StudioResult r = Import(WriteSnapshot(s), NewProject(), P("out"));
            Assert.True(r.Ok, Describe(r));
            Assert.DoesNotContain("dim_direction_preserved", WarningCodes(r));
            IDictionary<string, object> text = Map(ReadJson(P("out"), "styles.json")["text"]);
            Assert.Equal("SHX", text["fontMode"]);
            Assert.Equal("gbenor.shx", text["shxFontFile"]);
            Assert.Equal("gbcbig.shx", text["bigFontFile"]);
        }

        [Fact]
        public void Import_NothingUsable_KeepsBaseLayersAndStyles_WithWarnings()
        {
            var s = new GbtDwgPackSnapshot { DrawingName = "空.dwg" };
            s.Layers.Add(Layer("0", 7));
            s.TextStyles.Add(Text("形文件", "ltypeshp.shx", shape: true));
            string project = NewProject();
            StudioResult r = Import(WriteSnapshot(s), project, P("out"));
            Assert.True(r.Ok, Describe(r));
            foreach (string code in new[] { "layers_kept", "text_style_kept", "dim_style_kept" }) Assert.Contains(code, WarningCodes(r));
            foreach (string file in new[] { "layers.json", "styles.json" })
                Assert.Equal(StudioJson.Serialize(ReadJson(project, file)), StudioJson.Serialize(ReadJson(P("out"), file)));
            Assert.Equal(File.ReadAllBytes(Path.Combine(project, "titleblocks.json")), File.ReadAllBytes(P("out", "titleblocks.json")));
        }

        // ------------------------------------------------------------------ import: explicit selection → release

        [Fact]
        public async Task Import_ExplicitStyles_BuildsReleaseAndArchive_LoadsAndSyncs()
        {
            string project = NewProject(), snapshot = WriteSnapshot(Realistic()), output = P("out");
            List<string> baseBefore = Fingerprint(project), snapshotBefore = Fingerprint(snapshot);
            StudioResult r = Import(snapshot, project, output, TtfStyle.ToUpperInvariant(), DimAligned);
            Assert.True(r.Ok, Describe(r));
            Assert.Equal(output, r.OutputDirectory);
            Assert.Equal(Id, r.PackId);
            Assert.Contains("dim_direction_preserved", WarningCodes(r));
            Assert.Equal(baseBefore, Fingerprint(project));
            Assert.Equal(snapshotBefore, Fingerprint(snapshot));
            Assert.Equal(new[] { "base", "out", "snapshot" }, RootEntries());
            Assert.False(File.GetAttributes(output).HasFlag(FileAttributes.Hidden), "output must not stay hidden");

            // Existing resources and V2 entries are preserved; the new rule references no resource.
            foreach (string f in new[] { "project.json", "disciplines.json", "checks.json", "frames/A1.dwg", "symbols/s1.dwg", "thumbnails/A1.png" })
                Assert.Equal(File.ReadAllBytes(Path.Combine(project, f)), File.ReadAllBytes(Path.Combine(output, f)));
            IDictionary<string, object> oldTb = ReadJson(project, "titleblocks.json"), newTb = ReadJson(output, "titleblocks.json");
            Assert.Equal(StudioJson.Serialize(oldTb["symbols"]), StudioJson.Serialize(newTb["symbols"]));
            List<object> items = Items(newTb["items"]);
            Assert.Equal(2, items.Count);
            Assert.Equal(StudioJson.Serialize(Items(oldTb["items"])[0]), StudioJson.Serialize(items[0]));
            string ruleId = DwgSnapshotImporter.RuleId(BlockName);
            Assert.Equal(new[] { "id", "mapping", "match" }, Map(items[1]).Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(ruleId, Map(items[1])["id"]);

            // Traceability files stay in the project.
            Assert.Equal(File.ReadAllBytes(Path.Combine(snapshot, "standard-dwg.json")), File.ReadAllBytes(Path.Combine(output, "source", "standard-dwg.json")));
            IDictionary<string, object> report = ReadJson(output, "source", "import-report.json");
            Assert.Equal(1L, report["reportVersion"]);
            Assert.Equal(Id, report["basePackId"]);
            Assert.Equal(GbtPackLoader.ComputeSha256(Path.Combine(snapshot, "standard-dwg.json")), report["snapshotSha256"]);
            Assert.Contains(Items(report["warnings"]), w => (string)Map(w)["code"] == "dim_direction_preserved");
            Assert.False((bool)Map(ReadJson(output, "styles.json")["dimension"])["alignDimTextWithDimensionLine"]);

            string release = P("dist", "release"), archive = P("dist", "pack.gbtpack");
            StudioResult built = StudioService.BuildPack(new PackBuildRequest { ProjectRoot = output, OutputDirectory = release, ArchivePath = archive });
            Assert.True(built.Ok, Describe(built));
            Assert.False(Directory.Exists(Path.Combine(release, "source")), "source/ must not be published");
            StudioResult checkedArchive = StudioService.Validate(archive);
            Assert.True(checkedArchive.Ok, Describe(checkedArchive));

            Assert.True(GbtPackLoader.TryLoad(release, GbtStandardPack.CurrentPluginVersion, out GbtStandardPack pack, out string err), err);
            Assert.Equal(new[] { "院-墙体", "院-轴线" }, pack.GetCommonLayers().Select(l => l.Name));
            Assert.Equal("TTF", pack.TextStyle.FontMode);
            Assert.Equal("simfang.ttf", pack.TextStyle.TtfFontFile);
            GbtPackDimStyleSpec d = pack.DimStyle;
            Assert.Equal(2.5 / (2.8 * TextFactor(project, "建筑")), d.TextHeightScale.GetValueOrDefault(), 9);
            Assert.Equal(1.2, d.ArrowScale.GetValueOrDefault(), 9);
            Assert.Equal(0.8, d.DimexeScale.GetValueOrDefault(), 9);
            Assert.Equal(0.6, d.DimexoScale.GetValueOrDefault(), 9);
            Assert.Equal(0.4, d.DimgapScale.GetValueOrDefault(), 9);
            Assert.Equal(0.6, d.TickScale.GetValueOrDefault(), 9);
            Assert.Equal(1, d.Decimals.GetValueOrDefault(-1));
            Assert.False(d.AlignDimTextWithDimensionLine);

            // The plugin's own formula gives back the drawing's sizes on the reference paper (null = default discipline).
            DimPreset preset = pack.GetDimPreset(null, GbtCatalog.Papers.First(p => p.Name == DwgSnapshotImporter.ReferencePaper), 100);
            Assert.Equal(2.5, preset.TextHeight, 9);
            Assert.Equal(3.0, preset.ArrowSize, 9);
            Assert.Equal(2.0, preset.ExtendBeyond, 9);
            Assert.Equal(1.5, preset.OffsetFromOrigin, 9);
            Assert.Equal(1.0, preset.TextGap, 9);

            GbtMappingRule rule = Assert.Single(pack.MappingRules, x => x.Id == ruleId);
            Assert.True(string.IsNullOrEmpty(rule.FramePath));
            Assert.True(string.IsNullOrEmpty(rule.ThumbnailPath));
            Assert.Equal(new[] { BlockName }, rule.Match.ExactNames);
            Assert.Equal(new[] { "TH" }, rule.TagCandidates["DrawingNo"]);
            Assert.Equal(new[] { "工程名称" }, rule.TagCandidates["ProjectName"]);
            Assert.False(rule.TagCandidates.ContainsKey("Date"), "a duplicate tag must not be mapped");

            var cache = new GbtPackCache(P("cache"), GbtStandardPack.CurrentPluginVersion);
            GbtPackSyncResult sync = await cache.SyncAsync(release, Id, TimeSpan.FromMinutes(1), CancellationToken.None);
            Assert.True(sync.Succeeded, sync.Status + " " + sync.Error);
            Assert.True(cache.TryLoadCurrent(Id, out GbtStandardPack cached, out _, out bool fellBack, out err), err);
            Assert.False(fellBack);
            Assert.Contains(cached.MappingRules, x => x.Id == ruleId);
        }

        [Fact]
        public void Import_OutOfRangeDimValues_AreOmittedWithWarnings()
        {
            GbtDwgPackSnapshot s = Realistic();
            GbtDwgDimStyleRecord odd = Dim("异常标注");
            odd.Dimasz = 0;
            odd.Dimexe = 30; // ratio 12
            odd.Dimgap = -1;
            odd.Dimtsz = 0; // arrowheads: nothing to import, not a problem
            odd.Dimdec = 8;
            s.DimStyles.Add(odd);
            StudioResult r = Import(WriteSnapshot(s), NewProject(), P("out"), TtfStyle, "异常标注");
            Assert.True(r.Ok, Describe(r));
            Assert.Equal(new[] { "arrowScale", "decimals", "dimexeScale", "dimgapScale" },
                r.Warnings.Where(w => w.Code == "dim_value_omitted").Select(w => w.Field).OrderBy(f => f, StringComparer.Ordinal));
            Assert.Equal(new[] { "alignDimTextWithDimensionLine", "dimexoScale", "textHeightScale" },
                Map(ReadJson(P("out"), "styles.json")["dimension"]).Keys.OrderBy(k => k, StringComparer.Ordinal));
        }

        // ------------------------------------------------------------------ import: layers and title blocks

        [Fact]
        public void Import_ToCommon_DropsCollidingGroupLayer_KeepsTheRest()
        {
            string project = NewProject();
            IDictionary<string, object> group = Map(Items(ReadJson(project, "layers.json")["groups"]).First(g => Items(Map(g)["layers"]).Count > 0));
            List<string> before = Names(group["layers"]);
            GbtDwgPackSnapshot s = Realistic();
            s.Layers.Add(Layer(before[0]));
            StudioResult r = Import(WriteSnapshot(s), project, P("out"), TtfStyle, DimPlain);
            Assert.True(r.Ok, Describe(r));
            Assert.Contains("group_layer_skipped", WarningCodes(r));
            IDictionary<string, object> layers = ReadJson(P("out"), "layers.json");
            Assert.Equal(new[] { "院-墙体", "院-轴线", before[0] }, Names(layers["common"]));
            object after = Assert.Single(Items(layers["groups"]), g => (string)Map(g)["discipline"] == (string)group["discipline"]);
            Assert.Equal(before.Skip(1), Names(Map(after)["layers"]));
        }

        [Fact]
        public void Import_ToDiscipline_AddsToItsGroup_AndKeepsCommon()
        {
            string project = NewProject();
            object common = ReadJson(project, "layers.json")["common"];
            GbtDwgPackSnapshot s = Realistic();
            s.Layers.Add(Layer(Names(common)[0]));
            string snapshot = WriteSnapshot(s);
            Assert.Equal(new[] { "discipline_unknown" }, Codes(Import(snapshot, project, P("out"), TtfStyle, DimPlain, "不存在")));
            Assert.False(Directory.Exists(P("out")));

            StudioResult r = Import(snapshot, project, P("out"), TtfStyle, DimPlain, "建筑");
            Assert.True(r.Ok, Describe(r));
            Assert.Contains("layer_in_common", WarningCodes(r));
            Assert.Equal(2L, Data(r)["importedLayers"]);
            IDictionary<string, object> layers = ReadJson(P("out"), "layers.json");
            Assert.Equal(StudioJson.Serialize(common), StudioJson.Serialize(layers["common"]));
            object group = Assert.Single(Items(layers["groups"]), g => (string)Map(g)["discipline"] == "建筑");
            List<string> names = Names(Map(group)["layers"]);
            Assert.Contains("院-墙体", names);
            Assert.Contains("院-轴线", names);
        }

        [Fact]
        public void Import_Twice_DoesNotAddASecondRuleForTheSameBlock()
        {
            string snapshot = WriteSnapshot(Realistic());
            StudioResult first = Import(snapshot, NewProject(), P("out"), TtfStyle, DimPlain);
            Assert.True(first.Ok, Describe(first));
            StudioResult second = Import(snapshot, P("out"), P("out2"), TtfStyle, DimPlain);
            Assert.True(second.Ok, Describe(second));
            Assert.Contains("titleblock_exists", WarningCodes(second));
            Assert.Equal(File.ReadAllBytes(P("out", "titleblocks.json")), File.ReadAllBytes(P("out2", "titleblocks.json")));
        }

        // ------------------------------------------------------------------ non-destructive

        [Fact]
        public void Import_ExistingOrOverlappingOutput_IsRefused_InputsUnchanged()
        {
            string project = NewProject(), snapshot = WriteSnapshot(Realistic());
            List<string> before = Fingerprint(_root);
            Directory.CreateDirectory(P("existing"));
            Assert.Equal(new[] { "output_exists" }, Codes(Import(snapshot, project, P("existing"), TtfStyle, DimPlain)));
            Assert.Equal(new[] { "output_exists" }, Codes(Import(snapshot, project, project, TtfStyle, DimPlain)));
            Assert.Equal(new[] { "output_overlaps_project" }, Codes(Import(snapshot, project, Path.Combine(project, "new"), TtfStyle, DimPlain)));
            Assert.Equal(new[] { "output_overlaps_snapshot" }, Codes(Import(snapshot, project, Path.Combine(snapshot, "new"), TtfStyle, DimPlain)));
            Assert.Equal(new[] { "output_missing" }, Codes(Import(snapshot, project, null, TtfStyle, DimPlain)));
            Assert.Equal(new[] { "project_not_found" }, Codes(Import(snapshot, P("nowhere"), P("out"), TtfStyle, DimPlain)));
            Assert.Empty(Directory.GetFileSystemEntries(P("existing")));
            Assert.Equal(before, Fingerprint(_root));
            Assert.Equal(new[] { "base", "existing", "snapshot" }, RootEntries());
        }

        // ------------------------------------------------------------------ CLI

        [Fact]
        public void Cli_InspectAndImport_ExitCodesAndJson()
        {
            string project = NewProject(), snapshot = WriteSnapshot(Realistic());
            Assert.Equal(CommandLine.ExitOk, Cli(out IDictionary<string, object> json, "--inspect-dwg", snapshot));
            Assert.True((bool)json["ok"]);
            Assert.Equal("inspect-dwg", json["command"]);
            Assert.Equal(2, Items(Map(json["data"])["layers"]).Count);
            Assert.Equal(CommandLine.ExitError, Cli(out json, "--inspect-dwg", P("nowhere")));
            Assert.False((bool)json["ok"]);

            Assert.Equal(CommandLine.ExitError, Cli(out json, "--import-dwg", snapshot, "--project", project, "--out", P("out")));
            Assert.Equal(new[] { "text_style_ambiguous", "dim_style_ambiguous" }, Items(json["errors"]).Select(e => (string)Map(e)["code"]));
            Assert.False(Directory.Exists(P("out")));

            Assert.Equal(CommandLine.ExitOk, Cli(out json, "--import-dwg", snapshot, "--project", project, "--out", P("out"),
                "--text-style", ShxStyle, "--dim-style", DimAligned, "--discipline", "建筑"));
            Assert.True((bool)json["ok"]);
            Assert.Equal("import-dwg", json["command"]);
            Assert.Equal("建筑", Map(json["data"])["targetDiscipline"]);
            Assert.True(File.Exists(P("out", "source", "import-report.json")));
        }
    }
}
