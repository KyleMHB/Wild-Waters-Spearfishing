using RimWorld;
using UnityEngine;
using Verse;

namespace Spearfishing;

// The reef nursery's two tools (fish recovery ticket 08, ADR 0022), built like vanilla's home area tools
// (Designator_AreaHome, RimWorld 1.7.5014) but painting MapComponent_FishStock's nursery grid. They sit in the orders menu,
// shown after the Spearfishing research (or in god mode) and only with fish stock management on (ADR 0015 revised). While
// either is selected the nursery is drawn, even with the "show reef nursery" setting off. Its progress shows in vanilla's
// bottom-left mouseover readout (ReefNurseryOverlay, ticket 09).
public abstract class Designator_ReefNursery : Designator_Cells
{
    protected Designator_ReefNursery()
    {
        useMouseIcon = true;
        soundDragSustain = SoundDefOf.Designate_DragStandard;
        soundDragChanged = SoundDefOf.Designate_DragStandard_Changed;
    }

    public override DrawStyleCategoryDef DrawStyleCategory => DrawStyleCategoryDefOf.Areas;

    public override bool DragDrawMeasurements => true;

    public override bool Visible => ReefNurseryOverlay.Available;

    protected MapComponent_FishStock Floor => MapComponent_FishStock.Of(Map);

    public override void SelectedUpdate()
    {
        GenUI.RenderMouseoverBracket();
        Floor.Nursery.MarkForDraw();
    }

    // The nursery's grown and waiting cells, for a nursery cell; null elsewhere.
    public static string ReadoutAt(Map map, IntVec3 cell)
    {
        if (map == null || !cell.InBounds(map)) return null;
        MapComponent_FishStock floor = MapComponent_FishStock.Of(map);
        if (!floor.InNursery(cell)) return null;
        return "Spearfishing_ReefNurseryReadout".Translate(floor.NurseryGrownCount, floor.NurseryWaitingCount);
    }
}

// Paints bare sea floor of fishing ocean into the nursery: what the "Restore sea floor" order accepted, with its refusals.
public class Designator_ReefNurseryExpand : Designator_ReefNursery
{
    public Designator_ReefNurseryExpand()
    {
        defaultLabel = "Spearfishing_DesignatorReefNurseryExpand".Translate();
        defaultDesc = "Spearfishing_DesignatorReefNurseryExpandDesc".Translate();
        icon = ContentFinder<Texture2D>.Get("UI/Designators/Spearfishing_RestoreSeaFloor");
        soundDragSustain = SoundDefOf.Designate_DragAreaAdd;
        soundDragChanged = SoundDefOf.Designate_DragZone_Changed;
        soundSucceeded = SoundDefOf.Designate_ZoneAdd;
    }

    public override AcceptanceReport CanDesignateCell(IntVec3 c)
    {
        if (!c.InBounds(Map) || c.Fogged(Map)) return false;
        if (!FishStockManagement.On) return false;
        if (HabitatRestoration.IsMarked(Map, c)) return false;
        if (!WavesBridge.IsSea(c.GetTerrain(Map))) return "Spearfishing_RestoreRefused_NotSea".Translate();
        // A culled urchin cell looks bare but keeps its reef or kelp mark, and grows it back on its own.
        if (Floor.IsRecovering(c)) return "Spearfishing_RestoreRefused_Recovering".Translate();
        if (Floor.MarkAt(c) != FloorMark.Bare) return "Spearfishing_RestoreRefused_NotBare".Translate();
        return AcceptanceReport.WasAccepted;
    }

    public override void DesignateSingleCell(IntVec3 c) => Floor.PaintNursery(c, true);
}

// Takes any nursery cell out of the nursery. Grown floor on it stays.
public class Designator_ReefNurseryClear : Designator_ReefNursery
{
    public Designator_ReefNurseryClear()
    {
        defaultLabel = "Spearfishing_DesignatorReefNurseryClear".Translate();
        defaultDesc = "Spearfishing_DesignatorReefNurseryClearDesc".Translate();
        // Vanilla's clear-area icon, as its allowed-area clear tool uses.
        icon = ContentFinder<Texture2D>.Get("UI/Designators/AreaAllowedClear");
        soundDragSustain = SoundDefOf.Designate_DragAreaDelete;
        soundDragChanged = null;
        soundSucceeded = SoundDefOf.Designate_ZoneDelete;
    }

    public override AcceptanceReport CanDesignateCell(IntVec3 c) => c.InBounds(Map) && Floor.InNursery(c);

    public override void DesignateSingleCell(IntVec3 c) => Floor.PaintNursery(c, false);
}
