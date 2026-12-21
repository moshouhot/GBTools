using System;
using System.Collections.Generic;
using System.Globalization;

namespace GbtTemplates
{
    /// <summary>Screen-space rectangle (pixels, y grows downwards).</summary>
    public sealed class GbtPreviewRect
    {
        public static readonly GbtPreviewRect Empty = new GbtPreviewRect(0, 0, 0, 0);

        public GbtPreviewRect(double x, double y, double width, double height) { X = x; Y = y; Width = width; Height = height; }
        public double X { get; }
        public double Y { get; }
        public double Width { get; }
        public double Height { get; }
        public double Right => X + Width;
        public double Bottom => Y + Height;
    }

    public sealed class GbtPreviewLine
    {
        public GbtPreviewLine(double x1, double y1, double x2, double y2) { X1 = x1; Y1 = y1; X2 = x2; Y2 = y2; }
        public double X1 { get; }
        public double Y1 { get; }
        public double X2 { get; }
        public double Y2 { get; }
    }

    public sealed class GbtPreviewModel
    {
        public double PaperWidthMm { get; internal set; }
        public double PaperHeightMm { get; internal set; }
        public bool Landscape { get; internal set; }
        public double InnerWidthMm { get; internal set; }
        public double InnerHeightMm { get; internal set; }
        public double PixelsPerMm { get; internal set; }
        public bool ShowOuterBorder { get; internal set; }
        public bool ShowTitleBlock { get; internal set; }
        public bool IsGbLayout { get; internal set; }
        /// <summary>Result of GbtValidation.TryValidateFrameLayout (single source of truth).</summary>
        public bool IsValid { get; internal set; }
        public string WarningMessage { get; internal set; }
        public string HeaderText { get; internal set; }
        public GbtPreviewRect PaperRect { get; internal set; }
        /// <summary>Meaningful only when !IsInnerCollapsed (Empty otherwise).</summary>
        public GbtPreviewRect InnerRect { get; internal set; }
        /// <summary>True-scale 180×56 mm, anchored bottom-right to the inner frame; never shrunk (Empty when !HasTitleBlockRect).</summary>
        public GbtPreviewRect TitleBlockRect { get; internal set; }
        public int GenericRowCount { get; internal set; }
        public IReadOnlyList<GbtPreviewLine> TitleBlockGridLines { get; internal set; }

        public bool IsInnerCollapsed => InnerWidthMm <= 0 || InnerHeightMm <= 0;

        public bool IsTitleBlockOverflow => ShowTitleBlock &&
            (InnerWidthMm < GbtCatalog.TitleBlockWidth - 1e-6 || InnerHeightMm < GbtCatalog.TitleBlockHeight - 1e-6);

        public bool HasTitleBlockRect => ShowTitleBlock && !IsInnerCollapsed && PixelsPerMm > 0;
    }

    /// <summary>CAD/WinForms-free layout for the dialog's frame preview (GB-20).</summary>
    public static class GbtPreviewLayout
    {
        public const double CanvasLeft = 8, CanvasTop = 24;
        /// <summary>Height reserved below the paper for the warning bar when the layout is invalid.</summary>
        public const double WarningStripHeight = 18;
        public const int GenericRows = 6;
        public const double Gb4LeftZoneWidth = 62;
        private static readonly double[] GenericColumns = { 24, 90, 114 };
        private static readonly double[] Gb4RightRowsFromBottom = { 8, 18, 32, 46 };

