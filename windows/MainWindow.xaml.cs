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
using System.Windows.Automation;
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
    private WindowState restoredState = WindowState.Normal;
    private readonly System.Windows.Documents.Run updateIndicator = new() { Foreground = Brush("#62CBFF") };
    private readonly string dataDirectory;
    private readonly Dictionary<DeckButton, (TextBlock Label, ProgressBar Progress, ButtonArt Art, SolidColorBrush Wash, Image? Icon)> indicators = new();
    private AudioMixer.Session[] mixerChoices = [];
    private readonly CancellationTokenSource editorClosed = new();
    private readonly Dictionary<(Guid Profile, Guid Page, Guid Button), CancellationTokenSource> iconRequests = new();
    private readonly PairedDeviceStore devices;
    private readonly LanService lan;
    private readonly System.Windows.Threading.DispatcherTimer refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<Guid, TextBlock> deviceStatus = new();
    private Guid selectedDevice;
    private PairingWindow? pairingWindow;
    private bool pairing;
    private bool servicesStarted, closing;
    private Guid selectedProfile, selectedPage;
    private int selectedSlot;
    private bool secondary;
    private bool longGesture;
    private int inspectorTab;
    private DeckButton? clipboard;
    private StackPanel? properties;
    private UniformGrid? tiles;
    private ScrollViewer? tileViewport;
    private bool libraryHidden, inspectorHidden;
    private double libraryWidth = 246, inspectorWidth = 308;
    private HashSet<string>? favoriteIcons;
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
        var version = typeof(MainWindow).Assembly.GetName().Version!;
        VersionBadge.Text = "WolfDeck v" + version.ToString(version.Revision > 0 ? 4 : 3);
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
        AddNav("⟳", Resource("UpdateHeading"), Updates, updateIndicator);
        MinButton.ToolTip = Resource("EditorMinimize");
        MaxButton.ToolTip = Resource("EditorMaximizeOrRestore");
        CloseButton.ToolTip = Resource("EditorClose");
        AddDeviceButton.Content = "＋ " + Resource("EditorAddDevice");
        tray = new(Resource("EditorShowWolfDeck"), Resource("EditorExitWolfDeck"),
            () => Dispatcher.Invoke(ShowFromTray), () => Dispatcher.Invoke(Close));
        updater = new(dataDirectory, Resource, value => Notice.Text = value, Close,
            available => updateIndicator.Text = available ? "  ●" : "");
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) Hide();
            else restoredState = WindowState;
        };
        Closed += (_, _) =>
        {
            closing = true;
            updater.Dispose(); refresh.Stop(); editorClosed.Cancel(); lan.Dispose(); integrations.Dispose(); tray.Dispose();
        };
        Loaded += (_, _) => StartServices();
        var document = board.Store.Snapshot().Document;
        var paired = ActiveDevices();
        selectedProfile = document.ProfileFor(paired.Length == 1 ? paired[0].Id : Guid.Empty);
        Editor();
    }

    internal void Start(bool startInTray)
    {
        if (startInTray)
            Dispatcher.BeginInvoke(StartServices);
        else
            Show();
    }

    private async void StartServices()
    {
        if (servicesStarted || closing) return;
        servicesStarted = true;
        RefreshStatus();
        refresh.Tick += (_, _) => RefreshStatus();
        refresh.Start();
        updater.CheckAtStartup();
        try { await lan.StartAsync(); }
        catch (Exception error) when (LocalFailure(error)) { Notice.Text = Resource("EditorNetworkUnavailable"); }
    }

    private static readonly System.Resources.ResourceManager EditorResources = new("WolfDeck.Strings", typeof(MainWindow).Assembly);
    private static string Resource(string key) => EditorResources.GetString(key, CultureInfo.CurrentUICulture) ?? key;
    private static Brush Brush(string value) => (Brush)new BrushConverter().ConvertFromString(value)!;
    private void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
    internal void ShowFromTray()
    {
        if (closing) return;
        if (WindowState == WindowState.Minimized) WindowState = restoredState;
        if (!IsVisible) Show();
        if (Activate()) return;
        bool wasTopmost = Topmost;
        try { Topmost = true; Activate(); }
        finally { Topmost = wasTopmost; }
    }

    private void AddNav(string icon, string label, Action click, System.Windows.Documents.Run? indicator = null)
    {
        var button = Button(icon + "  " + label, () =>
        {
            HighlightNavigation(label);
            click();
        });
        var content = new TextBlock { Text = icon + "  " + label };
        if (indicator is not null) content.Inlines.Add(indicator);
        button.Content = content;
        AutomationProperties.SetName(button, label);
        button.Tag = label;
        button.Style = (Style)FindResource("NavigationButton");
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Navigation.Children.Add(button);
        if (Navigation.Children.Count == 1) HighlightNavigation(label);
    }

    private void HighlightNavigation(string label)
    {
        deviceStatus.Clear();
        indicators.Clear();
        foreach (Button button in Navigation.Children)
        {
            bool selected = Equals(button.Tag, label);
            button.Foreground = (Brush)FindResource(selected ? "AccentBrush" : "InkBrush");
            button.BorderBrush = selected ? (Brush)FindResource("AccentBrush") : Brushes.Transparent;
        }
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
        RefreshCabin();
        foreach (var (button, (label, progress, art, wash, icon)) in indicators)
        {
            var reading = integrations.Read(button);
            bool? state = reading is { Available: true } ? reading.Active : null;
            string marker = state is true ? "✓" : state is false ? "×" : "";
            label.Text = reading is { Available: true, Value: double value }
                ? (marker + " " + value.ToString("0.#", CultureInfo.CurrentCulture) + reading.Unit).TrimStart()
                : marker.Length > 0 ? marker : "—";
            string tint = state is bool active
                ? button.Appearance(active).StatusColor ?? (active ? "#54E5A0" : "#FF7282") : art.TextColor;
            label.Foreground = Brush(tint);
            var shade = state.HasValue ? ((SolidColorBrush)label.Foreground).Color : Colors.Transparent;
            shade.A = state.HasValue ? (byte)23 : (byte)0;
            if (wash.Color != shade)
            {
                wash.Color = shade;
                if (icon is not null && art.Icon is string name && DeckIcons.All.TryGetValue(name, out var glyph))
                    icon.Source = DeckIcons.Draw(glyph, Brush(state.HasValue ? tint : art.IconColor ?? "#62CBFF")).Source;
            }
            progress.Visibility = reading is { Available: true, Unit: "%", Value: not null }
                ? Visibility.Visible : Visibility.Collapsed;
            progress.Value = reading?.Value is double percent && double.IsFinite(percent) ? Math.Clamp(percent, 0, 100) : 0;
            progress.Foreground = state.HasValue ? label.Foreground : (Brush)FindResource("AccentBrush");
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
        => SaveChange(() => board.Store.Update(edit));

    private bool SaveChange(Action edit)
    {
        try
        {
            edit();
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
        var profile = document.Profiles.FirstOrDefault(p => p.Id == selectedProfile)
            ?? document.Profiles.First(p => p.Id == document.ProfileFor(selectedDevice));
        var page = profile.Pages.FirstOrDefault(p => p.Id == selectedPage) ?? profile.Pages[0];
        selectedProfile = profile.Id;
        selectedPage = page.Id;
        selectedSlot = Math.Clamp(selectedSlot, 0, page.IsCabin ? 47 : profile.SlotCount - 1);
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
        var left = new ColumnDefinition { Width = new GridLength(libraryHidden ? 0 : libraryWidth), MinWidth = libraryHidden ? 0 : 150, MaxWidth = 360 };
        var right = new ColumnDefinition { Width = new GridLength(inspectorHidden ? 0 : inspectorWidth), MinWidth = inspectorHidden ? 0 : 190, MaxWidth = 410 };
        wrapper.ColumnDefinitions.Add(left);
        wrapper.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(libraryHidden ? 0 : 6) });
        wrapper.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 210 });
        wrapper.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(inspectorHidden ? 0 : 6) });
        wrapper.ColumnDefinitions.Add(right);
        Workspace.Content = wrapper;
        var library = ActionLibrary();
        if (libraryHidden) library.Visibility = Visibility.Collapsed;
        wrapper.Children.Add(library);
        AddSplitter(1, libraryHidden);
        AddSplitter(3, inspectorHidden);
        var canvas = new DockPanel { Margin = new Thickness(10, 0, 10, 0) };
        Grid.SetColumn(canvas, 2);
        wrapper.Children.Add(canvas);
        var header = new StackPanel { Margin = new Thickness(0, 2, 0, 9) };
        DockPanel.SetDock(header, Dock.Top);
        canvas.Children.Add(header);
        var heading = Text(Resource("EditorDeckEditor"), 25);
        heading.FontWeight = FontWeights.SemiBold;
        header.Children.Add(heading);
        var settings = new WrapPanel { Margin = new Thickness(0, 0, 0, 9) };
        header.Children.Add(settings);
        var document = board.Store.Snapshot().Document;
        var all = document.Profiles;
        var deviceList = ActiveDevices();
        AddChoice(settings, Resource("EditorDevice"), [Resource("EditorAllDevices"), .. deviceList.Select(x => DeviceName(document, x.Id))],
            Array.FindIndex(deviceList, d => d.Id == selectedDevice) + 1, i =>
            {
                selectedDevice = i == 0 ? Guid.Empty : deviceList[i - 1].Id;
                selectedProfile = document.ProfileFor(selectedDevice == Guid.Empty && deviceList.Length == 1
                    ? deviceList[0].Id : selectedDevice);
                selectedPage = Guid.Empty;
                Editor();
            });
        AddChoice(settings, Resource("EditorProfile"), all.Select(x => x.Name).ToArray(),
            Array.FindIndex(all, x => x.Id == profile.Id), index =>
            {
                var target = selectedDevice == Guid.Empty && deviceList.Length == 1 ? deviceList[0].Id : selectedDevice;
                if (AssignProfile(target, all[index].Id))
                {
                    selectedProfile = all[index].Id;
                    selectedPage = Guid.Empty;
                    secondary = false;
                }
                Editor();
            });
        void SelectPage(int index)
        {
            selectedPage = profile.Pages[index].Id;
            var target = selectedDevice == Guid.Empty && deviceList.Length == 1 ? deviceList[0].Id : selectedDevice;
            board.SelectPage(target, profile.Id, selectedPage);
            secondary = false;
            Editor();
        }
        AddChoice(settings, Resource("EditorPageFolder"), profile.Pages
            .Select(x => x.Parent is null ? x.Name : "↳ " + x.Name).ToArray(),
            Array.FindIndex(profile.Pages, x => x.Id == page.Id), SelectPage);
        AddChoice(settings, Resource("CabinMode"), [Resource("CabinClassic"), Resource("CabinMode")], page.IsCabin ? 1 : 0,
            i => ChangeCabin(i == 1, restore: false));
        var commands = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        header.Children.Add(commands);
        commands.Children.Add(Button("＋ " + Resource("EditorAddButton"), NewButton));
        if (page.IsCabin)
        {
            commands.Children.Add(Button(Resource("CabinTemplate"), () => ChangeCabin(true, restore: true)));
            commands.Children.Add(Button(Resource("CabinEnableActions"), EnableCabinActions));
        }
        commands.Children.Add(MenuButton(Resource("EditorPageOrFolder"),
            (Resource("EditorNewPage"), () => AddPage(false)), (Resource("EditorNewFolder"), () => AddPage(true))));
        commands.Children.Add(MenuButton(Resource("EditorEditButton"), EditOptions()));
        var panels = MenuButton(Resource("EditorPanels"),
            (Resource(libraryHidden ? "EditorShowLibrary" : "EditorHideLibrary"), () => { libraryHidden = !libraryHidden; Editor(); }),
            (Resource(inspectorHidden ? "EditorShowInspector" : "EditorHideInspector"), () => { inspectorHidden = !inspectorHidden; Editor(); }));
        commands.Children.Add(panels);
        if (selectedDevice != Guid.Empty)
            commands.Children.Add(Button(Resource("EditorAssignCurrentProfile"), () => AssignProfile(selectedDevice, profile.Id)));

        var controls = new WrapPanel { Margin = new Thickness(10, 9, 0, 0) };
        var layout = new DockPanel();
        DockPanel.SetDock(controls, Dock.Bottom);
        layout.Children.Add(controls);
        if (!page.IsCabin)
        {
        AddChoice(controls, Resource("EditorGridMode"), [Resource("EditorGridManual"), Resource("EditorGridAuto")],
            profile.Automatic ? 1 : 0, index =>
            {
                UpdateProfile(p => index == 1 ? p with { Automatic = true }
                    : p.Pages.Any(x => (x.IsCabin ? x.AlternateButtons ?? [] : x.Buttons).Any(b => b.Slot >= p.Rows * p.Columns))
                        ? p with { Automatic = false, Rows = 6, Columns = 8 } : p with { Automatic = false });
                Editor();
            });
        if (!profile.Automatic)
        {
            AddField(controls, Resource("EditorRows"), profile.Rows.ToString(), v => GridSize(v, 0), 60);
            AddField(controls, Resource("EditorColumns"), profile.Columns.ToString(), v => GridSize(v, 1), 70);
        }
        AddField(controls, Resource("EditorGap"), profile.Gap.ToString(), v => GridSize(v, 2), 76);
        AddChoice(controls, Resource("EditorKeyShape"), [Resource("EditorSquare"), Resource("EditorRectangle")],
            profile.Rectangular ? 1 : 0, index => { if (UpdateProfile(p => p with { Rectangular = index == 1 })) Editor(); });
        }
        int pageIndex = Array.FindIndex(profile.Pages, p => p.Id == page.Id);
        void ChangePage(int offset)
        {
            int next = pageIndex + offset;
            if (next < 0 || next >= profile.Pages.Length) return;
            SelectPage(next);
        }
        var paging = new WrapPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        paging.Children.Add(Button("‹", () => ChangePage(-1)));
        paging.Children.Add(new TextBlock { Text = string.Format(CultureInfo.CurrentCulture, Resource("EditorPageCount"),
            pageIndex + 1, profile.Pages.Length), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 9, 6) });
        paging.Children.Add(Button("›", () => ChangePage(1)));
        controls.Children.Add(paging);
        var viewport = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
        };
        var grid = new AdaptiveDeckPanel { Rows = profile.Rows, Columns = profile.Columns, Margin = new Thickness(8),
            Automatic = profile.Automatic, Rectangular = profile.Rectangular, Gap = profile.Gap,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        viewport.SizeChanged += (_, _) =>
        {
            if (page.IsCabin) { DrawCabin(); return; }
            double ratio = profile.Rectangular ? 1.65 : 1;
            var availableWidth = Math.Max(0, viewport.ActualWidth - 18);
            var availableHeight = Math.Max(0, viewport.ActualHeight - 18);
            var cell = Math.Clamp(Math.Floor(Math.Min(availableWidth / (profile.Columns * ratio),
                availableHeight / profile.Rows)), 30, 138);
            grid.Width = profile.Automatic ? availableWidth : profile.Columns * cell * ratio;
            grid.Height = profile.Automatic ? availableHeight : profile.Rows * cell;
            UpdateMediaVisibility();
        };
        viewport.ScrollChanged += (_, _) => UpdateMediaVisibility();
        viewport.Content = grid;
        layout.Children.Add(viewport);
        canvas.Children.Add(layout);
        tiles = page.IsCabin ? null : grid;
        if (page.IsCabin) indicators.Clear();
        tileViewport = viewport;
        cabinReadings = [];

        properties = new StackPanel();
        var inspector = Card(new ScrollViewer { Content = properties, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 14);
        inspector.BorderThickness = new Thickness(0);
        Grid.SetColumn(inspector, 4);
        if (inspectorHidden) inspector.Visibility = Visibility.Collapsed;
        wrapper.Children.Add(inspector);
        DrawTiles();
        DrawProperties();

        void AddSplitter(int column, bool hidden)
        {
            if (hidden) return;
            var splitter = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = Brushes.Transparent };
            splitter.DragCompleted += (_, _) =>
            {
                if (!libraryHidden) libraryWidth = left.ActualWidth;
                if (!inspectorHidden) inspectorWidth = right.ActualWidth;
            };
            Grid.SetColumn(splitter, column);
            wrapper.Children.Add(splitter);
        }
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

    private static Border Card(UIElement child, double padding = 12, string color = "#102131") => new()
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
        var title = Text(Resource("EditorActionLibrary"), 17);
        title.FontWeight = FontWeights.SemiBold;
        header.Children.Add(title);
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
                    IsExpanded = term.Length != 0 || category.Key is "Open" or "Controls", Foreground = Foreground, Margin = new Thickness(0, 1, 0, 7) };
                foreach (var entry in matching)
                {
                    var item = Button(entry.Icon + "    " + ActionLabel(entry), () => PlaceAction(selectedSlot, entry));
                    item.HorizontalContentAlignment = HorizontalAlignment.Left;
                    item.Style = (Style)FindResource("FlatButton");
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
                if (term.Length == 0 && category.Key == "Star")
                    categories.Children.Add(SupportButton());
            }
            if (categories.Children.Count == 0) categories.Children.Add(Text(Resource("EditorNoActionsFound"), 12));
        }
        search.TextChanged += (_, _) => Filter();
        Filter();
        return Card(panel, 10);
    }

    private Button SupportButton()
    {
        var button = Button("☕  " + Resource("EditorSupport"), () =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://ko-fi.com/lobo97")
                    { UseShellExecute = true })?.Dispose();
            }
            catch (Exception error) when (LocalFailure(error) || error is System.ComponentModel.Win32Exception)
            { Notice.Text = Resource("EditorSupportUnavailable"); }
        });
        button.Style = (Style)FindResource("FlatButton");
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        return button;
    }

    private void PlaceAction(int slot, ActionEntry entry)
    {
        selectedSlot = slot;
        inspectorTab = 0;
        var current = CurrentButton() ?? new DeckButton(Guid.NewGuid(), slot, ActionLabel(entry), new(), null, [], []);
        var steps = longGesture ? current.Hold : current.Tap;
        var action = new BoardAction(entry.Kind, entry.Initial,
            Approved: IsConfiguredAction(entry.Kind, entry.Initial));
        if (Selection().Page.IsCabin && !longGesture && IntegrationSpec.IsStar(entry.Kind))
            steps = steps.Where(step => step.Kind != entry.Kind).ToArray();
        var changed = longGesture ? current with { Hold = [.. steps, action] }
            : current with { Tap = [.. steps, action] };
        if (UpdateButtons(items => [.. items.Where(b => b.Slot != slot), changed]))
        { DrawTiles(); DrawProperties(); }
    }

    private void DrawTiles()
    {
        if (tiles is null) { DrawCabin(); return; }
        var (profile, page) = Selection();
        tiles.Children.Clear();
        indicators.Clear();
        var slots = profile.Automatic
            ? (page.Buttons.Length == 0 ? new[] { 0 } : page.Buttons.OrderBy(b => b.Slot).Select(b => b.Slot).ToArray())
            : Enumerable.Range(0, profile.SlotCount).ToArray();
        if (!slots.Contains(selectedSlot)) selectedSlot = slots[0];
        foreach (int slot in slots)
        {
            var button = page.Buttons.FirstOrDefault(x => x.Slot == slot);
            var art = button?.Appearance(secondary && slot == selectedSlot);
            var field = new Grid { ClipToBounds = true };
            field.SizeChanged += (_, e) => field.Clip = new RectangleGeometry(new Rect(e.NewSize), 8, 8);
            if (art is { AssetIcon: false, Content: not "text", Asset: string asset } && board.Assets.Find(asset) is string path)
            {
                var preview = MediaPreview(path, art, slot == selectedSlot);
                if (preview is not null) field.Children.Add(preview);
            }
            if (button is null || art is null)
                field.Children.Add(new TextBlock { Text = "+", FontSize = 24, Foreground = Brush("#8196A9"),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            else field.Children.Add(DeckFace(button, art));
            void SelectKey()
            {
                selectedSlot = slot;
                DrawProperties();
                Highlight();
            }
            var tile = new EditorKey(SelectKey)
            {
                Child = field, Tag = slot, CornerRadius = new CornerRadius(11), Margin = new Thickness(profile.Automatic ? 0 : profile.Gap / 2.0),
                BorderThickness = new Thickness(1), BorderBrush = Brush(slot == selectedSlot ? "#62CBFF" : "#25455C"),
                Background = art is null ? Brush("#14283C") :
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
                int childIndex = Array.IndexOf(slots, slot);
                int next = profile.Automatic ? e.Key switch
                {
                    Key.Left or Key.Up => childIndex - 1,
                    Key.Right or Key.Down => childIndex + 1,
                    _ => -1
                } : e.Key switch
                {
                    Key.Left when slot % profile.Columns > 0 => slot - 1,
                    Key.Right when slot % profile.Columns < profile.Columns - 1 => slot + 1,
                    Key.Up => slot - profile.Columns,
                    Key.Down => slot + profile.Columns,
                    _ => -1
                };
                if (next >= 0 && next < tiles.Children.Count)
                {
                    selectedSlot = slots[next];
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

    private Grid DeckFace(DeckButton button, ButtonArt art)
    {
        var face = new Grid { Margin = new Thickness(3), IsHitTestVisible = false };
        var icon = MakeDeckIcon(art);
        bool showIcon = icon is not null && art.Content != "text";
        bool showText = art.Content != "icon";
        bool showValue = button.Tap.Concat(button.Hold).Any(a => IntegrationSpec.Supports(a.Kind) && a.Kind != "sc_action");
        ProgressBar? progressBar = null;
        TextBlock? valueLabel = null;
        void Row(UIElement element, double weight)
        {
            Grid.SetRow(element, face.RowDefinitions.Count);
            face.RowDefinitions.Add(new RowDefinition { Height = new GridLength(weight, GridUnitType.Star) });
            face.Children.Add(element);
        }
        bool backdrop = art.Asset is not null && !art.AssetIcon;
        if (backdrop && art.TextPosition != "top")
            Row(new Grid(), art.TextPosition == "bottom" ? 1.7 : .65);
        if (showIcon)
        {
            var view = new Viewbox { Child = icon, StretchDirection = StretchDirection.Both, Margin = new Thickness(2) };
            double portion = (art.IconSize ?? 44) / 100.0;
            face.SizeChanged += (_, e) => view.MaxWidth = Math.Min(64, Math.Min(e.NewSize.Width, e.NewSize.Height) * portion);
            Row(view, showText ? .9 : 1);
        }
        if (showValue)
        {
            var indicator = new TextBlock { Text = "—", FontSize = 16, FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var progress = new ProgressBar { Height = 3, Maximum = 100, Visibility = Visibility.Collapsed,
                Background = Brush("#25455C"), BorderThickness = new Thickness(0), Margin = new Thickness(4, 0, 4, 1) };
            Row(new Viewbox { Child = indicator, StretchDirection = StretchDirection.DownOnly }, .68);
            valueLabel = indicator;
            progressBar = progress;
        }
        if (showText) Row(DeckLabel.Create(button.Label, showValue ? art with { Size = Math.Min(art.Size, 13) } : art),
            showIcon ? .65 : 1);
        if (backdrop && art.TextPosition != "bottom")
            Row(new Grid(), art.TextPosition == "top" ? 1.7 : .65);
        if (valueLabel is not null && progressBar is not null)
        {
            var wash = new SolidColorBrush(Colors.Transparent);
            indicators[button] = (valueLabel, progressBar, art, wash, icon as Image);
            var shell = new Grid { IsHitTestVisible = false, Background = wash };
            shell.Children.Add(face);
            progressBar.VerticalAlignment = VerticalAlignment.Bottom;
            shell.Children.Add(progressBar);
            return shell;
        }
        return face;
    }

    private FrameworkElement? MakeDeckIcon(ButtonArt art)
    {
        if (art.AssetIcon && art.Asset is { } id && board.Assets.Find(id) is { } path)
            return MediaPreview(path, art, false);
        if (art.Asset is not null) return null;
        return art.Icon is { } name && DeckIcons.All.TryGetValue(name, out var icon)
            ? DeckIcons.Draw(icon, Brush(art.IconColor ?? "#62CBFF")) : null;
    }

    private sealed class EditorKey(Action select) : Border
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new EditorKeyPeer(this, select);
        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);
            Fade(.91);
        }
        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            Fade(1);
        }
        private void Fade(double target)
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(target,
                TimeSpan.FromMilliseconds(115)));
        }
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
                if (visible && Equals(tile.Tag, selectedSlot)) video.Play();
                else video.Pause();
            }
            foreach (var gif in field.Children.OfType<GifPreview>()) gif.Animate(visible && Equals(tile.Tag, selectedSlot));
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
            int slot = (int)tile.Tag;
            tile.BorderBrush = Brush(slot == selectedSlot ? "#62CBFF" : "#25455C");
            if (tile.Child is not Grid field) continue;
            if (slot != selectedSlot)
            {
                foreach (var gif in field.Children.OfType<GifPreview>()) gif.Animate(false);
            }
            if (field.Children.OfType<MediaElement>().FirstOrDefault() is { } playing)
            {
                if (slot == selectedSlot) continue;
                playing.Close();
                field.Children.Remove(playing);
            }
            if (slot != selectedSlot) continue;
            var button = page.Buttons.FirstOrDefault(b => b.Slot == slot);
            var art = button?.Appearance(secondary);
            if (art is { Content: not "text", AssetIcon: false, Asset: { } asset } && board.Assets.Find(asset) is { } path &&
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
        var title = Text(Resource("EditorButtonProperties"), 17);
        title.FontWeight = FontWeights.SemiBold;
        p.Children.Add(title);
        var b = CurrentButton();
        if (b is null) { p.Children.Add(Text(Resource("EditorEmptyKeyHint"))); return; }
        var preview = Button(Resource("EditorChooseIcon"), ChooseDeckIcon);
        var previewArt = secondary ? b.ActiveArt ?? b.Art : b.Art;
        var displayArt = b.Appearance(secondary);
        var artwork = displayArt.Asset is { } asset && board.Assets.Find(asset) is { } path
            ? MediaPreview(path, displayArt, false)
            : MakeDeckIcon(displayArt);
        var previewContent = new DockPanel();
        if (artwork is not null)
        {
            artwork.Width = artwork.Height = 36;
            artwork.Margin = new Thickness(0, 0, 9, 0);
            previewContent.Children.Add(artwork);
        }
        previewContent.Children.Add(new TextBlock { Text = b.Label, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Brush(previewArt.TextColor) });
        preview.Content = previewContent;
        preview.Background = Brush(previewArt.Color);
        preview.ToolTip = Resource("EditorChooseIcon");
        AutomationProperties.SetName(preview, Resource("EditorChooseIcon"));
        p.Children.Add(preview);
        AddField(p, Resource("EditorLabel"), b.Label, text =>
        {
            if (!EditButton(item => item with { Label = text,
                Cabin = item.Cabin is { } widget ? widget with { LabelKey = null } : null })) return;
            ((TextBlock)previewContent.Children[previewContent.Children.Count - 1]).Text = text;
            DrawTiles();
        });
        var tabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 5) };
        p.Children.Add(tabs);
        foreach (var (key, index) in new[] { ("ActionConfig", 0), ("AppearanceConfig", 1), ("IconConfig", 2) })
        {
            var tab = Button(Resource("Editor" + key), () => { inspectorTab = index; DrawProperties(); });
            tab.Padding = new Thickness(8, 6, 8, 6);
            if (inspectorTab == index) tab.BorderBrush = (Brush)FindResource("AccentBrush");
            tabs.Children.Add(tab);
        }
        if (inspectorTab == 0)
        {
            if (Selection().Page.IsCabin) CabinProperties(p, b);
            DrawActions(p, b);
            return;
        }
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
        AddColor(p, Resource("EditorStatusColor"), art.StatusColor ?? (secondary ? "#54E5A0" : "#FF7282"),
            val => { if (EditArt(a => a with { StatusColor = val })) DrawTiles(); });
        AddChoice(p, Resource("EditorTypeface"), ["sans-serif", "serif", "monospace"],
            Array.IndexOf(new[] { "sans-serif", "serif", "monospace" }, art.Font),
            i => { if (EditArt(a => a with { Font = new[] { "sans-serif", "serif", "monospace" }[i] })) DrawTiles(); });
        AddNumber(p, Resource("EditorSize"), art.Size, n => a => a with { Size = n });
        AddChoice(p, Resource("EditorButtonContent"), [Resource("EditorIconAndText"), Resource("EditorIconOnly"), Resource("EditorTextOnly")],
            art.Content == "icon" ? 1 : art.Content == "text" ? 2 : 0,
            i => { if (EditArt(a => a with { Content = i == 1 ? "icon" : i == 2 ? "text" : null })) DrawTiles(); });
        AddChoice(p, Resource("EditorTextPosition"), [Resource("EditorTop"), Resource("EditorCenter"), Resource("EditorBottom")],
            Array.IndexOf(new[] { "top", "center", "bottom" }, art.TextPosition),
            i => { if (EditArt(a => a with { TextPosition = new[] { "top", "center", "bottom" }[i] })) DrawTiles(); });
        return;
        }
        p.Children.Add(Button(Resource("EditorChooseIcon"), ChooseDeckIcon));
        AddColor(p, Resource("EditorIconColor"), art.IconColor ?? "#62CBFF",
            val => { if (EditArt(a => a with { IconColor = val })) DrawTiles(); });
        AddNumber(p, Resource("EditorIconSize"), art.IconSize ?? 44, n => a => a with { IconSize = n });
        if (art.Icon is not null)
            p.Children.Add(Button(Resource("EditorRestoreIcon"), () =>
            { if (EditArt(a => a with { Icon = null })) { DrawTiles(); DrawProperties(); } }));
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

    private void ChooseDeckIcon()
    {
        var target = CurrentButton();
        if (target is null) return;
        string favoritesPath = Path.Combine(dataDirectory, "icon-favorites.json");
        if (favoriteIcons is null)
        {
            try
            {
                favoriteIcons = File.Exists(favoritesPath) ? JsonSerializer.Deserialize<HashSet<string>>(
                    InstallLayout.ReadSmall(favoritesPath, 8192)) : null;
            }
            catch (Exception error) when (LocalFailure(error)) { }
            favoriteIcons ??= new(StringComparer.Ordinal);
        }
        var favorites = favoriteIcons;
        var search = new TextBox { Margin = new Thickness(0, 2, 0, 8) };
        AutomationProperties.SetName(search, Resource("EditorSearchIcons"));
        var catalog = DeckIcons.All.Values.OrderBy(icon => icon.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        string[] groups = ["All", "system", "star", "obs", "hardware", "Custom", "Favorites"];
        var category = new ComboBox { ItemsSource = groups.Select(g => Resource("EditorIconGroup" + g)).ToArray(), SelectedIndex = 0 };
        var list = new ListBox { Height = Math.Clamp(ActualHeight - 310, 150, 360), Background = Brush("#081522"),
            Foreground = Brush("#EEF5FC"), BorderBrush = Brush("#314758") };
        list.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var status = Text("", 12);
        var preview = new ContentControl { Height = 62, HorizontalContentAlignment = HorizontalAlignment.Center };
        var body = new StackPanel();
        body.Children.Add(Text(Resource("EditorSearchIcons"), 12));
        body.Children.Add(search);
        body.Children.Add(category);
        body.Children.Add(list);
        body.Children.Add(status);
        body.Children.Add(preview);
        var toolbar = new WrapPanel();
        var references = board.Store.Snapshot().Document.Profiles.SelectMany(BoardAssets.References).Distinct().ToArray();
        var favorite = Button(Resource("EditorToggleFavorite"), ToggleFavorite);
        toolbar.Children.Add(favorite);
        bool importing = false;
        toolbar.Children.Add(Button(Resource("EditorChooseAsset"), () =>
        {
            if (Window.GetWindow(body) is not Window host) return;
            importing = true;
            host.DialogResult = true;
        }));
        body.Children.Add(toolbar);
        void Filter()
        {
            int index = Math.Max(0, category.SelectedIndex);
            string group = groups[index];
            string term = search.Text.Trim();
            list.Items.Clear();
            if (group == "Custom")
            {
                foreach (var asset in references)
                {
                    if (board.Assets.Find(asset) is not { } path || !asset.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
                    Add(asset, Resource("EditorIconGroupCustom") + " · " + Path.GetExtension(path).ToUpperInvariant(),
                        MediaPreview(path, new ButtonArt(), false));
                }
            }
            else foreach (var icon in catalog.Where(icon => (group == "All" || icon.Category == group ||
                         group == "system" && icon.Category == "audio" ||
                         group == "Favorites" && favorites.Contains(icon.Id)) &&
                CultureInfo.CurrentUICulture.CompareInfo.IndexOf(icon.Spanish + " " + icon.English + " " + icon.Id, term,
                    CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0))
                Add(icon.Id, (favorites.Contains(icon.Id) ? "★  " : "") + icon.Name, DeckIcons.Draw(icon, Brush("#26DDF2")));
            status.Text = list.Items.Count == 0 ? Resource("EditorNoIcons") :
                string.Format(CultureInfo.CurrentCulture, Resource("EditorIconsFound"), list.Items.Count);
        }
        void Add(string id, string label, FrameworkElement? image)
        {
            var row = new StackPanel { Width = 105, MinHeight = 62, Margin = new Thickness(3),
                VerticalAlignment = VerticalAlignment.Center };
            if (image is not null) { image.Width = image.Height = 29; row.Children.Add(image); }
            row.Children.Add(new TextBlock { Text = label, Margin = new Thickness(2, 4, 2, 0),
                TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 11 });
            var item = new ListBoxItem { Tag = id, Content = row, Foreground = Brush("#EEF5FC"), ToolTip = label };
            AutomationProperties.SetName(item, label);
            list.Items.Add(item);
        }
        void ToggleFavorite()
        {
            if (list.SelectedItem is not ListBoxItem { Tag: string id } || !DeckIcons.All.ContainsKey(id)) return;
            if (!favorites.Add(id)) favorites.Remove(id);
            try
            {
                Directory.CreateDirectory(dataDirectory);
                InstallLayout.WriteAtomic(favoritesPath, JsonSerializer.SerializeToUtf8Bytes(favorites));
            }
            catch (Exception error) when (LocalFailure(error)) { Notice.Text = Resource("EditorChangeWasNotSavedCheckTheValues"); }
            Filter();
        }
        list.SelectionChanged += (_, _) =>
        {
            var item = list.SelectedItem as ListBoxItem;
            string? id = item?.Tag as string;
            favorite.IsEnabled = id is not null && DeckIcons.All.ContainsKey(id);
            preview.Content = id is null ? null : DeckIcons.All.TryGetValue(id, out var icon) ? DeckIcons.Draw(icon, Brush("#26DDF2")) :
                board.Assets.Find(id) is { } path ? MediaPreview(path, new ButtonArt(), false) : null;
        };
        search.TextChanged += (_, _) => Filter();
        category.SelectionChanged += (_, _) => Filter();
        search.Loaded += (_, _) => search.Focus();
        Filter();
        if (!Dialog(Resource("EditorChooseIcon"), "", body, Resource("EditorSelectIcon"),
            () => list.SelectedItem is ListBoxItem, 570)) return;
        if (importing) { ImportAsset(); return; }
        if (list.SelectedItem is not ListBoxItem { Tag: string chosen } || CurrentButton()?.Id != target.Id) return;
        if (EditArt(art => DeckIcons.All.ContainsKey(chosen)
            ? art with { Icon = chosen } : art with { Asset = chosen }))
        { DrawTiles(); DrawProperties(); }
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
        p.Children.Add(Button("+  " + Resource("EditorAddStep"), () =>
        {
            var entries = Catalog.SelectMany(group => group.Items.Select(entry =>
                (Entry: entry, Label: Resource("EditorCategory" + group.Key) + " · " + ActionLabel(entry)))).ToArray();
            var picker = new ComboBox { ItemsSource = entries.Select(item => item.Label).ToArray(), SelectedIndex = 0 };
            AutomationProperties.SetName(picker, Resource("EditorAddStep"));
            if (Dialog(Resource("EditorAddStep"), "", picker, Resource("EditorAddStep"),
                () => picker.SelectedIndex >= 0) && SameEditor())
                PlaceAction(selectedSlot, entries[picker.SelectedIndex].Entry);
        }));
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
            var actionTitle = Text(step.Kind == "sc_action" && step.Target.Length != 0
                ? StarActionChoice.Create(step.Target, "", Resource).Friendly : ActionLabel(entry), 13);
            actionTitle.FontWeight = FontWeights.SemiBold;
            title.Children.Add(actionTitle);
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
            if (step.Kind == "sc_action")
            {
                string currentTarget = step.Target;
                var target = Text(currentTarget.Length == 0 ? Resource("EditorStarChooseAction") : currentTarget, 12);
                target.Foreground = (Brush)FindResource("SecondaryTextBrush");
                body.Children.Add(target);
                bool choosing = false;
                body.Children.Add(Button(Resource("EditorStarBrowseActions"), async () =>
                {
                    if (choosing) return;
                    choosing = true;
                    try
                    {
                        var choices = await integrations.StarActions(editorClosed.Token);
                        if (!SameEditor()) return;
                        if (choices.Length == 0) { Notice.Text = Resource("EditorStarNoActions"); return; }
                        var selected = ChooseStarAction(choices, currentTarget);
                        if (selected is null || !SameEditor()) return;
                        ChangeValue(selected.Name);
                        currentTarget = selected.Name;
                        target.Text = selected.Name;
                        actionTitle.Text = selected.Friendly;
                    }
                    catch (Exception error) when (LocalFailure(error) || error is OperationCanceledException)
                    { Notice.Text = Resource("EditorIntegrationUnavailable"); }
                    finally { choosing = false; }
                }));
            }
            else if (options.Length > 0)
                AddChoice(body, Resource("EditorActionValue"), options.Select(o => o.Label).ToArray(),
                    Array.FindIndex(options, o => o.Value == step.Target), n => ChangeValue(options[n].Value));
            else if (step.Kind == "key") AddRecorder(body, step.Target, ChangeValue);
            else if (!FixedObs(step.Kind) && step.Kind != "sc_action" && !IntegrationSpec.IsMixer(step.Kind))
                AddField(body, Resource(step.Kind switch { "delay" => "EditorMilliseconds", "obs_source" => "EditorObsSceneSource",
                    _ => "EditorActionValue" }), step.Target, ChangeValue);
            if (IntegrationSpec.IsMixer(step.Kind))
            {
                if (options.Length == 0 && step.Target.Length != 0) body.Children.Add(Text(step.Target, 12));
                body.Children.Add(Button(Resource("EditorDetectMixer"),
                    async () =>
                    {
                        try
                        {
                            mixerChoices = await Task.Run(AudioMixer.Read, editorClosed.Token);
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
            if (!IntegrationSpec.IsDisplay(step.Kind))
            {
                body.Children.Add(approved);
                if (page.IsCabin)
                {
                    var warning = Text(Resource("CabinDenied"), 12);
                    void Permission() => warning.Visibility = approved.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
                    approved.Checked += (_, _) => Permission();
                    approved.Unchecked += (_, _) => Permission();
                    Permission();
                    body.Children.Add(warning);
                }
            }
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
        if (changed)
        {
            bool approved = IsConfiguredAction(kind, value);
            next[index] = next[index] with { Target = value, Approved = approved };
        }
        bool webOrApp = kind is "app" or "web";
        if (!EditButton(current =>
        {
            var edited = longGesture ? current with { Hold = next } : current with { Tap = next };
            return webOrApp ? edited with { AutoIcon = icon } : edited;
        })) return;
        approval.IsEnabled = value.Length != 0;
        approval.IsChecked = button.Allows(next[index]);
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
                && selectedProfile == key.Profile && selectedPage == key.Page && tileViewport is { IsLoaded: true })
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
            if (Selection().Page.IsCabin) DrawCabin();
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
        "sc_metric" => MetricOptions(["shields", "health", "fps", .. CabinTemplate.Telemetry]),
        _ => []
    };

    private static bool FixedObs(string kind) => kind is "obs_record_start" or "obs_record_stop" or "obs_stream_start" or "obs_stream_stop";

    private static bool IsConfiguredAction(string kind, string target) =>
        !IntegrationSpec.IsDisplay(kind) && (target.Length != 0 || FixedObs(kind));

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
        var (profile, page) = Selection();
        if (profile.Automatic || page.IsCabin)
        {
            var used = page.Buttons.Select(b => b.Slot).ToHashSet();
            int free = Enumerable.Range(0, page.IsCabin ? 48 : profile.SlotCount).FirstOrDefault(i => !used.Contains(i), -1);
            if (free < 0) return;
            selectedSlot = free;
        }
        else if (CurrentButton() is not null) return;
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
        int slot = Enumerable.Range(0, page.IsCabin ? 48 : profile.SlotCount).FirstOrDefault(i => !used.Contains(i), -1);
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
        {
            selectedPage = id;
            var linked = ActiveDevices();
            board.SelectPage(selectedDevice == Guid.Empty && linked.Length == 1 ? linked[0].Id : selectedDevice, selectedProfile, id);
            Editor();
        }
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

    private bool AssignProfile(Guid device, Guid profile) => SaveChange(() => board.Store.SelectProfile(device, profile));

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
            var assigned = document.ProfileFor(device.Id);
            AddChoice(row, Resource("EditorProfile"), document.Profiles.Select(x => x.Name).ToArray(),
                Array.FindIndex(document.Profiles, p => p.Id == assigned),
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
                endpoint = await AuthorizeNetwork();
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
            ItemsSource = choices.Select(choice => $"{choice.Label} · {choice.Name} · " +
                Resource(choice.Public ? "EditorPublicCategory" : "EditorPrivateCategory")),
            SelectedIndex = 0,
            Margin = new Thickness(0, 6, 0, 12)
        };
        var details = new StackPanel();
        details.Children.Add(picker);
        var summary = Text("", 13);
        details.Children.Add(summary);
        var firewall = new CheckBox { Content = Resource("EditorAddScopedFirewallRule"), Margin = new Thickness(0, 4, 0, 8) };
        details.Children.Add(firewall);
        details.Children.Add(Text(Resource("EditorFirewallOptional"), 12));
        void Describe()
        {
            var candidate = choices[picker.SelectedIndex];
            bool ready = LanFirewall.Configured(candidate);
            firewall.IsEnabled = !ready;
            firewall.IsChecked = false;
            summary.Text = $"{candidate.Endpoint.Address}/{candidate.Endpoint.Prefix} · {candidate.Endpoint.Subnet}\n" +
                $"TCP {LanFirewall.Ports} · {Environment.ProcessPath}\n" +
                Resource(ready ? "EditorScopedFirewallExists" : "EditorScopedFirewallMissing") +
                (candidate.Public ? "\n" + Resource("EditorPublicNetworkWarning") : "");
        }
        picker.SelectionChanged += (_, _) => Describe();
        Describe();
        System.Windows.Automation.AutomationProperties.SetName(picker, Resource("EditorPrivateNetwork"));
        if (!Dialog(Resource("EditorPrivateNetwork"), Resource("EditorAuthorizeNetworkHint"), details,
            Resource("EditorAuthorizeNetwork"), width: 590)) return null;
        var selected = choices[picker.SelectedIndex];
        if (firewall.IsChecked == true)
        {
            var result = await LanFirewall.Configure(selected);
            if (result != LanFirewall.Result.Ready)
            {
                var reason = Resource(result == LanFirewall.Result.Cancelled ? "EditorFirewallCancelled" : "EditorFirewallUnavailable");
                Dialog(Resource("EditorNetworkUnavailable"), reason, null, null);
                return null;
            }
        }
        var endpoint = await lan.StartAsync(selected);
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

    internal StarActionChoice? ChooseStarAction((string Name, string Category)[] entries, string current)
    {
        var choices = entries.Select(entry => StarActionChoice.Create(entry.Name, entry.Category, Resource))
            .OrderBy(item => item.Category, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Friendly, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var search = new TextBox { Margin = new Thickness(0, 3, 0, 8) };
        AutomationProperties.SetName(search, Resource("EditorStarSearch"));
        var tabs = new TabControl { Height = 34, Margin = new Thickness(0, 2, 0, 5), Background = Brush("#101622") };
        foreach (var key in new[] { "EditorStarTabAll", "EditorStarTabCharacter", "EditorStarTabShips" })
            tabs.Items.Add(new TabItem { Header = Resource(key), Padding = new Thickness(12, 4, 12, 4) });
        tabs.SelectedIndex = 0;
        var restrict = new CheckBox { Content = Resource("EditorStarRestrictSearch"), Margin = new Thickness(0, 0, 0, 7) };
        var list = new ListBox
        {
            Height = Math.Clamp(ActualHeight - 300, 140, 370), DisplayMemberPath = nameof(StarActionChoice.Label),
            Background = Brush("#101622"), Foreground = Brush("#EAF3FF"), BorderBrush = Brush("#334257")
        };
        AutomationProperties.SetName(list, Resource("EditorStarBrowseActions"));
        var count = Text("", 12);
        var body = new StackPanel();
        body.Children.Add(Text(Resource("EditorStarSearch"), 12));
        body.Children.Add(search);
        body.Children.Add(tabs);
        body.Children.Add(restrict);
        body.Children.Add(list);
        body.Children.Add(count);
        void Filter()
        {
            var selection = (list.SelectedItem as StarActionChoice)?.Name ?? current;
            var matches = StarActionChoice.Filter(choices, (StarActionTab)tabs.SelectedIndex, search.Text,
                restrict.IsChecked == true).ToArray();
            list.ItemsSource = matches;
            list.SelectedItem = matches.FirstOrDefault(item => item.Name == selection) ??
                (matches.Length == 1 ? matches[0] : null);
            if (list.SelectedItem is { } selected) list.ScrollIntoView(selected);
            count.Text = matches.Length == 0 ? Resource("EditorStarNoMatches") :
                string.Format(CultureInfo.CurrentCulture, Resource("EditorStarMatches"), matches.Length);
        }
        search.TextChanged += (_, _) => Filter();
        tabs.SelectionChanged += (_, _) => Filter();
        restrict.Click += (_, _) => Filter();
        search.Loaded += (_, _) => search.Focus();
        Filter();
        return Dialog(Resource("EditorStarBrowseActions"), "", body, Resource("EditorStarSelect"),
            () => list.SelectedItem is StarActionChoice, 650) ? list.SelectedItem as StarActionChoice : null;
    }

    private bool Dialog(string title, string message, UIElement? details, string? confirm, Func<bool>? allowed = null, double width = 470)
    {
        var dialog = new Window
        {
            Title = title, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStyle = WindowStyle.None,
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
        tiles = null;
        tileViewport = null;
        var p = new StackPanel { MaxWidth = 1080, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 12) };
        p.Children.Add(Text(title, 27));
        Workspace.Content = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return p;
    }

    private void Settings()
    {
        HighlightNavigation(Resource("EditorSettings"));
        var p = Screen(Resource("EditorSettings"));
        p.MaxWidth = 720;
        var startup = new CheckBox { Content = Resource("EditorStartup"), IsChecked = DesktopTray.StartsWithWindows(),
            IsEnabled = DesktopTray.CanConfigureStartup, Style = (Style)FindResource("SettingsSwitch") };
        startup.Click += (_, _) =>
        {
            try { DesktopTray.SetStartup(startup.IsChecked == true); }
            catch (Exception error) when (LocalFailure(error)) { Notice.Text = Resource("EditorIntegrationUnavailable"); }
        };
        Section("◉", "SettingsGeneral", Text(Resource("EditorTheInterfaceUsesTheSystemLanguage")));
        Section("⏻", "SettingsStartup", startup,
            Button(Resource("EditorMinimizeToTray"), () => WindowState = WindowState.Minimized));
        Section("◎", "SettingsNetwork", Button(Resource("EditorAdvancedNetwork"), OpenNetwork));
        Section("◇", "EditorIntegrationSettings", Button(Resource("SettingsManageIntegrations"), EditIntegrations));
        var storage = Button(Resource("SettingsOpenData"), () =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dataDirectory)
                    { UseShellExecute = true })?.Dispose();
            }
            catch (Exception error) when (LocalFailure(error) || error is System.ComponentModel.Win32Exception)
            { Notice.Text = Resource("EditorChangeWasNotSavedCheckTheValues"); }
        });
        storage.ToolTip = dataDirectory;
        Section("▤", "SettingsLocal", storage);

        void Section(string icon, string key, params FrameworkElement[] controls)
        {
            var title = Text(icon + "  " + Resource(key), 16);
            title.FontWeight = FontWeights.SemiBold;
            p.Children.Add(title);
            foreach (var control in controls)
            {
                control.HorizontalAlignment = HorizontalAlignment.Left;
                control.Margin = new Thickness(0, 6, 0, 6);
                p.Children.Add(control);
            }
            p.Children.Add(new Border { Height = 1, Background = Brush("#25455C"), Margin = new Thickness(0, 7, 0, 12) });
        }
    }

    private void Updates()
    {
        var page = Screen(Resource("UpdateHeading"));
        page.MaxWidth = 720;
        if (updater.Parent is Panel previous) previous.Children.Remove(updater);
        page.Children.Add(updater);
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
