using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Xunit;

namespace GbtTemplates.Tests
{
    /// <summary>V15-S4d: the WPF panel view, driven on an STA thread without a window or a CAD host.</summary>
    public sealed class GbtPaletteViewTests
    {
        private const int SymbolTab = 0, ResourceTab = 1, LayerTab = 2;

        [Fact]
        public void ThemeSwitch_UpdatesLocalBrushes_AndKeepsPanelState()
        {
            RunSta(() =>
            {
                GbtPaletteView view = CreateView(GbtStandardPack.CreateBuiltin());
                view.DisciplineBox.SelectedItem = "建筑";
                view.SearchText = "weld";
                Assert.True(view.SelectItemForTest("weld"));
                AssertPanelColor(view, Color.FromRgb(0x25, 0x2A, 0x30));

                view.ApplyTheme(GbtColorTheme.Light);
                Layout(view);
                Assert.Equal(GbtColorTheme.Light, view.CurrentTheme);
                AssertPanelColor(view, Color.FromRgb(0xF4, 0xF5, 0xF7));

                view.ApplyTheme(GbtColorTheme.Dark);
                Layout(view);
                AssertPanelColor(view, Color.FromRgb(0x25, 0x2A, 0x30));

                Assert.Equal("weld", view.SearchText);
                Assert.Equal("weld", view.SelectedItemKey);
                Assert.Equal(SymbolTab, view.ActiveTab);
                Assert.Equal("建筑", view.Model.Discipline);
                Assert.Equal("建筑", view.DisciplineBox.SelectedItem);
            });
        }

        [Fact]
        public void Symbols_ListEveryBuiltin_AndSearchFiltersAndRestores()
        {
            RunSta(() =>
            {
                GbtPaletteView view = CreateView(GbtStandardPack.CreateBuiltin());
                Assert.Equal(34, view.VisibleItemCount);
                Assert.True(view.SelectItemForTest("datum"));

                view.SearchText = "weld";
                Assert.Equal(1, view.VisibleItemCount);
                Assert.Null(view.SelectedItemKey);
                Assert.False(view.TriggerActionForTest("Primary"));

                view.SearchText = "消火栓";
                Assert.Equal(1, view.VisibleItemCount);

                view.SearchText = "no-such-symbol";
                Assert.Equal(0, view.VisibleItemCount);

                view.SearchText = "";
                Assert.Equal(34, view.VisibleItemCount);
                Assert.Equal("datum", view.SelectedItemKey);

                view.SearchText = "消火栓";
                Assert.False(view.SelectItemForTest("weld"));
                Assert.True(view.SelectItemForTest("hydrant"));
            });
        }

        [Fact]
        public void Combos_EditTheModel()
        {
            RunSta(() =>
            {
                GbtPaletteView view = CreateView(GbtStandardPack.CreateBuiltin());
                Assert.Equal(0, view.AlignBox.SelectedIndex);
                Assert.False(view.Model.AlignDimText);

                view.AlignBox.SelectedIndex = 1;
                view.PaperBox.SelectedItem = "A3";
                view.ScaleBox.SelectedItem = "1:50";

                Assert.Equal("A3", view.Model.Paper);
                Assert.Equal(50.0, view.Model.Scale);
                Assert.True(view.Model.AlignDimText);
                Assert.Equal(1, view.AlignBox.SelectedIndex);
            });
        }

        [Fact]
        public void LayerTab_FollowsDiscipline_WithoutWritingState()
        {
            using (var dir = new GbtTempCacheDir())
            using (var fx = new GbtPackFixture())
            {
                Directory.CreateDirectory(dir.Root);
                var store = new GbtStateStore(dir.Root);
                GbtStoreResult saved = store.CommitAction(GbtAction.InsertFrame,
                    GbtSettings.CreateDefault(GbtStandardPack.CreateBuiltin()));
                Assert.True(saved.Success, saved.Error);
                byte[] before = File.ReadAllBytes(store.SettingsPath);
                string[] filesBefore = Directory.GetFiles(dir.Root, "*", SearchOption.AllDirectories);
                GbtSettings persisted = store.LoadState().Value.LastUiSettings;
                GbtStandardPack pack = GbtPackIntegrationTests.LoadPack(fx);

                RunSta(() =>
                {
                    var view = new GbtPaletteView(new GbtPaletteModel(persisted, pack), pack, GbtColorTheme.Dark);
                    Layout(view);
                    view.ActiveTab = LayerTab;
                    Assert.Equal(2, view.VisibleItemCount);

                    view.DisciplineBox.SelectedItem = "建筑";
                    Assert.Equal(3, view.VisibleItemCount);
                    view.SearchText = "墙";
                    Assert.Equal(1, view.VisibleItemCount);
                    Assert.True(view.SelectItemForTest("STD-墙体"));

                    view.SearchText = "";
                    view.DisciplineBox.SelectedItem = "机械";
                    Assert.Equal(2, view.VisibleItemCount);
                    Assert.Null(view.SelectedItemKey);
                });

                Assert.Equal("机械", persisted.Discipline);
                Assert.Equal(before, File.ReadAllBytes(store.SettingsPath));
                Assert.Equal(filesBefore, Directory.GetFiles(dir.Root, "*", SearchOption.AllDirectories));
            }
        }

