using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using GbtTemplates;
using static GBToolsPackStudio.PackWorkbook;

namespace GBToolsPackStudio
{
    internal sealed class DwgImportRequest
    {
        public string SnapshotRoot { get; set; }
        public string ProjectRoot { get; set; }
        public string OutputProjectDir { get; set; }
        /// <summary>Optional; required when the snapshot has several usable text styles.</summary>
        public string TextStyleName { get; set; }
        /// <summary>Optional; required when the snapshot has several usable dimension styles.</summary>
        public string DimStyleName { get; set; }
        /// <summary>Optional; imported layers go to this discipline's group instead of replacing common[].</summary>
        public string TargetDiscipline { get; set; }
    }

    /// <summary>
    /// V15-S3g: turns a GBTEXPORTPACK snapshot (standard-dwg.json) into a reviewable report or a NEW pack project.
    /// Nothing is guessed: several usable styles need an explicit choice, and everything skipped is reported.
    /// DIMTIH / DIMTOH are never imported; packs always keep dimension text horizontal.
    /// </summary>
    internal static class DwgSnapshotImporter
    {
        public const string SourceFolder = "source";
        public const string ReportFileName = "import-report.json";
        /// <summary>
        /// textHeightScale multiplies paper base height x discipline textFactor, so its inverse needs a paper: on A3
        /// (2.8 mm) the pack reproduces the drawing's DIMTXT, and other papers scale from there.
        /// </summary>
        public const string ReferencePaper = "A3";

        private const double MaxRatio = 10; // same limit as GbtPackLoader
        private const int MaxNameLength = 255;
        private const string SnapshotFile = GbtDwgPackSnapshot.SnapshotFileName;
        private const string LayersFile = "layers.json", StylesFile = "styles.json", DisciplinesFile = "disciplines.json", TitleBlocksFile = "titleblocks.json";

        // ------------------------------------------------------------------ inspect

        public static StudioResult Inspect(string snapshotRoot)
        {
            var r = new StudioResult { Command = "inspect-dwg" };
            if (!TryLoad(snapshotRoot, r, out GbtDwgPackSnapshot snapshot)) return Done(r);
            r.Data["drawingName"] = snapshot.DrawingName;
            r.Data["layers"] = UsableLayers(snapshot, r, out List<object> skipped).ConvertAll(LayerJson);
            r.Data["skippedLayers"] = skipped;
            r.Data["textStyleCandidates"] = ListJson(TextCandidates(snapshot));
            r.Data["dimStyleCandidates"] = ListJson(DimCandidates(snapshot, 1.0));
            r.Data["blockCandidates"] = BlockCandidates(snapshot, r).ConvertAll(b => b.ToJson());
            return Done(r);
        }

        private static bool TryLoad(string root, StudioResult r, out GbtDwgPackSnapshot snapshot)
        {
            snapshot = null;
            if (string.IsNullOrWhiteSpace(root)) Error(r, "snapshot_missing", null, "A snapshot directory is required.");
            else if (!Directory.Exists(root)) Error(r, "snapshot_not_found", null, "Snapshot directory not found: " + root);
            else if (!GbtDwgPackSnapshot.TryLoadSnapshot(root, out snapshot, out string err)) Error(r, "snapshot_invalid", SnapshotFile, "Snapshot is invalid: " + err);
            return r.Errors.Count == 0;
        }

        // ------------------------------------------------------------------ import

