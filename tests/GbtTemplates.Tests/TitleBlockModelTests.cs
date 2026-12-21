using System;
using System.Collections.Generic;
using Xunit;

namespace GbtTemplates.Tests
{
    public class TitleBlockModelTests
    {
        private const string Gb4 = "GB四区";
        private const string Gen = "工程通用";

        // ------------------------------------------------------------------
        // Independent expectation table (hand-written; NOT derived from the model).
        // GB四区 slot labels F01..F10 per discipline.
        // ------------------------------------------------------------------
        private static readonly string[] Std = { "设计", "校对", "审核", "审定", "设计单位", "工程名称", "图名", "图号", "比例", "日期" };
        private static readonly string[] StdCheck = { "设计", "校核", "审核", "审定", "设计单位", "工程名称", "图名", "图号", "比例", "日期" };
        private static readonly string[] Project = { "设计", "校核", "审核", "审定", "设计单位", "项目名称", "图名", "图号", "比例", "日期" };

        private static readonly Dictionary<string, string[]> ExpectedGb4 = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { "机械", new[] { "设计", "校对", "审核", "批准", "单位名称", "工程名称", "图样名称", "图样代号", "比例", "日期" } },
            { "土木", Std },
            { "建筑", Std },     // no 批准/审定 in catalog → 审定 fallback (never 批准)
            { "化工", Project }, // no 比例 in catalog → derived 比例 slot
            { "电气", Std },
            { "通用", new[] { "设计", "校对", "审核", "批准", "单位名称", "工程名称", "图名", "图号", "比例", "日期" } },
            { "结构", Std },
            { "给排水", Std },
            { "暖通空调", Std },
            { "消防", Std },
            { "市政道路", Std },
            { "桥梁", Std },
            { "隧道", Std },
            { "轨道交通", Std },
            { "水利水电", StdCheck },
            { "岩土勘察", new[] { "设计", "校核", "审核", "审定", "勘察单位", "工程名称", "图名", "图号", "比例", "日期" } },
            { "测绘", new[] { "测量", "绘图", "检查", "审定", "测绘单位", "工程名称", "图名", "图号", "比例", "日期" } },
            { "通信", Std },
            { "自控仪表", Std },
            { "电力", Std },     // no 比例 in catalog → derived 比例 slot
            { "工艺管道", StdCheck },
            { "石油天然气", Project },
            { "压力容器", new[] { "设计", "校核", "审核", "批准", "制造单位", "产品名称", "图样名称", "图样代号", "比例", "日期" } },
            { "钢结构", Std },
            { "冶金", Project },
            { "矿山", new[] { "设计", "校核", "审核", "审定", "设计单位", "矿山名称", "图名", "图号", "比例", "日期" } },
            { "环境工程", Project },
            { "园林景观", Std },
            { "室内装饰", new[] { "设计", "绘图", "审核", "审定", "设计单位", "工程名称", "图名", "图号", "比例", "日期" } },
            { "装配式", Std },
        };

        private static readonly string[] DisciplineNameFields = { "专业", "系统", "系统/专业" };

        public static IEnumerable<object[]> AllDisciplines()
        {
            foreach (DisciplineSpec d in GbtCatalog.Disciplines) yield return new object[] { d.Name };
        }

        private static string Tag(int i) { return "F" + (i + 1).ToString("00"); }

        private static GbtSettings Make(string discipline, string paper = "A3", double scale = 50, string layout = Gen)
        {
            var s = new GbtSettings { Discipline = discipline, Paper = paper, Scale = scale, TitleBlockLayout = layout };
            s.Normalize();
            return s;
        }

        /// <summary>Valid keys computed from the catalog + the independent table (not from the model).</summary>
        private static HashSet<string> ExpectedValidKeys(string discipline)
        {
            var keys = new HashSet<string>(GbtCatalog.GetDiscipline(discipline).Fields, StringComparer.Ordinal);
            foreach (string label in ExpectedGb4[discipline]) keys.Add(label);
            return keys;
        }

