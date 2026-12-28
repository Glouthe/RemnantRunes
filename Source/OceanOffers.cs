namespace RemnantRunes;

internal static class OceanOffers
{
    // Same 16x16 Atlas regions as GameHelper Atlas2, including negative grid coordinates.
    internal static (int X, int Y) Region(int x, int y) => (x >> 4, y >> 4);

    private static readonly Dictionary<string, string> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ExpeditionLogBook_Heath"] = "stars",
        ["ExpeditionLogBook_Basin"] = "oil",
        ["ExpeditionLogBook_Peninsula"] = "cliffs",
        ["ExpeditionLogBook_Wastes"] = "sulphite",
        ["ExpeditionLogBook_Tundra"] = "ice",
        ["ExpeditionLogBook_Digsite"] = "ruins",
        ["ExpeditionLogBook_Tropical"] = "wild",
        ["ExpeditionLogBook_Atoll"] = "pearls",
        ["ExpeditionLogBook_Prairie"] = "spirits",
        ["ExpeditionLogBook_Gully"] = "dry",
        ["ExpeditionLogBook_Reef"] = "strongboxes",
        ["MapUniqueCastaway"] = "gold",
        ["MapUniqueLake"] = "rings",
        ["MapUniqueMerchant03_Beach"] = "merchant",
        ["MapUniqueMerchant03_Raft"] = "merchant",
        ["MapUniqueMerchant03_Tropical"] = "merchant",
        ["MapUniqueUntaintedParadise"] = "xp",
        ["MapUberBoss_JadeCitadel"] = "chief",
        ["ExpeditionSubArea_OlrothBoss"] = "olroth",
        ["ExpeditionSubArea_UhtredBoss"] = "uhtred",
        ["ExpeditionSubArea_VoranaBoss"] = "vorana",
        ["ExpeditionSubArea_MedvedBoss"] = "medved",
    };
    private static readonly Dictionary<string, IslandRumour> Entries = IslandRumours.All.ToDictionary(entry => entry.Key);

    internal static IslandRumour? Resolve(string id) =>
        Keys.TryGetValue(id, out string? key) ? Entries.GetValueOrDefault(key) : null;

    // Multiple region nodes can correspond to the same hint. Keep the node count
    // separate from the rumour list the game chooses to expose.
    internal static (IslandRumour Entry, int Nodes)[] GroupRegion(IReadOnlyList<IslandRumour> offers, IslandOptions options)
        => offers.Where(options.Show).GroupBy(entry => entry.Key)
            .Select(group => (Entry: group.First(), Nodes: group.Count()))
            .OrderBy(row => Array.IndexOf(IslandRumours.Tiers, options.Tier(row.Entry))).ToArray();

    internal static IslandRumour? Best(IEnumerable<IslandRumour> offers, IslandOptions options)
    {
        IslandRumour? best = null;
        foreach (var entry in offers)
        {
            if (!options.Show(entry)) continue;
            if (best == null || Array.IndexOf(IslandRumours.Tiers, options.Tier(entry))
                < Array.IndexOf(IslandRumours.Tiers, options.Tier(best))) best = entry;
        }
        return best;
    }
}
