using RimWorld;
using Verse;
using Verse.AI;

namespace Spearfishing;

[DefOf]
public static class ArtificialReefDefOf
{
    public static ThingDef Spearfishing_ArtificialReef;
    public static ThingDef Spearfishing_ReefStarter;

    static ArtificialReefDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(ArtificialReefDefOf));
}

// The artificial reef (fish recovery ticket 02, ADR 0015 revised, ADR 0016, ADR 0025) and the reef starter, its first cell: two
// steel buildings on bare sea floor that each turn their cell to reef or kelp after a time (CompArtificialReef). The starter
// (150 steel, 15 days) is placed by the player inside the reef nursery; the frame (20 steel, 7 days) only by the nursery, beside
// grown floor, and it is not in the architect menu. Both exist only with fish stock management on: their defs carry the
// ManagementOnly mark, which hides them from the architect menu, refuses placing and cancels their blueprints and frames while
// management is off; a built one pauses on its own (CompArtificialReef).
//
// Removal (ADR 0009 pattern): the building, its blueprints and frames are vanilla classes with this mod's defs, so a save
// without the mod logs one missing-def error for each and drops them, like the gear and raw fish; the cell it already turned
// to reef is in the reef grid, which leaves with MapComponent_FishStock.
public static class ArtificialReef
{
    public static ThingDef Def => ArtificialReefDefOf.Spearfishing_ArtificialReef;

    public static ThingDef StarterDef => ArtificialReefDefOf.Spearfishing_ReefStarter;

    // Where one may go: bare sea floor (ocean terrain whose reef grid shows neither reef nor kelp). Lakes and rivers never hold
    // reef (ADR 0008). Fish stock management is checked apart, through the ManagementOnly mark on the def.
    public static AcceptanceReport CanPlaceAt(Map map, IntVec3 cell)
    {
        if (!WavesBridge.IsSea(cell.GetTerrain(map))) return "Spearfishing_ArtificialReefRefused_NotSea".Translate();
        if (MapComponent_FishStock.Of(map).MarkAt(cell) != FloorMark.Bare) return "Spearfishing_ArtificialReefRefused_NotBare".Translate();
        return AcceptanceReport.WasAccepted;
    }

    // Whether a pawn's current job is work on an artificial reef: delivering steel to it, building its frame or taking it down.
    // Waves sends any pawn standing still in deep water ashore, so a constructor at a reef out at sea must be kept there.
    public static bool KeepsBuilderInWater(Pawn pawn)
    {
        Job job = pawn.CurJob;
        return job != null && (IsReefWork(job.targetA.Thing) || IsReefWork(job.targetB.Thing));
    }

    private static bool IsReefWork(Thing thing) => thing != null && (IsReefDef(thing.def) || IsReefDef(thing.def.entityDefToBuild as ThingDef));

    private static bool IsReefDef(ThingDef def) => def != null && (def == Def || def == StarterDef);

    // The building of either def, or a blueprint or frame of it.
    public static bool IsReefThing(Thing thing) => IsReefWork(thing);

    // The starter, or a blueprint or frame of it.
    public static bool IsStarterThing(Thing thing) => thing != null && (thing.def == StarterDef || thing.def.entityDefToBuild == StarterDef);

    // A blueprint of the building, as opposed to its frame or the building itself.
    public static bool IsReefBlueprint(Thing thing) => thing is Blueprint && thing.def.entityDefToBuild == Def;

    public static bool HasReefThing(Map map, IntVec3 cell)
    {
        if (!cell.InBounds(map)) return false;
        foreach (Thing thing in cell.GetThingList(map))
            if (IsReefThing(thing)) return true;
        return false;
    }

    // The kelp this map's climate grows, the one a kelp frame turns into: brown, olive, or Bare where none grows (ADR 0023).
    public static FloorMark KelpMark(Map map) => GenStep_Reef.Settings.KelpFor(Find.WorldGrid[map.Tile].temperature);
}

// A constructor working on a reef out at sea stands still in deep water, so Waves must not send it ashore (StaysInWater). The
// work runs on vanilla job defs, so the reef registers a check on the job's target rather than the defs.
[StaticConstructorOnStartup]
public static class ArtificialReefStartup
{
    static ArtificialReefStartup() => StaysInWater.Register(ArtificialReef.KeepsBuilderInWater);
}

public class PlaceWorker_ArtificialReef : PlaceWorker
{
    public override AcceptanceReport AllowsPlacing(BuildableDef checkingDef, IntVec3 loc, Rot4 rot, Map map, Thing thingToIgnore = null, Thing thing = null) =>
        ArtificialReef.CanPlaceAt(map, loc);

    // A blueprint plans reef when it is placed (ADR 0025). The nursery plans a frame's kind after placing it, and the player
    // switches a starter's, since this runs as it is placed and replaces any plan the cell had.
    public override void PostPlace(Map map, BuildableDef def, IntVec3 loc, Rot4 rot) =>
        MapComponent_FishStock.Of(map).PlanKind(loc, FloorMark.Reef);
}

// The starter goes only on a bare nursery cell the artificial reef's place worker would accept, with nothing of the reef on it
// yet (ADR 0025).
public class PlaceWorker_ReefStarter : PlaceWorker_ArtificialReef
{
    public override AcceptanceReport AllowsPlacing(BuildableDef checkingDef, IntVec3 loc, Rot4 rot, Map map, Thing thingToIgnore = null, Thing thing = null)
    {
        if (!MapComponent_FishStock.Of(map).InNursery(loc)) return "Spearfishing_ReefStarterRefused_NotNursery".Translate();
        AcceptanceReport report = base.AllowsPlacing(checkingDef, loc, rot, map, thingToIgnore, thing);
        if (!report.Accepted) return report;
        foreach (Thing other in loc.GetThingList(map))
            if (other != thingToIgnore && ArtificialReef.IsReefThing(other)) return "Spearfishing_ArtificialReefRefused_NotBare".Translate();
        return AcceptanceReport.WasAccepted;
    }
}
