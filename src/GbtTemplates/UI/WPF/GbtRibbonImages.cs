#if AUTOCAD
using System.Windows;
using System.Windows.Media;

namespace GbtTemplates
{
    /// <summary>Frozen vector icons drawn on a 32 x 32 grid: text-coloured outline plus accent detail.</summary>
    internal static class GbtRibbonImages
    {
        private const double Grid = 32;
        private const double Stroke = 2;

        internal static ImageSource Create(GbtCommandId id, GbtThemePalette palette, int size)
        {
            string outline, accent;
            bool fillAccent = false;
            switch (id)
            {
                case GbtCommandId.Frame:
                case GbtCommandId.Quick:
                    outline = "M3,5 H29 V27 H3 Z";
                    accent = "M17,19 H26 V24 H17 Z";
                    fillAccent = id == GbtCommandId.Quick;
                    break;
                case GbtCommandId.FrameFit:
                    outline = "M3,10 V3 H10 M22,3 H29 V10 M29,22 V29 H22 M10,29 H3 V22";
                    accent = "M9,11 H23 V21 H9 Z";
                    break;
                case GbtCommandId.Dim:
                case GbtCommandId.Build:
                    outline = "M5,6 V28 M27,6 V28";
                    accent = "M5,13 H27 M10,9 L5,13 L10,17 M22,9 L27,13 L22,17";
                    break;
                case GbtCommandId.Layers:
                    outline = "M3,16 L16,23 L29,16 M3,22 L16,29 L29,22";
                    accent = "M16,3 L29,10 L16,17 L3,10 Z";
                    break;
                case GbtCommandId.Restyle:
                case GbtCommandId.RestyleAll:
                    outline = "M4,29 H28";
                    accent = "M20,3 L28,11 L16,23 H8 V15 Z";
                    fillAccent = id == GbtCommandId.RestyleAll;
                    break;
                case GbtCommandId.Symbol:
                    outline = "M3,28 H29";
                    accent = "M6,16 L13,28 L26,5 M6,16 H19";
                    break;
                case GbtCommandId.Resource:
                    outline = "M3,6 H12 L15,10 H29 V27 H3 Z";
                    accent = "M16,13 V23 M11,18 H21";
                    break;
                case GbtCommandId.Map:
                    outline = "M3,5 H13 V15 H3 Z M19,19 H29 V29 H19 Z";
                    accent = "M13,10 H24 V19 M20,15 L24,19 L28,15";
                    break;
                case GbtCommandId.Pack:
                case GbtCommandId.Profiles:
                    outline = "M4,9 L16,3 L28,9 V23 L16,29 L4,23 Z";
                    accent = "M4,9 L16,15 L28,9 M16,15 V29";
                    break;
                case GbtCommandId.PackSync:
                    outline = "M26,18 C25,24 21,27 16,27 C12,27 9,25 7,22 M6,28 V21 H13";
                    accent = "M6,14 C7,8 11,5 16,5 C20,5 23,7 25,10 M26,4 V11 H19";
                    break;
                case GbtCommandId.Help:
                    outline = "M16,3 C23,3 29,9 29,16 C29,23 23,29 16,29 C9,29 3,23 3,16 C3,9 9,3 16,3 Z";
                    accent = "M11,12 C11,7 21,7 21,12 C21,16 16,16 16,20 M16,23 V25";
                    break;
                default: // Panel, Ribbon, Classic, UiAction: a window with a side strip.
                    outline = "M3,4 H29 V28 H3 Z M3,10 H29";
                    accent = "M20,10 H29 V28 H20 Z";
                    fillAccent = true;
                    break;
            }

            var group = new DrawingGroup();
            // Keeps every icon at the full grid size, whatever its geometry covers.
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null,
                new RectangleGeometry(new Rect(0, 0, Grid, Grid))));
            group.Children.Add(Layer(outline, palette.PrimaryText, false));
            group.Children.Add(Layer(accent, palette.Accent, fillAccent));
            group.Transform = new ScaleTransform(size / Grid, size / Grid);

            var image = new DrawingImage(group);
            image.Freeze();
            return image;
        }

        private static GeometryDrawing Layer(string path, GbtRgb color, bool fill)
        {
            var brush = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
            var pen = new Pen(brush, Stroke)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };
            return new GeometryDrawing(fill ? brush : null, pen, Geometry.Parse(path));
        }
    }
}
#endif
