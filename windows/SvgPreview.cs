using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;

namespace WolfDeck;

internal static class SvgPreview
{
    internal static DrawingImage Render(string path)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 256 * 1024
        });
        return Render(reader);
    }

    internal static DrawingImage Render(XmlReader reader)
    {
        var root = XDocument.Load(reader).Root ?? throw new FormatException();
        var view = Numbers((string?)root.Attribute("viewBox"));
        var frame = view.Length == 4 ? new Rect(view[0], view[1], view[2], view[3]) :
            new Rect(0, 0, Number(root, "width", 100), Number(root, "height", 100));
        if (frame.Width is <= 0 or > 10000 || frame.Height is <= 0 or > 10000) throw new FormatException();
        var drawing = new DrawingGroup { ClipGeometry = new RectangleGeometry(frame) };
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(frame)));
        drawing.Children.Add(Shapes(root, Brushes.Black, null, 1));
        drawing.Freeze();
        return new DrawingImage(drawing);
    }

    private static Drawing Shapes(XElement element, Brush? fill, Brush? stroke, double thickness)
    {
        fill = Paint(element, "fill", fill);
        stroke = Paint(element, "stroke", stroke);
        thickness = Number(element, "stroke-width", thickness);
        var group = new DrawingGroup
        {
            Opacity = Math.Clamp(Number(element, "opacity", 1), 0, 1),
            Transform = TransformOf((string?)element.Attribute("transform"))
        };
        string? path = (string?)element.Attribute("d");
        double x = Number(element, "x"), y = Number(element, "y");
        Geometry? shape = element.Name.LocalName switch
        {
            "path" when path is not null => Geometry.Parse(path),
            "rect" => new RectangleGeometry(new Rect(x, y, Number(element, "width"), Number(element, "height")),
                Number(element, "rx"), Number(element, "ry")),
            "circle" => new EllipseGeometry(Center(element), Number(element, "r"), Number(element, "r")),
            "ellipse" => new EllipseGeometry(Center(element), Number(element, "rx"), Number(element, "ry")),
            "line" => new LineGeometry(new Point(Number(element, "x1"), Number(element, "y1")),
                new Point(Number(element, "x2"), Number(element, "y2"))),
            "polygon" or "polyline" => Points(element),
            _ => null
        };
        if (shape is not null)
            group.Children.Add(new GeometryDrawing(WithOpacity(fill, Number(element, "fill-opacity", 1)),
                stroke is null ? null : new Pen(WithOpacity(stroke, Number(element, "stroke-opacity", 1)), Math.Clamp(thickness, 0, 1000)), shape));
        foreach (var child in element.Elements()) group.Children.Add(Shapes(child, fill, stroke, thickness));
        return group;
    }

    private static Point Center(XElement element) => new(Number(element, "cx"), Number(element, "cy"));

    private static Transform TransformOf(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Transform.Identity;
        var matrix = Matrix.Identity;
        foreach (Match match in Regex.Matches(text, "([a-zA-Z]+)\\(([^()]*)\\)"))
        {
            var args = Numbers(match.Groups[2].Value);
            var part = Matrix.Identity;
            switch (match.Groups[1].Value)
            {
                case "translate" when args.Length is 1 or 2:
                    part.Translate(args[0], args.Length == 2 ? args[1] : 0);
                    break;
                case "scale" when args.Length is 1 or 2:
                    part.Scale(args[0], args.Length == 2 ? args[1] : args[0]);
                    break;
                case "rotate" when args.Length == 1:
                    part.Rotate(args[0]);
                    break;
                case "rotate" when args.Length == 3:
                    part.RotateAt(args[0], args[1], args[2]);
                    break;
                case "skewX" when args.Length == 1:
                    part.Skew(args[0], 0);
                    break;
                case "skewY" when args.Length == 1:
                    part.Skew(0, args[0]);
                    break;
                case "matrix" when args.Length == 6:
                    part = new Matrix(args[0], args[1], args[2], args[3], args[4], args[5]);
                    break;
                default: throw new FormatException();
            }
            matrix.Prepend(part);
        }
        return new MatrixTransform(matrix);
    }

    private static Geometry? Points(XElement element)
    {
        var points = Numbers((string?)element.Attribute("points"));
        if (points.Length < 4 || points.Length % 2 != 0) return null;
        var figure = new PathFigure { StartPoint = new Point(points[0], points[1]), IsClosed = element.Name.LocalName == "polygon" };
        for (int i = 2; i < points.Length; i += 2)
            figure.Segments.Add(new LineSegment(new Point(points[i], points[i + 1]), true));
        return new PathGeometry([figure]);
    }

    private static Brush? WithOpacity(Brush? brush, double opacity)
    {
        if (brush is null || opacity == 1) return brush;
        var copy = brush.Clone();
        copy.Opacity = Math.Clamp(opacity, 0, 1);
        return copy;
    }

    private static Brush? Paint(XElement element, string name, Brush? fallback) => (string?)element.Attribute(name) switch
    {
        null => fallback,
        "none" => null,
        var text => new SolidColorBrush((Color)ColorConverter.ConvertFromString(text))
    };

    private static double Number(XElement element, string name, double fallback = 0) =>
        (string?)element.Attribute(name) is { } value ? Parse(value.Trim().TrimEnd('p', 'x')) : fallback;

    private static double[] Numbers(string? text) => text?.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(Parse).ToArray() ?? [];

    private static double Parse(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number : throw new FormatException();
}
