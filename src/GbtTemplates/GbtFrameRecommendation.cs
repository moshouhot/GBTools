using System;
using System.Collections.Generic;

namespace GbtTemplates
{
    /// <summary>
    /// Paper-space rectangle in 1:1 millimetres, origin at the paper's bottom-left corner, Y up.
    /// (Not the screen-space <see cref="GbtPreviewRect"/>.)
    /// </summary>
    public sealed class GbtPaperRect
    {
        public GbtPaperRect(double x, double y, double width, double height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public double X { get; }
        public double Y { get; }
        public double Width { get; }
        public double Height { get; }
        public double Right => X + Width;
        public double Top => Y + Height;
        public double CenterX => X + Width / 2.0;
        public double CenterY => Y + Height / 2.0;
    }

    public enum GbtFrameOrientation
    {
        Auto,
        Landscape,
        Portrait
    }

    /// <summary>Drawable region kind; the declaration order is the final tie-break order.</summary>
    public enum GbtFrameRegion
    {
        Full,
        AboveTitle,
        LeftOfTitle
    }

    public sealed class GbtDrawableRegion
    {
        public GbtDrawableRegion(GbtFrameRegion region, GbtPaperRect rect)
        {
            Region = region;
            Rect = rect;
        }

        public GbtFrameRegion Region { get; }
        public GbtPaperRect Rect { get; }
    }

    public sealed class GbtFrameFitRequest
    {
        /// <summary>Selection WCS XY bounding-box width in model units (mm).</summary>
        public double Width;
        /// <summary>Selection WCS XY bounding-box height in model units (mm).</summary>
        public double Height;
        /// <summary>Source settings; never mutated (null = defaults).</summary>
        public GbtSettings Template;
        public GbtFrameOrientation Orientation = GbtFrameOrientation.Auto;
        /// <summary>true: each candidate paper's default margins (per Template.BindingMargin); false: keep Template's four margins.</summary>
        public bool UsePaperDefaultMargins = true;
        /// <summary>Paper-space clearance in mm between content and frame/title block; finite and ≥ 0.</summary>
        public double ClearanceMm = GbtFrameRecommendation.DefaultClearanceMm;
        /// <summary>null = the active standard pack's frame papers (builtin-gb: <see cref="GbtCatalog.FramePapers"/>; geometric duplicates removed).</summary>
        public IReadOnlyList<string> AllowedPapers;
        /// <summary>null = the active standard pack's recommended scales (builtin-gb: <see cref="GbtCatalog.RecommendedScales"/>).</summary>
        public IReadOnlyList<double> AllowedScales;
    }

    public sealed class GbtFrameFitResult
    {
        /// <summary>Deep, normalized copy of the winning settings (paper, orientation, scale, margins, 图幅/比例).</summary>
        public GbtSettings Settings;
        public GbtFrameLayout Layout;
        public GbtFrameRegion Region;
        /// <summary>Paper-mm rectangle the content is centred in.</summary>
        public GbtPaperRect ContentRect;
        /// <summary>Frame origin = selection centre + (OffsetX, OffsetY) in model space (geometry scale = Scale).</summary>
        public double OffsetX;
        public double OffsetY;

        /// <summary>
        /// Frame bottom-left corner such that <paramref name="contentRect"/>'s centre (paper mm, scaled by
        /// <paramref name="geometryScale"/>) lands on (<paramref name="contentCenterX"/>, <paramref name="contentCenterY"/>).
        /// </summary>
        public static void ComputeFrameOrigin(double contentCenterX, double contentCenterY, GbtPaperRect contentRect,
            double geometryScale, out double originX, out double originY)
        {
            if (contentRect == null) throw new ArgumentNullException("contentRect");
            originX = contentCenterX - contentRect.CenterX * geometryScale;
            originY = contentCenterY - contentRect.CenterY * geometryScale;
        }
    }

