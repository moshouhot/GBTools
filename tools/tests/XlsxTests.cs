using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using GbtTemplates;
using Xunit;

namespace GBToolsPackStudio.Tests
{
    /// <summary>V15-S3d/S3e: pure-managed .xlsx writer and reader, three-sheet pack workbook export and import (layers / styles / disciplines).</summary>
    public sealed class XlsxTests : IDisposable
    {
        private static readonly XNamespace M = XlsxWriter.MainNs;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private static readonly string[] ExpectedParts =
        {
            "[Content_Types].xml", "_rels/.rels", "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "xl/styles.xml",
            "xl/worksheets/sheet1.xml", "xl/worksheets/sheet2.xml", "xl/worksheets/sheet3.xml",
        };

        private readonly string _root;

        public XlsxTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "gbt-studio-xlsx-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        // ------------------------------------------------------------------ helpers

        private string P(params string[] parts) => Path.Combine(new[] { _root }.Concat(parts).ToArray());

        private static string Describe(StudioResult r) => string.Join("; ", r.Errors.Select(e => e.Code + " " + e.File + " " + e.Message));

        private static List<string> Codes(StudioResult r) => r.Errors.Select(e => e.Code).ToList();

        private string NewProject()
        {
            string dir = P("proj");
            StudioResult r = StudioService.NewProject(new NewProjectRequest { Id = "example-institute", Name = "示例设计院", OutputDirectory = dir });
            Assert.True(r.Ok, Describe(r));
            return dir;
        }

        private static IDictionary<string, object> ReadJson(string path)
        {
            Assert.True(GbtJson.TryParsePackBytes(File.ReadAllBytes(path), out IDictionary<string, object> o, out string err), err);
            return o;
        }

        private static void WriteJson(string path, object value) => File.WriteAllText(path, StudioJson.Serialize(value, true) + "\n", Utf8);

        private static Dictionary<string, object> Discipline(IDictionary<string, object> template, string name, string code)
        {
            var d = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["name"] = name,
                ["code"] = code,
                ["fields"] = ((List<object>)template["fields"]).ToList(),
                ["decimals"] = template["decimals"],
                ["textFactor"] = template["textFactor"],
                ["useSlashTicks"] = template["useSlashTicks"],
            };
            return d;
        }

