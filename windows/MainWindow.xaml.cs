using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using WolfDeck.Identity;
using WolfDeck.Transport;
using WolfDeck.Updates;
using System.Threading.Tasks;
using System.Threading;

namespace WolfDeck;

public partial class MainWindow : Window
{
    private readonly BoardRuntime board;
    private readonly ActionIcons actionIcons;
    private readonly IntegrationHub integrations;
    private readonly DesktopTray tray;
    private readonly UpdatePane updater;
    private readonly string dataDirectory;
    private readonly Dictionary<DeckButton, TextBlock> indicators = new();
    private AudioMixer.Session[] mixerChoices = [];
    private (string Name, string Category)[] starChoices = [];
    private readonly CancellationTokenSource editorClosed = new();
    private readonly Dictionary<(Guid Profile, Guid Page, Guid Button), CancellationTokenSource> iconRequests = new();
    private readonly PairedDeviceStore devices;
    private readonly LanService lan;
    private readonly System.Windows.Threading.DispatcherTimer refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<Guid, TextBlock> deviceStatus = new();
    private Guid selectedDevice;
    private PairingWindow? pairingWindow;
    private bool pairing;
    private Guid selectedProfile, selectedPage;
    private int selectedSlot;
    private bool secondary;
    private bool longGesture;
    private int inspectorTab;
    private DeckButton? clipboard;
    private StackPanel? properties;
    private UniformGrid? tiles;
    private ScrollViewer? tileViewport;
    private Point dragOrigin;
    private const string DragFormat = "WolfDeck/EditorSlot";
    private const string ActionDragFormat = "WolfDeck/EditorAction";

    internal static string UserDataDirectory()
    {
        var layout = InstallLayout.User();
        return layout.IsInstalledProcess ? layout.DataRoot :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WolfDeck");
    }

    public MainWindow() : this(UserDataDirectory())
    {
    }

