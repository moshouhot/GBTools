using System;
using System.Collections.Generic;
using System.IO;
using GbtTemplates;

namespace GBToolsPackStudio
{
    /// <summary>
    /// The fixed three-sheet Excel contract (layers / styles / disciplines) shared by export (V15-S3d) and import (V15-S3e).
    /// Export reads the project's RAW disciplines.json / layers.json / styles.json — never the merged runtime pack — so
    /// per-discipline optional arrays and omitted optional dimension fields survive a round trip.
    /// </summary>
    internal static class PackWorkbook
    {
        public const string LayersSheet = "layers";
        public const string StylesSheet = "styles";
        public const string DisciplinesSheet = "disciplines";

        public static readonly string[] LayerColumns = { "discipline", "name", "aci", "linetype", "lineWeightHundredthsMm", "isPlottable" };

        /// <summary>First four map styles.json "text"; the rest map the optional "dimension" object (Blank = omitted).</summary>
        public static readonly string[] StyleColumns =
        {
            "fontMode", "ttfFontFile", "shxFontFile", "bigFontFile",
            "textHeightScale", "arrowScale", "dimexeScale", "dimexoScale", "dimgapScale", "tickScale", "decimals", "alignDimTextWithDimensionLine",
        };

        public static readonly string[] TextStyleFields = { "fontMode", "ttfFontFile", "shxFontFile", "bigFontFile" };
        public static readonly string[] DimensionRatioFields = { "textHeightScale", "arrowScale", "dimexeScale", "dimexoScale", "dimgapScale", "tickScale" };

        /// <summary>fieldNN columns map disciplines.json items[].fields[NN-1].</summary>
        public static readonly string[] FieldColumns = BuildFieldColumns();

        /// <summary>Optional per-discipline arrays, written as canonical JSON array text when present and Blank when absent.</summary>
        public static readonly string[] DisciplineArrayFields = { "papers", "framePapers", "recommendedScales" };

        public static readonly string[] DisciplineColumns = BuildDisciplineColumns();