        [Fact]
        public void Buttons_RaiseTheMatchingEvents()
        {
            RunSta(() =>
            {
                GbtPaletteView view = CreateView(GbtStandardPack.CreateBuiltin());
                var commands = new List<GbtCommandId>();
                var actions = new List<string>();
                view.CommandRequested += commands.Add;
                view.PanelActionRequested += (kind, key) => actions.Add(kind + ":" + key);

                foreach (string name in new[] { "Classic", "PackSync", "Pack", "Map", "Help" })
                    Assert.True(view.TriggerActionForTest(name), name);
                Assert.Equal(new[]
                {
                    GbtCommandId.Classic, GbtCommandId.PackSync, GbtCommandId.Pack, GbtCommandId.Map, GbtCommandId.Help,
                }, commands);

                foreach (string name in new[] { "InsertFrame", "BoxFitFrame", "InitializeLayers", "RestyleSelection" })
                    Assert.True(view.TriggerActionForTest(name), name);
                Assert.False(view.TriggerActionForTest("Primary"));
                Assert.False(view.TriggerActionForTest("NoSuchButton"));

                Assert.True(view.SelectItemForTest("datum"));
                Assert.True(view.TriggerActionForTest("Primary"));
                view.ActiveTab = LayerTab;
                string layer = view.Model.LayerItems[0].Name;
                Assert.True(view.SelectItemForTest(layer));
                Assert.True(view.TriggerActionForTest("Primary"));

                Assert.Equal(new[]
                {
                    "InsertFrame:", "BoxFitFrame:", "InitializeLayers:", "RestyleSelection:",
                    "InsertBuiltinSymbol:datum", "SetCurrentLayer:" + layer,
                }, actions);
            });
        }

        [Fact]
        public void Enterprise_ValidThumbnail_LoadsWithoutLockingTheFile()
        {
            using (var dir = new GbtTempCacheDir())
            using (GbtPackFixture fx = ResourcePack(GbtPackResourceTests.ValidPngBytes))
            {
                GbtStandardPack pack = GbtPackCacheTests.SyncOk(new GbtPackCache(dir.Root), fx).Pack;
                string file = Path.Combine(pack.SnapshotRoot, "thumbnails", "机械A3.png");

                RunSta(() =>
                {
                    GbtPaletteView view = CreateView(pack);
                    view.ActiveTab = ResourceTab;
                    Assert.Equal(2, view.VisibleItemCount);
                    Assert.True(view.SelectItemForTest("mech-a3"));
                    Layout(view);
                    Assert.True(view.ThumbnailLoaded);
                    Assert.False(view.ThumbnailFallbackShown);

                    using (var exclusive = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                        Assert.Equal(GbtPackResourceTests.ValidPngBytes.Length, exclusive.Length);
                    File.Delete(file);
                    Assert.False(File.Exists(file));
                });
            }
        }

        [Fact]
        public void Enterprise_DamagedOrMissingThumbnail_ShowsFallback()
        {
            byte[] truncated = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5, 6, 7, 8 };

            AssertFallback(truncated, false);
            AssertFallback(Encoding.ASCII.GetBytes("NOT-A-PNG-PAYLOAD"), false);
            AssertFallback(GbtPackResourceTests.ValidPngBytes, true);
        }