        /// <summary>
        /// Writes a NEW project: base files and resources kept, layers / styles / titleblock rules merged from the snapshot.
        /// Staged in a hidden sibling folder and moved into place only after the full <see cref="PackCompiler.Validate"/>.
        /// </summary>
        public static StudioResult Import(DwgImportRequest request)
        {
            var r = new StudioResult { Command = "import-dwg" };
            string staging = null;
            try
            {
                if (request == null) return Done(Error(r, "snapshot_missing", null, "A snapshot directory is required."));
                if (!TryLoad(request.SnapshotRoot, r, out GbtDwgPackSnapshot snapshot)) return Done(r);
                string source = Path.GetFullPath(request.SnapshotRoot);
                if (string.IsNullOrWhiteSpace(request.ProjectRoot)) return Done(Error(r, "project_missing", null, "A base project directory is required."));
                string project = Path.GetFullPath(request.ProjectRoot).TrimEnd('\\', '/');
                if (!Directory.Exists(project)) return Done(Error(r, "project_not_found", null, "Project directory not found: " + project));
                if (string.IsNullOrWhiteSpace(request.OutputProjectDir)) return Done(Error(r, "output_missing", null, "An output project directory is required."));
                string output = Path.GetFullPath(request.OutputProjectDir).TrimEnd('\\', '/');
                if (Path.GetFileName(output).Length == 0) return Done(Error(r, "output_invalid", null, "Output directory must not be a drive root: " + request.OutputProjectDir));
                if (File.Exists(output) || Directory.Exists(output)) return Done(Error(r, "output_exists", null, "Output already exists and will not be overwritten: " + output));
                if (PackCompiler.Overlaps(project, output)) return Done(Error(r, "output_overlaps_project", null, "Output must not be inside (or contain) the base project."));
                if (PackCompiler.Overlaps(source, output)) return Done(Error(r, "output_overlaps_snapshot", null, "Output must not be inside (or contain) the snapshot directory."));
                if (!PackProjectMetadata.TryLoadMetadata(project, out PackProjectMetadata meta, out List<StudioDiagnostic> metaErrors))
                {
                    r.Errors.AddRange(metaErrors);
                    return Done(r);
                }
                r.Errors.AddRange(PackCompiler.Validate(project).Errors);
                if (r.Errors.Count > 0) return Done(r);

                string target = string.IsNullOrWhiteSpace(request.TargetDiscipline) ? null : request.TargetDiscipline;
                if (!TryGetTextFactor(project, target ?? meta.DefaultDiscipline, out double textFactor))
                    return Done(Error(r, "discipline_unknown", DisciplinesFile, "Discipline '" + (target ?? meta.DefaultDiscipline) + "' does not exist in the base project."));

                // Both choices are checked before returning, so one run reports every ambiguity.
                bool textOk = Select(TextCandidates(snapshot), request.TextStyleName, "text", r, out TextCandidate text);
                bool dimOk = Select(DimCandidates(snapshot, textFactor), request.DimStyleName, "dim", r, out DimCandidate dim);
                if (!textOk || !dimOk) return Done(r);

                IDictionary<string, object> layers = ReadRaw(project, LayersFile), styles = ReadRaw(project, StylesFile), titleBlocks = ReadRaw(project, TitleBlocksFile);
                int layerCount = MergeLayers(layers, UsableLayers(snapshot, r, out List<object> skipped), target, r);
                if (text != null) ApplyText(styles, text);
                if (dim != null) ApplyDimension(styles, dim, r);
                List<object> added = MergeTitleBlocks(titleBlocks, BlockCandidates(snapshot, r), r);

                staging = PackCompiler.Sibling(output);
                var stagingInfo = Directory.CreateDirectory(staging);
                stagingInfo.Attributes |= FileAttributes.Hidden;
                CopyBase(project, staging, r);
                if (r.Errors.Count > 0) return Done(r);
                File.Copy(Path.Combine(project, DisciplinesFile), Path.Combine(staging, DisciplinesFile), false);
                WriteJson(staging, LayersFile, layers);
                WriteJson(staging, StylesFile, styles);
                if (added.Count > 0)
                {
                    string copied = Path.Combine(staging, TitleBlocksFile); // an unchanged file stays byte-identical
                    File.SetAttributes(copied, FileAttributes.Normal);
                    File.Delete(copied);
                    WriteJson(staging, TitleBlocksFile, titleBlocks);
                }

                string sourceDir = Path.Combine(staging, SourceFolder);
                Directory.CreateDirectory(sourceDir);
                File.Copy(Path.Combine(source, SnapshotFile), Path.Combine(sourceDir, SnapshotFile), false);
                r.Data["drawingName"] = snapshot.DrawingName;
                r.Data["targetDiscipline"] = target;
                r.Data["importedLayers"] = layerCount;
                r.Data["skippedLayers"] = skipped;
                r.Data["textStyle"] = text?.ToJson();
                r.Data["dimStyle"] = dim?.ToJson();
                r.Data["addedTitleBlocks"] = added;
                WriteJson(sourceDir, ReportFileName, new[]
                {
                    P("reportVersion", 1), P("basePackId", meta.Id), P("snapshotSha256", GbtPackLoader.ComputeSha256(Path.Combine(sourceDir, SnapshotFile))),
                    P("result", new Dictionary<string, object>(r.Data)), P("warnings", r.Warnings.ConvertAll(w => w.ToJson())),
                });

                StudioResult check = PackCompiler.Validate(staging);
                r.Errors.AddRange(check.Errors);
                r.Warnings.AddRange(check.Warnings);
                if (r.Errors.Count > 0) return Done(r);
                stagingInfo.Attributes &= ~FileAttributes.Hidden;
                Directory.Move(staging, output); // throws instead of merging if the output appeared meanwhile
                staging = null;
                r.PackId = check.PackId;
                r.Version = check.Version;
                r.OutputDirectory = output;
                return Done(r);
            }
            catch (ProjectFormatException ex) { return Done(Error(r, "project_invalid", ex.File, ex.Message)); }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { return Done(Error(r, "io_error", null, ex.Message)); }
            finally { PackCompiler.TryDelete(staging); }
        }

