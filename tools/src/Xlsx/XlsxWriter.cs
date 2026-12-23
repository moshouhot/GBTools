using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using GbtTemplates;

namespace GBToolsPackStudio
{
    internal enum XlsxCellKind { Blank, Text, Number, Integer, Boolean }

    /// <summary>Typed cell. <c>default</c> is Blank (never written). Text is always an inline string, never a formula.</summary>
    internal readonly struct XlsxCell
    {
        public static readonly XlsxCell Blank = default;

        private XlsxCell(XlsxCellKind kind, string text, double number, long integer, bool boolean)
        {
            Kind = kind;
            Text = text;
            Number = number;
            Integer = integer;
            Boolean = boolean;
        }

        public XlsxCellKind Kind { get; }
        public string Text { get; }
        public double Number { get; }
        public long Integer { get; }
        public bool Boolean { get; }

        public static XlsxCell FromText(string value) => new XlsxCell(XlsxCellKind.Text, value ?? throw new ArgumentNullException(nameof(value)), 0, 0, false);

        public static XlsxCell FromNumber(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentOutOfRangeException(nameof(value), "Cell numbers must be finite.");
            return new XlsxCell(XlsxCellKind.Number, null, value, 0, false);
        }

        public static XlsxCell FromInteger(long value) => new XlsxCell(XlsxCellKind.Integer, null, 0, value, false);

        public static XlsxCell FromBoolean(bool value) => new XlsxCell(XlsxCellKind.Boolean, null, 0, 0, value);
    }

    /// <summary>One worksheet. Rows[0] is the header row (written bold); data rows follow.</summary>
    internal sealed class XlsxSheet
    {
        public XlsxSheet(string name, IList<string> header)
        {
            Name = name;
            var cells = new XlsxCell[header.Count];
            for (int i = 0; i < cells.Length; i++) cells[i] = XlsxCell.FromText(header[i]);
            Rows.Add(cells);
        }

        public string Name { get; }
        public List<XlsxCell[]> Rows { get; } = new List<XlsxCell[]>();
        public int DataRowCount => Rows.Count - 1;

        public void AddRow(params XlsxCell[] cells) => Rows.Add(cells);
    }

    /// <summary>
    /// Minimal, Excel-compliant OOXML (.xlsx) writer: [Content_Types].xml, _rels/.rels, xl/workbook.xml,
    /// xl/_rels/workbook.xml.rels, xl/styles.xml and xl/worksheets/sheetN.xml. Every row and cell carries its A1
    /// reference. Written to a same-directory temp file and moved into place; an existing output is never replaced.
    /// </summary>
    internal static class XlsxWriter
    {
        public const string Extension = ".xlsx";
        public const int MaxColumns = 16384;
        public const int MaxRows = 1048576;
        public const int MaxTextLength = 32767;
        public const int MaxSheetNameLength = 31;
        internal const int HeaderStyle = 1;
        internal const int TextStyle = 2;

        internal const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        internal const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private const string PackageRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
        private const string ContentTypesNs = "http://schemas.openxmlformats.org/package/2006/content-types";
        private const string XmlNs = "http://www.w3.org/XML/1998/namespace";
        private const string CtPrefix = "application/vnd.openxmlformats-officedocument.spreadsheetml.";

        private static readonly DateTimeOffset FixedTimestamp = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private static readonly char[] SheetNameInvalid = { '[', ']', ':', '*', '?', '/', '\\' };
        // Excel decodes _xHHHH_ inside strings; a literal occurrence is protected by escaping its '_' as _x005F_.
        private static readonly Regex EscapeLike = new Regex("_(x[0-9A-Fa-f]{4}_)", RegexOptions.CultureInvariant);

        private static readonly XmlWriterSettings Settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = false,
            CloseOutput = false,
            NewLineHandling = NewLineHandling.Entitize,
        };

        /// <summary>0-based column index → letters: 0 → A, 25 → Z, 26 → AA, 51 → AZ, 16383 → XFD.</summary>
        public static string ColumnName(int index)
        {
            if (index < 0 || index >= MaxColumns) throw new ArgumentOutOfRangeException(nameof(index));
            string s = "";
            for (int n = index + 1; n > 0; n = (n - 1) / 26) s = (char)('A' + (n - 1) % 26) + s;
            return s;
        }

