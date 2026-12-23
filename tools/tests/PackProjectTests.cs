using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using GbtTemplates;
using Xunit;

namespace GBToolsPackStudio.Tests
{
    public sealed class PackProjectTests : IDisposable
    {
        private readonly string _root;

        public PackProjectTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "gbt-studio-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private static PackProjectMetadata Valid() => new PackProjectMetadata
        {
            Id = "example-institute",
            Name = "示例设计院",
            Version = "1.0.0",
            MinPluginVersion = "1.5.0",
            DefaultDiscipline = "建筑",
        };

        private static byte[] Utf8(string s) => new UTF8Encoding(false).GetBytes(s);

        private static string Json(string id = "\"example-institute\"", string projectVersion = "1", string version = "\"1.0.0\"",
            string name = "\"示例设计院\"", string minPlugin = "\"1.5.0\"", string discipline = "\"建筑\"", string extra = "")
            => "{\"projectVersion\":" + projectVersion + ",\"id\":" + id + ",\"name\":" + name + ",\"version\":" + version +
               ",\"minPluginVersion\":" + minPlugin + ",\"defaultDiscipline\":" + discipline + extra + "}";

        private static List<string> Codes(List<StudioDiagnostic> errors) => errors.Select(e => e.Code).ToList();

        // ------------------------------------------------------------------ shared pack core

        [Fact]
        public void SharedCore_BuiltinPack_IsAccessible()
        {
            GbtStandardPack builtin = GbtStandardPack.CreateBuiltin();
            Assert.NotNull(builtin);
            Assert.True(builtin.IsBuiltin);
            Assert.Equal(GbtStandardPack.BuiltinId, builtin.Manifest.Id);
            Assert.Equal(new Version(1, 5, 0), GbtStandardPack.CurrentPluginVersion);
            Assert.NotEmpty(builtin.Manifest.Disciplines);
            Assert.Contains(builtin.Manifest.DefaultDiscipline, builtin.Manifest.Disciplines);
        }

        [Fact]
        public void SharedCore_PackIdRules_MatchLoader()
        {
            Assert.True(GbtPackLoader.IsValidPackId("example-institute"));
            Assert.False(GbtPackLoader.IsValidPackId("Example"));
            Assert.False(GbtPackLoader.IsValidPackId("a..b"));
        }

        [Fact]
        public void Metadata_BuiltinDefaultDiscipline_IsValid()
        {
            PackProjectMetadata m = Valid();
            m.DefaultDiscipline = GbtStandardPack.CreateBuiltin().Manifest.DefaultDiscipline;
            Assert.Empty(PackProjectMetadata.ValidateMetadata(m));
        }

        // ------------------------------------------------------------------ validation

        [Fact]
        public void Validate_ValidMetadata_HasNoErrors()
        {
            Assert.Empty(PackProjectMetadata.ValidateMetadata(Valid()));
        }

        [Fact]
        public void Validate_Null_Fails()
        {
            Assert.NotEmpty(PackProjectMetadata.ValidateMetadata(null));
        }

        [Fact]
        public void Validate_BuiltinId_IsReserved()
        {
            PackProjectMetadata m = Valid();
            m.Id = GbtStandardPack.BuiltinId;
            Assert.Contains("pack_id_reserved", Codes(PackProjectMetadata.ValidateMetadata(m)));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("Upper")]
        [InlineData("-leading")]
        [InlineData("a..b")]
        [InlineData("has space")]
        [InlineData("con")]
        [InlineData("中文")]
        public void Validate_InvalidId_Fails(string id)
        {
            PackProjectMetadata m = Valid();
            m.Id = id;
            List<StudioDiagnostic> errors = PackProjectMetadata.ValidateMetadata(m);
            Assert.Contains("pack_id_invalid", Codes(errors));
            Assert.All(errors, e => Assert.Equal(StudioDiagnostic.Error, e.Severity));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("1.0")]
        [InlineData("1.0.0.0")]
        [InlineData("01.0.0")]
        [InlineData("1.a.0")]
        [InlineData("-1.0.0")]
        [InlineData("1..0")]
        [InlineData(" 1.0.0")]
        public void Validate_BadVersion_Fails(string version)
        {
            PackProjectMetadata m = Valid();
            m.Version = version;
            Assert.Contains("version_invalid", Codes(PackProjectMetadata.ValidateMetadata(m)));
        }

