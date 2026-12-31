using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace WolfDeck;

internal static class CabinTemplate
{
    private static readonly Dictionary<string, string> Metrics = new()
    {
        ["hydrogen"] = "fuel", ["quantumFuel"] = "quantum", ["hull"] = "hull", ["speed"] = "speed",
        ["altitude"] = "altitude", ["heading"] = "heading", ["master"] = "master", ["boost"] = "boost",
        ["power"] = "power", ["engines"] = "engines", ["shields"] = "shields_power",
        ["lights"] = "lights", ["weapons"] = "weapons", ["vtol"] = "vtol",
        ["gear"] = "gear", ["doors"] = "doors", ["locks"] = "locks", ["masterCommand"] = "master"
    };

    internal static string[] Telemetry => [.. Metrics.Values.Distinct(), "quantum_state"];

    internal static DeckButton[] Create(Func<string, string> localize)
    {
        using var source = typeof(CabinTemplate).Assembly.GetManifestResourceStream("WolfDeck.Cabin.json")!;
        using var document = JsonDocument.Parse(source);
        var root = document.RootElement;
        var buttons = new List<DeckButton>();
        foreach (var item in root.GetProperty("metrics").EnumerateArray()) Add(item, "metric", "#112536");
        foreach (var item in root.GetProperty("systems").EnumerateArray()) Add(item, "system", "#142536");
        Add(root.GetProperty("atc"), "atc", "#17394F");
        foreach (var item in root.GetProperty("instruments").EnumerateArray())
            Add(item, item.GetProperty("id").GetString() == "speed" ? "speed" : "instrument", "#0B1420");
        foreach (var item in root.GetProperty("commands").EnumerateArray()) Add(item, "command", "#112638");
        return buttons.ToArray();

        void Add(JsonElement item, string group, string color)
        {
            string id = item.GetProperty("id").GetString()!;
            var steps = new List<BoardAction>();
            if (Metrics.TryGetValue(id, out string? metric)) steps.Add(new("sc_metric", metric));
            if (item.TryGetProperty("action", out var action))
            {
                string target = action.GetString()!;
                if (!StarActionChoice.Labels.ContainsKey(target))
                    throw new InvalidOperationException("The cockpit references an unknown official action.");
                steps.Add(new("sc_action", target, Approved: true));
            }
            string icon = "cabin_" + (item.TryGetProperty("icon", out var iconOverride) ? iconOverride.GetString() : id);
            string name = "Cabin_" + id;
            var art = new ButtonArt(color, color, "#E4F6FF", Icon: DeckIcons.All.ContainsKey(icon) ? icon : null,
                IconColor: id == "hull" ? "#5AD6BB" : "#62CBFF");
            var button = new DeckButton(Guid.NewGuid(), buttons.Count, localize(name), art,
                group == "system" ? art with { Color = "#153342", Accent = "#153342" } : null,
                steps.ToArray(), [], Cabin: new(group, name));
            buttons.Add(button with { Defaults = Describe(id, button) });
        }
    }

    private static string Fingerprint<T>(T value) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(value, BoardStore.Json)));

    private static string Content(DeckButton button) => Fingerprint(new
    {
        Caption = button.Cabin?.LabelKey ?? button.Label,
        Tap = button.Tap.Select(a => new { a.Kind, a.Target, a.Momentary }),
        Hold = button.Hold.Select(a => new { a.Kind, a.Target, a.Momentary })
    });

    private static string Appearance(DeckButton button) => Fingerprint(new { button.Art, button.ActiveArt, button.AutoIcon });

    private static CabinDefaults Describe(string id, DeckButton button) => new(id, Content(button), Appearance(button));

    internal static DeckButton RefreshStock(DeckButton button, DeckButton stock)
    {
        var current = stock.Defaults!;
        if (button.Defaults is not { } previous)
        {
            if (button.Cabin?.LabelKey != stock.Cabin?.LabelKey || Content(button) != current.Content) return button;
            return button with { Defaults = current with
                { Appearance = Appearance(button) == current.Appearance ? current.Appearance : null } };
        }

        if (previous == current) return button;
        var next = button;
        if (previous.Content != current.Content && Content(button) == previous.Content)
        {
            next = next with
            {
                Label = stock.Label,
                Cabin = next.Cabin! with { LabelKey = stock.Cabin!.LabelKey },
                Tap = CarryPermissions(button.Tap, stock.Tap),
                Hold = CarryPermissions(button.Hold, stock.Hold)
            };
        }
        bool updateAppearance = previous.Appearance != current.Appearance && previous.Appearance == Appearance(button);
        if (updateAppearance)
            next = next with { Art = stock.Art, ActiveArt = stock.ActiveArt, AutoIcon = stock.AutoIcon };
        return next with
        {
            Defaults = previous with
            {
                Content = Content(next) == current.Content ? current.Content : previous.Content,
                Appearance = updateAppearance ? current.Appearance : previous.Appearance
            }
        };

        BoardAction[] CarryPermissions(BoardAction[] old, BoardAction[] replacement) => replacement.Select((a, i) =>
        {
            if (IntegrationSpec.IsDisplay(a.Kind)) return a;
            var match = old.FirstOrDefault(b => b.Kind == a.Kind && b.Target == a.Target);
            if (match is null && i < old.Length && old[i].Kind == a.Kind) match = old[i];
            return a with { Approved = match is not null && button.Allows(match) };
        }).ToArray();
    }

    internal static void UpdateStockControls(BoardStore store, Func<string, string> localize) => store.Update(document =>
    {
        var stocks = Create(localize).ToDictionary(b => b.Defaults!.Id, StringComparer.Ordinal);
        static bool IsOriginal(DeckButton button) =>
            button.Cabin is { Group: "command", LabelKey: "Cabin_quantum" } &&
            button.Tap is [{ Kind: "sc_metric", Target: "quantum_state" },
                           { Kind: "sc_action", Target: "v_toggle_qdrive_engagement" or "v_master_mode_cycle" }] &&
            button.Hold.Length == 0;

        DeckButton Replace(DeckButton button)
        {
            if (button.Cabin is not { } widget) return button;
            if (IsOriginal(button))
                button = button with
                {
                    Label = localize("Cabin_masterCommand"),
                    Cabin = widget with { LabelKey = "Cabin_masterCommand" },
                    Tap = [button.Tap[0] with { Target = "master" },
                           button.Tap[1] with { Target = "v_master_mode_cycle" }]
                };
            string? id = button.Defaults?.Id ??
                (button.Cabin!.LabelKey is { } key && key.StartsWith("Cabin_", StringComparison.Ordinal) ? key[6..] : null);
            return id is not null && stocks.TryGetValue(id, out var stock) ? RefreshStock(button, stock) : button;
        }

        bool changed = false;
        DeckButton[] ReplaceButtons(DeckButton[] buttons)
        {
            var result = buttons.Select(Replace).ToArray();
            if (result.SequenceEqual(buttons)) return buttons;
            changed = true;
            return result;
        }
        var profiles = document.Profiles.Select(profile => profile with
        {
            Pages = profile.Pages.Select(page => page with
            {
                Buttons = page.IsCabin ? ReplaceButtons(page.Buttons) : page.Buttons,
                AlternateButtons = !page.IsCabin && page.AlternateButtons is { } alternate
                    ? ReplaceButtons(alternate) : page.AlternateButtons
            }).ToArray()
        }).ToArray();
        return changed ? document with { Profiles = profiles } : document;
    });
}
