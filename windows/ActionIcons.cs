using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;

namespace WolfDeck;

internal sealed class ActionIcons(BoardAssets assets)
{
    private readonly Dictionary<string, string> cache = new(StringComparer.Ordinal);
    private const int MaxSide = 1024;
    internal sealed record ApplicationSelection(string Executable, string? Icon, bool ArgumentsOmitted);

    internal ApplicationSelection ReadApplication(string path)
    {
        string file = RequireLocalFile(path);
        string icon = file;
        int index = 0;
        bool argumentsOmitted = false;
        if (Path.GetExtension(file).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            object? shell = null, shortcut = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!);
                shortcut = ((dynamic)shell!).CreateShortcut(file);
                argumentsOmitted = !string.IsNullOrWhiteSpace((string)((dynamic)shortcut).Arguments);
                file = RequireLocalFile(Environment.ExpandEnvironmentVariables((string)((dynamic)shortcut).TargetPath));
                string location = (string)((dynamic)shortcut).IconLocation;
                var separator = location.LastIndexOf(',');
                if (separator > 0 && int.TryParse(location.AsSpan(separator + 1), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int configured))
                {
                    try
                    {
                        icon = RequireLocalFile(Environment.ExpandEnvironmentVariables(location[..separator].Trim().Trim('"')));
                        index = configured;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { icon = file; }
                }
                else icon = file;
            }
            finally
            {
                if (shortcut is not null) Marshal.FinalReleaseComObject(shortcut);
                if (shell is not null) Marshal.FinalReleaseComObject(shell);
            }
        }
        if (!Path.GetExtension(file).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a local executable.");
        var id = ReadLocalIcon(icon, index) ?? (icon != file || index != 0 ? ReadLocalIcon(file, 0) : null);
        return new(file, id, argumentsOmitted);
    }

    internal async Task<string> ReadWebsite(Uri address, CancellationToken token)
    {
        string key = "web:" + new UriBuilder(address) { Fragment = "", Query = "" }.Uri.AbsoluteUri;
        if (Find(key) is { } cached) return cached;
        BitmapSource? frame = null;
        try
        {
            var data = await WebsiteIcons.Fetch(address, token);
            if (data is not null) frame = Decode(data);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or NotSupportedException or FormatException or ArgumentException or
            InvalidOperationException or XmlException or COMException) { }
        token.ThrowIfCancellationRequested();
        return frame is not null ? Save(key, frame) : Remember(key, GenericWebsite());
    }

    private string? ReadLocalIcon(string path, int index)
    {
        var info = new FileInfo(path);
        string key = $"app:{path}:{index}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
        if (Find(key) is { } cached) return cached;
        try
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension == ".ico" && index == 0 && info.Length <= WebsiteIcons.IconLimit)
                return Decode(File.ReadAllBytes(path)) is { } original ? Save(key, original) : null;
            if (extension is not (".exe" or ".dll" or ".ico")) return null;
            int result = SHDefExtractIcon(path, index, 0, out var icon, 0, 256);
            if (icon == 0) return null;
            try
            {
                return result == 0 ? Save(key, Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions())) : null;
            }
            finally { DestroyIcon(icon); }
        }
        catch (Exception error) when (error is IOException or NotSupportedException or FormatException or COMException) { return null; }
    }

    private static string RequireLocalFile(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path[2] is not ('\\' or '/'))
            throw new InvalidDataException("Expected a local drive path.");
        var full = Path.GetFullPath(path);
        if (full[2..].Contains(':') || new DriveInfo(Path.GetPathRoot(full)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("Expected a local file.");
        for (string? item = full; item is not null; item = Path.GetDirectoryName(item))
            if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Redirected app icon paths are not supported.");
        return full;
    }

    private string? Find(string key) => cache.TryGetValue(key, out var id) && assets.Find(id) is not null ? id : null;

    private string Save(string key, BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return Remember(key, assets.ImportPng(buffer.ToArray()));
    }

    private string Remember(string key, string id)
    {
        if (cache.Count >= 128) cache.Clear();
        cache[key] = id;
        return id;
    }

    private string GenericWebsite()
    {
        const string key = "web:generic";
        if (Find(key) is { } cached) return cached;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(80, 221, 240)), 5);
            var center = new Point(64, 64);
            context.DrawEllipse(null, pen, center, 48, 48);
            context.DrawEllipse(null, pen, center, 21, 48);
            context.DrawLine(pen, new Point(16, 64), new Point(112, 64));
            context.DrawLine(pen, new Point(26, 40), new Point(102, 40));
            context.DrawLine(pen, new Point(26, 88), new Point(102, 88));
        }
        var bitmap = new RenderTargetBitmap(128, 128, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return Save(key, bitmap);
    }

    private static BitmapSource? Decode(byte[] data)
    {
        using var stream = new MemoryStream(data);
        if (BoardAssets.SafeSvg(data))
        {
            using var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null, MaxCharactersInDocument = 256 * 1024 });
            var vector = SvgPreview.Render(xml);
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                double scale = 256 / Math.Max(vector.Width, vector.Height);
                double width = vector.Width * scale, height = vector.Height * scale;
                context.DrawImage(vector, new Rect((256 - width) / 2, (256 - height) / 2, width, height));
            }
            var bitmap = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            return bitmap;
        }
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.None);
        if (decoder.Frames.Count > 32) return null;
        var frame = decoder.Frames.Where(f => f.PixelWidth is > 0 and <= MaxSide && f.PixelHeight is > 0 and <= MaxSide)
            .MaxBy(f => f.PixelWidth * f.PixelHeight);
        return frame is null ? null : new WriteableBitmap(frame);
    }

    [DllImport("shell32.dll", EntryPoint = "SHDefExtractIconW", CharSet = CharSet.Unicode)]
    private static extern int SHDefExtractIcon(string file, int index, uint flags, out nint large, nint small, uint size);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(nint icon);
}
