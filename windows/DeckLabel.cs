using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WolfDeck;

internal static class DeckLabel
{
    internal static TextBlock Create(string value, ButtonArt art)
    {
        var typeface = new Typeface(art.Font switch { "serif" => "Georgia", "monospace" => "Consolas", _ => "Segoe UI" });
        var ink = new SolidColorBrush((Color)ColorConverter.ConvertFromString(art.TextColor));
        var block = new TextBlock { FontFamily = typeface.FontFamily, Foreground = ink,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.NoWrap, ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        block.SizeChanged += (_, _) =>
        {
            double width = block.ActualWidth, height = block.ActualHeight;
            if (width <= 0 || height <= 0) return;
            double scale = VisualTreeHelper.GetDpi(block).PixelsPerDip;
            int max = Math.Clamp((int)(height / 1.16), 5, Math.Min(18, art.Size));
            for (int size = max; size >= 5; size--)
            {
                int lines = Math.Clamp((int)(height / (size * 1.16)), 1, 2);
                double Width(string text) => new FormattedText(text, CultureInfo.CurrentCulture, block.FlowDirection,
                    typeface, size, ink, scale).WidthIncludingTrailingWhitespace;
                var formatted = Wrap(value, width, lines, Width, size == 5);
                if (formatted is null) continue;
                block.FontSize = size;
                block.LineHeight = size * 1.16;
                block.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                block.Text = formatted;
                break;
            }
        };
        return block;
    }

    internal static string? Wrap(string value, double available, int limit, Func<string, double> measure, bool trim)
    {
        var lines = new List<string>();
        string current = "";
        foreach (var word in value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = current.Length == 0 ? word : current + " " + word;
            if (measure(candidate) <= available) { current = candidate; continue; }
            if (current.Length != 0 && lines.Count + 1 < limit && measure(word) <= available)
            {
                lines.Add(current);
                current = word;
                continue;
            }
            if (!trim) return null;
            while (current.Length != 0 && measure(current + "…") > available)
            {
                int space = current.LastIndexOf(' ');
                current = space < 0 ? "" : current[..space];
            }
            lines.Add(measure("…") <= available ? current + "…" : "");
            return string.Join("\n", lines);
        }
        if (current.Length != 0) lines.Add(current);
        return string.Join("\n", lines);
    }
}
