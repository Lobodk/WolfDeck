using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WolfDeck;

public partial class MainWindow
{
    private TileReading?[] cabinReadings = [];
    private static readonly string[] CabinGroups = ["metric", "system", "atc", "speed", "instrument", "command"];

    private void ChangeCabin(bool cabin, bool restore)
    {
        var (profile, page) = Selection();
        if (restore && !Dialog(Resource("CabinReset"), Resource("CabinRestoreMessage"), new StackPanel(),
            Resource("CabinReset"), () => true)) return;
        if (!restore && cabin == page.IsCabin) return;
        var next = restore ? page with { Buttons = CabinTemplate.Create(Resource) } : page with
        {
            IsCabin = cabin,
            Buttons = page.AlternateButtons ?? (cabin ? CabinTemplate.Create(Resource) : []),
            AlternateButtons = page.Buttons
        };
        if (UpdateProfile(p => p with { Pages = p.Pages.Select(q => q.Id == page.Id ? next : q).ToArray() }))
        {
            selectedSlot = next.Buttons.FirstOrDefault()?.Slot ?? 0;
            var linked = ActiveDevices();
            board.SelectPage(selectedDevice == Guid.Empty && linked.Length == 1 ? linked[0].Id : selectedDevice,
                profile.Id, next.Id);
            longGesture = secondary = false;
            Editor();
        }
    }

    private void CabinProperties(Panel panel, DeckButton button)
    {
        var widget = button.Cabin ?? new("command");
        AddChoice(panel, Resource("CabinComponent"), CabinGroups.Select(g => Resource("CabinGroup_" + g)).ToArray(),
            Array.IndexOf(CabinGroups, widget.Group), i => Save(current => current with { Group = CabinGroups[i] }));
        var size = new WrapPanel();
        panel.Children.Add(size);
        AddField(size, Resource("CabinWidth"), widget.Width.ToString(), v =>
        { if (int.TryParse(v, out int n) && n is >= 75 and <= 180) Save(current => current with { Width = n }); }, 90);
        AddField(size, Resource("CabinHeight"), widget.Height.ToString(), v =>
        { if (int.TryParse(v, out int n) && n is >= 75 and <= 180) Save(current => current with { Height = n }); }, 90);
        AddField(size, Resource("CabinOrder"), (button.Slot + 1).ToString(), value =>
        {
            if (int.TryParse(value, out int n) && n is >= 1 and <= 48) MoveCabin(button.Slot, n - 1);
        }, 68);
        void Save(Func<CabinWidget, CabinWidget> change)
        {
            if (EditButton(item => item with { Cabin = change(item.Cabin ?? widget) })) DrawTiles();
        }
    }

    private void MoveCabin(int from, int to)
    {
        if (from != to && UpdateButtons(items => items.Select(b => b.Slot == from ? b with { Slot = to }
            : b.Slot == to ? b with { Slot = from } : b).ToArray()))
        {
            selectedSlot = to;
            DrawTiles();
            DrawProperties();
        }
    }

    private void RefreshCabin()
    {
        if (tiles is not null || tileViewport is not { IsLoaded: true } || !Selection().Page.IsCabin) return;
        var readings = Selection().Page.Buttons.Select(integrations.Read).ToArray();
        if (!readings.SequenceEqual(cabinReadings)) DrawCabin(readings);
    }

