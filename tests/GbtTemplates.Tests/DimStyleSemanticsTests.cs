using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>
    /// S4 (GB-09/10/11/12/16): CAD-free invariants of dimension-style and batch-command semantics.
    /// Real database behaviour is verified live in AutoCAD; here we pin the pure logic, persistence
    /// and the source-level gates that must not regress.
    /// </summary>
    public sealed class DimStyleSemanticsTests : IDisposable
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private readonly string _dir;

        public DimStyleSemanticsTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "GBTools_S4_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
            catch { }
        }

        private GbtStateStore Store() { return new GbtStateStore(_dir, 5000); }

        private static GbtSettings Make(string discipline, string paper, bool suppress)
        {
            var s = new GbtSettings { Discipline = discipline, Paper = paper, DimSuppressTrailingZeros = suppress };
            s.Normalize();
            return s;
        }

        // ---------------- GB-12: DIMZIN resolution ----------------

        [Fact]
        public void Gb12_ResolveDimZin_MapsSuppressToEightAndKeepToZero()
        {
            Assert.Equal(8, GbtValidation.ResolveDimZin(true));
            Assert.Equal(0, GbtValidation.ResolveDimZin(false));
            Assert.Equal(8, GbtValidation.DimZinSuppressTrailingZeros);
            Assert.Equal(0, GbtValidation.DimZinKeepTrailingZeros);
        }

        [Fact]
        public void Gb12_Default_SuppressesTrailingZeros()
        {
            Assert.True(new GbtSettings().DimSuppressTrailingZeros);
            Assert.True(GbtSettings.CreateDefault().DimSuppressTrailingZeros);
            Assert.Equal(8, GbtValidation.ResolveDimZin(GbtSettings.CreateDefault().DimSuppressTrailingZeros));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Gb12_Clone_PreservesFlag(bool value)
        {
            GbtSettings s = Make("建筑", "A1", value);
            GbtSettings c = s.Clone();
            Assert.Equal(value, c.DimSuppressTrailingZeros);
            c.DimSuppressTrailingZeros = !value;
            Assert.Equal(value, s.DimSuppressTrailingZeros); // independent copy
        }

        [Fact]
        public void Gb12_Normalize_DoesNotClobberFalse()
        {
            var s = new GbtSettings { DimSuppressTrailingZeros = false, Scale = double.NaN, DimDecimals = 99 };
            s.Normalize();
            Assert.False(s.DimSuppressTrailingZeros);
            s.Normalize();
            Assert.False(s.DimSuppressTrailingZeros);
        }

        [Fact]
        public void Gb12_LoadDimPreset_ResetsToTrue()
        {
            GbtSettings s = Make("机械", "A3", false);
            GbtTitleBlockModel.LoadDimPreset(s);
            Assert.True(s.DimSuppressTrailingZeros);
        }

        [Fact]
        public void Gb12_DisciplineSwitchAndPaperChange_ReloadPreset()
        {
            GbtSettings s = Make("机械", "A3", false);
            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "建筑");
            Assert.Equal("建筑", s.Discipline);
            Assert.True(s.DimSuppressTrailingZeros);

            s.DimSuppressTrailingZeros = false;
            GbtTitleBlockModel.ApplyPaperChange(s, "A1");
            Assert.Equal("A1", s.Paper);
            Assert.True(s.DimSuppressTrailingZeros);
        }

        [Fact]
        public void Gb12_ScaleAndLayoutChanges_DoNotReloadPreset()
        {
            GbtSettings s = Make("机械", "A3", false);
            GbtTitleBlockModel.ApplyScaleChange(s, 50);
            Assert.False(s.DimSuppressTrailingZeros);
            GbtTitleBlockModel.ApplyLayoutChange(s, "GB四区");
            Assert.False(s.DimSuppressTrailingZeros);
            GbtTitleBlockModel.ApplyBindingMarginChange(s, false);
            Assert.False(s.DimSuppressTrailingZeros);
        }

        // ---------------- GB-12: JSON persistence (both TFMs) ----------------

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Gb12_SettingsJson_RoundTrips(bool value)
        {
            string json = GbtJson.SerializeSettings(Make("测绘", "A2", value));
            Assert.Contains("\"DimSuppressTrailingZeros\"", json);
            GbtSettings back = GbtJson.DeserializeSettings(json);
            Assert.Equal(value, back.DimSuppressTrailingZeros);
        }

        [Fact]
        public void Gb12_SettingsJson_OmittedFlag_DefaultsToTrue()
        {
            GbtSettings back = GbtJson.DeserializeSettings("{\"SettingsVersion\":2,\"Discipline\":\"建筑\",\"Paper\":\"A2\"}");
            Assert.True(back.DimSuppressTrailingZeros);
        }

        [Fact]
        public void Gb12_StateJson_RoundTripsFalseInEverySlot()
        {
            var state = new GbtPersistedState
            {
                LastUiSettings = Make("机械", "A3", false),
                LastAppliedFrame = Make("建筑", "A1", true),
                LastAppliedDimStyle = Make("化工", "A2", false),
            };
            string json = GbtJson.SerializeState(state);

            GbtPersistedState back;
            string error;
            Assert.True(GbtJson.TryDeserializeState(json, out back, out error), error);
            Assert.False(back.LastUiSettings.DimSuppressTrailingZeros);
            Assert.True(back.LastAppliedFrame.DimSuppressTrailingZeros);
            Assert.False(back.LastAppliedDimStyle.DimSuppressTrailingZeros);
        }

        [Fact]
        public void Gb12_StateJson_OmittedFlag_DefaultsToTrue()
        {
            GbtPersistedState back;
            string error;
            string v3 = "{\"StateVersion\":" + GbtPersistedState.CurrentStateVersion +
                ",\"LastAppliedDimStyle\":{\"SettingsVersion\":2,\"Discipline\":\"机械\",\"Paper\":\"A3\"}}";
            Assert.True(GbtJson.TryDeserializeState(v3, out back, out error), error);
            Assert.True(back.LastAppliedDimStyle.DimSuppressTrailingZeros);
            Assert.True(back.LastUiSettings.DimSuppressTrailingZeros);

            // Legacy flat v1.x/S2 file: all three slots migrate with the default.
            Assert.True(GbtJson.TryDeserializeState("{\"Discipline\":\"建筑\",\"Paper\":\"A2\"}", out back, out error), error);
            Assert.True(back.LastUiSettings.DimSuppressTrailingZeros);
            Assert.True(back.LastAppliedFrame.DimSuppressTrailingZeros);
            Assert.True(back.LastAppliedDimStyle.DimSuppressTrailingZeros);
        }

        [Theory]
        [InlineData("\"no\"")]
        [InlineData("0")]
        [InlineData("1")]
        [InlineData("\"false\"")]
        [InlineData("{}")]
        [InlineData("[]")]
        public void Gb12_StrictReaders_RejectNonBoolean(string raw)
        {
            GbtPersistedState state;
            string error;
            Assert.False(GbtJson.TryDeserializeState("{\"Discipline\":\"建筑\",\"DimSuppressTrailingZeros\":" + raw + "}", out state, out error));
            Assert.False(GbtJson.TryDeserializeState("{\"StateVersion\":3,\"LastAppliedDimStyle\":{\"DimSuppressTrailingZeros\":" + raw + "}}", out state, out error));

            Dictionary<string, GbtSettings> profiles;
            Assert.False(GbtJson.TryParseProfilesStrict("{\"p\":{\"DimSuppressTrailingZeros\":" + raw + "}}", out profiles, out error));
            Assert.Empty(profiles);
        }

        [Fact]
        public void Gb12_Profiles_RoundTripAndOmittedDefault()
        {
            var profiles = new Dictionary<string, GbtSettings>(StringComparer.Ordinal)
            {
                { "保留尾零", Make("机械", "A3", false) },
                { "抑制尾零", Make("建筑", "A1", true) },
            };
            string json = GbtJson.SerializeProfiles(profiles);

            Dictionary<string, GbtSettings> back;
            string error;
            Assert.True(GbtJson.TryParseProfilesStrict(json, out back, out error), error);
            Assert.False(back["保留尾零"].DimSuppressTrailingZeros);
            Assert.True(back["抑制尾零"].DimSuppressTrailingZeros);

            Assert.True(GbtJson.TryParseProfilesStrict("{\"旧方案\":{\"Paper\":\"A3\"}}", out back, out error), error);
            Assert.True(back["旧方案"].DimSuppressTrailingZeros);
        }

        // ---------------- GB-12: GbtStateStore end to end ----------------

        [Fact]
        public void Gb12_StateStore_CommittedFalse_ReachesRestyleTarget()
        {
            GbtStoreResult r = Store().CommitAction(GbtAction.ApplyDimStyle, Make("建筑", "A1", false));
            Assert.True(r.Success, r.Error);

            GbtSettings target;
            string error;
            Assert.True(Store().TryLoadLastAppliedDimStyle(out target, out error), error);
            Assert.False(target.DimSuppressTrailingZeros);
            Assert.Equal(0, GbtValidation.ResolveDimZin(target.DimSuppressTrailingZeros));
            Assert.False(Store().LoadState().Value.LastUiSettings.DimSuppressTrailingZeros);
        }

        [Fact]
        public void Gb12_StateStore_LegacyFileWithoutFlag_DefaultsToTrue()
        {
            File.WriteAllText(Store().SettingsPath, "{\"Discipline\":\"机械\",\"Paper\":\"A3\"}", Utf8);
            GbtSettings target;
            string error;
            Assert.True(Store().TryLoadLastAppliedDimStyle(out target, out error), error);
            Assert.True(target.DimSuppressTrailingZeros);
        }

        [Fact]
        public void Gb12_StateStore_NonBooleanFlag_IsCorruptAndPreserved()
        {
            const string bad = "{\"StateVersion\":3,\"LastAppliedDimStyle\":{\"Discipline\":\"机械\",\"DimSuppressTrailingZeros\":\"no\"}}";
            File.WriteAllText(Store().SettingsPath, bad, Utf8);

            GbtLoadResult<GbtPersistedState> loaded = Store().LoadState();
            Assert.False(loaded.Success);
            Assert.True(loaded.IsCorrupt);
            GbtSettings target;
            string error;
            Assert.False(Store().TryLoadLastAppliedDimStyle(out target, out error));
            Assert.Null(target);
            Assert.Equal(bad, File.ReadAllText(Store().SettingsPath, Utf8));
        }

        [Fact]
        public void Gb12_StateStore_ProfilesRoundTripAndCorruptRefused()
        {
            GbtProfileMutationResult up = Store().UpsertProfile("保留尾零", Make("机械", "A3", false));
            Assert.True(up.Success, up.Error);
            GbtLoadResult<Dictionary<string, GbtSettings>> loaded = Store().LoadProfilesDetailed();
            Assert.True(loaded.Success, loaded.Error);
            Assert.False(loaded.Value["保留尾零"].DimSuppressTrailingZeros);

            const string bad = "{\"p\":{\"DimSuppressTrailingZeros\":\"no\"}}";
            File.WriteAllText(Store().ProfilesPath, bad, Utf8);
            loaded = Store().LoadProfilesDetailed();
            Assert.False(loaded.Success);
            Assert.True(loaded.IsCorrupt);
            Assert.False(Store().UpsertProfile("x", Make("机械", "A3", true)).Success);
            Assert.Equal(bad, File.ReadAllText(Store().ProfilesPath, Utf8));
        }

        // ---------------- GB-11 / GB-09: user-facing messages ----------------

        [Fact]
        public void Gb11_BuildAllMessage_ReportsCreatedAndPreserved()
        {
            string fresh = GbtValidation.FormatBuildAllMessage(150, 0);
            Assert.Equal("已新建全部 150 套行业×图幅标注样式（当前样式未改变）。", fresh);

            string partial = GbtValidation.FormatBuildAllMessage(3, 147);
            Assert.Contains("已新建 3 套", partial);
            Assert.Contains("保留 147 套", partial);
            Assert.Contains("未覆盖", partial);
            Assert.Contains("当前样式未改变", partial);

            Assert.Contains("保留 150 套", GbtValidation.FormatBuildAllMessage(0, 150));
        }

        [Fact]
        public void Gb09_RestyleMessage_ZeroDimensions_SaysNothingWritten()
        {
            Assert.Equal("所选对象中没有可修改的标注，未修改图纸。", GbtValidation.FormatRestyleMessage(false, 0, 0, null));
            Assert.Equal("所选标注均位于锁定图层，未修改图纸。", GbtValidation.FormatRestyleMessage(false, 0, 2, null));
            Assert.Equal("当前图纸中没有标注，未修改图纸。", GbtValidation.FormatRestyleMessage(true, 0, 0, null));
            Assert.Equal("当前图纸中的标注均位于锁定图层，未修改图纸。", GbtValidation.FormatRestyleMessage(true, 0, 5, null));
        }

        [Fact]
        public void Gb09_RestyleMessage_Changed_ReportsCountStyleAndLocked()
        {
            string sel = GbtValidation.FormatRestyleMessage(false, 4, 0, "GBT-机械-A3");
            Assert.StartsWith("已把 4 个标注改为 GBT-机械-A3 样式", sel);
            Assert.DoesNotContain("锁定", sel);

            string all = GbtValidation.FormatRestyleMessage(true, 7, 2, "GBT-建筑-A1");
            Assert.StartsWith("已把当前图纸中 7 个标注改为 GBT-建筑-A1 样式", all);
            Assert.Contains("已跳过锁定图层上的 2 个标注", all);
        }

        // ---------------- Source-level gates (GB-09/10/11/12/16) ----------------

        private static string ReadSource(string relative)
        {
            DirectoryInfo dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "src", "GbtTemplates", relative);
                if (File.Exists(candidate)) return File.ReadAllText(candidate, Encoding.UTF8);
                dir = dir.Parent;
            }
            throw new FileNotFoundException("Source file not found above the test output directory.", relative);
        }

        [Fact]
        public void Gb16_DimtihDimtoh_StayTrue_WithAccurateComments()
        {
            string src = ReadSource(Path.Combine("Draw", "GbtDrawing.cs"));
            // V14-S4: DIMTIH/DIMTOH follow the opt-in AlignDimTextWithDimensionLine (default false = 1/1).
            Assert.Contains("bool horizontal = GbtValidation.ResolveDimTextHorizontal(s.AlignDimTextWithDimensionLine);", src);
            Assert.Contains("record.Dimtih = horizontal;", src);
            Assert.Contains("record.Dimtoh = horizontal;", src);
            Assert.DoesNotContain("record.Dimtih = false", src);
            Assert.DoesNotContain("record.Dimtoh = false", src);
            Assert.DoesNotContain("aligned with dimension line", src);
            Assert.Contains("Default false keeps historical horizontal-text DIMTIH=1 / DIMTOH=1", src);
            Assert.True(GbtValidation.ResolveDimTextHorizontal(false));
            Assert.False(GbtValidation.ResolveDimTextHorizontal(true));
        }

        [Fact]
        public void Gb12_ApplyDimStyle_UsesResolvedDimZin()
        {
            string src = ReadSource(Path.Combine("Draw", "GbtDrawing.cs"));
            Assert.Contains("record.Dimzin = GbtValidation.ResolveDimZin(s.DimSuppressTrailingZeros);", src);
            Assert.DoesNotContain("record.Dimzin = 8;", src);
        }

        [Fact]
        public void Gb10_Gb09_RestyleCommands_UsePickSetAndNeverOpenForWrite()
        {
            string src = ReadSource("GbtCommands.cs");
            Assert.Contains("[CommandMethod(\"GBTRESTYLE\", CommandFlags.UsePickSet)]", src);
            Assert.Contains("SelectImplied()", src);
            Assert.DoesNotContain("OpenMode.ForWrite", src);
            Assert.Contains("IsLocked", src);
            Assert.Contains("ResolveDimStyleForRestyle", src);
            Assert.DoesNotContain("GbtDrawing.ApplyDimStyle(", src); // restyle never overwrites the style definition
        }

        [Fact]
        public void Gb11_BuildAll_CallersAreNonDestructive()
        {
            Assert.Contains("BuildAllDimStyles(tr, doc.Database, out skippedExisting, false)", ReadSource("GbtCommands.cs"));
            Assert.Contains("BuildAllDimStyles(tr, db, out skippedExisting, false)", ReadSource("GbtActions.cs"));
        }

        // ---------------- V14-S4: AlignDimTextWithDimensionLine + font fields ----------------

        private static GbtSettings MakeS4(string discipline, string paper, bool align)
        {
            var s = new GbtSettings
            {
                Discipline = discipline,
                Paper = paper,
                AlignDimTextWithDimensionLine = align,
                FontMode = "SHX",
                TtfFontFile = "simhei.ttf",
                ShxFontFile = "txt.shx",
                BigFontFile = "hztxt.shx",
            };
            s.Normalize();
            return s;
        }

        private static void AssertCustomFonts(GbtSettings s)
        {
            Assert.Equal("SHX", s.FontMode);
            Assert.Equal("simhei.ttf", s.TtfFontFile);
            Assert.Equal("txt.shx", s.ShxFontFile);
            Assert.Equal("hztxt.shx", s.BigFontFile);
        }

        [Fact]
        public void S4_Align_DefaultsFalse_AndResolvesToHorizontal()
        {
            Assert.False(new GbtSettings().AlignDimTextWithDimensionLine);
            Assert.False(GbtSettings.CreateDefault().AlignDimTextWithDimensionLine);
            Assert.True(GbtValidation.ResolveDimTextHorizontal(false));
            Assert.False(GbtValidation.ResolveDimTextHorizontal(true));
            Assert.True(GbtValidation.ResolveDimTextHorizontal(GbtSettings.CreateDefault().AlignDimTextWithDimensionLine));
        }

        [Fact]
        public void S4_FontDefaults()
        {
            var s = new GbtSettings();
            Assert.Equal("TTF", s.FontMode);
            Assert.Equal("simfang.ttf", s.TtfFontFile);
            Assert.Equal("simplex.shx", s.ShxFontFile);
            Assert.Equal("gbcbig.shx", s.BigFontFile);
        }

        [Fact]
        public void S4_VersionsUnchanged()
        {
            Assert.Equal(2, GbtSettings.CurrentSettingsVersion);
            Assert.Equal(3, GbtPersistedState.CurrentStateVersion);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void S4_Clone_CopiesAlignAndFonts(bool align)
        {
            GbtSettings s = MakeS4("建筑", "A1", align);
            GbtSettings c = s.Clone();
            Assert.Equal(align, c.AlignDimTextWithDimensionLine);
            AssertCustomFonts(c);
            c.AlignDimTextWithDimensionLine = !align;
            c.TtfFontFile = "simsun.ttc";
            Assert.Equal(align, s.AlignDimTextWithDimensionLine);
            Assert.Equal("simhei.ttf", s.TtfFontFile);
        }

        [Fact]
        public void S4_Normalize_PreservesAlignTrue()
        {
            var s = new GbtSettings { AlignDimTextWithDimensionLine = true, Scale = double.NaN };
            s.Normalize();
            Assert.True(s.AlignDimTextWithDimensionLine);
            s.Normalize();
            Assert.True(s.AlignDimTextWithDimensionLine);
        }

        [Fact]
        public void S4_LoadDimPreset_ResetsAlign_KeepsFonts()
        {
            GbtSettings s = MakeS4("机械", "A3", true);
            GbtTitleBlockModel.LoadDimPreset(s);
            Assert.False(s.AlignDimTextWithDimensionLine);
            AssertCustomFonts(s);
        }

        [Fact]
        public void S4_DisciplineSwitchAndPaperChange_ResetAlign_KeepFonts()
        {
            GbtSettings s = MakeS4("机械", "A3", true);
            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "建筑");
            Assert.False(s.AlignDimTextWithDimensionLine);
            AssertCustomFonts(s);

            s.AlignDimTextWithDimensionLine = true;
            GbtTitleBlockModel.ApplyPaperChange(s, "A1");
            Assert.False(s.AlignDimTextWithDimensionLine);
            AssertCustomFonts(s);
        }

        [Fact]
        public void S4_ScaleLayoutBindingChanges_KeepAlignAndFonts()
        {
            GbtSettings s = MakeS4("机械", "A3", true);
            GbtTitleBlockModel.ApplyScaleChange(s, 50);
            GbtTitleBlockModel.ApplyLayoutChange(s, "GB四区");
            GbtTitleBlockModel.ApplyBindingMarginChange(s, false);
            Assert.True(s.AlignDimTextWithDimensionLine);
            AssertCustomFonts(s);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void S4_SettingsJson_RoundTripsAlignAndFonts(bool align)
        {
            string json = GbtJson.SerializeSettings(MakeS4("测绘", "A2", align));
            Assert.Contains("\"AlignDimTextWithDimensionLine\"", json);
            Assert.Contains("\"FontMode\"", json);
            Assert.Contains("\"BigFontFile\"", json);
            GbtSettings back = GbtJson.DeserializeSettings(json);
            Assert.Equal(align, back.AlignDimTextWithDimensionLine);
            AssertCustomFonts(back);
        }

        [Fact]
        public void S4_StateJson_RoundTripsEverySlot()
        {
            var state = new GbtPersistedState
            {
                LastUiSettings = MakeS4("机械", "A3", true),
                LastAppliedFrame = MakeS4("建筑", "A1", false),
                LastAppliedDimStyle = MakeS4("化工", "A2", true),
            };
            GbtPersistedState back;
            string error;
            Assert.True(GbtJson.TryDeserializeState(GbtJson.SerializeState(state), out back, out error), error);
            Assert.True(back.LastUiSettings.AlignDimTextWithDimensionLine);
            Assert.False(back.LastAppliedFrame.AlignDimTextWithDimensionLine);
            Assert.True(back.LastAppliedDimStyle.AlignDimTextWithDimensionLine);
            AssertCustomFonts(back.LastUiSettings);
            AssertCustomFonts(back.LastAppliedFrame);
            AssertCustomFonts(back.LastAppliedDimStyle);
        }

        private static void AssertS4Defaults(GbtSettings s)
        {
            Assert.False(s.AlignDimTextWithDimensionLine);
            Assert.Equal("TTF", s.FontMode);
            Assert.Equal("simfang.ttf", s.TtfFontFile);
            Assert.Equal("simplex.shx", s.ShxFontFile);
            Assert.Equal("gbcbig.shx", s.BigFontFile);
        }

        [Fact]
        public void S4_LegacyJson_OmittedFields_GetDefaults()
        {
            AssertS4Defaults(GbtJson.DeserializeSettings("{\"SettingsVersion\":2,\"Discipline\":\"建筑\",\"Paper\":\"A2\"}"));

            GbtPersistedState back;
            string error;
            Assert.True(GbtJson.TryDeserializeState("{\"Discipline\":\"建筑\",\"Paper\":\"A2\"}", out back, out error), error);
            AssertS4Defaults(back.LastUiSettings);
            AssertS4Defaults(back.LastAppliedFrame);
            AssertS4Defaults(back.LastAppliedDimStyle);

            Assert.True(GbtJson.TryDeserializeState("{\"StateVersion\":3,\"LastAppliedDimStyle\":{\"SettingsVersion\":2,\"Discipline\":\"机械\"}}", out back, out error), error);
            AssertS4Defaults(back.LastAppliedDimStyle);
            AssertS4Defaults(back.LastUiSettings);

            Dictionary<string, GbtSettings> profiles;
            Assert.True(GbtJson.TryParseProfilesStrict("{\"旧方案\":{\"Paper\":\"A3\"}}", out profiles, out error), error);
            AssertS4Defaults(profiles["旧方案"]);
        }

        [Fact]
        public void S4_Json_InvalidFontValues_NormalizeToDefaults()
        {
            GbtSettings s = GbtJson.DeserializeSettings(
                "{\"FontMode\":\"bogus\",\"TtfFontFile\":\"C:\\\\Windows\\\\Fonts\\\\simfang.ttf\",\"ShxFontFile\":\"..\\\\x.shx\",\"BigFontFile\":null}");
            s.Normalize();
            AssertS4Defaults(s);
        }

        [Theory]
        [InlineData("\"true\"")]
        [InlineData("\"false\"")]
        [InlineData("1")]
        [InlineData("0")]
        [InlineData("null")]
        [InlineData("{}")]
        [InlineData("[]")]
        public void S4_StrictReaders_RejectNonBooleanAlign(string raw)
        {
            GbtPersistedState state;
            string error;
            Assert.False(GbtJson.TryDeserializeState("{\"Discipline\":\"建筑\",\"AlignDimTextWithDimensionLine\":" + raw + "}", out state, out error));
            Assert.False(GbtJson.TryDeserializeState("{\"StateVersion\":3,\"LastAppliedDimStyle\":{\"AlignDimTextWithDimensionLine\":" + raw + "}}", out state, out error));

            Dictionary<string, GbtSettings> profiles;
            Assert.False(GbtJson.TryParseProfilesStrict("{\"p\":{\"AlignDimTextWithDimensionLine\":" + raw + "}}", out profiles, out error));
            Assert.Empty(profiles);
        }

        [Fact]
        public void S4_StateStore_CommittedAlign_ReachesRestyleTarget()
        {
            GbtStoreResult r = Store().CommitAction(GbtAction.ApplyDimStyle, MakeS4("建筑", "A1", true));
            Assert.True(r.Success, r.Error);

            GbtSettings target;
            string error;
            Assert.True(Store().TryLoadLastAppliedDimStyle(out target, out error), error);
            Assert.True(target.AlignDimTextWithDimensionLine);
            Assert.False(GbtValidation.ResolveDimTextHorizontal(target.AlignDimTextWithDimensionLine));
            AssertCustomFonts(target);
        }

        [Fact]
        public void S4_StateStore_ProfilesRoundTripAlignAndFonts()
        {
            GbtProfileMutationResult up = Store().UpsertProfile("对齐", MakeS4("机械", "A3", true));
            Assert.True(up.Success, up.Error);
            GbtLoadResult<Dictionary<string, GbtSettings>> loaded = Store().LoadProfilesDetailed();
            Assert.True(loaded.Success, loaded.Error);
            Assert.True(loaded.Value["对齐"].AlignDimTextWithDimensionLine);
            AssertCustomFonts(loaded.Value["对齐"]);
        }
    }
}