    /// <summary>
    /// CAD-free smart box-fit: picks paper, orientation, scale and drawable region for a model-space
    /// bounding box. All geometry is evaluated in 1:1 paper millimetres.
    /// </summary>
    public static class GbtFrameRecommendation
    {
        public const double DefaultClearanceMm = 2.0;
        public const double Eps = 1e-6;
        private const double SlackTolerance = 1e-9;

        public const string NoFitMessage = "当前图形在允许的图幅和比例范围内无法完整放置，请扩大比例范围或调整边距。";

        /// <summary>
        /// Drawable rectangles inside the inner frame, shrunk by <paramref name="clearanceMm"/>. Without a title
        /// block: one Full region. With the bottom-right 180×56 title block: AboveTitle (full width) and
        /// LeftOfTitle (full height). Degenerate regions are dropped; invalid input yields an empty list.
        /// </summary>
        public static List<GbtDrawableRegion> GetDrawableRegions(GbtSettings settings, GbtFrameLayout layout,
            double clearanceMm = DefaultClearanceMm)
        {
            var regions = new List<GbtDrawableRegion>();
            if (settings == null || layout == null) return regions;
            if (!GbtValidation.IsFinite(clearanceMm) || clearanceMm < 0) return regions;

            double w = layout.PaperWidthMm, h = layout.PaperHeightMm;
            double l = settings.MarginLeft, r = settings.MarginRight;
            double t = settings.MarginTop, b = settings.MarginBottom;
            double c = clearanceMm;
            const double tw = GbtCatalog.TitleBlockWidth, th = GbtCatalog.TitleBlockHeight;

            if (!settings.ShowTitleBlock)
            {
                Add(regions, GbtFrameRegion.Full, l + c, b + c, w - l - r - 2 * c, h - t - b - 2 * c);
            }
            else
            {
                Add(regions, GbtFrameRegion.AboveTitle, l + c, b + th + c, w - l - r - 2 * c, h - t - b - th - 2 * c);
                Add(regions, GbtFrameRegion.LeftOfTitle, l + c, b + c, w - l - r - tw - 2 * c, h - t - b - 2 * c);
            }
            return regions;
        }

        private static void Add(List<GbtDrawableRegion> regions, GbtFrameRegion kind, double x, double y, double width, double height)
        {
            if (!GbtValidation.IsFinite(x) || !GbtValidation.IsFinite(y)) return;
            if (!GbtValidation.IsFinite(width) || !GbtValidation.IsFinite(height)) return;
            if (width <= Eps || height <= Eps) return;
            regions.Add(new GbtDrawableRegion(kind, new GbtPaperRect(x, y, width, height)));
        }

        private sealed class Candidate
        {
            public PaperSpec Paper;
            public int CatalogIndex;
            public bool Landscape;
            public GbtSettings Settings; // paper/orientation/margins applied; scale not yet
            public double Scale;
            public GbtDrawableRegion Region;
            public double Slack;
        }

