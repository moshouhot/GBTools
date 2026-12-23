using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Exception = System.Exception;

#if AUTOCAD
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
#else
using Teigha.Colors;
using Teigha.DatabaseServices;
using Teigha.Geometry;
#endif

namespace GbtTemplates
{
    public static partial class GbtSelfTest
    {
        private static readonly byte[] MapTestPngBytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

        // 10) MAP-01..08: real temp V2 pack with native frame/symbol DWGs + PNG thumbnail, offline cache recovery,
        // legacy block reading, 3-layer mapping & ambiguity, non-origin scaled/rotated frame insertion, paper space,
        // conflict backoff & nested-block/layer preservation, symbol + rollback cleanup, lock-free PNG + tampered DWG
        // rejection, wizard round-trip without sample leakage, and SaveAs + Dispose + ReadDwgFile persistence.
        private static void CheckMappingAndResources(Ctx c)
        {
            string temp = Path.Combine(Path.GetTempPath(), "gbt-selftest-map-" + Guid.NewGuid().ToString("N"));
            try
            {
                string source = Path.Combine(temp, "source");
                string cacheRoot = Path.Combine(temp, "cache");
                if (!c.Check(!SamePath(cacheRoot, GbtPackCache.DefaultCacheRoot) && !SamePath(temp, GbtPackCache.DefaultCacheRoot),
                    "MAP isolation: temp cache is not user pack cache", cacheRoot)) return;

                // ---- MAP-01: build temp V2 pack with real DWGs + PNG, sync, move source, verify offline recovery ----
                WritePackTestSource(source, "1.0.0", 6);
                string frameRel = "frames/yb-a3.dwg";
                string symRel = "symbols/yb-sym.dwg";
                string okPngRel = "thumbnails/yb-a3.png";
                string badPngRel = "thumbnails/bad.png";
                Directory.CreateDirectory(Path.Combine(source, "frames"));
                Directory.CreateDirectory(Path.Combine(source, "symbols"));
                Directory.CreateDirectory(Path.Combine(source, "thumbnails"));

                CreateSyntheticFrameDwg(Path.Combine(source, "frames", "yb-a3.dwg"));
                CreateSyntheticSymbolDwg(Path.Combine(source, "symbols", "yb-sym.dwg"));
                File.WriteAllBytes(Path.Combine(source, "thumbnails", "yb-a3.png"), MapTestPngBytes);
                File.WriteAllBytes(Path.Combine(source, "thumbnails", "bad.png"), Encoding.ASCII.GetBytes("NOT-A-PNG-PAYLOAD"));

                string tbJson = "{" +
                    "\"mappingVersion\":2," +
                    "\"items\":[{" +
                        "\"id\":\"yb-a3\",\"discipline\":" + JsonQuote(PackTestDiscipline) + "," +
                        "\"framePath\":" + JsonQuote(frameRel) + ",\"thumbnailPath\":" + JsonQuote(okPngRel) + ",\"priority\":100," +
                        "\"match\":{\"exactNames\":[\"LEGACY_TB_A3\"],\"patterns\":[\"*YB_A3*\"],\"allTags\":[\"DWG_NO\",\"DWG_TITLE\",\"DESIGNER\"]}," +
                        "\"mapping\":{\"DrawingNo\":[\"DWG_NO\",\"图号\"],\"DrawingTitle\":[\"DWG_TITLE\",\"图名\"],\"Designer\":[\"DESIGNER\",\"设计\"]}" +
                    "}]," +
                    "\"symbols\":[{\"id\":\"yb-sym\",\"name\":\"院标焊缝\",\"symbolPath\":" + JsonQuote(symRel) + ",\"thumbnailPath\":" + JsonQuote(badPngRel) + "}]" +
                "}";
                WritePackTestFile(source, "titleblocks.json", tbJson);
                WritePackTestManifest(source, "1.0.0", new[] { frameRel, symRel, okPngRel, badPngRel });

                var runtime = new GbtPackRuntime(new GbtPackCache(cacheRoot));
                GbtPackSyncResult sync = runtime.BindAndSyncSource(source, PackTestSyncTimeout, CancellationToken.None);
                bool map01Sync = sync.Succeeded && !string.IsNullOrEmpty(sync.Pack.SnapshotRoot) &&
                    sync.Pack.Frames.Count == 1 && sync.Pack.Symbols.Count == 1 && sync.Pack.Thumbnails.Count == 2 &&
                    sync.Pack.MappingRules.Count == 1;
                c.Check(map01Sync, "MAP-01 sync V2 pack with DWG/PNG resources and mapping rules",
                    DescribeSync(sync) + " root=" + (sync.Pack == null ? "null" : (sync.Pack.SnapshotRoot ?? "null")));
                if (!map01Sync) return;

                string movedSource = Path.Combine(temp, "source-moved");
                Directory.Move(source, movedSource);
                var offline = new GbtPackRuntime(new GbtPackCache(cacheRoot));
                offline.EnsureInitialized();
                GbtStandardPack pack = offline.Current;
                string resolvedFrame = null, resolveErr = null;
                bool offlineOk = !pack.IsBuiltin && !string.IsNullOrEmpty(pack.SnapshotRoot) &&
                    GbtPackResources.TryResolveResource(pack, pack.Frames[0], GbtResourceKind.Frame, out resolvedFrame, out resolveErr);
                c.Check(offlineOk, "MAP-01 moved source still resolves verified frame from local snapshot",
                    offlineOk ? resolvedFrame : resolveErr);
                if (!offlineOk) return;

                // ---- MAP-02: legacy block readback (empty ref kept, constant flagged, original untouched) + native GEN/GB4 ----
                GbtBlockSnapshot legacySnap = null;
                WithSideDb(delegate(Database db)
                {
                    ObjectId refId = CreateLegacyTitleBlockRef(db);
                    Inspect(db, delegate(Transaction tr)
                    {
                        var br = (BlockReference)tr.GetObject(refId, OpenMode.ForRead);
                        legacySnap = GbtBlockReader.Read(tr, br);
                    });

                    bool attrsOk = legacySnap != null && legacySnap.EffectiveName == "LEGACY_TB_A3" && legacySnap.Attributes.Count == 4;
                    GbtAttributeSample sNo = FindSample(legacySnap, "DWG_NO");
                    GbtAttributeSample sTitle = FindSample(legacySnap, "DWG_TITLE");
                    GbtAttributeSample sDes = FindSample(legacySnap, "DESIGNER");
                    GbtAttributeSample sConst = FindSample(legacySnap, "CONST_REV");
                    c.Check(attrsOk &&
                        sNo != null && sNo.Prompt == "图号" && sNo.SampleValue == "OLD-001" && sNo.HasReference && !sNo.IsConstant &&
                        sTitle != null && sTitle.SampleValue == "" && sTitle.HasReference &&
                        sDes != null && sDes.SampleValue == "李四" &&
                        sConst != null && sConst.IsConstant && sConst.SampleValue == "V1" && !sConst.HasReference,
                        "MAP-02 GbtBlockReader reads effective name, prompts, ref values (incl empty), constant flag",
                        legacySnap == null ? "null" : "name=" + legacySnap.EffectiveName + " count=" + legacySnap.Attributes.Count);

                    // Fresh transaction confirms original block attributes untouched after read.
                    Inspect(db, delegate(Transaction tr)
                    {
                        var br = (BlockReference)tr.GetObject(refId, OpenMode.ForRead);
                        Dictionary<string, string> readBack = ReadRefAttrs(tr, br);
                        c.Check(readBack.Count == 3 && readBack["DWG_NO"] == "OLD-001" && readBack["DWG_TITLE"] == "" && readBack["DESIGNER"] == "李四",
                            "MAP-02 original block reference unchanged after read", "count=" + readBack.Count);
                    });
                });

                // Native GEN vs GB4 semantic checks (F04 must NOT be DrawingNo on GB4 or 机械 GEN).
                var nativeAttrs = new List<GbtAttributeSample>();
                for (int i = 0; i < 12; i++) nativeAttrs.Add(new GbtAttributeSample(GbtTitleBlockModel.SlotTag(i), "", "V" + i, true, true, false));
                GbtMappingResult gb4Res = GbtAttributeMapping.Resolve(new GbtBlockSnapshot("GBT_TB_MECH_A3_T25_GB4_v3", "GBT_TB_MECH_A3_T25_GB4_v3", nativeAttrs), null, "机械");
                GbtMappingResult mechGen = GbtAttributeMapping.Resolve(new GbtBlockSnapshot("GBT_TB_MECH_A3_T25_GEN_v3", "GBT_TB_MECH_A3_T25_GEN_v3", nativeAttrs), null, "机械");
                GbtMappingResult archGen = GbtAttributeMapping.Resolve(new GbtBlockSnapshot("GBT_TB_ARCH_A3_T25_GEN_v3", "GBT_TB_ARCH_A3_T25_GEN_v3", nativeAttrs), null, "建筑");
                c.Check(gb4Res.Status == GbtMatchStatus.Matched &&
                        gb4Res.Find("Approver") != null && gb4Res.Find("Approver").Tag == "F04" &&
                        gb4Res.Find("DrawingNo") != null && gb4Res.Find("DrawingNo").Tag == "F08" &&
                        gb4Res.Find("Scale") != null && gb4Res.Find("Scale").Tag == "F09" &&
                        mechGen.Find("DrawingNo") != null && mechGen.Find("DrawingNo").Tag == "F03" &&
                        archGen.Find("DrawingNo") != null && archGen.Find("DrawingNo").Tag == "F04",
                    "MAP-02 native GB4 (F04=Approver, F08=DrawingNo) and GEN discipline slot semantics",
                    "gb4No=" + (gb4Res.Find("DrawingNo") == null ? "null" : gb4Res.Find("DrawingNo").Tag));

                // ---- MAP-03: exact, wildcard, characteristic tags, missing-tag NoMatch, equal-priority Ambiguous ----
                GbtMappingResult exactRes = GbtAttributeMapping.Resolve(legacySnap, pack.MappingRules, PackTestDiscipline);
                GbtMappingResult wildRes = GbtAttributeMapping.Resolve(new GbtBlockSnapshot("CUSTOM_YB_A3_V2", "CUSTOM_YB_A3_V2", legacySnap.Attributes), pack.MappingRules, PackTestDiscipline);
                var charOnlyRule = new GbtMappingRule("char-rule", null, null, null, 10,
                    new GbtBlockMatcher(null, null, new[] { "DWG_NO", "DWG_TITLE", "DESIGNER" }),
                    new Dictionary<string, string[]> { { "DrawingNo", new[] { "DWG_NO" } } });
                GbtMappingResult charRes = GbtAttributeMapping.Resolve(new GbtBlockSnapshot("UNRELATED_BLK", "UNRELATED_BLK", legacySnap.Attributes), new[] { charOnlyRule }, null);
                var partialSnap = new GbtBlockSnapshot("UNRELATED_BLK", "UNRELATED_BLK", new[] { new GbtAttributeSample("DWG_NO", "", "1", true, true, false) });
                GbtMappingResult missRes = GbtAttributeMapping.Resolve(partialSnap, new[] { charOnlyRule }, null);
                var amb1 = new GbtMappingRule("amb-1", null, null, null, 50, new GbtBlockMatcher(new[] { "LEGACY_TB_A3" }, null, null),
                    new Dictionary<string, string[]> { { "DrawingNo", new[] { "DWG_NO" } } });
                var amb2 = new GbtMappingRule("amb-2", null, null, null, 50, new GbtBlockMatcher(new[] { "LEGACY_TB_A3" }, null, null),
                    new Dictionary<string, string[]> { { "DrawingNo", new[] { "DESIGNER" } } });
                GbtMappingResult ambRes = GbtAttributeMapping.Resolve(legacySnap, new[] { amb1, amb2 }, null);
                Dictionary<string, string> ambWrites; string ambErr;
                bool ambBlocked = !GbtAttributeMapping.TryBuildWrites(legacySnap, ambRes, new Dictionary<string, string> { { "DrawingNo", "X" } }, out ambWrites, out ambErr);
                c.Check(exactRes.Status == GbtMatchStatus.Matched && exactRes.MatchKind == GbtMatchKind.ExactName &&
                        wildRes.Status == GbtMatchStatus.Matched && wildRes.MatchKind == GbtMatchKind.Wildcard &&
                        charRes.Status == GbtMatchStatus.Matched && charRes.MatchKind == GbtMatchKind.CharacteristicTags &&
                        missRes.Status == GbtMatchStatus.NoMatch &&
                        ambRes.Status == GbtMatchStatus.Ambiguous && ambBlocked,
                    "MAP-03 exact, wildcard, characteristic tags, NoMatch and Ambiguous fail-closed",
                    "exact=" + exactRes.MatchKind + " wild=" + wildRes.MatchKind + " char=" + charRes.MatchKind + " ambBlocked=" + ambBlocked);

                // ---- MAP-04 & MAP-05 & MAP-08 SaveAs/Reopen: frame insert (non-origin, scaled, rotated, paper space) + conflict backoff ----
                string savedDwg = Path.Combine(temp, "map-reopen.dwg");
                WithSideDb(delegate(Database targetDb)
                {
                    // Pre-seed conflicting SRC_LAYER (ACI 5) and SHARED_NEST (radius 99.0) BEFORE any import.
                    ObjectId origNestId = PreseedConflictTarget(targetDb);

                    var semVals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "DrawingNo", "YB-2026-01" },
                        { "DrawingTitle", "主厂房平面图" },
                    };
                    ObjectId msId;
                    using (Transaction tr = targetDb.TransactionManager.StartTransaction())
                    {
                        msId = ((BlockTable)tr.GetObject(targetDb.BlockTableId, OpenMode.ForRead))[BlockTableRecord.ModelSpace];
                        tr.Commit();
                    }

                    GbtExternalInsertResult ins1 = GbtExternalBlock.Insert(
                        targetDb, msId, pack, pack.Frames[0], new Point3d(100, 50, 0), 2.0, Math.PI / 6.0, semVals, PackTestDiscipline);

                    // Fresh transaction readback for MAP-04
                    Inspect(targetDb, delegate(Transaction tr)
                    {
                        var br = (BlockReference)tr.GetObject(ins1.BlockReferenceId, OpenMode.ForRead);
                        Dictionary<string, string> attrs = ReadRefAttrs(tr, br);
                        Point3d dwgNoPos = ReadRefAttrPosition(tr, br, "DWG_NO");
                        var bt = (BlockTable)tr.GetObject(targetDb.BlockTableId, OpenMode.ForRead);
                        var def = (BlockTableRecord)tr.GetObject(ins1.BlockDefinitionId, OpenMode.ForRead);
                        bool hasPoly = HasEntityType<Polyline>(tr, def);
                        c.Check(ins1.BlockName.StartsWith("GBT_EXT_FRAME_", StringComparison.Ordinal) &&
                                !ins1.BlockName.StartsWith("GBT_TB_", StringComparison.Ordinal) &&
                                !ins1.BackedOff && hasPoly &&
                                Near(br.Position.X, 100) && Near(br.Position.Y, 50) &&
                                Near(br.ScaleFactors.X, 2.0) && Near(br.Rotation, Math.PI / 6.0) &&
                                attrs.Count == 3 && !attrs.ContainsKey("CONST_STD") &&
                                attrs["DWG_NO"] == "YB-2026-01" && attrs["DWG_TITLE"] == "主厂房平面图" &&
                                attrs["DESIGNER"] == "默认设计人" &&
                                dwgNoPos.X > 150.0 && dwgNoPos.Y > 80.0 &&
                                bt.Has(ins1.BlockName),
                            "MAP-04 frame inserted at (100,50) scale 2 rot 30deg with mapped attrs, constant skipped, default kept",
                            "blk=" + ins1.BlockName + " attrs=" + attrs.Count + " pos=(" + F(dwgNoPos.X) + "," + F(dwgNoPos.Y) + ")");
                    });

                    // Paper space insertion readback
                    ObjectId psId = ObjectId.Null;
                    using (Transaction tr = targetDb.TransactionManager.StartTransaction())
                    {
                        var bt = (BlockTable)tr.GetObject(targetDb.BlockTableId, OpenMode.ForRead);
                        if (bt.Has(BlockTableRecord.PaperSpace)) psId = bt[BlockTableRecord.PaperSpace];
                        tr.Commit();
                    }
                    if (!psId.IsNull)
                    {
                        GbtExternalInsertResult psIns = GbtExternalBlock.Insert(
                            targetDb, psId, pack, pack.Frames[0], new Point3d(10, 20, 0), 1.0, 0.0, semVals, PackTestDiscipline);
                        Inspect(targetDb, delegate(Transaction tr)
                        {
                            var psBr = (BlockReference)tr.GetObject(psIns.BlockReferenceId, OpenMode.ForRead);
                            c.Check(psBr.BlockId == psId && psIns.BackedOff && psIns.BlockName == ins1.BlockName + "_1",
                                "MAP-04 paper space insertion and automatic suffix backoff",
                                "psBlk=" + psIns.BlockName);
                        });
                    }

                    // MAP-05: overwrite-free conflict test — mutate ins1's existing ref attr to KEEP-ME, insert same frame again -> _2 backoff!
                    using (Transaction tr = targetDb.TransactionManager.StartTransaction())
                    {
                        var br = (BlockReference)tr.GetObject(ins1.BlockReferenceId, OpenMode.ForRead);
                        foreach (ObjectId aid in br.AttributeCollection)
                        {
                            var ar = (AttributeReference)tr.GetObject(aid, OpenMode.ForWrite);
                            if (ar.Tag == "DWG_NO") ar.TextString = "KEEP-ME";
                        }
                        tr.Commit();
                    }
                    var semVals2 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "DrawingNo", "YB-2026-02" } };
                    GbtExternalInsertResult ins2 = GbtExternalBlock.Insert(
                        targetDb, msId, pack, pack.Frames[0], new Point3d(500, 0, 0), 1.0, 0.0, semVals2, PackTestDiscipline);

