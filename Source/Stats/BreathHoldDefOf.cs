using RimWorld;

namespace Spearfishing;

// Breath hold (diving genes ticket 05): a multiplier on each dive's and freedive's length. In the base folder, so other mods
// can raise it without Biotech; the enlarged spleen gene adds +50%.
[DefOf]
public static class BreathHoldDefOf
{
    public static StatDef Spearfishing_BreathHold;

    static BreathHoldDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(BreathHoldDefOf));
}
