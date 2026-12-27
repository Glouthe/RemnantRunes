using System.Numerics;
using GameHelper.Plugin;

namespace RemnantRunes;

public sealed class RemnantRuneSettings : IPSettings
{
    public IslandOptions AtlasRumours = new();
    public bool ShowSS = true;
    public bool ShowS = true;
    public bool ShowA;
    public bool ShowB;
    public bool ShowC;
    public bool ShowNames = true;
    public bool ShowSocketCount = true;
    public bool ShowDiagnostics;
    public bool ShowAdvice = true;
    public bool ShowWeight = true;
    public bool PropagationOnly = true;
    public bool ShowGoldSocket = true;
    public bool ShowRecipeGuide = true;
    public bool HighlightRecipeRows = true;
    public bool ShowExplosiveRoute;
    public bool RouteGrandExpedition = true;
    public int RouteManualRemaining;
    public float RouteRangeModifier;
    public float RouteRadiusModifier;
    public int RouteLateSockets = 7;
    public bool LatePhase;
    public bool AggressiveRerolls;
    public int ScanIntervalMs = 120;
    public int SSWeight = 60;
    public int SWeight = 25;
    public int AWeight = 12;
    public int BWeight = 4;
    public int CWeight = 0;
    public int EarlySocketWeight = 4;
    public int LateSocketWeight = 8;
    public int ExtraModWeight = 2;
    public float PropagationBonus = 1;
    public int EarlyKeepWeight = 35;
    public int LateKeepWeight = 40;
    public int LateKeepSlots = 7;
    public float Radius = 18;
    public float LabelOffset;
    public Vector4 SSColor = new(1f, .78f, .22f, 1f);
    public Vector4 SColor = new(.78f, .38f, 1f, 1f);
    public Vector4 AColor = new(.35f, 1f, .55f, 1f);
    public Vector4 BColor = new(.65f, .55f, 1f, 1f);
    public Vector4 CColor = new(.42f, .72f, 1f, 1f);
    public Vector4 KeepColor = new(.35f, 1f, .55f, 1f);
    public Vector4 RerollColor = new(1f, .4f, .35f, 1f);
    public Vector4 ReviewColor = new(1f, .8f, .35f, 1f);
    public Dictionary<string, RuneTier> TierOverrides = [];
    public Dictionary<string, int> WeightOverrides = [];

    internal RuneTier TierFor(RuneDefinition rune) => TierOverrides.GetValueOrDefault(rune.Id, rune.Tier);
    internal bool Shows(RuneTier tier) => tier switch
    {
        RuneTier.SS => ShowSS, RuneTier.S => ShowS, RuneTier.A => ShowA,
        RuneTier.B => ShowB, RuneTier.C => ShowC, _ => false
    };
    internal bool IsPreferred(RuneDefinition rune) => Shows(TierFor(rune));
    internal Vector4 Color(RuneTier tier) => tier switch
    {
        RuneTier.SS => SSColor, RuneTier.S => SColor, RuneTier.A => AColor,
        RuneTier.B => BColor, _ => CColor
    };

    internal int Weight(RuneDefinition rune) => TierFor(rune) == RuneTier.Hidden ? 0 : WeightOverrides.GetValueOrDefault(rune.Id, TierFor(rune) switch
    {
        RuneTier.SS => SSWeight, RuneTier.S => SWeight, RuneTier.A => AWeight,
        RuneTier.B => BWeight, _ => CWeight
    });

    internal void Normalize()
    {
        AtlasRumours ??= new();
        AtlasRumours.Normalize();
        TierOverrides ??= [];
        WeightOverrides ??= [];
        ScanIntervalMs = Math.Clamp(ScanIntervalMs, 50, 1000);
        RouteManualRemaining = Math.Clamp(RouteManualRemaining, 0, 60);
        RouteRangeModifier = float.IsFinite(RouteRangeModifier) ? Math.Clamp(RouteRangeModifier, -80, 300) : 0;
        RouteRadiusModifier = float.IsFinite(RouteRadiusModifier) ? Math.Clamp(RouteRadiusModifier, -80, 300) : 0;
        RouteLateSockets = Math.Clamp(RouteLateSockets, 5, 10);
        SSWeight = Math.Clamp(SSWeight, 0, 200); SWeight = Math.Clamp(SWeight, 0, 200);
        AWeight = Math.Clamp(AWeight, 0, 200); BWeight = Math.Clamp(BWeight, 0, 200); CWeight = Math.Clamp(CWeight, 0, 200);
        EarlySocketWeight = Math.Clamp(EarlySocketWeight, 0, 30); LateSocketWeight = Math.Clamp(LateSocketWeight, 0, 30);
        ExtraModWeight = Math.Clamp(ExtraModWeight, 0, 20);
        PropagationBonus = float.IsFinite(PropagationBonus) ? Math.Clamp(PropagationBonus, 0, 3) : 1;
        EarlyKeepWeight = Math.Clamp(EarlyKeepWeight, 0, 300); LateKeepWeight = Math.Clamp(LateKeepWeight, 0, 300);
        LateKeepSlots = Math.Clamp(LateKeepSlots, 5, 10);
        foreach (string id in WeightOverrides.Keys.ToArray()) WeightOverrides[id] = Math.Clamp(WeightOverrides[id], 0, 200);
        Radius = float.IsFinite(Radius) ? Math.Clamp(Radius, 8, 60) : 18;
        LabelOffset = float.IsFinite(LabelOffset) ? Math.Clamp(LabelOffset, -100, 100) : 0;
    }
}
