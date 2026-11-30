using RimWorld;
using Verse;

namespace Spearfishing;

// The reef nursery's four numbers (fish recovery ticket 14, ADR 0025): the starter's and the frame's steel cost and days to grow.
// They are mod settings (SpearfishingSettings), never saved in a save. Growth time is read live by CompArtificialReef; the cost
// is written into the defs' costList by Apply, at startup and whenever a setting changes, so the Architect menu, blueprints and
// frames all show it. A frame already under construction keeps its delivered steel and, because vanilla reads costList live, then
// wants the new amount: more is asked for, and a frame that already holds enough finishes on its next work.
public static class NurserySettings
{
    public const int DefaultStarterSteel = 150, DefaultStarterDays = 15, DefaultFrameSteel = 20, DefaultFrameDays = 7;
    public const int MinSteel = 1, MaxSteel = 500, MinDays = 1, MaxDays = 60;

    public static int SteelFor(ThingDef def) =>
        def == ArtificialReef.StarterDef ? SpearfishingMod.Settings.starterSteel : SpearfishingMod.Settings.frameSteel;

    public static int DaysFor(ThingDef def) =>
        def == ArtificialReef.StarterDef ? SpearfishingMod.Settings.starterDays : SpearfishingMod.Settings.frameDays;

    // Writes the settings' steel counts into the two defs. Cheap and idempotent. The settings window calls it when a cost changes.
    public static void Apply()
    {
        SetSteel(ArtificialReef.StarterDef, SteelFor(ArtificialReef.StarterDef));
        SetSteel(ArtificialReef.Def, SteelFor(ArtificialReef.Def));
    }

    private static void SetSteel(ThingDef def, int count)
    {
        if (def?.costList == null) return;
        foreach (ThingDefCountClass entry in def.costList)
            if (entry.thingDef == ThingDefOf.Steel) entry.count = count;
    }
}

[StaticConstructorOnStartup]
public static class NurserySettingsStartup
{
    static NurserySettingsStartup() => NurserySettings.Apply();
}
