using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>
    /// V15-S1c: settings / profiles / settings.json compatibility under an external standard pack.
    /// Normalize never injects pack defaults or rewrites a foreign discipline; CreateWorkingSettings never mutates
    /// the persisted object; builtin-gb defaults stay byte-identical to the historical ones.
    /// </summary>
    public sealed class GbtPackSettingsCompatibilityTests
    {
        private const string PackName = "某设计院机械建筑标准";

        private static GbtStandardPack LoadPack()
        {
            using (var fx = new GbtPackFixture()) return GbtPackIntegrationTests.LoadPack(fx);
        }

        private static DisciplineSpec BuiltinDiscipline(string name)
        {
            DisciplineSpec d = Array.Find(GbtCatalog.GetBuiltinDisciplines(), x => x.Name == name);
            Assert.NotNull(d);
            return d;
        }

        private static GbtSettings BuiltinNormalized(GbtSettings s)
        {
            using (GbtPackRuntime.UsePackScope(GbtStandardPack.CreateBuiltin())) s.Normalize();
            return s;
        }

        /// <summary>A 电气 (builtin-only discipline) profile with non-default user preferences.</summary>
        private static GbtSettings ElectricalProfile()
        {
            var s = new GbtSettings
            {
                Discipline = "电气",
                Paper = "A3",
                Landscape = false,
                Scale = 50,
                FontMode = GbtValidation.FontModeShx,
                TtfFontFile = "simhei.ttf",
                ShxFontFile = "hztxt.shx",
                DimTextHeight = 3.5,
                DimDecimals = 3,
                AlignDimTextWithDimensionLine = true,
            };
            s.Fields[BuiltinDiscipline("电气").Fields[0]] = "电气用户值";
            return s;
        }

        private static void AssertNoPackFieldKeys(Dictionary<string, string> fields)
        {
            foreach (string key in fields.Keys) Assert.DoesNotContain("机械字段", key);
        }

        // ------------------------------------------------------------------ CreateDefault

        [Fact]
        public void CreateDefault_Builtin_IsTheHistoricalDefault()
        {
            GbtSettings expected = BuiltinNormalized(new GbtSettings());
            GbtSettings actual = GbtSettings.CreateDefault(GbtStandardPack.CreateBuiltin());
            Assert.Equal(GbtJson.SerializeSettings(expected), GbtJson.SerializeSettings(actual));
            Assert.Equal(GbtJson.SerializeSettings(expected), GbtJson.SerializeSettings(GbtSettings.CreateDefault()));

            Assert.Equal("机械", actual.Discipline);
            Assert.Equal("A4", actual.Paper);
            Assert.Equal(1.0, actual.Scale);
            Assert.Equal(GbtValidation.FontModeTtf, actual.FontMode);
            Assert.Equal("simfang.ttf", actual.TtfFontFile);
            Assert.False(actual.AlignDimTextWithDimensionLine); // DIMTIH/DIMTOH = 1
            Assert.Equal(GbtSettings.CurrentSettingsVersion, actual.SettingsVersion);
        }

        [Fact]
        public void CreateDefault_External_UsesPackDisciplineFontsAndPreset()
        {
            GbtStandardPack pack = GbtPackIntegrationTests.LoadScaledPack();
            GbtSettings s = GbtSettings.CreateDefault(pack);

            Assert.Equal("机械", s.Discipline);
            Assert.Equal("A4", s.Paper);
            Assert.Equal(1.0, s.Scale);
            for (int i = 1; i <= GbtCatalog.FieldCount; i++) Assert.True(s.Fields.ContainsKey("机械字段" + i), "机械字段" + i);
            Assert.Equal(GbtValidation.FontModeTtf, s.FontMode);
            Assert.Equal("仿宋_GB2312.ttf", s.TtfFontFile);
            Assert.Equal("gbenor.shx", s.ShxFontFile);
            Assert.Equal("gbcbig.shx", s.BigFontFile);
            Assert.False(s.AlignDimTextWithDimensionLine);

            DimPreset preset = pack.GetDimPreset(pack.GetDiscipline("机械"), GbtCatalog.GetPaper("A4"), 1);
            Assert.Equal(preset.TextHeight, s.DimTextHeight);
            Assert.Equal(preset.ArrowSize, s.DimArrowSize);
            Assert.Equal(preset.TextGap, s.DimTextGap);
            Assert.NotEqual(GbtSettings.CreateDefault(GbtStandardPack.CreateBuiltin()).DimTextHeight, s.DimTextHeight);

            // Parameterless overload inside the scope == explicit pack overload; outside it stays builtin.
            using (GbtPackRuntime.UsePackScope(pack))
                Assert.Equal(GbtJson.SerializeSettings(s), GbtJson.SerializeSettings(GbtSettings.CreateDefault()));
            Assert.Equal("simfang.ttf", GbtSettings.CreateDefault().TtfFontFile);
        }

        // ------------------------------------------------------------------ Normalize never injects pack defaults

        [Fact]
        public void Normalize_External_KeepsBuiltinOnlyDiscipline_AndUserValues()
        {
            GbtStandardPack pack = LoadPack();
            GbtSettings s = ElectricalProfile();
            GbtSettings reference = BuiltinNormalized(ElectricalProfile());

            using (GbtPackRuntime.UsePackScope(pack)) s.Normalize();

            Assert.Equal("电气", s.Discipline);
            Assert.Equal("A3", s.Paper);
            Assert.False(s.Landscape);
            Assert.Equal(50.0, s.Scale);
            Assert.Equal(GbtValidation.FontModeShx, s.FontMode);
            Assert.Equal("simhei.ttf", s.TtfFontFile);
            Assert.Equal("hztxt.shx", s.ShxFontFile);
            Assert.Equal(3.5, s.DimTextHeight);
            Assert.Equal(3, s.DimDecimals);
            Assert.True(s.AlignDimTextWithDimensionLine);
            Assert.Equal("电气用户值", s.Fields[BuiltinDiscipline("电气").Fields[0]]);
            AssertNoPackFieldKeys(s.Fields);

            // Exactly what builtin-gb normalization produces: nothing of the pack leaked in.
            Assert.Equal(GbtJson.SerializeSettings(reference), GbtJson.SerializeSettings(s));
        }

        [Fact]
        public void Normalize_External_KeepsUnknownDiscipline_OnlySanitizes()
        {
            GbtStandardPack pack = LoadPack();
            var s = new GbtSettings { Discipline = "某院自定义", FontMode = GbtValidation.FontModeShx, ShxFontFile = "hztxt.shx", DimTextHeight = 4.0 };
            s.Fields = new Dictionary<string, string>(StringComparer.Ordinal) { { "自定义字段", "x" } };
            s.DisciplineFields = null;

            using (GbtPackRuntime.UsePackScope(pack))
            {
                s.Normalize();
                string once = GbtJson.SerializeSettings(s);
                s.Normalize();
                Assert.Equal(once, GbtJson.SerializeSettings(s)); // idempotent
            }

            Assert.Equal("某院自定义", s.Discipline);
            Assert.Single(s.Fields);
            Assert.Equal("x", s.Fields["自定义字段"]);
            Assert.NotNull(s.DisciplineFields);
            Assert.Equal(GbtValidation.FontModeShx, s.FontMode);
            Assert.Equal("hztxt.shx", s.ShxFontFile);
            Assert.Equal(4.0, s.DimTextHeight);
        }

        [Fact]
        public void Normalize_External_PackDiscipline_FillsOnlyMissingFields()
        {
            GbtStandardPack pack = LoadPack();
            var s = new GbtSettings { Discipline = "建筑", DimTextHeight = 3.5, TtfFontFile = "simhei.ttf" };
            s.Fields = new Dictionary<string, string>(StringComparer.Ordinal) { { "建筑字段1", "用户值" } };

            using (GbtPackRuntime.UsePackScope(pack)) s.Normalize();

            Assert.Equal("建筑", s.Discipline);
            Assert.Equal("用户值", s.Fields["建筑字段1"]);
            Assert.True(s.Fields.ContainsKey("建筑字段12"));
            Assert.Equal(3.5, s.DimTextHeight);      // never overwritten with the pack preset
            Assert.Equal("simhei.ttf", s.TtfFontFile); // never overwritten with the pack font
        }

        // ------------------------------------------------------------------ CreateWorkingSettings

        [Fact]
        public void CreateWorkingSettings_PresentDiscipline_IsANormalizedCopy()
        {
            GbtStandardPack pack = LoadPack();
            GbtSettings persisted = GbtSettings.CreateDefault(pack);
            persisted.Fields["机械字段1"] = "用户值";
            persisted.DimTextHeight = 4.2;
            string before = GbtJson.SerializeSettings(persisted);

            string notice;
            GbtSettings w = GbtSettings.CreateWorkingSettings(persisted, pack, out notice);

            Assert.Null(notice);
            Assert.NotSame(persisted, w);
            Assert.NotSame(persisted.Fields, w.Fields);
            Assert.Equal(before, GbtJson.SerializeSettings(w));
            Assert.Equal(before, GbtJson.SerializeSettings(persisted));
        }

        [Fact]
        public void CreateWorkingSettings_AbsentDiscipline_UsesPackDefault_WithoutTouchingPersisted()
        {
            GbtStandardPack pack = GbtPackIntegrationTests.LoadScaledPack();
            GbtSettings persisted = BuiltinNormalized(ElectricalProfile());
            persisted.MarginLeft = 30;
            string before = GbtJson.SerializeSettings(persisted);
            string elecLabel = BuiltinDiscipline("电气").Fields[0];

            string notice;
            GbtSettings w = GbtSettings.CreateWorkingSettings(persisted, pack, out notice);

            Assert.Equal("当前标准包“" + PackName + "”不包含专业“电气”，本次已临时使用“机械”（标题栏内容为新建空白，已保存的设置未作修改）。", notice);
            Assert.Equal("机械", w.Discipline);

            // User preferences that are valid under the pack are kept.
            Assert.Equal("A3", w.Paper);
            Assert.False(w.Landscape);
            Assert.Equal(50.0, w.Scale);
            Assert.Equal(30.0, w.MarginLeft);
            Assert.Equal(GbtValidation.FontModeShx, w.FontMode);
            Assert.Equal("simhei.ttf", w.TtfFontFile);
            Assert.Equal("hztxt.shx", w.ShxFontFile);

            // Fresh fields of the pack discipline; the old ones are only parked under their own discipline.
            for (int i = 1; i <= GbtCatalog.FieldCount; i++) Assert.True(w.Fields.ContainsKey("机械字段" + i), "机械字段" + i);
            Assert.DoesNotContain("电气用户值", w.Fields.Values);
            Assert.Equal("电气用户值", w.DisciplineFields["电气"][elecLabel]);

            // The pack's dim preset for the kept paper/scale, text horizontal.
            DimPreset preset = pack.GetDimPreset(pack.GetDiscipline("机械"), GbtCatalog.GetPaper("A3"), 50);
            Assert.Equal(preset.TextHeight, w.DimTextHeight);
            Assert.Equal(preset.Decimals, w.DimDecimals);
            Assert.False(w.AlignDimTextWithDimensionLine);

            // The persisted settings are untouched (never saved or rewritten here).
            Assert.Equal(before, GbtJson.SerializeSettings(persisted));
            Assert.Equal("电气", persisted.Discipline);
            Assert.Equal("电气用户值", persisted.Fields[elecLabel]);

            // Under builtin-gb the same persisted profile needs no substitution.
            string builtinNotice;
            GbtSettings same = GbtSettings.CreateWorkingSettings(persisted, GbtStandardPack.CreateBuiltin(), out builtinNotice);
            Assert.Null(builtinNotice);
            Assert.Equal(before, GbtJson.SerializeSettings(same));
        }

        [Fact]
        public void CreateWorkingSettings_UnknownDiscipline_GetsNotice_FieldsNotMapped()
        {
            GbtStandardPack pack = LoadPack();
            var persisted = new GbtSettings { Discipline = "某院自定义" };
            persisted.Fields = new Dictionary<string, string>(StringComparer.Ordinal) { { "自定义字段", "保留值" } };
            using (GbtPackRuntime.UsePackScope(pack)) persisted.Normalize();
            string before = GbtJson.SerializeSettings(persisted);

            string notice;
            GbtSettings w = GbtSettings.CreateWorkingSettings(persisted, pack, out notice);

            Assert.NotNull(notice);
            Assert.Contains("“某院自定义”", notice);
            Assert.Equal("机械", w.Discipline);
            Assert.False(w.Fields.ContainsKey("自定义字段"));
            Assert.Equal("保留值", w.DisciplineFields["某院自定义"]["自定义字段"]);
            Assert.Equal(before, GbtJson.SerializeSettings(persisted));
        }

        // ------------------------------------------------------------------ settings.json / profiles.json

        [Fact]
        public void LegacyFlatSettings_UnderExternalPack_KeepsBuiltinDiscipline()
        {
            GbtStandardPack pack = LoadPack();
            string legacy = GbtPackFixture.J(
                "{'Discipline':'电气','Paper':'A3','Scale':100,'FontMode':'SHX','ShxFontFile':'hztxt.shx','DimTextHeight':3.5}");

            GbtPersistedState external, builtin;
            string err;
            using (GbtPackRuntime.UsePackScope(pack))
                Assert.True(GbtJson.TryDeserializeState(legacy, out external, out err), err);
            using (GbtPackRuntime.UsePackScope(GbtStandardPack.CreateBuiltin()))
                Assert.True(GbtJson.TryDeserializeState(legacy, out builtin, out err), err);

            Assert.Equal(GbtPersistedState.CurrentStateVersion, external.StateVersion);
            foreach (GbtSettings slot in new[] { external.LastUiSettings, external.LastAppliedFrame, external.LastAppliedDimStyle })
            {
                Assert.Equal("电气", slot.Discipline);
                Assert.Equal("A3", slot.Paper);
                Assert.Equal(100.0, slot.Scale);
                Assert.Equal(GbtValidation.FontModeShx, slot.FontMode);
                Assert.Equal("hztxt.shx", slot.ShxFontFile);
                Assert.Equal(3.5, slot.DimTextHeight);
                AssertNoPackFieldKeys(slot.Fields);
            }
            Assert.Equal(GbtJson.SerializeState(builtin), GbtJson.SerializeState(external));
        }

        [Fact]
        public void V3State_BuiltinProfiles_SurviveReadUnderExternalPack()
        {
            GbtStandardPack pack = LoadPack();
            GbtSettings ui = BuiltinNormalized(ElectricalProfile());
            GbtSettings dim = GbtSettings.CreateDefault(GbtStandardPack.CreateBuiltin());
            dim.DimTextHeight = 3.5;
            string mechLabel = BuiltinDiscipline("机械").Fields[0];
            dim.Fields[mechLabel] = "机械用户值";
            string json = GbtJson.SerializeState(new GbtPersistedState { LastUiSettings = ui, LastAppliedDimStyle = dim });

            GbtPersistedState state;
            string err;
            using (GbtPackRuntime.UsePackScope(pack))
                Assert.True(GbtJson.TryDeserializeState(json, out state, out err), err);

            Assert.Equal(GbtJson.SerializeSettings(ui), GbtJson.SerializeSettings(state.LastUiSettings));
            Assert.Null(state.LastAppliedFrame);
            Assert.Equal("机械", state.LastAppliedDimStyle.Discipline);
            Assert.Equal(3.5, state.LastAppliedDimStyle.DimTextHeight);
            Assert.Equal("机械用户值", state.LastAppliedDimStyle.Fields[mechLabel]);
            Assert.Equal("simfang.ttf", state.LastAppliedDimStyle.TtfFontFile);
        }

        [Fact]
        public void StateStore_UnderExternalPack_RoundTripsForeignProfiles_AndLastAppliedDimStyle()
        {
            GbtStandardPack pack = LoadPack();
            string dataDir = Path.Combine(Path.GetTempPath(), "gbtstate-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dataDir);
            try
            {
                using (GbtPackRuntime.UsePackScope(pack))
                {
                    var store = new GbtStateStore(dataDir);

                    GbtSettings mech = GbtSettings.CreateDefault(pack);
                    mech.Fields["机械字段1"] = "ACME";
                    GbtSettings elec = BuiltinNormalized(ElectricalProfile());
                    var custom = new GbtSettings { Discipline = "某院自定义", TtfFontFile = "simhei.ttf" };
                    custom.Fields = new Dictionary<string, string>(StringComparer.Ordinal) { { "自定义字段", "x" } };

                    Assert.True(store.UpsertProfile("机械方案", mech).Success);
                    Assert.True(store.UpsertProfile("电气方案", elec).Success);
                    Assert.True(store.UpsertProfile("自定义方案", custom).Success);

                    GbtLoadResult<Dictionary<string, GbtSettings>> loaded = store.LoadProfilesDetailed();
                    Assert.True(loaded.Success, loaded.Error);
                    Assert.Equal(3, loaded.Value.Count);
                    Assert.Equal("机械", loaded.Value["机械方案"].Discipline);
                    Assert.Equal("ACME", loaded.Value["机械方案"].Fields["机械字段1"]);
                    Assert.Equal("仿宋_GB2312.ttf", loaded.Value["机械方案"].TtfFontFile);
                    Assert.Equal(GbtJson.SerializeSettings(elec), GbtJson.SerializeSettings(loaded.Value["电气方案"]));
                    Assert.Equal("某院自定义", loaded.Value["自定义方案"].Discipline);
                    Assert.Equal("x", loaded.Value["自定义方案"].Fields["自定义字段"]);
                    Assert.Equal("simhei.ttf", loaded.Value["自定义方案"].TtfFontFile);

                    // Load → save is byte-stable: nothing is re-normalized against the pack.
                    byte[] first = File.ReadAllBytes(store.ProfilesPath);
                    Assert.True(store.SaveProfiles(loaded.Value).Success);
                    Assert.Equal(first, File.ReadAllBytes(store.ProfilesPath));

                    Assert.True(store.CommitAction(GbtAction.ApplyDimStyle, elec).Success);
                    GbtSettings lastDim;
                    string err;
                    Assert.True(store.TryLoadLastAppliedDimStyle(out lastDim, out err), err);
                    Assert.Equal("电气", lastDim.Discipline);
                    Assert.Equal("hztxt.shx", lastDim.ShxFontFile);
                    Assert.Equal(3.5, lastDim.DimTextHeight);

                    GbtLoadResult<GbtPersistedState> state = store.LoadState();
                    Assert.True(state.Success, state.Error);
                    Assert.Equal("电气", state.Value.LastUiSettings.Discipline);
                }
            }
            finally
            {
                try { Directory.Delete(dataDir, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        // ------------------------------------------------------------------ R1-01: foreign disciplines survive builtin

        private const string InstituteDiscipline = "院标结构";

        /// <summary>Fixture pack that additionally declares the 院标结构 discipline (unknown to builtin-gb).</summary>
        private static GbtStandardPack LoadInstitutePack()
        {
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("disciplines.json", "{\"items\":[" + GbtPackFixture.Discipline("机械", "JX") + "," +
                    GbtPackFixture.Discipline("建筑", "JZ") + "," + GbtPackFixture.Discipline(InstituteDiscipline, "YBJG") + "]}");
                fx.SetManifestField("disciplines", "[\"机械\",\"建筑\",\"" + InstituteDiscipline + "\"]");
                GbtStandardPack pack = GbtPackIntegrationTests.LoadPack(fx);
                Assert.True(pack.HasDiscipline(InstituteDiscipline));
                return pack;
            }
        }

        private static GbtSettings InstituteProfile()
        {
            var s = new GbtSettings
            {
                Discipline = InstituteDiscipline,
                Paper = "A3",
                Landscape = false,
                Scale = 50,
                MarginLeft = 30,
                FontMode = GbtValidation.FontModeShx,
                ShxFontFile = "hztxt.shx",
                DimTextHeight = 3.5,
                DimDecimals = 3,
                AlignDimTextWithDimensionLine = true,
            };
            s.Fields[InstituteDiscipline + "字段1"] = "院标值";
            s.Fields["院标自定义"] = "自定义值";
            s.DisciplineFields = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal)
            {
                { "电气", new Dictionary<string, string>(StringComparer.Ordinal) { { BuiltinDiscipline("电气").Fields[0], "电气旧值" } } },
            };
            return s;
        }

        private static void AssertInstituteIntact(GbtSettings a, string expectedJson)
        {
            Assert.NotNull(a);
            Assert.Equal(InstituteDiscipline, a.Discipline);
            Assert.Equal("院标值", a.Fields[InstituteDiscipline + "字段1"]);
            Assert.Equal("自定义值", a.Fields["院标自定义"]);
            Assert.Equal("电气旧值", a.DisciplineFields["电气"][BuiltinDiscipline("电气").Fields[0]]);
            Assert.Equal("A3", a.Paper);
            Assert.Equal(50.0, a.Scale);
            Assert.Equal(30.0, a.MarginLeft);
            Assert.Equal(GbtValidation.FontModeShx, a.FontMode);
            Assert.Equal("hztxt.shx", a.ShxFontFile);
            Assert.Equal(3.5, a.DimTextHeight);
            Assert.Equal(3, a.DimDecimals);
            Assert.True(a.AlignDimTextWithDimensionLine);
            if (expectedJson != null) Assert.Equal(expectedJson, GbtJson.SerializeSettings(a));
        }

        [Fact]
        public void StateStore_ForeignDisciplineProfile_SurvivesBuiltinMutations_R1_01()
        {
            GbtStandardPack pack = LoadInstitutePack();
            GbtStandardPack builtin = GbtStandardPack.CreateBuiltin();
            string dataDir = Path.Combine(Path.GetTempPath(), "gbtstate-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dataDir);
            try
            {
                var store = new GbtStateStore(dataDir);
                string persistedA;

                // 1) External pack: save profile A (院标结构) and C; commit A as the applied frame.
                using (GbtPackRuntime.UsePackScope(pack))
                {
                    Assert.True(store.UpsertProfile("A", InstituteProfile()).Success);
                    Assert.True(store.UpsertProfile("C", GbtSettings.CreateDefault(pack)).Success);
                    Assert.True(store.CommitAction(GbtAction.InsertFrame, InstituteProfile()).Success);
                    GbtLoadResult<Dictionary<string, GbtSettings>> loaded = store.LoadProfilesDetailed();
                    Assert.True(loaded.Success, loaded.Error);
                    persistedA = GbtJson.SerializeSettings(loaded.Value["A"]);
                    AssertInstituteIntact(loaded.Value["A"], null);
                }

                // 2) builtin-gb: add B (机械), delete C, re-save the whole set, commit an unrelated dim style.
                using (GbtPackRuntime.UsePackScope(builtin))
                {
                    GbtLoadResult<Dictionary<string, GbtSettings>> seen = store.LoadProfilesDetailed();
                    Assert.True(seen.Success, seen.Error);
                    AssertInstituteIntact(seen.Value["A"], persistedA); // a builtin read never rewrites it to 机械

                    Assert.True(store.UpsertProfile("B", GbtSettings.CreateDefault(builtin)).Success);
                    Assert.True(store.DeleteProfile("C").Success);
                    GbtLoadResult<Dictionary<string, GbtSettings>> again = store.LoadProfilesDetailed();
                    Assert.True(again.Success, again.Error);
                    Assert.True(store.SaveProfiles(again.Value).Success);

                    Assert.True(store.CommitAction(GbtAction.ApplyDimStyle, GbtSettings.CreateDefault(builtin)).Success);
                    Assert.True(store.CommitAction(GbtAction.InsertSymbol, GbtSettings.CreateDefault(builtin)).Success);
                }
                Assert.Contains(InstituteDiscipline, File.ReadAllText(store.ProfilesPath));

                // 3) Back on the external pack: A is byte-identical, B present, C gone, the frame slot kept.
                using (GbtPackRuntime.UsePackScope(pack))
                {
                    GbtLoadResult<Dictionary<string, GbtSettings>> back = store.LoadProfilesDetailed();
                    Assert.True(back.Success, back.Error);
                    Assert.Equal(2, back.Value.Count);
                    Assert.False(back.Value.ContainsKey("C"));
                    Assert.Equal("机械", back.Value["B"].Discipline);
                    AssertInstituteIntact(back.Value["A"], persistedA);

                    GbtLoadResult<GbtPersistedState> state = store.LoadState();
                    Assert.True(state.Success, state.Error);
                    Assert.Equal(InstituteDiscipline, state.Value.LastAppliedFrame.Discipline);
                    Assert.Equal("院标值", state.Value.LastAppliedFrame.Fields[InstituteDiscipline + "字段1"]);
                    Assert.Equal("机械", state.Value.LastAppliedDimStyle.Discipline);
                }
            }
            finally
            {
                try { Directory.Delete(dataDir, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        [Fact]
        public void NormalizeForPersistence_Builtin_BlankAndKnownNames_BehaveLikeNormalize()
        {
            using (GbtPackRuntime.UsePackScope(GbtStandardPack.CreateBuiltin()))
            {
                foreach (string name in new[] { null, "", "  ", "电气", "机械" })
                {
                    var a = new GbtSettings { Discipline = name };
                    var b = new GbtSettings { Discipline = name };
                    a.Normalize();
                    b.NormalizeForPersistence();
                    Assert.Equal(GbtJson.SerializeSettings(a), GbtJson.SerializeSettings(b));
                }

                // Normalize() itself is unchanged: an unknown name still falls back under builtin-gb.
                var legacy = new GbtSettings { Discipline = InstituteDiscipline };
                legacy.Normalize();
                Assert.Equal("机械", legacy.Discipline);

                var kept = new GbtSettings { Discipline = InstituteDiscipline };
                kept.NormalizeForPersistence();
                Assert.Equal(InstituteDiscipline, kept.Discipline);
                string once = GbtJson.SerializeSettings(kept);
                kept.NormalizeForPersistence();
                Assert.Equal(once, GbtJson.SerializeSettings(kept)); // idempotent
            }
        }
    }
}
