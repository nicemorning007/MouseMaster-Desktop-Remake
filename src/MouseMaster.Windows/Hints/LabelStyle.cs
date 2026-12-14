using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using MouseMaster.Windows.Configuration;

namespace MouseMaster.Windows.Hints;

internal static class LabelStyle
{
    internal static SolidColorBrush Brush(int rgb, int transparency = 0) =>
        new(Color.FromArgb((byte)Math.Round(255 * (100 - transparency) / 100d),
            (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    internal static Typeface Typeface(string family) =>
        new(new FontFamily(family), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    // Measure on configuration changes, never in the keyboard hook.
    internal static Size Measure(Preferences settings)
    {
        var face = Typeface(settings.LabelFont);
        double width = 0, height = 0;
        foreach (char c in Preferences.Letters)
        {
            var glyph = new FormattedText(c.ToString(), CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, face, settings.FontSize, Brushes.Black, 1);
            width = Math.Max(width, glyph.Width);
            height = Math.Max(height, glyph.Height);
        }
        return new(width, height);
    }
}
