using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace GbtTemplates.Tests
{
    public sealed class StateStoreTests : IDisposable
    {
        private readonly string _dir;

        public StateStoreTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "GBTools_Tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try
            {
                if (!Directory.Exists(_dir)) return;
                foreach (string f in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories))
                    File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(_dir, true);
            }
            catch { }
        }

        private GbtStateStore Store(int timeoutMs = 5000) { return new GbtStateStore(_dir, timeoutMs); }

        private static GbtSettings Make(string discipline, string paper, bool applyDim = true)
        {
            var s = new GbtSettings { Discipline = discipline, Paper = paper, ApplyDimStyle = applyDim };
            s.Normalize();
            return s;
        }

        private static void AssertIs(GbtSettings s, string discipline, string paper)
        {
            Assert.NotNull(s);
            Assert.Equal(discipline, s.Discipline);
            Assert.Equal(paper, s.Paper);
        }

        private GbtPersistedState Load()
        {
            GbtLoadResult<GbtPersistedState> r = Store().LoadState();
            Assert.True(r.Success, r.Error);
            return r.Value;
        }

        private void AssertSlots(string ui, string uiPaper, string frame, string framePaper, string dim, string dimPaper)
        {
            GbtPersistedState st = Load();
            AssertIs(st.LastUiSettings, ui, uiPaper);
            AssertIs(st.LastAppliedFrame, frame, framePaper);
            AssertIs(st.LastAppliedDimStyle, dim, dimPaper);
        }

        private void AssertNoTempFiles()
        {
            Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        }

        private void Commit(GbtAction action, GbtSettings s)
        {
            GbtStoreResult r = Store().CommitAction(action, s);
            Assert.True(r.Success, r.Error);
        }

        // ---------------- GB-08: drafts vs committed slots ----------------

        [Fact]
        public void Gb08_Matrix_OnlySuccessfulActionsMoveTheirOwnSlots()
        {
            // 1. ApplyAll 机械 A3 (with dim style).
            Commit(GbtAction.ApplyAll, Make("机械", "A3"));
            AssertSlots("机械", "A3", "机械", "A3", "机械", "A3");

            // 2. UI draft edited then cancelled: nothing is committed.
            GbtSettings draft = Load().LastUiSettings.Clone();
            draft.Discipline = "化工";
            draft.Paper = "A1";
            AssertSlots("机械", "A3", "机械", "A3", "机械", "A3");

            // 3. Profile loaded into the dialog, dialog cancelled: profile saved, state untouched.
            Assert.True(Store().UpsertProfile("化工A1", Make("化工", "A1")).Success);
            GbtSettings fromProfile = Store().LoadProfilesDetailed().Value["化工A1"].Clone();
            Assert.Equal("化工", fromProfile.Discipline);
            AssertSlots("机械", "A3", "机械", "A3", "机械", "A3");

            // 4. InsertSymbol with a 化工 A1 dialog: only symbol fields of the UI slot change.
            GbtSettings sym = Make("化工", "A1");
            sym.LastSymbol = "datum";
            sym.SymbolScale = 2;
            Commit(GbtAction.InsertSymbol, sym);
            AssertSlots("机械", "A3", "机械", "A3", "机械", "A3");
            Assert.Equal("datum", Load().LastUiSettings.LastSymbol);
            Assert.Equal(2.0, Load().LastUiSettings.SymbolScale);

            // 5. InsertFrame cancelled with Esc (no commit), then committed 化工 A1.
            AssertSlots("机械", "A3", "机械", "A3", "机械", "A3");
            Commit(GbtAction.InsertFrame, Make("化工", "A1"));
            AssertSlots("化工", "A1", "化工", "A1", "机械", "A3");

            // 6. ApplyAll failed (no commit), then ApplyAll 电力 A2 without dim style.
            AssertSlots("化工", "A1", "化工", "A1", "机械", "A3");
            Commit(GbtAction.ApplyAll, Make("电力", "A2", applyDim: false));
            AssertSlots("电力", "A2", "电力", "A2", "机械", "A3");

            // 7. ApplyDimStyle 建筑 A1: frame slot unchanged.
            Commit(GbtAction.ApplyDimStyle, Make("建筑", "A1"));
            AssertSlots("建筑", "A1", "电力", "A2", "建筑", "A1");

            // 8. ApplyAll 测绘 A2 with dim style.
            Commit(GbtAction.ApplyAll, Make("测绘", "A2"));
            AssertSlots("测绘", "A2", "测绘", "A2", "测绘", "A2");

            // 9. BuildAllDimStyles changes nothing.
            Commit(GbtAction.BuildAllDimStyles, Make("机械", "A4"));
            AssertSlots("测绘", "A2", "测绘", "A2", "测绘", "A2");

            GbtSettings dim;
            string error;
            Assert.True(Store().TryLoadLastAppliedDimStyle(out dim, out error), error);
            AssertIs(dim, "测绘", "A2");
            AssertNoTempFiles();
        }

        [Fact]
        public void FirstRun_DefaultsWithEmptyAppliedSlots()
        {
            GbtLoadResult<GbtPersistedState> r = Store().LoadState();
            Assert.True(r.Success);
            Assert.False(r.FileExists);
            Assert.NotNull(r.Value.LastUiSettings);
            Assert.Null(r.Value.LastAppliedFrame);
            Assert.Null(r.Value.LastAppliedDimStyle);

            GbtSettings dim;
            string error;
            Assert.False(Store().TryLoadLastAppliedDimStyle(out dim, out error));
            Assert.Null(dim);
            Assert.Equal(GbtStateStore.NoDimStyleMessage, error);

            GbtLoadResult<Dictionary<string, GbtSettings>> p = Store().LoadProfilesDetailed();
            Assert.True(p.Success);
            Assert.False(p.FileExists);
            Assert.Empty(p.Value);
            Assert.Empty(Directory.GetFiles(_dir));
        }

        // ---------------- legacy settings.json ----------------

        [Fact]
        public void LegacyV12FlatSettings_MapToAllSlots_AndAreSanitized()
        {
            const string json = "{\"Discipline\":\"建筑\",\"Paper\":\"A3\",\"Scale\":50,\"TitleBlockLayout\":\"GB四区\"," +
                "\"Fields\":{\"工程名称\":\"建筑项目\",\"设计\":\"李四\",\"审定\":\"张三\",\"批准\":\"赵六\"}}";
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            File.WriteAllBytes(Path.Combine(_dir, "settings.json"), bytes);

            GbtPersistedState st = Load();
            foreach (GbtSettings s in new[] { st.LastUiSettings, st.LastAppliedFrame, st.LastAppliedDimStyle })
            {
                AssertIs(s, "建筑", "A3");
                Assert.False(s.Fields.ContainsKey("批准"));
                Assert.Equal("", s.Fields["审定"]);
                List<TitleBlockSlot> slots = GbtTitleBlockModel.ResolveSlots(s);
                Assert.Equal("李四", slots[0].Value);
                Assert.Equal("建筑项目", slots[5].Value);
            }
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(_dir, "settings.json")));
        }

        [Fact]
        public void LegacyS2FlatSettings_KeepExplicit审定()
        {
            var s = new GbtSettings { Discipline = "建筑", Paper = "A3", Scale = 50, TitleBlockLayout = "GB四区" };
            s.Normalize();
            var edits = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("审定", "王工"),
                new KeyValuePair<string, string>("工程名称", "建筑项目"),
            };
            GbtTitleBlockModel.CaptureFieldEdits(s, edits);
            File.WriteAllText(Path.Combine(_dir, "settings.json"), GbtJson.SerializeSettings(s), new UTF8Encoding(false));

            GbtPersistedState st = Load();
            foreach (GbtSettings slot in new[] { st.LastUiSettings, st.LastAppliedFrame, st.LastAppliedDimStyle })
                Assert.Equal("王工", GbtTitleBlockModel.ResolveSlots(slot)[3].Value);
        }

        // ---------------- corrupt settings.json ----------------

        [Fact]
        public void CorruptSettings_LoadFailsUntouched_CommitBacksUpExactBytes()
        {
            string path = Path.Combine(_dir, "settings.json");
            byte[] bytes = Encoding.UTF8.GetBytes("{bad 损坏");
            File.WriteAllBytes(path, bytes);

            GbtLoadResult<GbtPersistedState> r = Store().LoadState();
            Assert.False(r.Success);
            Assert.True(r.IsCorrupt);
            Assert.True(r.FileExists);
            Assert.Equal(bytes, File.ReadAllBytes(path));

            GbtSettings dim;
            string error;
            Assert.False(Store().TryLoadLastAppliedDimStyle(out dim, out error));
            Assert.False(string.IsNullOrEmpty(error));
            Assert.Equal(bytes, File.ReadAllBytes(path));

            GbtStoreResult c = Store().CommitAction(GbtAction.ApplyAll, Make("机械", "A3"));
            Assert.True(c.Success, c.Error);
            Assert.True(c.IsCorrupt);
            Assert.NotNull(c.BackupPath);
            string[] backups = Directory.GetFiles(_dir, "settings.json.corrupt.*.bak");
            Assert.Single(backups);
            Assert.Equal(Path.GetFullPath(c.BackupPath), Path.GetFullPath(backups[0]));
            Assert.Equal(bytes, File.ReadAllBytes(backups[0]));
            AssertSlots("机械", "A3", "机械", "A3", "机械", "A3");
            AssertNoTempFiles();
        }

        [Theory]
        [InlineData("")]
        [InlineData("null")]
        [InlineData("[1,2]")]
        [InlineData("{\"StateVersion\":\"bad\"}")]
        [InlineData("{\"StateVersion\":0}")]
        [InlineData("{\"StateVersion\":3.5}")]
        [InlineData("{\"StateVersion\":null}")]
        [InlineData("{\"StateVersion\":3,\"LastAppliedFrame\":5}")]
        [InlineData("{\"StateVersion\":3,\"LastUiSettings\":[]}")]
        [InlineData("{\"StateVersion\":3,\"LastAppliedDimStyle\":{\"Scale\":\"x\"}}")]
        public void InvalidStateFiles_AreCorrupt(string json)
        {
            string path = Path.Combine(_dir, "settings.json");
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes(json));
            GbtLoadResult<GbtPersistedState> r = Store().LoadState();
            Assert.False(r.Success);
            Assert.True(r.IsCorrupt);
            Assert.Equal(Encoding.UTF8.GetBytes(json), File.ReadAllBytes(path));
        }

        [Fact]
        public void V3State_NullSlots_LoadWithDefaultUi()
        {
            File.WriteAllText(Path.Combine(_dir, "settings.json"),
                "{\"StateVersion\":3,\"LastUiSettings\":null,\"LastAppliedFrame\":null}", new UTF8Encoding(false));
            GbtPersistedState st = Load();
            Assert.NotNull(st.LastUiSettings);
            Assert.Null(st.LastAppliedFrame);
            Assert.Null(st.LastAppliedDimStyle);
        }

        // ---------------- profiles.json ----------------

        [Theory]
        [InlineData("{bad")]
        [InlineData("")]
        [InlineData("null")]
        [InlineData("[1,2]")]
        [InlineData("{\"a\": 123}")]
        [InlineData("{\"a\": {\"Scale\": \"x\"}}")]
        public void CorruptProfiles_LoadIsCorrupt_AndAllMutationsRefuse(string json)
        {
            string path = Path.Combine(_dir, "profiles.json");
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            File.WriteAllBytes(path, bytes);
            GbtStateStore store = Store();

            GbtLoadResult<Dictionary<string, GbtSettings>> r = store.LoadProfilesDetailed();
            Assert.False(r.Success);
            Assert.True(r.IsCorrupt);
            Assert.True(r.FileExists);

            var results = new[]
            {
                store.UpsertProfile("新方案", Make("机械", "A3")),
                store.DeleteProfile("a"),
                store.SaveProfiles(new Dictionary<string, GbtSettings> { { "x", Make("机械", "A3") } }),
            };
            foreach (GbtProfileMutationResult m in results)
            {
                Assert.False(m.Success);
                Assert.True(m.IsCorrupt);
                Assert.Null(m.Profiles);
                Assert.Contains(path, m.Error);
            }
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Single(Directory.GetFiles(_dir));
        }

        [Fact]
        public void Profiles_NullEntriesAreDropped()
        {
            File.WriteAllText(Path.Combine(_dir, "profiles.json"),
                "{\"空\":null,\"甲\":{\"Discipline\":\"化工\",\"Paper\":\"A1\"}}", new UTF8Encoding(false));
            GbtLoadResult<Dictionary<string, GbtSettings>> r = Store().LoadProfilesDetailed();
            Assert.True(r.Success, r.Error);
            Assert.Single(r.Value);
            AssertIs(r.Value["甲"], "化工", "A1");
        }

        [Fact]
        public void ReadOnlyProfiles_AllMutationsFail_ContentIntact()
        {
            GbtStateStore store = Store();
            Assert.True(store.UpsertProfile("基线", Make("机械", "A3")).Success);
            string path = Path.Combine(_dir, "profiles.json");
            byte[] bytes = File.ReadAllBytes(path);
            File.SetAttributes(path, FileAttributes.ReadOnly);

            Assert.False(store.UpsertProfile("新", Make("化工", "A1")).Success);
            Assert.False(store.DeleteProfile("基线").Success);
            Assert.False(store.SaveProfiles(new Dictionary<string, GbtSettings>()).Success);

            Assert.Equal(bytes, File.ReadAllBytes(path));
            AssertNoTempFiles();
            GbtLoadResult<Dictionary<string, GbtSettings>> r = store.LoadProfilesDetailed();
            Assert.True(r.Success);
            Assert.Equal(new[] { "基线" }, r.Value.Keys.ToArray());
        }

        [Fact]
        public void AtomicWrites_NoTempFiles_NoBom_UnescapedCjk()
        {
            GbtStateStore store = Store();
            Assert.True(store.CommitAction(GbtAction.ApplyAll, Make("建筑", "A1")).Success);
            Assert.True(store.CommitAction(GbtAction.InsertFrame, Make("化工", "A2")).Success);
            Assert.True(store.UpsertProfile("建筑A1", Make("建筑", "A1")).Success);
            Assert.True(store.UpsertProfile("化工A2", Make("化工", "A2")).Success);
            AssertNoTempFiles();

            foreach (string name in new[] { "settings.json", "profiles.json" })
            {
                byte[] raw = File.ReadAllBytes(Path.Combine(_dir, name));
                Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF);
                string text = Encoding.UTF8.GetString(raw);
                Assert.Contains("建筑", text);
                Assert.Contains("化工", text);
                Assert.DoesNotContain("\\u5efa", text.ToLowerInvariant());
            }
            Assert.Contains("\"StateVersion\"", File.ReadAllText(Path.Combine(_dir, "settings.json")));
        }

        [Fact]
        public void TwoInstances_SequentialMutations_Merge()
        {
            GbtStateStore a = Store(), b = Store();
            Assert.True(a.UpsertProfile("基线", Make("通用", "A4")).Success);
            Assert.True(b.UpsertProfile("机械A3", Make("机械", "A3")).Success);
            GbtProfileMutationResult last = a.UpsertProfile("建筑A1", Make("建筑", "A1"));
            Assert.True(last.Success);
            Assert.Equal(new[] { "基线", "建筑A1", "机械A3" }, last.Profiles.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());

            GbtProfileMutationResult del = b.DeleteProfile("基线");
            Assert.True(del.Success);
            Assert.Equal(2, del.Profiles.Count);
            Assert.Equal(2, a.LoadProfilesDetailed().Value.Count);
        }

        [Theory]
        [InlineData(2)]
        [InlineData(4)]
        public async Task ParallelUpserts_AreAllKept(int tasks)
        {
            const int perTask = 8;
            Task[] running = Enumerable.Range(0, tasks).Select(t => Task.Run(() =>
            {
                GbtStateStore store = Store(30000);
                for (int i = 0; i < perTask; i++)
                    Assert.True(store.UpsertProfile("T" + t + "-" + i, Make("机械", "A3")).Success);
            })).ToArray();
            await Task.WhenAll(running);

            GbtLoadResult<Dictionary<string, GbtSettings>> r = Store().LoadProfilesDetailed();
            Assert.True(r.Success, r.Error);
            Assert.Equal(tasks * perTask, r.Value.Count);
            AssertNoTempFiles();
        }

        [Fact]
        public async Task ConcurrentCommits_FrameAndDimStyle_BothSlotsKept()
        {
            for (int iteration = 0; iteration < 5; iteration++)
            {
                File.Delete(Path.Combine(_dir, "settings.json"));
                using (var gate = new ManualResetEventSlim(false))
                {
                    Task<GbtStoreResult> frame = Task.Run(() =>
                    {
                        gate.Wait();
                        return Store(30000).CommitAction(GbtAction.InsertFrame, Make("化工", "A2"));
                    });
                    Task<GbtStoreResult> dim = Task.Run(() =>
                    {
                        gate.Wait();
                        return Store(30000).CommitAction(GbtAction.ApplyDimStyle, Make("建筑", "A1"));
                    });
                    gate.Set();
                    GbtStoreResult frameRes = await frame;
                    GbtStoreResult dimRes = await dim;
                    Assert.True(frameRes.Success, frameRes.Error);
                    Assert.True(dimRes.Success, dimRes.Error);
                }
                GbtPersistedState st = Load();
                AssertIs(st.LastAppliedFrame, "化工", "A2");
                AssertIs(st.LastAppliedDimStyle, "建筑", "A1");
            }
            AssertNoTempFiles();
        }

        // ---------------- S3-R1 regressions (public store APIs only) ----------------

        private static readonly byte[] Bom = { 0xEF, 0xBB, 0xBF };

        private static byte[] Concat(byte[] a, byte[] b)
        {
            var r = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, r, 0, a.Length);
            Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
            return r;
        }

        /// <summary>Corrupt settings.json: load refuses, no dimstyle target, bytes untouched, commit backs up exact bytes.</summary>
        private void AssertCorruptSettingsLifecycle(byte[] bytes)
        {
            string path = Path.Combine(_dir, "settings.json");
            File.WriteAllBytes(path, bytes);

            GbtLoadResult<GbtPersistedState> r = Store().LoadState();
            Assert.False(r.Success);
            Assert.True(r.IsCorrupt, r.Error);
            Assert.True(r.FileExists);
            Assert.Equal(bytes, File.ReadAllBytes(path));

            GbtSettings dim;
            string error;
            Assert.False(Store().TryLoadLastAppliedDimStyle(out dim, out error));
            Assert.Null(dim);
            Assert.False(string.IsNullOrEmpty(error));
            Assert.Equal(bytes, File.ReadAllBytes(path));

            GbtStoreResult c = Store().CommitAction(GbtAction.InsertFrame, Make("化工", "A2"));
            Assert.True(c.Success, c.Error);
            Assert.True(c.IsCorrupt);
            string[] backups = Directory.GetFiles(_dir, "settings.json.corrupt.*.bak");
            Assert.Single(backups);
            Assert.Equal(bytes, File.ReadAllBytes(backups[0]));

            // The new state starts clean: nothing is fabricated from the corrupt file.
            GbtPersistedState st = Load();
            AssertIs(st.LastAppliedFrame, "化工", "A2");
            Assert.Null(st.LastAppliedDimStyle);
            Assert.False(Store().TryLoadLastAppliedDimStyle(out dim, out error));
            Assert.Equal(GbtStateStore.NoDimStyleMessage, error);
            AssertNoTempFiles();
        }

        /// <summary>Corrupt profiles.json: load is corrupt and every mutation refuses without touching the bytes.</summary>
        private void AssertCorruptProfilesRefused(byte[] bytes)
        {
            string path = Path.Combine(_dir, "profiles.json");
            File.WriteAllBytes(path, bytes);
            GbtStateStore store = Store();

            GbtLoadResult<Dictionary<string, GbtSettings>> r = store.LoadProfilesDetailed();
            Assert.False(r.Success);
            Assert.True(r.IsCorrupt, r.Error);
            Assert.True(r.FileExists);

            var results = new[]
            {
                store.UpsertProfile("A", Make("机械", "A3")),
                store.DeleteProfile("A"),
                store.SaveProfiles(new Dictionary<string, GbtSettings> { { "B", Make("建筑", "A1") } }),
            };
            foreach (GbtProfileMutationResult m in results)
            {
                Assert.False(m.Success);
                Assert.True(m.IsCorrupt, m.Error);
                Assert.Null(m.Profiles);
            }
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Single(Directory.GetFiles(_dir));
        }

        // S3-R1-01: versionless files are migrated only when they really are legacy flat settings.
        [Theory]
        [InlineData("{}")]
        [InlineData("{\"foo\":\"bar\"}")]
        [InlineData("{\"LastUiSettings\":{},\"LastAppliedDimStyle\":null}")]
        [InlineData("{\"LastAppliedFrame\":{\"Discipline\":\"机械\"}}")]
        [InlineData("{\"Discipline\":\"机械\",\"LastUiSettings\":{}}")]
        [InlineData("{\"Discipline\":\"机械\",\"lastapplieddimstyle\":null}")]
        public void R1_01_VersionlessNonLegacySettings_AreCorrupt(string json)
        {
            AssertCorruptSettingsLifecycle(Encoding.UTF8.GetBytes(json));
        }

        [Fact]
        public void R1_01_LegacyKeysAreCaseInsensitive()
        {
            File.WriteAllText(Path.Combine(_dir, "settings.json"), "{\"discipline\":\"化工\",\"PAPER\":\"A1\"}", new UTF8Encoding(false));
            AssertSlots("化工", "A1", "化工", "A1", "化工", "A1");
        }

        // S3-R1-02: invalid UTF-8 is corruption, never U+FFFD.
        [Fact]
        public void R1_02_InvalidUtf8Profiles_AreCorrupt_AndMutationsRefuse()
        {
            AssertCorruptProfilesRefused(new byte[] { 0x7B, 0x22, 0xFF, 0x22, 0x3A, 0x7B, 0x7D, 0x7D });
        }

        [Fact]
        public void R1_02_InvalidUtf8Settings_AreCorrupt_AndBackedUpExactly()
        {
            AssertCorruptSettingsLifecycle(new byte[]
            {
                0x7B, 0x22, 0x44, 0x69, 0x73, 0x63, 0x69, 0x70, 0x6C, 0x69, 0x6E, 0x65, 0x22, 0x3A, 0x22, 0xFF, 0x22, 0x7D,
            });
        }

        [Fact]
        public void R1_02_TruncatedMultiByteSequence_IsCorrupt()
        {
            byte[] json = Encoding.UTF8.GetBytes("{\"Discipline\":\"机械\"}");
            byte[] truncated = new byte[json.Length - 1];
            // Drop the last byte of 械 (3-byte sequence ending just before the closing quote).
            int quote = json.Length - 2;
            Buffer.BlockCopy(json, 0, truncated, 0, quote - 1);
            Buffer.BlockCopy(json, quote, truncated, quote - 1, 2);
            AssertCorruptSettingsLifecycle(truncated);
        }

        [Fact]
        public void R1_02_Utf8WithAndWithoutBom_LoadCleanly()
        {
            byte[] settings = Encoding.UTF8.GetBytes("{\"Discipline\":\"化工\",\"Paper\":\"A1\"}");
            byte[] profiles = Encoding.UTF8.GetBytes("{\"甲方案\":{\"Discipline\":\"建筑\",\"Paper\":\"A3\"}}");
            foreach (bool bom in new[] { true, false })
            {
                File.WriteAllBytes(Path.Combine(_dir, "settings.json"), bom ? Concat(Bom, settings) : settings);
                File.WriteAllBytes(Path.Combine(_dir, "profiles.json"), bom ? Concat(Bom, profiles) : profiles);

                AssertSlots("化工", "A1", "化工", "A1", "化工", "A1");
                GbtLoadResult<Dictionary<string, GbtSettings>> p = Store().LoadProfilesDetailed();
                Assert.True(p.Success, p.Error);
                AssertIs(p.Value["甲方案"], "建筑", "A3");
            }

            // A BOM file stays mutable and is rewritten without a BOM.
            File.WriteAllBytes(Path.Combine(_dir, "profiles.json"), Concat(Bom, profiles));
            GbtProfileMutationResult m = Store().UpsertProfile("乙方案", Make("机械", "A4"));
            Assert.True(m.Success, m.Error);
            Assert.Equal(2, m.Profiles.Count);
            byte[] raw = File.ReadAllBytes(Path.Combine(_dir, "profiles.json"));
            Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF);
        }

        // S3-R1-03: identical strict RFC 8259 acceptance on net48 and net8.
        [Theory]
        [InlineData("{A:{Scale:2}}")]
        [InlineData("{'A':{'Scale':2}}")]
        [InlineData("{\"A\":{\"Scale\":2,}}")]
        [InlineData("{\"A\":{\"Scale\":2}, }")]
        [InlineData("/* comment */{\"A\":{\"Scale\":2}}")]
        [InlineData("{\"A\":{\"Scale\":2}} // comment")]
        [InlineData("{\"Discipline\":\"机械\",\"Scale\":01}")]
        [InlineData("{\"Discipline\":\"机械\",\"Scale\":2} trailing")]
        [InlineData("{\"Discipline\":\"机械\",\"Scale\":+1}")]
        [InlineData("{\"Discipline\":\"机械\",\"Scale\":.5}")]
        [InlineData("{\"Discipline\":\"机械\",\"Scale\":1.}")]
        [InlineData("{\"Discipline\":\"机械\",\"Scale\":1e}")]
        [InlineData("{\"Discipline\":\"机械\",\"Scale\":NaN}")]
        [InlineData("{\"Discipline\":\"机械\",\"Scale\":Infinity}")]
        [InlineData("{\"Discipline\":\"机械\",\"Scale\":-}")]
        [InlineData("{\"Discipline\":\"机\u0001械\"}")]
        [InlineData("{\"Discipline\":\"机械\\x\"}")]
        [InlineData("{\"Discipline\":\"机械\\u12\"}")]
        [InlineData("{\"Discipline\":\"机械\"")]
        [InlineData("{\"Discipline\" \"机械\"}")]
        [InlineData("{\"Discipline\":\"机械\"}{}")]
        [InlineData("{\"Discipline\":True}")]
        public void R1_03_NonRfc8259Json_IsCorrupt_ForProfilesAndSettings(string json)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            AssertCorruptProfilesRefused(bytes);
            AssertCorruptSettingsLifecycle(bytes);
        }

        [Fact]
        public void R1_03_NestingDeeperThan64_IsCorrupt()
        {
            string json = "{\"Discipline\":\"机械\",\"x\":" + new string('[', 100) + new string(']', 100) + "}";
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            AssertCorruptProfilesRefused(bytes);
            AssertCorruptSettingsLifecycle(bytes);
        }

        [Fact]
        public void R1_03_ValidRfc8259Json_LoadsIdentically()
        {
            const string profiles = @"{
  ""甲 \""引号\"" \\ 方案"": {
    ""SettingsVersion"": 2, ""Discipline"": ""化工"", ""Paper"": ""A1"",
    ""Scale"": 2.5, ""MarginRight"": 1.25E+1, ""MarginTop"": -1, ""SymbolScale"": 4e0,
    ""LastSymbol"": ""\/Date(123)\/"", ""Unknown"": [1, -2.5e-3, true, null, {""k"": []}],
    ""Fields"": { ""图名"": ""第一行\n第二行 \u5316\u5de5 \/ \t\""\\"" }
  },
  ""乙"": { ""discipline"": ""建筑"", ""DISCIPLINE"": ""化工"", ""Paper"": ""A3"" }
}";
            File.WriteAllText(Path.Combine(_dir, "profiles.json"), profiles, new UTF8Encoding(false));
            GbtLoadResult<Dictionary<string, GbtSettings>> r = Store().LoadProfilesDetailed();
            Assert.True(r.Success, r.Error);
            Assert.Equal(2, r.Value.Count);

            GbtSettings a = r.Value["甲 \"引号\" \\ 方案"];
            AssertIs(a, "化工", "A1");
            Assert.Equal(2.5, a.Scale);
            Assert.Equal(12.5, a.MarginRight);
            Assert.Equal(0.0, a.MarginTop);
            Assert.Equal(4.0, a.SymbolScale);
            Assert.Equal("/Date(123)/", a.LastSymbol);
            Assert.Equal("第一行\n第二行 化工 / \t\"\\", a.Fields["图名"]);
            // Case-insensitive duplicate keys: the last one wins (System.Text.Json semantics).
            AssertIs(r.Value["乙"], "化工", "A3");

            const string settings = "{\"StateVersion\":3,\"LastUiSettings\":{\"Discipline\":\"测绘\",\"Paper\":\"A2\",\"Scale\":-0.5e1}," +
                "\"LastAppliedFrame\":{\"Discipline\":\"电力\",\"Paper\":\"A1\",\"Scale\":1.5E2}," +
                "\"LastAppliedDimStyle\":{\"Discipline\":\"建筑\",\"Paper\":\"A3\",\"Scale\":100}}";
            File.WriteAllText(Path.Combine(_dir, "settings.json"), settings, new UTF8Encoding(false));
            AssertSlots("测绘", "A2", "电力", "A1", "建筑", "A3");
            GbtPersistedState st = Load();
            Assert.Equal(1.0, st.LastUiSettings.Scale);
            Assert.Equal(150.0, st.LastAppliedFrame.Scale);
            Assert.Equal(100.0, st.LastAppliedDimStyle.Scale);
        }

        // ---------------- lock ----------------

        [Fact]
        public void LockName_IsStableAcrossCaseAndTrailingSeparator()
        {
            string a = new GbtStateStore(_dir).LockName;
            Assert.Equal(a, new GbtStateStore(_dir.ToLowerInvariant() + Path.DirectorySeparatorChar).LockName);
            Assert.StartsWith("Local\\GBTools_Store_", a);
            Assert.NotEqual(a, new GbtStateStore(_dir + "_other").LockName);
        }

        [Fact]
        public void LockTimeout_FailsWithoutWriting()
        {
            GbtStateStore store = Store(100);
            using (var held = new ManualResetEventSlim(false))
            using (var release = new ManualResetEventSlim(false))
            {
                var holder = new Thread(() =>
                {
                    using (var m = new Mutex(false, store.LockName))
                    {
                        m.WaitOne();
                        held.Set();
                        release.Wait();
                        m.ReleaseMutex();
                    }
                });
                holder.Start();
                held.Wait();
                try
                {
                    Assert.False(store.LoadState().Success);
                    Assert.False(store.CommitAction(GbtAction.ApplyAll, Make("机械", "A3")).Success);
                    Assert.False(store.UpsertProfile("x", Make("机械", "A3")).Success);
                }
                finally
                {
                    release.Set();
                    holder.Join();
                }
            }
            Assert.Empty(Directory.GetFiles(_dir));
            Assert.True(Store().CommitAction(GbtAction.ApplyAll, Make("机械", "A3")).Success);
        }

        // ---------------- V14-S4: InitializeLayers + legacy font/align defaults ----------------

        [Fact]
        public void S4_InitializeLayers_FirstRun_ChangesNoSlot()
        {
            GbtSettings committed = Make("建筑", "A1");
            committed.AlignDimTextWithDimensionLine = true;
            committed.FontMode = "SHX";

            GbtPersistedState next = GbtPersistedState.ApplyCommittedAction(null, GbtAction.InitializeLayers, committed);
            Assert.Null(next.LastAppliedFrame);
            Assert.Null(next.LastAppliedDimStyle);
            Assert.Equal(GbtJson.SerializeSettings(GbtSettings.CreateDefault()), GbtJson.SerializeSettings(next.LastUiSettings));
            Assert.Equal(GbtPersistedState.CurrentStateVersion, next.StateVersion);
        }

        [Fact]
        public void S4_InitializeLayers_AfterApplyAll_ChangesNoSlot()
        {
            GbtSettings applied = Make("测绘", "A2");
            applied.AlignDimTextWithDimensionLine = true;
            applied.FontMode = "SHX";
            applied.BigFontFile = "hztxt.shx";
            Commit(GbtAction.ApplyAll, applied);
            string before = GbtJson.SerializeState(Load());

            GbtSettings other = Make("机械", "A4");
            other.TtfFontFile = "simhei.ttf";
            Commit(GbtAction.InitializeLayers, other);

            Assert.Equal(before, GbtJson.SerializeState(Load()));
            AssertSlots("测绘", "A2", "测绘", "A2", "测绘", "A2");
            GbtPersistedState st = Load();
            Assert.True(st.LastUiSettings.AlignDimTextWithDimensionLine);
            Assert.Equal("SHX", st.LastAppliedDimStyle.FontMode);
            Assert.Equal("hztxt.shx", st.LastAppliedFrame.BigFontFile);
            Assert.Equal("simfang.ttf", st.LastUiSettings.TtfFontFile);
            AssertNoTempFiles();
        }

        [Fact]
        public void S4_InitializeLayers_PureFunction_KeepsAllThreeSlots()
        {
            var current = new GbtPersistedState
            {
                LastUiSettings = Make("化工", "A1"),
                LastAppliedFrame = Make("电力", "A2"),
                LastAppliedDimStyle = Make("建筑", "A3"),
            };
            string before = GbtJson.SerializeState(current);
            GbtPersistedState next = GbtPersistedState.ApplyCommittedAction(current, GbtAction.InitializeLayers, Make("机械", "A4"));
            Assert.Equal(before, GbtJson.SerializeState(next));
            Assert.Equal(before, GbtJson.SerializeState(current)); // input not mutated
        }

        private static void AssertS4Defaults(GbtSettings s)
        {
            Assert.NotNull(s);
            Assert.False(s.AlignDimTextWithDimensionLine);
            Assert.Equal("TTF", s.FontMode);
            Assert.Equal("simfang.ttf", s.TtfFontFile);
            Assert.Equal("simplex.shx", s.ShxFontFile);
            Assert.Equal("gbcbig.shx", s.BigFontFile);
        }

        [Fact]
        public void S4_LegacyV12FlatFile_GetsFontAndAlignDefaults()
        {
            File.WriteAllText(Store().SettingsPath, "{\"Discipline\":\"机械\",\"Paper\":\"A3\",\"Scale\":1}", new UTF8Encoding(false));
            GbtPersistedState st = Load();
            AssertS4Defaults(st.LastUiSettings);
            AssertS4Defaults(st.LastAppliedFrame);
            AssertS4Defaults(st.LastAppliedDimStyle);
        }

        [Fact]
        public void S4_LegacyV13StateFile_GetsFontAndAlignDefaults()
        {
            string v13 = "{\"StateVersion\":3," +
                "\"LastUiSettings\":{\"SettingsVersion\":2,\"Discipline\":\"建筑\",\"Paper\":\"A1\"}," +
                "\"LastAppliedFrame\":{\"SettingsVersion\":2,\"Discipline\":\"建筑\",\"Paper\":\"A1\"}," +
                "\"LastAppliedDimStyle\":{\"SettingsVersion\":2,\"Discipline\":\"建筑\",\"Paper\":\"A1\",\"DimSuppressTrailingZeros\":false}}";
            File.WriteAllText(Store().SettingsPath, v13, new UTF8Encoding(false));
            GbtPersistedState st = Load();
            AssertS4Defaults(st.LastUiSettings);
            AssertS4Defaults(st.LastAppliedFrame);
            AssertS4Defaults(st.LastAppliedDimStyle);
            Assert.False(st.LastAppliedDimStyle.DimSuppressTrailingZeros);

            GbtSettings dim;
            string error;
            Assert.True(Store().TryLoadLastAppliedDimStyle(out dim, out error), error);
            AssertS4Defaults(dim);
        }
    }
}