    internal MainWindow(string dataDirectory)
    {
        InitializeComponent();
        this.dataDirectory = dataDirectory;
        Title = "WolfDeck";
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(CultureInfo.CurrentUICulture.IetfLanguageTag);
        var directory = Path.Combine(dataDirectory, "Board");
        integrations = new(new IntegrationCredentials(Path.Combine(dataDirectory, "Integrations")));
        board = new(new BoardStore(directory), new BoardAssets(Path.Combine(directory, "media")), integrations);
        actionIcons = new(board.Assets);
        devices = new(Path.Combine(dataDirectory, "PairedDevices"));
        lan = new(board, devices, Path.Combine(dataDirectory, "PrivateNetwork"),
            new TlsIdentityStore(Path.Combine(dataDirectory, "TlsIdentity")));
        AddNav("▦", Resource("EditorEditor"), Editor);
        AddNav("▤", Resource("EditorProfiles"), Profiles);
        AddNav("◎", Resource("EditorDevices"), Devices);
        AddNav("⚙", Resource("EditorSettings"), Settings);
        MinButton.ToolTip = Resource("EditorMinimize");
        MaxButton.ToolTip = Resource("EditorMaximizeOrRestore");
        CloseButton.ToolTip = Resource("EditorClose");
        AddDeviceButton.Content = "＋ " + Resource("EditorAddDevice");
        tray = new(Resource("EditorShowWolfDeck"), Resource("EditorExitWolfDeck"),
            () => Dispatcher.Invoke(ShowFromTray), () => Dispatcher.Invoke(Close));
        updater = new(dataDirectory, Resource, value => Notice.Text = value, Close);
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) Hide(); };
        Closed += (_, _) => { updater.Dispose(); refresh.Stop(); editorClosed.Cancel(); lan.Dispose(); integrations.Dispose(); tray.Dispose(); };
        Loaded += async (_, _) =>
        {
            RefreshStatus();
            if (Environment.GetCommandLineArgs().Contains("--tray")) Hide();
            refresh.Tick += (_, _) => RefreshStatus();
            refresh.Start();
            updater.CheckAtStartup();
            try { await lan.StartAsync(); }
            catch (Exception error) when (LocalFailure(error)) { Notice.Text = Resource("EditorNetworkUnavailable"); }
        };
        Editor();
    }

    private static readonly System.Resources.ResourceManager EditorResources = new("WolfDeck.Strings", typeof(MainWindow).Assembly);
    private static string Resource(string key) => EditorResources.GetString(key, CultureInfo.CurrentUICulture) ?? key;
    private static Brush Brush(string value) => (Brush)new BrushConverter().ConvertFromString(value)!;
    private void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
    private void ShowFromTray() { Show(); WindowState = WindowState.Normal; Activate(); }

    private void AddNav(string icon, string label, Action click)
    {
        var button = Button(icon + "  " + label, () =>
        {
            HighlightNavigation(label);
            click();
        });
        button.Tag = label;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Navigation.Children.Add(button);
        if (Navigation.Children.Count == 1) HighlightNavigation(label);
    }

    private void HighlightNavigation(string label)
    {
        deviceStatus.Clear();
        indicators.Clear();
        foreach (Button button in Navigation.Children)
            button.Foreground = (Brush)FindResource(Equals(button.Tag, label) ? "AccentBrush" : "SecondaryTextBrush");
    }

    private void RefreshStatus()
    {
        bool online = lan.Endpoint is not null;
        LanBadge.Text = "●  " + Resource(online ? "EditorPrivateOnline" : "EditorPrivateOffline");
        LanBadge.Foreground = (Brush)FindResource(online ? "AccentBrush" : "SecondaryTextBrush");
        foreach (var (id, label) in deviceStatus)
        {
            bool connected = lan.IsConnected(id);
            label.Text = "●  " + Resource(connected ? "EditorDeviceConnected" : "EditorDeviceOffline");
            label.Foreground = (Brush)FindResource(connected ? "AccentBrush" : "SecondaryTextBrush");
        }
        if (pairingWindow is not null && !online) pairingWindow.Close();
        if (!IsVisible) return;
        foreach (var (button, label) in indicators)
        {
            var reading = integrations.Read(button);
            label.Text = reading is { Available: true, Value: double value }
                ? value.ToString("0.#", CultureInfo.CurrentCulture) + reading.Unit
                : reading?.Active is bool active ? (active ? "●" : "○") : "—";
            label.Foreground = reading?.Active == true ? (Brush)FindResource("AccentBrush") : Brush(button.Art.TextColor);
        }
    }

    private static Button Button(string label, Action click)
    {
        var button = new Button { Content = label };
        button.Click += (_, _) => click();
        return button;
    }

    private static TextBlock Text(string text, int size = 14) =>
        new() { Text = text, FontSize = size, Margin = new Thickness(0, 0, 0, 8) };

    private bool Save(Func<DeckDocument, DeckDocument> edit)
    {
        try
        {
            board.Store.Update(edit);
            Notice.Text = Resource("EditorChangesSaved");
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            Notice.Text = Resource("EditorChangeWasNotSavedCheckTheValues");
            return false;
        }
    }

    private (DeckProfile Profile, DeckPage Page) Selection()
    {
        var document = board.Store.Snapshot().Document;
        var profile = document.Profiles.FirstOrDefault(p => p.Id == selectedProfile) ?? document.Profiles[0];
        var page = profile.Pages.FirstOrDefault(p => p.Id == selectedPage) ?? profile.Pages[0];
        selectedProfile = profile.Id;
        selectedPage = page.Id;
        selectedSlot = Math.Clamp(selectedSlot, 0, profile.Rows * profile.Columns - 1);
        return (profile, page);
    }

    private bool UpdateProfile(Func<DeckProfile, DeckProfile> edit)
    {
        var id = Selection().Profile.Id;
        return Save(d => d with { Profiles = d.Profiles.Select(p => p.Id == id ? edit(p) : p).ToArray() });
    }

    private bool UpdateButtons(Func<DeckButton[], DeckButton[]> edit)
    {
        var page = Selection().Page.Id;
        return UpdateProfile(p => p with
            { Pages = p.Pages.Select(q => q.Id == page ? q with { Buttons = edit(q.Buttons) } : q).ToArray() });
    }

    private void Editor()
    {
        HighlightNavigation(Resource("EditorEditor"));
        var (profile, page) = Selection();
        var wrapper = new Grid();
        wrapper.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(204) });
        wrapper.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        wrapper.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(284) });
        Workspace.Content = wrapper;
        var library = ActionLibrary();
        wrapper.Children.Add(library);
        var canvas = new DockPanel { Margin = new Thickness(12, 0, 12, 0) };
        Grid.SetColumn(canvas, 1);
        wrapper.Children.Add(canvas);
        var header = new StackPanel { Margin = new Thickness(0, 2, 0, 9) };
        DockPanel.SetDock(header, Dock.Top);
        canvas.Children.Add(header);
        header.Children.Add(Text(Resource("EditorDeckEditor"), 27));
        var settings = new WrapPanel { Margin = new Thickness(0, 0, 0, 9) };
        header.Children.Add(settings);
        var document = board.Store.Snapshot().Document;
        var all = document.Profiles;
        var deviceList = ActiveDevices();
        AddChoice(settings, Resource("EditorDevice"), [Resource("EditorAllDevices"), .. deviceList.Select(x => DeviceName(document, x.Id))],
            Array.FindIndex(deviceList, d => d.Id == selectedDevice) + 1, i =>
            {
                selectedDevice = i == 0 ? Guid.Empty : deviceList[i - 1].Id;
                var assigned = document.Assignments.FirstOrDefault(x => x.Device == selectedDevice)?.Profile;
                if (selectedDevice != Guid.Empty) { selectedProfile = assigned ?? all[0].Id; selectedPage = Guid.Empty; }
                Editor();
            });
        AddChoice(settings, Resource("EditorProfile"), all.Select(x => x.Name).ToArray(),
            Array.FindIndex(all, x => x.Id == profile.Id), index =>
            { selectedProfile = all[index].Id; selectedPage = Guid.Empty; secondary = false; Editor(); });
        AddChoice(settings, Resource("EditorPageFolder"), profile.Pages
            .Select(x => x.Parent is null ? x.Name : "↳ " + x.Name).ToArray(),
            Array.FindIndex(profile.Pages, x => x.Id == page.Id), index =>
            { selectedPage = profile.Pages[index].Id; secondary = false; Editor(); });
        var commands = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        header.Children.Add(commands);
        commands.Children.Add(Button("＋ " + Resource("EditorAddButton"), NewButton));
        commands.Children.Add(MenuButton(Resource("EditorPageOrFolder"),
            (Resource("EditorNewPage"), () => AddPage(false)), (Resource("EditorNewFolder"), () => AddPage(true))));
        commands.Children.Add(MenuButton(Resource("EditorEditButton"), EditOptions()));
        if (selectedDevice != Guid.Empty)
            commands.Children.Add(Button(Resource("EditorAssignCurrentProfile"), () => AssignProfile(selectedDevice, profile.Id)));

        var controls = new WrapPanel { Margin = new Thickness(10, 9, 0, 0) };
        var layout = new DockPanel();
        DockPanel.SetDock(controls, Dock.Bottom);
        layout.Children.Add(controls);
        AddField(controls, Resource("EditorRows"), profile.Rows.ToString(), v => GridSize(v, 0), 60);
        AddField(controls, Resource("EditorColumns"), profile.Columns.ToString(), v => GridSize(v, 1), 70);
        AddField(controls, Resource("EditorGap"), profile.Gap.ToString(), v => GridSize(v, 2), 76);
        var viewport = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
        };
        var grid = new UniformGrid { Rows = profile.Rows, Columns = profile.Columns, Margin = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        viewport.SizeChanged += (_, _) =>
        {
            var available = Math.Max(0, viewport.ActualWidth - 26);
            var cell = Math.Clamp(Math.Floor(available / profile.Columns), 42, 116);
            grid.Width = profile.Columns * cell;
            grid.Height = profile.Rows * cell;
            UpdateMediaVisibility();
        };
        viewport.ScrollChanged += (_, _) => UpdateMediaVisibility();
        viewport.Content = grid;
        layout.Children.Add(viewport);
        canvas.Children.Add(Card(layout, 1, "#101622"));
        tiles = grid;
        tileViewport = viewport;

        properties = new StackPanel();
        var inspector = Card(new ScrollViewer { Content = properties, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 11);
        Grid.SetColumn(inspector, 2);
        wrapper.Children.Add(inspector);
        DrawTiles();
        DrawProperties();
    }

    private void GridSize(string text, int field)
    {
        if (!int.TryParse(text, out int n)) return;
        UpdateProfile(p => field switch
        {
            0 => p with { Rows = n },
            1 => p with { Columns = n },
            _ => p with { Gap = n }
        });
        Application.Current.Dispatcher.BeginInvoke(new Action(Editor));
    }

    private static Border Card(UIElement child, double padding = 12, string color = "#151C28") => new()
    {
        Child = child, Padding = new Thickness(padding), CornerRadius = new CornerRadius(11),
        Background = Brush(color), BorderBrush = Brush("#303D51"), BorderThickness = new Thickness(1)
    };

    private static ContextMenu Menu((string Label, Action Invoke)[] items)
    {
        var menu = new ContextMenu();
        foreach (var (label, action) in items)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        return menu;
    }

    private static Button MenuButton(string label, params (string Label, Action Invoke)[] items)
    {
        var button = new Button { Content = label + "  ⌄", ContextMenu = Menu(items) };
        button.Click += (_, _) =>
        {
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.Placement = PlacementMode.Bottom;
            button.ContextMenu.IsOpen = true;
        };
        return button;
    }

    private (string, Action)[] EditOptions() =>
    [
        (Resource("EditorCopy"), () => clipboard = CurrentButton()),
        (Resource("EditorPaste"), Paste), (Resource("EditorDuplicate"), Duplicate), (Resource("EditorDelete"), Delete)
    ];

    private sealed record ActionEntry(string Kind, string Icon, string Label, string Initial = "");

    private static readonly (string Key, ActionEntry[] Items)[] Catalog =
    [
        ("Open", [new("app", "▣", "OpenApp"), new("file", "▤", "OpenFile"), new("folder", "▱", "OpenFolder"),
            new("web", "↗", "OpenWebsite")]),
        ("Controls", [new("key", "⌨", "Shortcut"), new("media", "▶", "Playback", "play"), new("volume", "◖", "Volume", "mute")]),
        ("Navigation", [new("page", "↳", "NavigatePage", "back"), new("profile", "▦", "SwitchProfile"), new("delay", "◷", "Delay", "250")]),
        ("Obs", [new("obs_scene", "▦", "ObsScene"), new("obs_record_start", "●", "ObsRecordStart"),
            new("obs_record_stop", "■", "ObsRecordStop"), new("obs_stream_start", "◉", "ObsStreamStart"),
            new("obs_stream_stop", "■", "ObsStreamStop"), new("obs_mic", "◖", "ObsMic"), new("obs_audio", "◖", "ObsAudio"),
            new("obs_source", "▣", "ObsSource")]),
        ("Mixer", [new("mix_up", "+", "MixUp"), new("mix_down", "−", "MixDown"), new("mix_mute", "◖", "MixMute")]),
        ("Monitor", [new("monitor", "◷", "Monitor", "cpu")]),
        ("Star", [new("sc_metric", "◎", "StarMetric", "fuel"), new("sc_action", "↗", "StarAction")])
    ];

    private static string ActionLabel(ActionEntry entry) => Resource("EditorAction" + entry.Label);

    private UIElement ActionLibrary()
    {
        var panel = new DockPanel();
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        header.Children.Add(Text(Resource("EditorActionLibrary"), 17));
        var search = new TextBox { ToolTip = Resource("EditorSearchActions") };
        System.Windows.Automation.AutomationProperties.SetName(search, Resource("EditorSearchActions"));
        var searchBox = new Grid();
        searchBox.Children.Add(search);
        var placeholder = new TextBlock { Text = Resource("EditorSearchActions"), Margin = new Thickness(10, 7, 0, 0),
            Foreground = Brush("#A4B3CA"), IsHitTestVisible = false };
        searchBox.Children.Add(placeholder);
        header.Children.Add(searchBox);
        var categories = new StackPanel();
        panel.Children.Add(new ScrollViewer { Content = categories, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        void Filter()
        {
            var term = search.Text.Trim();
            placeholder.Visibility = term.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            categories.Children.Clear();
            foreach (var category in Catalog)
            {
                var matching = category.Items.Where(entry => ActionLabel(entry).Contains(term, StringComparison.CurrentCultureIgnoreCase)).ToArray();
                if (matching.Length == 0) continue;
                var group = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
                var expander = new Expander { Header = Resource("EditorCategory" + category.Key), Content = group,
                    IsExpanded = true, Foreground = Foreground, Margin = new Thickness(0, 1, 0, 7) };
                foreach (var entry in matching)
                {
                    var item = Button(entry.Icon + "    " + ActionLabel(entry), () => PlaceAction(selectedSlot, entry));
                    item.HorizontalContentAlignment = HorizontalAlignment.Left;
                    item.Margin = new Thickness(0, 0, 0, 4);
                    item.ToolTip = Resource("EditorDragAction");
                    Point origin = default;
                    item.PreviewMouseLeftButtonDown += (_, e) => origin = e.GetPosition(item);
                    item.PreviewMouseMove += (_, e) =>
                    {
                        if (item.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed &&
                            (e.GetPosition(item) - origin).Length > SystemParameters.MinimumHorizontalDragDistance)
                        {
                            DragDrop.DoDragDrop(item, new DataObject(ActionDragFormat, entry.Kind), DragDropEffects.Copy);
                            item.ReleaseMouseCapture();
                        }
                    };
                    group.Children.Add(item);
                }
                categories.Children.Add(expander);
            }
            if (categories.Children.Count == 0) categories.Children.Add(Text(Resource("EditorNoActionsFound"), 12));
        }
        search.TextChanged += (_, _) => Filter();
        Filter();
        return Card(panel, 10);
    }

    private void PlaceAction(int slot, ActionEntry entry)
    {
        selectedSlot = slot;
        inspectorTab = 0;
        var current = CurrentButton() ?? new DeckButton(Guid.NewGuid(), slot, ActionLabel(entry), new(), null, [], []);
        var steps = longGesture ? current.Hold : current.Tap;
        var action = new BoardAction(entry.Kind, entry.Initial);
        var changed = longGesture ? current with { Hold = [.. steps, action with { Approved = false }] }
            : current with { Tap = [.. steps, action with { Approved = false }] };
        if (UpdateButtons(items => [.. items.Where(b => b.Slot != slot), changed]))
        { DrawTiles(); DrawProperties(); }
    }

    private void DrawTiles()
    {
        if (tiles is null) return;
        var (profile, page) = Selection();
        tiles.Children.Clear();
        indicators.Clear();
        for (int i = 0; i < profile.Rows * profile.Columns; i++)
        {
            int slot = i;
            var button = page.Buttons.FirstOrDefault(x => x.Slot == slot);
            var art = button?.Appearance(secondary && slot == selectedSlot);
            var field = new Grid { ClipToBounds = true };
            field.SizeChanged += (_, e) => field.Clip = new RectangleGeometry(new Rect(e.NewSize), 8, 8);
            if (art?.Asset is string asset && board.Assets.Find(asset) is string path)
            {
                var preview = MediaPreview(path, art, slot == selectedSlot);
                if (preview is not null) field.Children.Add(preview);
            }
            field.Children.Add(new TextBlock { Text = button?.Label ?? "+", TextAlignment = TextAlignment.Center,
                Margin = new Thickness(4), Foreground = Brush(art?.TextColor ?? "#8798B4"), FontSize = art?.Size ?? 21,
                VerticalAlignment = art?.TextPosition switch { "top" => VerticalAlignment.Top,
                    "bottom" => VerticalAlignment.Bottom, _ => VerticalAlignment.Center },
                FontFamily = new FontFamily(art?.Font switch { "serif" => "Georgia", "monospace" => "Consolas", _ => "Segoe UI" }) });
            if (button is not null && button.Tap.Concat(button.Hold).Any(a => IntegrationSpec.Supports(a.Kind)))
            {
                var indicator = new TextBlock { Text = "—", FontSize = 11, Margin = new Thickness(4),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                    IsHitTestVisible = false };
                field.Children.Add(indicator);
                indicators[button] = indicator;
            }
            void SelectKey()
            {
                selectedSlot = slot;
                DrawProperties();
                Highlight();
            }
            var tile = new EditorKey(SelectKey)
            {
                Child = field, CornerRadius = new CornerRadius(10), Margin = new Thickness(profile.Gap / 2.0),
                BorderThickness = new Thickness(1.5), BorderBrush = Brush(slot == selectedSlot ? "#50DDF0" : "#35435B"),
                Background = art is null ? Brush("#1B2434") :
                    new LinearGradientBrush(((SolidColorBrush)Brush(art.Color)).Color, ((SolidColorBrush)Brush(art.Accent)).Color, 35),
                AllowDrop = true, Focusable = true
            };
            System.Windows.Automation.AutomationProperties.SetName(tile, button?.Label ?? $"{Resource("EditorEmptyKey")} {slot + 1}");
            tile.ContextMenu = Menu(EditOptions());
            tile.ContextMenuOpening += (_, _) => { selectedSlot = slot; DrawProperties(); Highlight(); };
            tile.MouseLeftButtonDown += (_, e) =>
            {
                tile.Focus();
                dragOrigin = e.GetPosition(this);
                selectedSlot = slot;
                if (e.ClickCount == 2 && button is null) NewButton();
                else { DrawProperties(); Highlight(); }
            };
            tile.KeyDown += (_, e) =>
            {
                if (e.Key is Key.Enter or Key.Space)
                {
                    selectedSlot = slot;
                    if (button is null) NewButton();
                    else { DrawProperties(); Highlight(); }
                    e.Handled = true;
                }
                int next = e.Key switch
                {
                    Key.Left when slot % profile.Columns > 0 => slot - 1,
                    Key.Right when slot % profile.Columns < profile.Columns - 1 => slot + 1,
                    Key.Up => slot - profile.Columns,
                    Key.Down => slot + profile.Columns,
                    _ => -1
                };
                if (next >= 0 && next < tiles.Children.Count)
                {
                    selectedSlot = next;
                    ((UIElement)tiles.Children[next]).Focus();
                    DrawProperties();
                    Highlight();
                    e.Handled = true;
                }
            };
            tile.MouseMove += (_, e) =>
            {
                if (button is not null && e.LeftButton == MouseButtonState.Pressed &&
                    (e.GetPosition(this) - dragOrigin).Length > SystemParameters.MinimumHorizontalDragDistance)
                    DragDrop.DoDragDrop(tile, new DataObject(DragFormat, slot), DragDropEffects.Move);
            };
            tile.DragOver += (_, e) =>
            {
                e.Effects = e.Data.GetDataPresent(ActionDragFormat) ? DragDropEffects.Copy :
                    e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
                e.Handled = true;
            };
            tile.Drop += (_, e) =>
            {
                if (e.Data.GetData(ActionDragFormat) is string kind &&
                    Catalog.SelectMany(x => x.Items).FirstOrDefault(x => x.Kind == kind) is { } entry)
                {
                    PlaceAction(slot, entry);
                    e.Handled = true;
                    return;
                }
                if (e.Data.GetData(DragFormat) is not int from || from == slot) return;
                if (UpdateButtons(items => items.Select(b => b.Slot == from ? b with { Slot = slot } :
                    b.Slot == slot ? b with { Slot = from } : b).ToArray()))
                { selectedSlot = slot; DrawTiles(); DrawProperties(); }
            };
            tiles.Children.Add(tile);
        }
        tiles.Dispatcher.BeginInvoke(new Action(UpdateMediaVisibility), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private sealed class EditorKey(Action select) : Border
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new EditorKeyPeer(this, select);
    }

    private sealed class EditorKeyPeer(EditorKey key, Action select) : FrameworkElementAutomationPeer(key), IInvokeProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Invoke ? this : base.GetPattern(patternInterface);
        public void Invoke() => key.Dispatcher.BeginInvoke(select);
    }

    private void UpdateMediaVisibility()
    {
        if (tileViewport is null || tiles is not { IsLoaded: true } || !tileViewport.IsAncestorOf(tiles)) return;
        var crop = new Rect(new Point(), tileViewport.RenderSize);
        if (crop.Width <= 0 || crop.Height <= 0) return;
        for (int i = 0; i < tiles.Children.Count; i++)
        {
            var tile = (Border)tiles.Children[i];
            var visible = tile.TransformToAncestor(tileViewport).TransformBounds(new Rect(tile.RenderSize)).IntersectsWith(crop);
            if (tile.Child is not Grid field) continue;
            foreach (var video in field.Children.OfType<MediaElement>())
            {
                if (visible && i == selectedSlot) video.Play();
                else video.Pause();
            }
            foreach (var gif in field.Children.OfType<GifPreview>()) gif.Animate(visible && i == selectedSlot);
        }
    }

    private static FrameworkElement? MediaPreview(string path, ButtonArt art, bool selected)
    {
        var stretch = art.Fit == "crop" ? Stretch.UniformToFill : Stretch.Uniform;
        var extension = Path.GetExtension(path);
        FrameworkElement preview;
        if (extension is ".mp4" or ".webm" && selected)
        {
            var video = new MediaElement
            {
                Source = new Uri(path), Stretch = stretch, IsMuted = true,
                LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close
            };
            video.Loaded += (_, _) => video.Play();
            video.MediaEnded += (_, _) => { video.Position = TimeSpan.Zero; video.Play(); };
            video.MediaFailed += (_, _) =>
            {
                video.Visibility = Visibility.Collapsed;
                if (video.Parent is Grid field && field.Parent is Border tile)
                    tile.ToolTip = Resource("EditorVideoCodecUnavailable");
            };
            preview = video;
        }
        else if (extension is ".png" or ".jpg" or ".webp" or ".gif" or ".svg")
        {
            try
            {
                if (extension == ".svg")
                {
                    preview = new Image { Source = SvgPreview.Render(path), Stretch = stretch };
                }
                else if (extension == ".gif" && selected)
                {
                    preview = new GifPreview(path) { Stretch = stretch };
                }
                else
                {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 256;
                image.UriSource = new Uri(path);
                image.EndInit();
                preview = new Image { Source = image, Stretch = stretch };
                }
            }
            catch (Exception error) when (error is IOException or NotSupportedException or FileFormatException or
                InvalidOperationException or ArgumentException or FormatException or System.Xml.XmlException)
            {
                return null;
            }
        }
        else return null;
        preview.IsHitTestVisible = false;
        preview.RenderTransformOrigin = new Point(.5, .5);
        preview.RenderTransform = new MatrixTransform(art.Scale / 100.0, 0, 0, art.Scale / 100.0, art.X / 4.0, art.Y / 4.0);
        return preview;
    }

    private void Highlight()
    {
        if (tiles is null) return;
        var (_, page) = Selection();
        for (int i = 0; i < tiles.Children.Count; i++)
        {
            var tile = (Border)tiles.Children[i];
            tile.BorderBrush = Brush(i == selectedSlot ? "#22D3EE" : "#334155");
            if (tile.Child is not Grid field) continue;
            if (i != selectedSlot)
            {
                foreach (var gif in field.Children.OfType<GifPreview>()) gif.Animate(false);
            }
            if (field.Children.OfType<MediaElement>().FirstOrDefault() is { } playing)
            {
                if (i == selectedSlot) continue;
                playing.Close();
                field.Children.Remove(playing);
            }
            if (i != selectedSlot) continue;
            var button = page.Buttons.FirstOrDefault(b => b.Slot == i);
            var art = button?.Appearance(secondary);
            if (art?.Asset is { } asset && board.Assets.Find(asset) is { } path &&
                Path.GetExtension(path) is ".mp4" or ".webm" or ".gif" && MediaPreview(path, art, true) is { } preview)
            {
                if (field.Children.OfType<Image>().FirstOrDefault() is { } image) field.Children.Remove(image);
                field.Children.Insert(0, preview);
            }
        }
        tiles.Dispatcher.BeginInvoke(new Action(UpdateMediaVisibility), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private DeckButton? CurrentButton() => Selection().Page.Buttons.FirstOrDefault(b => b.Slot == selectedSlot);

    private bool EditButton(Func<DeckButton, DeckButton> change)
    {
        var current = CurrentButton();
        if (current is null) return false;
        return UpdateButtons(items => items.Select(b => b.Id == current.Id ? change(b) : b).ToArray());
    }

    private bool EditArt(Func<ButtonArt, ButtonArt> change) => EditButton(b => secondary ?
        b with { ActiveArt = change(b.ActiveArt ?? b.Art) } : b with { Art = change(b.Art) });

    private void DrawProperties()
    {
        if (properties is null) return;
        var p = properties;
        p.Children.Clear();
        p.Children.Add(Text(Resource("EditorButtonProperties"), 19));
        var b = CurrentButton();
        if (b is null) { p.Children.Add(Text(Resource("EditorEmptyKeyHint"))); return; }
        AddField(p, Resource("EditorLabel"), b.Label, text => { if (EditButton(item => item with { Label = text })) DrawTiles(); });
        var tabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 5) };
        p.Children.Add(tabs);
        foreach (var (key, index) in new[] { ("ActionConfig", 0), ("AppearanceConfig", 1), ("MediaConfig", 2) })
        {
            var tab = Button(Resource("Editor" + key), () => { inspectorTab = index; DrawProperties(); });
            tab.Padding = new Thickness(8, 6, 8, 6);
            if (inspectorTab == index) tab.BorderBrush = (Brush)FindResource("AccentBrush");
            tabs.Children.Add(tab);
        }
        if (inspectorTab == 0) { DrawActions(p, b); return; }
        AddChoice(p, Resource("EditorAppearance"), [Resource("EditorNormal"), Resource("EditorActive")], secondary ? 1 : 0,
            value => { secondary = value == 1; DrawProperties(); DrawTiles(); });
        var art = secondary ? b.ActiveArt ?? b.Art : b.Art;
        if (inspectorTab == 1)
        {
        AddColor(p, Resource("EditorBackgroundColor"), art.Color,
            val => { if (EditArt(a => a with { Color = val })) DrawTiles(); });
        AddColor(p, Resource("EditorGradientEnd"), art.Accent,
            val => { if (EditArt(a => a with { Accent = val })) DrawTiles(); });
        AddColor(p, Resource("EditorTextColor"), art.TextColor,
            val => { if (EditArt(a => a with { TextColor = val })) DrawTiles(); });
        AddChoice(p, Resource("EditorTypeface"), ["sans-serif", "serif", "monospace"],
            Array.IndexOf(new[] { "sans-serif", "serif", "monospace" }, art.Font),
            i => { if (EditArt(a => a with { Font = new[] { "sans-serif", "serif", "monospace" }[i] })) DrawTiles(); });
        AddNumber(p, Resource("EditorSize"), art.Size, n => a => a with { Size = n });
        AddChoice(p, Resource("EditorTextPosition"), [Resource("EditorTop"), Resource("EditorCenter"), Resource("EditorBottom")],
            Array.IndexOf(new[] { "top", "center", "bottom" }, art.TextPosition),
            i => { if (EditArt(a => a with { TextPosition = new[] { "top", "center", "bottom" }[i] })) DrawTiles(); });
        return;
        }
        AddChoice(p, Resource("EditorImageLayout"), [Resource("EditorFit"), Resource("EditorCrop")], art.Fit == "crop" ? 1 : 0,
            i => { if (EditArt(a => a with { Fit = i == 1 ? "crop" : "fit" })) DrawTiles(); });
        AddNumber(p, Resource("EditorScale"), art.Scale, n => a => a with { Scale = n });
        AddNumber(p, "X", art.X, n => a => a with { X = n });
        AddNumber(p, "Y", art.Y, n => a => a with { Y = n });
        var media = new WrapPanel();
        media.Children.Add(Button(Resource("EditorChooseAsset"), ImportAsset));
        if (art.Asset is not null)
            media.Children.Add(Button(Resource(b.AutoIcon is null ? "EditorRemoveAsset" : "EditorRestoreIcon"),
                () => { EditArt(a => a with { Asset = null }); DrawTiles(); DrawProperties(); }));
        p.Children.Add(media);
        if (b.Appearance(secondary).Asset is { } display)
            p.Children.Add(Text(display[(display.LastIndexOf('.') + 1)..].ToUpperInvariant(), 12));
    }

    private void AddColor(Panel panel, string label, string value, Action<string> change)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var swatch = new Border { Width = 19, Height = 19, CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1), BorderBrush = Brush("#526580"), Background = Brush(value),
            Margin = new Thickness(0, 0, 8, 0) };
        row.Children.Add(swatch);
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(text);
        string current = value;
        var button = Button(label, () =>
        {
            var picker = new ColorPicker(current, Resource);
            if (!Dialog(label, "", picker, Resource("EditorApplyColor"), picker.Accept)) return;
            current = picker.Value;
            swatch.Background = Brush(current);
            change(current);
        });
        button.Content = row;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        System.Windows.Automation.AutomationProperties.SetName(button, label);
        panel.Children.Add(button);
    }

    private void DrawActions(Panel p, DeckButton b)
    {
        var (profile, page) = Selection();
        bool editingLongGesture = longGesture;
        bool SameEditor() => selectedProfile == profile.Id && selectedPage == page.Id &&
            CurrentButton()?.Id == b.Id && editingLongGesture == longGesture;
        AddChoice(p, Resource("EditorGesture"), [Resource("EditorShortPress"), Resource("EditorLongPress")],
            longGesture ? 1 : 0, i => { longGesture = i == 1; DrawProperties(); });
        var steps = longGesture ? b.Hold : b.Tap;
        if (steps.Length == 0) p.Children.Add(Text(Resource("EditorDragAction"), 12));
        for (int i = 0; i < steps.Length; i++)
        {
            int index = i;
            var step = steps[i];
            var entry = Catalog.SelectMany(x => x.Items).First(x => x.Kind == step.Kind);
            var body = new StackPanel();
            var title = new DockPanel();
            var menu = MenuButton("⋯",
                (Resource("EditorMoveUp"), () => ChangeStep(index, list => MoveStep(list, index, -1))),
                (Resource("EditorMoveDown"), () => ChangeStep(index, list => MoveStep(list, index, 1))),
                (Resource("EditorDelete"), () => ChangeStep(index, list => list.RemoveAt(index))));
            DockPanel.SetDock(menu, Dock.Right);
            title.Children.Add(menu);
            title.Children.Add(Text($"{i + 1}   {entry.Icon}  {ActionLabel(entry)}", 13));
            body.Children.Add(title);
            var approved = new CheckBox { Content = Resource("EditorAuthorizeAction"), IsChecked = b.Allows(step),
                IsEnabled = step.Target.Length != 0 || FixedObs(step.Kind), Margin = new Thickness(0, 4, 0, 0) };
            approved.Click += (_, _) => ChangeStep(index,
                list => list[index] = list[index] with { Approved = approved.IsChecked == true }, redraw: false);
            void ChangeValue(string value)
            {
                if (SameEditor()) SetTarget(index, value, step.Kind, approved);
            }
            var options = ActionOptions(step);
            if (options.Length > 0)
                AddChoice(body, Resource("EditorActionValue"), options.Select(o => o.Label).ToArray(),
                    Array.FindIndex(options, o => o.Value == step.Target), n => ChangeValue(options[n].Value));
            else if (step.Kind == "key") AddRecorder(body, step.Target, ChangeValue);
            else if (!FixedObs(step.Kind) && step.Kind != "sc_action" && !IntegrationSpec.IsMixer(step.Kind))
                AddField(body, Resource(step.Kind switch { "delay" => "EditorMilliseconds", "obs_source" => "EditorObsSceneSource",
                    _ => "EditorActionValue" }), step.Target, ChangeValue);
            if (IntegrationSpec.IsMixer(step.Kind) || step.Kind == "sc_action")
            {
                if (options.Length == 0 && step.Target.Length != 0) body.Children.Add(Text(step.Target, 12));
                body.Children.Add(Button(Resource(step.Kind == "sc_action" ? "EditorDetectStarActions" : "EditorDetectMixer"),
                    async () =>
                    {
                        try
                        {
                            if (step.Kind == "sc_action") starChoices = await integrations.StarActions(editorClosed.Token);
                            else mixerChoices = await Task.Run(AudioMixer.Read, editorClosed.Token);
                            if (SameEditor()) DrawProperties();
                        }
                        catch (Exception error) when (LocalFailure(error) || error is OperationCanceledException)
                        { Notice.Text = Resource("EditorIntegrationUnavailable"); }
                    }));
            }
            if (step.Kind is "app" or "file" or "folder")
            {
                body.Children.Add(Button(Resource("EditorBrowse"), () =>
                {
                    string? path;
                    if (step.Kind == "folder")
                    {
                        var picker = new OpenFolderDialog();
                        path = picker.ShowDialog(this) == true ? picker.FolderName : null;
                    }
                    else
                    {
                        var picker = new OpenFileDialog
                        {
                            Filter = step.Kind == "app" ? Resource("EditorApplicationFilter") : "*.*|*.*",
                            DereferenceLinks = step.Kind != "app"
                        };
                        path = picker.ShowDialog(this) == true ? picker.FileName : null;
                    }
                    if (path is not null && SameEditor()) SetTarget(index, path, step.Kind, approved, redraw: true);
                }));
            }
            if (!IntegrationSpec.IsDisplay(step.Kind)) body.Children.Add(approved);
            var card = Card(body, 8, "#192231");
            card.Margin = new Thickness(0, 0, 0, 6);
            p.Children.Add(card);
        }
    }

    private void SetTarget(int index, string raw, string kind, CheckBox approval, bool redraw = false)
    {
        var selection = Selection();
        if (CurrentButton() is not { } button) return;
        var steps = longGesture ? button.Hold : button.Tap;
        if (index >= steps.Length || steps[index].Kind != kind) return;
        string value = raw.Trim();
        string? icon = null;
        Uri? website = null;
        bool omittedArguments = false;
        try
        {
            if (value.Length != 0 && kind == "app")
            {
                var application = actionIcons.ReadApplication(value);
                value = application.Executable;
                icon = application.Icon;
                omittedArguments = application.ArgumentsOmitted;
            }
            if (value.Length != 0 && kind == "web")
            {
                if (!WebTarget.TryParse(value, out website)) throw new InvalidDataException();
                value = website!.AbsoluteUri;
            }
        }
        catch (Exception error) when (LocalFailure(error) || error is System.Runtime.InteropServices.COMException or
            Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            Notice.Text = Resource(kind == "web" ? "EditorInvalidWebsite" : "EditorInvalidApplication");
            return;
        }
        bool changed = steps[index].Target != value;
        if (!changed && icon is null) return;
        var next = (BoardAction[])steps.Clone();
        if (changed) next[index] = next[index] with { Target = value, Approved = false };
        bool webOrApp = kind is "app" or "web";
        if (!EditButton(current =>
        {
            var edited = longGesture ? current with { Hold = next } : current with { Tap = next };
            return webOrApp ? edited with { AutoIcon = icon } : edited;
        })) return;
        approval.IsEnabled = value.Length != 0;
        approval.IsChecked = !changed && button.Allows(steps[index]);
        DrawTiles();
        if (redraw) DrawProperties();
        if (omittedArguments) Notice.Text = Resource("EditorShortcutArgumentsOmitted");
        if (webOrApp)
            RefreshWebsiteIcon((selection.Profile.Id, selection.Page.Id, button.Id), website);
    }

    private async void RefreshWebsiteIcon((Guid Profile, Guid Page, Guid Button) key, Uri? website)
    {
        if (iconRequests.Remove(key, out var previous)) previous.Cancel();
        if (website is null) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(editorClosed.Token);
        iconRequests[key] = request;
        try
        {
            var icon = await actionIcons.ReadWebsite(website, request.Token);
            if (request.IsCancellationRequested) return;
            var latest = board.Store.Snapshot().Document.Profiles.FirstOrDefault(p => p.Id == key.Profile)?
                .Pages.FirstOrDefault(p => p.Id == key.Page)?.Buttons.FirstOrDefault(b => b.Id == key.Button);
            if (latest is null || !latest.Tap.Concat(latest.Hold).Any(a => a.Kind == "web" && a.Target == website.AbsoluteUri)) return;
            if (Save(doc => doc with { Profiles = doc.Profiles.Select(p => p.Id != key.Profile ? p : p with
                { Pages = p.Pages.Select(q => q.Id != key.Page ? q : q with
                    { Buttons = q.Buttons.Select(b => b.Id != key.Button ? b : b with { AutoIcon = icon }).ToArray() }).ToArray() }).ToArray() })
                && selectedProfile == key.Profile && selectedPage == key.Page && tiles is { IsLoaded: true })
            {
                DrawTiles();
                if (inspectorTab == 2 && CurrentButton()?.Id == key.Button) DrawProperties();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (LocalFailure(error) || error is NotSupportedException)
        { Notice.Text = Resource("EditorIconUnavailable"); }
        finally
        {
            if (iconRequests.GetValueOrDefault(key) == request) iconRequests.Remove(key);
        }
    }

    internal void AddRecorder(Panel panel, string initial, Action<string> change)
    {
        var keys = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var capture = new TextBox { IsReadOnly = true, Visibility = Visibility.Collapsed, Text = Resource("EditorPressShortcut") };
        var controls = new WrapPanel();
        ChordCapture? recording = null;
        void Show(IEnumerable<KeyboardKey> chord)
        {
            keys.Children.Clear();
            foreach (var key in chord)
            {
                var badge = Card(Text(KeyChord.Display(key, Resource), 13), 5, "#101622");
                badge.Margin = new Thickness(0, 0, 4, 4);
                keys.Children.Add(badge);
            }
        }
        void ShowSaved() => Show(KeyChord.TryParse(initial, out var chord) ?
            chord.Where(step => !step.Up).Select(step => step.Key) : []);
        void Stop()
        {
            if (recording is null) return;
            recording = null;
            ComponentDispatcher.ThreadFilterMessage -= ReceiveKey;
            KeyChord.EndRecording();
            capture.Visibility = Visibility.Collapsed;
            ShowSaved();
        }
        void ReceiveKey(ref MSG message, ref bool handled)
        {
            const int keyDown = 0x100, keyUp = 0x101, systemDown = 0x104, systemUp = 0x105;
            if (recording is null || !capture.IsKeyboardFocused ||
                PresentationSource.FromVisual(capture) is not HwndSource source || message.hwnd != source.Handle ||
                message.message is not (keyDown or keyUp or systemDown or systemUp)) return;
            // Handle native window messages before WPF turns them into System/DeadChar/IME events.
            handled = true;
            int previous = recording.Transitions.Count;
            bool done = recording.Record(KeyboardKey.FromMessage(message.wParam.ToInt32(), message.lParam),
                message.message is keyUp or systemUp);
            if (recording.Transitions.Count > KeyChord.MaxTransitions)
            {
                Stop();
                Notice.Text = Resource("EditorShortcutTooLong");
                return;
            }
            if (!done)
            {
                if (recording.Transitions.Count != previous && !recording.Transitions[^1].Up)
                    Show(recording.Transitions.Where(step => !step.Up).Select(step => step.Key));
                return;
            }
            string value = KeyChord.Encode(recording.Transitions);
            if (!KeyChord.TryParse(value, out _))
            {
                Stop();
                Notice.Text = Resource("EditorShortcutTooLong");
                return;
            }
            initial = value;
            Stop();
            change(value);
        }
        capture.LostKeyboardFocus += (_, _) => Stop();
        capture.Unloaded += (_, _) => Stop();
        controls.Children.Add(Button(Resource("EditorRecordShortcut"), () =>
        {
            if (!KeyChord.BeginRecording()) return;
            recording = new();
            ComponentDispatcher.ThreadFilterMessage += ReceiveKey;
            capture.Visibility = Visibility.Visible;
            if (!capture.Focus()) Stop();
        }));
        controls.Children.Add(Button(Resource("EditorClearShortcut"), () =>
        {
            initial = "";
            Stop();
            change("");
            ShowSaved();
        }));
        ShowSaved();
        panel.Children.Add(keys);
        panel.Children.Add(controls);
        panel.Children.Add(capture);
    }

    private static void MoveStep(List<BoardAction> list, int index, int by)
    {
        if (index + by < 0 || index + by >= list.Count) return;
        (list[index], list[index + by]) = (list[index + by], list[index]);
    }

    private void ChangeStep(int index, Action<List<BoardAction>> change, bool redraw = true)
    {
        if (EditButton(button =>
        {
            var steps = (longGesture ? button.Hold : button.Tap).ToList();
            if (index >= steps.Count) return button;
            change(steps);
            var updated = longGesture ? button with { Hold = [.. steps] } : button with { Tap = [.. steps] };
            return updated.Tap.Concat(updated.Hold).Any(a => a.Kind is "app" or "web") ? updated : updated with { AutoIcon = null };
        }))
        {
            if (redraw) DrawProperties();
        }
    }

    private (string Value, string Label)[] ActionOptions(BoardAction step) => step.Kind switch
    {
        "page" => [("back", Resource("EditorGoBack")), .. Selection().Profile.Pages.Select(page => (page.Id.ToString(), page.Name))],
        "profile" => board.Store.Snapshot().Document.Profiles.Select(p => (p.Id.ToString(), p.Name)).ToArray(),
        "media" => [("play", Resource("EditorPlayPause")), ("stop", Resource("EditorStop")),
            ("next", Resource("EditorNext")), ("previous", Resource("EditorPrevious"))],
        "volume" => [("mute", Resource("EditorMute")), ("up", Resource("EditorVolumeUp")), ("down", Resource("EditorVolumeDown"))],
        "mix_up" or "mix_down" or "mix_mute" => mixerChoices.Select(s => (s.Path, s.Name)).ToArray(),
        "monitor" => MetricOptions(["cpu", "gpu", "ram", "temp", "fps"]),
        "sc_metric" => MetricOptions(["fuel", "quantum", "shields", "speed", "health", "lights", "fps"]),
        "sc_action" => starChoices.Select(s => (s.Name, s.Name + " · " + s.Category)).ToArray(),
        _ => []
    };

    private static bool FixedObs(string kind) => kind is "obs_record_start" or "obs_record_stop" or "obs_stream_start" or "obs_stream_stop";

    private static (string Value, string Label)[] MetricOptions(string[] values) =>
        values.Select(v => (v, Resource("EditorMetric" + v))).ToArray();

    private void AddNumber(Panel container, string label, int value, Func<int, Func<ButtonArt, ButtonArt>> change) =>
        AddField(container, label, value.ToString(), text =>
        { if (int.TryParse(text, out int n) && EditArt(change(n))) DrawTiles(); });

    private static void AddField(Panel container, string label, string value, Action<string> change, double width = double.NaN)
    {
        var group = new StackPanel { Width = width, Margin = new Thickness(0, 0, 9, 0) };
        group.Children.Add(Text(label, 12));
        var input = new TextBox { Text = value, MinWidth = 55 };
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        string previous = value;
        void Apply()
        {
            if (previous == input.Text) return;
            previous = input.Text;
            change(input.Text);
        }
        input.LostKeyboardFocus += (_, _) => Apply();
        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Apply(); e.Handled = true; } };
        group.Children.Add(input);
        container.Children.Add(group);
    }

    private static void AddChoice(Panel container, string label, string[] items, int current, Action<int> change)
    {
        var group = new StackPanel { Margin = new Thickness(0, 0, 9, 0) };
        group.Children.Add(Text(label, 12));
        var combo = new ComboBox { MinWidth = 125, ItemsSource = items, SelectedIndex = current };
        System.Windows.Automation.AutomationProperties.SetName(combo, label);
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) change(combo.SelectedIndex); };
        group.Children.Add(combo);
        container.Children.Add(group);
    }

    private void NewButton()
    {
        if (CurrentButton() is not null) return;
        if (UpdateButtons(items => [.. items, new DeckButton(Guid.NewGuid(), selectedSlot,
            Resource("EditorNewButton"), new(), null, [], [])]))
        { DrawTiles(); DrawProperties(); }
    }

    private void Paste()
    {
        if (clipboard is null) return;
        var copy = clipboard.WithoutApprovals() with { Id = Guid.NewGuid(), Slot = selectedSlot };
        if (UpdateButtons(items => [.. items.Where(b => b.Slot != selectedSlot), copy]))
        { DrawTiles(); DrawProperties(); }
    }

    private void Duplicate()
    {
        if (CurrentButton() is not { } button) return;
        var (profile, page) = Selection();
        var used = page.Buttons.Select(b => b.Slot).ToHashSet();
        int slot = Enumerable.Range(0, profile.Rows * profile.Columns).FirstOrDefault(i => !used.Contains(i), -1);
        if (slot < 0) return;
        clipboard = button;
        selectedSlot = slot;
        Paste();
    }

    private void Delete()
    {
        if (UpdateButtons(items => items.Where(b => b.Slot != selectedSlot).ToArray())) { DrawTiles(); DrawProperties(); }
    }

    private void AddPage(bool folder)
    {
        var (_, page) = Selection();
        var id = Guid.NewGuid();
        var name = folder ? Resource("EditorNewFolder") : Resource("EditorNewPage");
        if (UpdateProfile(p => p with { Pages = [.. p.Pages, new DeckPage(id, name, folder ? page.Id : null, [])] }))
        { selectedPage = id; Editor(); }
    }

    private void ImportAsset()
    {
        var dialog = new OpenFileDialog { Filter = "PNG, JPG, WebP, SVG, GIF, MP4, WebM|*.png;*.jpg;*.jpeg;*.webp;*.svg;*.gif;*.mp4;*.webm" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var id = board.Assets.ImportFile(dialog.FileName);
            if (EditArt(a => a with { Asset = id })) { DrawTiles(); DrawProperties(); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { Notice.Text = Resource("EditorTheAssetIsInvalidOrTooLarge"); }
    }

    private void Profiles()
    {
        HighlightNavigation(Resource("EditorProfiles"));
        var panel = Screen(Resource("EditorProfilesAndPages"));
        var (profile, page) = Selection();
        var all = board.Store.Snapshot().Document.Profiles;
        AddChoice(panel, Resource("EditorProfile"), all.Select(x => x.Name).ToArray(), Array.IndexOf(all, profile), i =>
        { selectedProfile = all[i].Id; selectedPage = Guid.Empty; Profiles(); });
        AddField(panel, Resource("EditorProfileName"), profile.Name, name => UpdateProfile(p => p with { Name = name }));
        AddField(panel, Resource("EditorForegroundProcessForAutomaticSwitching"),
            profile.ForegroundApp, name => UpdateProfile(p => p with { ForegroundApp = Path.GetFileNameWithoutExtension(name) }));
        AddChoice(panel, Resource("EditorPageOrFolder"), profile.Pages.Select(x => x.Parent is null ? x.Name : "↳ " + x.Name).ToArray(),
            Array.IndexOf(profile.Pages, page), i => { selectedPage = profile.Pages[i].Id; Profiles(); });
        AddField(panel, Resource("EditorPageName"), page.Name, name => UpdateProfile(p => p with
        { Pages = p.Pages.Select(x => x.Id == page.Id ? x with { Name = name } : x).ToArray() }));
        panel.Children.Add(Button(Resource("EditorNewProfile"), () =>
        {
            var created = BoardStore.NewProfile(Resource("EditorNewProfile2"), Resource("EditorHome"));
            if (Save(doc => doc with { Profiles = [.. doc.Profiles, created] }))
            { selectedProfile = created.Id; selectedPage = Guid.Empty; Profiles(); }
        }));
        panel.Children.Add(Button(Resource("EditorDuplicateProfile"), () =>
        {
            var copy = BoardAssets.WithoutApprovals(profile) with { Id = Guid.NewGuid(), ForegroundApp = "",
                Name = Resource("EditorCopy2") + profile.Name[..Math.Min(profile.Name.Length, 48)] };
            if (Save(doc => doc with { Profiles = [.. doc.Profiles, copy] }))
            { selectedProfile = copy.Id; selectedPage = Guid.Empty; Profiles(); }
        }));
        panel.Children.Add(Button(Resource("EditorImportProfile"), ImportProfile));
        panel.Children.Add(Button(Resource("EditorExportProfile"), ExportProfile));
        panel.Children.Add(Button(Resource("EditorEditLayout"), Editor));
    }

    private void ImportProfile()
    {
        var picker = new OpenFileDialog { Filter = Resource("EditorProfileFilter") };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            var imported = board.Assets.Import(picker.FileName);
            if (Save(doc => doc with { Profiles = [.. doc.Profiles, imported] }))
            { selectedProfile = imported.Id; selectedPage = Guid.Empty; Profiles(); }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or NullReferenceException)
        { Notice.Text = Resource("EditorTheProfileCouldNotBeImported"); }
    }

    private void ExportProfile()
    {
        var picker = new SaveFileDialog { Filter = Resource("EditorProfileFilter"), AddExtension = true };
        if (picker.ShowDialog(this) != true) return;
        try { board.Assets.Export(picker.FileName, Selection().Profile); Notice.Text = Resource("EditorProfileExported"); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        { Notice.Text = Resource("EditorTheProfileCouldNotBeExported"); }
    }

    private static bool LocalFailure(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or CryptographicException or JsonException or ArgumentException or InvalidOperationException;

    private PairedDeviceStore.Device[] ActiveDevices()
    {
        try { return devices.List().Where(d => !d.Revoked && d.Expires > DateTimeOffset.UtcNow).ToArray(); }
        catch (Exception error) when (LocalFailure(error))
        {
            Notice.Text = Resource("EditorCouldNotReadPairedDevices");
            return [];
        }
    }

    private static string DeviceName(DeckDocument document, Guid id) =>
        document.DeviceNames?.GetValueOrDefault(id) is { Length: > 0 } label ? label :
            "Android · " + id.ToString("N")[..6].ToUpperInvariant();

    private void AssignProfile(Guid device, Guid profile) => Save(d => d with
    {
        Assignments = [.. d.Assignments.Where(x => x.Device != device), new DeckAssignment(device, profile)]
    });

    private void Devices()
    {
        HighlightNavigation(Resource("EditorDevices"));
        var panel = Screen(Resource("EditorDevices"));
        var active = ActiveDevices();
        var cards = new WrapPanel();
        panel.Children.Add(cards);
        if (active.Length == 0)
        {
            var empty = new StackPanel();
            empty.Children.Add(Text(Resource("EditorNoLinkedDevices"), 20));
            empty.Children.Add(Text(Resource("EditorNoDevicesHint"), 13));
            var add = new Button { Content = Resource("EditorAddDevice"), Style = (Style)FindResource("PrimaryButton"),
                HorizontalAlignment = HorizontalAlignment.Left };
            add.Click += AddDevice;
            empty.Children.Add(add);
            cards.Children.Add(Card(empty));
            return;
        }
        var document = board.Store.Snapshot().Document;
        foreach (var device in active)
        {
            var row = new StackPanel { Width = 260 };
            var indicator = Text("", 12);
            deviceStatus.Add(device.Id, indicator);
            row.Children.Add(Text("▯  " + DeviceName(document, device.Id), 18));
            row.Children.Add(indicator);
            var assigned = document.Assignments.FirstOrDefault(x => x.Device == device.Id)?.Profile;
            AddChoice(row, Resource("EditorProfile"), document.Profiles.Select(x => x.Name).ToArray(),
                assigned is null ? 0 : Array.FindIndex(document.Profiles, p => p.Id == assigned),
                i => AssignProfile(device.Id, document.Profiles[i].Id));
            var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            row.Children.Add(actions);
            actions.Children.Add(Button(Resource("EditorRenameDevice"), () =>
            {
                var field = new TextBox { Text = DeviceName(document, device.Id), MaxLength = 60 };
                if (!Dialog(Resource("EditorRenameDevice"), Resource("EditorDeviceAliasHint"), field, Resource("EditorSave"))) return;
                if (Save(d =>
                {
                    var names = d.DeviceNames is null ? new Dictionary<Guid, string>() : new(d.DeviceNames);
                    names[device.Id] = field.Text.Trim();
                    return d with { DeviceNames = names };
                })) Devices();
            }));
            actions.Children.Add(Button(Resource("LanRevoke"), () =>
            {
                if (!Dialog(Resource("LanRevoke"), Resource("EditorRevokeHint"), null, Resource("LanRevoke"))) return;
                try { lan.Revoke(device.Id); Devices(); }
                catch (Exception error) when (LocalFailure(error)) { Notice.Text = Resource("PairFailed"); }
            }));
            var card = Card(row);
            card.Margin = new Thickness(0, 0, 12, 12);
            cards.Children.Add(card);
        }
        RefreshStatus();
    }

    private async void AddDevice(object sender, RoutedEventArgs args)
    {
        if (pairing) return;
        pairing = true;
        AddDeviceButton.IsEnabled = false;
        try
        {
            var endpoint = lan.Endpoint ?? await lan.StartAsync();
            if (endpoint is null)
            {
                if (lan.HasApproval &&
                    !Dialog(Resource("EditorNetworkUnavailable"), Resource("EditorNetworkUnavailableHint"), null,
                        Resource("EditorAdvancedNetwork"))) return;
                endpoint = await AuthorizeNetwork();
            }
            if (endpoint is not { IsAvailable: true }) return;
            pairingWindow = new PairingWindow(endpoint, devices, lan.Identity) { Owner = this };
            try { pairingWindow.ShowDialog(); }
            finally { pairingWindow = null; }
            Devices();
        }
        catch (Exception error) when (LocalFailure(error))
        { Dialog(Resource("EditorNetworkUnavailable"), Resource("EditorNetworkUnavailableHint"), null, null); }
        finally { pairing = false; AddDeviceButton.IsEnabled = true; }
    }

    private async Task<PrivateEndpoint?> AuthorizeNetwork()
    {
        var choices = WindowsLan.Choices();
        if (choices.Count == 0)
        {
            Dialog(Resource("EditorNetworkUnavailable"), Resource("EditorNoPrivateNetwork"), null, null);
            return null;
        }
        var picker = new ComboBox
        {
            ItemsSource = choices.Select(choice => choice.Name), SelectedIndex = choices.Count == 1 ? 0 : -1,
            Margin = new Thickness(0, 6, 0, 12)
        };
        System.Windows.Automation.AutomationProperties.SetName(picker, Resource("EditorPrivateNetwork"));
        if (!Dialog(Resource("EditorPrivateNetwork"), Resource("EditorAuthorizeNetworkHint"), picker,
            Resource("EditorAuthorizeNetwork"), () => picker.SelectedItem is not null)) return null;
        var endpoint = await lan.StartAsync(choices[picker.SelectedIndex]);
        if (endpoint is null)
            Dialog(Resource("EditorNetworkUnavailable"), Resource("EditorNetworkUnavailableHint"), null, null);
        return endpoint;
    }

    private void OpenNetwork()
    {
        var panel = new StackPanel();
        var endpoint = lan.Endpoint;
        panel.Children.Add(Text(endpoint is null ? Resource("EditorPrivateOffline") :
            $"{endpoint.Address}/{endpoint.Prefix}  ·  TCP {PrivateEndpoint.SessionPort}, {PrivateEndpoint.PairingPort}", 13));
        if (Dialog(Resource("EditorAdvancedNetwork"), Resource("EditorNetworkAdvancedHint"), panel, Resource("EditorChangeNetwork")))
            ChangeNetwork();
    }

    private async void ChangeNetwork()
    {
        try { await AuthorizeNetwork(); }
        catch (Exception error) when (LocalFailure(error)) { Notice.Text = Resource("EditorNetworkUnavailable"); }
    }

    private bool Dialog(string title, string message, UIElement? details, string? confirm, Func<bool>? allowed = null)
    {
        var dialog = new Window
        {
            Title = title, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 470, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStyle = WindowStyle.None,
            Style = (Style)FindResource(typeof(Window)), ShowInTaskbar = false
        };
        var body = new StackPanel();
        body.Children.Add(Text(title, 23));
        if (message.Length != 0)
        {
            var explanation = Text(message);
            explanation.Foreground = Brush("#A4B3CA");
            explanation.Margin = new Thickness(0, 3, 0, 14);
            body.Children.Add(explanation);
        }
        if (details is not null) body.Children.Add(details);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = Resource(confirm is null ? "PairClose" : "EditorCancel"), IsCancel = true });
        if (confirm is not null)
        {
            var approve = Button(confirm, () =>
            {
                if (allowed?.Invoke() == false) return;
                dialog.DialogResult = true;
            });
            approve.IsDefault = true;
            approve.Style = (Style)FindResource("PrimaryButton");
            buttons.Children.Add(approve);
        }
        body.Children.Add(buttons);
        dialog.Content = Card(body, 19);
        return dialog.ShowDialog() == true;
    }

    private StackPanel Screen(string title)
    {
        var p = new StackPanel { MaxWidth = 1080, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 12) };
        p.Children.Add(Text(title, 27));
        Workspace.Content = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return p;
    }

    private void Settings()
    {
        HighlightNavigation(Resource("EditorSettings"));
        var p = Screen(Resource("EditorSettings"));
        p.Children.Add(Text(Resource("EditorWolfdeckLocalData"), 18));
        p.Children.Add(Text(dataDirectory));
        p.Children.Add(Button(Resource("EditorAdvancedNetwork"), OpenNetwork));
        p.Children.Add(Button(Resource("EditorIntegrationSettings"), EditIntegrations));
        p.Children.Add(Button(Resource("EditorMinimizeToTray"), () => WindowState = WindowState.Minimized));
        var startup = new CheckBox { Content = Resource("EditorStartup"), IsChecked = DesktopTray.StartsWithWindows(),
            Margin = new Thickness(0, 8, 0, 12) };
        startup.Click += (_, _) =>
        {
            try { DesktopTray.SetStartup(startup.IsChecked == true); }
            catch (Exception error) when (LocalFailure(error)) { Notice.Text = Resource("EditorIntegrationUnavailable"); }
        };
        p.Children.Add(startup);
        if (updater.Parent is Panel previous) previous.Children.Remove(updater);
        p.Children.Add(updater);
        p.Children.Add(Text(Resource("EditorTheInterfaceUsesTheSystemLanguage")));
    }

    private void EditIntegrations()
    {
        var config = integrations.Settings;
        var body = new StackPanel();
        var obsEnabled = new CheckBox { Content = Resource("EditorEnableObs"), IsChecked = config.Enabled,
            Margin = new Thickness(0, 0, 0, 10) };
        body.Children.Add(obsEnabled);
        body.Children.Add(Text(Resource("EditorObsPort"), 12));
        var port = new TextBox { Text = config.ObsPort.ToString(CultureInfo.InvariantCulture), MaxLength = 5 };
        body.Children.Add(port);
        var obsPassword = AddPassword(Resource("EditorObsPassword"), 256);
        var starPassword = AddPassword(Resource("EditorStarPassword"), 128);
        var clearStar = new CheckBox { Content = Resource("EditorClearStarPassword"), Margin = new Thickness(0, 6, 0, 0) };
        body.Children.Add(clearStar);
        if (!Dialog(Resource("EditorIntegrationSettings"), Resource("EditorIntegrationLocal"), body, Resource("EditorSave"),
            () => int.TryParse(port.Text, out int valid) && valid is >= 1 and <= 65535)) return;
        try
        {
            integrations.Update(new(obsEnabled.IsChecked == true, int.Parse(port.Text, CultureInfo.InvariantCulture),
                obsPassword.Password.Length == 0 ? config.ObsPassword : obsPassword.Password,
                clearStar.IsChecked == true ? "" : starPassword.Password.Length == 0 ? config.StarPassphrase : starPassword.Password));
            Notice.Text = Resource("EditorChangesSaved");
        }
        catch (Exception error) when (LocalFailure(error)) { Notice.Text = Resource("EditorIntegrationUnavailable"); }

        PasswordBox AddPassword(string title, int limit)
        {
            body.Children.Add(Text(title, 12));
            var field = new PasswordBox { MaxLength = limit, Padding = new Thickness(8),
                Background = Brush("#0E121A"), Foreground = Brush("#EEF3FB"), Margin = new Thickness(0, 0, 0, 8) };
            System.Windows.Automation.AutomationProperties.SetName(field, title);
            body.Children.Add(field);
            return field;
        }
    }
}