        private static string[] BuildFieldColumns()
        {
            var cols = new string[GbtCatalog.FieldCount];
            for (int i = 0; i < cols.Length; i++) cols[i] = "field" + (i + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
            return cols;
        }

        private static string[] BuildDisciplineColumns()
        {
            var cols = new List<string> { "name", "code" };
            cols.AddRange(FieldColumns);
            cols.AddRange(new[] { "decimals", "textFactor", "useSlashTicks" });
            cols.AddRange(DisciplineArrayFields);
            return cols.ToArray();
        }

        // ------------------------------------------------------------------ export

        /// <summary>Validates the project with the full compiler pipeline, then writes the three-sheet workbook. Never overwrites.</summary>
        public static StudioResult Export(string projectRoot, string outputXlsxPath)
        {
            var r = new StudioResult { Command = "export-xlsx" };
            try
            {
                if (string.IsNullOrWhiteSpace(projectRoot)) return Done(Error(r, "project_missing", null, "A project directory is required."));
                string project = Path.GetFullPath(projectRoot);
                if (!Directory.Exists(project)) return Done(Error(r, "project_not_found", null, "Project directory not found: " + project));
                if (!File.Exists(Path.Combine(project, PackProjectMetadata.FileName)))
                    return Done(Error(r, "project_json_missing", PackProjectMetadata.FileName, "Not an editing project (project.json is missing): " + project));
                if (string.IsNullOrWhiteSpace(outputXlsxPath)) return Done(Error(r, "output_missing", null, "An output .xlsx path is required."));
                string output = Path.GetFullPath(outputXlsxPath);
                if (!output.EndsWith(XlsxWriter.Extension, StringComparison.OrdinalIgnoreCase))
                    return Done(Error(r, "output_invalid", null, "Output must end with " + XlsxWriter.Extension + ": " + output));
                if (File.Exists(output) || Directory.Exists(output))
                    return Done(Error(r, "output_exists", null, "Output already exists and will not be overwritten: " + output));

                StudioResult check = PackCompiler.Validate(project);
                r.Errors.AddRange(check.Errors);
                r.Warnings.AddRange(check.Warnings);
                if (r.Errors.Count > 0) return Done(r);

                List<XlsxSheet> sheets = BuildSheets(ReadRaw(project, "disciplines.json"), ReadRaw(project, "layers.json"), ReadRaw(project, "styles.json"));
                if (!XlsxWriter.TryWrite(output, sheets, out string code, out string err)) return Done(Error(r, code, null, err));
                r.PackId = check.PackId;
                r.Version = check.Version;
                r.Data["xlsxPath"] = output;
                var counts = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (XlsxSheet s in sheets) counts[s.Name] = s.DataRowCount;
                r.Data["sheets"] = counts;
                return Done(r);
            }
            catch (ProjectFormatException ex) { return Done(Error(r, "project_invalid", ex.File, ex.Message)); }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { return Done(Error(r, "io_error", null, ex.Message)); }
        }

        /// <summary>Builds the layers / styles / disciplines sheets from raw (strictly parsed) project JSON.</summary>
        internal static List<XlsxSheet> BuildSheets(IDictionary<string, object> disciplines, IDictionary<string, object> layers, IDictionary<string, object> styles)
            => new List<XlsxSheet> { LayersToSheet(layers), StylesToSheet(styles), DisciplinesToSheet(disciplines) };

        private static XlsxSheet LayersToSheet(IDictionary<string, object> o)
        {
            const string F = "layers.json";
            var sheet = new XlsxSheet(LayersSheet, LayerColumns);
            foreach (object l in Arr(o, "common", F)) sheet.AddRow(LayerRow(XlsxCell.Blank, Obj(l, F)));
            if (o.ContainsKey("groups"))
                foreach (object g in Arr(o, "groups", F))
                {
                    IDictionary<string, object> group = Obj(g, F);
                    XlsxCell discipline = XlsxCell.FromText(Str(group, "discipline", F));
                    foreach (object l in Arr(group, "layers", F)) sheet.AddRow(LayerRow(discipline, Obj(l, F)));
                }
            return sheet;
        }

        private static XlsxCell[] LayerRow(XlsxCell discipline, IDictionary<string, object> l)
        {
            const string F = "layers.json";
            return new[]
            {
                discipline, XlsxCell.FromText(Str(l, "name", F)), XlsxCell.FromInteger(Int(l, "aci", F)), XlsxCell.FromText(Str(l, "linetype", F)),
                XlsxCell.FromInteger(Int(l, "lineWeightHundredthsMm", F)), XlsxCell.FromBoolean(Bool(l, "isPlottable", F)),
            };
        }

        private static XlsxSheet StylesToSheet(IDictionary<string, object> o)
        {
            const string F = "styles.json";
            var sheet = new XlsxSheet(StylesSheet, StyleColumns);
            var row = new List<XlsxCell>();
            IDictionary<string, object> text = Obj(Get(o, "text", F), F);
            foreach (string key in TextStyleFields) row.Add(XlsxCell.FromText(Str(text, key, F))); // bigFontFile "" stays Text
            IDictionary<string, object> dim = o.ContainsKey("dimension") ? Obj(o["dimension"], F) : new Dictionary<string, object>();
            foreach (string key in DimensionRatioFields) row.Add(dim.ContainsKey(key) ? XlsxCell.FromNumber(Number(dim, key, F)) : XlsxCell.Blank);
            row.Add(dim.ContainsKey("decimals") ? XlsxCell.FromInteger(Int(dim, "decimals", F)) : XlsxCell.Blank);
            if (!dim.ContainsKey("alignDimTextWithDimensionLine")) row.Add(XlsxCell.Blank);
            else if (Bool(dim, "alignDimTextWithDimensionLine", F)) throw new ProjectFormatException(F, "alignDimTextWithDimensionLine must not be true.");
            else row.Add(XlsxCell.FromBoolean(false));
            sheet.AddRow(row.ToArray());
            return sheet;
        }

        private static XlsxSheet DisciplinesToSheet(IDictionary<string, object> o)
        {
            const string F = "disciplines.json";
            var sheet = new XlsxSheet(DisciplinesSheet, DisciplineColumns);
            foreach (object item in Arr(o, "items", F))
            {
                IDictionary<string, object> d = Obj(item, F);
                var row = new List<XlsxCell> { XlsxCell.FromText(Str(d, "name", F)), XlsxCell.FromText(Str(d, "code", F)) };
                List<object> fields = Arr(d, "fields", F);
                if (fields.Count != FieldColumns.Length) throw new ProjectFormatException(F, "fields must have exactly " + FieldColumns.Length + " items.");
                foreach (object f in fields) row.Add(XlsxCell.FromText(f as string ?? throw new ProjectFormatException(F, "fields must be strings.")));
                row.Add(XlsxCell.FromInteger(Int(d, "decimals", F)));
                row.Add(XlsxCell.FromNumber(Number(d, "textFactor", F)));
                row.Add(XlsxCell.FromBoolean(Bool(d, "useSlashTicks", F)));
                foreach (string key in DisciplineArrayFields)
                    row.Add(d.ContainsKey(key) ? XlsxCell.FromText(StudioJson.Serialize(Arr(d, key, F))) : XlsxCell.Blank);
                sheet.AddRow(row.ToArray());
            }
            return sheet;
        }

        // ------------------------------------------------------------------ import (V15-S3e)

        private static readonly string[] ImportSheets = { LayersSheet, StylesSheet, DisciplinesSheet };
        internal static readonly int[] LineWeights = { 0, 5, 9, 13, 15, 18, 20, 25, 30, 35, 40, 50, 53, 60, 70, 80, 90, 100, 106, 120, 140, 158, 200, 211 };
        internal static readonly string[] Linetypes = { GbtLayerCatalog.Continuous, GbtLayerCatalog.Center, GbtLayerCatalog.Dashed };
        private static readonly string[] CopiedFiles = { PackProjectMetadata.FileName, "titleblocks.json", "checks.json" };
        private static readonly string[] ResourceFolders = { "frames", "symbols", "thumbnails" };

        /// <summary>
        /// Non-destructive import: reads the three sheets, writes a NEW project (base project.json, titleblocks.json,
        /// checks.json and frames/ symbols/ thumbnails/ copied verbatim; disciplines/layers/styles.json regenerated) into a
        /// hidden sibling staging folder, runs the full <see cref="PackCompiler.Validate"/> and only then moves it to
        /// <paramref name="outputProjectDir"/>. The base project is never modified; nothing is left behind on failure.
        /// </summary>
        public static StudioResult Import(string xlsxPath, string projectRoot, string outputProjectDir)
        {
            var r = new StudioResult { Command = "import-xlsx" };
            string staging = null;
            try
            {
                if (string.IsNullOrWhiteSpace(xlsxPath)) return Done(Error(r, "xlsx_missing", null, "An input .xlsx path is required."));
                string xlsx = Path.GetFullPath(xlsxPath);
                if (!xlsx.EndsWith(XlsxWriter.Extension, StringComparison.OrdinalIgnoreCase)) return Done(Error(r, "xlsx_invalid", null, "Input must be a " + XlsxWriter.Extension + " file: " + xlsx));
                if (!File.Exists(xlsx)) return Done(Error(r, "xlsx_not_found", null, "Workbook not found: " + xlsx));
                if (string.IsNullOrWhiteSpace(projectRoot)) return Done(Error(r, "project_missing", null, "A base project directory is required."));
                string project = Path.GetFullPath(projectRoot).TrimEnd('\\', '/');
                if (!Directory.Exists(project)) return Done(Error(r, "project_not_found", null, "Project directory not found: " + project));
                if (string.IsNullOrWhiteSpace(outputProjectDir)) return Done(Error(r, "output_missing", null, "An output project directory is required."));
                string output = Path.GetFullPath(outputProjectDir).TrimEnd('\\', '/');
                if (Path.GetFileName(output).Length == 0) return Done(Error(r, "output_invalid", null, "Output directory must not be a drive root: " + outputProjectDir));
                if (File.Exists(output) || Directory.Exists(output)) return Done(Error(r, "output_exists", null, "Output already exists and will not be overwritten: " + output));
                if (PackCompiler.Overlaps(project, output)) return Done(Error(r, "output_overlaps_project", null, "Output must not be inside (or contain) the base project."));
                if (!PackProjectMetadata.TryLoadMetadata(project, out PackProjectMetadata meta, out List<StudioDiagnostic> metaErrors))
                {
                    r.Errors.AddRange(metaErrors);
                    return Done(r);
                }

                Dictionary<string, XlsxReadSheet> book = XlsxReader.Read(xlsx, ImportSheets);
                var names = new List<string>();
                List<object> disciplines = ImportDisciplines(book[DisciplinesSheet], names, r);
                List<KeyValuePair<string, object>> layers = ImportLayers(book[LayersSheet], disciplines == null ? null : names, r, out int layerCount);
                List<KeyValuePair<string, object>> styles = ImportStyles(book[StylesSheet], r);
                if (disciplines != null && !names.Contains(meta.DefaultDiscipline))
                    r.Errors.Add(new StudioDiagnostic
                    {
                        Code = "default_discipline_unknown", Severity = StudioDiagnostic.Error, File = PackProjectMetadata.FileName, Sheet = DisciplinesSheet,
                        Cell = DisciplinesSheet + "!A1", Field = "defaultDiscipline", Message = "project.json defaultDiscipline '" + meta.DefaultDiscipline + "' is not a row of the disciplines sheet.",
                    });
                if (r.Errors.Count > 0) return Done(r);

                staging = PackCompiler.Sibling(output);
                var stagingInfo = Directory.CreateDirectory(staging);
                stagingInfo.Attributes |= FileAttributes.Hidden;
                CopyBase(project, staging, r);
                if (r.Errors.Count > 0) return Done(r);
                WriteJson(staging, "disciplines.json", new[] { new KeyValuePair<string, object>("items", disciplines) });
                WriteJson(staging, "layers.json", layers);
                WriteJson(staging, "styles.json", styles);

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
                r.Data["sheets"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    [LayersSheet] = layerCount, [StylesSheet] = 1, [DisciplinesSheet] = disciplines.Count,
                };
                return Done(r);
            }
            catch (XlsxReadException ex)
            {
                r.Errors.Add(new StudioDiagnostic { Code = ex.Code, Severity = StudioDiagnostic.Error, File = Path.GetFileName(xlsxPath), Sheet = ex.Sheet, Cell = ex.Cell, Message = ex.Message });
                return Done(r);
            }
            catch (Exception ex) when (GbtPackCache.IsIo(ex)) { return Done(Error(r, "io_error", null, ex.Message)); }
            finally { PackCompiler.TryDelete(staging); }
        }

        private static List<object> ImportDisciplines(XlsxReadSheet sheet, List<string> names, StudioResult r)
        {
            var s = new SheetCursor(sheet, DisciplineColumns, r);
            if (!s.HeaderOk) return null;
            var items = new List<object>();
            var nameSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int row in s.DataRows())
            {
                string name = s.Text(row, "name", true);
                if (name != null)
                {
                    if (!GbtPackLoader.IsValidDisciplineName(name, out string err)) s.Fail(row, "name", "discipline_name_invalid", "invalid discipline name: " + err);
                    else if (!nameSet.Add(name)) s.Fail(row, "name", "discipline_duplicate", "duplicate discipline name '" + name + "'.");
                    names.Add(name);
                }
                var d = new List<KeyValuePair<string, object>> { P("name", name), P("code", s.Text(row, "code", true)) };
                var fields = new List<object>();
                var fieldSet = new HashSet<string>(StringComparer.Ordinal);
                foreach (string col in FieldColumns)
                {
                    string f = s.Text(row, col, true);
                    if (f != null && f.Trim().Length == 0) s.Fail(row, col, "value_missing", "must not be blank.");
                    else if (f != null && !fieldSet.Add(f)) s.Fail(row, col, "field_duplicate", "duplicates another field of this discipline.");
                    fields.Add(f);
                }
                d.Add(P("fields", fields));
                d.Add(P("decimals", s.Integer(row, "decimals", 0, 4, true) ?? 0L));
                d.Add(P("textFactor", s.Ratio(row, "textFactor", true) ?? 0.0));
                d.Add(P("useSlashTicks", s.Bool(row, "useSlashTicks", true) ?? false));
                foreach (string key in DisciplineArrayFields)
                {
                    List<object> arr = JsonArray(s, row, key);
                    if (arr != null) d.Add(P(key, arr));
                }
                items.Add(d);
            }
            if (items.Count == 0) r.Errors.Add(Diag("disciplines_empty", DisciplinesSheet, DisciplinesSheet + "!A2", null, "The disciplines sheet has no data rows."));
            return items;
        }