                    Inspect(targetDb, delegate(Transaction tr)
                    {
                        var br1 = (BlockReference)tr.GetObject(ins1.BlockReferenceId, OpenMode.ForRead);
                        var br2 = (BlockReference)tr.GetObject(ins2.BlockReferenceId, OpenMode.ForRead);
                        Dictionary<string, string> a1 = ReadRefAttrs(tr, br1);
                        Dictionary<string, string> a2 = ReadRefAttrs(tr, br2);
                        var lt = (LayerTable)tr.GetObject(targetDb.LayerTableId, OpenMode.ForRead);
                        var srcLayer = (LayerTableRecord)tr.GetObject(lt["SRC_LAYER"], OpenMode.ForRead);
                        double origNestRadius = FirstCircleRadius(tr, origNestId);
                        double importedNestRadius = FindNestedCircleRadius(tr, ins2.BlockDefinitionId);

                        c.Check(ins2.BackedOff && ins2.BlockName != ins1.BlockName &&
                                br1.BlockTableRecord == ins1.BlockDefinitionId && a1["DWG_NO"] == "KEEP-ME" &&
                                br2.BlockTableRecord == ins2.BlockDefinitionId && a2["DWG_NO"] == "YB-2026-02" &&
                                srcLayer.Color.ColorIndex == 5 && Near(origNestRadius, 99.0) && Near(importedNestRadius, 10.0),
                            "MAP-05 conflict backoff preserves existing block, ref attr, SRC_LAYER ACI 5, SHARED_NEST r=99 and imported r=10",
                            "blk2=" + ins2.BlockName + " origR=" + F(origNestRadius) + " impR=" + F(importedNestRadius));
                    });