        public static bool TryRecommend(GbtFrameFitRequest request, out GbtFrameFitResult result, out string error)
        {
            result = null;
            error = null;
            if (request == null)
            {
                error = "套框请求为空。";
                return false;
            }

            double width = request.Width, height = request.Height;
            if (!GbtValidation.IsFinite(width) || !GbtValidation.IsFinite(height) || width < 0 || height < 0)
            {
                error = "图形范围无效：宽度和高度必须为有限的非负数。";
                return false;
            }
            if (width <= Eps && height <= Eps)
            {
                error = "图形范围为一个点（宽高均为 0），无法推荐图框。";
                return false;
            }
            double clearance = request.ClearanceMm;
            if (!GbtValidation.IsFinite(clearance) || clearance < 0)
            {
                error = "纸面净空无效：必须为有限的非负数（mm）。";
                return false;
            }

            // Deep copy: the caller's template is never mutated.
            GbtSettings template = (request.Template ?? GbtSettings.CreateDefault()).Clone();
            template.Normalize();

            List<PaperSpec> papers;
            if (!TryResolvePapers(request, out papers, out error)) return false;
            List<double> scales;
            if (!TryResolveScales(request.AllowedScales, out scales, out error)) return false;

            bool[] orientations;
            switch (request.Orientation)
            {
                case GbtFrameOrientation.Landscape: orientations = new[] { true }; break;
                case GbtFrameOrientation.Portrait: orientations = new[] { false }; break;
                default: orientations = new[] { true, false }; break;
            }

            Candidate best = null;
            foreach (PaperSpec paper in papers)
            {
                int catalogIndex = Array.IndexOf(GbtCatalog.FramePapers, paper);
                foreach (bool landscape in orientations)
                {
                    GbtSettings cand = BuildCandidateSettings(template, paper, landscape, request.UsePaperDefaultMargins);
                    GbtFrameLayout layout;
                    string layoutError;
                    if (!GbtValidation.TryValidateFrameLayout(cand, out layout, out layoutError)) continue;
                    List<GbtDrawableRegion> regions = GetDrawableRegions(cand, layout, clearance);
                    if (regions.Count == 0) continue;

                    foreach (double n in scales)
                    {
                        double contentW = width / n, contentH = height / n;
                        foreach (GbtDrawableRegion region in regions)
                        {
                            GbtPaperRect rect = region.Rect;
                            if (contentW > rect.Width + Eps || contentH > rect.Height + Eps) continue;
                            var c = new Candidate
                            {
                                Paper = paper,
                                CatalogIndex = catalogIndex,
                                Landscape = landscape,
                                Settings = cand,
                                Scale = n,
                                Region = region,
                                Slack = Math.Min((rect.Width - contentW) / rect.Width, (rect.Height - contentH) / rect.Height),
                            };
                            if (best == null || Compare(c, best, template.Landscape) < 0) best = c;
                        }
                    }
                }
            }

            if (best == null)
            {
                error = NoFitMessage;
                return false;
            }

            GbtSettings final = best.Settings.Clone();
            GbtTitleBlockModel.ApplyScaleChange(final, best.Scale);
            final.Normalize();
            GbtFrameLayout finalLayout;
            string finalError;
            if (!GbtValidation.TryValidateFrameLayout(final, out finalLayout, out finalError))
            {
                error = finalError ?? NoFitMessage;
                return false;
            }

            GbtPaperRect contentRect = null;
            foreach (GbtDrawableRegion region in GetDrawableRegions(final, finalLayout, clearance))
                if (region.Region == best.Region.Region) contentRect = region.Rect;
            double contentWidth = width / final.Scale, contentHeight = height / final.Scale;
            if (contentRect == null ||
                contentWidth > contentRect.Width + Eps || contentHeight > contentRect.Height + Eps)
            {
                error = NoFitMessage;
                return false;
            }

            result = new GbtFrameFitResult
            {
                Settings = final,
                Layout = finalLayout,
                Region = best.Region.Region,
                ContentRect = contentRect,
                OffsetX = -contentRect.CenterX * final.Scale,
                OffsetY = -contentRect.CenterY * final.Scale,
            };
            return true;
        }

        /// <summary>Strict total order; negative when <paramref name="a"/> is the better candidate.</summary>
        private static int Compare(Candidate a, Candidate b, bool preferLandscape)
        {
            int cmp = a.Scale.CompareTo(b.Scale);
            if (cmp != 0) return cmp;

            cmp = (a.Paper.Width * a.Paper.Height).CompareTo(b.Paper.Width * b.Paper.Height);
            if (cmp != 0) return cmp;

            bool aBase = GbtCatalog.IsBasePaper(a.Paper), bBase = GbtCatalog.IsBasePaper(b.Paper);
            if (aBase != bBase) return aBase ? -1 : 1;

            if (Math.Abs(a.Slack - b.Slack) > SlackTolerance) return a.Slack > b.Slack ? -1 : 1;

            bool aMatch = a.Landscape == preferLandscape, bMatch = b.Landscape == preferLandscape;
            if (aMatch != bMatch) return aMatch ? -1 : 1;

            cmp = a.CatalogIndex.CompareTo(b.CatalogIndex);
            if (cmp != 0) return cmp;

            return ((int)a.Region.Region).CompareTo((int)b.Region.Region);
        }

