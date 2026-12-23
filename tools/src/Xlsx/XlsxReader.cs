using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using GbtTemplates;

namespace GBToolsPackStudio
{
    internal enum XlsxValueKind { Text, Number, Boolean }

    /// <summary>A non-blank cell read from a worksheet. The kind is kept distinct so "01" (Text) never turns into 1 (Number).</summary>
    internal sealed class XlsxValue
    {
        private XlsxValue(XlsxValueKind kind, string text, double number, bool boolean)
        {
            Kind = kind;
            Text = text;
            Number = number;
            Boolean = boolean;
        }

        public XlsxValueKind Kind { get; }
        public string Text { get; }
        public double Number { get; }
        public bool Boolean { get; }

        public static XlsxValue FromText(string text) => new XlsxValue(XlsxValueKind.Text, text, 0, false);
        public static XlsxValue FromNumber(double number) => new XlsxValue(XlsxValueKind.Number, null, number, false);
        public static XlsxValue FromBoolean(bool value) => new XlsxValue(XlsxValueKind.Boolean, null, 0, value);
    }

    /// <summary>Cells of one worksheet, addressed by 0-based column/row taken from each cell's A1 reference.</summary>
    internal sealed class XlsxReadSheet
    {
        private readonly Dictionary<long, XlsxValue> _cells = new Dictionary<long, XlsxValue>();

        public XlsxReadSheet(string name) { Name = name; }

        public string Name { get; }

        /// <summary>1 + the highest 0-based row index that holds a value (0 for an empty sheet).</summary>
        public int RowCount { get; private set; }

        /// <summary>Null when the cell is absent or blank.</summary>
        public XlsxValue Get(int column, int row) => _cells.TryGetValue(Key(column, row), out XlsxValue v) ? v : null;

        /// <summary>False when the coordinate was already present (duplicate cell).</summary>
        internal bool Add(int column, int row, XlsxValue value)
        {
            long key = Key(column, row);
            if (_cells.ContainsKey(key)) return false;
            _cells.Add(key, value);
            if (value != null && row + 1 > RowCount) RowCount = row + 1;
            return true;
        }

        private static long Key(int column, int row) => ((long)row << 16) | (uint)column;
    }

    /// <summary>Fail-closed read error. <see cref="Cell"/> is "sheet!A1" when the problem is a specific cell.</summary>
    internal sealed class XlsxReadException : Exception
    {
        public XlsxReadException(string code, string sheet, string cell, string message) : base(message)
        {
            Code = code;
            Sheet = sheet;
            Cell = cell;
        }

        public string Code { get; }
        public string Sheet { get; }
        public string Cell { get; }
    }

    /// <summary>
    /// Pure-BCL, fail-closed OOXML (.xlsx) reader. Sheets are resolved by name through _rels/.rels → workbook →
    /// workbook rels (never by sheetN.xml position). Rejects external relationships, targets outside xl/, DTDs,
    /// formulas, error cells, duplicate or malformed cell references and anything beyond the resource caps.
    /// </summary>
    internal static class XlsxReader
    {
        public const long MaxFileBytes = 32L * 1024 * 1024;
        public const int MaxEntries = 128;
        public const long MaxTotalPartBytes = 64L * 1024 * 1024;
        public const int MaxPartBytes = 16 * 1024 * 1024;
        /// <summary>Header row + 10,000 data rows.</summary>
        public const int MaxRows = 10001;
        public const int MaxColumns = 64;
        public const int MaxSharedStrings = 100000;
        public const long MaxSharedStringChars = 16000000;

        private static readonly XNamespace Main = XlsxWriter.MainNs;
        private static readonly XNamespace Rel = XlsxWriter.RelNs;
        private static readonly XNamespace PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly Regex Escaped = new Regex("_x([0-9A-Fa-f]{4})_", RegexOptions.CultureInvariant);
        private static readonly Regex A1 = new Regex("^([A-Z]{1,3})([1-9][0-9]{0,6})\\z", RegexOptions.CultureInvariant);

        private static readonly XmlReaderSettings XmlSettings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxPartBytes,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            CloseInput = false,
        };

