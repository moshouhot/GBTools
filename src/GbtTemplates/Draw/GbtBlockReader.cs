using System;
using System.Collections.Generic;

#if AUTOCAD
using Autodesk.AutoCAD.DatabaseServices;
#else
using Teigha.DatabaseServices;
#endif

namespace GbtTemplates
{
    /// <summary>
    /// V15-S2c: strictly read-only CAD attribute reader (Probe P-C). Extracts effective/actual block names,
    /// AttributeDefinitions and AttributeReferences into a pure-BCL <see cref="GbtBlockSnapshot"/> so no CAD objects,
    /// ObjectIds or Transactions ever leak into the WinForms wizard or mapping engine.
    /// </summary>
    internal static class GbtBlockReader
    {
        private sealed class DefInfo
        {
            public string Tag;
            public string Prompt;
            public string DefaultValue;
            public bool IsConstant;
            public bool Matched;
        }

        internal static GbtBlockSnapshot Read(Transaction tr, BlockReference reference)
        {
            if (tr == null) throw new ArgumentNullException("tr");
            if (reference == null) throw new ArgumentNullException("reference");

            ObjectId actualId = reference.BlockTableRecord;
            ObjectId effectiveId = reference.IsDynamicBlock && !reference.DynamicBlockTableRecord.IsNull
                ? reference.DynamicBlockTableRecord
                : actualId;

            var actualDef = actualId.IsNull ? null : tr.GetObject(actualId, OpenMode.ForRead) as BlockTableRecord;
            var effectiveDef = effectiveId.IsNull ? actualDef : tr.GetObject(effectiveId, OpenMode.ForRead) as BlockTableRecord;

            string actualName = actualDef != null ? (actualDef.Name ?? "") : (reference.Name ?? "");
            string effectiveName = effectiveDef != null ? (effectiveDef.Name ?? actualName) : actualName;

            // Collect AttributeDefinitions in order from the effective definition (fallback to actual if empty).
            var defs = new List<DefInfo>();
            BlockTableRecord defSource = effectiveDef ?? actualDef;
            if (defSource != null) CollectDefinitions(tr, defSource, defs);
            if (defs.Count == 0 && actualDef != null && actualDef != defSource) CollectDefinitions(tr, actualDef, defs);

            // Collect AttributeReferences in order from the BlockReference instance.
            var samples = new List<GbtAttributeSample>();
            var orphanRefs = new List<GbtAttributeSample>();
            var matchedByDefIndex = new Dictionary<int, string>();

            if (reference.AttributeCollection != null)
            {
                foreach (ObjectId attId in reference.AttributeCollection)
                {
                    if (attId.IsNull || attId.IsErased) continue;
                    var ar = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                    if (ar == null) continue;
                    string tag = ar.Tag ?? "";
                    string refValue = ReadReferenceText(ar);

                    int defIdx = FindNextUnmatchedNonConstant(defs, tag);
                    if (defIdx >= 0)
                    {
                        defs[defIdx].Matched = true;
                        matchedByDefIndex[defIdx] = refValue;
                    }
                    else
                    {
                        orphanRefs.Add(new GbtAttributeSample(tag, null, refValue, false, true, false));
                    }
                }
            }

            // Emit definitions in original definition order, preferring reference value (even when "") over default.
            for (int i = 0; i < defs.Count; i++)
            {
                DefInfo d = defs[i];
                string refVal;
                if (matchedByDefIndex.TryGetValue(i, out refVal))
                    samples.Add(new GbtAttributeSample(d.Tag, d.Prompt, refVal ?? "", true, true, d.IsConstant));
                else
                    samples.Add(new GbtAttributeSample(d.Tag, d.Prompt, d.DefaultValue ?? "", true, false, d.IsConstant));
            }
            samples.AddRange(orphanRefs);

            return new GbtBlockSnapshot(effectiveName, actualName, samples);
        }

        private static void CollectDefinitions(Transaction tr, BlockTableRecord btr, List<DefInfo> defs)
        {
            foreach (ObjectId id in btr)
            {
                if (id.IsNull || id.IsErased) continue;
                var ad = tr.GetObject(id, OpenMode.ForRead) as AttributeDefinition;
                if (ad == null) continue;
                defs.Add(new DefInfo
                {
                    Tag = ad.Tag ?? "",
                    Prompt = ad.Prompt,
                    DefaultValue = ad.TextString ?? "",
                    IsConstant = ad.Constant,
                    Matched = false,
                });
            }
        }

        private static int FindNextUnmatchedNonConstant(List<DefInfo> defs, string tag)
        {
            for (int i = 0; i < defs.Count; i++)
            {
                if (!defs[i].Matched && !defs[i].IsConstant &&
                    string.Equals(defs[i].Tag, tag, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        private static string ReadReferenceText(AttributeReference ar)
        {
            string text = ar.TextString;
            if (!string.IsNullOrEmpty(text)) return text;
            try
            {
                if (ar.IsMTextAttribute && ar.MTextAttribute != null && !string.IsNullOrEmpty(ar.MTextAttribute.Text))
                    return ar.MTextAttribute.Text;
            }
            catch (Exception) { }
            return text ?? "";
        }
    }
}