        [Fact]
        public void Validate_BadMinPluginVersion_Fails()
        {
            PackProjectMetadata m = Valid();
            m.MinPluginVersion = "1.5";
            Assert.Contains("min_plugin_version_invalid", Codes(PackProjectMetadata.ValidateMetadata(m)));
        }

        [Fact]
        public void Validate_MinPluginVersionAboveCurrent_Fails()
        {
            PackProjectMetadata m = Valid();
            m.MinPluginVersion = "9.0.0";
            Assert.Contains("min_plugin_version_too_high", Codes(PackProjectMetadata.ValidateMetadata(m)));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void Validate_MissingName_Fails(string name)
        {
            PackProjectMetadata m = Valid();
            m.Name = name;
            Assert.Contains("name_invalid", Codes(PackProjectMetadata.ValidateMetadata(m)));
        }

        [Fact]
        public void Validate_NameTooLong_Fails()
        {
            PackProjectMetadata m = Valid();
            m.Name = new string('名', PackProjectMetadata.MaxNameLength + 1);
            Assert.Contains("name_invalid", Codes(PackProjectMetadata.ValidateMetadata(m)));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData(" 建筑")]
        [InlineData("建/筑")]
        public void Validate_BadDefaultDiscipline_Fails(string discipline)
        {
            PackProjectMetadata m = Valid();
            m.DefaultDiscipline = discipline;
            Assert.Contains("default_discipline_invalid", Codes(PackProjectMetadata.ValidateMetadata(m)));
        }

        [Fact]
        public void Validate_WrongProjectVersion_Fails()
        {
            PackProjectMetadata m = Valid();
            m.ProjectVersion = 2;
            Assert.Contains("project_version_unsupported", Codes(PackProjectMetadata.ValidateMetadata(m)));
        }

        // ------------------------------------------------------------------ parse (fail-closed)

        [Fact]
        public void Parse_ValidJson_Succeeds()
        {
            Assert.True(PackProjectMetadata.TryParseMetadata(Utf8(Json()), out PackProjectMetadata m, out List<StudioDiagnostic> errors));
            Assert.Empty(errors);
            Assert.Equal(1, m.ProjectVersion);
            Assert.Equal("example-institute", m.Id);
            Assert.Equal("示例设计院", m.Name);
            Assert.Equal("1.0.0", m.Version);
            Assert.Equal("1.5.0", m.MinPluginVersion);
            Assert.Equal("建筑", m.DefaultDiscipline);
        }

        [Fact]
        public void Parse_Utf8Bom_IsAccepted()
        {
            byte[] bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Utf8(Json())).ToArray();
            Assert.True(PackProjectMetadata.TryParseMetadata(bytes, out _, out _));
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("{")]
        [InlineData("[]")]
        [InlineData("{\"projectVersion\":1,}")]
        public void Parse_CorruptJson_FailsClosed(string text)
        {
            Assert.False(PackProjectMetadata.TryParseMetadata(Utf8(text), out PackProjectMetadata m, out List<StudioDiagnostic> errors));
            Assert.Null(m);
            Assert.Contains("project_json_invalid", Codes(errors));
        }

        [Fact]
        public void Parse_InvalidUtf8_FailsClosed()
        {
            Assert.False(PackProjectMetadata.TryParseMetadata(new byte[] { 0x7B, 0xFF, 0xFE, 0x7D }, out PackProjectMetadata m, out _));
            Assert.Null(m);
        }

        [Fact]
        public void Parse_NullBytes_FailsClosed()
        {
            Assert.False(PackProjectMetadata.TryParseMetadata(null, out PackProjectMetadata m, out List<StudioDiagnostic> errors));
            Assert.Null(m);
            Assert.NotEmpty(errors);
        }

        [Fact]
        public void Parse_DuplicateKey_FailsClosed()
        {
            string json = Json(extra: ",\"id\":\"other-id\"");
            Assert.False(PackProjectMetadata.TryParseMetadata(Utf8(json), out PackProjectMetadata m, out _));
            Assert.Null(m);
        }

