using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WolfDeck;

internal sealed record BoardAction(string Kind, string Target, bool? Approved = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Momentary = false)
{
    internal static bool HasFixedTarget(string kind) =>
        kind is "obs_record_start" or "obs_record_stop" or "obs_stream_start" or "obs_stream_stop";

    internal bool IsConfigured => !IntegrationSpec.IsDisplay(Kind) &&
        (Target.Length != 0 || HasFixedTarget(Kind));

    internal BoardAction WithLocalApproval() => this with { Approved = IsConfigured };
}
internal sealed record ButtonArt(string Color = "#14283C", string Accent = "#102235", string TextColor = "#E5F4FF",
    string Font = "sans-serif", int Size = 18, string TextPosition = "center", string Fit = "fit", int Scale = 100,
    int X = 0, int Y = 0, string? Asset = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Icon = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IconColor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? IconSize = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Content = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool AssetIcon = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StatusColor = null);
internal sealed record DeckButton(Guid Id, int Slot, string Label, ButtonArt Art, ButtonArt? ActiveArt,
    BoardAction[] Tap, BoardAction[] Hold, bool Enabled = false, string? AutoIcon = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CabinWidget? Cabin = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CabinDefaults? Defaults = null)
{
    internal bool Allows(BoardAction action) => action.Approved ?? Enabled;
    internal BoardAction? MomentaryAction => Tap is [{ Kind: "key", Momentary: true } action] &&
        Hold.Length == 0 && Allows(action) && KeyChord.TryParse(action.Target, out var transitions) &&
        KeyChord.CanHold(transitions) ? action : null;
    internal ButtonArt Appearance(bool active)
    {
        var art = active ? ActiveArt ?? Art : Art;
        if (art.Asset is not null) return art with { AssetIcon = false };
        if (art.Icon is not null) return art;
        if (AutoIcon is not null) return art with { Asset = AutoIcon, AssetIcon = true };
        if (Cabin?.Group is "metric" or "instrument" or "speed") return art;
        return art with { Icon = DefaultIcon(Tap.FirstOrDefault() ?? Hold.FirstOrDefault()) };
    }

    private static string? DefaultIcon(BoardAction? action) => action?.Kind switch
    {
        "app" => "app", "folder" => "folder", "file" => "file", "web" => "web", "key" => "keyboard",
        "page" or "profile" => "home", "media" => action.Target switch { "stop" => "stop", "next" => "next", _ => "play" },
        "volume" => action.Target switch { "up" => "volume_up", "down" => "volume_down", "mute" => "mute", _ => "volume" },
        "monitor" => action.Target switch { "cpu" => "chip", "gpu" => "gpu", "ram" => "ram", "temp" => "temperature", _ => "gauge" },
        "sc_metric" => action.Target switch { "fuel" => "fuel", "shields" => "shield", "speed" => "gauge", _ => "radar" },
        "sc_action" => action.Target switch
        {
            "v_retract_landing_system" => "landing_gear_up",
            var x when x.Contains("landing", StringComparison.Ordinal) => "landing",
            "v_vtol_off" or "v_vtol_on" or "v_vtol_toggle" => "vtol",
            "v_toggle_all_doorlocks" or "v_toggle_all_portlocks" => "doors_lock_toggle",
            var x when x.Contains("light", StringComparison.Ordinal) => "lights",
            var x when x.Contains("door", StringComparison.Ordinal) || x.Contains("_ports", StringComparison.Ordinal) => x switch
            {
                var name when name.StartsWith("v_toggle", StringComparison.Ordinal) => "door",
                var name when name.Contains("unlock", StringComparison.Ordinal) => "door_unlocked",
                var name when name.Contains("lock", StringComparison.Ordinal) => "door_locked",
                var name when name.Contains("open", StringComparison.Ordinal) => "door_open",
                var name when name.Contains("close", StringComparison.Ordinal) => "door_closed",
                _ => "door"
            },
            var x when x.Contains("shield", StringComparison.Ordinal) => "shield",
            var x when x.Contains("power", StringComparison.Ordinal) => "star_citizen_power",
            var x when x.Contains("engine", StringComparison.Ordinal) => "engine",
            var x when x.Contains("target", StringComparison.Ordinal) => "target",
            var x when x.Contains("radar", StringComparison.Ordinal) || x.Contains("ping", StringComparison.Ordinal) => "radar",
            var x when x.Contains("quantum", StringComparison.Ordinal) || x.Contains("qdrive", StringComparison.Ordinal) => "quantum",
            var x when x.Contains("helmet", StringComparison.OrdinalIgnoreCase) => "helmet",
            _ => "rocket"
        },
        "obs_scene" => "scene", "obs_record_start" or "obs_record_stop" => "record",
        "obs_stream_start" or "obs_stream_stop" => "broadcast", "obs_mic" => "mic", "obs_audio" => "volume", "obs_source" => "layers",
        _ => null
    };

    internal DeckButton WithoutApprovals() => this with
    {
        Enabled = false, Defaults = null, Tap = Tap.Select(a => a with { Approved = null }).ToArray(),
        Hold = Hold.Select(a => a with { Approved = null }).ToArray()
    };
}
internal sealed record CabinWidget(string Group, string? LabelKey = null, int Height = 100, int Width = 100);
internal sealed record CabinDefaults(string Id, string Content, string? Appearance);
internal sealed record DeckPage(Guid Id, string Name, Guid? Parent, DeckButton[] Buttons,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsCabin = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DeckButton[]? AlternateButtons = null)
{
    [JsonIgnore] internal IEnumerable<DeckButton> AllButtons => Buttons.Concat(AlternateButtons ?? []);
}
internal sealed record DeckProfile(Guid Id, string Name, int Rows, int Columns, int Gap, string ForegroundApp,
    DeckPage[] Pages, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Rectangular = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Automatic = false)
{
    internal int SlotCount => Automatic ? 48 : Rows * Columns;
}
internal sealed record DeckAssignment(Guid Device, Guid Profile);
internal sealed record DeckDocument(int Version, DeckProfile[] Profiles, DeckAssignment[] Assignments,
    Dictionary<Guid, string>? DeviceNames = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DefaultProfile = null)
{
    internal Guid ProfileFor(Guid device) =>
        Assignments.FirstOrDefault(a => a.Device == device)?.Profile ?? DefaultProfile ?? Profiles[0].Id;
}

