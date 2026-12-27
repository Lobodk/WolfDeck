using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WolfDeck;
using WolfDeck.Identity;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var application = new Application();
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/WolfDeck;component/Theme.xaml")
        });
        if (args is ["--native-actions"]) return CheckActions(application);
        if (args is ["--mixer-check"]) return CheckMixer(application);
        if (args is ["--watch-shortcut"]) return WatchShortcut(application);
        if (args is ["--action-tools", var toolsPath]) return CheckTools(application, Path.GetFullPath(toolsPath));
        if (args is ["--animated-preview", var gif]) return CheckGif(application, gif);
        if (args is ["--native-video", var video]) return CheckVideo(application, video);
        if (args is not [var path, var media]) return 2;
        var directory = Path.GetFullPath(path);
        var boardPath = Path.Combine(directory, "Board");
        if (!File.Exists(Path.Combine(boardPath, "board-v1.json"))) Seed(directory, boardPath, media);
        var window = new MainWindow(directory) { Topmost = true };
        return application.Run(window);
    }

    private static void Seed(string directory, string boardPath, string media)
    {
        var board = new BoardStore(boardPath);
        var assets = new BoardAssets(Path.Combine(boardPath, "media"));
        var profile = BoardStore.NewProfile("Estudio", "Principal");
        var page = profile.Pages[0];
        var folder = new DeckPage(Guid.NewGuid(), "Multimedia", page.Id, []);
        var device = Guid.NewGuid();
        new PairedDeviceStore(Path.Combine(directory, "PairedDevices")).Register(device, RandomNumberGenerator.GetBytes(32));

        string? Resource(string extension)
        {
            var file = Path.Combine(media, $"phase3-media.{extension}");
            return File.Exists(file) ? assets.ImportFile(file) : null;
        }

        DeckButton Tile(int slot, string label, ButtonArt art, params BoardAction[] actions) =>
            new(Guid.NewGuid(), slot, label, art, null, actions, []);
        var tiles = new[]
        {
            Tile(0, "Abrir archivos", new("#203954", "#182439"), new BoardAction("folder", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments))),
            Tile(1, "Fila de trabajo", new("#113444", "#124F5A"), new BoardAction("page", folder.Id.ToString())),
            Tile(2, "Reproducir", new("#263658", "#2B3650"), new BoardAction("media", "play")),
            Tile(3, "Silenciar", new("#382947", "#262840"), new BoardAction("volume", "mute")),
            Tile(4, "Imagen", new(Asset: Resource("png"))),
            Tile(5, "GIF", new(Asset: Resource("gif"))),
            Tile(6, "MP4", new(Asset: Resource("mp4"))),
            Tile(7, "WebM", new(Asset: Resource("webm"))),
            Tile(8, "Atajo", new("#1B3B40", "#1C293F"), new BoardAction("key", "CTRL+K"))
        };
        var work = profile with { Pages = [page with { Buttons = tiles }, folder] };
        board.Update(d => d with
        {
            Profiles = [work, BoardStore.NewProfile("Multimedia", "Inicio")],
            Assignments = [new(device, work.Id)],
            DeviceNames = new Dictionary<Guid, string> { [device] = "Android de pruebas" }
        });
    }

    private static int CheckActions(Application application)
    {
        var target = new TextBox { Margin = new Thickness(28) };
        var window = new Window
        {
            Title = "WolfDeck · prueba de entrada", Content = target, Width = 430, Height = 140,
            Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        var result = 1;
        window.Loaded += async (_, _) =>
        {
            await Task.Delay(250);
            window.Activate();
            Keyboard.Focus(target);
            await Task.Delay(100);
            var native = new WindowsActions();
            var where = Path.Combine(Environment.SystemDirectory, "where.exe");
            try
            {
                if (!target.IsKeyboardFocused || GetForegroundWindow() != new WindowInteropHelper(window).Handle)
                    throw new InvalidOperationException("The test input window does not own foreground focus.");
                if (!await native.Run([new("key", "A")], _ => { }, CancellationToken.None))
                    throw new InvalidOperationException("SendInput rejected the test pulse.");
                await Task.Delay(150);
                if (!string.Equals(target.Text, "a", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The test control did not receive the pulse.");
                if (!await native.Run([new("app", where)], _ => { }, CancellationToken.None))
                    throw new InvalidOperationException("The approved local executable did not start.");
                Console.WriteLine("PASS native input in isolated WPF window and local executable launch");
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); }
            finally { window.Close(); }
        };
        application.Run(window);
        return result;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    private static int CheckMixer(Application application)
    {
        // A silent, looped PCM stream creates a session belonging only to this QA process.
        using var audio = new MemoryStream();
        using (var wav = new BinaryWriter(audio, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            wav.Write("RIFF"u8); wav.Write(88236); wav.Write("WAVEfmt "u8); wav.Write(16);
            wav.Write((short)1); wav.Write((short)1); wav.Write(44100); wav.Write(88200);
            wav.Write((short)2); wav.Write((short)16); wav.Write("data"u8); wav.Write(88200); wav.Write(new byte[88200]);
        }
        audio.Position = 0;
        using var player = new SoundPlayer(audio);
        var window = new Window { Title = "WolfDeck · audio QA", Width = 280, Height = 110 };
        int result = 1;
        window.Loaded += async (_, _) =>
        {
            try
            {
                player.PlayLooping();
                await Task.Delay(750);
                var path = Environment.ProcessPath!;
                AudioMixer.Session? Current() => AudioMixer.Read().FirstOrDefault(s => s.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                var initial = Current() ?? throw new InvalidOperationException("The isolated render session was not exposed.");
                string first = initial.Level >= .5 ? "mix_down" : "mix_up";
                string second = initial.Level >= .5 ? "mix_up" : "mix_down";
                bool changedVolume = AudioMixer.Execute(first, path);
                bool level = changedVolume && Current() is { } changed && Math.Abs(changed.Level - initial.Level) > .02;
                bool restored = changedVolume && AudioMixer.Execute(second, path) && Current() is { } reset &&
                    Math.Abs(reset.Level - initial.Level) < .02;
                bool toggled = AudioMixer.Execute("mix_mute", path);
                bool mute = toggled && Current()?.Muted != initial.Muted;
                bool unmute = toggled && AudioMixer.Execute("mix_mute", path) && Current()?.Muted == initial.Muted;
                if (!level || !restored || !mute || !unmute)
                    throw new InvalidOperationException("The isolated audio session did not pass volume and mute checks.");
                Console.WriteLine("PASS Core Audio discovered, changed and restored the isolated app session");
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); }
            finally { player.Stop(); window.Close(); }
        };
        application.Run(window);
        return result;
    }

    private static int WatchShortcut(Application application)
    {
        var target = new TextBox { Margin = new Thickness(18), Text = "QA shortcut target" };
        var window = new Window
        {
            Title = "WolfDeck shortcut QA", Content = target, Width = 340, Height = 115, Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        int result = 1;
        target.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.S || Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift)) return;
            e.Handled = true;
            target.Text = "Shortcut received";
        };
        target.PreviewKeyUp += async (_, e) =>
        {
            if (e.Key is not (Key.S or Key.LeftCtrl or Key.LeftShift) || target.Text != "Shortcut received") return;
            await Task.Delay(150);
            if (result == 0 || !window.IsLoaded) return;
            if (new[] { 0x11, 0x10, 0x53 }.Any(key => (GetAsyncKeyState(key) & 0x8000) != 0)) return;
            result = 0;
            Console.WriteLine("PASS Android shortcut received by the QA window and all keys are up");
            window.Close();
        };
        window.Loaded += async (_, _) =>
        {
            window.Activate();
            Keyboard.Focus(target);
            await Task.Delay(250);
            if (!target.IsKeyboardFocused || GetForegroundWindow() != new WindowInteropHelper(window).Handle)
            {
                Console.Error.WriteLine("The QA window does not own keyboard focus.");
                window.Close();
                return;
            }
            Console.WriteLine("READY shortcut QA");
            await Task.Delay(TimeSpan.FromSeconds(25));
            if (window.IsLoaded) window.Close();
        };
        application.Run(window);
        return result;
    }

    private static int CheckTools(Application application, string directory)
    {
        Directory.CreateDirectory(directory);
        var window = new Window { Title = "WolfDeck · action tools QA", Width = 320, Height = 110 };
        int result = 1;
        window.Loaded += async (_, _) =>
        {
            try
            {
                if (!WebTarget.TryParse("youtube.com/watch?v=test", out var normalized) || normalized!.Scheme != "https" ||
                    WebsiteIcons.Allowed(new Uri("http://127.1/favicon.ico")) ||
                    WebsiteIcons.Allowed(new Uri("https://[::ffff:192.168.1.1]/")) ||
                    WebsiteIcons.Allowed(new Uri("https://printer.local/")) ||
                    WebsiteIcons.Allowed(new Uri("https://example.com:8443/")) ||
                    WebsiteIcons.PublicAddress(System.Net.IPAddress.Parse("100.64.0.2")) ||
                    !WebsiteIcons.PublicAddress(System.Net.IPAddress.Parse("2606:4700::1111")))
                    throw new InvalidOperationException("URL or network policy regression.");
                var candidates = WebsiteIcons.Candidates(new Uri("https://example.com/a/"),
                    """<link href="../icon.png" REL="shortcut icon"><link rel="icon" href="http://169.254.169.254/a">""");
                if (candidates.Single().AbsoluteUri != "https://example.com/icon.png")
                    throw new InvalidOperationException("The favicon parser did not filter candidates.");

                var assets = new BoardAssets(Path.Combine(directory, "media"));
                var icons = new ActionIcons(assets);
                var executable = Path.Combine(AppContext.BaseDirectory, "WolfDeck.exe");
                var applicationIcon = icons.ReadApplication(executable);
                var shortcut = Path.Combine(directory, "QA custom application.lnk");
                object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
                object? link = null;
                try
                {
                    link = ((dynamic)shell).CreateShortcut(shortcut);
                    ((dynamic)link).TargetPath = executable;
                    ((dynamic)link).Arguments = "--test-only";
                    ((dynamic)link).IconLocation = Path.Combine(Environment.SystemDirectory, "shell32.dll") + ",3";
                    ((dynamic)link).Save();
                }
                finally
                {
                    if (link is not null) Marshal.FinalReleaseComObject(link);
                    Marshal.FinalReleaseComObject(shell);
                }
                var linked = icons.ReadApplication(shortcut);
                if (!linked.ArgumentsOmitted || linked.Executable != executable || linked.Icon is null ||
                    applicationIcon.Icon is null || linked.Icon == applicationIcon.Icon)
                    throw new InvalidOperationException("The shortcut icon did not override the executable icon.");
                File.Copy(assets.Find(linked.Icon)!, Path.Combine(directory, "application-icon.png"), overwrite: true);
                var preview = new FormatConvertedBitmap(new BitmapImage(new Uri(assets.Find(linked.Icon)!)), PixelFormats.Bgra32, null, 0);
                var pixels = new byte[preview.PixelWidth * preview.PixelHeight * 4];
                preview.CopyPixels(pixels, preview.PixelWidth * 4, 0);
                if (!Enumerable.Range(0, pixels.Length / 4).Any(i => pixels[i * 4 + 3] < 255))
                    throw new InvalidOperationException("Application icon lost its transparency.");
                Console.WriteLine($"PASS custom shortcut icon {preview.PixelWidth}×{preview.PixelHeight} with transparency and safe executable target");
                var generic = await icons.ReadWebsite(new Uri("http://127.0.0.1/"), CancellationToken.None);
                foreach (var site in new[] { "https://www.youtube.com/", "https://www.twitch.tv/" })
                {
                    var uri = new Uri(site);
                    var icon = await icons.ReadWebsite(uri, CancellationToken.None);
                    var cached = await icons.ReadWebsite(uri, CancellationToken.None);
                    if (cached != icon || assets.Find(icon) is null)
                        throw new InvalidOperationException("The site icon was not retained.");
                    Console.WriteLine($"{uri.Host}: {(icon == generic ? "generic fallback" : "site icon")}");
                }
                if (ColorPicker.Parse("#FFAA95")?.A != 255 || ColorPicker.Parse("#7FFFAA95")?.A != 127 ||
                    ColorPicker.Parse("#FA") is not null) throw new InvalidOperationException("HEX regression.");
                Console.WriteLine("PASS network filters, icon cache and HEX parsing");
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { window.Close(); }
        };
        application.Run(window);
        return result;
    }

    private static int CheckGif(Application application, string path)
    {
        var preview = new GifPreview(Path.GetFullPath(path));
        var frames = new HashSet<object>();
        var window = new Window
        {
            Title = "WolfDeck · prueba GIF", Content = preview, Width = 260, Height = 220,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        window.Loaded += async (_, _) =>
        {
            for (int i = 0; i < 16; i++)
            {
                frames.Add(preview.Source);
                await Task.Delay(45);
            }
            window.Close();
        };
        application.Run(window);
        Console.WriteLine($"GIF rendering frames: {frames.Count}");
        return frames.Count > 1 ? 0 : 1;
    }

    private static int CheckVideo(Application application, string path)
    {
        var media = new MediaElement
        {
            Source = new Uri(Path.GetFullPath(path)), LoadedBehavior = MediaState.Manual, IsMuted = true
        };
        var window = new Window { Title = "WolfDeck · vídeo QA", Content = media, Width = 320, Height = 220 };
        int status = 1;
        using var deadline = new CancellationTokenSource();
        window.Closed += (_, _) => deadline.Cancel();
        media.MediaFailed += (_, e) =>
        {
            for (Exception? error = e.ErrorException; error is not null; error = error.InnerException)
                Console.WriteLine($"{error.GetType().Name} 0x{error.HResult:X8}");
            window.Close();
        };
        media.MediaEnded += (_, _) => { status = 0; Console.WriteLine("PASS native WPF video finished"); window.Close(); };
        window.Loaded += async (_, _) =>
        {
            media.Play();
            try { await Task.Delay(TimeSpan.FromSeconds(7), deadline.Token); window.Close(); }
            catch (OperationCanceledException) { }
        };
        application.Run(window);
        return status;
    }
}