    internal void DrawCabin(TileReading?[]? readings = null)
    {
        if (tileViewport is not { } viewport || !Selection().Page.IsCabin || viewport.ActualWidth < 160) return;
        var page = Selection().Page;
        readings ??= page.Buttons.Select(integrations.Read).ToArray();
        cabinReadings = readings;
        var entries = page.Buttons.Select((b, i) => (Button: b, Reading: readings[i])).OrderBy(x => x.Button.Slot).ToArray();
        var scroll = viewport.VerticalOffset;
        double width = viewport.ActualWidth;
        double height = Math.Max(1, viewport.ActualHeight);
        double aspect = width / height;
        bool split = aspect >= 1.2 && width >= 480;
        bool wide = aspect >= 1.85 && width >= 650;
        double scale = Math.Clamp(width / (split ? 1600 : 720), .46, 1.3);
        double gap = 14 * scale;
        double available = (height - 5) / scale - (split ? 347 : 458);
        double mainHeight = Math.Max(wide ? 390 : 453, split ? available : available / 2);
        double cell = (mainHeight - 64 - 94) / (wide ? 2 : 3) - 11;
        double dial = (mainHeight - 64) * (wide ? 1 : .50);
        var screen = new StackPanel { Background = Brush("#08121D"), Margin = new Thickness(0),
            MinHeight = height };
        var content = new StackPanel { Margin = new Thickness(24 * scale, 0, 24 * scale, 24 * scale) };
        screen.Children.Add(content);
        var title = new DockPanel { MinHeight = 67 * scale };
        var gear = DeckIcons.Draw(DeckIcons.All["cabin_settings"], Brush("#9DBACA"));
        gear.Width = gear.Height = 40 * scale;
        gear.Margin = new Thickness(22 * scale, 0, 7 * scale, 0);
        DockPanel.SetDock(gear, Dock.Right);
        title.Children.Add(gear);
        var status = Label(entries.Any(e => e.Button.Tap.Any(a => a.Kind == "sc_metric") && e.Reading?.Available == true) ? "●  " + Resource("CabinConnected") : "—",
            18, "#5AD6BB");
        DockPanel.SetDock(status, Dock.Right);
        title.Children.Add(status);
        var heading = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        heading.Children.Add(Label(Resource("CabinHeading"), 27, "#E4F6FF", true));
        var ship = entries.Select(e => e.Reading).FirstOrDefault(r =>
            r is { Available: true } && (r.VehicleName is not null || r.VehicleManufacturer is not null));
        if (ship is not null)
        {
            string identity = string.Join(" · ", new[] { ship.VehicleName, ship.VehicleManufacturer }
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase));
            var subtitle = Label(identity, 16, "#AFC2D2");
            subtitle.TextWrapping = TextWrapping.NoWrap;
            subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
            subtitle.ToolTip = identity;
            heading.Children.Add(subtitle);
        }
        title.Children.Add(heading);
        content.Children.Add(title);
        AddRows(content, "metric", width < 330 ? 2 : 3, 114, gap);