        public static GbtPreviewModel Build(GbtSettings settings, double controlWidth, double controlHeight)
        {
            GbtSettings s = settings ?? GbtSettings.CreateDefault();
            GbtFrameLayout frameLayout;
            string validationError;
            bool valid = GbtValidation.TryValidateFrameLayout(s, out frameLayout, out validationError);

            PaperSpec p = GbtCatalog.GetPaper(s.Paper);
            double pw = s.Landscape ? p.Width : p.Height;
            double ph = s.Landscape ? p.Height : p.Width;
            // Out-of-range/NaN margins only occur when invalid; clamp them so geometry stays finite.
            double ml = SafeMargin(s.MarginLeft), mr = SafeMargin(s.MarginRight);
            double mt = SafeMargin(s.MarginTop), mb = SafeMargin(s.MarginBottom);

            var m = new GbtPreviewModel
            {
                PaperWidthMm = pw,
                PaperHeightMm = ph,
                Landscape = s.Landscape,
                InnerWidthMm = pw - ml - mr,
                InnerHeightMm = ph - mt - mb,
                ShowOuterBorder = s.ShowOuterBorder,
                ShowTitleBlock = s.ShowTitleBlock,
                IsGbLayout = GbtTitleBlockModel.NormalizeLayout(s.TitleBlockLayout) == GbtTitleBlockModel.LayoutGb4,
                IsValid = valid,
            };
            m.GenericRowCount = m.IsGbLayout ? 0 : GenericRows;
            m.HeaderText = "预览 " + pw.ToString("0", CultureInfo.InvariantCulture) + "×" +
                ph.ToString("0", CultureInfo.InvariantCulture) + " mm" +
                (s.Landscape ? " · 横向" : " · 纵向") + (s.ShowOuterBorder ? "" : " · 无外边界");

            if (valid) m.WarningMessage = null;
            else if (frameLayout == null) m.WarningMessage = validationError; // scale / margin range / null settings
            else if (m.IsInnerCollapsed) m.WarningMessage = "边距过大：内框无效";
            else if (m.IsTitleBlockOverflow) m.WarningMessage = "标题栏超出内框 (180×56 mm)";
            else m.WarningMessage = "内框过小 (< 20×20 mm)";
            if (!valid && string.IsNullOrEmpty(m.WarningMessage)) m.WarningMessage = "图框设置无效";

            double cw = GbtValidation.IsFinite(controlWidth) ? controlWidth : 0;
            double ch = GbtValidation.IsFinite(controlHeight) ? controlHeight : 0;
            double areaW = Math.Max(1, cw - 16);
            double areaH = Math.Max(1, ch - 34 - (valid ? 0 : WarningStripHeight));
            double k = Math.Min(areaW / pw, areaH / ph);
            m.PixelsPerMm = k;

            double x0 = CanvasLeft + (areaW - pw * k) / 2;
            double y0 = CanvasTop + (areaH - ph * k) / 2;
            m.PaperRect = new GbtPreviewRect(x0, y0, pw * k, ph * k);
            m.InnerRect = m.IsInnerCollapsed
                ? GbtPreviewRect.Empty
                : new GbtPreviewRect(x0 + ml * k, y0 + mt * k, m.InnerWidthMm * k, m.InnerHeightMm * k);

            var grid = new List<GbtPreviewLine>();
            m.TitleBlockRect = GbtPreviewRect.Empty;
            if (m.HasTitleBlockRect)
            {
                double tw = GbtCatalog.TitleBlockWidth * k;
                double th = GbtCatalog.TitleBlockHeight * k;
                var tb = new GbtPreviewRect(m.InnerRect.Right - tw, m.InnerRect.Bottom - th, tw, th);
                m.TitleBlockRect = tb;
                AddGrid(grid, tb, m.IsGbLayout);
            }
            m.TitleBlockGridLines = grid.AsReadOnly();
            return m;
        }

        /// <summary>
        /// Preview for live dialog input (S5-R1-01): <paramref name="scaleText"/> is the raw scale combo text.
        /// Never mutates <paramref name="settings"/>; invalid scale text yields IsValid=false with the parse reason
        /// while the margin geometry (collapse/overflow) is still reported.
        /// </summary>
        public static GbtPreviewModel BuildForFormInput(GbtSettings settings, string scaleText, double controlWidth, double controlHeight)
        {
            GbtSettings draft = (settings ?? GbtSettings.CreateDefault()).Clone();
            double parsedScale;
            string scaleError;
            if (GbtCatalog.TryParseScale(scaleText, out parsedScale, out scaleError))
            {
                draft.Scale = parsedScale;
                return Build(draft, controlWidth, controlHeight);
            }

            draft.Scale = double.NaN; // TryValidateFrameLayout rejects it deterministically
            GbtPreviewModel m = Build(draft, controlWidth, controlHeight);
            m.WarningMessage = "比例无效：" + scaleError;
            return m;
        }

        private static double SafeMargin(double margin)
        {
            return GbtValidation.Clamp(margin, GbtValidation.MarginMin, GbtValidation.MarginMax, 0);
        }

        // Mirrors GbtDrawing's title block (CAD y-up converted to screen y-down).
        private static void AddGrid(List<GbtPreviewLine> grid, GbtPreviewRect tb, bool gb4)
        {
            double w = GbtCatalog.TitleBlockWidth, h = GbtCatalog.TitleBlockHeight;
            if (!gb4)
            {
                for (int i = 1; i < GenericRows; i++)
                {
                    double y = tb.Y + tb.Height * i / (double)GenericRows;
                    grid.Add(new GbtPreviewLine(tb.X, y, tb.Right, y));
                }
                foreach (double col in GenericColumns)
                {
                    double x = tb.X + tb.Width * col / w;
                    grid.Add(new GbtPreviewLine(x, tb.Y, x, tb.Bottom));
                }
                return;
            }

            double lx = tb.X + tb.Width * Gb4LeftZoneWidth / w;
            grid.Add(new GbtPreviewLine(lx, tb.Y, lx, tb.Bottom));
            for (int i = 1; i < 8; i++) // 4 change rows + 4 signature rows of 7 mm
            {
                double y = tb.Y + tb.Height * i / 8.0;
                grid.Add(new GbtPreviewLine(tb.X, y, lx, y));
            }
            foreach (double rowY in Gb4RightRowsFromBottom)
            {
                double y = tb.Bottom - tb.Height * rowY / h;
                grid.Add(new GbtPreviewLine(lx, y, tb.Right, y));
            }
        }
    }
}
