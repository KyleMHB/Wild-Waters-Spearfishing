using System.Collections.Generic;
using System.Linq;
using Verse;

namespace Spearfishing;

// The reef nursery (fish recovery ticket 08, ADR 0022, ADR 0025): the painted area a starter grows into. The grid is saved with
// this component, so a save without the mod drops it with the component. Grown cells stay in it, so the overlay keeps showing
// the whole painted area.
public partial class MapComponent_FishStock
{
    private ReefNursery nursery;

    public ReefNursery Nursery => nursery ??= new ReefNursery(map, grown.Contains);

    public bool InNursery(IntVec3 cell) => Nursery[cell];

    // The nursery's counts for the cell readout, worked out at most once a tick or after a nursery change.
    private int countsTick = -1, countsVersion = -1;
    private int nurseryGrown, nurseryWaiting;

    // Nursery cells grown so far.
    public int NurseryGrownCount => RefreshNurseryCounts().grown;

    // Nursery cells still bare sea floor, waiting for a frame.
    public int NurseryWaitingCount => RefreshNurseryCounts().waiting;

    private (int grown, int waiting) RefreshNurseryCounts()
    {
        int tick = Find.TickManager?.TicksGame ?? 0;
        ReefNursery n = Nursery;
        if (tick != countsTick || n.Version != countsVersion)
        {
            countsTick = tick;
            countsVersion = n.Version;
            nurseryGrown = nurseryWaiting = 0;
            foreach (IntVec3 cell in n.Cells)
            {
                if (IsGrown(cell)) nurseryGrown++;
                else if (HabitatRestoration.IsBareSeaFloor(map, cell)) nurseryWaiting++;
            }
        }
        return (nurseryGrown, nurseryWaiting);
    }

    // Saves before the nursery marked cells with the Spearfishing_RestoreSeaFloor designation (ticket 03). Each becomes a nursery
    // cell and the designation goes. Runs when a map finishes loading, before the management gate, so with management off the
    // converted cells are cleared like any nursery.
    private void ConvertOldRestorationMarks()
    {
        DesignationManager designations = map.designationManager;
        if (designations == null || !designations.AnySpawnedDesignationOfDef(RestorationDefOf.Spearfishing_RestoreSeaFloor)) return;
        List<Designation> marks = designations.SpawnedDesignationsOfDef(RestorationDefOf.Spearfishing_RestoreSeaFloor).ToList();
        foreach (Designation mark in marks)
        {
            Nursery.Set(mark.target.Cell, true);
            designations.RemoveDesignation(mark);
        }
    }

    public override void MapComponentUpdate() => nursery?.Update();
}