        /// <summary>Optional array cell: Blank = omitted; otherwise strict JSON with the element types the loader accepts.</summary>
        private static List<object> JsonArray(SheetCursor s, int row, string key)
        {
            string text = s.Text(row, key, false);
            if (text == null) return null;
            if (!GbtJson.TryParsePackObject("{\"v\":" + text + "\n}", out IDictionary<string, object> o, out string err) || o.Count != 1 || !(o.TryGetValue("v", out object v) && v is List<object> arr))
            {
                s.Fail(row, key, "json_invalid", "must be a JSON array" + (err == null ? "." : ": " + err));
                return null;
            }
            foreach (object item in arr)
            {
                bool ok = key == "recommendedScales"
                    ? (item is long l && l > 0) || (item is double x && x > 0 && GbtValidation.IsFinite(x))
                    : item is string paper && Array.Exists(key == "papers" ? GbtCatalog.Papers : GbtCatalog.FramePapers, p => p.Name == paper);
                if (!ok)
                {
                    s.Fail(row, key, "json_invalid", "contains an invalid element " + StudioJson.Serialize(item) + ".");
                    return null;
                }
            }
            return arr;
        }

        private static List<KeyValuePair<string, object>> ImportLayers(XlsxReadSheet sheet, List<string> disciplines, StudioResult r, out int count)
        {
            count = 0;
            var s = new SheetCursor(sheet, LayerColumns, r);
            if (!s.HeaderOk) return null;
            var common = new List<object>();
            var groups = new List<object>();
            var byDiscipline = new Dictionary<string, List<object>>(StringComparer.Ordinal);
            foreach (int row in s.DataRows())
            {
                count++;
                string discipline = s.Text(row, "discipline", false);
                string name = s.Text(row, "name", true);
                long? aci = s.Integer(row, "aci", 1, 255, true);
                string lt = s.Text(row, "linetype", true), linetype = null;
                foreach (string k in Linetypes) if (string.Equals(k, lt, StringComparison.OrdinalIgnoreCase)) linetype = k;
                if (lt != null && linetype == null) s.Fail(row, "linetype", "linetype_invalid", "must be Continuous, CENTER or DASHED.");
                long? lw = s.Integer(row, "lineWeightHundredthsMm", 0, 211, true);
                if (lw != null && Array.IndexOf(LineWeights, (int)lw.Value) < 0) s.Fail(row, "lineWeightHundredthsMm", "lineweight_invalid", lw + " is not a standard line weight.");
                var layer = new[]
                {
                    P("name", name), P("aci", aci ?? 0L), P("linetype", linetype),
                    P("lineWeightHundredthsMm", lw ?? 0L), P("isPlottable", s.Bool(row, "isPlottable", true) ?? false),
                };
                if (discipline == null) { common.Add(layer); continue; }
                if (disciplines != null && !disciplines.Contains(discipline))
                    s.Fail(row, "discipline", "discipline_unknown", "'" + discipline + "' is not a row of the disciplines sheet.");
                if (!byDiscipline.TryGetValue(discipline, out List<object> list))
                {
                    byDiscipline.Add(discipline, list = new List<object>());
                    groups.Add(new[] { P("discipline", discipline), P("layers", list) });
                }
                list.Add(layer);
            }
            if (common.Count == 0) r.Errors.Add(Diag("layers_common_empty", LayersSheet, LayersSheet + "!A2", "discipline", "At least one layer needs a blank discipline (common layers)."));
            return new List<KeyValuePair<string, object>> { P("common", common), P("groups", groups) };
        }

