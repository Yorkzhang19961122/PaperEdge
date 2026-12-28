using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace PaperEdge.App.Infrastructure;

/// <summary>Approximate WPF text width (DIPs) for layout calculations done outside the visual tree.</summary>
internal static class UiTextMeasure
{
    private static readonly Typeface Face = new(
        new FontFamily("Microsoft YaHei UI, Segoe UI"),
        FontStyles.Normal,
        FontWeights.Normal,
        FontStretches.Normal);

    public static double TextWidth(string? text, double fontSize)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        try
        {
            var formatted = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                Face,
                fontSize,
                Brushes.Black,
                1.0);
            return formatted.WidthIncludingTrailingWhitespace;
        }
        catch
        {
            return text.Length * fontSize;
        }
    }
}
