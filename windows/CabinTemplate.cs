using System;
using System.Collections.Generic;
using System.Linq;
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
        ["gear"] = "gear", ["doors"] = "doors", ["locks"] = "locks", ["quantum"] = "quantum_state"
    };

    internal static string[] Telemetry => Metrics.Values.Distinct().ToArray();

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
                steps.Add(new("sc_action", target, Approved: false));
            }
            string icon = "cabin_" + id;
            string name = "Cabin_" + id;
            var art = new ButtonArt(color, color, "#E4F6FF", Icon: DeckIcons.All.ContainsKey(icon) ? icon : null,
                IconColor: id == "hull" ? "#5AD6BB" : "#62CBFF");
            buttons.Add(new(Guid.NewGuid(), buttons.Count, localize(name), art,
                group == "system" ? art with { Color = "#153342", Accent = "#153342" } : null,
                steps.ToArray(), [], Cabin: new(group, name)));
        }
    }
}