        private static bool TryGetTextFactor(string project, string discipline, out double textFactor)
        {
            foreach (object item in Arr(ReadRaw(project, DisciplinesFile), "items", DisciplinesFile))
            {
                IDictionary<string, object> d = Obj(item, DisciplinesFile);
                if (Str(d, "name", DisciplinesFile) != discipline) continue;
                textFactor = Number(d, "textFactor", DisciplinesFile);
                return true;
            }
            textFactor = 0;
            return false;
        }

        // ------------------------------------------------------------------ layers

        private static List<GbtDwgLayerRecord> UsableLayers(GbtDwgPackSnapshot snapshot, StudioResult r, out List<object> skipped)
        {
            var usable = new List<GbtDwgLayerRecord>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            skipped = new List<object>();
            foreach (GbtDwgLayerRecord l in snapshot.Layers)
            {
                string code = null, reason = null;
                if (l.IsSystem) { code = "layer_system"; reason = "CAD system layer."; }
                else if (l.IsDependent) { code = "layer_dependent"; reason = "belongs to an external reference."; }
                else if (IsReserved(l.Name)) { code = "layer_reserved"; reason = "name is reserved by the plugin."; }
                else if (!GbtPackLoader.IsValidLayerName(l.Name, out _)) { code = "layer_name_invalid"; reason = "name is empty, too long, untrimmed or has characters not allowed in CAD names."; }
                else if (!l.Supported) { code = "layer_unsupported"; reason = Unsupported(l); }
                else if (!seen.Add(l.Name)) { code = "layer_duplicate"; reason = "name occurs more than once (case-insensitive)."; }
                if (code == null) { usable.Add(l); continue; }
                skipped.Add(new[] { P("name", l.Name), P("code", code), P("reason", reason) });
                Warn(r, code, SnapshotFile, "layers", "Layer '" + l.Name + "' skipped: " + reason);
            }
            return usable;
        }

        private static bool IsReserved(string name)
        {
            foreach (string x in GbtLayerCatalog.ReservedLayerNames) if (Same(x, name)) return true;
            return false;
        }

        private static string Unsupported(GbtDwgLayerRecord l)
        {
            var reasons = new List<string>();
            if (l.ColorMethod != "ByAci" || !(l.Aci >= 1 && l.Aci <= 255)) reasons.Add("color is not an ACI index 1-255 (" + l.ColorMethod + ")");
            if (Canonical(l.Linetype) == null) reasons.Add("linetype '" + l.Linetype + "' is not Continuous, CENTER or DASHED");
            if (Array.IndexOf(LineWeights, l.LineWeightHundredthsMm) < 0) reasons.Add("line weight " + Num(l.LineWeightHundredthsMm) + " is not a standard value");
            return string.Join("; ", reasons) + ".";
        }

