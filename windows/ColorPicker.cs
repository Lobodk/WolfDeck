using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace WolfDeck;

internal sealed class ColorPicker : StackPanel
{
    private const int Size = 228;
    private static readonly BitmapSource Wheel = DrawWheel();
    private static readonly List<Color> Recent = [];
    private readonly Ellipse marker = new() { Width = 15, Height = 15, Stroke = Brushes.Black,
        StrokeThickness = 2, Fill = Brushes.Transparent, IsHitTestVisible = false };
    private readonly Border sample = new() { Width = 40, CornerRadius = new CornerRadius(8) };
    private readonly Slider brightness = new() { Minimum = 0, Maximum = 1 };
    private readonly Slider opacity = new() { Minimum = 0, Maximum = 1 };
    private readonly TextBox hex = new() { MinWidth = 128 };
    private readonly TextBox[] rgb = [new() { Width = 67 }, new() { Width = 67 }, new() { Width = 67 }];
    private double hue, saturation, light, alpha;
    private bool rendering;
    private bool valid = true;
    internal string Value => Hex(ToColor(hue, saturation, light, alpha));

    internal ColorPicker(string value, Func<string, string> resource)
    {
        var top = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var wheel = new Canvas { Width = Size, Height = Size, Background = new ImageBrush(Wheel),
            Clip = new EllipseGeometry(new Point(Size / 2.0, Size / 2.0), Size / 2.0, Size / 2.0),
            Cursor = Cursors.Cross };
        System.Windows.Automation.AutomationProperties.SetName(wheel, resource("EditorColorWheel"));
        wheel.Children.Add(marker);
        wheel.MouseLeftButtonDown += (_, e) => { wheel.CaptureMouse(); PointAt(e.GetPosition(wheel)); };
        wheel.MouseMove += (_, e) => { if (wheel.IsMouseCaptured) PointAt(e.GetPosition(wheel)); };
        wheel.MouseLeftButtonUp += (_, _) => wheel.ReleaseMouseCapture();
        top.Children.Add(wheel);
        var checker = new Border { Margin = new Thickness(14, 0, 0, 0), Background = Checker(), Child = sample,
            CornerRadius = new CornerRadius(8) };
        top.Children.Add(checker);
        Children.Add(top);

        AddSlider(brightness, resource("EditorColorBrightness"), value => light = value);
        AddSlider(opacity, resource("EditorColorOpacity"), value => alpha = value);
        var colorFields = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        Children.Add(colorFields);
        var hexGroup = Field("HEX", hex);
        colorFields.Children.Add(hexGroup);
        hex.TextChanged += (_, _) =>
        {
            if (rendering) return;
            if (Parse(hex.Text) is { } color) Set(color, hex);
            else { valid = false; hex.BorderBrush = Brushes.IndianRed; }
        };
        foreach (var (input, i) in rgb.Select((input, i) => (input, i)))
        {
            colorFields.Children.Add(Field("RGB"[i].ToString(), input));
            input.TextChanged += (_, _) =>
            {
                if (rendering) return;
                var channels = new byte[3];
                valid = rgb.Select((box, n) => byte.TryParse(box.Text, out channels[n])).All(ok => ok);
                if (valid) Set(Color.FromArgb(Channel(alpha), channels[0], channels[1], channels[2]), input);
                else input.BorderBrush = Brushes.IndianRed;
            };
        }
        Children.Add(Palette(resource("EditorColorPresets"), new[]
        {
            Colors.White, Colors.Black, Color.FromRgb(80, 221, 240), Color.FromRgb(83, 106, 255),
            Color.FromRgb(169, 105, 242), Color.FromRgb(250, 124, 160), Color.FromRgb(255, 170, 149),
            Color.FromRgb(249, 206, 90), Color.FromRgb(97, 217, 153), Color.FromArgb(0, 0, 0, 0)
        }));
        if (Recent.Count > 0) Children.Add(Palette(resource("EditorRecentColors"), Recent));
        Set(Parse(value) ?? Colors.White);
    }

    internal bool Accept()
    {
        if (!valid) return false;
        var color = ToColor(hue, saturation, light, alpha);
        Recent.Remove(color);
        Recent.Insert(0, color);
        if (Recent.Count > 10) Recent.RemoveAt(10);
        return true;
    }

