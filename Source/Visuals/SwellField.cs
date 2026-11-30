using System.Runtime.CompilerServices;
using Verse;

namespace Spearfishing;

// Soft surf's own swell field for one map (ticket 07): SwellLayout run on the map's sea, so the open-sea swell reaches the
// map edge instead of stopping where Waves' distance field stops counting. Built the first time the swell layer builds on a
// map while soft surf is applied, so nothing is built while it is off; cached per map in a weak table, so it goes with the
// map, and dropped for every map when soft surf is removed. Nothing in it runs per frame.
//
// While Endless Horizon draws the sea beyond the edge (spec .scratch/horizon-api), the field also covers its ring, with the sea
// there from Endless Horizon's terrain, so the distances and the phase run on past the edge as one field and the swell on the
// map and on the strips beyond it meet without a seam. The field is built for one of Spearfishing's rings (HorizonEdge.Ring):
// while Endless Horizon builds a new ring in the background, the swell on its strips reads a field built for that pending ring
// (kept per ring); once the ring is on screen the map's own field takes that same field over and the map's swell sections are
// rebuilt with it, so both sides always read the same field and it is built once per ring. An Endless Horizon error belongs
// to the horizon edge's breaker, never soft surf's: asked from the map it trips the horizon edge and the field is built for
// the map alone, so soft surf on the map stays applied.
//
// A terrain change that turns sea into land or back marks the field stale. The field reaches far, so a change can move the
// swell on sections RimWorld does not rebuild for it; the next frame update rebuilds the field once and every swell
// section with it, and asks Endless Horizon to rebuild the edge's.
public sealed class SwellField
{
    // The map sections' field per map, and the edge strips' per ring.
    private static ConditionalWeakTable<Map, SwellField> fields = new();
    private static ConditionalWeakTable<HorizonEdge.Ring, SwellField> ringFields = new();
    private static bool anyStale;

    private readonly Map map;
    // The grid: the map plus the ring on each side (ring 0 without the edge), cells from (-ring, -ring).
    private int ring, width, height;
    // The ring the field was built for; null for a map-only field.
    private HorizonEdge.Ring edgeRing;
    private bool[] sea;
    private float[] distance, phase;
    // regenerate: the map's swell sections were built on another field; refreshEdge: so were the edge's.
    private bool stale = true, regenerate, refreshEdge;

    private SwellField(Map map)
    {
        this.map = map;
    }

    // The field for a swell layer, built now if it is missing, stale or was built for another ring. Null when the map has no
    // shore at all. onEdge: asked by a swell layer on a strip beyond the edge, inside the horizon edge's own guard, so an
    // Endless Horizon error is left to reach it; it reads the ring being built. Otherwise (a map section, inside soft surf's
    // guard) Endless Horizon is asked through HorizonBridge.AskFromMap: an error there turns off only the horizon edge, and the
    // field falls back to the map.
    public static SwellField For(Map map, bool onEdge)
    {
        if (onEdge) return ForEdge(map);
        var field = fields.GetValue(map, static m => new SwellField(m));
        var now = CurrentRing(map);
        if (field.stale) field.Make(now);
        else if (field.edgeRing != now)
        {
            // The map's own swell sections were built on the old field: rebuild them with it (RegenerateIfStale).
            field.Make(now);
            field.regenerate = true;
            anyStale = true;
        }
        return field.phase == null ? null : field;
    }

    // An edge strip's field: the map's own when it was built for the same ring, else one kept for that ring.
    private static SwellField ForEdge(Map map)
    {
        var ring = HorizonEdge.RingFor(map);
        if (ring == null) return null;
        if (fields.TryGetValue(map, out var mine) && !mine.stale && mine.edgeRing == ring) return mine.phase == null ? null : mine;
        var field = ringFields.GetValue(ring, _ => new SwellField(map));
        if (field.stale) field.Build(ring, onEdge: true);
        return field.phase == null ? null : field;
    }

    // The ring on screen, asked from the map.
    private static HorizonEdge.Ring CurrentRing(Map map) =>
        HorizonBridge.AskFromMap(map, static m => HorizonEdge.RingOnScreen(m), null, "reading the edge for the swell threw"); // not translated

    // Builds the map's field for a ring, taking over the field the edge's strips built for it when there is one.
    private void Make(HorizonEdge.Ring now)
    {
        if (now != null && ringFields.TryGetValue(now, out var built) && !built.stale && built.edgeRing == now)
        {
            stale = false;
            ring = built.ring;
            width = built.width;
            height = built.height;
            edgeRing = built.edgeRing;
            sea = built.sea;
            distance = built.distance;
            phase = built.phase;
            return;
        }
        Build(now, onEdge: false);
    }

    private void Build(HorizonEdge.Ring withRing, bool onEdge)
    {
        stale = false;
        bool withEdge = withRing != null &&
                        (onEdge ? FillSea(withRing) : HorizonBridge.AskFromMap((field: this, withRing), static a => a.field.FillSea(a.withRing), false, "building the swell beyond the edge threw")); // not translated
        if (!withEdge)
        {
            FillSea(null);
            if (withRing != null)
            {
                // Sections built before the error read the field with the ring: rebuild them on this one (RegenerateIfStale).
                regenerate = true;
                anyStale = true;
            }
        }
        BuildsForDeveloperTests++;
        var layout = SwellLayout.Build(sea, width, height);
        distance = layout?.Distance;
        phase = layout?.Phase;
    }