                    // Save for MAP-08 reopen check.
                    targetDb.SaveAs(savedDwg, DwgVersion.Current);
                });

                // ---- MAP-06: symbol insert with nested native geometry + zero proxy + forced-failure cleanup ----
                WithSideDb(delegate(Database symDb)
                {
                    ObjectId msId;
                    using (Transaction tr = symDb.TransactionManager.StartTransaction())
                    {
                        msId = ((BlockTable)tr.GetObject(symDb.BlockTableId, OpenMode.ForRead))[BlockTableRecord.ModelSpace];
                        tr.Commit();
                    }
                    GbtExternalInsertResult symIns = GbtExternalBlock.Insert(
                        symDb, msId, pack, pack.Symbols[0], new Point3d(20, 30, 0), 1.5, 0.0, null, PackTestDiscipline);

                    Inspect(symDb, delegate(Transaction tr)
                    {
                        var br = (BlockReference)tr.GetObject(symIns.BlockReferenceId, OpenMode.ForRead);
                        Dictionary<string, string> attrs = ReadRefAttrs(tr, br);
                        double innerR = FindNestedCircleRadius(tr, symIns.BlockDefinitionId);
                        bool zeroProxy = !HasProxyInBlock(tr, symIns.BlockDefinitionId);
                        c.Check(symIns.BlockName.StartsWith("GBT_EXT_SYM_", StringComparison.Ordinal) &&
                                attrs.ContainsKey("SYM_NO") && attrs["SYM_NO"] == "W-01" &&
                                Near(innerR, 4.0) && zeroProxy,
                            "MAP-06 symbol inserted with nested native geometry (r=4) and zero proxy objects",
                            "blk=" + symIns.BlockName + " innerR=" + F(innerR));
                    });
                });

                // Forced failure inside beforeCommitHook -> cleanup must leave ZERO leaked definitions/references!
                WithSideDb(delegate(Database failDb)
                {
                    ObjectId msId;
                    using (Transaction tr = failDb.TransactionManager.StartTransaction())
                    {
                        msId = ((BlockTable)tr.GetObject(failDb.BlockTableId, OpenMode.ForRead))[BlockTableRecord.ModelSpace];
                        tr.Commit();
                    }
                    bool threw = false;
                    try
                    {
                        GbtExternalBlock.Insert(failDb, msId, pack, pack.Symbols[0], Point3d.Origin, 1.0, 0.0, null, PackTestDiscipline,
                            delegate { throw new InvalidOperationException("MAP-06-FORCED-ABORT"); });
                    }
                    catch (InvalidOperationException ex)
                    {
                        threw = ex.Message == "MAP-06-FORCED-ABORT";
                    }
                    Inspect(failDb, delegate(Transaction tr)
                    {
                        var bt = (BlockTable)tr.GetObject(failDb.BlockTableId, OpenMode.ForRead);
                        int leakedDefs = 0, leakedRefs = 0;
                        foreach (ObjectId btrId in bt)
                        {
                            var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                            if (btr.Name.StartsWith("GBT_EXT_", StringComparison.OrdinalIgnoreCase)) leakedDefs++;
                        }
                        var ms = (BlockTableRecord)tr.GetObject(msId, OpenMode.ForRead);
                        foreach (ObjectId eid in ms) if (tr.GetObject(eid, OpenMode.ForRead) is BlockReference) leakedRefs++;
                        c.Check(threw && leakedDefs == 0 && leakedRefs == 0,
                            "MAP-06 failed import cleanup leaves zero leaked definitions or block references",
                            "threw=" + threw + " leakedDefs=" + leakedDefs + " leakedRefs=" + leakedRefs);
                    });
                });

                // ---- MAP-07: lock-free PNG read + bad PNG non-blocking + tampered DWG fail-closed ----
                byte[] pngData; string pngErr;
                bool pngOk = GbtPackResources.TryReadThumbnail(pack, pack.Frames[0], out pngData, out pngErr);
                bool unlocked = false;
                if (pngOk)
                {
                    string pngFull = Path.Combine(pack.SnapshotRoot, "thumbnails", "yb-a3.png");
                    using (var fs = new FileStream(pngFull, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                        unlocked = fs.Length == MapTestPngBytes.Length;
                }
                byte[] badPng; string badPngErr;
                bool badPngRejected = !GbtPackResources.TryReadThumbnail(pack, pack.Symbols[0], out badPng, out badPngErr);

                // Tamper symbol DWG in snapshot and confirm GbtExternalBlock.Insert rejects BEFORE touching targetDb!
                string symCacheFile = Path.Combine(pack.SnapshotRoot, "symbols", "yb-sym.dwg");
                using (var fs = new FileStream(symCacheFile, FileMode.Append, FileAccess.Write)) fs.WriteByte(0x20);
                bool tamperedRejected = false;
                int targetEntitiesAfterTamper = -1;
                WithSideDb(delegate(Database cleanDb)
                {
                    ObjectId msId;
                    using (Transaction tr = cleanDb.TransactionManager.StartTransaction())
                    {
                        msId = ((BlockTable)tr.GetObject(cleanDb.BlockTableId, OpenMode.ForRead))[BlockTableRecord.ModelSpace];
                        tr.Commit();
                    }
                    try { GbtExternalBlock.Insert(cleanDb, msId, pack, pack.Symbols[0], Point3d.Origin, 1.0, 0.0, null, PackTestDiscipline); }
                    catch (InvalidOperationException ex) { tamperedRejected = ex.Message.IndexOf("SHA-256", StringComparison.OrdinalIgnoreCase) >= 0; }
                    Inspect(cleanDb, delegate(Transaction tr)
                    {
                        targetEntitiesAfterTamper = 0;
                        foreach (ObjectId eid in (BlockTableRecord)tr.GetObject(msId, OpenMode.ForRead)) targetEntitiesAfterTamper++;
                    });
                });
                c.Check(pngOk && unlocked && badPngRejected && tamperedRejected && targetEntitiesAfterTamper == 0,
                    "MAP-07 lock-free PNG read, bad PNG rejected cleanly, tampered DWG rejected with zero target writes",
                    "pngOk=" + pngOk + " unlocked=" + unlocked + " badPngRejected=" + badPngRejected + " tamperedRejected=" + tamperedRejected);

                // ---- MAP-08: wizard export round-trip without sample leakage + SaveAs/Reopen persistence ----
                var wizBindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    { "DrawingNo", "DWG_NO" },
                    { "DrawingTitle", "DWG_TITLE" },
                    { "Designer", "DESIGNER" },
                };
                GbtMappingRule exportedRule; string exportedJson, exportErr;
                bool wizOk = GbtMappingWizardCore.TryBuildAndSerializeRule(
                    legacySnap, "legacy-tb-a3", PackTestDiscipline, 100, wizBindings, null,
                    out exportedRule, out exportedJson, out exportErr);
                GbtMappingCatalog reparsed = null; string reparseErr = null;
                bool roundTripOk = wizOk &&
                    exportedJson.IndexOf("OLD-001", StringComparison.Ordinal) < 0 &&
                    exportedJson.IndexOf("李四", StringComparison.Ordinal) < 0 &&
                    GbtMappingJson.TryParse(exportedJson, GbtMappingParseContext.Standalone, out reparsed, out reparseErr);
                if (roundTripOk)
                {
                    GbtMappingResult reMatched = GbtAttributeMapping.Resolve(legacySnap, reparsed.Rules, PackTestDiscipline);
                    Dictionary<string, string> reRead = GbtAttributeMapping.ReadValues(legacySnap, reMatched);
                    roundTripOk = reMatched.Status == GbtMatchStatus.Matched && reRead["DrawingNo"] == "OLD-001" && reRead["Designer"] == "李四";
                }

                // Reopen saved DWG from MAP-04/MAP-05 and verify persistence!
                bool reopenOk = false;
                using (var reopened = new Database(false, true))
                {
                    reopened.ReadDwgFile(savedDwg, FileOpenMode.OpenForReadAndAllShare, true, null);
                    reopened.CloseInput(true);
                    Inspect(reopened, delegate(Transaction tr)
                    {
                        var bt = (BlockTable)tr.GetObject(reopened.BlockTableId, OpenMode.ForRead);
                        var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                        bool sawKeepMe = false, sawSecond = false;
                        foreach (ObjectId eid in ms)
                        {
                            var br = tr.GetObject(eid, OpenMode.ForRead) as BlockReference;
                            if (br == null) continue;
                            Dictionary<string, string> a = ReadRefAttrs(tr, br);
                            string v;
                            if (a.TryGetValue("DWG_NO", out v))
                            {
                                if (v == "KEEP-ME") sawKeepMe = true;
                                if (v == "YB-2026-02") sawSecond = true;
                            }
                        }
                        reopenOk = sawKeepMe && sawSecond;
                    });
                }
                c.Check(roundTripOk && reopenOk && GbtPackRuntime.EffectivePack.IsBuiltin,
                    "MAP-08 wizard round-trip without sample leakage, SaveAs/Reopen persistence, builtin scope intact",
                    "roundTrip=" + roundTripOk + " reopen=" + reopenOk + " builtin=" + GbtPackRuntime.EffectivePack.IsBuiltin);
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
                catch (IOException ex) { c.Lines.Add("INFO MAP temp cleanup failed: " + ex.Message); }
                catch (UnauthorizedAccessException ex) { c.Lines.Add("INFO MAP temp cleanup failed: " + ex.Message); }
            }
        }

        // ---- Section 10 synthetic CAD helpers ----

        private static void CreateSyntheticFrameDwg(string dwgPath)
        {
            using (var db = new Database(true, true))
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForWrite);
                    var lr = new LayerTableRecord { Name = "SRC_LAYER", Color = Color.FromColorIndex(ColorMethod.ByAci, 2) };
                    ObjectId lrId = lt.Add(lr);
                    tr.AddNewlyCreatedDBObject(lr, true);

                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                    var nest = new BlockTableRecord { Name = "SHARED_NEST" };
                    ObjectId nestId = bt.Add(nest);
                    tr.AddNewlyCreatedDBObject(nest, true);
                    var nc = new Circle(Point3d.Origin, Vector3d.ZAxis, 10.0);
                    nest.AppendEntity(nc);
                    tr.AddNewlyCreatedDBObject(nc, true);

                    var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    var pl = new Polyline(4);
                    pl.AddVertexAt(0, new Point2d(0, 0), 0, 0, 0);
                    pl.AddVertexAt(1, new Point2d(420, 0), 0, 0, 0);
                    pl.AddVertexAt(2, new Point2d(420, 297), 0, 0, 0);
                    pl.AddVertexAt(3, new Point2d(0, 297), 0, 0, 0);
                    pl.Closed = true;
                    pl.LayerId = lrId;
                    ms.AppendEntity(pl);
                    tr.AddNewlyCreatedDBObject(pl, true);

                    var nestRef = new BlockReference(new Point3d(20, 20, 0), nestId) { LayerId = lrId };
                    ms.AppendEntity(nestRef);
                    tr.AddNewlyCreatedDBObject(nestRef, true);

                    var adNo = new AttributeDefinition(new Point3d(50, 20, 0), "DEF-NO", "DWG_NO", "图号", db.Textstyle)
                    {
                        Height = 5.0,
                        HorizontalMode = TextHorizontalMode.TextMid,
                        AlignmentPoint = new Point3d(50, 20, 0),
                    };
                    ms.AppendEntity(adNo); tr.AddNewlyCreatedDBObject(adNo, true);

                    var adTitle = new AttributeDefinition(new Point3d(50, 10, 0), "DEF-TITLE", "DWG_TITLE", "图名", db.Textstyle) { Height = 5.0 };
                    ms.AppendEntity(adTitle); tr.AddNewlyCreatedDBObject(adTitle, true);

                    var adDes = new AttributeDefinition(new Point3d(50, 5, 0), "默认设计人", "DESIGNER", "设计", db.Textstyle) { Height = 3.5 };
                    ms.AppendEntity(adDes); tr.AddNewlyCreatedDBObject(adDes, true);

                    var adConst = new AttributeDefinition(new Point3d(50, 0, 0), "YB-2026", "CONST_STD", "标准", db.Textstyle) { Height = 2.5, Constant = true };
                    ms.AppendEntity(adConst); tr.AddNewlyCreatedDBObject(adConst, true);

                    tr.Commit();
                }
                db.SaveAs(dwgPath, DwgVersion.Current);
            }
        }

        private static void CreateSyntheticSymbolDwg(string dwgPath)
        {
            using (var db = new Database(true, true))
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                    var inner = new BlockTableRecord { Name = "SYM_INNER" };
                    ObjectId innerId = bt.Add(inner);
                    tr.AddNewlyCreatedDBObject(inner, true);
                    var ic = new Circle(Point3d.Origin, Vector3d.ZAxis, 4.0);
                    inner.AppendEntity(ic); tr.AddNewlyCreatedDBObject(ic, true);

                    var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    var outer = new Circle(Point3d.Origin, Vector3d.ZAxis, 8.0);
                    ms.AppendEntity(outer); tr.AddNewlyCreatedDBObject(outer, true);
                    var ir = new BlockReference(Point3d.Origin, innerId);
                    ms.AppendEntity(ir); tr.AddNewlyCreatedDBObject(ir, true);
                    var ad = new AttributeDefinition(new Point3d(0, 0, 0), "W-01", "SYM_NO", "焊缝编号", db.Textstyle) { Height = 3.0 };
                    ms.AppendEntity(ad); tr.AddNewlyCreatedDBObject(ad, true);
                    tr.Commit();
                }
                db.SaveAs(dwgPath, DwgVersion.Current);
            }
        }

        private static ObjectId CreateLegacyTitleBlockRef(Database db)
        {
            ObjectId refId;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                var btr = new BlockTableRecord { Name = "LEGACY_TB_A3" };
                ObjectId btrId = bt.Add(btr);
                tr.AddNewlyCreatedDBObject(btr, true);

                var defs = new[]
                {
                    new AttributeDefinition(new Point3d(0, 15, 0), "DEF-NO", "DWG_NO", "图号", db.Textstyle) { Height = 3.5 },
                    new AttributeDefinition(new Point3d(0, 10, 0), "DEF-TITLE", "DWG_TITLE", "图名", db.Textstyle) { Height = 3.5 },
                    new AttributeDefinition(new Point3d(0, 5, 0), "张三", "DESIGNER", "设计", db.Textstyle) { Height = 3.0 },
                    new AttributeDefinition(new Point3d(0, 0, 0), "V1", "CONST_REV", "版本", db.Textstyle) { Height = 2.5, Constant = true },
                };
                foreach (AttributeDefinition ad in defs) { btr.AppendEntity(ad); tr.AddNewlyCreatedDBObject(ad, true); }

                var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                var br = new BlockReference(Point3d.Origin, btrId);
                refId = ms.AppendEntity(br);
                tr.AddNewlyCreatedDBObject(br, true);

                var refVals = new Dictionary<string, string> { { "DWG_NO", "OLD-001" }, { "DWG_TITLE", "" }, { "DESIGNER", "李四" } };
                foreach (AttributeDefinition ad in defs)
                {
                    if (ad.Constant) continue;
                    var ar = new AttributeReference();
                    ar.SetAttributeFromBlock(ad, br.BlockTransform);
                    ar.TextString = refVals[ad.Tag];
                    br.AttributeCollection.AppendAttribute(ar);
                    tr.AddNewlyCreatedDBObject(ar, true);
                }
                tr.Commit();
            }
            return refId;
        }

        private static ObjectId PreseedConflictTarget(Database targetDb)
        {
            ObjectId nestId;
            using (Transaction tr = targetDb.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(targetDb.LayerTableId, OpenMode.ForWrite);
                var lr = new LayerTableRecord { Name = "SRC_LAYER", Color = Color.FromColorIndex(ColorMethod.ByAci, 5) };
                lt.Add(lr); tr.AddNewlyCreatedDBObject(lr, true);

                var bt = (BlockTable)tr.GetObject(targetDb.BlockTableId, OpenMode.ForWrite);
                var nest = new BlockTableRecord { Name = "SHARED_NEST" };
                nestId = bt.Add(nest); tr.AddNewlyCreatedDBObject(nest, true);
                var c99 = new Circle(Point3d.Origin, Vector3d.ZAxis, 99.0);
                nest.AppendEntity(c99); tr.AddNewlyCreatedDBObject(c99, true);
                tr.Commit();
            }
            return nestId;
        }

        private static GbtAttributeSample FindSample(GbtBlockSnapshot snap, string tag)
        {
            if (snap == null) return null;
            foreach (GbtAttributeSample s in snap.Attributes)
                if (string.Equals(s.Tag, tag, StringComparison.OrdinalIgnoreCase)) return s;
            return null;
        }

        private static Dictionary<string, string> ReadRefAttrs(Transaction tr, BlockReference br)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (ObjectId aid in br.AttributeCollection)
            {
                var ar = tr.GetObject(aid, OpenMode.ForRead) as AttributeReference;
                if (ar != null) dict[ar.Tag] = ar.TextString ?? "";
            }
            return dict;
        }

        private static Point3d ReadRefAttrPosition(Transaction tr, BlockReference br, string tag)
        {
            foreach (ObjectId aid in br.AttributeCollection)
            {
                var ar = tr.GetObject(aid, OpenMode.ForRead) as AttributeReference;
                if (ar != null && string.Equals(ar.Tag, tag, StringComparison.OrdinalIgnoreCase))
                    return ar.HorizontalMode == TextHorizontalMode.TextLeft ? ar.Position : ar.AlignmentPoint;
            }
            return Point3d.Origin;
        }

        private static bool HasEntityType<T>(Transaction tr, BlockTableRecord btr) where T : DBObject
        {
            foreach (ObjectId id in btr) if (tr.GetObject(id, OpenMode.ForRead) is T) return true;
            return false;
        }

        private static double FirstCircleRadius(Transaction tr, ObjectId btrId)
        {
            var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
            foreach (ObjectId id in btr)
            {
                var ci = tr.GetObject(id, OpenMode.ForRead) as Circle;
                if (ci != null) return ci.Radius;
            }
            return -1;
        }

        private static double FindNestedCircleRadius(Transaction tr, ObjectId btrId)
        {
            var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
            foreach (ObjectId id in btr)
            {
                var br = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                if (br != null) return FirstCircleRadius(tr, br.BlockTableRecord);
            }
            return -1;
        }

        private static bool HasProxyInBlock(Transaction tr, ObjectId btrId)
        {
            var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
            foreach (ObjectId id in btr)
            {
                DBObject o = tr.GetObject(id, OpenMode.ForRead);
                if (o is ProxyEntity || o is ProxyObject) return true;
                var br = o as BlockReference;
                if (br != null && HasProxyInBlock(tr, br.BlockTableRecord)) return true;
            }
            return false;
        }
    }
}