    private void AddSlider(Slider slider, string title, Action<double> set)
    {
        Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, 8, 0, 1) });
        slider.Style = (Style)Application.Current.FindResource("ColorGradientSlider");
        System.Windows.Automation.AutomationProperties.SetName(slider, title);
        Children.Add(slider);
        slider.ValueChanged += (_, e) =>
        {
            if (rendering) return;
            set(e.NewValue);
            Refresh();
        };
    }

    private static StackPanel Field(string label, TextBox input)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 2, 8, 0) };
        stack.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 3) });
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        stack.Children.Add(input);
        return stack;
    }

    private StackPanel Palette(string title, IEnumerable<Color> colors)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title });
        var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 2) };
        foreach (var color in colors)
        {
            var button = new Button { Width = 27, Height = 27, Padding = new Thickness(0), ToolTip = Hex(color),
                Background = new SolidColorBrush(color) };
            System.Windows.Automation.AutomationProperties.SetName(button, Hex(color));
            button.Click += (_, _) => Set(color);
            row.Children.Add(button);
        }
        stack.Children.Add(row);
        return stack;
    }

    private void PointAt(Point point)
    {
        double x = point.X - Size / 2.0, y = point.Y - Size / 2.0;
        hue = (Math.Atan2(y, x) / (2 * Math.PI) + 1) % 1;
        saturation = Math.Min(1, Math.Sqrt(x * x + y * y) / (Size / 2.0));
        if (light == 0) light = 1;
        Refresh();
    }

    private void Set(Color color, TextBox? keep = null)
    {
        double red = color.R / 255.0, green = color.G / 255.0, blue = color.B / 255.0;
        light = Math.Max(red, Math.Max(green, blue));
        double spread = light - Math.Min(red, Math.Min(green, blue));
        saturation = light == 0 ? 0 : spread / light;
        if (spread > 0)
        {
            double sector = light == red ? (green - blue) / spread : light == green
                ? 2 + (blue - red) / spread : 4 + (red - green) / spread;
            hue = (sector / 6 + 1) % 1;
        }
        alpha = color.A / 255.0;
        Refresh(keep);
    }

    private void Refresh(TextBox? keep = null)
    {
        rendering = true;
        valid = true;
        try
        {
            double distance = saturation * (Size / 2.0 - 1);
            Canvas.SetLeft(marker, Size / 2.0 + Math.Cos(hue * 2 * Math.PI) * distance - marker.Width / 2);
            Canvas.SetTop(marker, Size / 2.0 + Math.Sin(hue * 2 * Math.PI) * distance - marker.Height / 2);
            var color = ToColor(hue, saturation, light, alpha);
            sample.Background = new SolidColorBrush(color);
            var opaque = ToColor(hue, saturation, light, 1);
            brightness.Background = new LinearGradientBrush(Colors.Black, ToColor(hue, saturation, 1, 1), 0);
            opacity.Background = new LinearGradientBrush(Color.FromArgb(0, opaque.R, opaque.G, opaque.B), opaque, 0);
            brightness.Value = light;
            opacity.Value = alpha;
            hex.ClearValue(Control.BorderBrushProperty);
            foreach (var field in rgb) field.ClearValue(Control.BorderBrushProperty);
            if (keep != hex) hex.Text = Hex(color);
            var values = new[] { color.R, color.G, color.B };
            for (int i = 0; i < rgb.Length; i++)
                if (keep != rgb[i]) rgb[i].Text = values[i].ToString(CultureInfo.InvariantCulture);
        }
        finally { rendering = false; }
    }

    internal static Color? Parse(string text)
    {
        string value = text.Trim();
        if (value.Length is not (7 or 9) || value[0] != '#' ||
            !uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint data)) return null;
        return Color.FromArgb(value.Length == 7 ? (byte)255 : (byte)(data >> 24), (byte)(data >> 16), (byte)(data >> 8), (byte)data);
    }

    private static string Hex(Color color) => color.A == 255 ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
        : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    private static byte Channel(double value) => (byte)Math.Round(value * 255);

    private static Color ToColor(double hue, double saturation, double value, double alpha)
    {
        (double r, double g, double b) = ((int)(hue * 6) % 6) switch
        {
            0 => (1d, hue * 6 % 1, 0d), 1 => (1 - hue * 6 % 1, 1d, 0d),
            2 => (0d, 1d, hue * 6 % 1), 3 => (0d, 1 - hue * 6 % 1, 1d),
            4 => (hue * 6 % 1, 0d, 1d), _ => (1d, 0d, 1 - hue * 6 % 1)
        };
        return Color.FromArgb(Channel(alpha), Channel(value * (1 - saturation + r * saturation)),
            Channel(value * (1 - saturation + g * saturation)), Channel(value * (1 - saturation + b * saturation)));
    }

    private static BitmapSource DrawWheel()
    {
        var pixels = new byte[Size * Size * 4];
        for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        {
            double dx = x - (Size - 1) / 2.0, dy = y - (Size - 1) / 2.0;
            var color = ToColor((Math.Atan2(dy, dx) / (2 * Math.PI) + 1) % 1,
                Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / (Size / 2.0)), 1, 1);
            int i = (y * Size + x) * 4;
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = 255;
        }
        var wheel = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Bgra32, null, pixels, Size * 4);
        wheel.Freeze();
        return wheel;
    }

    private static Brush Checker()
    {
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 12, 12))));
        drawing.Children.Add(new GeometryDrawing(Brushes.LightGray, null, new RectangleGeometry(new Rect(0, 0, 6, 6))));
        drawing.Children.Add(new GeometryDrawing(Brushes.LightGray, null, new RectangleGeometry(new Rect(6, 6, 6, 6))));
        return new DrawingBrush(drawing) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 12, 12), ViewportUnits = BrushMappingMode.Absolute };
    }
}