        private static List<TitleBlockSlot> Slots(GbtSettings s, string layout)
        {
            GbtSettings c = s.Clone();
            c.TitleBlockLayout = layout;
            return GbtTitleBlockModel.ResolveSlots(c);
        }

        // ------------------------------------------------------------------
        // GB-01 / GB-03: deterministic slots
        // ------------------------------------------------------------------

        [Fact]
        public void ExpectationTable_CoversAll30Disciplines()
        {
            Assert.Equal(30, GbtCatalog.Disciplines.Length);
            Assert.Equal(30, ExpectedGb4.Count);
            foreach (DisciplineSpec d in GbtCatalog.Disciplines) Assert.True(ExpectedGb4.ContainsKey(d.Name), d.Name);
        }

        [Theory]
        [MemberData(nameof(AllDisciplines))]
        public void Slots_Gb4_MatchIndependentTable(string discipline)
        {
            List<TitleBlockSlot> slots = Slots(Make(discipline), Gb4);
            string[] expected = ExpectedGb4[discipline];
            Assert.Equal(10, slots.Count);
            for (int i = 0; i < 10; i++)
            {
                Assert.Equal(Tag(i), slots[i].Tag);
                Assert.Equal(expected[i], slots[i].Label);
                Assert.NotNull(slots[i].Value);
                Assert.Equal(expected[i] == "比例", slots[i].IsDerivedScale);
            }
            Assert.Equal("1:50", slots[8].Value);
            Assert.Equal(expected, GbtTitleBlockModel.GetEditableFieldLabels(GbtCatalog.GetDiscipline(discipline), Gb4).ToArray());
        }

        [Theory]
        [MemberData(nameof(AllDisciplines))]
        public void Slots_Generic_AreTheCatalog12InOrder(string discipline)
        {
            DisciplineSpec d = GbtCatalog.GetDiscipline(discipline);
            List<TitleBlockSlot> slots = Slots(Make(discipline), Gen);
            Assert.Equal(12, slots.Count);
            for (int i = 0; i < 12; i++)
            {
                Assert.Equal(Tag(i), slots[i].Tag);
                Assert.Equal(d.Fields[i], slots[i].Label);
                if (d.Fields[i] == "比例") Assert.Equal("1:50", slots[i].Value);
            }
        }

        [Theory]
        [InlineData("化工")]
        [InlineData("电力")]
        public void Gb4_ScaleSlot_DerivedFromScale_ForDisciplinesWithout比例(string discipline)
        {
            GbtSettings s = Make(discipline, "A3", 50, Gb4);
            TitleBlockSlot f09 = GbtTitleBlockModel.ResolveSlots(s)[8];
            Assert.Equal("F09", f09.Tag);
            Assert.Equal("比例", f09.Label);
            Assert.Equal("1:50", f09.Value);
            Assert.True(f09.IsDerivedScale);
        }

        [Fact]
        public void Gb4_建筑_F04_Is审定_WithEmptyDefault_NeverBorrows批准()
        {
            GbtSettings s = Make("建筑", "A3", 50, Gb4);
            s.Fields["批准"] = "LEAK";
            TitleBlockSlot f04 = GbtTitleBlockModel.ResolveSlots(s)[3];
            Assert.Equal("审定", f04.Label);
            Assert.Equal("", f04.Value);
        }

        // ------------------------------------------------------------------
        // Dirty-dictionary negative controls: stale 机械 keys never leak
        // ------------------------------------------------------------------