    // The sea mask: the map's, plus the ring's beyond the edge from Endless Horizon's terrain. False when Endless Horizon gave
    // no terrain (the field is then filled for the map alone).
    private bool FillSea(HorizonEdge.Ring withRing)
    {
        edgeRing = withRing;
        ring = withRing?.Width ?? 0;
        width = map.Size.x + 2 * ring;
        height = map.Size.z + 2 * ring;
        sea = new bool[width * height];
        TerrainDef[] terrain = null;
        if (withRing != null)
        {
            HorizonBridge.ThrowIfMapLookupSimulated("swell"); // not translated
            terrain = new TerrainDef[width * height];
            if (!HorizonBridge.CopyTerrain(map, CellRect.FromLimits(-ring, -ring, map.Size.x + ring - 1, map.Size.z + ring - 1), terrain))
            {
                edgeRing = null;
                return false;
            }
        }
        var grid = map.terrainGrid;
        for (int z = 0; z < height; z++)
            for (int x = 0; x < width; x++)
            {
                var cell = new IntVec3(x - ring, 0, z - ring);
                sea[z * width + x] = IsSea(terrain == null ? grid.BaseTerrainAt(cell) : terrain[z * width + x], cell.InBounds(map));
            }
        return true;
    }

    // Sea for the swell: the ocean under any floor or bridge laid over it, as the shore Waves lays its surf along. Beyond the
    // edge, Endless Horizon's terrain; a cell it has no terrain for counts as sea, so it never draws a shore of its own.
    private static bool IsSea(TerrainDef terrain, bool onMap) => terrain == null ? !onMap : WavesBridge.IsSea(terrain);

    // The distance from the shore and the swell's offshore phase at a mesh corner, in map coordinates: the mean of the cells
    // round it, as Waves samples its own field at corners. Past the grid it carries the grid's edge on.
    public float Distance(int x, int z) => SwellLayout.Corner(distance, width, height, x + ring, z + ring);

    public float Phase(int x, int z) => SwellLayout.Corner(phase, width, height, x + ring, z + ring);

    // From the terrain change hook (Patch_TerrainGrid_DoTerrainChangedEffects): marks the field stale when a cell turned from sea to land or back.
    internal static void Notify_TerrainChanged(Map map, IntVec3 cell)
    {
        if (!SoftSurf.Applied || map == null || !fields.TryGetValue(map, out var field) || field.stale || field.sea == null) return;
        if (!cell.InBounds(map) || IsSea(map.terrainGrid.BaseTerrainAt(cell), true) == field.sea[(cell.z + field.ring) * field.width + cell.x + field.ring]) return;
        field.MarkStale();
        field.regenerate = true;
        field.refreshEdge = true;
        anyStale = true;
    }

    // Stale after a sea or land change: built again from the terrain, never taken over from the field its ring's strips built
    // before the change.
    private void MarkStale()
    {
        stale = true;
        if (edgeRing != null) ringFields.Remove(edgeRing);
    }

    // From soft surf's frame update: after a sea or land change, or a new ring on screen, rebuilds the field and every swell
    // section of its map once; after a sea or land change also asks Endless Horizon to rebuild the edge's (a new ring already
    // brought its own). Otherwise a flag check, and with Endless Horizon a ring check per map.
    internal static void RegenerateIfStale()
    {
        if (HorizonBridge.Available)
            foreach (var map in Find.Maps)
                if (fields.TryGetValue(map, out var field) && !field.stale && field.sea != null && field.edgeRing != CurrentRing(map))
                {
                    field.stale = true;
                    field.regenerate = true;
                    anyStale = true;
                }
        if (!anyStale) return;
        anyStale = false;
        foreach (var map in Find.Maps)
            if (fields.TryGetValue(map, out var field) && field.regenerate)
            {
                field.regenerate = false;
                map.mapDrawer.RegenerateLayerNow(typeof(SectionLayer_Swell));
                if (!field.refreshEdge) continue;
                field.refreshEdge = false;
                HorizonBridge.RequestRefresh(map);
            }
    }

    // Drops every map's field, when soft surf is removed.
    internal static void Clear()
    {
        fields = new ConditionalWeakTable<Map, SwellField>();
        ringFields = new ConditionalWeakTable<HorizonEdge.Ring, SwellField>();
        anyStale = false;
    }

    // ---- Developer tests only ----

    // Marks the map's field stale, so the next swell build builds it again.
    public static void ForgetForDeveloperTests(Map map)
    {
        if (map != null && fields.TryGetValue(map, out var field)) field.MarkStale();
    }

    // How many fields were built this session, so a case can see the map's swell rebuilt after the edge appeared.
    public static int BuildsForDeveloperTests { get; private set; }

    // The ring the map's field covers (0 for a map-only field), and whether it was built for the ring on screen; -1 and false
    // without a field.
    public static int RingForDeveloperTests(Map map) => map != null && fields.TryGetValue(map, out var f) && f.sea != null ? f.ring : -1;

    public static bool CurrentForDeveloperTests(Map map) => map != null && fields.TryGetValue(map, out var f) && f.sea != null && !f.stale && f.edgeRing == CurrentRing(map);

    // The field's distance and phase at a corner, for a case checking they run on across the edge; null without a field.
    public static (float distance, float phase)? CornerForDeveloperTests(Map map, int x, int z) =>
        map != null && fields.TryGetValue(map, out var f) && f.phase != null ? (f.Distance(x, z), f.Phase(x, z)) : null;
}