        private static List<KeyValuePair<string, object>> ImportStyles(XlsxReadSheet sheet, StudioResult r)
        {
            var s = new SheetCursor(sheet, StyleColumns, r);
            if (!s.HeaderOk) return null;
            List<int> rows = s.DataRows();
            if (rows.Count != 1)
            {
                string cell = StylesSheet + "!" + XlsxWriter.CellRef(0, rows.Count == 0 ? 1 : rows[1]);
                r.Errors.Add(Diag("styles_row_count", StylesSheet, cell, null, "The styles sheet must have exactly one data row (found " + rows.Count + ")."));
                return null;
            }
            int row = rows[0];
            string mode = s.Text(row, "fontMode", true);
            if (mode != null && mode != GbtValidation.FontModeTtf && mode != GbtValidation.FontModeShx) s.Fail(row, "fontMode", "font_mode_invalid", "must be exactly TTF or SHX.");
            var text = new[]
            {
                P("fontMode", mode), P("ttfFontFile", FontFile(s, row, "ttfFontFile", GbtValidation.TtfFontExtensions, true)),
                P("shxFontFile", FontFile(s, row, "shxFontFile", GbtValidation.ShxFontExtensions, true)),
                P("bigFontFile", FontFile(s, row, "bigFontFile", GbtValidation.ShxFontExtensions, false) ?? ""),
            };
            var dim = new List<KeyValuePair<string, object>>();
            foreach (string key in DimensionRatioFields)
            {
                double? v = s.Ratio(row, key, false);
                if (v != null) dim.Add(P(key, v.Value));
            }
            long? decimals = s.Integer(row, "decimals", 0, 4, false);
            if (decimals != null) dim.Add(P("decimals", decimals.Value));
            bool? align = s.Bool(row, "alignDimTextWithDimensionLine", false);
            if (align == true) s.Fail(row, "alignDimTextWithDimensionLine", "align_not_allowed", "must be blank or FALSE (standard packs keep dimension text horizontal).");
            else if (align == false && dim.Count > 0) dim.Add(P("alignDimTextWithDimensionLine", false));
            var root = new List<KeyValuePair<string, object>> { P("text", text) };
            if (dim.Count > 0) root.Add(P("dimension", dim));
            return root;
        }

