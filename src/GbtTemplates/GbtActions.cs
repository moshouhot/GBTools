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

        /// <summary>
        /// Frame lower-left corner. A picked point is converted from the current UCS to WCS and flattened to Z = 0
        /// (frames are always drawn on the WCS XY plane); Enter keeps the historic WCS origin fallback; Esc cancels.
        /// </summary>
        internal static bool TryPromptFramePoint(Document doc, string prompt, out Point3d point)
        {
            point = Point3d.Origin;
            var options = new PromptPointOptions("\n" + prompt + " <0,0>: ");
            options.AllowNone = true;
            PromptPointResult result = doc.Editor.GetPoint(options);
            if (result.Status == PromptStatus.OK)
            {
                Point3d wcs = result.Value.TransformBy(doc.Editor.CurrentUserCoordinateSystem);
                point = new Point3d(wcs.X, wcs.Y, 0);
                return true;
            }
            if (result.Status == PromptStatus.None)
            {
                point = Point3d.Origin;
                return true;
            }
            return false;
        }

        /// <summary>Performs one UI action in a single transaction. Returns a short user message.</summary>
        public static string Execute(Document doc, GbtAction action, GbtSettings settings, Point3d point)
        {
            return Execute(doc, action, settings, point, null, null);
        }

        /// <summary>As above; <paramref name="symbolValues"/> are the attribute values for InsertSymbol (null = defaults).</summary>
        internal static string Execute(Document doc, GbtAction action, GbtSettings settings, Point3d point,
            IReadOnlyDictionary<string, string> symbolValues)
        {
            return Execute(doc, action, settings, point, symbolValues, null);
        }

        /// <summary>
        /// As above; <paramref name="framePlacement"/> selects the frame target. null = resolved here from the active
        /// space via <see cref="GbtFrameSpace.TryResolveActivePlacement"/> before any write (Model → × N, Paper → 1:1
        /// without viewport, FloatingModel → InvalidOperationException with nothing written).
        /// </summary>
        internal static string Execute(Document doc, GbtAction action, GbtSettings settings, Point3d point,
            IReadOnlyDictionary<string, string> symbolValues, GbtFramePlacement framePlacement)
        {
            settings.Normalize();
            Database db = doc.Database;
            string message = "";
            // Logged only after tr.Commit() so a rolled-back action never reports success in the log.
            var log = new List<string>();
            // V14-S4 Chinese font fallback notes (deduplicated); appended to the message and warned after commit.
            var fontNotices = new List<string>();
            var seenNotices = new HashSet<string>(StringComparer.Ordinal);
            Action<string> addNotice = delegate(string notice)
            {
                if (!string.IsNullOrWhiteSpace(notice) && seenNotices.Add(notice.Trim())) fontNotices.Add(notice.Trim());
            };

            // V14-S3-R1-02 universal space guard: resolve the actual space BEFORE any write. FloatingModel (and an
            // unconfirmable or inch layout) throws here, so no dimstyle, layer or entity is written.
            if ((action == GbtAction.InsertFrame || action == GbtAction.ApplyAll) && framePlacement == null)
            {
                string spaceError;
                if (!GbtFrameSpace.TryResolveActivePlacement(doc, settings, false, Point3d.Origin, null,
                        out framePlacement, out spaceError))
                    throw new InvalidOperationException(spaceError);
            }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (action == GbtAction.BuildAllDimStyles)
                {
                    int skippedExisting;
                    int created = GbtDrawing.BuildAllDimStyles(tr, db, out skippedExisting, false);
                    message += " " + GbtValidation.FormatBuildAllMessage(created, skippedExisting);
                    log.Add("Built all dimstyles: created=" + created + " skippedExisting=" + skippedExisting);
                    // One summarized note for the whole library (all styles share the default TTF route).
                    if (created > 0) addNotice(GbtDrawing.GetBuildAllFontNotice(db));
                }

                if (action == GbtAction.InitializeLayers)
                {
                    // V14-S4: only missing layers are added; existing layers and db.Clayer are never changed.
                    GbtLayerInitResult layers = GbtCadStyles.InitializeLayers(tr, db, settings.Discipline);
                    string layerMessage = layers.FormatMessage();
                    message += " " + layerMessage;
                    log.Add("Initialized layers: " + layerMessage);
                }

                if (action == GbtAction.ApplyDimStyle || (action == GbtAction.ApplyAll && settings.ApplyDimStyle))
                {
                    string styleName;
                    string dimFontNotice;
                    GbtDrawing.ApplyDimStyle(tr, db, settings, out styleName, out dimFontNotice);
                    addNotice(dimFontNotice);
                    message += " 标注样式 " + styleName + (settings.SetDimStyleCurrent ? " 已创建/更新并设为当前。" : " 已创建/更新（当前样式未改变）。");
                    log.Add("Applied dimstyle " + styleName + " Dimscale=" + settings.Scale +
                        " Dimtxt=" + settings.DimTextHeight + " Dimdec=" + settings.DimDecimals +
                        " Dimzin=" + GbtValidation.ResolveDimZin(settings.DimSuppressTrailingZeros) +
                        " SetCurrent=" + settings.SetDimStyleCurrent);
                }

                if (action == GbtAction.InsertFrame || action == GbtAction.ApplyAll)
                {
                    GbtFrameInfo info = GbtDrawing.CreateFrame(tr, db, settings, point, framePlacement);
                    addNotice(info.FontNotice);
                    bool paper = framePlacement.Mode == GbtFrameSpaceMode.Paper;
                    message += " 图框 " + settings.Paper + (paper ? "（布局纸空间 1:1）" : "") + " 已插入（" +
                        info.Width.ToString("0.##") + "×" + info.Height.ToString("0.##") + "），标题栏属性 " +
                        info.AttributeCount + " 项。";
                    if (!info.ViewportId.IsNull)
                        message += " 已创建比例视口 " + GbtCatalog.FormatScale(settings.Scale) + "。";
                    log.Add("Inserted frame at " + point + " space=" + (paper ? "paper" : "model") + " w=" + info.Width +
                        " h=" + info.Height + " attrs=" + info.AttributeCount + " block=" + info.TitleBlockName +
                        (info.ViewportId.IsNull ? "" : " viewport=" + info.ViewportId.Handle +
                            " target=" + framePlacement.ModelCenter + " customScale=1/" + settings.Scale));
                }

                if (action == GbtAction.InsertSymbol)
                {
                    SymbolSpec sym = GbtCatalog.GetSymbol(settings.LastSymbol);
                    string symbolFontNotice;
                    GbtDrawing.InsertSymbol(tr, db, settings, sym.Key, point, symbolValues, out symbolFontNotice);
                    addNotice(symbolFontNotice);
                    message += " 符号【" + sym.Name + "】已插入。";
                    log.Add("Inserted symbol " + sym.Key + " at " + point);
                }

                tr.Commit();
            }

            foreach (string line in log) GbtLog.Info(line);
            foreach (string notice in fontNotices)
            {
                message += " " + notice;
                GbtLog.Warn(notice);
            }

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
