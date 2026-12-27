namespace RemnantRunes;

internal enum RuneDecision { Keep, Reroll, Review, Rerolled, Selected, Active }
internal readonly record struct RemnantState(long Activated, bool Rerolled)
{
    // Liquid Verisium starts an encounter with a random inscription. Suggestions
    // for a different recipe are meaningless once the choice is locked.
    internal bool Locked => Rerolled || Activated >= 2;
}
internal readonly record struct RuneAdvice(RuneDecision Decision, int Score, int Filled, int Propagating, int PropagationSlots, int Unknown, bool Preferred, bool CurrentPreferred);

internal static class RuneRecommendation
{
    internal static RuneAdvice Evaluate(RemnantBar bar, RemnantState? state, RemnantRuneSettings settings, RemnantPlan? plan = null)
    {
        var known = bar.Sockets.Where(slot => slot.Rune != null && !slot.Unresolved).ToArray();
        var currentGold = known.Where(slot => slot.Propagates && settings.IsPreferred(slot.Rune!))
            .Select(slot => slot.Rune!).DistinctBy(rune => rune.Id).ToArray();
        int unknown = bar.Sockets.Count(slot => slot.Unresolved);
        int goldCount = bar.Sockets.Count(slot => slot.Propagates);
        bool selected = state is { Activated: >= 2 } || (state == null && known.Length == bar.Sockets.Count && plan?.Resolved != true);
        var best = state is { Locked: true } || plan?.Estimated == true ? null : plan?.Preferred.FirstOrDefault();
        bool preferred = currentGold.Length > 0 || best != null;
        int score = Math.Max(currentGold.Sum(settings.Weight), best?.Weight ?? 0);
        bool noPossiblePreferred = plan is { Estimated: true, Available.Length: > 0, Preferred.Length: 0 };
        bool resolved = unknown == 0 && goldCount > 0 && (selected || plan?.Resolved == true || preferred || noPossiblePreferred);

        RuneDecision decision;
        if (state is { Activated: >= 3 }) decision = RuneDecision.Active;
        else if (state is { Rerolled: true }) decision = RuneDecision.Rerolled;
        else if (state is { Activated: 2 }) decision = RuneDecision.Selected;
        else if (!resolved) decision = RuneDecision.Review;
        else decision = preferred ? RuneDecision.Keep : RuneDecision.Reroll;
        return new(decision, score, known.Length, known.Count(slot => slot.Propagates), goldCount, unknown, preferred, currentGold.Length > 0);
    }
}