        private static string FontFile(SheetCursor s, int row, string column, string[] extensions, bool required)
        {
            string v = s.Text(row, column, required);
            if (v != null && GbtValidation.NormalizeFontFileName(v, null, extensions) != v)
                s.Fail(row, column, "font_file_invalid", "must be a bare " + string.Join("/", extensions) + " file name without a path.");
            return v;
        }

        /// <summary>Copies everything an import keeps verbatim: project.json, titleblocks.json, checks.json and the resource folders.</summary>
        internal static void CopyBase(string project, string staging, StudioResult r)
        {
            foreach (string name in CopiedFiles)
            {
                string src = Path.Combine(project, name);
                if (!File.Exists(src)) continue; // a missing core file is reported by Validate
                if (PackCompiler.IsReparse(src)) Error(r, "reparse_point", name, "Links and mount points are not allowed.");
                else File.Copy(src, Path.Combine(staging, name), false);
            }
            foreach (string folder in ResourceFolders)
            {
                string dir = Path.Combine(project, folder);
                if (!Directory.Exists(dir)) continue;
                var files = new List<string>();
                var links = new List<string>();
                if (PackCompiler.IsReparse(dir)) links.Add(dir);
                else PackCompiler.Walk(dir, files, links);
                foreach (string link in links) Error(r, "reparse_point", link.Substring(project.Length + 1).Replace('\\', '/'), "Links and mount points are not allowed.");
                foreach (string f in files)
                {
                    string target = Path.Combine(staging, f.Substring(project.Length + 1));
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Copy(f, target, false);
                }
            }
        }