        private static string Canonical(string linetype) => Array.Find(Linetypes, x => Same(x, linetype));

        private static object LayerJson(GbtDwgLayerRecord l) => new[]
        {
            P("name", l.Name), P("aci", l.Aci), P("linetype", Canonical(l.Linetype)),
            P("lineWeightHundredthsMm", l.LineWeightHundredthsMm), P("isPlottable", l.IsPlottable),
        };

        /// <summary>Without a target: common[] is replaced and colliding group entries go. With a target: merged into that group; common[] wins.</summary>
        private static int MergeLayers(IDictionary<string, object> root, List<GbtDwgLayerRecord> usable, string target, StudioResult r)
        {
            List<object> groups = root.ContainsKey("groups") ? Arr(root, "groups", LayersFile) : new List<object>();
            if (usable.Count == 0)
            {
                Warn(r, "layers_kept", LayersFile, null, "The snapshot has no usable layer; the base project's layers were kept.");
                return 0;
            }
            if (target == null)
            {
                root["common"] = usable.ConvertAll(LayerJson);
                foreach (object g in groups)
                {
                    IDictionary<string, object> group = Obj(g, LayersFile);
                    string discipline = Str(group, "discipline", LayersFile);
                    Arr(group, "layers", LayersFile).RemoveAll(o =>
                    {
                        string name = LayerName(o);
                        if (!usable.Exists(l => Same(l.Name, name))) return false;
                        Warn(r, "group_layer_skipped", LayersFile, "groups", "Layer '" + name + "' of discipline '" + discipline + "' was dropped: it is now a common layer.");
                        return true;
                    });
                }
                return usable.Count;
            }

            List<object> common = Arr(root, "common", LayersFile);
            var existing = groups.Find(g => Str(Obj(g, LayersFile), "discipline", LayersFile) == target) as IDictionary<string, object>;
            List<object> list = existing != null ? Arr(existing, "layers", LayersFile) : new List<object>();
            int count = 0;
            foreach (GbtDwgLayerRecord l in usable)
            {
                if (common.Exists(o => Same(LayerName(o), l.Name)))
                {
                    Warn(r, "layer_in_common", LayersFile, "groups", "Layer '" + l.Name + "' skipped: the base project already has it as a common layer.");
                    continue;
                }
                count++;
                int at = list.FindIndex(o => Same(LayerName(o), l.Name));
                if (at < 0) { list.Add(LayerJson(l)); continue; }
                list[at] = LayerJson(l);
                Warn(r, "layer_replaced", LayersFile, "groups", "Layer '" + l.Name + "' of discipline '" + target + "' was replaced by the drawing's definition.");
            }
            if (existing == null && count > 0)
            {
                groups.Add(new[] { P("discipline", target), P("layers", list) });
                root["groups"] = groups;
            }
            return count;
        }

        /// <summary>Base layers are parsed dictionaries; layers added by this import are ordered pairs with the name first.</summary>
        private static string LayerName(object layer)
            => layer is KeyValuePair<string, object>[] added ? (string)added[0].Value : Str(Obj(layer, LayersFile), "name", LayersFile);

        // ------------------------------------------------------------------ styles

        private abstract class StyleCandidate
        {
            public string Name;
            /// <summary>Null when the style can be imported.</summary>
            public string SkipReason;
            /// <summary>External-reference and shape-file styles are never offered, only explained when named explicitly.</summary>
            public bool Hidden;
            public abstract object ToJson();
        }

        private sealed class TextCandidate : StyleCandidate
        {
            public GbtDwgTextStyleRecord Raw;
            public string Mode, Ttf, Shx, Big;

            public override object ToJson() => new[]
            {
                P("name", Name), P("eligible", SkipReason == null), P("skipReason", SkipReason),
                P("fontMode", Mode), P("ttfFontFile", Ttf), P("shxFontFile", Shx), P("bigFontFile", Big),
                P("textSize", Raw.TextSize), P("xScale", Raw.XScale), P("obliquingAngle", Raw.ObliquingAngle),
            };
        }

