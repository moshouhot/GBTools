using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
#if AUTOCAD
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
#else
using Bricscad.ApplicationServices;
using Teigha.DatabaseServices;
using Teigha.Geometry;
#endif

namespace GbtTemplates
{
    public static class GbtSelfTest
    {
        public static string ReportPath
        {
            get { return Path.Combine(GbtLog.DataDir, "selftest.txt"); }
        }

        private static GbtSettings MakeSettings(DisciplineSpec d, PaperSpec p, bool setCurrent)
        {
            DimPreset dim = GbtCatalog.GetDimPreset(d, p, 1);
            return new GbtSettings
            {
                Discipline = d.Name,
                Paper = p.Name,
                Landscape = true,
                Scale = 1,
                ShowOuterBorder = true,
                ShowTitleBlock = true,
                BindingMargin = true,
                MarginLeft = p.DefaultLeft,
                MarginRight = p.DefaultRight,
                MarginTop = p.DefaultTop,
                MarginBottom = p.DefaultBottom,
                Fields = GbtCatalog.CreateDefaultFields(d, p, 1),
                ApplyDimStyle = true,
                SetDimStyleCurrent = setCurrent,
                DimTextHeight = dim.TextHeight,
                DimArrowSize = dim.ArrowSize,
                DimExtendBeyond = dim.ExtendBeyond,
                DimOffsetFromOrigin = dim.OffsetFromOrigin,
                DimTextGap = dim.TextGap,
                DimDecimals = dim.Decimals,
                DimTickSize = dim.TickSize,
                TitleTextHeight = dim.TextHeight,
                TitleBlockLayout = "工程通用",
                LastSymbol = "index",
                SymbolScale = 1,
            };
        }

        private static bool Near(double a, double b) { return Math.Abs(a - b) < 0.0011; }

        public static string Run(Document doc)
        {
            var lines = new List<string>();
            int failures = 0;
            Database db = doc.Database;
            lines.Add("GBTools 自检 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            lines.Add("disciplines=" + GbtCatalog.Disciplines.Length + " papers=" + GbtCatalog.Papers.Length +
                " symbols=" + GbtCatalog.Symbols.Length);
            try
            {
                // 1) All 6 x 5 dimension styles, and verify values from the actual DB objects.
                int styleCount = 0;
                var swStyles = Stopwatch.StartNew();
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    foreach (DisciplineSpec d in GbtCatalog.Disciplines)
                    {
                        foreach (PaperSpec p in GbtCatalog.Papers)
                        {
                            GbtSettings s = MakeSettings(d, p, false);
                            string styleName;
                            ObjectId id = GbtDrawing.ApplyDimStyle(tr, db, s, out styleName);
                            var rec = tr.GetObject(id, OpenMode.ForRead) as DimStyleTableRecord;
                            bool ok = rec != null && Near(rec.Dimtxt, s.DimTextHeight) && Near(rec.Dimasz, s.DimArrowSize) &&
                                      Near(rec.Dimscale, s.Scale) && rec.Dimdec == s.DimDecimals && rec.Dimlunit == 2 &&
                                      rec.Dimtxsty != ObjectId.Null && Near(rec.Dimtsz, s.DimTickSize);
                            if (!ok) failures++;
                            lines.Add((ok ? "PASS " : "FAIL ") + styleName + " Dimtxt=" + (rec == null ? "null" : rec.Dimtxt.ToString("0.0", CultureInfo.InvariantCulture)) +
                                " Dimdec=" + (rec == null ? -1 : rec.Dimdec) + " Dimscale=" + (rec == null ? -1 : rec.Dimscale));
                            styleCount++;
                        }
                    }
                    tr.Commit();
                }
                swStyles.Stop();
                lines.Add("dimstyles=" + styleCount);
                lines.Add("timing.dimStylesMs=" + swStyles.ElapsedMilliseconds);

                // 2) Every category/paper frame combination is built in an aborted transaction:
                //    geometry creation is exercised without cluttering the drawing.
                int frameCombos = 0;
                var swFrames = Stopwatch.StartNew();
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    foreach (DisciplineSpec d in GbtCatalog.Disciplines)
                    {
                        foreach (PaperSpec p in GbtCatalog.Papers)
                        {
                            GbtSettings s = MakeSettings(d, p, false);
                            GbtFrameInfo info = GbtDrawing.CreateFrame(tr, db, s, new Point3d(0, 0, 0));
                            bool ok = Near(info.Width, p.Width) && Near(info.Height, p.Height) && info.AttributeCount == 12;
                            if (!ok) failures++;
                            lines.Add((ok ? "PASS " : "FAIL ") + "frame " + d.Name + " " + p.Name + " " +
                                info.Width.ToString("0.#", CultureInfo.InvariantCulture) + "x" + info.Height.ToString("0.#", CultureInfo.InvariantCulture) +
                                " attrs=" + info.AttributeCount);
                            frameCombos++;
                        }
                    }
                    tr.Abort();
                }
                swFrames.Stop();
                lines.Add("frameCombinations=" + frameCombos);
                lines.Add("timing.frameCombosMs=" + swFrames.ElapsedMilliseconds);