        internal static void WriteJson(string dir, string file, object value)
            => PackJsonWriter.WriteFile(Path.Combine(dir, file), StudioJson.Serialize(value, true) + "\n");

        internal static KeyValuePair<string, object> P(string key, object value) => new KeyValuePair<string, object>(key, value);

        private static StudioDiagnostic Diag(string code, string sheet, string cell, string field, string message)
            => new StudioDiagnostic { Code = code, Severity = StudioDiagnostic.Error, Sheet = sheet, Cell = cell, Field = field, Message = message };

        /// <summary>Header-mapped, typed access to one sheet; every problem becomes a sheet!cell diagnostic.</summary>
        private sealed class SheetCursor
        {
            private readonly XlsxReadSheet _sheet;
            private readonly StudioResult _r;
            private readonly Dictionary<string, int> _cols = new Dictionary<string, int>(StringComparer.Ordinal);

            public SheetCursor(XlsxReadSheet sheet, string[] columns, StudioResult r)
            {
                _sheet = sheet;
                _r = r;
                int before = r.Errors.Count;
                for (int c = 0; c < XlsxReader.MaxColumns; c++)
                {
                    XlsxValue v = sheet.Get(c, 0);
                    if (IsBlank(v)) continue;
                    string h = v.Kind == XlsxValueKind.Text ? v.Text : null;
                    if (h == null || Array.IndexOf(columns, h) < 0) Add("header_unexpected", Ref(c, 0), h, "Unexpected header column.");
                    else if (_cols.ContainsKey(h)) Add("header_duplicate", Ref(c, 0), h, "Duplicate header '" + h + "'.");
                    else _cols.Add(h, c);
                }
                for (int i = 0; i < columns.Length; i++)
                    if (!_cols.ContainsKey(columns[i])) Add("column_missing", Ref(i, 0), columns[i], "Required column '" + columns[i] + "' is missing.");
                HeaderOk = r.Errors.Count == before;
            }

