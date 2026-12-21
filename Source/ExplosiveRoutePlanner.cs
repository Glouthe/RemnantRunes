using System.Numerics;

namespace RemnantRunes;

internal sealed record RouteTarget(uint Id, Vector2 Position, int Sockets, IReadOnlyList<RuneDefinition> Runes);
internal sealed record RouteStep(Vector2 Position, uint[] Covered);

internal static class ExplosiveRoutePlanner
{
    internal static RouteStep[] Plan(Vector2 start, IReadOnlyList<RouteTarget> targets, int budget, float range, float radius, RemnantRuneSettings settings)
    {
        if (budget <= 0 || range <= 0 || radius <= 0) return [];
        var remaining = targets.ToList();
        var propagated = new HashSet<string>();
        var result = new List<RouteStep>();
        Vector2 current = start;
        while (result.Count < budget && remaining.Count > 0)
        {
            int left = budget - result.Count;
            var target = remaining.Select(t =>
            {
                float distance = Vector2.Distance(current, t.Position);
                int steps = Math.Max(1, (int)MathF.Ceiling(Math.Max(0, distance - radius * .7f) / range));
                float gain = t.Runes.Where(r => settings.IsPreferred(r) && !propagated.Contains(r.Id)).DistinctBy(r => r.Id).Sum(settings.Weight);
                float lateBonus = left <= 2 && t.Sockets >= settings.RouteLateSockets ? 20 : 0;
                float score = (gain * (1 + left * .25f) + t.Sockets * (left <= 2 ? 5f : 1f) + lateBonus) / steps;
                return (Target: t, Steps: steps, Score: score, Distance: distance);
            }).Where(t => t.Steps <= left).OrderByDescending(t => t.Score).ThenBy(t => t.Distance).ThenBy(t => t.Target.Id).FirstOrDefault();
            if (target.Target == null) break;
            Vector2 delta = target.Target.Position - current;
            Vector2 direction = target.Distance > .01f ? delta / target.Distance : Vector2.UnitX;
            float travel = Math.Min(range, Math.Max(0, target.Distance - radius * .65f));
            Vector2 center = current + direction * travel;
            if (travel < .01f) center = current + new Vector2(-direction.Y, direction.X) * Math.Min(radius * .25f, range);
            var covered = remaining.Where(t => Vector2.Distance(t.Position, center) <= radius).ToArray();
            result.Add(new(center, covered.Select(t => t.Id).ToArray()));
            foreach (var t in covered) { foreach (var rune in t.Runes.Where(settings.IsPreferred)) propagated.Add(rune.Id); remaining.Remove(t); }
            current = center;
        }
        return result.ToArray();
    }
}
