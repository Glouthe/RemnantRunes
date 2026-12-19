namespace RemnantRunes;

internal enum RuneDecision { Keep, Reroll, Review, Rerolled, Selected, Active }
internal readonly record struct RemnantState(long Activated, bool Rerolled);
internal readonly record struct RuneAdvice(RuneDecision Decision, int Score, int Filled, int Propagating, int PropagationSlots, int Unknown, bool Preferred);

internal static class RuneRecommendation
{
    internal static RuneAdvice Evaluate(RemnantBar bar, RemnantState? state, RemnantRuneSettings settings, IReadOnlyList<RecipeOption>? options = null)
    {
        var known = bar.Sockets.Where(slot => slot.Rune != null && !slot.Unresolved).ToArray();
        var distinct = known.Select(slot => slot.Rune!).DistinctBy(rune => rune.Id).ToArray();
        var propagating = known.Where(slot => slot.Propagates).Select(slot => slot.Rune!).DistinctBy(rune => rune.Id).ToArray();
        int unknown = bar.Sockets.Count(slot => slot.Unresolved);
        int socketWeight = settings.LatePhase ? settings.LateSocketWeight : settings.EarlySocketWeight;
        int score = distinct.Sum(settings.Weight) + Math.Max(0, bar.Sockets.Count - 3) * socketWeight
            + Math.Max(0, distinct.Length - 1) * settings.ExtraModWeight
            + (int)MathF.Round(propagating.Sum(settings.Weight) * settings.PropagationBonus * (settings.LatePhase ? .35f : 1f));

        int threshold = settings.LatePhase ? settings.LateKeepWeight : settings.EarlyKeepWeight;
        if (settings.AggressiveRerolls) threshold += 15;
        int possiblePropagation = options?.FirstOrDefault()?.Weight ?? 0;
        bool openChoice = state is { Activated: 0 or 1, Rerolled: false };
        if (openChoice && !settings.LatePhase)
            score += (int)MathF.Round(Math.Max(0, possiblePropagation - propagating.Sum(settings.Weight)) * settings.PropagationBonus);
        if (settings.PropagationOnly && !settings.LatePhase && bar.Sockets.Any(socket => socket.Propagates))
            score = (int)MathF.Round(Math.Max(propagating.Sum(settings.Weight), openChoice ? possiblePropagation : 0) * (1 + settings.PropagationBonus))
                + Math.Max(0, bar.Sockets.Count - 3) * socketWeight;
        bool preferred = propagating.Any(rune => settings.TierFor(rune) == RuneTier.SS)
            || (settings.LatePhase && bar.Sockets.Count >= 8 && distinct.Any(rune => settings.TierFor(rune) == RuneTier.SS))
            || (settings.LatePhase && bar.Sockets.Count >= settings.LateKeepSlots) || score >= threshold;
        RuneDecision decision;
        if (state == null || unknown > 0 || (openChoice && settings.PropagationOnly && !settings.LatePhase && propagating.Length == 0 && (options?.Count ?? 0) == 0)) decision = RuneDecision.Review;
        else if (state.Value.Activated >= 3) decision = RuneDecision.Active;
        else if (state.Value.Rerolled) decision = RuneDecision.Rerolled;
        else if (state.Value.Activated == 2) decision = RuneDecision.Selected;
        else decision = preferred ? RuneDecision.Keep : RuneDecision.Reroll;
        return new(decision, score, known.Length, known.Count(slot => slot.Propagates), bar.Sockets.Count(slot => slot.Propagates), unknown, preferred);
    }
}