            public bool HeaderOk { get; }

            /// <summary>Data rows holding at least one value (fully empty rows are skipped); values under no header are errors, never dropped.</summary>
            public List<int> DataRows()
            {
                var rows = new List<int>();
                for (int row = 1; row < _sheet.RowCount; row++)
                {
                    bool any = false;
                    for (int c = 0; c < XlsxReader.MaxColumns; c++)
                    {
                        if (IsBlank(_sheet.Get(c, row))) continue;
                        if (_cols.ContainsValue(c)) any = true;
                        else Add("cell_unexpected", Ref(c, row), null, Ref(c, row) + " has a value but its column has no header.");
                    }
                    if (any) rows.Add(row);
                }
                return rows;
            }

            /// <summary>Null when blank (absent or empty text); a non-text cell is an error, so "01" can never arrive as 1.</summary>
            public string Text(int row, string col, bool required)
            {
                XlsxValue v = Value(row, col, required);
                if (v == null) return null;
                if (v.Kind == XlsxValueKind.Text) return v.Text;
                Fail(row, col, "text_expected", "must be text (format the cell as Text).");
                return null;
            }

            public long? Integer(int row, string col, long min, long max, bool required)
            {
                XlsxValue v = Value(row, col, required);
                if (v == null) return null;
                if (v.Kind == XlsxValueKind.Number && Math.Floor(v.Number) == v.Number && v.Number >= min && v.Number <= max) return (long)v.Number;
                Fail(row, col, "integer_invalid", "must be an integer " + min + "-" + max + ".");
                return null;
            }

            /// <summary>Number in (0, 10].</summary>
            public double? Ratio(int row, string col, bool required)
            {
                XlsxValue v = Value(row, col, required);
                if (v == null) return null;
                if (v.Kind == XlsxValueKind.Number && v.Number > 0 && v.Number <= 10) return v.Number;
                Fail(row, col, "number_invalid", "must be a number in (0, 10].");
                return null;
            }