        [Theory]
        [InlineData("化工")]
        [InlineData("测绘")]
        [InlineData("建筑")]
        public void DirtyFields_With机械Keys_DoNotLeak(string discipline)
        {
            GbtSettings s = Make(discipline, "A3", 50);
            foreach (string label in GbtCatalog.GetDiscipline("机械").Fields)
                if (!ExpectedValidKeys(discipline).Contains(label)) s.Fields[label] = "LEAK";
            s.Fields["比例"] = "1:999"; // stale scale text is never read
            s.Fields["批准"] = "LEAK";

            foreach (string layout in new[] { Gen, Gb4 })
            {
                List<TitleBlockSlot> slots = Slots(s, layout);
                HashSet<string> valid = ExpectedValidKeys(discipline);
                foreach (TitleBlockSlot slot in slots)
                {
                    Assert.True(valid.Contains(slot.Label), discipline + " slot label " + slot.Label);
                    Assert.NotEqual("LEAK", slot.Value);
                    Assert.NotEqual("1:999", slot.Value);
                }
                if (layout == Gb4) Assert.Equal(ExpectedGb4[discipline], LabelsOf(slots));
            }
        }

        private static string[] LabelsOf(List<TitleBlockSlot> slots)
        {
            var labels = new string[slots.Count];
            for (int i = 0; i < slots.Count; i++) labels[i] = slots[i].Label;
            return labels;
        }

        // ------------------------------------------------------------------
        // GB-04: discipline transitions
        // ------------------------------------------------------------------

        public static IEnumerable<object[]> AllTransitions()
        {
            foreach (DisciplineSpec a in GbtCatalog.Disciplines)
                foreach (DisciplineSpec b in GbtCatalog.Disciplines)
                    yield return new object[] { a.Name, b.Name };
        }

        [Theory]
        [MemberData(nameof(AllTransitions))]
        public void Transition_AllOrderedPairs_NoLeakage(string from, string to)
        {
            GbtSettings s = Make(from, "A3", 50);
            foreach (string label in ExpectedValidKeys(from)) s.Fields[label] = "OLD:" + from + ":" + label;

            GbtTitleBlockModel.ApplyDisciplineSwitch(s, to);

            Assert.Equal(to, s.Discipline);
            HashSet<string> valid = ExpectedValidKeys(to);
            foreach (KeyValuePair<string, string> kv in s.Fields)
            {
                Assert.True(valid.Contains(kv.Key), from + "→" + to + " stale key " + kv.Key);
                Assert.NotNull(kv.Value);
            }
            foreach (string label in valid) Assert.True(s.Fields.ContainsKey(label), from + "→" + to + " missing " + label);

            if (from != to)
            {
                foreach (KeyValuePair<string, string> kv in s.Fields)
                    Assert.False(kv.Value.StartsWith("OLD:", StringComparison.Ordinal), from + "→" + to + " leaked " + kv.Key);
                foreach (string label in DisciplineNameFields)
                    if (s.Fields.ContainsKey(label)) Assert.Equal(to, s.Fields[label]);
            }
            else
            {
                foreach (string label in valid)
                    if (label != "比例" && label != "图幅") Assert.Equal("OLD:" + from + ":" + label, s.Fields[label]);
            }
            if (s.Fields.ContainsKey("比例")) Assert.Equal("1:50", s.Fields["比例"]);
            if (s.Fields.ContainsKey("图幅")) Assert.Equal("A3", s.Fields["图幅"]);

            foreach (string layout in new[] { Gen, Gb4 })
            {
                foreach (TitleBlockSlot slot in Slots(s, layout))
                {
                    Assert.Contains(slot.Label, valid);
                    if (from != to) Assert.False(slot.Value.StartsWith("OLD:", StringComparison.Ordinal));
                }
            }

            // Snapshot of the old discipline holds only its own valid keys.
            Dictionary<string, string> snap = s.DisciplineFields[from];
            HashSet<string> fromValid = ExpectedValidKeys(from);
            foreach (string key in snap.Keys) Assert.Contains(key, fromValid);
        }