        private sealed class DimCandidate : StyleCandidate
        {
            public GbtDwgDimStyleRecord Raw;
            public double TextFactor;
            /// <summary>styles.json "dimension" overrides, every one within the loader's limits.</summary>
            public readonly List<KeyValuePair<string, object>> Overrides = new List<KeyValuePair<string, object>>();
            /// <summary>Field name → why it was left out.</summary>
            public readonly List<KeyValuePair<string, object>> Omitted = new List<KeyValuePair<string, object>>();
            public bool DirectionPreserved => !Raw.Dimtih || !Raw.Dimtoh;

            public override object ToJson() => new[]
            {
                P("name", Name), P("eligible", SkipReason == null), P("skipReason", SkipReason), P("textStyleName", Raw.TextStyleName),
                P("raw", new[]
                {
                    P("dimscale", Raw.Dimscale), P("dimtxt", Raw.Dimtxt), P("dimasz", Raw.Dimasz), P("dimexe", Raw.Dimexe), P("dimexo", Raw.Dimexo),
                    P("dimgap", Raw.Dimgap), P("dimtsz", Raw.Dimtsz), P("dimdec", Raw.Dimdec), P("dimtih", Raw.Dimtih), P("dimtoh", Raw.Dimtoh),
                }),
                P("ratios", Overrides), P("omitted", Omitted), P("referencePaper", ReferencePaper), P("referenceTextFactor", TextFactor),
                P("dimDirectionPreserved", DirectionPreserved),
            };
        }

        private static List<TextCandidate> TextCandidates(GbtDwgPackSnapshot snapshot)
        {
            var list = new List<TextCandidate>();
            foreach (GbtDwgTextStyleRecord t in snapshot.TextStyles)
            {
                var c = new TextCandidate { Name = t.Name, Raw = t, Hidden = t.IsDependent || t.IsShapeFile };
                list.Add(c);
                string font = BareName(t.FileName), big = ShxName(BareName(t.BigFontFileName));
                if (t.IsDependent) c.SkipReason = "The style belongs to an external reference.";
                else if (t.IsShapeFile) c.SkipReason = "The style is a shape file, not a text font.";
                else if (font.Length == 0) c.SkipReason = "The drawing records no font file for this style.";
                else if (IsFont(font, GbtValidation.TtfFontExtensions)) { c.Mode = GbtValidation.FontModeTtf; c.Ttf = font; }
                else if (!IsFont(ShxName(font), GbtValidation.ShxFontExtensions)) c.SkipReason = "Font file '" + font + "' is not a .ttf, .ttc or .shx file.";
                else if (big.Length > 0 && !IsFont(big, GbtValidation.ShxFontExtensions)) c.SkipReason = "Big font file '" + big + "' is not a .shx file.";
                else { c.Mode = GbtValidation.FontModeShx; c.Shx = ShxName(font); c.Big = big; }
            }
            return list;
        }

        /// <summary>Font files are referenced by bare name only and never copied. (Path.GetFileName throws on invalid characters.)</summary>
        private static string BareName(string raw)
        {
            string s = (raw ?? "").Trim();
            return s.Substring(s.LastIndexOfAny(new[] { '\\', '/', ':' }) + 1);
        }

        /// <summary>CAD resolves an extensionless font name such as "txt" to txt.shx.</summary>
        private static string ShxName(string name) => name.Length > 0 && name.IndexOf('.') < 0 ? name + ".shx" : name;

        private static bool IsFont(string name, string[] extensions) => GbtValidation.NormalizeFontFileName(name, null, extensions) == name;