        /// <summary>0-based column/row → A1 reference (0, 0 → "A1").</summary>
        public static string CellRef(int columnIndex, int rowIndex)
        {
            if (rowIndex < 0 || rowIndex >= MaxRows) throw new ArgumentOutOfRangeException(nameof(rowIndex));
            return ColumnName(columnIndex) + (rowIndex + 1).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Writes the workbook. Error codes: output_missing, output_invalid, output_parent_missing, reparse_point,
        /// output_exists, workbook_invalid, io_error. Nothing is left at <paramref name="path"/> on failure.
        /// </summary>
        public static bool TryWrite(string path, IList<XlsxSheet> sheets, out string errorCode, out string error)
        {
            errorCode = null;
            error = null;
            string temp = null;
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return Fail("output_missing", "An output .xlsx path is required.", out errorCode, out error);
                string full = Path.GetFullPath(path);
                string parent = Path.GetDirectoryName(full);
                if (string.IsNullOrEmpty(parent) || Path.GetFileNameWithoutExtension(full).Length == 0 || !full.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
                    return Fail("output_invalid", "Output must be a " + Extension + " file path: " + path, out errorCode, out error);
                if (!Directory.Exists(parent)) return Fail("output_parent_missing", "Output folder does not exist: " + parent, out errorCode, out error);
                if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
                    return Fail("reparse_point", "Output folder must not be a link or mount point: " + parent, out errorCode, out error);
                if (File.Exists(full) || Directory.Exists(full)) return Fail("output_exists", "Output already exists and will not be overwritten: " + full, out errorCode, out error);
                string invalid = CheckSheets(sheets);
                if (invalid != null) return Fail("workbook_invalid", invalid, out errorCode, out error);

                temp = Path.Combine(parent, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N").Substring(0, 12) + ".tmp");
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, true)) WriteParts(zip, sheets);
                    fs.Flush(true);
                }
                File.Move(temp, full); // throws instead of replacing if the target appeared meanwhile
                temp = null;
                return true;
            }
            catch (Exception ex) when (GbtPackCache.IsIo(ex) || ex is XmlException)
            {
                return Fail("io_error", "Writing the workbook failed: " + ex.Message, out errorCode, out error);
            }
            finally { GbtPackArchive.TryDeleteFile(temp); }
        }

        private static bool Fail(string code, string message, out string errorCode, out string error)
        {
            errorCode = code;
            error = message;
            return false;
        }

        /// <summary>Null when the sheets can be written; otherwise an English message naming the sheet (and cell).</summary>
        private static string CheckSheets(IList<XlsxSheet> sheets)
        {
            if (sheets == null || sheets.Count == 0) return "A workbook needs at least one sheet.";
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (XlsxSheet sheet in sheets)
            {
                string n = sheet?.Name;
                if (string.IsNullOrEmpty(n) || n.Length > MaxSheetNameLength || n.IndexOfAny(SheetNameInvalid) >= 0 || n[0] == '\'' || n[n.Length - 1] == '\'' || !IsXmlText(n))
                    return "Invalid sheet name: '" + n + "'.";
                if (!names.Add(n)) return "Duplicate sheet name: '" + n + "'.";
                if (sheet.Rows.Count == 0 || sheet.Rows.Count > MaxRows) return n + ": row count must be 1-" + MaxRows + ".";
                for (int r = 0; r < sheet.Rows.Count; r++)
                {
                    XlsxCell[] row = sheet.Rows[r] ?? new XlsxCell[0];
                    if (row.Length > MaxColumns) return n + ": row " + (r + 1) + " has more than " + MaxColumns + " columns.";
                    for (int c = 0; c < row.Length; c++)
                        if (row[c].Kind == XlsxCellKind.Text && (row[c].Text.Length > MaxTextLength || !IsXmlText(row[c].Text)))
                            return n + "!" + CellRef(c, r) + ": text is longer than " + MaxTextLength + " characters or contains characters XML cannot store.";
                }
            }
            return null;
        }

        private static bool IsXmlText(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (XmlConvert.IsXmlChar(s[i])) continue;
                if (i + 1 < s.Length && XmlConvert.IsXmlSurrogatePair(s[i + 1], s[i])) { i++; continue; }
                return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ parts

        private static void WriteParts(ZipArchive zip, IList<XlsxSheet> sheets)
        {
            int count = sheets.Count;
            Part(zip, "[Content_Types].xml", w =>
            {
                w.WriteStartElement("Types", ContentTypesNs);
                El(w, ContentTypesNs, "Default", "Extension", "rels", "ContentType", "application/vnd.openxmlformats-package.relationships+xml");
                El(w, ContentTypesNs, "Default", "Extension", "xml", "ContentType", "application/xml");
                El(w, ContentTypesNs, "Override", "PartName", "/xl/workbook.xml", "ContentType", CtPrefix + "sheet.main+xml");
                El(w, ContentTypesNs, "Override", "PartName", "/xl/styles.xml", "ContentType", CtPrefix + "styles+xml");
                for (int i = 1; i <= count; i++)
                    El(w, ContentTypesNs, "Override", "PartName", "/xl/worksheets/sheet" + Num(i) + ".xml", "ContentType", CtPrefix + "worksheet+xml");
                w.WriteEndElement();
            });
            Part(zip, "_rels/.rels", w =>
            {
                w.WriteStartElement("Relationships", PackageRelNs);
                El(w, PackageRelNs, "Relationship", "Id", "rId1", "Type", RelNs + "/officeDocument", "Target", "xl/workbook.xml");
                w.WriteEndElement();
            });
            Part(zip, "xl/workbook.xml", w =>
            {
                w.WriteStartElement("workbook", MainNs);
                w.WriteAttributeString("xmlns", "r", null, RelNs);
                w.WriteStartElement("sheets", MainNs);
                for (int i = 1; i <= count; i++)
                {
                    w.WriteStartElement("sheet", MainNs);
                    w.WriteAttributeString("name", sheets[i - 1].Name);
                    w.WriteAttributeString("sheetId", Num(i));
                    w.WriteAttributeString("id", RelNs, "rId" + Num(i));
                    w.WriteEndElement();
                }
                w.WriteEndElement();
                w.WriteEndElement();
            });
            Part(zip, "xl/_rels/workbook.xml.rels", w =>
            {
                w.WriteStartElement("Relationships", PackageRelNs);
                for (int i = 1; i <= count; i++)
                    El(w, PackageRelNs, "Relationship", "Id", "rId" + Num(i), "Type", RelNs + "/worksheet", "Target", "worksheets/sheet" + Num(i) + ".xml");
                El(w, PackageRelNs, "Relationship", "Id", "rId" + Num(count + 1), "Type", RelNs + "/styles", "Target", "styles.xml");
                w.WriteEndElement();
            });
            Part(zip, "xl/styles.xml", WriteStyles);
            for (int i = 0; i < count; i++)
            {
                XlsxSheet sheet = sheets[i];
                Part(zip, "xl/worksheets/sheet" + Num(i + 1) + ".xml", w => WriteSheet(w, sheet));
            }
        }

        /// <summary>cellXfs: 0 = default, 1 = bold header, 2 = text ("@", so edits keep leading zeros). Default font, 2 fills, 1 border.</summary>
        private static void WriteStyles(XmlWriter w)
        {
            w.WriteStartElement("styleSheet", MainNs);
            w.WriteStartElement("fonts", MainNs);
            w.WriteAttributeString("count", "2");
            for (int bold = 0; bold < 2; bold++)
            {
                w.WriteStartElement("font", MainNs);
                if (bold == 1) El(w, MainNs, "b");
                El(w, MainNs, "sz", "val", "11");
                El(w, MainNs, "name", "val", "Calibri");
                El(w, MainNs, "family", "val", "2");
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteStartElement("fills", MainNs);
            w.WriteAttributeString("count", "2");
            foreach (string pattern in new[] { "none", "gray125" })
            {
                w.WriteStartElement("fill", MainNs);
                El(w, MainNs, "patternFill", "patternType", pattern);
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteStartElement("borders", MainNs);
            w.WriteAttributeString("count", "1");
            w.WriteStartElement("border", MainNs);
            foreach (string side in new[] { "left", "right", "top", "bottom", "diagonal" }) El(w, MainNs, side);
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteStartElement("cellStyleXfs", MainNs);
            w.WriteAttributeString("count", "1");
            El(w, MainNs, "xf", "numFmtId", "0", "fontId", "0", "fillId", "0", "borderId", "0");
            w.WriteEndElement();
            w.WriteStartElement("cellXfs", MainNs);
            w.WriteAttributeString("count", "3");
            El(w, MainNs, "xf", "numFmtId", "0", "fontId", "0", "fillId", "0", "borderId", "0", "xfId", "0");
            El(w, MainNs, "xf", "numFmtId", "0", "fontId", "1", "fillId", "0", "borderId", "0", "xfId", "0", "applyFont", "1");
            El(w, MainNs, "xf", "numFmtId", "49", "fontId", "0", "fillId", "0", "borderId", "0", "xfId", "0", "applyNumberFormat", "1");
            w.WriteEndElement();
            w.WriteStartElement("cellStyles", MainNs);
            w.WriteAttributeString("count", "1");
            El(w, MainNs, "cellStyle", "name", "Normal", "xfId", "0", "builtinId", "0");
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WriteSheet(XmlWriter w, XlsxSheet sheet)
        {
            int lastCol = 0;
            foreach (XlsxCell[] row in sheet.Rows)
                if (row != null)
                    for (int c = row.Length - 1; c >= lastCol; c--)
                        if (row[c].Kind != XlsxCellKind.Blank) { lastCol = c + 1; break; }

            w.WriteStartElement("worksheet", MainNs);
            El(w, MainNs, "dimension", "ref", lastCol == 0 ? "A1" : "A1:" + CellRef(lastCol - 1, sheet.Rows.Count - 1));
            w.WriteStartElement("sheetViews", MainNs);
            w.WriteStartElement("sheetView", MainNs);
            w.WriteAttributeString("workbookViewId", "0");
            El(w, MainNs, "pane", "ySplit", "1", "topLeftCell", "A2", "activePane", "bottomLeft", "state", "frozen");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteStartElement("sheetData", MainNs);
            for (int r = 0; r < sheet.Rows.Count; r++)
            {
                w.WriteStartElement("row", MainNs);
                w.WriteAttributeString("r", Num(r + 1));
                XlsxCell[] row = sheet.Rows[r] ?? new XlsxCell[0];
                for (int c = 0; c < row.Length; c++) WriteCell(w, row[c], CellRef(c, r), r == 0);
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WriteCell(XmlWriter w, XlsxCell cell, string reference, bool header)
        {
            if (cell.Kind == XlsxCellKind.Blank) return;
            w.WriteStartElement("c", MainNs);
            w.WriteAttributeString("r", reference);
            if (header) w.WriteAttributeString("s", Num(HeaderStyle));
            switch (cell.Kind)
            {
                case XlsxCellKind.Text:
                    if (!header) w.WriteAttributeString("s", Num(TextStyle));
                    w.WriteAttributeString("t", "inlineStr");
                    w.WriteStartElement("is", MainNs);
                    w.WriteStartElement("t", MainNs);
                    w.WriteAttributeString("xml", "space", XmlNs, "preserve");
                    w.WriteString(EscapeLike.Replace(cell.Text, "_x005F_$1"));
                    w.WriteEndElement();
                    w.WriteEndElement();
                    break;
                case XlsxCellKind.Number:
                    w.WriteElementString("v", MainNs, cell.Number.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case XlsxCellKind.Integer:
                    w.WriteElementString("v", MainNs, cell.Integer.ToString(CultureInfo.InvariantCulture));
                    break;
                case XlsxCellKind.Boolean:
                    w.WriteAttributeString("t", "b");
                    w.WriteElementString("v", MainNs, cell.Boolean ? "1" : "0");
                    break;
            }
            w.WriteEndElement();
        }

        private static void Part(ZipArchive zip, string name, Action<XmlWriter> body)
        {
            ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            entry.LastWriteTime = FixedTimestamp;
            using (Stream s = entry.Open())
            using (XmlWriter w = XmlWriter.Create(s, Settings))
            {
                w.WriteStartDocument(true);
                body(w);
                w.WriteEndDocument();
            }
        }

        /// <summary>Empty element with attribute name/value pairs.</summary>
        private static void El(XmlWriter w, string ns, string name, params string[] attributes)
        {
            w.WriteStartElement(name, ns);
            for (int i = 0; i + 1 < attributes.Length; i += 2) w.WriteAttributeString(attributes[i], attributes[i + 1]);
            w.WriteEndElement();
        }

        private static string Num(int value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
