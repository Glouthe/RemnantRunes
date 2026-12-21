using System.Text.Json;

namespace RemnantRunes;

internal sealed record RecipeData(string Name, int Level, int MaxLevel, string[] Icons);
internal sealed record RecipeFamily(string SeedId, int SeedIndex, int MaxSlots, string[] RecipeNames);
internal sealed record Runeshape(string Name, int Level, int MaxLevel, RuneDefinition[] Runes);
internal sealed record RecipeOption(Runeshape Recipe, RuneDefinition[] Propagated, int Weight);
internal sealed record RemnantPlan(bool Resolved, RecipeOption[] Available, RecipeOption[] Preferred, bool Estimated = false)
{
    internal static readonly RemnantPlan Unresolved = new(false, [], []);
}

internal static class RuneshapePlanner
{
    // Ordered rewards: PoE2DB. Seed position and family membership: CraftyXII's observed recipe families.
    internal static readonly Runeshape[] Recipes = Read<RecipeData>("RuneshapeRecipes.json")
        .Select(row => new Runeshape(row.Name, row.Level, row.MaxLevel,
            row.Icons.Select(icon => RuneCatalog.FromIcon(icon) ?? throw new InvalidDataException(icon)).ToArray())).ToArray();
    private static readonly RecipeFamily[] Families = Read<RecipeFamily>("RuneshapeFamilies.json");
    internal static int FamilyCount => Families.Length;

    private static T[] Read<T>(string name)
    {
        using var stream = typeof(RuneshapePlanner).Assembly.GetManifestResourceStream("RemnantRunes." + name)
            ?? throw new InvalidDataException($"Missing embedded recipe data: {name}");
        return JsonSerializer.Deserialize<T[]>(stream) ?? throw new InvalidDataException(name);
    }

    internal static RemnantPlan Plan(RemnantBar bar, int areaLevel, RemnantRuneSettings settings)
    {
        if (bar.Sockets.Any(socket => socket.Unresolved) || !bar.Sockets.Any(socket => socket.Propagates))
            return RemnantPlan.Unresolved;
        var filled = bar.Sockets.Select((socket, index) => (socket, index)).Where(pair => pair.socket.Rune != null).ToArray();
        if (filled.Length == 0 || areaLevel <= 0) return RemnantPlan.Unresolved;

        var matchingFamilies = Families.Where(family => bar.Sockets.Count <= family.MaxSlots
            && filled.Any(pair => pair.index == family.SeedIndex && pair.socket.Rune!.Id == family.SeedId)).ToArray();
        var candidates = Recipes.Where(recipe => areaLevel >= recipe.Level && areaLevel <= recipe.MaxLevel
            && recipe.Runes.Length <= bar.Sockets.Count).ToArray();
        if (candidates.Length == 0) return RemnantPlan.Unresolved;
        var familyOptions = matchingFamilies.Select(family => candidates.Where(recipe => family.SeedIndex < recipe.Runes.Length
                && recipe.Runes[family.SeedIndex].Id == family.SeedId
                && family.RecipeNames.Contains(recipe.Name, StringComparer.OrdinalIgnoreCase)).ToArray()).Where(group => group.Length > 0).ToArray();
        if (filled.Length > 1)
        {
            var compatible = familyOptions.Where(group => group.Any(recipe => MatchesSockets(bar, recipe.Runes))).ToArray();
            if (compatible.Length > 0) familyOptions = compatible;
        }
        if (familyOptions.Length == 0)
            return Estimate(candidates.Where(recipe => MatchesSockets(bar, recipe.Runes)).ToArray(), bar, settings);
        var available = familyOptions[0].Where(recipe => familyOptions.All(group => group.Contains(recipe)))
            .Select(recipe => CreateOption(bar, recipe, settings)).ToArray();
        // A seed can be shared by different families. Only a recipe common to every plausible family is safe to predict.
        bool resolved = available.Length > 0 && familyOptions.All(group => group.Length == available.Length);
        if (available.Length == 0) return Estimate(familyOptions.SelectMany(group => group).Distinct().ToArray(), bar, settings);
        return FromOptions(available, settings, resolved);
    }

    private static RemnantPlan Estimate(Runeshape[] candidates, RemnantBar bar, RemnantRuneSettings settings) =>
        FromOptions(candidates.Select(recipe => CreateOption(bar, recipe, settings)).ToArray(), settings, false) with { Estimated = true };

    internal static bool MatchesSockets(RemnantBar bar, IReadOnlyList<RuneDefinition> runes) =>
        runes.Count <= bar.Sockets.Count && bar.Sockets.Select((socket, index) => (socket, index))
            .All(pair => pair.socket.Rune == null || (pair.index < runes.Count && pair.socket.Rune == runes[pair.index]));

    internal static RecipeOption CreateOption(RemnantBar bar, Runeshape recipe, RemnantRuneSettings settings)
    {
        var propagated = bar.Sockets.Take(recipe.Runes.Length).Select((socket, index) => (socket, index))
            .Where(pair => pair.socket.Propagates).Select(pair => recipe.Runes[pair.index]).DistinctBy(rune => rune.Id).ToArray();
        return new(recipe, propagated, propagated.Where(settings.IsPreferred).Sum(settings.Weight));
    }

    internal static RemnantPlan FromOptions(RecipeOption[] available, RemnantRuneSettings settings, bool resolved)
    {
        var preferred = available.Where(option => option.Propagated.Any(settings.IsPreferred))
            .OrderBy(option => option.Propagated.Where(settings.IsPreferred).Min(settings.TierFor))
            .ThenByDescending(option => option.Weight)
            .ThenByDescending(option => option.Recipe.Runes.Where(settings.IsPreferred).DistinctBy(rune => rune.Id).Sum(settings.Weight))
            .ThenByDescending(option => option.Recipe.Runes.Length)
            .ThenBy(option => option.Recipe.Name).ToArray();
        return new(resolved, available, preferred);
    }
}
