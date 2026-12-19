using System.Text.Json;

namespace RemnantRunes;

internal sealed record RecipeData(string Name, int Level, int MaxLevel, string[] Icons);
internal sealed record Runeshape(string Name, int Level, int MaxLevel, RuneDefinition[] Runes);
internal sealed record RecipeOption(Runeshape Recipe, RuneDefinition[] Propagated, int Weight);

internal static class RuneshapePlanner
{
    // Ordered rune IDs and reward names from PoE2DB's 324 Runeshape combinations, 2026-12-18.
    internal static readonly Runeshape[] Recipes = Load();

    private static Runeshape[] Load()
    {
        using var stream = typeof(RuneshapePlanner).Assembly.GetManifestResourceStream("RemnantRunes.RuneshapeRecipes.json")!;
        var rows = JsonSerializer.Deserialize<RecipeData[]>(stream) ?? [];
        return rows.Select(row => new Runeshape(row.Name, row.Level, row.MaxLevel,
            row.Icons.Select(icon => RuneCatalog.FromIcon(icon) ?? throw new InvalidDataException(icon)).ToArray())).ToArray();
    }

    internal static RecipeOption[] Options(RemnantBar bar, int areaLevel, RemnantRuneSettings settings)
    {
        if (bar.Sockets.Any(socket => socket.Unresolved) || !bar.Sockets.Any(socket => socket.Propagates)
            || !bar.Sockets.Any(socket => socket.Rune != null)) return [];
        return Recipes.Where(recipe => (areaLevel <= 0 || (areaLevel >= recipe.Level && areaLevel <= recipe.MaxLevel))
            && recipe.Runes.Length <= bar.Sockets.Count
            && bar.Sockets.Select((socket, index) => (socket, index)).All(pair => pair.socket.Rune == null
                || (pair.index < recipe.Runes.Length && recipe.Runes[pair.index] == pair.socket.Rune)))
            .Select(recipe =>
            {
                var propagated = bar.Sockets.Take(recipe.Runes.Length).Select((socket, index) => (socket, index))
                    .Where(pair => pair.socket.Propagates).Select(pair => recipe.Runes[pair.index]).DistinctBy(rune => rune.Id).ToArray();
                return new RecipeOption(recipe, propagated, propagated.Sum(settings.Weight));
            }).OrderByDescending(option => option.Weight).ThenByDescending(option => option.Recipe.Runes.Length).ThenBy(option => option.Recipe.Name).ToArray();
    }
}
