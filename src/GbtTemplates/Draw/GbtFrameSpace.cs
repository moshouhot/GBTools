using System;
using System.Collections.Generic;

#if AUTOCAD
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
#else
using Bricscad.ApplicationServices;
using Teigha.DatabaseServices;
using Teigha.Geometry;
using AcadApp = Bricscad.ApplicationServices.Application;
#endif

namespace GbtTemplates
{
    /// <summary>Where a frame is drawn. FloatingModel (model space edited through a layout viewport) is always refused.</summary>
    internal enum GbtFrameSpaceMode
    {
        Model,
        Paper,
        FloatingModel,
    }

    /// <summary>
    /// Explicit frame target (V14-S3 §5.2). Model: geometry × N in the current model space.
    /// Paper: 1:1 geometry in the layout's paper-space block, optionally plus one native Viewport at 1/N.
    /// </summary>
    internal sealed class GbtFramePlacement
    {
        public ObjectId SpaceId;
        public GbtFrameSpaceMode Mode;
        /// <summary>Multiplier for frame geometry and title block scale: settings.Scale in Model, 1.0 in Paper.</summary>
        public double GeometryScale;
        public bool CreateViewport;
        /// <summary>WCS model point the viewport looks at (Paper + CreateViewport only).</summary>
        public Point3d ModelCenter;
        /// <summary>Viewport rectangle in paper millimetres relative to the frame origin (Paper + CreateViewport only).</summary>
        public GbtPaperRect ViewportRect;

        public static GbtFramePlacement ForModelSpace(ObjectId spaceId, double plotScale)
        {
            return new GbtFramePlacement
            {
                SpaceId = spaceId,
                Mode = GbtFrameSpaceMode.Model,
                GeometryScale = plotScale,
                CreateViewport = false,
                ModelCenter = Point3d.Origin,
                ViewportRect = null,
            };
        }

        public static GbtFramePlacement ForPaperSpace(ObjectId paperSpaceBtrId, bool createViewport, Point3d modelCenter,
            GbtPaperRect viewportRect)
        {
            return new GbtFramePlacement
            {
                SpaceId = paperSpaceBtrId,
                Mode = GbtFrameSpaceMode.Paper,
                GeometryScale = 1.0,
                CreateViewport = createViewport,
                ModelCenter = createViewport ? modelCenter : Point3d.Origin,
                ViewportRect = createViewport ? viewportRect : null,
            };
        }
    }

    internal static class GbtFrameSpace
    {
        internal const string FloatingModelMessage =
            "当前正在布局视口内编辑模型。请先双击视口外返回图纸空间，或切换到模型选项卡后再套框。";
        internal const string InchLayoutMessage =
            "当前布局的打印单位为英寸，纸空间 1:1 套框按毫米设计；请切换到毫米布局（本工具不会修改页面设置）。";
        internal const string ViewportNoFitMessage =
            "模型范围在当前比例下无法完整放入视口有效绘图区，请更换更大图幅或增大比例分母。";

        private const double Eps = 1e-6;

        /// <summary>TILEMODE first (1 → Model); otherwise CVPORT 1 → Paper, anything else → FloatingModel.</summary>
        internal static GbtFrameSpaceMode ClassifySpace(bool tileMode, int cvport)
        {
            if (tileMode) return GbtFrameSpaceMode.Model;
            return cvport == 1 ? GbtFrameSpaceMode.Paper : GbtFrameSpaceMode.FloatingModel;
        }

        /// <summary>Reads the active space without changing TILEMODE / MSPACE / PSPACE, layouts or page setups.</summary>
        internal static GbtFrameSpaceMode GetActiveMode(Database db)
        {
            int cvport = Convert.ToInt32(AcadApp.GetSystemVariable("CVPORT"));
            return ClassifySpace(db.TileMode, cvport);
        }

        /// <summary>
        /// V14-S3-R1-02: true when db is the active document's database and the user is editing model space
        /// through a layout viewport (TILEMODE 0, CVPORT &gt; 1). Side databases are never floating.
        /// </summary>
        internal static bool IsFloatingModelOnDatabase(Database db)
        {
            if (db == null || db.TileMode) return false;
            Document active = AcadApp.DocumentManager.MdiActiveDocument;
            if (active == null || active.Database != db) return false;
            return GetActiveMode(db) == GbtFrameSpaceMode.FloatingModel;
        }

        internal static bool TryResolveActivePlacement(Document doc, GbtSettings settings, bool createViewport,
            Point3d modelCenter, GbtPaperRect viewportRect, out GbtFramePlacement placement, out string error)
        {
            placement = null;
            error = null;
            if (doc == null || settings == null)
            {
                error = "内部错误：文档或设置为空。";
                return false;
            }
            Database db = doc.Database;
            GbtFrameSpaceMode mode = GetActiveMode(db);
            if (mode == GbtFrameSpaceMode.FloatingModel)
            {
                error = FloatingModelMessage;
                return false;
            }
            if (mode == GbtFrameSpaceMode.Model)
            {
                placement = GbtFramePlacement.ForModelSpace(db.CurrentSpaceId, settings.Scale);
                return true;
            }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayoutManager lm = LayoutManager.Current;
                ObjectId layoutId = lm.GetLayoutId(lm.CurrentLayout);
                Layout layout = layoutId.IsNull ? null : tr.GetObject(layoutId, OpenMode.ForRead) as Layout;
                if (layout == null || layout.BlockTableRecordId != db.CurrentSpaceId)
                {
                    tr.Commit();
                    error = "无法确认当前布局的图纸空间（当前布局与当前空间不一致），未插入图框。";
                    return false;
                }
                PlotPaperUnit units = layout.PlotPaperUnits;
                tr.Commit();
                if (units == PlotPaperUnit.Inches)
                {
                    error = InchLayoutMessage;
                    return false;
                }
            }