        [Fact]
        public void Parse_UnknownField_Fails()
        {
            Assert.False(PackProjectMetadata.TryParseMetadata(Utf8(Json(extra: ",\"schemaVersion\":1")), out _, out List<StudioDiagnostic> errors));
            Assert.Contains("field_unknown", Codes(errors));
        }

        [Fact]
        public void Parse_MissingField_Fails()
        {
            string json = "{\"projectVersion\":1,\"id\":\"example-institute\",\"version\":\"1.0.0\",\"minPluginVersion\":\"1.5.0\",\"defaultDiscipline\":\"建筑\"}";
            Assert.False(PackProjectMetadata.TryParseMetadata(Utf8(json), out _, out List<StudioDiagnostic> errors));
            StudioDiagnostic d = Assert.Single(errors);
            Assert.Equal("field_missing", d.Code);
            Assert.Equal("name", d.Field);
            Assert.Equal(PackProjectMetadata.FileName, d.File);
        }

        [Theory]
        [InlineData("\"1\"")]
        [InlineData("1.0")]
        [InlineData("true")]
        public void Parse_ProjectVersionWrongType_Fails(string projectVersion)
        {
            Assert.False(PackProjectMetadata.TryParseMetadata(Utf8(Json(projectVersion: projectVersion)), out _, out List<StudioDiagnostic> errors));
            Assert.Contains("field_type", Codes(errors));
        }

        [Fact]
        public void Parse_ProjectVersionUnsupported_Fails()
        {
            Assert.False(PackProjectMetadata.TryParseMetadata(Utf8(Json(projectVersion: "2")), out _, out List<StudioDiagnostic> errors));
            Assert.Contains("project_version_unsupported", Codes(errors));
        }

        [Fact]
        public void Parse_NonStringId_Fails()
        {
            Assert.False(PackProjectMetadata.TryParseMetadata(Utf8(Json(id: "42")), out _, out List<StudioDiagnostic> errors));
            Assert.Contains("field_type", Codes(errors));
        }

        [Fact]
        public void Parse_BuiltinId_Fails()
        {
            Assert.False(PackProjectMetadata.TryParseMetadata(Utf8(Json(id: "\"builtin-gb\"")), out _, out List<StudioDiagnostic> errors));
            Assert.Contains("pack_id_reserved", Codes(errors));
        }

        [Fact]
        public void Parse_TooLarge_Fails()
        {
            var bytes = new byte[PackProjectMetadata.MaxFileBytes + 1];
            Assert.False(PackProjectMetadata.TryParseMetadata(bytes, out _, out List<StudioDiagnostic> errors));
            Assert.Contains("project_json_too_large", Codes(errors));
        }

        // ------------------------------------------------------------------ load / save

        [Fact]
        public void SaveThenLoad_RoundTrips()
        {
            PackProjectMetadata original = Valid();
            PackProjectMetadata.SaveMetadata(_root, original);
            Assert.True(PackProjectMetadata.TryLoadMetadata(_root, out PackProjectMetadata loaded, out List<StudioDiagnostic> errors));
            Assert.Empty(errors);
            Assert.Equal(original.ProjectVersion, loaded.ProjectVersion);
            Assert.Equal(original.Id, loaded.Id);
            Assert.Equal(original.Name, loaded.Name);
            Assert.Equal(original.Version, loaded.Version);
            Assert.Equal(original.MinPluginVersion, loaded.MinPluginVersion);
            Assert.Equal(original.DefaultDiscipline, loaded.DefaultDiscipline);
        }

        [Fact]
        public void Save_WritesUtf8WithoutBomAndRawChinese()
        {
            PackProjectMetadata.SaveMetadata(_root, Valid());
            byte[] bytes = File.ReadAllBytes(Path.Combine(_root, PackProjectMetadata.FileName));
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
            string text = new UTF8Encoding(false, true).GetString(bytes);
            Assert.Contains("\"name\": \"示例设计院\"", text);
            Assert.Contains("\"projectVersion\": 1", text);
            Assert.DoesNotContain("\\u", text);
        }

        [Fact]
        public void Save_OverwritesExistingProjectFile()
        {
            PackProjectMetadata.SaveMetadata(_root, Valid());
            PackProjectMetadata next = Valid();
            next.Version = "1.0.1";
            PackProjectMetadata.SaveMetadata(_root, next);
            Assert.True(PackProjectMetadata.TryLoadMetadata(_root, out PackProjectMetadata loaded, out _));
            Assert.Equal("1.0.1", loaded.Version);
            Assert.Single(Directory.GetFiles(_root));
        }

