using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace RemnantRunes;

internal enum IslandKind { Grand, Unique, Boss }

internal sealed record IslandRumour(string Key, string Hint, string Island, string Reward, string Tier,
    IslandKind Kind, params string[] Aliases);

internal static class IslandRumours
{
    internal static readonly string[] Tiers = ["S+", "A", "B", "C", "D", "Hide"];

    internal static readonly IslandRumour[] All =
    [
        new("stars", "Fallen stars...", "Moor of Fallen Skies", "8-10 rune slots", "S+", IslandKind.Grand, "Falling stars"),
        new("oil", "Nothin' to drink...", "Stagnant Basin", "Oil derricks", "A", IslandKind.Grand, "Nothing to drink"),
        new("cliffs", "Endless cliffs...", "Craggy Peninsula", "Rarity + Rogue Exiles", "A", IslandKind.Grand),
        new("sulphite", "Sulphite!", "Scorched Cay", "Item rarity", "A", IslandKind.Grand, "Sulfite"),
        new("ice", "Cold as ice...", "Frigid Bluffs", "Classic Expedition drops", "A", IslandKind.Grand),
        new("ruins", "Unknown ruins...", "Exhumed Ruins", "3 Leylines: extra reveal if space", "B", IslandKind.Grand),
        new("wild", "Wild roaming free...", "Lush Isle", "XP + Beyond + hoards", "B", IslandKind.Grand, "Wild and free"),
        new("pearls", "Somethin' fishy...", "Barren Atoll", "Clams: pearl amulets", "B", IslandKind.Grand, "Something fishy"),
        new("spirits", "Warm but risky...", "Grazed Prairie", "Azmeri spirits", "D", IslandKind.Grand),
        new("dry", "It's dry at least...", "Sloughed Gully", "Bad layout / tough mobs", "D", IslandKind.Grand, "At least it’s dry", "Dry at least"),
        new("strongboxes", "Bleak and awful...", "Bleached Shoals", "Extra strongboxes", "D", IslandKind.Grand),
        new("gold", "All that glitters...", "Castaway", "Gold + buried treasure", "A", IslandKind.Unique),
        new("rings", "Reflective waters...", "The Fractured Lake", "Mirrored rares + ring bases", "A", IslandKind.Unique),
        new("merchant", "A good fellow...", "Moment of Zen", "Travelling merchant", "C", IslandKind.Unique),
        new("xp", "Almost paradise.", "Untainted Paradise", "XP only / no drops", "C", IslandKind.Unique),
        new("chief", "Crazed Chieftain...", "The Jade Isles", "Manoki / Rakiata's Flow", "S+", IslandKind.Boss),
        new("olroth", "Origin of the fall...", "Obscure Island", "Olroth / Shattered Triskelion", "A", IslandKind.Boss),
        new("uhtred", "Stardrinker...", "Secluded Temple", "Uhtred / Drained Mana Rune", "A", IslandKind.Boss),
        new("vorana", "The last to fall...", "Mournful Cliffside", "Vorana / Last to Fall", "B", IslandKind.Boss),
        new("medved", "End of the circle...", "Sprawling Jungle", "Medved / Fallen Seer", "B", IslandKind.Boss),
    ];

    private static readonly Dictionary<string, IslandRumour> ByHint = BuildIndex();
    private static readonly Regex Markup = new(@"<[^>]*>|\{[^\r\n{}]*?\|([^{}]*)\}", RegexOptions.Compiled);
    private static Dictionary<string, IslandRumour> BuildIndex()
    {
        var result = new Dictionary<string, IslandRumour>(StringComparer.Ordinal);
        foreach (var entry in All)
            foreach (string hint in entry.Aliases.Prepend(entry.Hint))
                result.Add(Key(hint), entry);
        return result;
    }

    private static string Key(string line)
    {
        var result = new StringBuilder(line.Length);
        foreach (char c in line)
            if (char.IsLetterOrDigit(c)) result.Append(char.ToLowerInvariant(c));
        return result.ToString();
    }

    // Match complete lines only. Boss names, map tooltips and chat fragments are not rumours.
    internal static IEnumerable<(IslandRumour Entry, int Row, int Count)> ReadLines(string label)
    {
        if (string.IsNullOrWhiteSpace(label) || label.Length > 1024) yield break;
        string[] lines = Markup.Replace(label.Replace("<br>", "\n", StringComparison.OrdinalIgnoreCase), "$1").Replace("\\n", "\n").Trim().Split('\n');
        for (int row = 0; row < lines.Length; row++)
        {
            string hint = lines[row].Trim();
            if (hint.Length == 0) continue;
            int colon = hint.IndexOf(':');
            if (colon >= 0 && Key(hint[..colon]) is "islandrumours" or "islandrumors" or "rumour" or "rumor" or "rumours" or "rumors")
                hint = hint[(colon + 1)..];
            // Rumours can be prefixed with a pin number or styled as [id|display text].
            hint = hint.TrimStart(' ', '#', '0', '1', '2', '3', '4', '5', '.', ')', '-', '•', ':');
            int pipe = hint.LastIndexOf('|');
            if (pipe >= 0 && hint.StartsWith('[') && hint.EndsWith(']')) hint = hint[(pipe + 1)..^1];
            if (ByHint.TryGetValue(Key(hint), out var entry))
                yield return (entry, row, lines.Length);
        }
    }
}

