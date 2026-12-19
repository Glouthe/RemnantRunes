namespace RemnantRunes;

public enum RuneTier { SS, S, A, B, C, Hidden }

internal sealed record RuneDefinition(string Id, string Name, string Icon, RuneTier Tier);

internal static class RuneCatalog
{
    // IDs and Remnant icon names verified against the local Expedition2Runes table.
    internal static readonly RuneDefinition[] All =
    [
        Blue("Fire"), Blue("Cold"), Blue("Lightning"), Blue("Tempest"), Blue("Momentum"),
        Blue("Bloodletting"), Blue("Stone"), Blue("Adaptive"), Blue("Arcane"), Blue("Toxic"),
        Blue("Electrocuting"), Blue("Protective"), Blue("Cyclonic"), Blue("Vision"), Blue("Tidal"),
        new("Rebirth", "Rebirth", "RemnantRuneRebirth", RuneTier.A),
        Blue("Prismatic"), new("Gasp", "Volcanic", "RemnantRuneGasp", RuneTier.C),
        Blue("Moon"), Blue("Celestial"),
        new("Opulent", "Opulent", "RemnantRuneOpulent", RuneTier.SS),
        new("Rage", "Rage", "RemnantRuneEnrage", RuneTier.C), Blue("Wisdom"),
        Rare("Sky", RuneTier.C), Rare("Earth", RuneTier.C), Rare("Life"), Rare("Bond", RuneTier.S),
        Rare("Ward", RuneTier.C), Rare("Soul"), Rare("Death", RuneTier.S), Rare("Oath", RuneTier.S),
        Rare("Time", RuneTier.A), Rare("Power", RuneTier.S),
        new("Bait", "Bait", "RemnantRareRunePower", RuneTier.Hidden)
    ];

    private static readonly Dictionary<string, RuneDefinition> ById =
        All.ToDictionary(rune => rune.Id, StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, RuneDefinition> ByIcon =
        All.Where(rune => rune.Id != "Bait").ToDictionary(rune => rune.Icon, StringComparer.OrdinalIgnoreCase);

    private static RuneDefinition Blue(string id) => new(id, id, "RemnantRune" + id, RuneTier.C);
    private static RuneDefinition Rare(string id, RuneTier tier = RuneTier.B) => new(id, id, "RemnantRareRune" + id, tier);

    internal static RuneDefinition? FromId(string id) => ById.GetValueOrDefault(id);
    internal static RuneDefinition? FromIcon(string icon) => ByIcon.GetValueOrDefault(icon);

}