internal sealed class BoardStore
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 16, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    internal const int MaxBytes = 2 * 1024 * 1024;
    private static readonly Regex Color = new("^#[0-9a-fA-F]{6}([0-9a-fA-F]{2})?$");
    private readonly object gate = new();
    private readonly string file;
    private DeckDocument current;
    private long revision = 1;

    internal BoardStore(string directory)
    {
        Directory.CreateDirectory(directory);
        file = Path.Combine(directory, "board-v1.json");
        current = File.Exists(file) ? Read<DeckDocument>(file) :
            new DeckDocument(1, [NewProfile("WolfDeck", "Inicio / Home")], []);
        Validate(current);
    }

    internal static DeckProfile NewProfile(string name, string home) =>
        new(Guid.NewGuid(), name, 3, 4, 10, "", [new(Guid.NewGuid(), home, null, [])]);

    internal (DeckDocument Document, long Revision) Snapshot()
    {
        lock (gate) return (current, revision);
    }

    internal void EnableLegacyLocalActions() => Update(document =>
    {
        // Imports clear Approved to null. A false value was written by the old local editor.
        bool NeedsApproval(BoardAction action) => action.Approved == false && action.IsConfigured;
        if (!document.Profiles.SelectMany(p => p.Pages).SelectMany(p => p.AllButtons)
            .SelectMany(b => b.Tap.Concat(b.Hold)).Any(NeedsApproval))
            return document;

        DeckButton[] Enable(DeckButton[] buttons) => buttons.Select(button => button with
        {
            Tap = button.Tap.Select(a => NeedsApproval(a) ? a.WithLocalApproval() : a).ToArray(),
            Hold = button.Hold.Select(a => NeedsApproval(a) ? a.WithLocalApproval() : a).ToArray()
        }).ToArray();

        return document with
        {
            Profiles = document.Profiles.Select(profile => profile with
            {
                Pages = profile.Pages.Select(page => page with
                {
                    Buttons = Enable(page.Buttons),
                    AlternateButtons = page.AlternateButtons is { } alternate ? Enable(alternate) : null
                }).ToArray()
            }).ToArray()
        };
    });

    internal void Update(Func<DeckDocument, DeckDocument> edit)
    {
        lock (gate)
        {
            var next = edit(current);
            if (ReferenceEquals(next, current)) return;
            Validate(next);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(next, Json);
            if (bytes.Length > MaxBytes) throw new InvalidDataException("Profile store is too large.");
            var pending = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(pending, file, overwrite: true);
            }
            finally { File.Delete(pending); }
            current = next;
            revision++;
        }
    }

    internal void SelectProfile(Guid device, Guid profile) => Update(document =>
    {
        if (device == Guid.Empty)
            return (document.DefaultProfile ?? document.Profiles[0].Id) == profile ? document
                : document with { DefaultProfile = profile };
        if (document.Assignments.Any(a => a.Device == device && a.Profile == profile)) return document;
        return document with
        {
            Assignments = [.. document.Assignments.Where(a => a.Device != device), new(device, profile)]
        };
    });

    internal static T Read<T>(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length is <= 0 or > MaxBytes) throw new InvalidDataException("Invalid document size.");
        var data = new byte[(int)stream.Length];
        stream.ReadExactly(data);
        return JsonSerializer.Deserialize<T>(data, Json) ?? throw new InvalidDataException("Invalid document.");
    }

    internal static void Validate(DeckDocument document)
    {
        if (document.Version != 1 || document.Profiles is not { Length: >= 1 and <= 16 } ||
            document.Assignments is not { Length: <= 128 } || !Unique(document.Profiles.Select(p => p.Id)) ||
            !Unique(document.Assignments.Select(a => a.Device)) ||
            (document.DefaultProfile is Guid defaultProfile && !document.Profiles.Any(p => p.Id == defaultProfile)) ||
            (document.DeviceNames is { } names && (names.Count > 128 ||
                names.Any(x => x.Key == Guid.Empty || !Text(x.Value, 60)))) ||
            document.Assignments.Any(a => !document.Profiles.Any(p => p.Id == a.Profile)))
            throw new InvalidDataException("Invalid board store or device assignments.");
        foreach (var profile in document.Profiles) ValidateProfile(profile);
    }

    internal static void ValidateProfile(DeckProfile p)
    {
        if (p.Id == Guid.Empty || !Text(p.Name, 60) || p.Rows is < 1 or > 8 ||
            p.Columns is < 1 or > 8 || p.Rows * p.Columns > 48 || p.Gap is < 0 or > 24 ||
            !Text(p.ForegroundApp, 80) || p.Pages is not { Length: >= 1 and <= 24 } ||
            p.Pages[0].Parent != null || !Unique(p.Pages.Select(x => x.Id)))
            throw new InvalidDataException("Invalid profile or grid.");
        var known = new HashSet<Guid>();
        foreach (var page in p.Pages)
        {
            if (!Text(page.Name, 60) || page.Parent is Guid parent && !known.Contains(parent))
                throw new InvalidDataException("Invalid page or folder.");
            known.Add(page.Id);
            ValidateButtons(page.Buttons, page.IsCabin);
            if (page.AlternateButtons is { } alternate) ValidateButtons(alternate, !page.IsCabin);
        }

        void ValidateButtons(DeckButton[] buttons, bool cabin)
        {
            if (buttons is not { Length: <= 48 } || !Unique(buttons.Select(b => b.Id)) ||
                buttons.Select(b => b.Slot).Distinct().Count() != buttons.Length)
                throw new InvalidDataException("Invalid page buttons.");
            foreach (var b in buttons)
            {
                if (b.Slot < 0 || b.Slot >= (cabin ? 48 : p.SlotCount) || !Text(b.Label, 60) || !Art(b.Art) ||
                    b.ActiveArt is not null && !Art(b.ActiveArt) || !Actions(b.Tap) || !Actions(b.Hold) ||
                    b.Cabin is { } widget && (widget.Group is not ("metric" or "system" or "atc" or "speed" or "instrument" or "command") ||
                        widget.Height is < 75 or > 180 || widget.Width is < 75 or > 180 ||
                        widget.LabelKey is not null && !Text(widget.LabelKey, 45)) ||
                    b.Defaults is { } defaults && (b.Cabin is null ||
                        defaults.Id is not { Length: > 0 and <= 32 } || !defaults.Id.All(char.IsAsciiLetterOrDigit) ||
                        !IsFingerprint(defaults.Content) || defaults.Appearance is not null && !IsFingerprint(defaults.Appearance)) ||
                    b.AutoIcon is not null && !BoardAssets.ValidId(b.AutoIcon))
                    throw new InvalidDataException("Invalid button or action.");
            }
        }
    }

    private static bool Unique(IEnumerable<Guid> ids)
    {
        var set = new HashSet<Guid>();
        return ids.All(id => id != Guid.Empty && set.Add(id));
    }

    private static bool Text(string? text, int limit) =>
        text is not null && text.Length <= limit && text.All(c => !char.IsControl(c));

    private static bool IsFingerprint(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static bool Art(ButtonArt? a) => a is not null &&
        new[] { a.Color, a.Accent, a.TextColor }.All(c => c is not null && Color.IsMatch(c)) &&
        a.Font is "sans-serif" or "serif" or "monospace" && a.Size is >= 10 and <= 42 &&
        a.TextPosition is "top" or "center" or "bottom" && a.Fit is "fit" or "crop" &&
        a.Scale is >= 50 and <= 200 && a.X is >= -100 and <= 100 && a.Y is >= -100 and <= 100 &&
        (a.Asset is null || BoardAssets.ValidId(a.Asset)) &&
        (a.Icon is null || a.Icon is { Length: > 0 and <= 32 } && a.Icon.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) &&
        (a.IconColor is null || Color.IsMatch(a.IconColor)) && (a.StatusColor is null || Color.IsMatch(a.StatusColor)) &&
        (a.IconSize is null or >= 20 and <= 65) &&
        (a.Content is null or "icon" or "text");

    private static bool Actions(BoardAction[]? actions) => actions is { Length: <= 12 } && actions.All(a =>
        a != null && (a.Kind is "app" or "file" or "folder" or "web" or "key" or "media" or "volume"
            or "page" or "profile" or "delay" || IntegrationSpec.Supports(a.Kind)) &&
        (!a.Momentary || a.Kind == "key") && Text(a.Target, a.Kind == "key" ? KeyChord.MaxTargetLength : 300));
}