        [Fact]
        public void Save_InvalidMetadata_ThrowsAndWritesNothing()
        {
            PackProjectMetadata m = Valid();
            m.Id = GbtStandardPack.BuiltinId;
            Assert.Throws<InvalidDataException>(() => PackProjectMetadata.SaveMetadata(_root, m));
            Assert.Empty(Directory.GetFiles(_root));
        }

        [Fact]
        public void Load_MissingFile_Fails()
        {
            Assert.False(PackProjectMetadata.TryLoadMetadata(_root, out PackProjectMetadata m, out List<StudioDiagnostic> errors));
            Assert.Null(m);
            Assert.Contains("project_json_missing", Codes(errors));
        }

        [Fact]
        public void Load_CorruptFile_FailsClosed()
        {
            File.WriteAllText(Path.Combine(_root, PackProjectMetadata.FileName), "{\"projectVersion\":1,\"id\":", new UTF8Encoding(false));
            Assert.False(PackProjectMetadata.TryLoadMetadata(_root, out PackProjectMetadata m, out List<StudioDiagnostic> errors));
            Assert.Null(m);
            Assert.Contains("project_json_invalid", Codes(errors));
        }

        [Fact]
        public void StudioResult_SerializesStableEnvelope()
        {
            StudioResult r = StudioResult.Fail("build-pack", "x_code", "msg \"quoted\"");
            string json = StudioJson.Serialize(r.ToJson());
            Assert.StartsWith("{\"ok\":false,\"command\":\"build-pack\",", json);
            Assert.Contains("\"errors\":[{\"code\":\"x_code\",\"severity\":\"error\"", json);
            Assert.Contains("\"message\":\"msg \\\"quoted\\\"\"", json);
            Assert.Contains("\"warnings\":[]", json);
            Assert.True(GbtJson.TryParsePackObject(json, out IDictionary<string, object> parsed, out _));
            Assert.Equal(false, parsed["ok"]);
        }
    }

    public sealed class CommandLineTests
    {
        private static int Run(out string stdout, out string stderr, params string[] args)
        {
            var o = new StringWriter();
            var e = new StringWriter();
            int code = CommandLine.Run(args, o, e);
            stdout = o.ToString();
            stderr = e.ToString();
            return code;
        }

        private static IDictionary<string, object> ParseJson(string stdout)
        {
            Assert.True(GbtJson.TryParsePackObject(stdout.Trim(), out IDictionary<string, object> obj, out string error), error);
            return obj;
        }

        [Theory]
        [InlineData("--help")]
        [InlineData("-h")]
        [InlineData("/?")]
        [InlineData("--HELP")]
        public void Help_PrintsUsage_ExitZero(string arg)
        {
            Assert.Equal(CommandLine.ExitOk, Run(out string stdout, out _, arg));
            Assert.Contains("--build-pack", stdout);
            Assert.Contains("Exit codes", stdout);
        }

        [Fact]
        public void Version_PrintsJson_ExitZero()
        {
            Assert.Equal(0, Run(out string stdout, out _, "--version"));
            IDictionary<string, object> json = ParseJson(stdout);
            Assert.Equal(true, json["ok"]);
            Assert.Equal("1.5.0", json["version"]);
        }

        [Fact]
        public void ExitCodeConstants_MatchContract()
        {
            Assert.Equal(0, CommandLine.ExitOk);
            Assert.Equal(1, CommandLine.ExitError);
            Assert.Equal(2, CommandLine.ExitUsage);
            Assert.Equal(130, CommandLine.ExitCancelled);
        }