        [Fact]
        public void Sequence_机械_化工_测绘_机械_RestoresPerDisciplineValues()
        {
            GbtSettings s = Make("机械", "A3", 50);
            GbtTitleBlockModel.CaptureFieldEdits(s, Edits("设计", "张三", "工程名称", "P-机械", "批准", "批准人"));

            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "化工");
            Assert.Equal("设计", s.Fields["设计"]);          // catalog default, not 张三
            Assert.False(s.Fields.ContainsKey("工程名称"));
            Assert.False(s.Fields.ContainsKey("批准"));
            Assert.Equal("1:50", Slots(s, Gb4)[8].Value);
            GbtTitleBlockModel.CaptureFieldEdits(s, Edits("设计", "化工设计", "批准", "LEAK"));
            Assert.False(s.Fields.ContainsKey("批准"));      // invalid key edits are ignored

            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "测绘");
            Assert.False(s.Fields.ContainsKey("设计"));
            Assert.Equal(ExpectedGb4["测绘"], LabelsOf(Slots(s, Gb4)));
            foreach (TitleBlockSlot slot in Slots(s, Gb4))
            {
                Assert.NotEqual("张三", slot.Value);
                Assert.NotEqual("化工设计", slot.Value);
            }

            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "机械");
            Assert.Equal("张三", s.Fields["设计"]);
            Assert.Equal("P-机械", s.Fields["工程名称"]);
            Assert.Equal("批准人", s.Fields["批准"]);
            Assert.Equal("化工设计", s.DisciplineFields["化工"]["设计"]);
        }

        [Fact]
        public void Sequence_给排水_暖通空调_给排水_ResetsMarginsAndSystemField()
        {
            GbtSettings s = Make("给排水", "A3", 50);
            GbtTitleBlockModel.CaptureFieldEdits(s, Edits("图名", "给水平面图"));
            s.MarginLeft = 33; s.MarginTop = 12;
            s.DimTextHeight = 9;

            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "暖通空调");
            Assert.Equal("暖通空调", s.Fields["系统/专业"]);
            Assert.Equal("图名", s.Fields["图名"]);
            PaperSpec a3 = GbtCatalog.GetPaper("A3");
            Assert.Equal(a3.DefaultLeft, s.MarginLeft);
            Assert.Equal(a3.DefaultRight, s.MarginRight);
            Assert.Equal(a3.DefaultTop, s.MarginTop);
            Assert.Equal(a3.DefaultBottom, s.MarginBottom);
            DimPreset preset = GbtCatalog.GetDimPreset(GbtCatalog.GetDiscipline("暖通空调"), a3, 50);
            Assert.Equal(preset.TextHeight, s.DimTextHeight);
            Assert.Equal(preset.TextHeight, s.TitleTextHeight);
            Assert.Equal(preset.Decimals, s.DimDecimals);

            s.MarginLeft = 40;
            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "给排水");
            Assert.Equal("给排水", s.Fields["系统/专业"]);
            Assert.Equal("给水平面图", s.Fields["图名"]);
            Assert.Equal(a3.DefaultLeft, s.MarginLeft);

            s.BindingMargin = false;
            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "暖通空调", false);
            Assert.Equal(a3.DefaultLeft, s.MarginLeft); // resetMarginsToPaperDefault=false keeps margins
        }

        [Fact]
        public void Sequence_建筑_电力_建筑_Keeps审定AndDerivedScale()
        {
            GbtSettings s = Make("建筑", "A3", 50, Gb4);
            Assert.Equal("", GbtTitleBlockModel.ResolveSlots(s)[3].Value);
            GbtTitleBlockModel.CaptureFieldEdits(s, Edits("审定", "王审", "阶段", "方案"));
            Assert.Equal("王审", GbtTitleBlockModel.ResolveSlots(s)[3].Value);

            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "电力");
            List<TitleBlockSlot> slots = GbtTitleBlockModel.ResolveSlots(s);
            Assert.Equal("审定", slots[3].Label);
            Assert.NotEqual("王审", slots[3].Value);
            Assert.Equal("1:50", slots[8].Value);
            Assert.Equal("施工图", s.Fields["阶段"]);
            Assert.Equal("电力", s.Fields["专业"]);

            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "建筑");
            Assert.Equal("王审", GbtTitleBlockModel.ResolveSlots(s)[3].Value);
            Assert.Equal("方案", s.Fields["阶段"]);
            Assert.Equal("建筑", s.Fields["专业"]);
        }

        [Fact]
        public void Sequence_压力容器_矿山_压力容器_RestoresManufacturerAndApprover()
        {
            GbtSettings s = Make("压力容器", "A2", 10, Gb4);
            GbtTitleBlockModel.CaptureFieldEdits(s, Edits("制造单位", "厂A", "批准", "P", "产品名称", "储罐"));

            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "矿山");
            List<TitleBlockSlot> slots = GbtTitleBlockModel.ResolveSlots(s);
            Assert.Equal(ExpectedGb4["矿山"], LabelsOf(slots));
            foreach (TitleBlockSlot slot in slots)
            {
                Assert.NotEqual("厂A", slot.Value);
                Assert.NotEqual("P", slot.Value);
                Assert.NotEqual("储罐", slot.Value);
            }
            Assert.Equal("1:10", slots[8].Value);

            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "压力容器");
            slots = GbtTitleBlockModel.ResolveSlots(s);
            Assert.Equal("P", slots[3].Value);
            Assert.Equal("厂A", slots[4].Value);
            Assert.Equal("储罐", slots[5].Value);
        }

        [Fact]
        public void PaperAndScaleChanges_RefreshDerivedFields()
        {
            GbtSettings s = Make("机械", "A3", 1);
            GbtTitleBlockModel.ApplyPaperChange(s, "A1");
            Assert.Equal("A1", s.Paper);
            Assert.Equal("A1", s.Fields["图幅"]);
            Assert.Equal(GbtCatalog.GetPaper("A1").DefaultLeft, s.MarginLeft);

            GbtTitleBlockModel.ApplyScaleChange(s, 20);
            Assert.Equal(20.0, s.Scale);
            Assert.Equal("1:20", s.Fields["比例"]);

            GbtTitleBlockModel.ApplyBindingMarginChange(s, false);
            Assert.Equal(GbtCatalog.GetPaper("A1").NoBindingMargin, s.MarginLeft);
            Assert.Equal(GbtCatalog.GetPaper("A1").NoBindingMargin, s.MarginTop);
        }

        // ------------------------------------------------------------------
        // Layout toggle round-trip
        // ------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(AllDisciplines))]
        public void LayoutToggle_RoundTrip_PreservesAllValues(string discipline)
        {
            GbtSettings s = Make(discipline, "A3", 50, Gen);
            var edits = new List<KeyValuePair<string, string>>();
            foreach (string label in GbtCatalog.GetDiscipline(discipline).Fields)
                edits.Add(new KeyValuePair<string, string>(label, "V-" + label));
            GbtTitleBlockModel.CaptureFieldEdits(s, edits);

            GbtTitleBlockModel.ApplyLayoutChange(s, Gb4);
            List<TitleBlockSlot> gb4 = GbtTitleBlockModel.ResolveSlots(s);
            Assert.Equal(10, gb4.Count);
            GbtTitleBlockModel.CaptureFieldEdits(s, Edits(gb4[0].Label, "GB4-edit"));

            GbtTitleBlockModel.ApplyLayoutChange(s, Gen);
            List<TitleBlockSlot> gen = GbtTitleBlockModel.ResolveSlots(s);
            Assert.Equal(12, gen.Count);
            foreach (TitleBlockSlot slot in gen)
            {
                if (slot.Label == "比例") Assert.Equal("1:50", slot.Value);
                else if (slot.Label == gb4[0].Label) Assert.Equal("GB4-edit", slot.Value);
                else Assert.Equal("V-" + slot.Label, slot.Value);
            }
        }

        // ------------------------------------------------------------------
        // GB-02: block names
        // ------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(AllDisciplines))]
        public void BlockNames_AreV3_WithLayoutCode(string discipline)
        {
            DisciplineSpec d = GbtCatalog.GetDiscipline(discipline);
            GbtSettings s = Make(discipline, "A3", 1, Gen);
            s.TitleTextHeight = 3.5;
            string gen = GbtTitleBlockModel.GetTitleBlockName(s);
            Assert.Equal("GBT_TB_" + d.Code + "_A3_T35_GEN_v3", gen);

            s.TitleBlockLayout = Gb4;
            string gb4 = GbtTitleBlockModel.GetTitleBlockName(s);
            Assert.Equal("GBT_TB_" + d.Code + "_A3_T35_GB4_v3", gb4);
            Assert.Contains("_GB4_", gb4);
            Assert.EndsWith("_v3", gb4);
            Assert.DoesNotContain("_v2", gb4);
            Assert.DoesNotContain("_v2", gen);
        }

        // ------------------------------------------------------------------
        // Settings plumbing: Clone / Normalize / JSON
        // ------------------------------------------------------------------

        [Fact]
        public void Clone_DeepCopiesDisciplineFields()
        {
            GbtSettings s = Make("机械");
            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "化工");
            GbtSettings c = s.Clone();
            c.DisciplineFields["机械"]["设计"] = "changed";
            Assert.NotEqual("changed", s.DisciplineFields["机械"]["设计"]);
        }

        [Fact]
        public void Normalize_SanitizesNullDisciplineFields()
        {
            var s = new GbtSettings { DisciplineFields = null };
            s.Normalize();
            Assert.NotNull(s.DisciplineFields);

            s.DisciplineFields = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal)
            {
                { "机械", null },
                { "化工", new Dictionary<string, string>(StringComparer.Ordinal) { { "设计", "x" }, { "审定", null } } },
            };
            s.Normalize();
            Assert.False(s.DisciplineFields.ContainsKey("机械"));
            Assert.Equal("x", s.DisciplineFields["化工"]["设计"]);
            Assert.False(s.DisciplineFields["化工"].ContainsKey("审定"));
        }

        [Fact]
        public void Json_RoundTrip_PreservesDisciplineFields()
        {
            GbtSettings s = Make("给排水", "A3", 50);
            GbtTitleBlockModel.CaptureFieldEdits(s, Edits("图名", "给水平面图"));
            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "暖通空调");

            string json = GbtJson.SerializeSettings(s);
            Assert.Contains("\"DisciplineFields\"", json);
            Assert.Contains("给水平面图", json);

            GbtSettings back = GbtJson.DeserializeSettings(json);
            back.Normalize();
            Assert.Equal("给水平面图", back.DisciplineFields["给排水"]["图名"]);
            GbtTitleBlockModel.ApplyDisciplineSwitch(back, "给排水");
            Assert.Equal("给水平面图", back.Fields["图名"]);
        }

        [Fact]
        public void Json_OldV12FileWithoutDisciplineFields_Loads()
        {
            const string v12 = "{\"Discipline\":\"机械\",\"Paper\":\"A3\",\"Scale\":2,\"TitleBlockLayout\":\"GB四区\"," +
                "\"Fields\":{\"设计\":\"张三\",\"比例\":\"1:2\",\"图名\":\"旧值\"}}";
            GbtSettings s = GbtJson.DeserializeSettings(v12);
            Assert.NotNull(s);
            s.Normalize();
            Assert.NotNull(s.DisciplineFields);
            Assert.Empty(s.DisciplineFields);
            List<TitleBlockSlot> slots = GbtTitleBlockModel.ResolveSlots(s);
            Assert.Equal("张三", slots[0].Value);
            Assert.Equal("1:2", slots[8].Value);
            Assert.Equal(ExpectedGb4["机械"], LabelsOf(slots));
        }

        [Fact]
        public void Json_NullInnerDisciplineFields_AreDroppedAfterNormalize()
        {
            GbtSettings s = GbtJson.DeserializeSettings(
                "{\"Discipline\":\"化工\",\"DisciplineFields\":{\"机械\":null,\"化工\":{\"设计\":\"x\"}}}");
            s.Normalize();
            Assert.False(s.DisciplineFields.ContainsKey("机械"));
            Assert.Equal("x", s.DisciplineFields["化工"]["设计"]);
        }

        // ------------------------------------------------------------------
        // S2-R1-01: legacy (v1.x, no SettingsVersion) files carry stale keys of other disciplines
        // ------------------------------------------------------------------

        private const string Legacy建筑Body =
            "{\"Discipline\":\"建筑\",\"Paper\":\"A3\",\"Scale\":50,\"TitleBlockLayout\":\"GB四区\"," +
            "\"Fields\":{\"工程名称\":\"建筑项目\",\"设计\":\"李四\",\"审定\":\"张三\",\"批准\":\"赵六\"}}";

        private static void AssertLegacy建筑Sanitized(GbtSettings s)
        {
            Assert.NotNull(s);
            s.Normalize();
            Assert.Equal(GbtSettings.CurrentSettingsVersion, s.SettingsVersion);
            Assert.False(s.Fields.ContainsKey("批准"));
            Assert.Equal("", s.Fields["审定"]);

            List<TitleBlockSlot> slots = GbtTitleBlockModel.ResolveSlots(s);
            Assert.Equal("审定", slots[3].Label);
            Assert.Equal("", slots[3].Value);
            Assert.Equal("李四", slots[0].Value);
            Assert.Equal("建筑项目", slots[5].Value);
            AssertNoSlotValue(s, "张三", "赵六");

            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "化工");
            Assert.DoesNotContain("张三", s.DisciplineFields["建筑"].Values);
            Assert.DoesNotContain("赵六", s.DisciplineFields["建筑"].Values);
            AssertNoSlotValue(s, "张三", "赵六");

            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "建筑");
            slots = GbtTitleBlockModel.ResolveSlots(s);
            Assert.Equal("", slots[3].Value);
            Assert.Equal("李四", slots[0].Value);
            Assert.Equal("建筑项目", slots[5].Value);
            AssertNoSlotValue(s, "张三", "赵六");
        }

        private static void AssertNoSlotValue(GbtSettings s, params string[] forbidden)
        {
            foreach (string layout in new[] { Gen, Gb4 })
                foreach (TitleBlockSlot slot in Slots(s, layout))
                    Assert.DoesNotContain(slot.Value, forbidden);
        }

        [Theory]
        [InlineData("")]
        [InlineData("\"SettingsVersion\":1,")]
        public void Legacy建筑Settings_Stale审定And批准_AreStripped(string versionToken)
        {
            AssertLegacy建筑Sanitized(GbtJson.DeserializeSettings("{" + versionToken + Legacy建筑Body.Substring(1)));
        }

        [Fact]
        public void Legacy建筑Profile_Stale审定And批准_AreStripped()
        {
            Dictionary<string, GbtSettings> profiles = GbtJson.DeserializeProfiles(
                "{\"空\":null,\"旧方案\":" + Legacy建筑Body + "}");
            Assert.Single(profiles);
            AssertLegacy建筑Sanitized(profiles["旧方案"]);
        }

        [Fact]
        public void Legacy化工Settings_Stale工程名称And比例_AreStripped()
        {
            const string json = "{\"Discipline\":\"化工\",\"Paper\":\"A3\",\"Scale\":50,\"TitleBlockLayout\":\"GB四区\"," +
                "\"Fields\":{\"项目名称\":\"化工项目\",\"工程名称\":\"STALE\",\"比例\":\"1:999\",\"审定\":\"孙七\"}}";
            foreach (GbtSettings s in new[] { GbtJson.DeserializeSettings(json), GbtJson.DeserializeProfiles("{\"p\":" + json + "}")["p"] })
            {
                s.Normalize();
                Assert.False(s.Fields.ContainsKey("工程名称"));
                Assert.Equal("1:50", s.Fields["比例"]);
                List<TitleBlockSlot> slots = GbtTitleBlockModel.ResolveSlots(s);
                Assert.Equal("孙七", slots[3].Value);   // 审定 is a genuine 化工 catalog field
                Assert.Equal("化工项目", slots[5].Value);
                Assert.Equal("1:50", slots[8].Value);
                AssertNoSlotValue(s, "STALE", "1:999");
            }
        }

        private static void AssertV2建筑KeepsExplicit审定(GbtSettings s)
        {
            Assert.NotNull(s);
            s.Normalize();
            Assert.Equal("王工", GbtTitleBlockModel.ResolveSlots(s)[3].Value);

            GbtTitleBlockModel.ApplyLayoutChange(s, Gen);
            GbtTitleBlockModel.ApplyLayoutChange(s, Gb4);
            Assert.Equal("王工", GbtTitleBlockModel.ResolveSlots(s)[3].Value);

            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "化工");
            Assert.NotEqual("王工", GbtTitleBlockModel.ResolveSlots(s)[3].Value);
            GbtTitleBlockModel.ApplyDisciplineSwitch(s, "建筑");
            List<TitleBlockSlot> slots = GbtTitleBlockModel.ResolveSlots(s);
            Assert.Equal("王工", slots[3].Value);
            Assert.Equal("建筑项目", slots[5].Value);
        }

        private static GbtSettings V2建筑()
        {
            GbtSettings s = Make("建筑", "A3", 50, Gb4);
            GbtTitleBlockModel.CaptureFieldEdits(s, Edits("审定", "王工", "工程名称", "建筑项目"));
            return s;
        }

        [Fact]
        public void V2建筑Settings_Explicit审定_RoundTripsAndSurvivesToggles()
        {
            string json = GbtJson.SerializeSettings(V2建筑());
            Assert.Contains("\"SettingsVersion\"", json);
            AssertV2建筑KeepsExplicit审定(GbtJson.DeserializeSettings(json));
            AssertV2建筑KeepsExplicit审定(GbtJson.DeserializeSettings(json.Replace("\"SettingsVersion\"", "\"settingsversion\"")));
        }

        [Fact]
        public void V2建筑Profile_Explicit审定_RoundTripsAndSurvivesToggles()
        {
            var profiles = new Dictionary<string, GbtSettings>(StringComparer.Ordinal) { { "新方案", V2建筑() } };
            Dictionary<string, GbtSettings> back = GbtJson.DeserializeProfiles(GbtJson.SerializeProfiles(profiles));
            AssertV2建筑KeepsExplicit审定(back["新方案"]);
        }

        [Fact]
        public void InMemorySettings_AreCurrentVersion_AndKeepExplicit审定()
        {
            var s = new GbtSettings { Discipline = "建筑", TitleBlockLayout = Gb4 };
            Assert.Equal(GbtSettings.CurrentSettingsVersion, s.SettingsVersion);
            s.Fields["审定"] = "王工";
            s.Fields["工程名称"] = "建筑项目";
            AssertV2建筑KeepsExplicit审定(s);
            Assert.Equal(s.SettingsVersion, s.Clone().SettingsVersion);
        }

        private static List<KeyValuePair<string, string>> Edits(params string[] pairs)
        {
            var list = new List<KeyValuePair<string, string>>();
            for (int i = 0; i + 1 < pairs.Length; i += 2) list.Add(new KeyValuePair<string, string>(pairs[i], pairs[i + 1]));
            return list;
        }
    }
}
