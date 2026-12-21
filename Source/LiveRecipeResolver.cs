using System.Text.RegularExpressions;

namespace RemnantRunes;

internal sealed record LiveRecipeRow(nint Address, string Text, Runeshape[] Candidates, nint[] Slots);
internal sealed record LiveRecipeMatch(LiveRecipeRow Row, Runeshape Recipe);
internal sealed record LiveRecipeResult(LiveRecipeMatch[] Matches, bool Complete);

internal static class LiveRecipeResolver
{
    private static readonly Regex Markup = new("<[^>]*>", RegexOptions.Compiled);
    private static readonly Regex PrefixCount = new(@"^(\d+)\s*[x×]\s*(.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SuffixCount = new(@"^(.+?)\s*[x×]\s*(\d+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Dictionary<string, Runeshape[]> ByReward = RuneshapePlanner.Recipes.GroupBy(r => RewardKey(r.Name))
        .ToDictionary(group => group.Key, group => group.ToArray());

    internal static string Clean(string text) => Markup.Replace(text ?? "", "").Trim();

    private static string RewardKey(string text)
    {
        text = Clean(text).Replace('’', '\'');
        var prefix = PrefixCount.Match(text);
        var suffix = SuffixCount.Match(text);
        string name = prefix.Success ? prefix.Groups[2].Value : suffix.Success ? suffix.Groups[1].Value : text;
        string count = prefix.Success ? prefix.Groups[1].Value : suffix.Success ? suffix.Groups[2].Value : "1";
        return Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]", "") + "|" + count;
    }

    internal static Runeshape[] Candidates(string text) => string.IsNullOrWhiteSpace(text) || text.Length > 200
        ? [] : ByReward.GetValueOrDefault(RewardKey(text)) ?? [];

    internal static LiveRecipeResult Match(RemnantBar bar, IReadOnlyList<LiveRecipeRow> rows, bool complete)
    {
        if (rows.Count == 0 || bar.Sockets.Any(socket => socket.Unresolved)) return new([], false);
        var candidates = rows.Select(row => row.Candidates.Where(r => r.Runes.Length <= bar.Sockets.Count).ToArray()).ToArray();
        if (candidates.Any(group => group.Length == 0)) return new([], false);
        // A remnant has a pre-slotted seed. Other filled sockets can change when a different offered recipe is selected.
        var seeds = bar.Sockets.Select((socket, index) => (socket, index)).Where(s => s.socket.Rune != null)
            .Where(s => candidates.All(group => group.Any(r => s.index < r.Runes.Length && r.Runes[s.index] == s.socket.Rune))).ToArray();
        if (seeds.Length == 0) return new([], false);
        var matches = new List<LiveRecipeMatch>();
        for (int rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var possible = candidates[rowIndex].Where(r => seeds.Any(s => s.index < r.Runes.Length && r.Runes[s.index] == s.socket.Rune)).ToArray();
            // Duplicate database levels for the same reward and sequence are equivalent.
            var variants = possible.GroupBy(r => string.Join(",", r.Runes.Select(rune => rune.Id))).ToArray();
            if (variants.Length == 1) matches.Add(new(rows[rowIndex], variants[0].First()));
        }
        return new(matches.ToArray(), complete && matches.Count == rows.Count);
    }
}