        private static Dictionary<string, object> Layer(string name, long aci, string linetype, long weight, bool plottable) =>
            new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["name"] = name, ["aci"] = aci, ["linetype"] = linetype, ["lineWeightHundredthsMm"] = weight, ["isPlottable"] = plottable,
            };

        /// <summary>
        /// New project rewritten with: per-discipline papers / framePapers / recommendedScales on 建筑 only, code "01",
        /// a "=TEXT" field, Chinese layer names, bigFontFile "", and a dimension object with omitted fields.
        /// </summary>
        private string CustomProject()
        {
            string dir = NewProject();
            string disciplinesPath = Path.Combine(dir, "disciplines.json");
            var template = (IDictionary<string, object>)((List<object>)ReadJson(disciplinesPath)["items"])[0];

            Dictionary<string, object> arch = Discipline(template, "建筑", "01");
            var fields = new List<object> { "=TEXT" };
            for (int i = 2; i <= GbtCatalog.FieldCount; i++) fields.Add("字段" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture));
            arch["fields"] = fields;
            arch["decimals"] = 0L;
            arch["textFactor"] = 1.5;
            arch["useSlashTicks"] = true;
            arch["papers"] = new List<object> { GbtCatalog.Papers[0].Name };
            arch["framePapers"] = new List<object>();
            arch["recommendedScales"] = new List<object> { 100L, 0.5 };

            Dictionary<string, object> structure = Discipline(template, "结构", "JG");
            structure["decimals"] = 2L;
            structure["textFactor"] = 1L;
            structure["useSlashTicks"] = false;
            WriteJson(disciplinesPath, new Dictionary<string, object> { ["items"] = new List<object> { arch, structure } });

            WriteJson(Path.Combine(dir, "layers.json"), new Dictionary<string, object>
            {
                ["common"] = new List<object> { Layer("STD-粗实线", 7, "Continuous", 50, true), Layer("STD-辅助", 8, "DASHED", 13, false) },
                ["groups"] = new List<object>
                {
                    new Dictionary<string, object> { ["discipline"] = "建筑", ["layers"] = new List<object> { Layer("STD-墙体", 7, "Continuous", 70, true) } },
                },
            });

            string stylesPath = Path.Combine(dir, "styles.json");
            var text = new Dictionary<string, object>((IDictionary<string, object>)ReadJson(stylesPath)["text"], StringComparer.Ordinal) { ["bigFontFile"] = "" };
            WriteJson(stylesPath, new Dictionary<string, object>
            {
                ["text"] = text,
                ["dimension"] = new Dictionary<string, object> { ["arrowScale"] = 1.25, ["decimals"] = 1L, ["alignDimTextWithDimensionLine"] = false },
            });
            return dir;
        }

        private static readonly XmlReaderSettings SafeXml = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

        /// <summary>Every entry parsed with DTDs prohibited; keyed by entry name.</summary>
        private static Dictionary<string, XDocument> OpenParts(string xlsx)
        {
            var parts = new Dictionary<string, XDocument>(StringComparer.Ordinal);
            using (ZipArchive zip = ZipFile.OpenRead(xlsx))
                foreach (ZipArchiveEntry e in zip.Entries)
                    using (Stream s = e.Open())
                    using (XmlReader reader = XmlReader.Create(s, SafeXml))
                        parts.Add(e.FullName, XDocument.Load(reader));
            return parts;
        }

        /// <summary>Cells of a worksheet keyed by their A1 reference.</summary>
        private static Dictionary<string, XElement> Cells(XDocument sheet) =>
            sheet.Descendants(M + "c").ToDictionary(c => (string)c.Attribute("r"), StringComparer.Ordinal);

        private static string InlineText(XElement cell)
        {
            Assert.Equal("inlineStr", (string)cell.Attribute("t"));
            Assert.Null(cell.Element(M + "v"));
            return cell.Element(M + "is").Element(M + "t").Value;
        }

        private static string Value(XElement cell) => cell.Element(M + "v").Value;

        /// <summary>Rows are r=1..n in order; every cell's r is A1 on its own row, columns strictly increasing.</summary>
        private static void AssertAddresses(XDocument sheet)
        {
            var a1 = new Regex("^([A-Z]{1,3})([1-9][0-9]*)$");
            int expectedRow = 1;
            foreach (XElement row in sheet.Descendants(M + "row"))
            {
                Assert.Equal(expectedRow.ToString(System.Globalization.CultureInfo.InvariantCulture), (string)row.Attribute("r"));
                int lastCol = -1;
                foreach (XElement c in row.Elements(M + "c"))
                {
                    Match m = a1.Match((string)c.Attribute("r") ?? "");
                    Assert.True(m.Success, "bad cell ref: " + (string)c.Attribute("r"));
                    Assert.Equal(expectedRow.ToString(System.Globalization.CultureInfo.InvariantCulture), m.Groups[2].Value);
                    int col = 0;
                    foreach (char ch in m.Groups[1].Value) col = col * 26 + (ch - 'A' + 1);
                    Assert.True(col - 1 > lastCol, "columns out of order in row " + expectedRow);
                    Assert.Equal(m.Groups[1].Value, XlsxWriter.ColumnName(col - 1));
                    lastCol = col - 1;
                }
                expectedRow++;
            }
        }

        private static StudioResult Export(string project, string output) => StudioService.ExportXlsx(project, output);

        // ------------------------------------------------------------------ A1 helpers

        [Theory]
        [InlineData(0, "A")]
        [InlineData(1, "B")]
        [InlineData(25, "Z")]
        [InlineData(26, "AA")]
        [InlineData(51, "AZ")]
        [InlineData(52, "BA")]
        [InlineData(701, "ZZ")]
        [InlineData(702, "AAA")]
        [InlineData(16383, "XFD")]
        public void ColumnName_MapsZeroBasedIndex(int index, string expected)
        {
            Assert.Equal(expected, XlsxWriter.ColumnName(index));
        }

        [Fact]
        public void ColumnName_RejectsOutOfRange()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => XlsxWriter.ColumnName(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => XlsxWriter.ColumnName(16384));
        }

        [Fact]
        public void CellRef_IsColumnLettersPlusOneBasedRow()
        {
            Assert.Equal("A1", XlsxWriter.CellRef(0, 0));
            Assert.Equal("T2", XlsxWriter.CellRef(19, 1));
            Assert.Equal("AZ10", XlsxWriter.CellRef(51, 9));
        }

        [Fact]
        public void XlsxCell_RejectsNonFiniteNumbersAndNullText()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => XlsxCell.FromNumber(double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => XlsxCell.FromNumber(double.PositiveInfinity));
            Assert.Throws<ArgumentNullException>(() => XlsxCell.FromText(null));
            Assert.Equal(XlsxCellKind.Blank, XlsxCell.Blank.Kind);
        }

        // ------------------------------------------------------------------ writer

        [Fact]
        public void Writer_WideSheet_AddressesBeyondZ_AndEscapesLiteralXmlEscapes()
        {
            var header = Enumerable.Range(0, 28).Select(i => "h" + i).ToList();
            var sheet = new XlsxSheet("wide", header);
            var row = new XlsxCell[28];
            row[0] = XlsxCell.FromText("_x0041_");
            row[26] = XlsxCell.FromNumber(0.1);
            row[27] = XlsxCell.FromInteger(-3);
            sheet.AddRow(row);
            string path = P("wide.xlsx");

            Assert.True(XlsxWriter.TryWrite(path, new[] { sheet }, out string code, out string err), code + " " + err);

            XDocument ws = OpenParts(path)["xl/worksheets/sheet1.xml"];
            AssertAddresses(ws);
            Assert.Equal("A1:AB2", (string)ws.Descendants(M + "dimension").Single().Attribute("ref"));
            Dictionary<string, XElement> cells = Cells(ws);
            Assert.Equal("h27", InlineText(cells["AB1"]));
            Assert.Equal("1", (string)cells["AB1"].Attribute("s"));
            Assert.Equal("_x005F_x0041_", InlineText(cells["A2"]));
            Assert.Equal("0.1", Value(cells["AA2"]));
            Assert.Null(cells["AA2"].Attribute("t"));
            Assert.Equal("-3", Value(cells["AB2"]));
            Assert.DoesNotContain("B2", cells.Keys);
        }

        [Theory]
        [InlineData("bad/name")]
        [InlineData("'quoted'")]
        [InlineData("")]
        [InlineData("a-name-that-is-longer-than-31-chars")]
        public void Writer_InvalidSheetName_FailsWithoutOutput(string name)
        {
            string path = P("bad.xlsx");
            Assert.False(XlsxWriter.TryWrite(path, new[] { new XlsxSheet(name, new[] { "h" }) }, out string code, out _));
            Assert.Equal("workbook_invalid", code);
            Assert.False(File.Exists(path));
            Assert.Empty(Directory.GetFiles(_root));
        }

        [Fact]
        public void Writer_ControlCharacterText_FailsNamingCell()
        {
            var sheet = new XlsxSheet("s", new[] { "a", "b" });
            sheet.AddRow(XlsxCell.FromText("ok"), XlsxCell.FromText("bad\u0001"));
            Assert.False(XlsxWriter.TryWrite(P("ctl.xlsx"), new[] { sheet }, out string code, out string err));
            Assert.Equal("workbook_invalid", code);
            Assert.Contains("s!B2", err);
            Assert.Empty(Directory.GetFiles(_root));
        }

        [Fact]
        public void Writer_DuplicateSheetNames_Rejected()
        {
            var sheets = new[] { new XlsxSheet("Data", new[] { "h" }), new XlsxSheet("data", new[] { "h" }) };
            Assert.False(XlsxWriter.TryWrite(P("dup.xlsx"), sheets, out string code, out _));
            Assert.Equal("workbook_invalid", code);
        }

        [Fact]
        public void Writer_MissingParent_And_NonXlsx_Rejected()
        {
            var sheets = new[] { new XlsxSheet("s", new[] { "h" }) };
            Assert.False(XlsxWriter.TryWrite(P("no-such-dir", "x.xlsx"), sheets, out string code, out _));
            Assert.Equal("output_parent_missing", code);
            Assert.False(XlsxWriter.TryWrite(P("x.csv"), sheets, out code, out _));
            Assert.Equal("output_invalid", code);
            Assert.False(XlsxWriter.TryWrite(" ", sheets, out code, out _));
            Assert.Equal("output_missing", code);
        }

        // ------------------------------------------------------------------ export

        [Fact]
        public void Export_NewProject_WritesThreeSheetWorkbook()
        {
            string project = NewProject();
            string output = P("new.xlsx");

            StudioResult r = Export(project, output);

            Assert.True(r.Ok, Describe(r));
            Assert.Equal("export-xlsx", r.Command);
            Assert.Equal("example-institute", r.PackId);
            Assert.False(string.IsNullOrEmpty(r.Version));
            Assert.Equal(Path.GetFullPath(output), r.Data["xlsxPath"]);
            var counts = (IDictionary<string, object>)r.Data["sheets"];
            Assert.Equal(1, counts[PackWorkbook.StylesSheet]);
            Assert.True((int)counts[PackWorkbook.LayersSheet] > 0);
            Assert.True((int)counts[PackWorkbook.DisciplinesSheet] > 0);

            Dictionary<string, XDocument> parts = OpenParts(output);
            Assert.Equal(ExpectedParts.OrderBy(p => p, StringComparer.Ordinal), parts.Keys.OrderBy(p => p, StringComparer.Ordinal));
            Assert.Equal(new[] { "layers", "styles", "disciplines" },
                parts["xl/workbook.xml"].Descendants(M + "sheet").Select(s => (string)s.Attribute("name")));
            for (int i = 1; i <= 3; i++) AssertAddresses(parts["xl/worksheets/sheet" + i + ".xml"]);

            Dictionary<string, XElement> disciplines = Cells(parts["xl/worksheets/sheet3.xml"]);
            Assert.Equal("recommendedScales", InlineText(disciplines["T1"]));
            Assert.Equal((int)counts[PackWorkbook.DisciplinesSheet] + 1, parts["xl/worksheets/sheet3.xml"].Descendants(M + "row").Count());
            Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
        }

        [Fact]
        public void Export_CustomProject_PreservesRawShapeAndTypes()
        {
            string project = CustomProject();
            string output = P("custom.xlsx");

            StudioResult r = Export(project, output);
            Assert.True(r.Ok, Describe(r));
            var counts = (IDictionary<string, object>)r.Data["sheets"];
            Assert.Equal(3, counts["layers"]);
            Assert.Equal(1, counts["styles"]);
            Assert.Equal(2, counts["disciplines"]);

            Dictionary<string, XDocument> parts = OpenParts(output);
            Assert.Equal(8, parts.Count);
            foreach (string part in ExpectedParts) Assert.Contains(part, parts.Keys);
            foreach (XDocument doc in parts.Values) Assert.Empty(doc.Descendants(M + "f"));

            // [Content_Types] / rels / styles
            XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";
            List<string> overrides = parts["[Content_Types].xml"].Descendants(ct + "Override").Select(o => (string)o.Attribute("PartName")).ToList();
            Assert.Contains("/xl/workbook.xml", overrides);
            Assert.Contains("/xl/styles.xml", overrides);
            Assert.Contains("/xl/worksheets/sheet3.xml", overrides);
            XElement boldXf = parts["xl/styles.xml"].Descendants(M + "cellXfs").Single().Elements(M + "xf").ElementAt(XlsxWriter.HeaderStyle);
            Assert.Equal("1", (string)boldXf.Attribute("fontId"));
            Assert.NotNull(parts["xl/styles.xml"].Descendants(M + "font").ElementAt(1).Element(M + "b"));

            // layers: common rows have no discipline cell; group rows carry it
            XDocument layersDoc = parts["xl/worksheets/sheet1.xml"];
            AssertAddresses(layersDoc);
            Dictionary<string, XElement> layers = Cells(layersDoc);
            Assert.Equal(PackWorkbook.LayerColumns, Enumerable.Range(0, 6).Select(c => InlineText(layers[XlsxWriter.CellRef(c, 0)])));
            Assert.All(Enumerable.Range(0, 6), c => Assert.Equal("1", (string)layers[XlsxWriter.CellRef(c, 0)].Attribute("s")));
            Assert.DoesNotContain("A2", layers.Keys);
            Assert.DoesNotContain("A3", layers.Keys);
            Assert.Equal("STD-粗实线", InlineText(layers["B2"]));
            Assert.Equal("7", Value(layers["C2"]));
            Assert.Null(layers["C2"].Attribute("t"));
            Assert.Equal("50", Value(layers["E2"]));
            Assert.Equal("b", (string)layers["F2"].Attribute("t"));
            Assert.Equal("1", Value(layers["F2"]));
            Assert.Equal("DASHED", InlineText(layers["D3"]));
            Assert.Equal("0", Value(layers["F3"]));
            Assert.Equal("建筑", InlineText(layers["A4"]));
            Assert.Equal("STD-墙体", InlineText(layers["B4"]));
            Assert.Equal("70", Value(layers["E4"]));

            // styles: bigFontFile "" stays text; omitted dimension fields have no cell
            XDocument stylesDoc = parts["xl/worksheets/sheet2.xml"];
            AssertAddresses(stylesDoc);
            Dictionary<string, XElement> styles = Cells(stylesDoc);
            Assert.Equal(PackWorkbook.StyleColumns, Enumerable.Range(0, 12).Select(c => InlineText(styles[XlsxWriter.CellRef(c, 0)])));
            Assert.Equal("", InlineText(styles["D2"]));
            foreach (string blank in new[] { "E2", "G2", "H2", "I2", "J2" }) Assert.DoesNotContain(blank, styles.Keys);
            Assert.Equal("1.25", Value(styles["F2"]));
            Assert.Null(styles["F2"].Attribute("t"));
            Assert.Equal("1", Value(styles["K2"]));
            Assert.Equal("b", (string)styles["L2"].Attribute("t"));
            Assert.Equal("0", Value(styles["L2"]));
            Assert.Equal("A1:L2", (string)stylesDoc.Descendants(M + "dimension").Single().Attribute("ref"));

            // disciplines: leading-zero code and "=" text are inline strings; arrays are canonical JSON text; absent → no cell
            XDocument discDoc = parts["xl/worksheets/sheet3.xml"];
            AssertAddresses(discDoc);
            Dictionary<string, XElement> disc = Cells(discDoc);
            Assert.Equal(20, PackWorkbook.DisciplineColumns.Length);
            Assert.Equal(PackWorkbook.DisciplineColumns, Enumerable.Range(0, 20).Select(c => InlineText(disc[XlsxWriter.CellRef(c, 0)])));
            Assert.Equal("field01", InlineText(disc["C1"]));
            Assert.Equal("field12", InlineText(disc["N1"]));
            Assert.Equal("建筑", InlineText(disc["A2"]));
            Assert.Equal("01", InlineText(disc["B2"]));
            Assert.Equal("=TEXT", InlineText(disc["C2"]));
            Assert.Equal("2", (string)disc["C2"].Attribute("s"));
            Assert.Equal("字段12", InlineText(disc["N2"]));
            Assert.Equal("0", Value(disc["O2"]));
            Assert.Equal("1.5", Value(disc["P2"]));
            Assert.Equal("b", (string)disc["Q2"].Attribute("t"));
            Assert.Equal("1", Value(disc["Q2"]));
            Assert.Equal("[\"" + GbtCatalog.Papers[0].Name + "\"]", InlineText(disc["R2"]));
            Assert.Equal("[]", InlineText(disc["S2"]));
            Assert.Equal("[100,0.5]", InlineText(disc["T2"]));
            Assert.Equal("结构", InlineText(disc["A3"]));
            Assert.Equal("JG", InlineText(disc["B3"]));
            Assert.Equal("1", Value(disc["P3"]));
            Assert.Equal("0", Value(disc["Q3"]));
            foreach (string blank in new[] { "R3", "S3", "T3" }) Assert.DoesNotContain(blank, disc.Keys);
            Assert.Equal("A1:T3", (string)discDoc.Descendants(M + "dimension").Single().Attribute("ref"));
        }

        [Fact]
        public void Export_RawUtf8_ContainsChineseBytes()
        {
            string output = P("utf8.xlsx");
            Assert.True(Export(CustomProject(), output).Ok);
            using (ZipArchive zip = ZipFile.OpenRead(output))
            using (var ms = new MemoryStream())
            {
                using (Stream s = zip.GetEntry("xl/worksheets/sheet3.xml").Open()) s.CopyTo(ms);
                byte[] bytes = ms.ToArray();
                Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "no BOM expected");
                string xml = Encoding.UTF8.GetString(bytes);
                Assert.Contains("encoding=\"utf-8\"", xml, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("建筑", xml);
                Assert.Contains("结构", xml);
            }
        }

        [Fact]
        public void Export_ExistingOutput_RefusedAndUntouched()
        {
            string project = NewProject();
            string output = P("exists.xlsx");
            byte[] original = { 1, 2, 3, 4 };
            File.WriteAllBytes(output, original);

            StudioResult r = Export(project, output);

            Assert.False(r.Ok);
            Assert.Equal(new[] { "output_exists" }, Codes(r));
            Assert.Equal(original, File.ReadAllBytes(output));
        }

        [Fact]
        public void Export_NonXlsxOutput_Rejected()
        {
            string output = P("out.csv");
            StudioResult r = Export(NewProject(), output);
            Assert.Equal(new[] { "output_invalid" }, Codes(r));
            Assert.False(File.Exists(output));
        }

        [Fact]
        public void Export_MissingOutput_Rejected()
        {
            Assert.Equal(new[] { "output_missing" }, Codes(Export(NewProject(), null)));
        }

        [Fact]
        public void Export_MissingProject_Rejected()
        {
            string output = P("x.xlsx");
            Assert.Equal(new[] { "project_not_found" }, Codes(Export(P("nope"), output)));
            Assert.Equal(new[] { "project_missing" }, Codes(Export("", output)));
            Assert.False(File.Exists(output));
        }

        [Fact]
        public void Export_DirectoryWithoutProjectJson_Rejected()
        {
            string dir = P("release-like");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "disciplines.json"), "{\"items\":[]}", Utf8);
            Assert.Equal(new[] { "project_json_missing" }, Codes(Export(dir, P("x.xlsx"))));
        }

        [Fact]
        public void Export_BrokenProject_FailsWithoutOutput()
        {
            string project = NewProject();
            File.WriteAllText(Path.Combine(project, "layers.json"), "{\"common\":[", Utf8);
            string output = P("broken.xlsx");

            StudioResult r = Export(project, output);

            Assert.False(r.Ok);
            Assert.NotEmpty(r.Errors);
            Assert.False(File.Exists(output));
            Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
        }

        [Fact]
        public void Export_InvalidLayerValue_FailsValidation()
        {
            string project = CustomProject();
            string layersPath = Path.Combine(project, "layers.json");
            string json = File.ReadAllText(layersPath, Utf8);
            Assert.Contains("\"aci\": 8,", json);
            File.WriteAllText(layersPath, json.Replace("\"aci\": 8,", "\"aci\": 300,"), Utf8);
            string output = P("invalid.xlsx");

            Assert.False(Export(project, output).Ok);
            Assert.False(File.Exists(output));
        }

        // ------------------------------------------------------------------ import helpers (V15-S3e)

        private static readonly XNamespace R = XlsxWriter.RelNs;
        private static readonly XNamespace PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
        private const string LayersPart = "xl/worksheets/sheet1.xml";
        private const string StylesPart = "xl/worksheets/sheet2.xml";
        private const string DisciplinesPart = "xl/worksheets/sheet3.xml";
        private const string WorkbookRels = "xl/_rels/workbook.xml.rels";

        private string Imported => P("imported");

        /// <summary>Exports the project to book.xlsx.</summary>
        private string Book(string project)
        {
            string xlsx = P("book.xlsx");
            StudioResult r = Export(project, xlsx);
            Assert.True(r.Ok, Describe(r));
            return xlsx;
        }

        private static void ReplacePart(string xlsx, string part, string xml)
        {
            using (ZipArchive zip = ZipFile.Open(xlsx, ZipArchiveMode.Update))
            {
                zip.GetEntry(part)?.Delete();
                using (Stream s = zip.CreateEntry(part).Open())
                {
                    byte[] bytes = Utf8.GetBytes(xml);
                    s.Write(bytes, 0, bytes.Length);
                }
            }
        }

        private static void Mutate(string xlsx, string part, Action<XDocument> change)
        {
            XDocument doc = OpenParts(xlsx)[part];
            change(doc);
            ReplacePart(xlsx, part, doc.ToString(SaveOptions.DisableFormatting));
        }

        private static void SetValue(XElement cell, string type, string value)
        {
            cell.RemoveNodes();
            cell.SetAttributeValue("t", type);
            cell.Add(new XElement(M + "v", value));
        }

        private static void SetText(XElement cell, string text)
        {
            cell.RemoveNodes();
            cell.SetAttributeValue("t", "inlineStr");
            cell.Add(new XElement(M + "is", new XElement(M + "t", text)));
        }

        private static XElement Row(XDocument sheet, int row) =>
            sheet.Descendants(M + "row").Single(e => (int)e.Attribute("r") == row);

        private static XElement AddCell(XElement row, string reference)
        {
            var cell = new XElement(M + "c", new XAttribute("r", reference));
            row.Add(cell);
            return cell;
        }

        /// <summary>"relative/path:base64" of every file, ordinal order.</summary>
        private static List<string> Snapshot(string dir) =>
            Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                .Select(f => f.Substring(dir.Length + 1).Replace('\\', '/') + ":" + Convert.ToBase64String(File.ReadAllBytes(f)))
                .OrderBy(s => s, StringComparer.Ordinal).ToList();

        /// <summary>Key-order-independent text of parsed JSON; 1 and 1.0 are the same number.</summary>
        private static string Canon(object v)
        {
            System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
            switch (v)
            {
                case null: return "null";
                case IDictionary<string, object> o:
                    return "{" + string.Join(",", o.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + ":" + Canon(k.Value))) + "}";
                case List<object> list: return "[" + string.Join(",", list.Select(Canon)) + "]";
                case long l: return ((double)l).ToString("R", inv);
                case double d: return d.ToString("R", inv);
                case string s: return "\"" + s + "\"";
                default: return v.ToString();
            }
        }

        private static void AssertSameSheetsData(string expectedProject, string actualProject)
        {
            foreach (string file in new[] { "disciplines.json", "layers.json", "styles.json" })
                Assert.Equal(Canon(ReadJson(Path.Combine(expectedProject, file))), Canon(ReadJson(Path.Combine(actualProject, file))));
        }

        /// <summary>Exact "code@sheet!cell" list, base project byte-identical, no output and no staging folder.</summary>
        private void AssertImportFails(string xlsx, string project, params string[] expected)
        {
            List<string> before = Snapshot(project);

            StudioResult r = StudioService.ImportXlsx(xlsx, project, Imported);

            Assert.False(r.Ok);
            Assert.Equal(expected, r.Errors.Select(e => e.Code + "@" + e.Cell));
            Assert.Null(r.OutputDirectory);
            Assert.Equal(before, Snapshot(project));
            Assert.Equal(new[] { "proj" }, Directory.GetDirectories(_root).Select(Path.GetFileName));
        }

        /// <summary>
        /// Excel-style workbook holding the data of <see cref="CustomProject"/>: shared strings (rich runs, phonetic text),
        /// sparse cells, a row gap, and disciplines / styles / layers stored as sheet1 / sheet2 / sheet3.
        /// </summary>
        private string HandCraftedBook(string project)
        {
            var strings = new List<string>();
            string Shared(string reference, string si)
            {
                strings.Add("<si>" + si + "</si>");
                return "<c r=\"" + reference + "\" t=\"s\"><v>" + (strings.Count - 1) + "</v></c>";
            }
            string T(string reference, string text) => Shared(reference, "<t xml:space=\"preserve\">" + new XText(text) + "</t>");
            string N(string reference, string number) => "<c r=\"" + reference + "\"><v>" + number + "</v></c>";
            string B(string reference, bool value) => "<c r=\"" + reference + "\" t=\"b\"><v>" + (value ? "1" : "0") + "</v></c>";
            string Line(int row, params string[] cells) => "<row r=\"" + row + "\">" + string.Concat(cells) + "</row>";
            string Header(string[] columns) => Line(1, columns.Select((c, i) => T(XlsxWriter.CellRef(i, 0), c)).ToArray());
            string Sheet(params string[] rows) => "<worksheet xmlns=\"" + M + "\"><sheetData>" + string.Concat(rows) + "</sheetData></worksheet>";
            string[] Fields(object discipline, int row) => ((List<object>)((IDictionary<string, object>)discipline)["fields"])
                .Select((f, i) => T(XlsxWriter.CellRef(i + 2, row), (string)f)).ToArray();

            var items = (List<object>)ReadJson(Path.Combine(project, "disciplines.json"))["items"];
            var text = (IDictionary<string, object>)ReadJson(Path.Combine(project, "styles.json"))["text"];

            string disciplines = Sheet(
                Header(PackWorkbook.DisciplineColumns),
                Line(2, Shared("A2", "<r><rPr><b/></rPr><t>建</t></r><r><t>筑</t></r><rPh sb=\"0\" eb=\"2\"><t>IGNORED</t></rPh><phoneticPr fontId=\"1\"/>"),
                    T("B2", "01"), string.Concat(Fields(items[0], 1)), N("O2", "0"), N("P2", "1.5"), B("Q2", true),
                    T("R2", "[\"" + GbtCatalog.Papers[0].Name + "\"]"), T("S2", "[]"), T("T2", "[100, 0.5]")),
                Line(3, T("A3", "结构"), T("B3", "JG"), string.Concat(Fields(items[1], 2)), N("O3", "2"), N("P3", "1"), B("Q3", false), "<c r=\"R3\" s=\"2\"/>"));
            string styles = Sheet(
                Header(PackWorkbook.StyleColumns),
                Line(2, T("A2", (string)text["fontMode"]), T("B2", (string)text["ttfFontFile"]), T("C2", (string)text["shxFontFile"]),
                    N("F2", "1.25"), N("K2", "1"), T("L2", "FALSE")));
            string layers = Sheet(
                Header(PackWorkbook.LayerColumns),
                Line(2, T("B2", "STD-粗实线"), N("C2", "7"), T("D2", "Continuous"), N("E2", "50"), B("F2", true)),
                Line(3, T("B3", "STD-辅助"), N("C3", "8"), T("D3", "dashed"), N("E3", "13"), B("F3", false)),
                Line(7, T("A7", "建筑"), T("B7", "STD-墙体"), N("C7", "7"), T("D7", "Continuous"), N("E7", "7E1"), B("F7", true)));

            string Rel(string id, string type, string target) => "<Relationship Id=\"" + id + "\" Type=\"" + R + "/" + type + "\" Target=\"" + target + "\"/>";
            string Rels(params string[] rels) => "<Relationships xmlns=\"" + PackageRel + "\">" + string.Concat(rels) + "</Relationships>";
            string xlsx = P("hand.xlsx");
            ReplacePartCreating(xlsx, new Dictionary<string, string>
            {
                ["_rels/.rels"] = Rels(Rel("rId1", "officeDocument", "/xl/workbook.xml")),
                ["xl/workbook.xml"] = "<workbook xmlns=\"" + M + "\" xmlns:r=\"" + R + "\"><sheets><sheet name=\"disciplines\" sheetId=\"1\" r:id=\"rId1\"/>" +
                    "<sheet name=\"styles\" sheetId=\"2\" r:id=\"rId2\"/><sheet name=\"layers\" sheetId=\"3\" r:id=\"rId3\"/></sheets></workbook>",
                [WorkbookRels] = Rels(Rel("rId1", "worksheet", "worksheets/sheet1.xml"), Rel("rId2", "worksheet", "worksheets/sheet2.xml"),
                    Rel("rId3", "worksheet", "worksheets/sheet3.xml"), Rel("rId4", "sharedStrings", "sharedStrings.xml")),
                ["xl/worksheets/sheet1.xml"] = disciplines,
                ["xl/worksheets/sheet2.xml"] = styles,
                ["xl/worksheets/sheet3.xml"] = layers,
                ["xl/sharedStrings.xml"] = "<sst xmlns=\"" + M + "\">" + string.Concat(strings) + "</sst>",
            });
            return xlsx;
        }

        private static void ReplacePartCreating(string xlsx, Dictionary<string, string> parts)
        {
            using (ZipFile.Open(xlsx, ZipArchiveMode.Create)) { }
            foreach (KeyValuePair<string, string> p in parts) ReplacePart(xlsx, p.Key, p.Value);
        }

        // ------------------------------------------------------------------ import: round trip (XLSX-01/02)

        [Fact]
        public void Import_RoundTrip_PreservesData_AndBuildsLoadablePack()
        {
            string project = CustomProject();
            string xlsx = Book(project);
            List<string> before = Snapshot(project);

            StudioResult r = StudioService.ImportXlsx(xlsx, project, Imported);

            Assert.True(r.Ok, Describe(r));
            Assert.Equal("import-xlsx", r.Command);
            Assert.Equal("example-institute", r.PackId);
            Assert.False(string.IsNullOrEmpty(r.Version));
            Assert.Equal(Imported, r.OutputDirectory);
            var counts = (IDictionary<string, object>)r.Data["sheets"];
            Assert.Equal(3, counts["layers"]);
            Assert.Equal(1, counts["styles"]);
            Assert.Equal(2, counts["disciplines"]);
            Assert.Equal(before, Snapshot(project));
            Assert.Equal(new[] { "imported", "proj" }, Directory.GetDirectories(_root).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
            Assert.False(File.GetAttributes(Imported).HasFlag(FileAttributes.Hidden), "published project must not stay hidden");
            AssertSameSheetsData(project, Imported);

            var items = (List<object>)ReadJson(Path.Combine(Imported, "disciplines.json"))["items"];
            var arch = (IDictionary<string, object>)items[0];
            var structure = (IDictionary<string, object>)items[1];
            Assert.Equal("01", arch["code"]);
            Assert.Equal("=TEXT", ((List<object>)arch["fields"])[0]);
            Assert.Empty((List<object>)arch["framePapers"]);
            foreach (string key in PackWorkbook.DisciplineArrayFields) Assert.DoesNotContain(key, structure.Keys);
            IDictionary<string, object> styles = ReadJson(Path.Combine(Imported, "styles.json"));
            Assert.Equal("", ((IDictionary<string, object>)styles["text"])["bigFontFile"]);
            Assert.Equal(new[] { "alignDimTextWithDimensionLine", "arrowScale", "decimals" },
                ((IDictionary<string, object>)styles["dimension"]).Keys.OrderBy(k => k, StringComparer.Ordinal));

            StudioResult build = StudioService.BuildPack(new PackBuildRequest { ProjectRoot = Imported, OutputDirectory = P("release") });
            Assert.True(build.Ok, Describe(build));
            Assert.True(GbtPackLoader.TryLoad(P("release"), GbtStandardPack.CurrentPluginVersion, out GbtStandardPack pack, out string err), err);
            Assert.Equal(new[] { "建筑", "结构" }, pack.GetDisciplines().Select(d => d.Name));
            Assert.Equal("01", pack.GetDiscipline("建筑").Code);
            Assert.Equal("=TEXT", pack.GetDiscipline("建筑").Fields[0]);
            Assert.Equal(3, pack.GetLayers("建筑").Count);
            Assert.Equal(2, pack.GetLayers("结构").Count);
            Assert.True(string.IsNullOrEmpty(pack.TextStyle.BigFontFile));
        }

        [Fact]
        public void Import_ReexportedWorkbook_HasIdenticalSheets()
        {
            string project = CustomProject();
            string xlsx = Book(project);
            StudioResult r = StudioService.ImportXlsx(xlsx, project, Imported);
            Assert.True(r.Ok, Describe(r));
            string again = P("again.xlsx");
            Assert.True(Export(Imported, again).Ok);

            Dictionary<string, XDocument> first = OpenParts(xlsx), second = OpenParts(again);
            foreach (string part in new[] { LayersPart, StylesPart, DisciplinesPart })
                Assert.Equal(first[part].ToString(SaveOptions.DisableFormatting), second[part].ToString(SaveOptions.DisableFormatting));
        }

        // ------------------------------------------------------------------ import: Excel-style workbook (XLSX-03/04)

        [Fact]
        public void Import_SharedStringsSparseReorderedSheets_AlignsColumns()
        {
            string project = CustomProject();
            StudioResult r = StudioService.ImportXlsx(HandCraftedBook(project), project, Imported);
            Assert.True(r.Ok, Describe(r));
            AssertSameSheetsData(project, Imported);
        }

        [Fact]
        public void Import_SharedStringIndexOutOfRange_NamesCell()
        {
            string project = CustomProject();
            string xlsx = HandCraftedBook(project);
            Mutate(xlsx, "xl/worksheets/sheet3.xml", d => SetValue(Cells(d)["B7"], "s", "9999"));
            AssertImportFails(xlsx, project, "shared_string_index_invalid@layers!B7");
        }

        [Theory]
        [InlineData("a1")]
        [InlineData("A0")]
        [InlineData("A01")]
        [InlineData("1A")]
        [InlineData("A1\n")]
        [InlineData("AAAA1")]
        [InlineData("$A$1")]
        [InlineData("")]
        [InlineData(null)]
        public void Reader_InvalidCellReference_Rejected(string reference)
        {
            Assert.False(XlsxReader.TryParseRef(reference, out _, out _));
        }

        [Fact]
        public void Reader_CellReference_IsZeroBased()
        {
            Assert.True(XlsxReader.TryParseRef("AB17", out int column, out int row));
            Assert.Equal(27, column);
            Assert.Equal(16, row);
        }

        // ------------------------------------------------------------------ import: invalid content (XLSX-05)

        [Theory]
        [InlineData("missing-column", "column_missing@layers!C1")]
        [InlineData("duplicate-header", "header_duplicate@layers!G1")]
        [InlineData("value-without-header", "cell_unexpected@layers!H2")]
        [InlineData("formula", "cell_formula@layers!C2")]
        [InlineData("error-value", "cell_error@styles!F2")]
        [InlineData("shared-string-without-table", "shared_string_index_invalid@disciplines!A2")]
        [InlineData("duplicate-cell", "cell_duplicate@layers!B2")]
        [InlineData("fractional-aci", "integer_invalid@layers!C2")]
        [InlineData("numeric-code", "text_expected@disciplines!B2")]
        [InlineData("align-true", "align_not_allowed@styles!L2")]
        [InlineData("default-discipline-deleted", "discipline_unknown@layers!A4", "default_discipline_unknown@disciplines!A1")]
        [InlineData("two-styles-rows", "styles_row_count@styles!A3")]
        [InlineData("papers-malformed", "json_invalid@disciplines!R2")]
        [InlineData("papers-injected-key", "json_invalid@disciplines!R2")]
        [InlineData("papers-unknown", "json_invalid@disciplines!R2")]
        public void Import_InvalidContent_NamesCell_WithoutOutput(string mutation, params string[] expected)
        {
            string project = CustomProject();
            string xlsx = Book(project);
            switch (mutation)
            {
                case "missing-column": Mutate(xlsx, LayersPart, d => Cells(d)["C1"].Remove()); break;
                case "duplicate-header": Mutate(xlsx, LayersPart, d => SetText(AddCell(Row(d, 1), "G1"), "aci")); break;
                case "value-without-header": Mutate(xlsx, LayersPart, d => SetText(AddCell(Row(d, 2), "H2"), "stray")); break;
                case "formula": Mutate(xlsx, LayersPart, d => Cells(d)["C2"].AddFirst(new XElement(M + "f", "3+4"))); break;
                case "error-value": Mutate(xlsx, StylesPart, d => SetValue(Cells(d)["F2"], "e", "#REF!")); break;
                case "shared-string-without-table": Mutate(xlsx, DisciplinesPart, d => SetValue(Cells(d)["A2"], "s", "0")); break;
                case "duplicate-cell": Mutate(xlsx, LayersPart, d => SetText(AddCell(Row(d, 2), "B2"), "again")); break;
                case "fractional-aci": Mutate(xlsx, LayersPart, d => SetValue(Cells(d)["C2"], null, "7.5")); break;
                case "numeric-code": Mutate(xlsx, DisciplinesPart, d => SetValue(Cells(d)["B2"], null, "1")); break;
                case "align-true": Mutate(xlsx, StylesPart, d => SetValue(Cells(d)["L2"], "b", "1")); break;
                case "default-discipline-deleted": Mutate(xlsx, DisciplinesPart, d => Row(d, 2).Remove()); break;
                case "two-styles-rows":
                    Mutate(xlsx, StylesPart, d =>
                    {
                        var row = new XElement(M + "row", new XAttribute("r", 3));
                        Row(d, 2).AddAfterSelf(row);
                        SetText(AddCell(row, "A3"), "TTF");
                    });
                    break;
                case "papers-malformed": Mutate(xlsx, DisciplinesPart, d => SetText(Cells(d)["R2"], "[\"A4\"")); break;
                case "papers-injected-key": Mutate(xlsx, DisciplinesPart, d => SetText(Cells(d)["R2"], "[],\"x\":1")); break;
                case "papers-unknown": Mutate(xlsx, DisciplinesPart, d => SetText(Cells(d)["R2"], "[\"Z9\"]")); break;
                default: throw new ArgumentException("unknown mutation: " + mutation, nameof(mutation));
            }
            AssertImportFails(xlsx, project, expected);
        }

        [Fact]
        public void Import_MissingSheet_Rejected()
        {
            string project = CustomProject();
            string xlsx = Book(project);
            Mutate(xlsx, "xl/workbook.xml", d => d.Descendants(M + "sheet").First().SetAttributeValue("name", "Layers"));
            AssertImportFails(xlsx, project, "sheet_missing@");
        }

        // ------------------------------------------------------------------ import: hostile files and paths (XLSX-06)

        [Fact]
        public void Import_Dtd_Rejected()
        {
            string project = CustomProject();
            string xlsx = Book(project);
            string sheet = OpenParts(xlsx)[LayersPart].Root.ToString(SaveOptions.DisableFormatting);
            ReplacePart(xlsx, LayersPart, "<!DOCTYPE worksheet [<!ENTITY e \"x\">]>" + sheet);
            AssertImportFails(xlsx, project, "xlsx_xml_invalid@");
        }

        [Fact]
        public void Import_ExternalRelationship_Rejected()
        {
            string project = CustomProject();
            string xlsx = Book(project);
            Mutate(xlsx, WorkbookRels, d => d.Root.Add(new XElement(PackageRel + "Relationship", new XAttribute("Id", "rId99"),
                new XAttribute("Type", XlsxWriter.RelNs + "/externalLink"), new XAttribute("Target", "file:///C:/other.xlsx"), new XAttribute("TargetMode", "External"))));
            AssertImportFails(xlsx, project, "xlsx_external_relationship@");
        }

        [Theory]
        [InlineData("../../evil.xml")]
        [InlineData("../evil.xml")]
        [InlineData("..\\evil.xml")]
        public void Import_RelationshipOutsideXl_Rejected(string target)
        {
            string project = CustomProject();
            string xlsx = Book(project);
            Mutate(xlsx, WorkbookRels, d => d.Root.Elements().First().SetAttributeValue("Target", target));
            AssertImportFails(xlsx, project, "xlsx_relationship_invalid@");
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Import_CorruptZip_Rejected(bool truncated)
        {
            string project = CustomProject();
            string xlsx = Book(project);
            byte[] bytes = File.ReadAllBytes(xlsx);
            File.WriteAllBytes(xlsx, truncated ? bytes.Take(bytes.Length / 2).ToArray() : Encoding.ASCII.GetBytes("this is not a zip file"));
            AssertImportFails(xlsx, project, "xlsx_invalid_zip@");
        }

        [Fact]
        public void Import_ExistingOutput_RefusedAndUntouched()
        {
            string project = CustomProject();
            string xlsx = Book(project);
            Directory.CreateDirectory(Imported);
            File.WriteAllText(Path.Combine(Imported, "keep.txt"), "keep", Utf8);
            List<string> before = Snapshot(project), existing = Snapshot(Imported);

            Assert.Equal(new[] { "output_exists" }, Codes(StudioService.ImportXlsx(xlsx, project, Imported)));

            Assert.Equal(before, Snapshot(project));
            Assert.Equal(existing, Snapshot(Imported));
        }

        [Fact]
        public void Import_OutputInsideBase_Rejected()
        {
            string project = CustomProject();
            string xlsx = Book(project);
            List<string> before = Snapshot(project);
            string[] folders = Directory.GetDirectories(project); // the template ships empty resource folders

            Assert.Equal(new[] { "output_overlaps_project" }, Codes(StudioService.ImportXlsx(xlsx, project, Path.Combine(project, "child"))));

            Assert.Equal(before, Snapshot(project));
            Assert.Equal(folders, Directory.GetDirectories(project));
        }

        [Fact]
        public void Import_InvalidPaths_Rejected()
        {
            string project = CustomProject();
            string xlsx = Book(project);
            Assert.Equal(new[] { "xlsx_missing" }, Codes(StudioService.ImportXlsx(" ", project, Imported)));
            Assert.Equal(new[] { "xlsx_invalid" }, Codes(StudioService.ImportXlsx(P("book.csv"), project, Imported)));
            Assert.Equal(new[] { "xlsx_not_found" }, Codes(StudioService.ImportXlsx(P("nope.xlsx"), project, Imported)));
            Assert.Equal(new[] { "project_missing" }, Codes(StudioService.ImportXlsx(xlsx, null, Imported)));
            Assert.Equal(new[] { "project_not_found" }, Codes(StudioService.ImportXlsx(xlsx, P("nope"), Imported)));
            Assert.Equal(new[] { "output_missing" }, Codes(StudioService.ImportXlsx(xlsx, project, "")));
            Assert.False(Directory.Exists(Imported));
        }

        // ------------------------------------------------------------------ import: base resources (XLSX-07)

        [Fact]
        public void Import_KeepsBaseResources_AndCompilesArchive()
        {
            string project = NewProject();
            byte[] dwg = Encoding.ASCII.GetBytes("AC1032").Concat(new byte[64]).ToArray();
            byte[] png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 };
            foreach (string folder in new[] { "frames", "symbols", "thumbnails" }) Directory.CreateDirectory(Path.Combine(project, folder));
            File.WriteAllBytes(Path.Combine(project, "frames", "A1.dwg"), dwg);
            File.WriteAllBytes(Path.Combine(project, "symbols", "s1.dwg"), dwg);
            File.WriteAllBytes(Path.Combine(project, "thumbnails", "A1.png"), png);
            File.WriteAllText(Path.Combine(project, "titleblocks.json"),
                "{\"mappingVersion\":2,\"metadata\":{},\"customFields\":[],\"items\":[{\"id\":\"A1\",\"discipline\":\"建筑\"," +
                "\"framePath\":\"frames/A1.dwg\",\"thumbnailPath\":\"thumbnails/A1.png\",\"priority\":10}]," +
                "\"symbols\":[{\"id\":\"s1\",\"name\":\"索引符号\",\"symbolPath\":\"symbols/s1.dwg\"}]}\n", Utf8);
            string xlsx = Book(project);
            List<string> before = Snapshot(project);

            StudioResult r = StudioService.ImportXlsx(xlsx, project, Imported);

            Assert.True(r.Ok, Describe(r));
            Assert.Equal(before, Snapshot(project));
            foreach (string file in new[] { "project.json", "titleblocks.json", "checks.json", "frames/A1.dwg", "symbols/s1.dwg", "thumbnails/A1.png" })
                Assert.Equal(File.ReadAllBytes(Path.Combine(project, file)), File.ReadAllBytes(Path.Combine(Imported, file)));

            string archive = P("pack.gbtpack");
            StudioResult build = StudioService.BuildPack(new PackBuildRequest { ProjectRoot = Imported, ArchivePath = archive });
            Assert.True(build.Ok, Describe(build));
            Assert.True(GbtPackArchive.TryExtractAndLoad(archive, P("extracted"), GbtStandardPack.CurrentPluginVersion, out GbtStandardPack pack, out _, out string err), err);
            Assert.Single(pack.Frames);
            Assert.Single(pack.Symbols);
            Assert.Single(pack.Thumbnails);
        }

        // ------------------------------------------------------------------ CLI

        private static int Run(out string stdout, out string stderr, params string[] args)
        {
            var o = new StringWriter();
            var e = new StringWriter();
            int code = CommandLine.Run(args, o, e);
            stdout = o.ToString();
            stderr = e.ToString();
            return code;
        }

        private static IDictionary<string, object> ParseJson(string stdout)
        {
            Assert.True(GbtJson.TryParsePackObject(stdout.Trim(), out IDictionary<string, object> obj, out string error), error);
            return obj;
        }

        [Fact]
        public void Cli_ExportXlsx_ExitZero_PrintsJson()
        {
            string project = CustomProject();
            string output = P("cli.xlsx");

            Assert.Equal(CommandLine.ExitOk, Run(out string stdout, out _, "--export-xlsx", project, "--out", output));

            IDictionary<string, object> json = ParseJson(stdout);
            Assert.True((bool)json["ok"]);
            Assert.Equal("export-xlsx", json["command"]);
            Assert.Equal("example-institute", json["packId"]);
            var data = (IDictionary<string, object>)json["data"];
            Assert.Equal(Path.GetFullPath(output), data["xlsxPath"]);
            var sheets = (IDictionary<string, object>)data["sheets"];
            Assert.Equal(3L, sheets["layers"]);
            Assert.Equal(1L, sheets["styles"]);
            Assert.Equal(2L, sheets["disciplines"]);
            Assert.True(File.Exists(output));
        }

        [Fact]
        public void Cli_ExportXlsx_ExistingOutput_ExitOne()
        {
            string project = NewProject();
            string output = P("cli-exists.xlsx");
            File.WriteAllBytes(output, new byte[] { 9 });

            Assert.Equal(CommandLine.ExitError, Run(out string stdout, out _, "--export-xlsx", project, "--out", output));

            IDictionary<string, object> json = ParseJson(stdout);
            Assert.False((bool)json["ok"]);
            Assert.Contains((List<object>)json["errors"], e => (string)((IDictionary<string, object>)e)["code"] == "output_exists");
            Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(output));
        }

        [Fact]
        public void Cli_ImportXlsx_ExitZero_PrintsJson()
        {
            string project = CustomProject();
            string xlsx = Book(project);

            Assert.Equal(CommandLine.ExitOk, Run(out string stdout, out _, "--import-xlsx", xlsx, "--project", project, "--out", Imported));

            IDictionary<string, object> json = ParseJson(stdout);
            Assert.True((bool)json["ok"]);
            Assert.Equal("import-xlsx", json["command"]);
            Assert.Equal("example-institute", json["packId"]);
            Assert.Equal(Imported, json["outputDirectory"]);
            Assert.Equal(3L, ((IDictionary<string, object>)((IDictionary<string, object>)json["data"])["sheets"])["layers"]);
            Assert.True(File.Exists(Path.Combine(Imported, "project.json")));
        }

        [Fact]
        public void Cli_ImportXlsx_BusinessError_ExitOne_NamesCell()
        {
            string project = CustomProject();
            string xlsx = Book(project);
            Mutate(xlsx, LayersPart, d => SetValue(Cells(d)["C2"], null, "7.5"));

            Assert.Equal(CommandLine.ExitError, Run(out string stdout, out _, "--import-xlsx", xlsx, "--project", project, "--out", Imported));

            IDictionary<string, object> json = ParseJson(stdout);
            Assert.False((bool)json["ok"]);
            var error = (IDictionary<string, object>)Assert.Single((List<object>)json["errors"]);
            Assert.Equal("integer_invalid", error["code"]);
            Assert.Equal("layers", error["sheet"]);
            Assert.Equal("layers!C2", error["cell"]);
            Assert.False(Directory.Exists(Imported));
        }
    }
}
