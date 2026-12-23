using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>V15-S4b: AutoCAD COLORTHEME parsing and the two panel palettes.</summary>
    public sealed class GbtThemeModelTests
    {
        [Fact]
        public void ParseColorTheme_RecognisesZeroAndOne_AndFallsBackToDark()
        {
            object[] dark = { (short)0, 0, 0L, "0", null, 2, -1, (short)2, "bad", "", 1.0, true };
            object[] light = { (short)1, 1, 1L, (byte)1, (sbyte)1, (ushort)1, 1u, "1" };

            Assert.All(dark, raw => Assert.Equal(GbtColorTheme.Dark, GbtThemeModel.ParseColorTheme(raw)));
            Assert.All(light, raw => Assert.Equal(GbtColorTheme.Light, GbtThemeModel.ParseColorTheme(raw)));
        }

        [Fact]
        public void Palettes_UseTheSpecifiedBaseColors()
        {
            GbtThemePalette dark = GbtThemeModel.GetPalette(GbtColorTheme.Dark);
            GbtThemePalette light = GbtThemeModel.GetPalette(GbtColorTheme.Light);

            Assert.Same(dark, GbtThemeModel.GetPalette(GbtColorTheme.Dark));
            Assert.Equal(GbtColorTheme.Dark, dark.Theme);
            Assert.Equal(GbtColorTheme.Light, light.Theme);
            Assert.Equal(new[] { "#252A30", "#30363D", "#F1F3F5", "#BCC5CF", "#78BCFF", "#505A65" }, BaseColors(dark));
            Assert.Equal(new[] { "#F4F5F7", "#FFFFFF", "#20252B", "#505B66", "#075DA8", "#CBD1D8" }, BaseColors(light));
        }

        [Fact]
        public void Palettes_KeepTextReadable()
        {
            foreach (GbtColorTheme theme in new[] { GbtColorTheme.Dark, GbtColorTheme.Light })
            {
                GbtThemePalette p = GbtThemeModel.GetPalette(theme);
                foreach (GbtRgb background in new[] { p.PanelBackground, p.SurfaceBackground, p.CardBackground })
                {
                    Assert.InRange(Contrast(p.PrimaryText, background), 4.5, 21);
                    Assert.InRange(Contrast(p.SecondaryText, background), 4.5, 21);
                }
                Assert.InRange(Contrast(p.AccentText, p.Accent), 4.5, 21);
            }
        }

        private static string[] BaseColors(GbtThemePalette p)
        {
            return new[]
            {
                p.PanelBackground.ToHex(), p.SurfaceBackground.ToHex(), p.PrimaryText.ToHex(),
                p.SecondaryText.ToHex(), p.Accent.ToHex(), p.Border.ToHex(),
            };
        }

        // WCAG 2.x relative luminance contrast.
        private static double Contrast(GbtRgb a, GbtRgb b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        private static double Luminance(GbtRgb c)
        {
            return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        }

        private static double Linear(byte channel)
        {
            double v = channel / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
    }

    /// <summary>V15-S4b: panel state projection, filtering, pack refresh and working-settings isolation.</summary>
    public sealed class GbtPaletteModelTests
    {
        [Fact]
        public void Symbols_ProjectEveryCatalogSymbolInOrder()
        {
            GbtPaletteModel model = BuiltinModel();

            Assert.Equal(34, model.SymbolItems.Count);
            Assert.Equal(GbtCatalog.Symbols.Select(s => s.Key), model.SymbolItems.Select(s => s.Key));
            Assert.Equal(34, model.SymbolItems.Select(s => s.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }

        [Fact]
        public void SymbolFilter_MatchesNameKeyAndGroup_AndEmptyQueryRestores()
        {
            GbtPaletteModel model = BuiltinModel();
            GbtPaletteSymbolItem datum = Assert.Single(model.SymbolItems, s => s.Key == "datum");

            Assert.Contains(model.FilterSymbols(datum.Name), s => s.Key == "datum");
            Assert.Contains(model.FilterSymbols("  DaTuM "), s => s.Key == "datum");
            List<string> byGroup = model.FilterSymbols(datum.Group).Select(s => s.Key).ToList();
            Assert.All(model.SymbolItems.Where(s => s.Group == datum.Group), s => Assert.Contains(s.Key, byGroup));
            Assert.Empty(model.FilterSymbols("no-such-symbol"));
            Assert.Equal(34, model.FilterSymbols("").Count);
            Assert.Equal(34, model.FilterSymbols("   ").Count);
            Assert.Equal(34, model.FilterSymbols(null).Count);
        }

        [Fact]
        public void WorkingSettings_EditsNeverReachTheInputOrTheStateStore()
        {
            string dir = Path.Combine(Path.GetTempPath(), "gbtui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var store = new GbtStateStore(dir);
                GbtStoreResult saved = store.CommitAction(GbtAction.InsertFrame, BuiltinSettings());
                Assert.True(saved.Success, saved.Error);
                byte[] before = File.ReadAllBytes(store.SettingsPath);
                GbtSettings persisted = store.LoadState().Value.LastUiSettings;

                var model = new GbtPaletteModel(persisted, GbtStandardPack.CreateBuiltin());
                Assert.True(model.TrySetDiscipline("建筑"));
                Assert.True(model.TrySetPaper("A3"));
                string error;
                Assert.True(model.TrySetScale("1:50", out error), error);
                model.AlignDimText = true;

                GbtSettings working = model.CreateSettingsSnapshot();
                Assert.Equal("建筑", working.Discipline);
                Assert.Equal("A3", working.Paper);
                Assert.Equal(50.0, working.Scale);
                Assert.Equal(50.0, working.SymbolScale);
                Assert.True(working.AlignDimTextWithDimensionLine);

                Assert.Equal("机械", persisted.Discipline);
                Assert.Equal("A4", persisted.Paper);
                Assert.Equal(1.0, persisted.Scale);
                Assert.False(persisted.AlignDimTextWithDimensionLine);
                Assert.Equal(before, File.ReadAllBytes(store.SettingsPath));

                working.Paper = "A0";
                Assert.Equal("A3", model.Paper);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void Choices_RejectUnknownValues_AndKeepTextAlignment()
        {
            GbtPaletteModel model = BuiltinModel();
            model.AlignDimText = true;

            Assert.Equal(GbtCatalog.RecommendedScales.Length, model.ScaleChoices.Count);
            Assert.False(model.TrySetDiscipline("不存在"));
            Assert.False(model.TrySetPaper("Z9"));
            string error;
            Assert.False(model.TrySetScale("bad", out error));
            Assert.False(string.IsNullOrEmpty(error));
            Assert.Equal(1.0, model.Scale);

            Assert.True(model.TrySetDiscipline("结构"));
            Assert.True(model.TrySetPaper("A2"));
            Assert.True(model.AlignDimText);
        }

        [Fact]
        public void RefreshPack_ProjectsResourcesAndLayers_AndFilters()
        {
            GbtPaletteModel model = BuiltinModel();
            Assert.Empty(model.ResourceItems);

            using (GbtPackFixture fx = ResourcePack())
                model.RefreshPack(GbtPackIntegrationTests.LoadPack(fx), "synced", false, false, null, null);

            Assert.Equal(new[] { "机械", "建筑" }, model.DisciplineChoices);
            Assert.Equal(2, model.ResourceItems.Count);
            GbtPaletteResourceItem frame = Assert.Single(model.ResourceItems, r => r.IsFrame);
            Assert.Equal("mech-a3", frame.Id);
            Assert.Equal("机械A3", frame.DisplayName);
            Assert.Equal("机械", frame.Discipline);
            Assert.Equal("frames/机械A3.dwg", frame.ResourcePath);
            Assert.Equal("thumbnails/机械A3.png", frame.ThumbnailPath);
            Assert.True(frame.HasMapping);
            GbtPaletteResourceItem symbol = Assert.Single(model.ResourceItems, r => !r.IsFrame);
            Assert.Equal("yb-weld", symbol.Id);
            Assert.False(symbol.HasMapping);

            Assert.Equal("yb-weld", Assert.Single(model.FilterResources("院标")).Id);
            Assert.Equal("mech-a3", Assert.Single(model.FilterResources("MECH")).Id);
            Assert.Equal("mech-a3", Assert.Single(model.FilterResources("机械", true)).Id);
            Assert.Equal("yb-weld", Assert.Single(model.FilterResources("", false)).Id);
            Assert.Empty(model.FilterResources("mech", false));
            Assert.Equal(2, model.FilterResources("  ").Count);

            Assert.Equal(2, model.LayerItems.Count);
            Assert.All(model.LayerItems, l => Assert.True(l.IsCommon));
            Assert.Equal("STD-中心线", Assert.Single(model.FilterLayers("CENTER")).Name);
            Assert.True(model.TrySetDiscipline("建筑"));
            GbtPaletteLayerItem wall = Assert.Single(model.FilterLayers("墙"));
            Assert.False(wall.IsCommon);
            Assert.Equal(3, model.FilterLayers("std-").Count);
            Assert.Equal(3, model.FilterLayers("").Count);
        }

        [Fact]
        public void RefreshPack_InvalidatesStaleSelectionsOnly()
        {
            GbtPaletteModel model = BuiltinModel();
            Assert.True(model.SelectLayer(model.LayerItems[0].Name));
            using (GbtPackFixture fx = ResourcePack())
            {
                GbtStandardPack pack = GbtPackIntegrationTests.LoadPack(fx);
                model.RefreshPack(pack, "cache", false, false, null, null);
                Assert.Null(model.SelectedLayerName);

                Assert.False(model.SelectResource("missing", true));
                Assert.False(model.SelectResource("mech-a3", false));
                Assert.True(model.SelectResource("mech-a3", true));
                model.RefreshPack(pack, "cache", false, false, null, null);
                Assert.Equal("mech-a3", model.SelectedResourceId);
                Assert.True(model.SelectedResourceIsFrame);

                model.RefreshPack(pack.WithSnapshotRoot(fx.Root), "cache", false, false, null, null);
                Assert.Null(model.SelectedResourceId);

                Assert.True(model.SelectResource("mech-a3", true));
                fx.SetManifestField("version", "\"1.1.0\"");
                model.RefreshPack(GbtPackIntegrationTests.LoadPack(fx), "cache", false, false, null, null);
                Assert.Null(model.SelectedResourceId);
                Assert.Equal("1.1.0", model.PackStatus.VersionText);

                Assert.True(model.TrySetDiscipline("建筑"));
                Assert.True(model.SelectLayer("STD-墙体"));
                Assert.True(model.TrySetDiscipline("机械"));
                Assert.Null(model.SelectedLayerName);
            }
        }

        [Fact]
        public void RefreshPack_FallsBackOnlyWhenTheChoiceIsMissing()
        {
            GbtPaletteModel supported = BuiltinModel();
            Assert.True(supported.TrySetDiscipline("建筑"));
            supported.AlignDimText = true;
            GbtPaletteModel unsupported = BuiltinModel();
            Assert.True(unsupported.TrySetDiscipline("电气"));

            using (var fx = new GbtPackFixture())
            {
                GbtStandardPack pack = GbtPackIntegrationTests.LoadPack(fx);
                supported.RefreshPack(pack, "cache", false, false, null, null);
                unsupported.RefreshPack(pack, "cache", false, false, null, null);
            }

            Assert.Equal("建筑", supported.Discipline);
            Assert.True(supported.AlignDimText);
            Assert.Equal("机械", unsupported.Discipline);
            Assert.Contains("电气", unsupported.PackStatus.StatusText);
        }

        [Fact]
        public void RefreshPack_ReplacesAPaperThePackDoesNotOffer()
        {
            GbtPaletteModel model = BuiltinModel();
            using (var fx = new GbtPackFixture())
            {
                fx.WriteJson("disciplines.json", "{\"items\":[" +
                    GbtPackFixture.Discipline("机械", "JX", ",'framePapers':['A3']") + "," +
                    GbtPackFixture.Discipline("建筑", "JZ") + "]}");
                model.RefreshPack(GbtPackIntegrationTests.LoadPack(fx), "cache", false, false, null, null);
            }

            Assert.Equal(new[] { "A3" }, model.PaperChoices);
            Assert.Equal("A3", model.Paper);
            Assert.False(model.TrySetPaper("A4"));
        }

        [Fact]
        public void PackStatus_CoversBuiltinCachedSyncingPendingAndError()
        {
            GbtPaletteModel model = BuiltinModel();
            Assert.Equal("builtin-gb", model.PackStatus.PackId);
            Assert.Equal("builtin", model.PackStatus.SourceKind);
            Assert.True(model.PackStatus.IsBuiltin);
            Assert.Equal("内置标准包", model.PackStatus.StatusText);
            Assert.Equal("", model.PackStatus.ErrorText);

            GbtStandardPack pack;
            using (var fx = new GbtPackFixture()) pack = GbtPackIntegrationTests.LoadPack(fx);

            model.RefreshPack(pack, "cache", false, false, null, null);
            Assert.Equal("acme.std-pack", model.PackStatus.PackId);
            Assert.Equal("某设计院机械建筑标准", model.PackStatus.PackName);
            Assert.Equal("1.0.0", model.PackStatus.VersionText);
            Assert.False(model.PackStatus.IsBuiltin);
            Assert.Equal("本地缓存", model.PackStatus.StatusText);

            model.RefreshPack(pack, "cache", true, false, null, null);
            Assert.True(model.PackStatus.IsSyncRunning);
            Assert.Contains("正在同步", model.PackStatus.StatusText);

            model.RefreshPack(pack, "synced", false, true, "说明", null);
            Assert.True(model.PackStatus.HasPendingResult);
            Assert.Contains("新版本待应用", model.PackStatus.StatusText);
            Assert.Contains("说明", model.PackStatus.StatusText);

            model.RefreshPack(pack, "cache", false, false, null, "boom");
            Assert.Equal("boom", model.PackStatus.ErrorText);
            Assert.Contains("同步出错", model.PackStatus.StatusText);
        }

        private static GbtSettings BuiltinSettings()
        {
            return GbtSettings.CreateDefault(GbtStandardPack.CreateBuiltin());
        }

        private static GbtPaletteModel BuiltinModel()
        {
            return new GbtPaletteModel(null, GbtStandardPack.CreateBuiltin());
        }

        internal static GbtPackFixture ResourcePack()
        {
            var fx = new GbtPackFixture();
            fx.AddResource("frames/机械A3.dwg");
            fx.AddResource("symbols/院标焊缝.dwg");
            fx.AddResource("thumbnails/机械A3.png", GbtPackResourceTests.ValidPngBytes);
            fx.WriteJson("titleblocks.json", GbtPackFixture.J(
                "{'mappingVersion':2,'items':[{'id':'mech-a3','discipline':'机械','framePath':'frames/机械A3.dwg'," +
                "'thumbnailPath':'thumbnails/机械A3.png','priority':100,'match':{'exactNames':['YB_MECH_A3']}," +
                "'mapping':{'DrawingNo':['DWG_NO','图号']}}]," +
                "'symbols':[{'id':'yb-weld','name':'院标焊接符号','symbolPath':'symbols/院标焊缝.dwg'}]}"));
            return fx;
        }
    }

    /// <summary>V15-S4b: command whitelist, request validation and the one-shot action queue.</summary>
    public sealed class GbtUiActionTests
    {
        private const string Doc = "doc-1";
        private const string Pack = "acme.std-pack";
        private const string Snapshot = @"C:\snapshots\a";

        [Fact]
        public void EveryCommandId_MapsToItsRegisteredCommand()
        {
            var expected = new Dictionary<GbtCommandId, string>
            {
                { GbtCommandId.Panel, "GBTPANEL" }, { GbtCommandId.Ribbon, "GBTRIBBON" },
                { GbtCommandId.Frame, "GBTFRAME" }, { GbtCommandId.FrameFit, "GBTFRAMEFIT" },
                { GbtCommandId.Quick, "GBTQ" }, { GbtCommandId.Dim, "GBTDIM" },
                { GbtCommandId.Layers, "GBTLAYERS" }, { GbtCommandId.Restyle, "GBTRESTYLE" },
                { GbtCommandId.RestyleAll, "GBTRESTYLEALL" }, { GbtCommandId.Build, "GBTBUILD" },
                { GbtCommandId.Symbol, "GBTSYM" }, { GbtCommandId.Resource, "GBTRESOURCE" },
                { GbtCommandId.Map, "GBTMAP" }, { GbtCommandId.Pack, "GBTPACK" },
                { GbtCommandId.PackSync, "GBTPACKSYNC" }, { GbtCommandId.Classic, "GBT" },
                { GbtCommandId.Profiles, "GBTPRO" }, { GbtCommandId.Help, "GBTHELP" },
                { GbtCommandId.UiAction, "GBTUIACTION" },
            };

            Assert.Equal(Enum.GetValues(typeof(GbtCommandId)).Length, expected.Count);
            foreach (KeyValuePair<GbtCommandId, string> pair in expected)
            {
                Assert.Equal(pair.Value, GbtUiActions.GetCommandName(pair.Key));
                Assert.Equal(pair.Value + " ", GbtUiActions.FormatExecuteString(pair.Key));
            }
        }

        [Fact]
        public void UndefinedCommandId_IsRejected()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => GbtUiActions.GetCommandName((GbtCommandId)99));
            Assert.Throws<ArgumentOutOfRangeException>(() => GbtUiActions.FormatExecuteString((GbtCommandId)(-1)));
        }

        [Fact]
        public void Queue_HandsOutARequestExactlyOnce_AndRejectsASecondWhilePending()
        {
            var queue = new GbtPanelActionQueue();
            GbtPanelActionRequest first = FrameRequest();
            string error;

            Assert.True(queue.TryEnqueue(first, out error), error);
            Assert.False(queue.TryEnqueue(FrameRequest(), out error));
            Assert.False(string.IsNullOrEmpty(error));

            GbtPanelActionRequest taken;
            Assert.True(queue.TryConsume(Doc, null, null, out taken, out error), error);
            Assert.Same(first, taken);
            Assert.False(queue.TryConsume(Doc, null, null, out taken, out error));
            Assert.Null(taken);
            Assert.False(string.IsNullOrEmpty(error));
        }

        [Fact]
        public void Queue_DropsARequestForAnotherDocument()
        {
            var queue = new GbtPanelActionQueue();
            string error;
            GbtPanelActionRequest taken;
            Assert.True(queue.TryEnqueue(FrameRequest(), out error), error);

            Assert.False(queue.TryConsume("DOC-1", null, null, out taken, out error));
            Assert.Null(taken);
            Assert.Contains("图纸", error);
            Assert.False(queue.HasPending);
        }

        [Theory]
        [InlineData("other-pack", Snapshot)]
        [InlineData(Pack, @"C:\snapshots\b")]
        [InlineData(null, null)]
        public void Queue_DropsAnEnterpriseRequestAfterThePackChanges(string packId, string snapshotRoot)
        {
            var queue = new GbtPanelActionQueue();
            string error;
            GbtPanelActionRequest taken;
            Assert.True(queue.TryEnqueue(EnterpriseRequest(), out error), error);

            Assert.False(queue.TryConsume(Doc, packId, snapshotRoot, out taken, out error));
            Assert.Null(taken);
            Assert.Contains("标准包", error);
            Assert.False(queue.HasPending);
        }

        [Fact]
        public void Queue_AcceptsAnEnterpriseRequestForTheSameSnapshot()
        {
            var queue = new GbtPanelActionQueue();
            string error;
            GbtPanelActionRequest taken;
            Assert.True(queue.TryEnqueue(EnterpriseRequest(), out error), error);

            Assert.True(queue.TryConsume(Doc, Pack, Snapshot, out taken, out error), error);
            Assert.Equal("mech-a3", taken.ResourceId);
        }

        [Fact]
        public void Queue_ClearForDocument_OnlyClearsThatDocument()
        {
            var queue = new GbtPanelActionQueue();
            string error;
            Assert.True(queue.TryEnqueue(FrameRequest(), out error), error);

            queue.ClearForDocument("doc-2");
            Assert.True(queue.HasPending);
            queue.ClearForDocument(Doc);
            Assert.False(queue.HasPending);

            Assert.True(queue.TryEnqueue(FrameRequest(), out error), error);
            queue.Clear();
            Assert.False(queue.HasPending);
        }

        [Fact]
        public void InvalidRequests_AreRejected()
        {
            GbtSettings s = Settings();
            GbtPanelActionRequest[] invalid =
            {
                new GbtPanelActionRequest(GbtPanelActionKind.InsertFrame, " ", settings: s),
                new GbtPanelActionRequest(GbtPanelActionKind.InsertFrame, Doc),
                new GbtPanelActionRequest(GbtPanelActionKind.InsertBuiltinSymbol, Doc, settings: s),
                new GbtPanelActionRequest(GbtPanelActionKind.InsertBuiltinSymbol, Doc, settings: s, symbolKey: "nope"),
                new GbtPanelActionRequest(GbtPanelActionKind.SetCurrentLayer, Doc),
                new GbtPanelActionRequest(GbtPanelActionKind.InsertEnterpriseFrame, Doc, Pack, "1.0.0", Snapshot, s),
                new GbtPanelActionRequest(GbtPanelActionKind.InsertEnterpriseSymbol, Doc, Pack, "1.0.0", null, s,
                    resourceId: "yb-weld"),
                new GbtPanelActionRequest((GbtPanelActionKind)99, Doc, settings: s),
            };

            var queue = new GbtPanelActionQueue();
            string error;
            Assert.All(invalid, request =>
            {
                Assert.False(request.Validate(out error));
                Assert.False(string.IsNullOrEmpty(error));
                Assert.False(queue.TryEnqueue(request, out error));
            });
            Assert.False(queue.TryEnqueue(null, out error));
            Assert.False(queue.HasPending);
        }

        [Fact]
        public void ValidRequests_WithoutResources_PassValidation()
        {
            string error;
            Assert.True(new GbtPanelActionRequest(GbtPanelActionKind.SetCurrentLayer, Doc, layerName: "GBT-中心线")
                .Validate(out error), error);
            Assert.True(new GbtPanelActionRequest(GbtPanelActionKind.InsertBuiltinSymbol, Doc, settings: Settings(),
                symbolKey: "datum").Validate(out error), error);
        }

        [Fact]
        public void Request_KeepsItsOwnCopyOfTheSettings()
        {
            GbtSettings source = Settings();
            var request = new GbtPanelActionRequest(GbtPanelActionKind.InsertFrame, Doc, settings: source);

            source.Paper = "A0";
            request.Settings.Paper = "A1";

            Assert.Equal("A4", request.Settings.Paper);
        }

        [Fact]
        public void Queue_KeepsARequestOnlyWhenItsCommandWasSent()
        {
            var queue = new GbtPanelActionQueue();
            string error;

            Assert.False(queue.TryEnqueueAndDispatch(FrameRequest(),
                (out string e) => { e = "send failed"; return false; }, out error));
            Assert.Equal("send failed", error);
            Assert.False(queue.HasPending);

            Assert.Throws<InvalidOperationException>(() => queue.TryEnqueueAndDispatch(FrameRequest(),
                (out string e) => throw new InvalidOperationException("boom"), out error));
            Assert.False(queue.HasPending);

            Assert.True(queue.TryEnqueueAndDispatch(FrameRequest(),
                (out string e) => { e = null; return true; }, out error), error);
            Assert.True(queue.HasPending);
        }

        [Fact]
        public void Queue_NeverHandsOutAnExpiredRequest_AndLetsANewClickReplaceIt()
        {
            var queue = new GbtPanelActionQueue();
            var expired = new GbtPanelActionRequest(GbtPanelActionKind.InsertFrame, Doc, settings: Settings(),
                createdUtc: DateTime.UtcNow - GbtPanelActionQueue.Lifetime - TimeSpan.FromSeconds(1));
            string error;
            GbtPanelActionRequest taken;

            Assert.True(queue.TryEnqueue(expired, out error), error);
            Assert.False(queue.TryConsume(Doc, null, null, out taken, out error));
            Assert.Null(taken);
            Assert.Contains("过期", error);

            Assert.True(queue.TryEnqueue(expired, out error), error);
            GbtPanelActionRequest fresh = FrameRequest();
            Assert.True(queue.TryEnqueue(fresh, out error), error);
            Assert.True(queue.TryConsume(Doc, null, null, out taken, out error), error);
            Assert.Same(fresh, taken);
        }

        [Fact]
        public void Queue_DropsABuiltinActionAfterThePackChanges()
        {
            var queue = new GbtPanelActionQueue();
            var request = new GbtPanelActionRequest(GbtPanelActionKind.InsertFrame, Doc, GbtStandardPack.BuiltinId,
                "1.0.0", null, Settings());
            string error;
            GbtPanelActionRequest taken;

            Assert.True(queue.TryEnqueue(request, out error), error);
            Assert.False(queue.TryConsume(Doc, Pack, Snapshot, out taken, out error));
            Assert.Contains("标准包", error);

            Assert.True(queue.TryEnqueue(request, out error), error);
            Assert.True(queue.TryConsume(Doc, GbtStandardPack.BuiltinId, null, out taken, out error), error);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void SetCurrentLayer_RejectsAnEmptyName(string name)
        {
            var request = new GbtPanelActionRequest(GbtPanelActionKind.SetCurrentLayer, Doc, layerName: name);
            string error;

            Assert.False(request.Validate(out error));
            Assert.Contains("图层", error);
        }

        [Fact]
        public void FindLayer_OnlySeesCommonAndTheChosenDiscipline()
        {
            using (var fx = new GbtPackFixture())
            {
                GbtStandardPack pack = GbtPackIntegrationTests.LoadPack(fx);

                Assert.Equal("STD-墙体", GbtUiActions.FindLayer(pack, "建筑", "std-墙体").Name);
                Assert.NotNull(GbtUiActions.FindLayer(pack, "机械", "STD-粗实线"));
                Assert.Null(GbtUiActions.FindLayer(pack, "机械", "STD-墙体"));
                Assert.Null(GbtUiActions.FindLayer(pack, "建筑", "STD-不存在"));
                Assert.Null(GbtUiActions.FindLayer(pack, "建筑", " "));
                Assert.Null(GbtUiActions.FindLayer(pack, "建筑", null));
            }
        }

        [Fact]
        public void FindResource_MatchesBothKindAndId()
        {
            using (GbtPackFixture fx = GbtPaletteModelTests.ResourcePack())
            {
                GbtStandardPack pack = GbtPackIntegrationTests.LoadPack(fx);

                Assert.Equal("mech-a3", GbtUiActions.FindResource(pack, GbtResourceKind.Frame, "mech-a3").Id);
                Assert.Equal("yb-weld", GbtUiActions.FindResource(pack, GbtResourceKind.Symbol, "yb-weld").Id);
                Assert.Null(GbtUiActions.FindResource(pack, GbtResourceKind.Symbol, "mech-a3"));
                Assert.Null(GbtUiActions.FindResource(pack, GbtResourceKind.Frame, ""));
            }
        }

        [Fact]
        public void Runtime_ReportsStateChanges_EvenWhenASubscriberThrows()
        {
            using (var cache = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                var runtime = new GbtPackRuntime(new GbtPackCache(cache.Root));
                int calls = 0;
                runtime.StateChanged += () => throw new InvalidOperationException("boom");
                runtime.StateChanged += () => calls++;

                GbtPackSyncResult applied;
                Assert.False(runtime.TryApplyPendingResult(out applied));
                Assert.Equal(0, calls);

                string error;
                Assert.True(runtime.TryActivateBuiltin(out error), error);
                Assert.Equal(1, calls);

                Assert.True(runtime.BindAndSyncSource(fx.Root, TimeSpan.FromMinutes(1), CancellationToken.None).Succeeded);
                Assert.Equal(2, calls);
            }
        }

        private static GbtSettings Settings()
        {
            return GbtSettings.CreateDefault(GbtStandardPack.CreateBuiltin());
        }

        private static GbtPanelActionRequest FrameRequest()
        {
            return new GbtPanelActionRequest(GbtPanelActionKind.InsertFrame, Doc, settings: Settings());
        }

        private static GbtPanelActionRequest EnterpriseRequest()
        {
            return new GbtPanelActionRequest(GbtPanelActionKind.InsertEnterpriseFrame, Doc, Pack, "1.0.0", Snapshot,
                Settings(), resourceId: "mech-a3");
        }
    }
}
