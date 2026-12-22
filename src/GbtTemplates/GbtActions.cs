using System;
using System.Collections.Generic;
#if AUTOCAD
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
#else
using Bricscad.ApplicationServices;
using Bricscad.EditorInput;
using Teigha.DatabaseServices;
using Teigha.Geometry;
#endif

namespace GbtTemplates
{
    public static class GbtActions
    {
        public static bool TryPromptPoint(Document doc, string prompt, Point3d fallback, out Point3d point)
        {
            point = fallback;
            var options = new PromptPointOptions("\n" + prompt + " <0,0>: ");
            options.AllowNone = true;
            options.BasePoint = fallback;
            options.UseBasePoint = true;
            PromptPointResult result = doc.Editor.GetPoint(options);
            if (result.Status == PromptStatus.OK) { point = result.Value; return true; }
            if (result.Status == PromptStatus.None) { point = fallback; return true; }
            return false;
        }

        /// <summary>
        /// Single insertion keeps the Enter = origin fallback. Continuous mode returns true only for a picked
        /// point; Enter and Esc both end the loop cleanly.
        /// </summary>
        internal static bool TryPromptSymbolPoint(Document doc, string prompt, bool continuous, out Point3d point)
        {
            if (!continuous) return TryPromptPoint(doc, prompt, Point3d.Origin, out point);
            point = Point3d.Origin;
            var options = new PromptPointOptions("\n" + prompt + "（Enter 或 Esc 结束）: ");
            options.AllowNone = true;
            options.UseBasePoint = false;
            PromptPointResult result = doc.Editor.GetPoint(options);
            if (result.Status != PromptStatus.OK) return false;
            point = result.Value;
            return true;
        }

        /// <summary>Performs one UI action in a single transaction. Returns a short user message.</summary>
        public static string Execute(Document doc, GbtAction action, GbtSettings settings, Point3d point)
        {
            return Execute(doc, action, settings, point, null);
        }

        /// <summary>As above; <paramref name="symbolValues"/> are the attribute values for InsertSymbol (null = defaults).</summary>
        internal static string Execute(Document doc, GbtAction action, GbtSettings settings, Point3d point,
            IReadOnlyDictionary<string, string> symbolValues)
        {
            settings.Normalize();
            Database db = doc.Database;
            string message = "";
            // Logged only after tr.Commit() so a rolled-back action never reports success in the log.
            var log = new List<string>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (action == GbtAction.BuildAllDimStyles)
                {
                    int skippedExisting;
                    int created = GbtDrawing.BuildAllDimStyles(tr, db, out skippedExisting, false);
                    message += " " + GbtValidation.FormatBuildAllMessage(created, skippedExisting);
                    log.Add("Built all dimstyles: created=" + created + " skippedExisting=" + skippedExisting);
                }

                if (action == GbtAction.ApplyDimStyle || (action == GbtAction.ApplyAll && settings.ApplyDimStyle))
                {
                    string styleName;
                    GbtDrawing.ApplyDimStyle(tr, db, settings, out styleName);
                    message += " 标注样式 " + styleName + (settings.SetDimStyleCurrent ? " 已创建/更新并设为当前。" : " 已创建/更新（当前样式未改变）。");
                    log.Add("Applied dimstyle " + styleName + " Dimscale=" + settings.Scale +
                        " Dimtxt=" + settings.DimTextHeight + " Dimdec=" + settings.DimDecimals +
                        " Dimzin=" + GbtValidation.ResolveDimZin(settings.DimSuppressTrailingZeros) +
                        " SetCurrent=" + settings.SetDimStyleCurrent);
                }

                if (action == GbtAction.InsertFrame || action == GbtAction.ApplyAll)
                {
                    GbtFrameInfo info = GbtDrawing.CreateFrame(tr, db, settings, point);
                    message += " 图框 " + settings.Paper + " 已插入（" + info.Width.ToString("0.##") + "×" +
                        info.Height.ToString("0.##") + "），标题栏属性 " + info.AttributeCount + " 项。";
                    log.Add("Inserted frame at " + point + " w=" + info.Width + " h=" + info.Height +
                        " attrs=" + info.AttributeCount + " block=" + info.TitleBlockName);
                }

                if (action == GbtAction.InsertSymbol)
                {
                    SymbolSpec sym = GbtCatalog.GetSymbol(settings.LastSymbol);
                    GbtDrawing.InsertSymbol(tr, db, settings, sym.Key, point, symbolValues);
                    message += " 符号【" + sym.Name + "】已插入。";
                    log.Add("Inserted symbol " + sym.Key + " at " + point);
                }

                tr.Commit();
            }

            foreach (string line in log) GbtLog.Info(line);

            return message.Trim();
        }

        public static string Describe(GbtSettings settings)
        {
            return settings.Discipline + " / " + settings.Paper + " / " +
                   (settings.Landscape ? "横向" : "纵向") + " / " + GbtCatalog.FormatScale(settings.Scale) +
                   " / " + GbtDrawing.GetDimStyleName(settings);
        }
    }
}