        [Theory]
        [InlineData("--bogus")]
        [InlineData("build")]
        [InlineData("--help", "--version")]
        [InlineData("--version", "extra")]
        [InlineData("--validate")]
        [InlineData("--validate", "--out", "x")]
        [InlineData("--validate", "p", "--out", "x")]
        [InlineData("--validate", "a", "b")]
        [InlineData("--out", "x", "--build-pack", "p")]
        [InlineData("--build-pack", "p")]
        [InlineData("--build-pack", "p", "--out")]
        [InlineData("--build-pack", "p", "--out", "a", "--out", "b")]
        [InlineData("--build-pack", "p", "--validate", "q")]
        [InlineData("--new-project", "--id", "x", "--name", "n")]
        [InlineData("--new-project", "--id", "--name", "n", "--out", "o")]
        [InlineData("--export-xlsx", "p")]
        [InlineData("--import-xlsx", "f.xlsx", "--out", "o")]
        [InlineData("--import-dwg", "s", "--project", "p")]
        [InlineData("--inspect-dwg", "s", "--text-style", "t")]
        [InlineData("--inspect-dwg", "s", "--discipline", "x")]
        [InlineData("--import-dwg", "s", "--project", "p", "--out", "o", "--text-style", "   ")]
        public void InvalidArguments_ExitTwo_WithJsonError(params string[] args)
        {
            Assert.Equal(CommandLine.ExitUsage, Run(out string stdout, out string stderr, args));
            IDictionary<string, object> json = ParseJson(stdout);
            Assert.Equal(false, json["ok"]);
            var errors = (List<object>)json["errors"];
            var first = (IDictionary<string, object>)errors[0];
            Assert.Equal("invalid_arguments", first["code"]);
            Assert.StartsWith("error: ", stderr);
        }

        [Fact]
        public void NoArguments_ParseFails()
        {
            Assert.NotNull(CommandLine.Parse(new string[0], out CommandLine.Options o));
            Assert.NotNull(o);
        }

        [Fact]
        public void Parse_NewProject_ReadsValues()
        {
            Assert.Null(CommandLine.Parse(new[] { "--new-project", "--name", "示例设计院", "--id", "example-institute", "--out", @"D:\院标 目录" }, out CommandLine.Options o));
            Assert.Equal("new-project", o.Command);
            Assert.Equal("example-institute", o.Id);
            Assert.Equal("示例设计院", o.Name);
            Assert.Equal(@"D:\院标 目录", o.Out);
            Assert.Null(o.Input);
        }

        [Fact]
        public void Parse_ImportDwg_ReadsAllOptions()
        {
            Assert.Null(CommandLine.Parse(new[] { "--import-dwg", "snap", "--project", "p", "--out", "o", "--text-style", "GB", "--dim-style", "GB-DIM", "--discipline", "机械" }, out CommandLine.Options o));
            Assert.Equal("import-dwg", o.Command);
            Assert.Equal("snap", o.Input);
            Assert.Equal("p", o.Project);
            Assert.Equal("o", o.Out);
            Assert.Equal("GB", o.TextStyle);
            Assert.Equal("GB-DIM", o.DimStyle);
            Assert.Equal("机械", o.Discipline);
        }

        [Theory]
        [InlineData("--build-pack", "p", "--out", "r")]
        [InlineData("--build-pack", "p", "--archive", "a.gbtpack")]
        [InlineData("--build-pack", "p", "--archive", "a.gbtpack", "--out", "r")]
        [InlineData("--validate", "p")]
        [InlineData("--inspect-dwg", "s")]
        [InlineData("--export-xlsx", "p", "--out", "f.xlsx")]
        [InlineData("--import-xlsx", "f.xlsx", "--project", "p", "--out", "o")]
        public void Parse_ValidCommands_Succeed(params string[] args)
        {
            Assert.Null(CommandLine.Parse(args, out CommandLine.Options o));
            Assert.Equal(args[0].Substring(2), o.Command);
        }

        [Fact]
        public void InspectDwg_MissingSnapshot_ExitOneWithJson()
        {
            string missing = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gbt-no-snapshot-" + System.Guid.NewGuid().ToString("N"));
            Assert.Equal(CommandLine.ExitError, Run(out string stdout, out _, "--inspect-dwg", missing));
            IDictionary<string, object> json = ParseJson(stdout);
            Assert.Equal(false, json["ok"]);
            Assert.Equal("inspect-dwg", json["command"]);
            var first = (IDictionary<string, object>)((List<object>)json["errors"])[0];
            Assert.Equal("snapshot_not_found", first["code"]);
        }

        [Fact]
        public void JsonOutput_IsSingleLine()
        {
            Run(out string stdout, out _, "--bogus");
            Assert.Single(stdout.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries), l => l.Trim().Length > 0);
        }
    }
}
