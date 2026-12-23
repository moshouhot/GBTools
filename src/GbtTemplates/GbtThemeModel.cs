using System;
using System.Globalization;

namespace GbtTemplates
{
    internal enum GbtColorTheme
    {
        Dark = 0,
        Light = 1,
    }

    internal readonly struct GbtRgb
    {
        internal GbtRgb(int rgb)
        {
            R = (byte)(rgb >> 16);
            G = (byte)(rgb >> 8);
            B = (byte)rgb;
        }

        public byte R { get; }
        public byte G { get; }
        public byte B { get; }

        /// <summary>"#RRGGBB".</summary>
        public string ToHex()
        {
            return "#" + R.ToString("X2", CultureInfo.InvariantCulture) + G.ToString("X2", CultureInfo.InvariantCulture) +
                B.ToString("X2", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>V15-S4b: immutable colour set of one UI theme (no UI framework types).</summary>
    internal sealed class GbtThemePalette
    {
        internal GbtThemePalette(GbtColorTheme theme, int panel, int surface, int card, int hover, int selected,
            int primary, int secondary, int muted, int accent, int accentHover, int accentText, int border,
            int disabled, int success, int warning, int error)
        {
            Theme = theme;
            PanelBackground = new GbtRgb(panel);
            SurfaceBackground = new GbtRgb(surface);
            CardBackground = new GbtRgb(card);
            HoverBackground = new GbtRgb(hover);
            SelectedBackground = new GbtRgb(selected);
            PrimaryText = new GbtRgb(primary);
            SecondaryText = new GbtRgb(secondary);
            MutedText = new GbtRgb(muted);
            Accent = new GbtRgb(accent);
            AccentHover = new GbtRgb(accentHover);
            AccentText = new GbtRgb(accentText);
            Border = new GbtRgb(border);
            DisabledText = new GbtRgb(disabled);
            SuccessText = new GbtRgb(success);
            WarningText = new GbtRgb(warning);
            ErrorText = new GbtRgb(error);
        }

        public GbtColorTheme Theme { get; }
        public GbtRgb PanelBackground { get; }
        public GbtRgb SurfaceBackground { get; }
        public GbtRgb CardBackground { get; }
        public GbtRgb HoverBackground { get; }
        public GbtRgb SelectedBackground { get; }
        public GbtRgb PrimaryText { get; }
        public GbtRgb SecondaryText { get; }
        public GbtRgb MutedText { get; }
        public GbtRgb Accent { get; }
        public GbtRgb AccentHover { get; }
        public GbtRgb AccentText { get; }
        public GbtRgb Border { get; }
        public GbtRgb DisabledText { get; }
        public GbtRgb SuccessText { get; }
        public GbtRgb WarningText { get; }
        public GbtRgb ErrorText { get; }
    }

    internal static class GbtThemeModel
    {
        private static readonly GbtThemePalette Dark = new GbtThemePalette(GbtColorTheme.Dark,
            0x252A30, 0x30363D, 0x363D45, 0x3F4750, 0x294766,
            0xF1F3F5, 0xBCC5CF, 0x9AA5B1, 0x78BCFF, 0x9CCEFF, 0x10202F, 0x505A65,
            0x717B86, 0x6FD08C, 0xF2C14E, 0xFF8A80);

        private static readonly GbtThemePalette Light = new GbtThemePalette(GbtColorTheme.Light,
            0xF4F5F7, 0xFFFFFF, 0xFFFFFF, 0xE9EDF2, 0xD6E8FA,
            0x20252B, 0x505B66, 0x5F6B77, 0x075DA8, 0x064B87, 0xFFFFFF, 0xCBD1D8,
            0x8D97A1, 0x1B6E3A, 0x8A5300, 0xB3261E);

        /// <summary>AutoCAD COLORTHEME value (0 = dark, 1 = light); anything unrecognised is Dark.</summary>
        public static GbtColorTheme ParseColorTheme(object rawValue)
        {
            bool light;
            if (rawValue is short || rawValue is int || rawValue is long || rawValue is byte || rawValue is sbyte ||
                rawValue is ushort || rawValue is uint)
                light = Convert.ToInt64(rawValue, CultureInfo.InvariantCulture) == 1;
            else
                light = rawValue as string == "1";
            return light ? GbtColorTheme.Light : GbtColorTheme.Dark;
        }

        public static GbtThemePalette GetPalette(GbtColorTheme theme)
        {
            return theme == GbtColorTheme.Light ? Light : Dark;
        }
    }
}
