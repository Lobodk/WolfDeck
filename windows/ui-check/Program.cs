using System.IO;
using System.Globalization;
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
        if (args is ["--watch-keyboard"]) return WatchShortcut(application, true);
        if (args is ["--keyboard-recorder", var keyboardPath]) return CheckKeyboardRecorder(application, keyboardPath);
        if (args is ["--update-settings", var settingsPath]) return CheckUpdateSettings(application, settingsPath);
        if (args is ["--startup-check", var data]) return CheckStartup(application, data);
        if (args is ["--star-search"]) return CheckStarSearch();
        if (args is ["--star-picker", var starPath]) return CheckStarPicker(application, starPath);
        if (args is ["--design-fixture", var designPath]) return CheckDesign(application, designPath);
        if (args is ["--adaptive-design", var adaptivePath]) return CheckAdaptiveDesign(application, adaptivePath);
        if (args is ["--premium-design", var premiumPath, var premiumMedia])
            return CheckAdaptiveDesign(application, premiumPath, premiumMedia);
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

    private static int CheckStartup(Application application, string directory)
    {
        var storage = Path.Combine(directory, "Board");
        var board = new BoardStore(storage);
        var first = board.Snapshot().Document.Profiles[0];
        var alternate = BoardStore.NewProfile("QA profile two", "QA page");
        var firstPhone = Guid.NewGuid();
        var otherPhone = Guid.NewGuid();
        var pairings = new PairedDeviceStore(Path.Combine(directory, "PairedDevices"));
        pairings.Register(firstPhone, RandomNumberGenerator.GetBytes(32));
        pairings.Register(otherPhone, RandomNumberGenerator.GetBytes(32));
        board.Update(d => d with
        {
            Profiles = [first, alternate],
            Assignments = [new(firstPhone, first.Id), new(otherPhone, first.Id)],
            DeviceNames = new() { [firstPhone] = "QA Android one", [otherPhone] = "QA Android two" }
        });
        var scope = Guid.NewGuid().ToString("N");
        using var owner = new DesktopInstance(scope);
        int result = 1;
        var window = new MainWindow(directory);
        application.MainWindow = window;
        var watchdog = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        watchdog.Tick += (_, _) => { watchdog.Stop(); application.Shutdown(1); };
        window.ContentRendered += TrayRendered;
        window.Start(startInTray: true);
        watchdog.Start();
        window.Dispatcher.BeginInvoke(() =>
        {
            bool duplicateDenied = Task.Run(() =>
            {
                using var duplicate = new DesktopInstance(scope);
                if (duplicate.IsPrimary) return false;
                duplicate.RequestShow();
                return true;
            }).GetAwaiter().GetResult();
            if (!owner.IsPrimary || !duplicateDenied || window.IsVisible || window.IsLoaded)
            {
                window.Close();
                return;
            }
            owner.Listen(window.Dispatcher, window.ShowFromTray);
        });
        application.Run();
        return result;

        void TrayRendered(object? sender, EventArgs args)
        {
            window.ContentRendered -= TrayRendered;
            if (!window.IsVisible || !window.IsLoaded) { window.Close(); return; }
            window.WindowState = WindowState.Maximized;
            window.WindowState = WindowState.Minimized;
            if (window.IsVisible) { window.Close(); return; }
            window.ShowFromTray();
            if (!window.IsVisible || window.WindowState != WindowState.Maximized || window.Topmost)
            { window.Close(); return; }
            application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window.Close();
            var normal = new MainWindow(directory);
            application.MainWindow = normal;
            normal.ContentRendered += (_, _) =>
            {
                try
                {
                    if (!normal.IsVisible || !normal.IsLoaded) throw new InvalidOperationException("Normal startup was hidden.");
                    Select(normal, "QA Android one");
                    normal.UpdateLayout();
                    Select(normal, alternate.Name);
                    var saved = new BoardStore(storage).Snapshot().Document;
                    if (saved.ProfileFor(firstPhone) != alternate.Id || saved.ProfileFor(otherPhone) != first.Id)
                        throw new InvalidOperationException("Editor selection changed the wrong device.");
                    Console.WriteLine("PASS hidden startup, duplicate activation, tray restoration, normal WPF render");
                    Console.WriteLine("PASS actual editor selection persisted only for the selected phone");
                    result = 0;
                }
                catch (Exception error) { Console.Error.WriteLine(error.Message); }
                watchdog.Stop();
                application.Shutdown(result);
            };
            normal.Start(startInTray: false);
        }

        static void Select(Window window, string label)
        {
            var combo = Controls(window).OfType<ComboBox>()
                .Single(c => c.Items.Cast<object>().Any(item => Equals(item, label)));
            combo.SelectedItem = label;
        }

        static IEnumerable<DependencyObject> Controls(DependencyObject node)
        {
            yield return node;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                foreach (var child in Controls(VisualTreeHelper.GetChild(node, i))) yield return child;
        }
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

    private static int CheckStarSearch()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("es");
        var lights = StarActionChoice.Create("v_lights", "lights_controller", _ => "Luces");
        var emote = StarActionChoice.Create("emote_agree", "player_emotes", _ => throw new InvalidOperationException());
        var unclassified = StarActionChoice.Create("new_id", "new_category", _ => "Sin traducción");
        StarActionChoice[] choices = [lights, emote, unclassified];
        if (lights.Label != "v_lights · lights_controller — Luces" || !lights.Matches("LÚCES light") ||
            !lights.Matches("v_lights") || lights.Matches("fuel") || !emote.Matches("asentir") ||
            StarActionChoice.Labels.Count != 191 ||
            !StarActionChoice.Filter(choices, StarActionTab.Character, "luces", false).SequenceEqual([lights]) ||
            StarActionChoice.Filter(choices, StarActionTab.Character, "luces", true).Any() ||
            !StarActionChoice.Filter(choices, StarActionTab.Character, " ", false).SequenceEqual([emote]) ||
            !StarActionChoice.Filter(choices, StarActionTab.Ships, "", false).SequenceEqual([lights]) ||
            !StarActionChoice.Filter(choices, StarActionTab.All, "", false).SequenceEqual(choices))
            return 1;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        if (StarActionChoice.Create("v_lights_off", "lights_controller", _ => "").Friendly != "Turn off lights")
            return 1;
        Console.WriteLine("PASS 191 bilingual labels, accents, global search, tab restriction and unclassified actions");
        return 0;
    }

    private static int CheckAdaptiveDesign(Application application, string directory, string? media = null)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("es");
        string[] names = ["Escritorio", "Streaming", "Star Citizen", "Control de misión", "Centro de control"];
        if (media is null) AdaptiveFixture.Create(Path.Combine(directory, "Board"));
        else AdaptiveFixture.CreateShowcase(Path.Combine(directory, "Board"), media);
        var window = new MainWindow(directory) { Width = 1500, Height = 920 };
        int result = 1;
        window.ContentRendered += async (_, _) =>
        {
            try
            {
                foreach (int count in AdaptiveFixture.Counts)
                {
                    string page = media is null ? $"QA {count}" : names[Array.IndexOf(AdaptiveFixture.Counts, count)];
                    var combo = Walk(window).OfType<ComboBox>().Single(box => box.Items.Contains(page));
                    combo.SelectedItem = page;
                    await window.Dispatcher.InvokeAsync(window.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    var tiles = Walk(window).OfType<AdaptiveDeckPanel>().Single();
                    if (tiles.Children.Count != count || tiles.ActualWidth <= 0 || tiles.ActualHeight <= 0)
                        throw new InvalidOperationException($"Unexpected tile geometry for {count} buttons.");
                    foreach (FrameworkElement tile in tiles.Children)
                    {
                        var bounds = tile.TransformToAncestor(tiles).TransformBounds(new Rect(tile.RenderSize));
                        if (bounds.Width < 20 || bounds.Height < 20 || bounds.Right > tiles.ActualWidth + 2 ||
                            bounds.Bottom > tiles.ActualHeight + 2)
                            throw new InvalidOperationException($"A tile overflowed with {count} buttons.");
                    }
                    if (media is not null || count is 12 or 48)
                    {
                        if (media is not null && count is 12 or 24)
                        {
                            var key = (FrameworkElement)tiles.Children[count == 12 ? 9 : 18];
                            var peer = System.Windows.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(key);
                            (peer?.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                                as System.Windows.Automation.Provider.IInvokeProvider)?.Invoke();
                        }
                        if (media is not null && count is 6 or 12 or 24) await Task.Delay(1450);
                        int w = (int)Math.Ceiling(window.ActualWidth), h = (int)Math.Ceiling(window.ActualHeight);
                        var image = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                        image.Render(window);
                        var png = new PngBitmapEncoder();
                        png.Frames.Add(BitmapFrame.Create(image));
                        using var output = File.Create(Path.Combine(directory, $"windows-{count}.png"));
                        png.Save(output);
                    }
                    Console.WriteLine($"PASS WPF auto {count}");
                }
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { window.Close(); }
        };
        application.Run(window);
        return result;

        static IEnumerable<DependencyObject> Walk(DependencyObject node)
        {
            yield return node;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                foreach (var child in Walk(VisualTreeHelper.GetChild(node, i))) yield return child;
        }
    }

    private static int CheckDesign(Application application, string directory)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("es");
        directory = Path.GetFullPath(directory);
        var storage = new BoardStore(Path.Combine(directory, "Board"));
        var profile = BoardStore.NewProfile("WolfDeck", "Inicio");
        var tiles = new (int Slot, string Label, string Kind, string Target, string Icon, string Color)[]
        {
            (0, "Inicio", "page", "back", "home", "#18DDF2"), (1, "Reproducir", "media", "play", "play", "#39F4D4"),
            (2, "Pausar", "media", "play", "pause", "#F5FAFF"), (3, "Volumen +", "volume", "up", "volume_up", "#F5FAFF"),
            (4, "Volumen -", "volume", "down", "volume_down", "#F5FAFF"), (5, "Luces", "sc_action", "v_lights", "lights", "#FFE35D"),
            (6, "Escudos", "sc_metric", "shields", "shield", "#18DDF2"), (7, "Despegar", "sc_action", "v_flightready", "rocket", "#E0F7FF"),
            (8, "Abrir puertas", "sc_action", "v_open_all_doors", "door", "#43F3E2"), (9, "Cerrar puertas", "sc_action", "v_close_all_doors", "door", "#43F3E2"),
            (15, "CPU", "monitor", "cpu", "chip", "#42ECDD"), (16, "Encender", "sc_action", "v_power_set_on", "power", "#FC705F"),
            (17, "Apagar", "sc_action", "v_power_set_off", "power", "#E8F7FF"), (23, "GPU", "monitor", "gpu", "gpu", "#42ECDD"),
            (24, "Silenciar", "volume", "mute", "mute", "#F5FAFF"), (25, "Subir volumen", "volume", "up", "volume", "#F5FAFF"),
            (26, "Bajar volumen", "volume", "down", "volume_down", "#F5FAFF"), (27, "Tren de aterrizaje", "sc_action", "v_toggle_landing_system", "landing", "#F5FAFF"),
            (31, "RAM", "monitor", "ram", "ram", "#42ECDD")
        };
        var home = profile.Pages[0] with { Buttons = tiles.Select(item => new DeckButton(Guid.NewGuid(), item.Slot, item.Label,
            new ButtonArt("#132638", "#0E1E2D", Icon: item.Icon, IconColor: item.Color), null,
            [new(item.Kind, item.Target, false)], [])).ToArray() };
        storage.Update(doc => doc with { Profiles = [profile with { Rows = 4, Columns = 8,
            Pages = [home, new(Guid.NewGuid(), "Multimedia", null, []), new(Guid.NewGuid(), "Monitorización", null, [])] }] });
        var window = new MainWindow(directory) { Width = 1400, Height = 880, ShowActivated = false };
        int result = 1;
        window.Loaded += async (_, _) =>
        {
            try
            {
                if (DeckIcons.All.Count < 40 || DeckLabel.Wrap("Tren de aterrizaje", 10, 2, t => t.Length, false) != "Tren de\naterrizaje" ||
                    DeckLabel.Wrap("Extraordinariamente", 6, 2, t => t.Length, true) != "…")
                    throw new InvalidOperationException("Catalog or label wrapping failed.");
                await Task.Delay(350);
                var grid = Walk(window).OfType<System.Windows.Controls.Primitives.UniformGrid>().Single(g => g.Children.Count == 32);
                var key = (FrameworkElement)grid.Children[27];
                var peer = System.Windows.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(key);
                (peer?.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                    as System.Windows.Automation.Provider.IInvokeProvider)?.Invoke();
                await Task.Delay(220);
                Capture("editor.png");
                window.Width = 910;
                window.Height = 650;
                await Task.Delay(210);
                if (grid.ActualWidth <= 0 || Walk(window).OfType<GridSplitter>().Count() != 2)
                    throw new InvalidOperationException("Workspace did not reflow.");
                window.WindowState = WindowState.Maximized;
                await Task.Delay(250);
                Capture("editor-max.png");
                Exception? pickerFailure = null;
                _ = window.Dispatcher.BeginInvoke(() =>
                {
                    var popup = window.OwnedWindows.Cast<Window>().Single();
                    try
                    {
                        var search = Walk(popup).OfType<TextBox>().Single();
                        var list = Walk(popup).OfType<ListBox>().Single();
                        Capture("galeria.png", popup);
                        search.Text = "radar";
                        var icon = list.Items.Cast<ListBoxItem>().Single(item => Equals(item.Tag, "radar"));
                        if (!Equals(icon.Tag, "radar")) throw new InvalidOperationException("Icon search failed.");
                        list.SelectedItem = icon;
                        var favorite = Walk(popup).OfType<Button>().Single(b => Equals(b.Content, "Añadir o quitar favorito"));
                        favorite.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        list.SelectedItem = list.Items.Cast<ListBoxItem>().Single(item => Equals(item.Tag, "radar"));
                        var apply = Walk(popup).OfType<Button>().Single(b => Equals(b.Content, "Usar icono"));
                        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch (Exception error) { pickerFailure = error; }
                    finally { if (popup.IsVisible) popup.Close(); }
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var picker = typeof(MainWindow).GetMethod("ChooseDeckIcon",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                picker.Invoke(window, null);
                if (pickerFailure is not null) throw pickerFailure;
                var saved = new BoardStore(Path.Combine(directory, "Board")).Snapshot().Document.Profiles.Single()
                    .Pages[0].Buttons.Single(b => b.Slot == 27);
                if (saved.Art.Icon != "radar" || saved.Tap is not [{ Target: "v_toggle_landing_system", Approved: false }] ||
                    !File.ReadAllText(Path.Combine(directory, "icon-favorites.json")).Contains("radar", StringComparison.Ordinal))
                    throw new InvalidOperationException("Changing the icon changed the action, its authorization, or failed to save.");
                Console.WriteLine("PASS WPF editor 4x8 at normal and maximized sizes, resizable columns, vector catalog and two-line text");
                Console.WriteLine("PASS icon picker search, favorites and icon change preserving action and authorization");
                window.WindowState = WindowState.Normal;
                window.Width = 1400;
                window.Height = 880;
                foreach (var (label, file) in new[] { ("Ajustes", "ajustes.png"), ("Actualizaciones", "actualizaciones.png") })
                {
                    if (Walk(window).OfType<StackPanel>().FirstOrDefault(panel =>
                        panel.Children.OfType<Button>().Any(b => Equals(b.Tag, label))) is not { } nav)
                        throw new InvalidOperationException($"Missing navigation for {label}.");
                    nav.Children.OfType<Button>().Single(b => Equals(b.Tag, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.UpdateLayout();
                    Capture(file);
                }
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); }
            finally { window.Close(); }
        };
        application.Run(window);
        return result;

        void Capture(string name, Window? target = null)
        {
            target ??= window;
            target.UpdateLayout();
            var image = new RenderTargetBitmap((int)target.ActualWidth, (int)target.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render(target);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var output = File.Create(Path.Combine(directory, name));
            encoder.Save(output);
        }

        static IEnumerable<DependencyObject> Walk(DependencyObject node)
        {
            yield return node;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                foreach (var child in Walk(VisualTreeHelper.GetChild(node, i))) yield return child;
        }
    }

    private static int CheckStarPicker(Application application, string directory)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("es");
        var window = new MainWindow(directory);
        int result = 1;
        window.ContentRendered += (_, _) =>
        {
            window.Dispatcher.BeginInvoke(() =>
            {
                var dialog = window.OwnedWindows.Cast<Window>().Single();
                try
                {
                    var panel = Descendants(dialog).OfType<StackPanel>()
                        .Single(p => p.Children.OfType<ListBox>().Any());
                    var tabs = panel.Children.OfType<TabControl>().Single();
                    var list = panel.Children.OfType<ListBox>().Single();
                    var search = panel.Children.OfType<TextBox>().Single();
                    var limit = panel.Children.OfType<CheckBox>().Single();
                    tabs.SelectedIndex = 1;
                    if (list.Items.Count != 1 || ((StarActionChoice)list.Items[0]).Name != "emote_agree")
                        throw new InvalidOperationException("Character tab did not filter the list.");
                    search.Text = "apagar luces";
                    if (list.Items.Count != 1 || ((StarActionChoice)list.Items[0]).Name != "v_lights_off")
                        throw new InvalidOperationException("Global search did not cross tabs.");
                    limit.IsChecked = true;
                    limit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (list.Items.Count != 0) throw new InvalidOperationException("Tab restriction was ignored.");
                    search.Clear();
                    if (list.Items.Count != 1 || ((StarActionChoice)list.Items[0]).Name != "emote_agree")
                        throw new InvalidOperationException("Clearing search did not restore the tab.");
                    Console.WriteLine("PASS WPF Star Citizen dialog, tabs and linked search field");
                    result = 0;
                }
                catch (Exception error) { Console.Error.WriteLine(error.Message); }
                finally { dialog.Close(); }
            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.ChooseStarAction([("v_lights_off", "lights_controller"), ("emote_agree", "player_emotes")], "");
            window.Close();
        };
        application.Run(window);
        return result;

        static IEnumerable<DependencyObject> Descendants(DependencyObject node)
        {
            yield return node;
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                foreach (var nested in Descendants(child))
                    yield return nested;
        }
    }

    private static int CheckUpdateSettings(Application application, string directory)
    {
        Directory.CreateDirectory(directory);
        var pane = new UpdatePane(directory, key => key, _ => { }, () => { }, _ => { });
        var window = new Window { Title = "WolfDeck Update QA", Content = pane, Width = 400, Height = 350 };
        int result = 1;
        window.Loaded += (_, _) =>
        {
            try
            {
                var automatic = pane.Children.OfType<CheckBox>().Single();
                automatic.IsChecked = true;
                automatic.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                pane.Children.OfType<ComboBox>().Single().SelectedIndex = 0;
                using var restored = new UpdatePane(directory, key => key, _ => { }, () => { }, _ => { });
                if (restored.Children.OfType<CheckBox>().Single().IsChecked != true ||
                    restored.Children.OfType<ComboBox>().Single().SelectedIndex != 0)
                    throw new InvalidOperationException("The update channel or startup preference did not persist.");
                Console.WriteLine("PASS WPF update channel and optional startup-check preference persistence");
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); }
            finally { pane.Dispose(); window.Close(); }
        };
        application.Run(window);
        return result;
    }

    private static int CheckKeyboardRecorder(Application application, string directory)
    {
        var window = new MainWindow(directory) { Topmost = true, Title = "WolfDeck Keyboard QA" };
        var panel = new StackPanel { Margin = new Thickness(18) };
        var target = new TextBox();
        string saved = "";
        window.Content = panel;
        window.AddRecorder(panel, "", value => saved = value);
        panel.Children.Add(target);
        var record = (Button)((WrapPanel)panel.Children[1]).Children[0];
        var capture = (TextBox)panel.Children[2];
        var native = new WindowsActions.NativeKeys();
        int result = 1;
        window.Loaded += async (_, _) =>
        {
            try
            {
                var handle = new WindowInteropHelper(window).Handle;
                var until = DateTime.UtcNow.AddSeconds(35);
                while (GetForegroundWindow() != handle && DateTime.UtcNow < until)
                {
                    window.Activate();
                    await Task.Delay(225);
                }
                var layout = KeyboardNative.GetKeyboardLayout(0);
                Console.WriteLine($"Active keyboard layout: {((long)layout & 0xFFFF):X4}");
                uint letter = KeyboardNative.MapVirtualKeyEx(0x27, 3, layout);
                var control = new KeyboardKey(0xA3, 0x1D, true);
                var enye = new KeyboardKey((ushort)letter, 0x27);
                var keypad = new KeyboardKey(0x6F, 0x35, true);
                async Task Record(KeyTransition[] given)
                {
                    saved = "";
                    record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Task.Delay(60);
                    if (GetForegroundWindow() != handle || !capture.IsKeyboardFocused)
                        throw new InvalidOperationException($"The isolated recorder did not own foreground focus " +
                            $"(window: {GetForegroundWindow() == handle}, control: {capture.IsKeyboardFocused}).");
                    var held = new List<KeyboardKey>();
                    try
                    {
                        foreach (var step in given)
                        {
                            if (!native.Send(step.Key, step.Up)) throw new InvalidOperationException("Could not send test key.");
                            if (step.Up) held.Remove(step.Key);
                            else held.Add(step.Key);
                        }
                    }
                    finally
                    {
                        foreach (var key in held.AsEnumerable().Reverse()) native.Send(key, true);
                    }
                    await Task.Delay(120);
                    if (!KeyChord.TryParse(saved, out var actual) ||
                        !given.Select(x => (x.Key.Scan, x.Key.Extended, x.Up)).SequenceEqual(
                            actual.Select(x => (x.Key.Scan, x.Key.Extended, x.Up))))
                        throw new InvalidOperationException("Unexpected recording: " +
                            string.Join(", ", actual.Select(x => $"{x.Key.VirtualKey:X2}/{x.Key.Scan:X2}/{x.Key.Extended}/{x.Up}")));
                }
                await Record([new(control), new(enye), new(enye, true), new(control, true)]);
                var savedEnye = saved;
                if (((long)layout & 0x3FF) == 0x0A && KeyChord.Display(enye, key => key) != "Ñ")
                    throw new InvalidOperationException($"Spanish OEM key was displayed as '{KeyChord.Display(enye, key => key)}' (VK {letter:X2}).");
                var alt = new KeyboardKey(0xA4, 0x38);
                await Record([new(alt), new(keypad), new(keypad, true), new(alt, true)]);

                target.Focus();
                await Task.Delay(80);
                if (!target.IsKeyboardFocused || GetForegroundWindow() != handle)
                    throw new InvalidOperationException("The replay test did not own foreground focus.");
                var seen = new List<KeyTransition>();
                void Observe(ref MSG message, ref bool handled)
                {
                    if (message.hwnd == handle && message.message is 0x100 or 0x101 or 0x104 or 0x105)
                        seen.Add(new(KeyboardKey.FromMessage(message.wParam.ToInt32(), message.lParam),
                            message.message is 0x101 or 0x105));
                }
                ComponentDispatcher.ThreadFilterMessage += Observe;
                try
                {
                    if (!await new WindowsActions().Run([new("key", savedEnye)], _ => { }, CancellationToken.None))
                        throw new InvalidOperationException("The recorded shortcut could not be replayed.");
                    await Task.Delay(120);
                    if (!seen.SequenceEqual([new(control), new(enye), new(enye, true), new(control, true)]) ||
                        native.IsDown(control) || native.IsDown(enye))
                        throw new InvalidOperationException("The target did not receive the recorded sequence and releases.");
                }
                finally { ComponentDispatcher.ThreadFilterMessage -= Observe; }
                Console.WriteLine("PASS WPF recorder and native replay: OEM key, right Ctrl, NumPad divide, exact press/release order.");
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); }
            finally { window.Close(); }
        };
        application.Run(window);
        return result;
    }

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

    private static int WatchShortcut(Application application, bool physical = false)
    {
        var target = new TextBox { Margin = new Thickness(18), Text = "QA shortcut target" };
        var window = new Window
        {
            Title = physical ? "WolfDeck Android Keyboard QA" : "WolfDeck shortcut QA",
            Content = target, Width = 340, Height = 115, Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        int result = 1;
        target.PreviewKeyDown += (_, e) =>
        {
            uint letter = KeyboardNative.MapVirtualKeyEx(0x27, 3, KeyboardNative.GetKeyboardLayout(0));
            if (physical ? KeyInterop.VirtualKeyFromKey(e.Key) != letter || !Keyboard.IsKeyDown(Key.RightCtrl)
                : e.Key != Key.S || Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift)) return;
            e.Handled = true;
            target.Text = "Shortcut received";
        };
        target.PreviewKeyUp += async (_, e) =>
        {
            if (target.Text != "Shortcut received") return;
            await Task.Delay(150);
            if (result == 0 || !window.IsLoaded) return;
            int letter = (int)KeyboardNative.MapVirtualKeyEx(0x27, 3, KeyboardNative.GetKeyboardLayout(0));
            if ((physical ? new[] { 0xA3, letter } : [0x11, 0x10, 0x53])
                .Any(key => (GetAsyncKeyState(key) & 0x8000) != 0)) return;
            result = 0;
            Console.WriteLine("PASS Android shortcut received by the QA window and all keys are up");
            window.Close();
        };
        window.Loaded += async (_, _) =>
        {
            window.Activate();
            Keyboard.Focus(target);
            if (physical)
            {
                var until = DateTime.UtcNow.AddSeconds(35);
                while (GetForegroundWindow() != new WindowInteropHelper(window).Handle && DateTime.UtcNow < until)
                    await Task.Delay(150);
            }
            await Task.Delay(250);
            if (!target.IsKeyboardFocused || GetForegroundWindow() != new WindowInteropHelper(window).Handle)
            {
                Console.Error.WriteLine("The QA window does not own keyboard focus.");
                window.Close();
                return;
            }
            Console.WriteLine("READY shortcut QA");
            await Task.Delay(TimeSpan.FromSeconds(physical ? 70 : 25));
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
