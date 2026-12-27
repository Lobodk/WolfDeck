using System;
using System.IO;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace WolfDeck;

internal sealed class GifPreview : Image
{
    private readonly BitmapFrame[] frames;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    private int index;

    internal GifPreview(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[10];
        stream.ReadExactly(header);
        int width = header[6] | header[7] << 8, height = header[8] | header[9] << 8;
        if (width is < 1 or > 1024 || height is < 1 or > 1024)
            throw new InvalidDataException("GIF dimensions exceed the preview budget.");
        stream.Position = 0;
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count is < 1 or > 120 || width * (long)height * decoder.Frames.Count > 10_000_000)
            throw new InvalidDataException("GIF frame budget exceeded.");
        frames = [.. decoder.Frames];
        timer.Tick += (_, _) => Render((index + 1) % frames.Length);
        Loaded += (_, _) => Animate(true);
        Unloaded += (_, _) => timer.Stop();
        Render(0);
    }

    private void Render(int frame)
    {
        index = frame;
        Source = frames[frame];
        var metadata = frames[frame].Metadata as BitmapMetadata;
        var delay = metadata?.GetQuery("/grctlext/Delay") as ushort? ?? 10;
        timer.Interval = TimeSpan.FromMilliseconds(Math.Max(34, delay * 10));
    }

    internal void Animate(bool enabled)
    {
        if (enabled && frames.Length > 1 && IsLoaded) timer.Start();
        else timer.Stop();
    }
}