            if (createViewport)
            {
                if (viewportRect == null || !GbtValidation.IsFinite(viewportRect.Width) || !GbtValidation.IsFinite(viewportRect.Height) ||
                    viewportRect.Width <= Eps || viewportRect.Height <= Eps)
                {
                    error = "视口矩形无效，未插入图框。";
                    return false;
                }
                if (!GbtValidation.IsFinite(modelCenter.X) || !GbtValidation.IsFinite(modelCenter.Y))
                {
                    error = "视口对准的模型中心坐标无效，未插入图框。";
                    return false;
                }
            }
            placement = GbtFramePlacement.ForPaperSpace(db.CurrentSpaceId, createViewport, modelCenter, viewportRect);
            return true;
        }

        private static int RegionRank(GbtFrameRegion region)
        {
            switch (region)
            {
                case GbtFrameRegion.Full: return 0;
                case GbtFrameRegion.AboveTitle: return 1;
                default: return 2;
            }
        }

        /// <summary>
        /// Picks the drawable region used as viewport rectangle (paper mm relative to the frame origin).
        /// With bounds: the region with the highest relative slack that holds (boundsW/N, boundsH/N); ties Full &lt; AboveTitle &lt; LeftOfTitle.
        /// Without bounds: Full, else AboveTitle, else LeftOfTitle.
        /// </summary>
        internal static bool TrySelectViewportRect(GbtSettings settings, GbtFrameLayout layout, double boundsW, double boundsH,
            bool hasBounds, out GbtPaperRect rect, out string error)
        {
            rect = null;
            error = null;
            if (settings == null || layout == null)
            {
                error = "内部错误：设置或图框布局为空。";
                return false;
            }
            List<GbtDrawableRegion> regions = GbtFrameRecommendation.GetDrawableRegions(settings, layout);
            if (regions.Count == 0)
            {
                error = "当前图幅和边距下没有可用的视口区域。";
                return false;
            }

            GbtDrawableRegion best = null;
            if (hasBounds)
            {
                double n = layout.Scale;
                if (!GbtValidation.IsFinite(boundsW) || !GbtValidation.IsFinite(boundsH) || boundsW < 0 || boundsH < 0 ||
                    !GbtValidation.IsFinite(n) || n <= 0)
                {
                    error = "模型范围无效，无法确定视口区域。";
                    return false;
                }
                double cw = boundsW / n, ch = boundsH / n;
                double bestSlack = double.NegativeInfinity;
                foreach (GbtDrawableRegion r in regions)
                {
                    if (cw > r.Rect.Width + Eps || ch > r.Rect.Height + Eps) continue;
                    double slack = Math.Min((r.Rect.Width - cw) / r.Rect.Width, (r.Rect.Height - ch) / r.Rect.Height);
                    bool better = best == null || slack > bestSlack + 1e-12 ||
                        (Math.Abs(slack - bestSlack) <= 1e-12 && RegionRank(r.Region) < RegionRank(best.Region));
                    if (better)
                    {
                        best = r;
                        bestSlack = slack;
                    }
                }
                if (best == null)
                {
                    error = ViewportNoFitMessage;
                    return false;
                }
            }
            else
            {
                foreach (GbtFrameRegion want in new[] { GbtFrameRegion.Full, GbtFrameRegion.AboveTitle, GbtFrameRegion.LeftOfTitle })
                {
                    best = regions.Find(delegate(GbtDrawableRegion r) { return r.Region == want; });
                    if (best != null) break;
                }
                if (best == null)
                {
                    error = "当前图幅和边距下没有可用的视口区域。";
                    return false;
                }
            }
            rect = best.Rect;
            return true;
        }

        /// <summary>
        /// Appends ONE new native Viewport to <paramref name="paperSpace"/>. Existing viewports, layouts and page
        /// setups are never modified or deleted.
        /// </summary>
        internal static Viewport CreatePaperViewport(Transaction tr, BlockTableRecord paperSpace, Point3d origin, GbtPaperRect rect,
            Point3d modelCenter, double plotScale)
        {
            if (tr == null) throw new ArgumentNullException("tr");
            if (paperSpace == null) throw new ArgumentNullException("paperSpace");
            if (rect == null) throw new ArgumentNullException("rect");
            if (!GbtValidation.IsFinite(plotScale) || plotScale <= 0)
                throw new InvalidOperationException("视口比例无效。");

            var vp = new Viewport();
            paperSpace.AppendEntity(vp);
            tr.AddNewlyCreatedDBObject(vp, true);

            vp.CenterPoint = new Point3d(origin.X + rect.CenterX, origin.Y + rect.CenterY, 0);
            vp.Width = rect.Width;
            vp.Height = rect.Height;

            vp.ViewDirection = Vector3d.ZAxis;
            vp.ViewTarget = new Point3d(modelCenter.X, modelCenter.Y, 0);
            vp.TwistAngle = 0;

            vp.ViewCenter = Point2d.Origin;
            vp.CustomScale = 1.0 / plotScale;
            vp.On = true;
            return vp;
        }
    }
}