                // 2b) The optional GB/T 10609.1 four-zone title block is exercised too.
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    GbtSettings gb = MakeSettings(GbtCatalog.GetDiscipline("机械"), GbtCatalog.GetPaper("A3"), false);
                    gb.TitleBlockLayout = "GB四区";
                    GbtFrameInfo gbInfo = GbtDrawing.CreateFrame(tr, db, gb, new Point3d(0, 0, 0));
                    bool gbOk = gbInfo.AttributeCount == 10 && gbInfo.TitleBlockName.Contains("_GB4_");
                    lines.Add((gbOk ? "PASS " : "FAIL ") + "gbFourZone attrs=" + gbInfo.AttributeCount + " block=" + gbInfo.TitleBlockName);
                    if (!gbOk) failures++;
                    tr.Abort();
                }

                // 3) A real sample: mechanical A3, frame + title block + dim style.
                DisciplineSpec sampleDisc = GbtCatalog.GetDiscipline("机械");
                PaperSpec samplePaper = GbtCatalog.GetPaper("A3");
                GbtSettings sample = MakeSettings(sampleDisc, samplePaper, true);
                sample.Fields["工程名称"] = "GBTools 国标标注模板";
                sample.Fields["图样名称"] = "支座零件（示例）";
                sample.Fields["图样代号"] = "GBT-2026-001";
                sample.Fields["材料标记"] = "Q235-A";
                sample.Fields["设计"] = "张工";
                sample.Fields["校对"] = "李工";
                sample.Fields["审核"] = "王工";
                sample.Fields["批准"] = "";
                sample.Fields["日期"] = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                sample.Fields["单位名称"] = "GBTools 制图";

                string sampleMessage = GbtActions.Execute(doc, GbtAction.ApplyAll, sample, new Point3d(0, 0, 0));
                lines.Add("sample=" + sampleMessage);

                bool styleCurrent = false;
                ObjectId sampleStyleId = ObjectId.Null;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DimStyleTable dst = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                    string sampleName = GbtDrawing.GetDimStyleName(sample);
                    if (dst.Has(sampleName))
                    {
                        sampleStyleId = dst[sampleName];
                        styleCurrent = db.Dimstyle == sampleStyleId;
                    }
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    string blockName = GbtDrawing.GetTitleBlockName(sample);
                    bool blockExists = bt.Has(blockName);
                    lines.Add((styleCurrent ? "PASS " : "FAIL ") + "currentDimStyle=" + sampleName);
                    lines.Add((blockExists ? "PASS " : "FAIL ") + "titleBlock=" + blockName);
                    if (!styleCurrent) failures++;
                    if (!blockExists) failures++;
                    tr.Commit();
                }

                // Also leave a real GB four-zone sample next to the generic sample.
                GbtSettings gbSample = sample.Clone();
                gbSample.TitleBlockLayout = "GB四区";
                string gbSampleMessage = GbtActions.Execute(doc, GbtAction.InsertFrame, gbSample, new Point3d(450, 0, 0));
                lines.Add("gbSample=" + gbSampleMessage);

                // 4) Insert all 15 symbol blocks at spread positions (below the frame) and verify names.
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    int idx = 0;
                    foreach (SymbolSpec sym in GbtCatalog.Symbols)
                    {
                        GbtDrawing.InsertSymbol(tr, db, sample, sym.Key, new Point3d(10 + (idx % 8) * 50, -60 - (idx / 8) * 40, 0));
                        idx++;
                    }
                    tr.Commit();
                }
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    int symOk = 0;
                    foreach (SymbolSpec sym in GbtCatalog.Symbols)
                    {
                        bool ok = bt.Has(GbtDrawing.SymbolBlockName(sym.Key));
                        if (ok) symOk++; else failures++;
                        lines.Add((ok ? "PASS " : "FAIL ") + "symbol " + sym.Key + " " + sym.Name);
                    }
                    lines.Add("symbols=" + symOk + "/" + GbtCatalog.Symbols.Length);
                    tr.Commit();
                }

                // 5) Style count in the table must contain every discipline x paper style.
                int expectedStyles = GbtCatalog.Disciplines.Length * GbtCatalog.Papers.Length;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DimStyleTable dst = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                    int present = 0;
                    foreach (DisciplineSpec d in GbtCatalog.Disciplines)
                        foreach (PaperSpec p in GbtCatalog.Papers)
                        {
                            string n = "GBT-" + d.Name + "-" + p.Name;
                            if (dst.Has(n)) present++; else failures++;
                        }
                    lines.Add((present == expectedStyles ? "PASS " : "FAIL ") + "styleTableContains=" + present + "/" + expectedStyles);
                    tr.Commit();
                }

                lines.Add("RESULT=" + (failures == 0 ? "PASS" : "FAIL") + " failures=" + failures);
            }
            catch (Exception ex)
            {
                lines.Add("EXCEPTION=" + ex);
                lines.Add("RESULT=FAIL");
                GbtLog.Error(ex);
            }

            try
            {
                Directory.CreateDirectory(GbtLog.DataDir);
                File.WriteAllText(ReportPath, string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
                GbtLog.Info("SelfTest complete. " + lines[lines.Count - 1]);
            }
            catch (Exception ex) { GbtLog.Error(ex); }
            return string.Join(Environment.NewLine, lines);
        }
    }
}
