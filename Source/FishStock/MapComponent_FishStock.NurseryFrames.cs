using System.Collections.Generic;
using RimWorld;
using Verse;

namespace Spearfishing;

// The reef nursery places its own artificial reef blueprints (fish recovery tickets 11 and 12, ADR 0025): on each bare nursery
// cell with an orthogonal neighbour that is grown floor, planned as that neighbour's kind, so a nursery grows outward from its
// starter one ring at a time and spends steel gradually. The hourly tick runs it over the nursery's cells only, never a map
// scan, and only while fish stock management is on and the reef's research is done (or god mode). The blueprints are vanilla's,
// so constructors, forbidding and cancelling work as for a hand-placed one.
public partial class MapComponent_FishStock
{
    // Cell index -> thingIDNumber of the blueprint the nursery placed there, so clearing a cell cancels exactly that blueprint and
    // never a hand-placed one, even one placed on the same cell after the nursery's was cancelled. Saved only while it has
    // entries. A cell leaves it once that blueprint is gone (built into a frame, or cancelled).
    private readonly Dictionary<int, int> nurseryBlueprints = new();

    public int NurseryBlueprintCount => nurseryBlueprints.Count;

    public bool NurseryPlacedBlueprintAt(IntVec3 cell) => NurseryBlueprintOn(cell) != null;

    private Thing NurseryBlueprintOn(IntVec3 cell)
    {
        if (!nurseryBlueprints.TryGetValue(map.cellIndices.CellToIndex(cell), out int id)) return null;
        foreach (Thing thing in cell.GetThingList(map))
            if (thing.thingIDNumber == id && ArtificialReef.IsReefBlueprint(thing)) return thing;
        return null;
    }

    // Paints one cell into the nursery, or takes it out. A blueprint the nursery placed there is cancelled when the cell is
    // cleared; frames under construction, starters, built frames and hand-placed blueprints stay.
    public void PaintNursery(IntVec3 cell, bool inNursery)
    {
        if (Nursery[cell] == inNursery) return;
        Nursery.Set(cell, inNursery);
        if (!inNursery) CancelNurseryBlueprint(cell);
    }

    private void CancelNurseryBlueprint(IntVec3 cell)
    {
        Thing blueprint = NurseryBlueprintOn(cell);
        nurseryBlueprints.Remove(map.cellIndices.CellToIndex(cell));
        blueprint?.Destroy(DestroyMode.Cancel);
    }

    // Whether the nursery places blueprints now.
    public static bool NurseryPlacesFrames =>
        FishStockManagement.On && (ArtificialReef.Def.IsResearchFinished || DebugSettings.godMode);

    // Places a reef blueprint on each eligible nursery cell and returns how many. Safe to run again: a cell with a blueprint,
    // frame or building of the reef is skipped.
    public int PlaceNurseryFrames()
    {
        ForgetGoneNurseryBlueprints();
        if (!NurseryPlacesFrames || Nursery.Count == 0) return 0;
        var due = new List<(IntVec3 cell, FloorMark kind)>();
        foreach (IntVec3 cell in Nursery.Cells)
            if (NurseryFrameKind(cell) is { } kind) due.Add((cell, kind));
        int placed = 0;
        foreach ((IntVec3 cell, FloorMark kind) in due)
        {
            if (!GenConstruct.CanPlaceBlueprintAt(ArtificialReef.Def, cell, Rot4.North, map).Accepted) continue;
            Blueprint blueprint = GenConstruct.PlaceBlueprintForBuild(ArtificialReef.Def, cell, map, Rot4.North, Faction.OfPlayer, null);
            if (blueprint == null) continue;
            // The place worker planned reef as it was placed; the neighbour's kind replaces it.
            PlanKind(cell, kind);
            nurseryBlueprints[map.cellIndices.CellToIndex(cell)] = blueprint.thingIDNumber;
            placed++;
        }
        return placed;
    }

    // The kind of the frame a nursery cell wants, or null: a bare cell with nothing of the reef on it and grown floor beside it.
    // Floor urchins have grazed bare doesn't count. With two kinds beside it, the first one found.
    private FloorMark? NurseryFrameKind(IntVec3 cell)
    {
        if (!HabitatRestoration.IsBareSeaFloor(map, cell) || ArtificialReef.HasReefThing(map, cell)) return null;
        foreach (IntVec3 offset in GenAdj.CardinalDirections)
        {
            IntVec3 n = cell + offset;
            if (n.InBounds(map) && IsGrown(n) && LiveMarkAt(n) is var mark && mark != FloorMark.Bare) return mark.IsKelp() ? mark : FloorMark.Reef;
        }
        return null;
    }

    // Drops cells whose blueprint is gone: built into a frame, or cancelled by hand.
    private void ForgetGoneNurseryBlueprints()
    {
        if (nurseryBlueprints.Count == 0) return;
        List<int> gone = null;
        foreach (int index in nurseryBlueprints.Keys)
            if (NurseryBlueprintOn(map.cellIndices.IndexToCell(index)) == null) (gone ??= new List<int>()).Add(index);
        if (gone == null) return;
        foreach (int index in gone) nurseryBlueprints.Remove(index);
    }

    private void ExposeNurseryBlueprints(bool saving)
    {
        List<int> cells = null, ids = null;
        if (saving && nurseryBlueprints.Count > 0)
        {
            cells = new List<int>(nurseryBlueprints.Keys);
            ids = cells.ConvertAll(c => nurseryBlueprints[c]);
        }
        if (!saving || cells != null)
        {
            Scribe_Collections.Look(ref cells, "nurseryBlueprintCells", LookMode.Value);
            Scribe_Collections.Look(ref ids, "nurseryBlueprintIds", LookMode.Value);
        }
        if (Scribe.mode != LoadSaveMode.LoadingVars) return;
        nurseryBlueprints.Clear();
        if (cells == null || ids == null) return;
        for (int i = 0; i < cells.Count && i < ids.Count; i++) nurseryBlueprints[cells[i]] = ids[i];
    }
}
