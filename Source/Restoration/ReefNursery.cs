using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace Spearfishing;

// The reef nursery of one map (ADR 0022): the bare sea floor the player painted for the starter to grow into, one bool per cell,
// owned and saved by MapComponent_FishStock. It is drawn with vanilla's CellBoolDrawer, the way vanilla draws the home area,
// while the "show reef nursery" setting is on or a nursery tool is selected (ticket 09), with grown cells fainter than
// waiting ones. It is deliberately not an Area in the AreaManager: AreaManager.ExposeData loads its list with LookMode.Deep,
// so without the mod a custom Area loads as null and breaks UpdateAllAreasLinks and AreaManagerUpdate (RimWorld 1.7.5014).
// This grid goes with the component, which a save without the mod drops whole.
public sealed class ReefNursery : ICellBoolGiver
{
    // Areas draw at render queue 3650 (Verse.Area), over the map's water layers.
    private const int RenderQueue = 3650;

    private static readonly Color SeaGreen = new(0.2f, 0.95f, 0.65f);

    // A grown cell's vertex colour: the drawer multiplies it into the sea green, so grown floor shows a much fainter tint
    // and what stays bright is the sea floor that has not grown into reef or kelp yet.
    private static readonly Color GrownShade = new(1f, 1f, 1f, 0.3f);

    private readonly Map map;
    private readonly System.Func<int, bool> isGrown;
    private BoolGrid grid;
    private CellBoolDrawer drawer;

    // The opacity the drawer's material was made with; the setting is read each frame the nursery is drawn.
    private float drawnOpacity = -1f;

    public ReefNursery(Map map, System.Func<int, bool> isGrown)
    {
        this.map = map;
        this.isGrown = isGrown;
    }

    public int Count => grid?.TrueCount ?? 0;

    // The nursery's cell indices beside the grid: BoolGrid.ActiveCells walks the array from its first true cell to its last,
    // and the work giver and the readout's counts list the nursery often, so they read this set instead of scanning the map.
    private readonly HashSet<int> indices = new();

    public IEnumerable<IntVec3> Cells
    {
        get
        {
            foreach (int index in indices) yield return map.cellIndices.IndexToCell(index);
        }
    }

    public bool this[IntVec3 cell] => grid != null && cell.InBounds(map) && grid[cell];

    public bool this[int index] => grid != null && grid[index];

    public void Set(IntVec3 cell, bool value)
    {
        if (!cell.InBounds(map) || this[cell] == value) return;
        grid ??= new BoolGrid(map);
        grid[cell] = value;
        int index = map.cellIndices.CellToIndex(cell);
        if (value) indices.Add(index);
        else indices.Remove(index);
        Version++;
        drawer?.SetDirty();
    }

    // Idempotent: the management gate runs it again on maps already clear.
    public void Clear()
    {
        if (Count == 0) return;
        grid.Clear();
        indices.Clear();
        Version++;
        drawer?.SetDirty();
    }

    // Counts every change, so cached counts know when to refresh.
    public int Version { get; private set; }

    // A nursery cell grew or lost its grown floor: its shade changes.
    public void Notify_ShadeChanged(int index)
    {
        if (this[index]) drawer?.SetDirty();
    }

    // As vanilla's Area.MarkForDraw: only the map on screen, and never in screenshot mode.
    public void MarkForDraw()
    {
        if (map != Find.CurrentMap || Find.ScreenshotModeHandler.Active) return;
        // Opacity 1 here: the setting comes in through Color's alpha, which the drawer multiplies in, so a new setting needs
        // only a new material (Notify_ColorChanged), not a new drawer and its meshes.
        drawer ??= new CellBoolDrawer(this, map.Size.x, map.Size.z, RenderQueue, 1f);
        float opacity = ReefNurseryOverlay.Opacity;
        if (opacity != drawnOpacity)
        {
            if (drawnOpacity >= 0f) drawer.Notify_ColorChanged();
            drawnOpacity = opacity;
        }
        drawer.MarkForDraw();
        MarkedForDraw = true;
    }

    // True when this frame's update drew the nursery: what the overlay setting and the tools decided, for the developer tests.
    public bool Drawn { get; private set; }

    private bool MarkedForDraw { get; set; }

    // Every frame for this map. The setting marks the nursery for draw here; a selected tool marks it in its own update.
    public void Update()
    {
        if (Count > 0 && ReefNurseryOverlay.ShownByDefault) MarkForDraw();
        Drawn = MarkedForDraw;
        MarkedForDraw = false;
        drawer?.CellBoolDrawerUpdate();
    }

    // Saved only while it has cells, so a map without a nursery saves nothing.
    public void ExposeData()
    {
        bool saving = Scribe.mode == LoadSaveMode.Saving;
        if (saving && Count == 0) return;
        BoolGrid saved = saving ? grid : null;
        Scribe_Deep.Look(ref saved, "reefNursery");
        if (Scribe.mode != LoadSaveMode.LoadingVars) return;
        grid = saved != null && saved.MapSizeMatches(map) ? saved : null;
        // The one full walk of the grid, on load.
        indices.Clear();
        if (grid != null)
            foreach (IntVec3 cell in grid.ActiveCells) indices.Add(map.cellIndices.CellToIndex(cell));
        Version++;
        drawer?.SetDirty();
    }

    // The setting's opacity rides in the alpha, which CellBoolDrawer multiplies by its own (1 here).
    public Color Color => new(SeaGreen.r, SeaGreen.g, SeaGreen.b, drawnOpacity >= 0f ? drawnOpacity : ReefNurseryOverlay.Opacity);

    public bool GetCellBool(int index) => this[index];

    // Waiting cells keep the full sea green; grown ones a faint tint of it.
    public Color GetCellExtraColor(int index) => isGrown(index) ? GrownShade : Color.white;
}
