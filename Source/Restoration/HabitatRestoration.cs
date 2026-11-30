using RimWorld;
using Verse;

namespace Spearfishing;

[DefOf]
public static class RestorationDefOf
{
    // Load only: saves from before the reef nursery hold it, and MapComponent_FishStock converts it to nursery cells.
    public static DesignationDef Spearfishing_RestoreSeaFloor;

    static RestorationDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(RestorationDefOf));
}

// Habitat restoration (fish recovery ticket 03, reworked by ADR 0025): the player paints bare sea floor into the reef nursery and
// places a starter in it. The starter turns its cell into reef or kelp, and the nursery places artificial reef frames ring by ring
// beside that grown floor (MapComponent_FishStock.PlaceNurseryFrames). Only with fish stock management on (ADR 0015 revised).
//
// The nursery is a grid saved in MapComponent_FishStock (ticket 08, ADR 0022), which a save without the mod drops whole, so
// it adds no load error.
public static class HabitatRestoration
{
    // Bare sea floor: ocean terrain whose reef grid shows neither reef nor kelp. Lakes and rivers never hold reef (ADR 0008).
    public static bool IsBareSeaFloor(Map map, IntVec3 cell) =>
        cell.InBounds(map) && WavesBridge.IsSea(cell.GetTerrain(map)) && MapComponent_FishStock.Of(map).MarkAt(cell) == FloorMark.Bare;

    // In the reef nursery. Grown cells stay in it.
    public static bool IsMarked(Map map, IntVec3 cell) => MapComponent_FishStock.Of(map).InNursery(cell);

    // The management gate's off action: the reef nursery is cleared. Grown floor stays. Safe to run on a map already clear.
    public static void ClearNursery(Map map) => MapComponent_FishStock.Of(map)?.Nursery.Clear();
}