        [Fact]
        public void Enterprise_SelectionDrivesPreviewAndEvents_AcrossDisciplineAndPackChanges()
        {
            using (var dir = new GbtTempCacheDir())
            using (GbtPackFixture fx = ResourcePack(GbtPackResourceTests.ValidPngBytes))
            {
                GbtStandardPack pack = GbtPackCacheTests.SyncOk(new GbtPackCache(dir.Root), fx).Pack;

                RunSta(() =>
                {
                    GbtPaletteView view = CreateView(pack);
                    var actions = new List<string>();
                    view.PanelActionRequested += (kind, key) => actions.Add(kind + ":" + key);
                    view.ActiveTab = ResourceTab;

                    Assert.True(view.SelectItemForTest("yb-weld"));
                    Assert.True(view.ThumbnailFallbackShown);
                    Assert.True(view.TriggerActionForTest("Primary"));
                    Assert.True(view.SelectItemForTest("mech-a3"));
                    Assert.True(view.ThumbnailLoaded);
                    Assert.True(view.TriggerActionForTest("Primary"));
                    Assert.Equal(new[] { "InsertEnterpriseSymbol:yb-weld", "InsertEnterpriseFrame:mech-a3" }, actions);

                    view.DisciplineBox.SelectedItem = "建筑";
                    Assert.Equal(1, view.VisibleItemCount);
                    Assert.Null(view.SelectedItemKey);
                    Assert.False(view.ThumbnailLoaded);
                    Assert.False(view.TriggerActionForTest("Primary"));

                    view.DisciplineBox.SelectedItem = "机械";
                    Assert.Equal("mech-a3", view.SelectedItemKey);
                    Assert.True(view.ThumbnailLoaded);

                    GbtStandardPack builtin = GbtStandardPack.CreateBuiltin();
                    view.Model.RefreshPack(builtin, "builtin", false, false, null, null);
                    view.RefreshFromModel(builtin);
                    Assert.Equal(0, view.VisibleItemCount);
                    Assert.False(view.ThumbnailLoaded);
                    Assert.False(view.ThumbnailFallbackShown);
                });
            }
        }

        private static void AssertFallback(byte[] thumbnail, bool deleteAfterSync)
        {
            using (var dir = new GbtTempCacheDir())
            using (GbtPackFixture fx = ResourcePack(thumbnail))
            {
                GbtStandardPack pack = GbtPackCacheTests.SyncOk(new GbtPackCache(dir.Root), fx).Pack;
                if (deleteAfterSync) File.Delete(Path.Combine(pack.SnapshotRoot, "thumbnails", "机械A3.png"));

                RunSta(() =>
                {
                    GbtPaletteView view = CreateView(pack);
                    view.ActiveTab = ResourceTab;
                    Assert.True(view.SelectItemForTest("mech-a3"));
                    Layout(view);
                    Assert.False(view.ThumbnailLoaded);
                    Assert.True(view.ThumbnailFallbackShown);
                });
            }
        }

        private static GbtPackFixture ResourcePack(byte[] thumbnail)
        {
            var fx = new GbtPackFixture();
            fx.AddResource("frames/机械A3.dwg");
            fx.AddResource("symbols/院标焊缝.dwg");
            fx.AddResource("thumbnails/机械A3.png", thumbnail);
            fx.WriteJson("titleblocks.json", GbtPackFixture.J(
                "{'mappingVersion':2,'items':[{'id':'mech-a3','discipline':'机械','framePath':'frames/机械A3.dwg'," +
                "'thumbnailPath':'thumbnails/机械A3.png','priority':100,'match':{'exactNames':['YB_MECH_A3']}," +
                "'mapping':{'DrawingNo':['DWG_NO','图号']}}]," +
                "'symbols':[{'id':'yb-weld','name':'院标焊接符号','symbolPath':'symbols/院标焊缝.dwg'}]}"));
            return fx;
        }

        private static GbtPaletteView CreateView(GbtStandardPack pack)
        {
            var view = new GbtPaletteView(new GbtPaletteModel(null, pack), pack, GbtColorTheme.Dark);
            Layout(view);
            return view;
        }

        // A layout pass instantiates the control templates, so a broken style fails the test.
        private static void Layout(FrameworkElement view)
        {
            var size = new Size(340, 640);
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();
        }

        private static void AssertPanelColor(GbtPaletteView view, Color expected)
        {
            Assert.Equal(expected, ((SolidColorBrush)view.Resources["PanelBg"]).Color);
            Assert.Equal(expected, ((SolidColorBrush)view.Background).Color);
        }

        private static void RunSta(Action action)
        {
            ExceptionDispatchInfo failure = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "STA 测试线程超时。");
            failure?.Throw();
        }
    }
}