        /// <summary>Reads exactly the named worksheets (ordinal, exact names). Throws <see cref="XlsxReadException"/>.</summary>
        public static Dictionary<string, XlsxReadSheet> Read(string path, IList<string> sheetNames)
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw Fail("xlsx_not_found", "Workbook not found: " + path);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw Fail("reparse_point", "The workbook must not be a link or mount point: " + path);
            if (info.Length > MaxFileBytes) throw Fail("xlsx_too_large", "The workbook exceeds " + MaxFileBytes + " bytes.");
            try
            {
                using (var fs = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Read, false))
                    return new Package(zip).ReadSheets(sheetNames);
            }
            catch (InvalidDataException ex) { throw Fail("xlsx_invalid_zip", "Not a valid .xlsx (ZIP) file: " + ex.Message); }
        }

        /// <summary>Reverses the writer's _xHHHH_ escaping (_x005F_ protects a literal "_xHHHH_").</summary>
        internal static string Decode(string s)
            => s.IndexOf("_x", StringComparison.Ordinal) < 0 ? s
            : Escaped.Replace(s, m => ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());

        /// <summary>"C17" → column 2, row 16 (0-based). False for anything else, including lowercase or leading zeros.</summary>
        internal static bool TryParseRef(string reference, out int column, out int row)
        {
            column = row = -1;
            Match m = reference == null ? null : A1.Match(reference);
            if (m == null || !m.Success) return false;
            int c = 0;
            foreach (char ch in m.Groups[1].Value) c = c * 26 + (ch - 'A' + 1);
            column = c - 1;
            row = int.Parse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture) - 1;
            return true;
        }

        private static XlsxReadException Fail(string code, string message) => new XlsxReadException(code, null, null, message);

        private static XlsxReadException Fail(string code, string sheet, string cell, string message) => new XlsxReadException(code, sheet, cell, message);

        private sealed class Relationship
        {
            public string Id, Type, Target;
        }

        private sealed class Package
        {
            private readonly Dictionary<string, ZipArchiveEntry> _entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            private long _budget = MaxTotalPartBytes;
            private List<string> _shared;

            public Package(ZipArchive zip)
            {
                if (zip.Entries.Count > MaxEntries) throw Fail("xlsx_too_many_entries", "The workbook has more than " + MaxEntries + " ZIP entries.");
                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    if (_entries.ContainsKey(e.FullName)) throw Fail("xlsx_invalid_zip", "Duplicate ZIP entry: " + e.FullName);
                    _entries.Add(e.FullName, e);
                }
            }

            public Dictionary<string, XlsxReadSheet> ReadSheets(IList<string> names)
            {
                string workbook = null;
                foreach (Relationship r in Rels("_rels/.rels", ""))
                    if (r.Type.EndsWith("/officeDocument", StringComparison.Ordinal))
                    {
                        if (workbook != null) throw Fail("xlsx_relationship_invalid", "_rels/.rels declares more than one workbook.");
                        workbook = Followed(r, "_rels/.rels");
                    }
                if (workbook == null) throw Fail("xlsx_relationship_invalid", "_rels/.rels does not reference a workbook.");

                int slash = workbook.LastIndexOf('/');
                string dir = workbook.Substring(0, slash + 1);
                string relsPart = dir + "_rels/" + workbook.Substring(slash + 1) + ".rels";
                var rels = new Dictionary<string, Relationship>(StringComparer.Ordinal);
                string shared = null;
                foreach (Relationship r in Rels(relsPart, dir))
                {
                    if (rels.ContainsKey(r.Id)) throw Fail("xlsx_relationship_invalid", relsPart + ": duplicate relationship id '" + r.Id + "'.");
                    rels.Add(r.Id, r);
                    if (r.Type.EndsWith("/sharedStrings", StringComparison.Ordinal))
                    {
                        if (shared != null) throw Fail("xlsx_relationship_invalid", relsPart + " declares more than one sharedStrings part.");
                        shared = Followed(r, relsPart);
                    }
                }

                XElement root = Load(workbook).Root;
                if (root.Name != Main + "workbook") throw Fail("xlsx_xml_invalid", workbook + " is not a SpreadsheetML workbook.");
                var parts = new Dictionary<string, string>(StringComparer.Ordinal);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (XElement s in root.Elements(Main + "sheets").Elements(Main + "sheet"))
                {
                    string name = (string)s.Attribute("name"), id = (string)s.Attribute(Rel + "id");
                    if (string.IsNullOrEmpty(name) || id == null || !rels.TryGetValue(id, out Relationship r) || !r.Type.EndsWith("/worksheet", StringComparison.Ordinal))
                        throw Fail("xlsx_relationship_invalid", "Sheet '" + name + "' does not resolve to a worksheet part.");
                    if (!seen.Add(name)) throw Fail("xlsx_sheet_duplicate", "Duplicate sheet name: '" + name + "'.");
                    parts.Add(name, Followed(r, relsPart));
                }

                if (shared != null) _shared = ReadSharedStrings(shared);
                var result = new Dictionary<string, XlsxReadSheet>(StringComparer.Ordinal);
                foreach (string name in names)
                {
                    if (!parts.TryGetValue(name, out string part))
                        throw Fail("sheet_missing", name, null, "The workbook has no sheet named exactly '" + name + "'.");
                    result.Add(name, ReadSheet(name, part));
                }
                return result;
            }

            private List<Relationship> Rels(string part, string baseDir)
            {
                XElement root = Load(part).Root;
                if (root.Name != PackageRel + "Relationships") throw Fail("xlsx_xml_invalid", part + " is not a relationships part.");
                var list = new List<Relationship>();
                foreach (XElement e in root.Elements(PackageRel + "Relationship"))
                {
                    string target = (string)e.Attribute("Target") ?? "", mode = (string)e.Attribute("TargetMode");
                    if (mode != null && !string.Equals(mode, "Internal", StringComparison.Ordinal))
                        throw Fail("xlsx_external_relationship", part + ": external relationship '" + target + "' is not allowed.");
                    list.Add(new Relationship { Id = (string)e.Attribute("Id") ?? "", Type = (string)e.Attribute("Type") ?? "", Target = Resolve(baseDir, target) });
                }
                return list;
            }

            /// <summary>Target of a relationship this reader follows: must stay inside xl/.</summary>
            private static string Followed(Relationship r, string source)
            {
                if (r.Target == null || !r.Target.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
                    throw Fail("xlsx_relationship_invalid", source + ": relationship '" + r.Id + "' points outside xl/.");
                return r.Target;
            }

            /// <summary>Package-absolute part name, or null when the target is a URI, uses '\', or climbs above the root.</summary>
            private static string Resolve(string baseDir, string target)
            {
                if (target.Length == 0 || target.IndexOfAny(new[] { '\\', ':', '%', '?', '#' }) >= 0) return null;
                string path = target[0] == '/' ? target.Substring(1) : baseDir + target;
                var segments = new List<string>();
                foreach (string seg in path.Split('/'))
                {
                    if (seg.Length == 0 || seg == ".") continue;
                    if (seg != "..") segments.Add(seg);
                    else if (segments.Count == 0) return null;
                    else segments.RemoveAt(segments.Count - 1);
                }
                return segments.Count == 0 ? null : string.Join("/", segments);
            }

            private XDocument Load(string part)
            {
                if (!_entries.TryGetValue(part, out ZipArchiveEntry entry)) throw Fail("xlsx_part_missing", "Missing workbook part: " + part);
                if (entry.Length > MaxPartBytes) throw Fail("xlsx_part_too_large", part + " exceeds " + MaxPartBytes + " bytes.");
                byte[] bytes;
                using (Stream s = entry.Open()) bytes = ReadBounded(s, part);
                if ((_budget -= bytes.Length) < 0) throw Fail("xlsx_too_large", "Decompressed workbook parts exceed " + MaxTotalPartBytes + " bytes.");
                try
                {
                    using (var ms = new MemoryStream(bytes, false))
                    using (XmlReader reader = XmlReader.Create(ms, XmlSettings))
                        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
                }
                catch (XmlException ex) { throw Fail("xlsx_xml_invalid", part + ": " + ex.Message); }
            }

            private static byte[] ReadBounded(Stream s, string part)
            {
                using (var ms = new MemoryStream())
                {
                    var buffer = new byte[81920];
                    int n;
                    while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (ms.Length + n > MaxPartBytes) throw Fail("xlsx_part_too_large", part + " exceeds " + MaxPartBytes + " bytes.");
                        ms.Write(buffer, 0, n);
                    }
                    return ms.ToArray();
                }
            }

            private List<string> ReadSharedStrings(string part)
            {
                XElement root = Load(part).Root;
                if (root.Name != Main + "sst") throw Fail("xlsx_xml_invalid", part + " is not a shared-strings part.");
                var list = new List<string>();
                long chars = 0;
                foreach (XElement si in root.Elements(Main + "si"))
                {
                    if (list.Count >= MaxSharedStrings) throw Fail("xlsx_too_large", part + " has more than " + MaxSharedStrings + " strings.");
                    string s = RichText(si, null, null);
                    if ((chars += s.Length) > MaxSharedStringChars) throw Fail("xlsx_too_large", part + " exceeds " + MaxSharedStringChars + " characters.");
                    list.Add(s);
                }
                return list;
            }

            private XlsxReadSheet ReadSheet(string name, string part)
            {
                XElement root = Load(part).Root;
                if (root.Name != Main + "worksheet") throw Fail("xlsx_xml_invalid", name, null, part + " is not a worksheet.");
                var sheet = new XlsxReadSheet(name);
                int lastRow = -1;
                foreach (XElement row in root.Elements(Main + "sheetData").Elements(Main + "row"))
                {
                    string rr = (string)row.Attribute("r");
                    int rowIndex = lastRow + 1;
                    if (rr != null && !(int.TryParse(rr, NumberStyles.None, CultureInfo.InvariantCulture, out rowIndex) && rr[0] != '0' && --rowIndex > lastRow))
                        throw Fail("row_ref_invalid", name, null, name + ": row reference '" + rr + "' is invalid or out of order.");
                    if (rowIndex >= MaxRows) throw Fail("sheet_too_large", name, null, name + " has more than " + (MaxRows - 1) + " data rows.");
                    lastRow = rowIndex;
                    foreach (XElement c in row.Elements(Main + "c"))
                    {
                        string r = (string)c.Attribute("r");
                        string cell = name + "!" + (r ?? "?");
                        if (!TryParseRef(r, out int col, out int ri)) throw Fail("cell_ref_invalid", name, cell, cell + ": missing or invalid cell reference.");
                        if (ri != rowIndex) throw Fail("cell_ref_invalid", name, cell, cell + " is not in row " + (rowIndex + 1) + ".");
                        if (col >= MaxColumns) throw Fail("sheet_too_large", name, cell, cell + " is beyond the " + MaxColumns + "-column limit.");
                        if (!sheet.Add(col, ri, ReadCell(c, name, cell))) throw Fail("cell_duplicate", name, cell, cell + " appears more than once.");
                    }
                }
                return sheet;
            }

            private XlsxValue ReadCell(XElement c, string sheet, string cell)
            {
                if (c.Element(Main + "f") != null) throw Fail("cell_formula", sheet, cell, cell + ": formulas are not allowed.");
                string type = (string)c.Attribute("t") ?? "n";
                string v = c.Element(Main + "v")?.Value;
                switch (type)
                {
                    case "e":
                        throw Fail("cell_error", sheet, cell, cell + ": error values are not allowed.");
                    case "inlineStr":
                        XElement inline = c.Element(Main + "is");
                        return XlsxValue.FromText(inline == null ? "" : RichText(inline, sheet, cell));
                    case "s":
                        if (v == null || !int.TryParse(v.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int index) || _shared == null || index >= _shared.Count)
                            throw Fail("shared_string_index_invalid", sheet, cell, cell + ": shared-string index '" + v + "' is invalid.");
                        return XlsxValue.FromText(_shared[index]);
                    case "str":
                        return XlsxValue.FromText(CheckLength(Decode(v ?? ""), sheet, cell));
                    case "b":
                        string b = (v ?? "").Trim();
                        if (b == "1" || b == "true") return XlsxValue.FromBoolean(true);
                        if (b == "0" || b == "false") return XlsxValue.FromBoolean(false);
                        throw Fail("cell_value_invalid", sheet, cell, cell + ": invalid boolean '" + v + "'.");
                    case "n":
                        if (v == null) return null;
                        if (!double.TryParse(v.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || !GbtValidation.IsFinite(d))
                            throw Fail("cell_value_invalid", sheet, cell, cell + ": invalid number '" + v + "'.");
                        return XlsxValue.FromNumber(d);
                    default:
                        throw Fail("cell_type_unsupported", sheet, cell, cell + ": cell type '" + type + "' is not supported.");
                }
            }

            /// <summary>Plain &lt;t&gt; or rich &lt;r&gt;&lt;t&gt; runs; phonetic &lt;rPh&gt; is skipped.</summary>
            private static string RichText(XElement container, string sheet, string cell)
            {
                var sb = new StringBuilder();
                foreach (XElement child in container.Elements())
                    if (child.Name == Main + "t") sb.Append(child.Value);
                    else if (child.Name == Main + "r")
                        foreach (XElement t in child.Elements(Main + "t")) sb.Append(t.Value);
                return CheckLength(Decode(sb.ToString()), sheet, cell);
            }

            private static string CheckLength(string text, string sheet, string cell)
            {
                if (text.Length > XlsxWriter.MaxTextLength)
                    throw Fail("cell_text_too_long", sheet, cell, (cell ?? "shared string") + " is longer than " + XlsxWriter.MaxTextLength + " characters.");
                return text;
            }
        }
    }
}