        var systems = Panel(Resource("CabinSystems"));
        AddRows(systems, "system", wide ? 3 : 2, cell, 11 * scale);
        AddRows(systems, "atc", 1, 94, 0);
        var instruments = Panel(Resource("CabinInstruments"));
        var gauges = new StackPanel();
        AddRows(gauges, "speed", 1, dial, 0);
        var measurements = new StackPanel();
        AddRows(measurements, "instrument", 1, dial / 4, 0);
        if (wide && gauges.Children.Count != 0 && measurements.Children.Count != 0)
        {
            var pair = new Grid();
            pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new(53, GridUnitType.Star) });
            pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new(47, GridUnitType.Star) });
            Grid.SetColumn(measurements, 1);
            var divider = new Border { Child = measurements, Padding = new Thickness(gap, 0, 0, 0),
                BorderBrush = Brush("#243C50"), BorderThickness = new Thickness(1, 0, 0, 0) };
            Grid.SetColumn(divider, 1);
            pair.Children.Add(gauges);
            pair.Children.Add(divider);
            instruments.Children.Add(pair);
        }
        else { instruments.Children.Add(gauges); instruments.Children.Add(measurements); }
        var systemCard = PanelFrame(systems);
        var flightCard = PanelFrame(instruments);
        if (split && systems.Children.Count > 1 && (gauges.Children.Count != 0 || measurements.Children.Count != 0))
        {
            var main = new Grid { Margin = new Thickness(0, 0, 0, gap) };
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new(49, GridUnitType.Star) });
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new(gap) });
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new(51, GridUnitType.Star) });
            Grid.SetColumn(flightCard, 2);
            main.Children.Add(systemCard);
            main.Children.Add(flightCard);
            content.Children.Add(main);
        }
        else
        {
            systemCard.Margin = flightCard.Margin = new Thickness(0, 0, 0, gap);
            if (systems.Children.Count > 1) content.Children.Add(systemCard);
            if (gauges.Children.Count != 0 || measurements.Children.Count != 0) content.Children.Add(flightCard);
        }
        AddRows(content, "command", split ? 4 : width < 310 ? 1 : 2, 96, 0);
        viewport.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        viewport.Content = screen;
        viewport.ScrollToVerticalOffset(scroll);

        StackPanel Panel(string caption)
        {
            var panel = new StackPanel();
            var heading = Label(caption, 19, "#B5C8D6");
            heading.Margin = new Thickness(0, 0, 0, gap);
            panel.Children.Add(heading);
            return panel;
        }
        Border PanelFrame(UIElement child) => new()
        {
            Child = child, Padding = new Thickness(16 * scale), Background = Brush("#0B1420"),
            CornerRadius = new(14 * scale), BorderBrush = Brush("#28465D"), BorderThickness = new(1)
        };
        TextBlock Label(string value, double size, string color, bool bold = false) => new()
        {
            Text = value, FontSize = Math.Max(11, size * scale), Foreground = Brush(color),
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        void AddRows(StackPanel panel, string group, int columns, double cellHeight, double bottom)
        {
            double top = 0;
            foreach (var row in entries.Where(e => (e.Button.Cabin?.Group ?? "command") == group).Chunk(columns))
            {
                var grid = new Grid { Margin = new Thickness(0, top, 0, bottom) };
                if (group == "command") top = gap;
                for (int i = 0; i < row.Length; i++)
                {
                    var (button, reading) = row[i];
                    int weight = button.Cabin?.Width ?? 100;
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new(weight, GridUnitType.Star) });
                    if (row.Length == 1 && weight < 100)
                        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new(100 - weight, GridUnitType.Star) });
                    var card = Widget(button, reading, group, Math.Max(group is "instrument" or "metric" ? 27 : 48,
                        cellHeight * scale * (button.Cabin?.Height ?? 100) / 100));
                    card.Margin = new Thickness(0, 0, i == row.Length - 1 ? 0 : 11 * scale, 0);
                    Grid.SetColumn(card, i);
                    grid.Children.Add(card);
                }
                panel.Children.Add(grid);
            }
        }
        FrameworkElement Widget(DeckButton button, TileReading? reading, string group, double minimum)
        {
            string label = button.Cabin?.LabelKey is { } key ? Resource(key) : button.Label;
            var art = button.Appearance(secondary && selectedSlot == button.Slot || reading?.Active == true);
            string tint = art.IconColor ?? "#62CBFF";
            string value = Caption(reading);
            var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var icon = MakeDeckIcon(art);
            if (group is "metric" or "instrument" or "speed" && button.Art.Icon is null && button.ActiveArt?.Icon is null)
                icon = null;
            if (icon is null && art.Asset is { } asset && board.Assets.Find(asset) is { } path)
                icon = MediaPreview(path, art, button.Slot == selectedSlot);
            if (icon is not null) icon.Width = icon.Height = Math.Max(18, (art.IconSize ?? 44) / 44d * (group == "system" ? 35 : 44) * scale);
            if (art.Content == "text") icon = null;
            if (group == "speed")
            {
                var dialFace = new Grid { Height = minimum * .61 };
                dialFace.Children.Add(new CabinGauge(reading?.Available == true ? reading.Value : null, tint));
                var dialTitle = Label(label.ToUpper(CultureInfo.CurrentUICulture), 19, "#8DAFC3");
                dialTitle.TextAlignment = TextAlignment.Center;
                dialTitle.Margin = new Thickness(0, 0, 0, minimum * .07);
                dialFace.Children.Add(dialTitle);
                if (icon is not null) { icon.HorizontalAlignment = HorizontalAlignment.Left; dialFace.Children.Add(icon); }
                body.Children.Add(dialFace);
                var speed = Label(value, 44, art.TextColor, true);
                speed.TextAlignment = TextAlignment.Center;
                body.Children.Add(speed);
                var range = Label("0–1700 m/s", 14, "#AFC2D2");
                range.TextAlignment = TextAlignment.Center;
                body.Children.Add(range);
            }
            else if (group is "metric" or "instrument")
            {
                if (group == "metric")
                {
                    var caption = new DockPanel();
                    if (icon is not null)
                    {
                        icon.Width = icon.Height = Math.Min(22 * scale, icon.Width);
                        icon.Margin = new Thickness(0, 0, 5, 0);
                        caption.Children.Add(icon);
                    }
                    caption.Children.Add(Label(label.ToUpper(CultureInfo.CurrentUICulture), 17, art.TextColor == "#E4F6FF" ? "#AFC2D2" : art.TextColor));
                    body.Children.Add(caption);
                    body.Children.Add(Label(value, 37, tint, true));
                }
                else
                {
                    var line = new DockPanel();
                    if (icon is not null)
                    {
                        icon.Width = icon.Height = Math.Min(26 * scale, icon.Width);
                        icon.Margin = new Thickness(0, 0, 5, 0);
                        line.Children.Add(icon);
                    }
                    var number = Label(value, 21, tint, true);
                    DockPanel.SetDock(number, Dock.Right);
                    line.Children.Add(number);
                    line.Children.Add(Label(label, 19, art.TextColor == "#E4F6FF" ? "#AFC2D2" : art.TextColor));
                    body.Children.Add(line);
                }
                if (group == "metric" || reading?.Unit == "%" || button.Tap.Any(a => a.Target == "boost"))
                {
                    var bar = new ProgressBar { Height = Math.Max(3, 6 * scale), Maximum = 100, Foreground = Brush(tint),
                        Background = Brush("#28465D"), Margin = new Thickness(0, 5, 0, 0),
                        Value = reading is { Available: true, Unit: "%", Value: double percent } ? Math.Clamp(percent, 0, 100) : 0,
                        Style = (Style)FindResource("UpdateProgressStyle") };
                    body.Children.Add(bar);
                }
            }
            else
            {
                var titleText = Label(label, (group == "atc" ? 24 : 20) * art.Size / 18d, art.TextColor, group == "atc");
                if (art.Content == "icon" && icon != null) titleText.Visibility = Visibility.Collapsed;
                titleText.TextAlignment = TextAlignment.Center;
                if (group == "system")
                {
                    if (icon is not null) body.Children.Add(icon);
                    body.Children.Add(titleText);
                    var stateLabel = Label(value, 15, art.StatusColor ?? (reading?.Active == true ? "#5AD6BB" : "#94A3B8"));
                    stateLabel.TextAlignment = TextAlignment.Center;
                    body.Children.Add(stateLabel);
                }
                else
                {
                    var row = new DockPanel();
                    if (icon is not null)
                    {
                        icon.Margin = new Thickness((group == "atc" ? 100 : 16) * scale, 0, 0, 0);
                        DockPanel.SetDock(icon, Dock.Left);
                        row.Children.Add(icon);
                    }
                    var captions = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    captions.Children.Add(titleText);
                    if (group == "atc" && icon is not null) captions.Margin = new Thickness(0, 0, 135 * scale, 0);
                    if (group == "command" && value != "—")
                    {
                        var statusText = Label(value, 14, art.StatusColor ?? (reading?.Active == true ? "#5AD6BB" : "#94A3B8"));
                        statusText.TextAlignment = TextAlignment.Center;
                        captions.Children.Add(statusText);
                    }
                    row.Children.Add(captions);
                    body.Children.Add(row);
                }
            }
            var card = new EditorKey(() => { selectedSlot = button.Slot; DrawProperties(); DrawCabin(); })
            {
                Child = body, MinHeight = minimum, Background = new LinearGradientBrush(
                    ((SolidColorBrush)Brush(art.Color)).Color, ((SolidColorBrush)Brush(art.Accent)).Color, 90),
                CornerRadius = new(10 * scale),
                Padding = new Thickness(12 * scale, 2, 12 * scale, 2), BorderThickness = new(1),
                BorderBrush = selectedSlot == button.Slot ? Brush("#62CBFF") : Brushes.Transparent,
                Focusable = true, AllowDrop = true
            };
            AutomationProperties.SetName(card, label);
            if (button.Tap.Any(step => !IntegrationSpec.IsDisplay(step.Kind) && !button.Allows(step)))
                card.ToolTip = Resource("CabinDenied");
            card.MouseLeftButtonDown += (_, e) => { dragOrigin = e.GetPosition(this); selectedSlot = button.Slot; DrawProperties(); };
            card.MouseLeftButtonUp += (_, _) => DrawCabin();
            card.KeyDown += (_, e) =>
            { if (e.Key is Key.Enter or Key.Space) { selectedSlot = button.Slot; DrawProperties(); e.Handled = true; } };
            card.MouseMove += (_, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed && selectedSlot == button.Slot &&
                    (e.GetPosition(this) - dragOrigin).Length > SystemParameters.MinimumHorizontalDragDistance)
                    DragDrop.DoDragDrop(card, new DataObject(DragFormat, button.Slot), DragDropEffects.Move);
            };
            card.DragOver += (_, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move :
                    e.Data.GetDataPresent(ActionDragFormat) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            card.Drop += (_, e) =>
            {
                if (e.Data.GetData(DragFormat) is int from) MoveCabin(from, button.Slot);
                if (e.Data.GetData(ActionDragFormat) is string kind &&
                    Catalog.SelectMany(g => g.Items).FirstOrDefault(a => a.Kind == kind) is { } entry)
                    PlaceAction(button.Slot, entry);
                e.Handled = true;
            };
            card.ContextMenu = Menu(EditOptions());
            card.ContextMenuOpening += (_, _) => { selectedSlot = button.Slot; DrawProperties(); };
            return card;
        }
    }

    private static string Caption(TileReading? reading) => reading switch
    {
        { Available: true, Value: double degrees, Unit: "°" } =>
            degrees.ToString("0.#", CultureInfo.CurrentCulture) + "° " + Direction(degrees),
        { Available: true, Value: double value } => value.ToString("#,##0.#", CultureInfo.CurrentCulture)
            + (reading.Unit is "%" or "°" ? "" : " ") + reading.Unit,
        { Available: true, Status: "NAV" or "SCM" } => reading.Status,
        { Available: true, Status: string status } => Resource("CabinState_" + status),
        { Available: true, Active: bool active } => Resource(active ? "CabinState_Active" : "CabinState_Inactive"),
        _ => "—"
    };

    private static string Direction(double degrees)
    {
        string west = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es" ? "O" : "W";
        string[] directions = ["N", "NE", "E", "SE", "S", "S" + west, west, "N" + west];
        return directions[((int)Math.Floor(degrees % 360 / 45 + .5) + 8) % 8];
    }

    private sealed class CabinGauge(double? value, string tint) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            double radius = Math.Min(ActualWidth * .417, ActualHeight - 14);
            if (radius <= 0) return;
            var center = new Point(ActualWidth / 2, radius + 8);
            Point At(double part) => new(center.X - radius * Math.Cos(Math.PI * part), center.Y - radius * Math.Sin(Math.PI * part));
            void Arc(double fraction, string color)
            {
                var path = new StreamGeometry();
                using (var context = path.Open())
                {
                    context.BeginFigure(At(0), false, false);
                    context.ArcTo(At(fraction), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
                }
                dc.DrawGeometry(null, new Pen(Brush(color), Math.Max(4, radius * .085))
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, path);
            }
            Arc(1, "#243C50");
            if (value is not double speed) return;
            double fraction = Math.Clamp(speed / 1700, 0, 1);
            if (fraction > 0) Arc(fraction, tint);
            dc.DrawLine(new Pen(Brush("#E4F6FF"), Math.Max(2, radius * .028)), center, At(fraction));
            dc.DrawEllipse(Brush(tint), null, center, radius * .05, radius * .05);
        }
    }
}
