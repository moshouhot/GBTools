using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;

#if AUTOCAD
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
#else
using Teigha.DatabaseServices;
using Teigha.Geometry;
#endif

namespace GbtTemplates
{
    /// <summary>V15-S2b: outcome of one external pack DWG insertion.</summary>
    internal sealed class GbtExternalInsertResult
    {
        public string BlockName;
        public string BaseBlockName;
        /// <summary>true when <see cref="BaseBlockName"/> was taken and a _N suffix was used.</summary>
        public bool BackedOff;
        public ObjectId BlockDefinitionId;
        public ObjectId BlockReferenceId;
        public int AttributeCount;
        public IReadOnlyDictionary<string, string> WrittenTags;
        public string MatchedRuleId;
        public Version PackVersion;
    }

    /// <summary>
    /// V15-S2b: non-destructive import of a verified pack frame/symbol DWG as a NEW block definition
    /// (GBT_EXT_FRAME_* / GBT_EXT_SYM_*, never GBT_TB_*) plus one reference. Contract (.agent/api-contract-V15-S2.md):
    /// P-A side database, P-B WblockCloneObjects + MangleName with every check done before the target is touched and
    /// explicit erase cleanup on failure, P-D attribute instantiation, P-E proxy/raster/underlay/xref rejection.
    /// The caller owns the document lock.
    /// </summary>
    internal static class GbtExternalBlock
    {
        internal const string Prefix = "GBT_EXT_";
        private const int MaxBackoff = 999;
        private const int MaxIdLength = 120;

        public static GbtExternalInsertResult Insert(Database target, ObjectId targetSpaceId, GbtStandardPack pack, GbtPackResourceRef resource,
            Point3d insertionPoint, double scale, double rotation, IDictionary<string, string> semanticValues, string discipline)
        {
            return Insert(target, targetSpaceId, pack, resource, insertionPoint, scale, rotation, semanticValues, discipline, null);
        }

        /// <param name="beforeCommitHook">Test seam: runs inside the target transaction just before Commit.</param>
        internal static GbtExternalInsertResult Insert(Database target, ObjectId targetSpaceId, GbtStandardPack pack, GbtPackResourceRef resource,
            Point3d insertionPoint, double scale, double rotation, IDictionary<string, string> semanticValues, string discipline, Action beforeCommitHook)
        {
            // 1) inputs
            if (target == null) throw new ArgumentNullException("target");
            if (targetSpaceId.IsNull || targetSpaceId.Database != target) throw new ArgumentException("目标空间无效。", "targetSpaceId");
            if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0) throw new ArgumentOutOfRangeException("scale", "比例必须是大于 0 的有限数。");
            if (double.IsNaN(rotation) || double.IsInfinity(rotation)) throw new ArgumentOutOfRangeException("rotation", "旋转角必须是有限数。");
            if (resource == null) throw new ArgumentNullException("resource");
            if (resource.Kind != GbtResourceKind.Frame && resource.Kind != GbtResourceKind.Symbol)
                throw new ArgumentException("只能插入图框或符号资源。", "resource");

            // 2) resource gate: verified snapshot file only
            string path, error;
            if (!GbtPackResources.TryResolveResource(pack, resource, resource.Kind, out path, out error)) throw new InvalidOperationException(error);

            using (var sourceDb = new Database(false, true))
            {
                sourceDb.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);
                sourceDb.CloseInput(true);

                // 3) preflight on the side database
                string baseName = Prefix + (resource.Kind == GbtResourceKind.Frame ? "FRAME_" : "SYM_") + SanitizeBlockId(resource.Id);
                var ids = new ObjectIdCollection();
                var samples = new List<GbtAttributeSample>();
                using (Transaction str = sourceDb.TransactionManager.StartTransaction())
                {
                    var sbt = (BlockTable)str.GetObject(sourceDb.BlockTableId, OpenMode.ForRead);
                    ObjectId msId = sbt[BlockTableRecord.ModelSpace];
                    string bad = FindUnsupported(str, msId, new HashSet<ObjectId>());
                    if (bad != null) throw new InvalidOperationException(resource.RelativePath + "：" + bad + "，拒绝导入。");
                    var ms = (BlockTableRecord)str.GetObject(msId, OpenMode.ForRead);
                    foreach (ObjectId id in ms)
                    {
                        ids.Add(id);
                        var ad = str.GetObject(id, OpenMode.ForRead) as AttributeDefinition;
                        if (ad != null) samples.Add(new GbtAttributeSample(ad.Tag, ad.Prompt, ad.TextString, true, false, ad.Constant));
                    }
                    str.Commit();
                }
                if (ids.Count == 0) throw new InvalidOperationException(resource.RelativePath + "：模型空间为空。");

