using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace WolfDeck;

internal enum StarActionTab { All, Character, Ships }

internal sealed record StarActionChoice(string Name, string Category, string Friendly)
{
    public string Label => string.IsNullOrEmpty(Category) ? $"{Name} — {Friendly}" : $"{Name} · {Category} — {Friendly}";
    internal static IReadOnlyDictionary<string, (string Spanish, string English)> Labels { get; } = LoadLabels();

    internal static StarActionChoice Create(string name, string category, Func<string, string> resource)
    {
        if (!Labels.TryGetValue(name, out var label)) return new(name, category, resource("EditorStarUntranslated"));
        return new(name, category, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es" ? label.Spanish : label.English);
    }

    internal bool InTab(StarActionTab tab) => tab switch
    {
        StarActionTab.All => true,
        StarActionTab.Character => Category == "player" || Category.StartsWith("player_", StringComparison.Ordinal),
        StarActionTab.Ships => Category.StartsWith("spaceship_", StringComparison.Ordinal) ||
            Category is "lights_controller" or "seat_general",
        _ => false
    };

    internal static IEnumerable<StarActionChoice> Filter(IEnumerable<StarActionChoice> choices,
        StarActionTab tab, string query, bool restrictSearch) =>
        choices.Where(item => (string.IsNullOrWhiteSpace(query) || restrictSearch ? item.InTab(tab) : true)
            && item.Matches(query));

    private static Dictionary<string, (string Spanish, string English)> LoadLabels()
    {
        using var reader = new StreamReader(typeof(StarActionChoice).Assembly.GetManifestResourceStream("WolfDeck.StarActionLabels.txt")
            ?? throw new InvalidDataException("Missing Star Citizen labels."));
        var result = new Dictionary<string, (string Spanish, string English)>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split('|');
            if (parts.Length != 3 || parts.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("Invalid Star Citizen label.");
            result.Add(parts[0], (parts[1], parts[2]));
        }
        return result;
    }

    internal bool Matches(string query)
    {
        var comparison = CultureInfo.CurrentUICulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        return query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(word => comparison.IndexOf(Label, word, options) >= 0);
    }
}