        /// <summary>
        /// Inverse of GbtCatalog.ComputeDimPreset: text = base x textFactor x textHeightScale; every other size = text x ratio.
        /// DIMSCALE multiplies all sizes alike and cancels out. Values the loader would reject are omitted and explained.
        /// </summary>
        private static List<DimCandidate> DimCandidates(GbtDwgPackSnapshot snapshot, double textFactor)
        {
            double baseHeight = Array.Find(GbtCatalog.Papers, p => p.Name == ReferencePaper).BaseTextHeight * textFactor;
            var list = new List<DimCandidate>();
            foreach (GbtDwgDimStyleRecord d in snapshot.DimStyles)
            {
                var c = new DimCandidate { Name = d.Name, Raw = d, Hidden = d.IsDependent, TextFactor = textFactor };
                list.Add(c);
                if (d.IsDependent) { c.SkipReason = "The style belongs to an external reference."; continue; }
                if (!(d.Dimtxt > 0)) { c.SkipReason = "DIMTXT is " + Num(d.Dimtxt) + "; a positive text height is required."; continue; }
                AddRatio(c, "textHeightScale", "DIMTXT", d.Dimtxt / baseHeight);
                AddRatio(c, "arrowScale", "DIMASZ", d.Dimasz / d.Dimtxt);
                AddRatio(c, "dimexeScale", "DIMEXE", d.Dimexe / d.Dimtxt);
                AddRatio(c, "dimexoScale", "DIMEXO", d.Dimexo / d.Dimtxt);
                AddRatio(c, "dimgapScale", "DIMGAP", d.Dimgap / d.Dimtxt);
                if (d.Dimtsz != 0) AddRatio(c, "tickScale", "DIMTSZ", d.Dimtsz / d.Dimtxt); // 0 = arrowheads, nothing to import
                if (d.Dimdec >= 0 && d.Dimdec <= 4) c.Overrides.Add(P("decimals", d.Dimdec));
                else c.Omitted.Add(P("decimals", "DIMDEC " + Num(d.Dimdec) + " is outside 0-4."));
            }
            return list;
        }

        private static void AddRatio(DimCandidate c, string field, string variable, double ratio)
        {
            if (ratio > 0 && ratio <= MaxRatio) c.Overrides.Add(P(field, ratio));
            else c.Omitted.Add(P(field, variable + " gives ratio " + Num(ratio) + ", outside (0, " + Num(MaxRatio) + "]."));
        }

        /// <summary>Exact name, or the only usable style; several usable styles are never guessed. True with null = keep the base project's.</summary>
        private static bool Select<T>(List<T> all, string requested, string kind, StudioResult r, out T chosen) where T : StyleCandidate
        {
            chosen = null;
            bool named = !string.IsNullOrWhiteSpace(requested);
            List<T> pool = named ? all.FindAll(c => Same(c.Name, requested)) : all;
            List<T> usable = pool.FindAll(c => c.SkipReason == null);
            if (usable.Count == 1) { chosen = usable[0]; return true; }

            string label = kind == "text" ? "text style" : "dimension style", code = kind + "_style_";
            if (usable.Count > 1)
                Error(r, code + "ambiguous", SnapshotFile, named
                    ? "Several " + label + "s are named '" + requested + "' (case-insensitive)."
                    : usable.Count + " usable " + label + "s found; choose one with --" + kind + "-style: " + string.Join(", ", usable.ConvertAll(c => c.Name)) + ".");
            else if (!named)
            {
                Warn(r, code + "kept", StylesFile, kind == "text" ? "text" : "dimension", "The snapshot has no usable " + label + "; the base project's settings were kept.");
                return true;
            }
            else if (pool.Count == 0) Error(r, code + "not_found", SnapshotFile, "The snapshot has no " + label + " named '" + requested + "'.");
            else Error(r, code + "ineligible", SnapshotFile, "The " + label + " '" + requested + "' cannot be imported: " + pool[0].SkipReason);
            r.Data[kind + "StyleCandidates"] = ListJson(all);
            return false;
        }

        private static List<object> ListJson<T>(List<T> all) where T : StyleCandidate => all.FindAll(c => !c.Hidden).ConvertAll(c => c.ToJson());

        /// <summary>Only the fields of the chosen font mode change; the other mode keeps the base project's files.</summary>
        private static void ApplyText(IDictionary<string, object> styles, TextCandidate c)
        {
            IDictionary<string, object> text = Obj(Get(styles, "text", StylesFile), StylesFile);
            text["fontMode"] = c.Mode;
            if (c.Ttf != null) text["ttfFontFile"] = c.Ttf;
            if (c.Shx == null) return;
            text["shxFontFile"] = c.Shx;
            text["bigFontFile"] = c.Big;
        }

