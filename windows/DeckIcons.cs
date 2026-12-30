using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WolfDeck;

internal sealed record DeckIcon(string Id, string Category, string Spanish, string English,
    Geometry Geometry, Geometry Fill, double Viewport, double StrokeWidth)
{
    internal string Name => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es" ? Spanish : English;
}

internal static class DeckIcons
{
    internal static IReadOnlyDictionary<string, DeckIcon> All { get; } = Load();

    private static Dictionary<string, DeckIcon> Load()
    {
        using var reader = new StreamReader(typeof(DeckIcons).Assembly.GetManifestResourceStream("WolfDeck.Icons.txt")!);
        var catalog = new Dictionary<string, DeckIcon>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            var value = line.Split('|');
            var geometry = Geometry.Parse(value[4]);
            geometry.Freeze();
            var fill = value.Length > 7 && value[7].Length > 0 ? Geometry.Parse("F1 " + value[7]) : Geometry.Empty;
            fill.Freeze();
            catalog.Add(value[0], new(value[0], value[1], value[2], value[3], geometry, fill,
                value.Length > 5 ? double.Parse(value[5], CultureInfo.InvariantCulture) : 24,
                value.Length > 6 ? double.Parse(value[6], CultureInfo.InvariantCulture) : 1.65));
        }
        return catalog;
    }

    internal static Image Draw(DeckIcon icon, Brush color)
    {
        var pen = new Pen(color, icon.StrokeWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round };
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null,
            new RectangleGeometry(new Rect(0, 0, icon.Viewport, icon.Viewport))));
        group.Children.Add(new GeometryDrawing(null, pen, icon.Geometry));
        if (!icon.Fill.IsEmpty()) group.Children.Add(new GeometryDrawing(color, null, icon.Fill));
        group.Freeze();
        return new Image { Source = new DrawingImage(group), Stretch = Stretch.Uniform };
    }
}
