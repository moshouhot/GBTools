using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

#if AUTOCAD
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using AcadException = Autodesk.AutoCAD.Runtime.Exception;
using ErrorStatus = Autodesk.AutoCAD.Runtime.ErrorStatus;
#else
using Teigha.Colors;
using Teigha.DatabaseServices;
using AcadException = Teigha.Runtime.Exception;
using ErrorStatus = Teigha.Runtime.ErrorStatus;
#endif

namespace GbtTemplates
{
    /// <summary>V14-S4 GBTLAYERS outcome: counts plus Chinese linetype fallback notes.</summary>
    internal sealed class GbtLayerInitResult
    {
        private readonly List<string> _linetypeFallbacks = new List<string>();

        internal string Discipline { get; set; }
        internal int CreatedCount { get; set; }
        internal int SkippedExistingCount { get; set; }
        internal List<string> LinetypeFallbacks { get { return _linetypeFallbacks; } }

        /// <summary>e.g. "机械基础图层：已新建 8 层，保留已有 2 层。未找到线型 CENTER，GBT-中心线 已使用 Continuous。"</summary>
        internal string FormatMessage()
        {
            string text = (Discipline ?? "") + "基础图层：已新建 " + CreatedCount.ToString(CultureInfo.InvariantCulture) +
                " 层，保留已有 " + SkippedExistingCount.ToString(CultureInfo.InvariantCulture) + " 层。";
            if (_linetypeFallbacks.Count > 0)
                text += string.Join("；", _linetypeFallbacks.ToArray()) + "。";
            return text;
        }
    }

    /// <summary>
    /// V14-S4: non-destructive CAD text-style and layer helpers. Existing text styles and layers are only ever
    /// opened for read; db.Textstyle and db.Clayer are never changed. Font resolution failures throw before any write.
    /// </summary>
    internal static class GbtCadStyles
    {
        internal const string LegacyTextStyleName = "GBT-仿宋";
        internal const string ShxTextStyleName = "GBT-中文-SHX";
        internal const string TtfTextStyleName = "GBT-中文-TTF";

        // ------------------------------------------------------------------
        // Font probes
        // ------------------------------------------------------------------