        private static void ApplyDimension(IDictionary<string, object> styles, DimCandidate c, StudioResult r)
        {
            foreach (KeyValuePair<string, object> o in c.Omitted)
                Warn(r, "dim_value_omitted", StylesFile, o.Key, "Dimension style '" + c.Name + "': " + o.Value + " The override was omitted, so the plugin default applies.");
            if (c.DirectionPreserved)
                Warn(r, "dim_direction_preserved", StylesFile, "alignDimTextWithDimensionLine", "Dimension style '" + c.Name +
                    "' aligns text with the dimension line (DIMTIH/DIMTOH off). This is not imported: packs keep dimension text horizontal.");
            if (c.Overrides.Count == 0)
            {
                Warn(r, "dim_style_kept", StylesFile, "dimension", "Dimension style '" + c.Name + "' has no importable value; the base project's settings were kept.");
                return;
            }
            styles["dimension"] = new List<KeyValuePair<string, object>>(c.Overrides) { P("alignDimTextWithDimensionLine", false) };
        }

        // ------------------------------------------------------------------ title blocks

        private sealed class BlockCandidate
        {
            public GbtDwgBlockRecord Raw;
            public GbtMappingResult Result;

            public object ToJson()
            {
                var fields = new List<object>();
                foreach (GbtFieldBinding b in Result.Bindings)
                    fields.Add(new[] { P("field", b.SemanticKey), P("tag", b.Tag), P("prompt", b.Prompt), P("source", b.Source), P("isDuplicateTag", b.IsDuplicateTag) });
                var unmapped = new List<string>();
                foreach (GbtDwgAttrDefRecord a in Raw.Attributes)
                    if (!Has(a.Tag, unmapped) && !new List<GbtFieldBinding>(Result.Bindings).Exists(b => Same(b.Tag, a.Tag))) unmapped.Add(a.Tag);
                return new[]
                {
                    P("name", Raw.Name), P("attributeCount", Raw.Attributes.Count), P("status", Result.Status.ToString()), P("matchKind", Result.MatchKind.ToString()),
                    P("recommendedMapping", fields), P("duplicateTags", Raw.DuplicateTags), P("unmappedTags", unmapped),
                };
            }
        }

        private static List<BlockCandidate> BlockCandidates(GbtDwgPackSnapshot snapshot, StudioResult r)
        {
            var list = new List<BlockCandidate>();
            foreach (GbtDwgBlockRecord b in snapshot.Blocks)
            {
                List<GbtAttributeSample> samples = b.Attributes.ConvertAll(a => new GbtAttributeSample(a.Tag, a.Prompt, a.DefaultValue, true, false, a.IsConstant));
                list.Add(new BlockCandidate { Raw = b, Result = GbtAttributeMapping.Recommend(new GbtBlockSnapshot(b.Name, b.Name, samples), null, null) });
                if (b.DuplicateTags.Count > 0)
                    Warn(r, "block_duplicate_tags", SnapshotFile, "blocks", "Block '" + b.Name + "' uses these attribute tags more than once, so they cannot be mapped: " + string.Join(", ", b.DuplicateTags) + ".");
            }
            return list;
        }

