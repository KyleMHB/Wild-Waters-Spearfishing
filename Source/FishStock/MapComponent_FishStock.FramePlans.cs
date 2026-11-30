using System.Collections.Generic;
using Verse;

namespace Spearfishing;

// What each reef starter or artificial reef cell will grow into (fish recovery ticket 10, ADR 0023, ADR 0025): reef, or the map's
// kelp. The kind is planned per cell here, not stored on the blueprint, frame or building, so it carries through vanilla
// construction with no patches. Written only while some cell has a plan. A plan is dropped when its cell holds no blueprint,
// frame or building of the reef (PruneStalePlans, hourly) or when the building finishes (FrameFinished). A save without the mod
// drops the plans with the component.
public partial class MapComponent_FishStock
{
    // Cell index -> Reef, KelpBrown or KelpOlive.
    private readonly Dictionary<int, FloorMark> framePlans = new();

    public int PlannedFrameCount => framePlans.Count;

    public bool HasPlan(IntVec3 cell) => framePlans.ContainsKey(map.cellIndices.CellToIndex(cell));

    // What a frame on this cell grows into: its plan, or reef when it has none (a frame placed by a developer tool, say).
    public FloorMark PlannedKind(IntVec3 cell) =>
        framePlans.TryGetValue(map.cellIndices.CellToIndex(cell), out FloorMark kind) ? kind : FloorMark.Reef;

    // Plans a cell's kind: Reef, or a kelp colour (anything else counts as Reef). Replaces any plan the cell has.
    public void PlanKind(IntVec3 cell, FloorMark kind) =>
        framePlans[map.cellIndices.CellToIndex(cell)] = kind.IsKelp() ? kind : FloorMark.Reef;

    public void DropPlan(IntVec3 cell) => framePlans.Remove(map.cellIndices.CellToIndex(cell));

    // Drops the plans of cells that no longer hold a blueprint, frame or building of the artificial reef (a cancelled blueprint,
    // a frame that burnt). The hourly tick runs it.
    public void PruneStalePlans()
    {
        if (framePlans.Count == 0) return;
        List<int> stale = null;
        foreach (int index in framePlans.Keys)
            if (!ArtificialReef.HasReefThing(map, map.cellIndices.IndexToCell(index))) (stale ??= new List<int>()).Add(index);
        if (stale == null) return;
        foreach (int index in stale) framePlans.Remove(index);
    }

    // A starter or frame has grown into its cell: the cell takes the planned kind unless it has meanwhile become reef or kelp, and
    // the plan goes. On a nursery cell the new floor joins grown floor, so the nursery places frames beside it (ADR 0025). Returns
    // the kind the cell took, or Bare when it kept its own mark.
    public FloorMark FrameFinished(IntVec3 cell)
    {
        FloorMark kind = PlannedKind(cell);
        DropPlan(cell);
        if (MarkAt(cell) != FloorMark.Bare) return FloorMark.Bare;
        if (InNursery(cell)) Grow(cell, kind);
        else SetMark(cell, kind);
        return kind;
    }

    private void ExposeFramePlans(bool saving)
    {
        List<int> cells = null, kinds = null;
        if (saving && framePlans.Count > 0)
        {
            cells = new List<int>(framePlans.Keys);
            kinds = cells.ConvertAll(c => (int)framePlans[c]);
        }
        if (!saving || cells != null)
        {
            Scribe_Collections.Look(ref cells, "framePlanCells", LookMode.Value);
            Scribe_Collections.Look(ref kinds, "framePlanKinds", LookMode.Value);
        }
        if (Scribe.mode != LoadSaveMode.LoadingVars) return;
        framePlans.Clear();
        if (cells == null || kinds == null) return;
        for (int i = 0; i < cells.Count && i < kinds.Count; i++)
            framePlans[cells[i]] = ((FloorMark)kinds[i]).IsKelp() ? (FloorMark)kinds[i] : FloorMark.Reef;
    }
}