                // 4) write plan before anything touches the target
                var snapshot = new GbtBlockSnapshot(baseName, baseName, samples);
                Dictionary<string, string> writes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string matchedRuleId = null;
                if (semanticValues != null && semanticValues.Count > 0)
                {
                    GbtMappingRule rule = resource.Rule;
                    GbtMappingResult mapping = rule != null && rule.HasMapping
                        ? GbtAttributeMapping.Resolve(snapshot, new[] { PinTo(rule, baseName) }, discipline)
                        : GbtAttributeMapping.Resolve(snapshot, pack.MappingRules, discipline);
                    if (!GbtAttributeMapping.TryBuildWrites(snapshot, mapping, semanticValues, out writes, out error))
                        throw new InvalidOperationException(resource.RelativePath + "：" + error);
                    matchedRuleId = mapping.MatchedRuleId;
                }

                // 5) clone + insert; any failure erases what WblockClone left behind (it survives Abort)
                var result = new GbtExternalInsertResult { BaseBlockName = baseName, MatchedRuleId = matchedRuleId, PackVersion = pack.Manifest.Version };
                var written = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var cloned = new List<ObjectId>();
                ObjectId btrId = ObjectId.Null, brId = ObjectId.Null;
                try
                {
                    using (Transaction tr = target.TransactionManager.StartTransaction())
                    {
                        var space = tr.GetObject(targetSpaceId, OpenMode.ForWrite) as BlockTableRecord;
                        if (space == null || !space.IsLayout) throw new ArgumentException("目标空间不是模型空间或布局。", "targetSpaceId");
                        var bt = (BlockTable)tr.GetObject(target.BlockTableId, OpenMode.ForWrite);
                        string name = baseName;
                        for (int i = 1; bt.Has(name); i++)
                        {
                            if (i > MaxBackoff) throw new InvalidOperationException("块名“" + baseName + "”的可用后缀已用尽。");
                            name = baseName + "_" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        }

                        var def = new BlockTableRecord { Name = name, Origin = sourceDb.Insbase };
                        btrId = bt.Add(def);
                        tr.AddNewlyCreatedDBObject(def, true);

                        var map = new IdMapping();
                        sourceDb.WblockCloneObjects(ids, btrId, map, DuplicateRecordCloning.MangleName, false);
                        foreach (IdPair pair in map)
                            if (pair.IsCloned && !pair.Value.IsNull) cloned.Add(pair.Value);
                        foreach (ObjectId id in cloned)
                        {
                            string bad = Classify(tr.GetObject(id, OpenMode.ForRead, true));
                            if (bad != null) throw new InvalidOperationException(resource.RelativePath + "：克隆结果含" + bad + "，已撤销导入。");
                        }

                        var br = new BlockReference(insertionPoint, btrId) { ScaleFactors = new Scale3d(scale), Rotation = rotation };
                        brId = space.AppendEntity(br);
                        tr.AddNewlyCreatedDBObject(br, true);

                        int count = 0;
                        foreach (ObjectId id in def)
                        {
                            var ad = tr.GetObject(id, OpenMode.ForRead) as AttributeDefinition;
                            if (ad == null || ad.Constant) continue;
                            var att = new AttributeReference();
                            att.SetAttributeFromBlock(ad, br.BlockTransform);
                            string value;
                            if (writes.TryGetValue(ad.Tag, out value))
                            {
                                att.TextString = value;
                                written[ad.Tag] = value;
                            }
                            att.AdjustAlignment(target);
                            br.AttributeCollection.AppendAttribute(att);
                            tr.AddNewlyCreatedDBObject(att, true);
                            count++;
                        }

                        if (beforeCommitHook != null) beforeCommitHook();
                        tr.Commit();

                        result.BlockName = name;
                        result.BackedOff = !string.Equals(name, baseName, StringComparison.Ordinal);
                        result.AttributeCount = count;
                    }
                }
                catch
                {
                    Cleanup(target, brId, btrId, cloned);
                    throw;
                }
                result.BlockDefinitionId = btrId;
                result.BlockReferenceId = brId;
                result.WrittenTags = new ReadOnlyDictionary<string, string>(written);
                return result;
            }
        }

        /// <summary>Block-name-safe id: letters/digits (any script), '_' and '-'; everything else becomes '_'.</summary>
        internal static string SanitizeBlockId(string id)
        {
            var sb = new StringBuilder();
            if (id != null)
                foreach (char c in id)
                {
                    if (sb.Length >= MaxIdLength) break;
                    sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
                }
            return sb.Length == 0 ? "RES" : sb.ToString();
        }

        /// <summary>The resource's own rule, re-targeted to the imported block name so it is evaluated directly.</summary>
        private static GbtMappingRule PinTo(GbtMappingRule rule, string blockName)
        {
            var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, IReadOnlyList<string>> kv in rule.TagCandidates) map[kv.Key] = new List<string>(kv.Value).ToArray();
            return new GbtMappingRule(rule.Id, rule.Discipline, rule.FramePath, rule.ThumbnailPath, rule.Priority,
                new GbtBlockMatcher(new[] { blockName }, null, null), map);
        }

        /// <summary>Recursive scan of a block (entities, nested blocks, extension dictionaries); null = clean.</summary>
        private static string FindUnsupported(Transaction tr, ObjectId btrId, HashSet<ObjectId> seen)
        {
            if (btrId.IsNull || !seen.Add(btrId)) return null;
            var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
            if (btr.IsFromExternalReference || btr.IsFromOverlayReference) return "外部参照“" + btr.Name + "”";
            string bad = ScanExtensionDictionary(tr, btr, seen);
            if (bad != null) return bad;
            foreach (ObjectId id in btr)
            {
                DBObject o = tr.GetObject(id, OpenMode.ForRead);
                bad = Classify(o) ?? ScanExtensionDictionary(tr, o, seen);
                if (bad != null) return bad;
                var br = o as BlockReference;
                if (br == null) continue;
                bad = FindUnsupported(tr, br.BlockTableRecord, seen);
                if (bad == null && br.IsDynamicBlock) bad = FindUnsupported(tr, br.DynamicBlockTableRecord, seen);
                if (bad != null) return bad;
            }
            return null;
        }

        private static string ScanExtensionDictionary(Transaction tr, DBObject owner, HashSet<ObjectId> seen)
        {
            ObjectId dictId = owner.ExtensionDictionary;
            return dictId.IsNull ? null : ScanDictionary(tr, dictId, seen);
        }

        private static string ScanDictionary(Transaction tr, ObjectId dictId, HashSet<ObjectId> seen)
        {
            if (!seen.Add(dictId)) return null;
            DBObject d = tr.GetObject(dictId, OpenMode.ForRead);
            string bad = Classify(d);
            if (bad != null) return bad;
            var dict = d as DBDictionary;
            if (dict == null) return ScanExtensionDictionary(tr, d, seen);
            foreach (DBDictionaryEntry e in dict)
            {
                bad = ScanDictionary(tr, e.Value, seen);
                if (bad != null) return bad;
            }
            return ScanExtensionDictionary(tr, d, seen);
        }

        private static string Classify(DBObject o)
        {
            if (o == null) return null;
            if (o is ProxyEntity || o is ProxyObject) return "代理对象";
            if (o is RasterImage) return "光栅图像";
            if (o is UnderlayReference) return "参考底图（PDF/DWF/DGN）";
            string cls = o.GetRXClass().Name;
            if (cls != null && cls.IndexOf("Proxy", StringComparison.OrdinalIgnoreCase) >= 0) return "代理对象（" + cls + "）";
            return null;
        }

        /// <summary>Best effort: erase the reference, the new definition and every cloned object still alive.</summary>
        private static void Cleanup(Database target, ObjectId brId, ObjectId btrId, List<ObjectId> cloned)
        {
            var order = new List<ObjectId> { brId, btrId };
            order.AddRange(cloned);
            try
            {
                using (Transaction tr = target.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId id in order)
                    {
                        if (id.IsNull || !id.IsValid || id.IsErased) continue;
                        try { tr.GetObject(id, OpenMode.ForWrite, false).Erase(); }
                        catch (Exception) { } // keep erasing the rest; the original exception is rethrown by the caller
                    }
                    tr.Commit();
                }
            }
            catch (Exception) { } // never mask the original failure
        }
    }
}