        /// <summary>Windows Fonts folder first (FindFile does not locate TTF/TTC), then the CAD support path.</summary>
        internal static bool IsTtfAvailable(Database db, string fileName)
        {
            // V14-S4-R1-01: only .ttf/.ttc can ever be a TTF (FindCadFile would otherwise accept simplex.shx).
            if (!HasExtension(fileName, ".ttf", ".ttc")) return false;
            try
            {
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, fileName))) return true;
            }
            catch (System.Exception) { }
            return FindCadFile(db, fileName);
        }

        internal static bool IsShxAvailable(Database db, string fileName)
        {
            if (!HasExtension(fileName, ".shx")) return false;
            return FindCadFile(db, fileName);
        }

        /// <summary>Case-insensitive extension check; empty or invalid file names never match.</summary>
        internal static bool HasExtension(string fileName, params string[] extensions)
        {
            if (string.IsNullOrWhiteSpace(fileName) || extensions == null || extensions.Length == 0) return false;
            string ext;
            try { ext = Path.GetExtension(fileName.Trim()); }
            catch (System.Exception) { return false; }
            if (string.IsNullOrEmpty(ext)) return false;
            foreach (string e in extensions)
                if (!string.IsNullOrEmpty(e) && string.Equals(ext, e, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>FindFile throws (eFilerError) on a miss; any failure means "not available".</summary>
        internal static bool FindCadFile(Database db, string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return false;
            try
            {
                string found = HostApplicationServices.Current.FindFile(fileName, db, FindFileHint.Default);
                return !string.IsNullOrEmpty(found) && File.Exists(found);
            }
            catch (System.Exception)
            {
                return false;
            }
        }

        /// <summary>Resolves the font plan with the host probes only (no database write). Empty when no fallback note.</summary>
        internal static string PreviewFontNotice(Database db, GbtSettings settings)
        {
            if (db == null || settings == null) return "";
            GbtResolvedFont r = GbtFontSelection.Resolve(settings,
                delegate(string f) { return IsTtfAvailable(db, f); },
                delegate(string f) { return IsShxAvailable(db, f); });
            return r.Resolved ? (r.Diagnostic ?? "") : "";
        }

        // ------------------------------------------------------------------
        // Text style
        // ------------------------------------------------------------------

        internal static ObjectId EnsureTextStyle(Transaction tr, Database db, GbtSettings settings, out GbtResolvedFont resolved)
        {
            if (db == null) throw new ArgumentNullException("db");
            return EnsureTextStyle(tr, db, settings,
                delegate(string f) { return IsTtfAvailable(db, f); },
                delegate(string f) { return IsShxAvailable(db, f); },
                out resolved);
        }

        /// <summary>
        /// Probe-injectable overload (self-test). Reuses a same-named style only when its fonts match the plan exactly;
        /// otherwise name_1, name_2, ... is used. Existing styles are never opened for write.
        /// </summary>
        internal static ObjectId EnsureTextStyle(Transaction tr, Database db, GbtSettings settings,
            Func<string, bool> isTtfAvailable, Func<string, bool> isShxAvailable, out GbtResolvedFont resolved)
        {
            if (tr == null) throw new ArgumentNullException("tr");
            if (db == null) throw new ArgumentNullException("db");
            if (settings == null) throw new ArgumentNullException("settings");
            if (isTtfAvailable == null) throw new ArgumentNullException("isTtfAvailable");
            if (isShxAvailable == null) throw new ArgumentNullException("isShxAvailable");

            GbtResolvedFont plan = GbtFontSelection.Resolve(settings, isTtfAvailable, isShxAvailable);
            TextStyleTable table = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);

            if (!plan.Resolved)
            {
                // Last resort: an existing GBT-仿宋 whose fonts are still available here (read-only reuse).
                ObjectId legacyId;
                GbtResolvedFont legacy;
                if (TryReuseLegacyStyle(tr, table, plan, isTtfAvailable, isShxAvailable, out legacyId, out legacy))
                {
                    resolved = legacy;
                    return legacyId;
                }
                resolved = plan;
                // Thrown before anything is written to the drawing.
                throw new InvalidOperationException(string.IsNullOrEmpty(plan.Error) ? GbtFontSelection.NoFontError : plan.Error);
            }

            resolved = plan;
            bool shx = plan.ActualMode == GbtValidation.FontModeShx;
            string baseName = shx ? ShxTextStyleName
                : string.Equals(plan.PrimaryFont, GbtValidation.DefaultTtfFontFile, StringComparison.OrdinalIgnoreCase)
                    ? LegacyTextStyleName
                    : TtfTextStyleName;

            for (int n = 0; n <= 999; n++)
            {
                string name = n == 0 ? baseName : baseName + "_" + n.ToString(CultureInfo.InvariantCulture);
                if (table.Has(name))
                {
                    ObjectId existingId = table[name];
                    TextStyleTableRecord existing = tr.GetObject(existingId, OpenMode.ForRead) as TextStyleTableRecord;
                    if (existing != null && TextStyleMatches(existing, plan)) return existingId;
                    continue; // never overwrite a user-modified or foreign style
                }

                table.UpgradeOpen();
                var record = new TextStyleTableRecord
                {
                    Name = name,
                    FileName = plan.PrimaryFont,
                    BigFontFileName = shx ? plan.BigFont : "",
                };
                ObjectId id = table.Add(record);
                tr.AddNewlyCreatedDBObject(record, true);
                return id;
            }
            throw new InvalidOperationException("No free text style name for " + baseName);
        }

        private static bool TryReuseLegacyStyle(Transaction tr, TextStyleTable table, GbtResolvedFont failed,
            Func<string, bool> isTtfAvailable, Func<string, bool> isShxAvailable, out ObjectId id, out GbtResolvedFont reused)
        {
            id = ObjectId.Null;
            reused = null;
            if (!table.Has(LegacyTextStyleName)) return false;
            ObjectId legacyId = table[LegacyTextStyleName];
            TextStyleTableRecord rec = tr.GetObject(legacyId, OpenMode.ForRead) as TextStyleTableRecord;
            if (rec == null) return false;

            string file = NormalizeStyleFile(rec.FileName);
            string big = NormalizeStyleFile(rec.BigFontFileName);
            if (file.Length == 0) return false;
            // V14-S4-R1-01: a plain SHX without a big font is never a TTF and never reused (even with injected probes).
            bool available = big.Length == 0
                ? HasExtension(file, ".ttf", ".ttc") && SafeProbe(isTtfAvailable, file)
                : HasExtension(file, ".shx") && HasExtension(big, ".shx") &&
                  SafeProbe(isShxAvailable, file) && SafeProbe(isShxAvailable, big);
            if (!available) return false;

            id = legacyId;
            reused = new GbtResolvedFont
            {
                Resolved = true,
                RequestedMode = failed.RequestedMode,
                ActualMode = big.Length == 0 ? GbtValidation.FontModeTtf : GbtValidation.FontModeShx,
                PrimaryFont = file,
                BigFont = big,
                UsedFallback = true,
                Diagnostic = "未找到所选中文字体，已沿用图中已有文字样式 " + LegacyTextStyleName + "（" + file +
                    (big.Length == 0 ? "" : " + " + big) + "，原字体设置已保留）。",
                Error = "",
            };
            return true;
        }

        private static bool SafeProbe(Func<string, bool> probe, string fileName)
        {
            try { return probe(fileName); }
            catch (System.Exception) { return false; }
        }

        private static string NormalizeStyleFile(string value)
        {
            try { return Path.GetFileName(value ?? "").Trim(); }
            catch (System.Exception) { return (value ?? "").Trim(); }
        }

        /// <summary>TTF: same primary file and no big font. SHX: same primary file and same big font (case-insensitive).</summary>
        internal static bool TextStyleMatches(TextStyleTableRecord rec, GbtResolvedFont plan)
        {
            if (rec == null || plan == null || !plan.Resolved) return false;
            string file = NormalizeStyleFile(rec.FileName);
            string big = NormalizeStyleFile(rec.BigFontFileName);
            if (!string.Equals(file, plan.PrimaryFont ?? "", StringComparison.OrdinalIgnoreCase)) return false;
            if (plan.ActualMode == GbtValidation.FontModeShx)
                return string.Equals(big, plan.BigFont ?? "", StringComparison.OrdinalIgnoreCase);
            return big.Length == 0;
        }

        // ------------------------------------------------------------------
        // Layers (GBTLAYERS)
        // ------------------------------------------------------------------

        /// <summary>
        /// Adds the discipline's missing GBT-* layers. Existing layers are counted by name and never opened;
        /// db.Clayer is never changed. A missing linetype falls back to Continuous with a Chinese note.
        /// </summary>
        internal static GbtLayerInitResult InitializeLayers(Transaction tr, Database db, string discipline, string linetypeFile = "acadiso.lin")
        {
            if (tr == null) throw new ArgumentNullException("tr");
            if (db == null) throw new ArgumentNullException("db");

            List<GbtLayerSpec> specs = GbtLayerCatalog.GetLayers(discipline);
            var result = new GbtLayerInitResult { Discipline = GbtCatalog.GetDiscipline(discipline).Name };

            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            var missing = new List<GbtLayerSpec>();
            foreach (GbtLayerSpec spec in specs)
            {
                if (spec == null || string.IsNullOrEmpty(spec.Name)) continue;
                if (lt.Has(spec.Name)) result.SkippedExistingCount++;
                else missing.Add(spec);
            }
            if (missing.Count == 0) return result;

            LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            var attemptedLoads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var linetypeIds = new List<ObjectId>(missing.Count);
            foreach (GbtLayerSpec spec in missing)
            {
                string ltName = string.IsNullOrEmpty(spec.Linetype) ? GbtLayerCatalog.Continuous : spec.Linetype;
                linetypeIds.Add(ResolveLinetype(db, ltt, ltName, spec.Name, linetypeFile, attemptedLoads, result));
            }

            lt.UpgradeOpen();
            for (int i = 0; i < missing.Count; i++)
            {
                AddLayer(tr, lt, missing[i], linetypeIds[i]);
                result.CreatedCount++;
            }
            return result;
        }

        /// <summary>
        /// Returns the layer named by <paramref name="spec"/>, creating it only when missing. An existing layer is
        /// never opened or modified.
        /// </summary>
        internal static ObjectId EnsureSingleLayer(Transaction tr, Database db, GbtLayerSpec spec, string linetypeFile,
            out bool created, out string fallbackNotice)
        {
            if (tr == null) throw new ArgumentNullException("tr");
            if (db == null) throw new ArgumentNullException("db");
            if (spec == null || string.IsNullOrEmpty(spec.Name)) throw new ArgumentNullException("spec");

            created = false;
            fallbackNotice = null;
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(spec.Name)) return lt[spec.Name];

            LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            var result = new GbtLayerInitResult();
            ObjectId linetypeId = ResolveLinetype(db, ltt,
                string.IsNullOrEmpty(spec.Linetype) ? GbtLayerCatalog.Continuous : spec.Linetype, spec.Name, linetypeFile,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase), result);
            if (result.LinetypeFallbacks.Count > 0) fallbackNotice = result.LinetypeFallbacks[0] + "。";

            lt.UpgradeOpen();
            created = true;
            return AddLayer(tr, lt, spec, linetypeId);
        }

        private static ObjectId AddLayer(Transaction tr, LayerTable lt, GbtLayerSpec spec, ObjectId linetypeId)
        {
            var record = new LayerTableRecord
            {
                Name = spec.Name,
                Color = Color.FromColorIndex(ColorMethod.ByAci, spec.Aci),
                LinetypeObjectId = linetypeId,
                LineWeight = (LineWeight)spec.LineWeightHundredthsMm,
                IsPlottable = spec.IsPlottable,
            };
            ObjectId id = lt.Add(record);
            tr.AddNewlyCreatedDBObject(record, true);
            return id;
        }

        private static ObjectId ResolveLinetype(Database db, LinetypeTable ltt, string ltName, string layerName,
            string linetypeFile, HashSet<string> attemptedLoads, GbtLayerInitResult result)
        {
            if (string.Equals(ltName, GbtLayerCatalog.Continuous, StringComparison.OrdinalIgnoreCase) || ltt.Has(ltName))
                return ltt[ltName];

            // Load each missing linetype at most once (an already-defined one would throw DuplicateRecordName).
            if (attemptedLoads.Add(ltName))
            {
                try
                {
                    db.LoadLineTypeFile(ltName, string.IsNullOrEmpty(linetypeFile) ? "acadiso.lin" : linetypeFile);
                }
                catch (AcadException ex)
                {
                    if (ex.ErrorStatus != ErrorStatus.UndefinedLineType &&
                        ex.ErrorStatus != ErrorStatus.FileSystemErr &&
                        ex.ErrorStatus != ErrorStatus.FileNotFound &&
                        ex.ErrorStatus != ErrorStatus.FilerError &&
                        ex.ErrorStatus != ErrorStatus.DuplicateRecordName)
                        throw;
                }
            }

            if (ltt.Has(ltName)) return ltt[ltName];
            result.LinetypeFallbacks.Add("未找到线型 " + ltName + "，" + layerName + " 已使用 Continuous");
            return ltt[GbtLayerCatalog.Continuous];
        }
    }
}