        /// <summary>
        /// Appends one exact-name V2 rule per block with recommendations. No framePath / thumbnailPath: the drawing's frame is not
        /// a pack resource. An existing rule that already covers the block always wins, because an exact-name rule would shadow it.
        /// </summary>
        private static List<object> MergeTitleBlocks(IDictionary<string, object> root, List<BlockCandidate> blocks, StudioResult r)
        {
            var added = new List<object>();
            blocks = blocks.FindAll(b => b.Result.Bindings.Count > 0);
            if (blocks.Count == 0) return added;
            if (!root.ContainsKey("mappingVersion"))
            {
                Warn(r, "titleblocks_v1_kept", TitleBlocksFile, "mappingVersion", "The base titleblocks.json is V1, which cannot hold block mapping rules; it was kept unchanged.");
                return added;
            }
            List<object> items = Arr(root, "items", TitleBlocksFile);
            List<IDictionary<string, object>> existing = items.ConvertAll(i => Obj(i, TitleBlocksFile));
            var ids = new HashSet<string>(existing.ConvertAll(i => Str(i, "id", TitleBlocksFile)), StringComparer.OrdinalIgnoreCase);
            foreach (BlockCandidate b in blocks)
            {
                string name = b.Raw.Name;
                if (!IsMappable(name) || name[0] == '*')
                {
                    Warn(r, "titleblock_name_invalid", TitleBlocksFile, "items", "Block '" + name + "' skipped: its name cannot be used in a mapping rule.");
                    continue;
                }
                IDictionary<string, object> cover = existing.Find(i => Covers(i, b.Raw));
                if (cover != null)
                {
                    Warn(r, "titleblock_exists", TitleBlocksFile, "items", "Block '" + name + "' skipped: rule '" + Str(cover, "id", TitleBlocksFile) + "' of the base project already covers it.");
                    continue;
                }
                var mapping = new List<KeyValuePair<string, object>>();
                var used = new List<string>();
                foreach (GbtFieldBinding f in b.Result.Bindings)
                {
                    if (f.IsDuplicateTag || !IsMappable(f.Tag) || Has(f.Tag, used)) continue; // the plugin refuses to write such tags
                    used.Add(f.Tag);
                    mapping.Add(P(f.SemanticKey, new[] { f.Tag }));
                }
                if (mapping.Count == 0)
                {
                    Warn(r, "titleblock_unmappable", TitleBlocksFile, "items", "Block '" + name + "' skipped: none of its recommended tags can be used in a mapping rule.");
                    continue;
                }
                string id = RuleId(name);
                if (!ids.Add(id))
                {
                    Warn(r, "titleblock_duplicate_id", TitleBlocksFile, "items", "Block '" + name + "' skipped: rule id '" + id + "' already exists.");
                    continue;
                }
                items.Add(new[] { P("id", id), P("match", new[] { P("exactNames", new[] { name }) }), P("mapping", mapping) });
                added.Add(new[] { P("id", id), P("blockName", name), P("mapping", mapping) });
            }
            return added;
        }

        /// <summary>Same matching as GbtAttributeMapping.Resolve: all tags present and name matched (or a tags-only rule).</summary>
        private static bool Covers(IDictionary<string, object> item, GbtDwgBlockRecord block)
        {
            if (!item.TryGetValue("match", out object m) || !(m is IDictionary<string, object> match)) return false;
            List<string> exact = Strings(match, "exactNames"), patterns = Strings(match, "patterns"), tags = Strings(match, "allTags");
            if (!tags.TrueForAll(t => block.Attributes.Exists(a => Same(a.Tag, t)))) return false;
            return exact.Count + patterns.Count == 0 || Has(block.Name, exact) || patterns.Exists(p => GbtAttributeMapping.WildcardMatch(p, block.Name));
        }

        private static List<string> Strings(IDictionary<string, object> o, string key)
            => o.TryGetValue(key, out object v) && v is List<object> list ? list.ConvertAll(x => x as string) : new List<string>();

        /// <summary>Stable ASCII id from the case-insensitive block name, so importing the same drawing twice never adds a second rule.</summary>
        internal static string RuleId(string blockName)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(blockName.ToUpperInvariant()));
                return "dwg-" + BitConverter.ToString(hash, 0, 8).Replace("-", "").ToLowerInvariant();
            }
        }

        // ------------------------------------------------------------------ helpers

        private static bool IsMappable(string s) => !string.IsNullOrWhiteSpace(s) && s == s.Trim() && s.Length <= MaxNameLength;

        private static bool Has(string value, List<string> list) => list.Exists(x => Same(x, value));

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static string Num(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

        private static void Warn(StudioResult r, string code, string file, string field, string message)
            => r.Warnings.Add(new StudioDiagnostic { Code = code, Severity = StudioDiagnostic.Warning, File = file, Field = field, Message = message });
    }
}