public sealed class IslandOptions
{
    public bool Enabled = true;
    public bool Trace;
    public bool GlowShips = true;
    public bool ShipPreview = true;
    public bool ShowIsland = true;
    public bool ShowReward = true;
    public bool Compact;
    public bool ShowGrand = true, ShowUnique = true, ShowBoss = true;
    public bool OnlyTop;
    public int Focus;
    public int Side;
    public int Gap = 14;
    public int OffsetY;
    public Dictionary<string, string> Overrides = [];

    internal string Tier(IslandRumour entry) => Overrides.GetValueOrDefault(entry.Key, entry.Tier);
    internal bool Show(IslandRumour entry)
    {
        string tier = Tier(entry);
        if (!Enabled || tier == "Hide" || (OnlyTop && tier is not ("S+" or "A"))) return false;
        if (entry.Kind switch { IslandKind.Grand => !ShowGrand, IslandKind.Unique => !ShowUnique, _ => !ShowBoss }) return false;
        return Focus switch
        {
            1 => entry.Kind == IslandKind.Grand,
            2 => entry.Kind == IslandKind.Boss,
            4 => entry.Key is "stars" or "ruins" or "ice",
            3 => entry.Key is "gold" or "xp" or "wild",
            _ => true
        };
    }

    internal string Label(IslandRumour entry)
    {
        var label = Tier(entry);
        if (ShowIsland && !Compact) label += "  " + entry.Island;
        if (ShowReward) label += "  |  " + entry.Reward;
        return label;
    }

    internal void Normalize()
    {
        Overrides ??= [];
        foreach (string key in Overrides.Keys.ToArray())
            if (IslandRumours.All.All(e => e.Key != key) || !IslandRumours.Tiers.Contains(Overrides[key])) Overrides.Remove(key);
        Focus = Math.Clamp(Focus, 0, 4);
        Side = Math.Clamp(Side, 0, 3);
        Gap = Math.Clamp(Gap, 0, 100);
        OffsetY = Math.Clamp(OffsetY, -120, 120);
    }
}

internal static class RumourLayout
{
    // Keep badges out of the native pin targets and avoid drawing two hints in the same place.
    internal static Vector2? Place(Vector2 origin, Vector2 box, Vector2 label, Vector2 display,
        IReadOnlyList<(Vector2 Top, Vector2 Bottom)> occupied, IslandOptions options)
    {
        if (!float.IsFinite(origin.X + origin.Y + box.X + box.Y + label.X + label.Y + display.X + display.Y) || box.X <= 0 || box.Y <= 0
            || origin.X + box.X < 0 || origin.X > display.X || origin.Y + box.Y < 0 || origin.Y > display.Y
            || label.X + 12 > display.X || label.Y + 10 > display.Y) return null;
        float y = origin.Y + (box.Y - label.Y) / 2;
        Vector2 left = new(origin.X - options.Gap - label.X, y);
        Vector2 right = new(origin.X + box.X + options.Gap, y);
        Vector2 above = new(Math.Clamp(origin.X, 6, display.X - label.X - 6), origin.Y - label.Y - options.Gap);
        Vector2 below = new(above.X, origin.Y + box.Y + options.Gap);
        bool preferLeft = options.Side == 1 || (options.Side == 0 && origin.X >= display.X - origin.X - box.X);
        Span<Vector2> choices = [preferLeft ? left : right, preferLeft ? right : left, above, below];
        if (options.Side == 3) (choices[0], choices[2]) = (above, choices[0]);
        foreach (var anchor in choices)
        {
            if (anchor.X < 6 || anchor.X + label.X > display.X - 6) continue;
            for (int i = 0; i <= occupied.Count; i++)
            {
                Vector2 point = anchor + new Vector2(0, options.OffsetY + i * (label.Y + 6));
                if (point.Y < 5 || point.Y + label.Y > display.Y - 5) continue;
                if (point.X < origin.X + box.X && point.X + label.X > origin.X
                    && point.Y < origin.Y + box.Y && point.Y + label.Y > origin.Y) continue;
                if (occupied.Any(old => point.X < old.Bottom.X + 10 && point.X + label.X + 10 > old.Top.X
                    && point.Y < old.Bottom.Y + 5 && point.Y + label.Y + 5 > old.Top.Y)) continue;
                return point;
            }
        }
        return null;
    }
}