            /// <summary>An Excel boolean, or the text TRUE / FALSE (case-insensitive).</summary>
            public bool? Bool(int row, string col, bool required)
            {
                XlsxValue v = Value(row, col, required);
                if (v == null) return null;
                if (v.Kind == XlsxValueKind.Boolean) return v.Boolean;
                if (v.Kind == XlsxValueKind.Text && string.Equals(v.Text, "TRUE", StringComparison.OrdinalIgnoreCase)) return true;
                if (v.Kind == XlsxValueKind.Text && string.Equals(v.Text, "FALSE", StringComparison.OrdinalIgnoreCase)) return false;
                Fail(row, col, "boolean_invalid", "must be TRUE or FALSE.");
                return null;
            }

            public void Fail(int row, string col, string code, string message)
            {
                string cell = Ref(_cols[col], row);
                Add(code, cell, col, cell + " (" + col + ") " + message);
            }

            private XlsxValue Value(int row, string col, bool required)
            {
                XlsxValue v = _sheet.Get(_cols[col], row);
                if (!IsBlank(v)) return v;
                if (required) Fail(row, col, "value_missing", "is required.");
                return null;
            }

            private static bool IsBlank(XlsxValue v) => v == null || (v.Kind == XlsxValueKind.Text && v.Text.Length == 0);

            private string Ref(int column, int row) => _sheet.Name + "!" + XlsxWriter.CellRef(column, row);

            private void Add(string code, string cell, string field, string message) => _r.Errors.Add(Diag(code, _sheet.Name, cell, field, message));
        }

        // ------------------------------------------------------------------ raw JSON access (fail closed)

        internal static IDictionary<string, object> ReadRaw(string project, string file)
        {
            string path = Path.Combine(project, file);
            if (new FileInfo(path).Length > GbtPackLoader.MaxJsonBytes) throw new ProjectFormatException(file, file + " exceeds " + GbtPackLoader.MaxJsonBytes + " bytes.");
            if (!GbtJson.TryParsePackBytes(File.ReadAllBytes(path), out IDictionary<string, object> o, out string err))
                throw new ProjectFormatException(file, file + " is not valid JSON: " + err);
            return o;
        }

        internal static object Get(IDictionary<string, object> o, string key, string file)
            => o.TryGetValue(key, out object v) ? v : throw new ProjectFormatException(file, "Missing field '" + key + "'.");

        internal static IDictionary<string, object> Obj(object v, string file)
            => v as IDictionary<string, object> ?? throw new ProjectFormatException(file, "Expected a JSON object.");

        internal static List<object> Arr(IDictionary<string, object> o, string key, string file)
            => Get(o, key, file) as List<object> ?? throw new ProjectFormatException(file, "Field '" + key + "' must be an array.");

        internal static string Str(IDictionary<string, object> o, string key, string file)
            => Get(o, key, file) as string ?? throw new ProjectFormatException(file, "Field '" + key + "' must be a string.");

        private static long Int(IDictionary<string, object> o, string key, string file)
            => Get(o, key, file) is long l ? l : throw new ProjectFormatException(file, "Field '" + key + "' must be an integer.");

        internal static double Number(IDictionary<string, object> o, string key, string file)
        {
            object v = Get(o, key, file);
            if (v is long l) return l;
            if (v is double d) return d;
            throw new ProjectFormatException(file, "Field '" + key + "' must be a number.");
        }

        private static bool Bool(IDictionary<string, object> o, string key, string file)
            => Get(o, key, file) is bool b ? b : throw new ProjectFormatException(file, "Field '" + key + "' must be true or false.");

        internal static StudioResult Error(StudioResult r, string code, string file, string message)
        {
            r.Errors.Add(StudioDiagnostic.NewError(code, file, null, message));
            return r;
        }

        internal static StudioResult Done(StudioResult r)
        {
            r.Ok = r.Errors.Count == 0;
            return r;
        }

        internal sealed class ProjectFormatException : Exception
        {
            public ProjectFormatException(string file, string message) : base(message) { File = file; }
            public string File { get; }
        }
    }
}