        private static GbtSettings BuildCandidateSettings(GbtSettings template, PaperSpec paper, bool landscape, bool usePaperDefaultMargins)
        {
            GbtSettings cand = template.Clone();
            cand.Landscape = landscape;
            if (usePaperDefaultMargins)
            {
                GbtTitleBlockModel.ApplyPaperChange(cand, paper.Name);
            }
            else
            {
                // Same paper transition (图幅 field + dim preset) but the template's margins are kept.
                double l = cand.MarginLeft, r = cand.MarginRight, t = cand.MarginTop, b = cand.MarginBottom;
                GbtTitleBlockModel.ApplyPaperChange(cand, paper.Name);
                cand.MarginLeft = l;
                cand.MarginRight = r;
                cand.MarginTop = t;
                cand.MarginBottom = b;
            }
            return cand;
        }

        private static bool TryResolvePapers(GbtFrameFitRequest request, out List<PaperSpec> papers, out string error)
        {
            papers = new List<PaperSpec>();
            error = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            if (request.AllowedPapers == null)
            {
                // A2+1/2 and A3×3 are both 891×420: keep one. GB/T 14689 A3×3 by default, A2+1/2 when the
                // template already uses it.
                PaperSpec current;
                bool preferA2Half = GbtCatalog.TryGetFramePaper(request.Template == null ? null : request.Template.Paper, out current) &&
                    current.Name == "A2+1/2";
                // V15-S1c: the active pack's frame papers (identical FramePapers instances, catalog order). The
                // 891×420 de-duplication only applies when the pack offers both sizes.
                PaperSpec[] active = GbtCatalog.GetActiveFramePapers();
                bool hasA2Half = false, hasA3x3 = false;
                foreach (PaperSpec p in active)
                {
                    if (p.Name == "A2+1/2") hasA2Half = true;
                    else if (p.Name == "A3×3") hasA3x3 = true;
                }
                string skip = hasA2Half && hasA3x3 ? (preferA2Half ? "A3×3" : "A2+1/2") : null;
                foreach (PaperSpec p in active)
                    if (p.Name != skip && seen.Add(p.Name)) papers.Add(p);
                return true;
            }

            foreach (string name in request.AllowedPapers)
            {
                PaperSpec p;
                if (GbtCatalog.TryGetFramePaper(name, out p) && seen.Add(p.Name)) papers.Add(p);
            }
            if (papers.Count == 0)
            {
                error = "允许的图幅列表为空或不包含有效图幅。";
                return false;
            }
            // Catalog order, independent of the caller's list order.
            papers.Sort((x, y) => Array.IndexOf(GbtCatalog.FramePapers, x).CompareTo(Array.IndexOf(GbtCatalog.FramePapers, y)));
            return true;
        }

        private static bool TryResolveScales(IReadOnlyList<double> allowed, out List<double> scales, out string error)
        {
            scales = new List<double>();
            error = null;
            IEnumerable<double> source = allowed ?? (IEnumerable<double>)GbtCatalog.GetActiveRecommendedScales();
            var seen = new HashSet<double>();
            foreach (double v in source)
            {
                if (!GbtValidation.IsFinite(v) || v < GbtValidation.ScaleMin || v > GbtValidation.ScaleMax) continue;
                double n = GbtValidation.NormalizeScale(v);
                if (seen.Add(n)) scales.Add(n);
            }
            if (scales.Count == 0)
            {
                error = "允许的比例列表为空或不包含有效比例（分母须在 0.001 到 100000 之间）。";
                return false;
            }
            scales.Sort();
            return true;
        }
    }
}
