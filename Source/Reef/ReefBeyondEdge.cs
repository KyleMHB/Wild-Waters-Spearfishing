using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.Noise;

namespace Spearfishing;

// Reef and kelp beyond the map edge while Endless Horizon draws it (horizon-edge ticket 02, ADRs 0021 and 0024): EdgeReefLayout fed from
// the map. Terrain comes from HorizonBridge (the map's own inside it, Endless Horizon's beyond), the tuning from GenStep_Reef,
// the kelp look from the tile's temperature as on the map, and the carry-over from the reef grid's generated marks, so barrens
// and restored floor don't carry over. The two noises are seeded from the map's tile and a fixed seed part, never from Rand,
// so the reef beyond the edge is the same every load. One layout is made per ring, by Spearfishing's build step (HorizonEdge),
// in slices: never for barrens, restoration or a soft surf change on their own.
//
// The floor overlays draw it on the edge strips and on the map's border sections, whose fade reaches one cell past the edge:
// both read the same marks on both sides of the border, so a patch's fade doesn't dip on the seam.
public static class ReefBeyondEdge
{
    // Cells past the edge that copy the nearest edge cell's reef or kelp before the new noise is used.
    public const int CarryOverBand = 6;

    private const int SeedPart = 731402117;

    // Rows of terrain read per slice of the build step.
    private const int RowsPerSlice = 32;

    internal static readonly System.Type[] FloorLayers = { typeof(SectionLayer_Reef), typeof(SectionLayer_KelpBrown), typeof(SectionLayer_KelpOlive) };

    // Rebuilds the map's border sections when the edge changes. Harmless without Endless Horizon: it is never raised.
    internal static void Initialize()
    {
        HorizonEdge.EdgeChanged += RebuildBorder;
    }

    // Registers the reef and kelp overlays on the edge strips (near sea, the shared test). They use no scope, so the map's own
    // border sections are not joined. From HorizonStartup only.
    internal static void RegisterEdgeLayers()
    {
        foreach (var type in FloorLayers) HorizonEdge.Register(type, null, shore: false, joinMapEdge: false);
    }

    // The reef beyond the edge for edge work now (the ring being built, inside a build), or null while the edge isn't active.
    public static EdgeReefLayout For(Map map) => HorizonEdge.RingFor(map)?.Reef;

    // A map section's lookup, outside the horizon edge's own callbacks, so always the ring on screen: an error turns the
    // extension off, not the map's overlay.
    internal static EdgeReefLayout ForMapSection(Map map) => HorizonBridge.AskFromMap(map, static m =>
    {
        HorizonBridge.ThrowIfMapLookupSimulated("reef"); // not translated
        return HorizonEdge.RingOnScreen(m)?.Reef;
    }, null, "laying out the reef beyond the edge threw"); // not translated

    // The build step's part: lays the ring's reef out, reading the terrain over the map and the ring in slices of rows.
    internal static IEnumerable<bool> Lay(Map map, HorizonEdge.Ring ring)
    {
        var terrain = TerrainBuffer(map, ring.Width);
        if (terrain != null)
        {
            for (int z = -ring.Width; z < map.Size.z + ring.Width; z += RowsPerSlice)
            {
                if (!ReadRows(map, ring.Width, z, System.Math.Min(z + RowsPerSlice, map.Size.z + ring.Width) - 1, terrain))
                {
                    terrain = null;
                    break;
                }
                yield return true;
            }
        }
        ring.Reef = Make(map, ring.Width, terrain, null);
    }

    // A fresh layout, read in one go. temperature overrides the tile's (developer tests only).
    internal static EdgeReefLayout Generate(Map map, int ring, float? temperature)
    {
        var terrain = TerrainBuffer(map, ring);
        if (terrain != null && !ReadRows(map, ring, -ring, map.Size.z + ring - 1, terrain)) terrain = null;
        return Make(map, ring, terrain, temperature);
    }

    // The empty terrain grid over the map and the ring, or null when the map's reef grid holds no reef or kelp (nothing to carry
    // beyond the edge, so no terrain is read).
    private static TerrainDef[] TerrainBuffer(Map map, int ring)
    {
        var floor = MapComponent_FishStock.Of(map);
        return floor != null && floor.ReefCellCount + floor.KelpCellCount > 0 ? new TerrainDef[(map.Size.x + 2 * ring) * (map.Size.z + 2 * ring)] : null;
    }

    // Rows fromZ to toZ of the grid over the map and the ring into `into` (row order, from -ring).
    private static bool ReadRows(Map map, int ring, int fromZ, int toZ, TerrainDef[] into)
    {
        int width = map.Size.x + 2 * ring;
        var rows = CellRect.FromLimits(-ring, fromZ, map.Size.x + ring - 1, toZ);
        var buffer = new TerrainDef[rows.Area];
        if (!HorizonBridge.CopyTerrain(map, rows, buffer)) return false;
        System.Array.Copy(buffer, 0, into, (fromZ + ring) * width, buffer.Length);
        return true;
    }

    // The layout from the terrain read (null: nothing beyond the edge, as for a map whose reef grid holds no marks).
    private static EdgeReefLayout Make(Map map, int ring, TerrainDef[] terrain, float? temperature)
    {
        var floor = MapComponent_FishStock.Of(map);
        var gen = GenStep_Reef.Settings;
        var tuning = new ReefTuning
        {
            MinShoreDistance = gen.minShoreDistance, MaxShoreDistance = gen.maxShoreDistance,
            NearThreshold = gen.nearThreshold, FarThreshold = gen.farThreshold,
            KelpNearThreshold = gen.kelpNearThreshold, KelpFarThreshold = gen.kelpFarThreshold,
            KelpMinShoreDistance = gen.kelpMinShoreDistance, KelpFadeCells = gen.kelpFadeCells, KelpFadeRaise = gen.kelpFadeRaise,
        };
        int seed = Gen.HashCombineInt(map.Tile.tileId, SeedPart);
        var reefNoise = new Perlin(gen.noiseFrequency, 2.0, 0.5, 3, seed, QualityMode.Medium);
        var kelpNoise = new Perlin(gen.noiseFrequency, 2.0, 0.5, 3, Gen.HashCombineInt(seed, 1), QualityMode.Medium);
        FloorMark kelp = gen.KelpFor(temperature ?? Find.WorldGrid[map.Tile].temperature);
        int width = map.Size.x + 2 * ring;
        return new EdgeReefLayout(map.Size.x, map.Size.z, ring, CarryOverBand,
            (x, z) => Kind(terrain[(z + ring) * width + x + ring]), (x, z) => floor.GeneratedMarkAt(new IntVec3(x, 0, z)),
            tuning, kelp, (x, z) => reefNoise.GetValue(x, 0.0, z), (x, z) => kelpNoise.GetValue(x, 0.0, z), terrain != null);
    }

    private static EdgeTerrain Kind(TerrainDef def) =>
        def == null ? EdgeTerrain.None
        : !HorizonBridge.IsOcean(def) ? EdgeTerrain.Land
        : def == TerrainDefOf.WaterOceanDeep ? EdgeTerrain.Deep
        : EdgeTerrain.Shallow;

    // The map's floor overlays in the sections along its border, whose edge fade reads the cells beyond it.
    private static void RebuildBorder(Map map)
    {
        int w = map.Size.x, h = map.Size.z, step = Section.Size;
        var done = new HashSet<Section>();
        for (int x = 0; x < w; x += step) { Rebuild(new IntVec3(x, 0, 0)); Rebuild(new IntVec3(x, 0, h - 1)); }
        for (int z = 0; z < h; z += step) { Rebuild(new IntVec3(0, 0, z)); Rebuild(new IntVec3(w - 1, 0, z)); }
        Rebuild(new IntVec3(w - 1, 0, h - 1));

        void Rebuild(IntVec3 cell)
        {
            var section = map.mapDrawer?.SectionAt(cell);
            if (section == null || !done.Add(section)) return;
            foreach (var type in FloorLayers) section.GetLayer(type)?.Regenerate();
        }
    }

    // ---- Developer tests only ----

    // A map border section's lookup, as the floor overlays ask it.
    public static EdgeReefLayout ForMapSectionForDeveloperTests(Map map) => ForMapSection(map);

    // A layout laid out afresh, as a new ring would, optionally at another temperature.
    public static EdgeReefLayout GenerateForDeveloperTests(Map map, float? temperature = null) =>
        HorizonBridge.EdgeActive(map) ? Generate(map, HorizonBridge.RingWidth(map), temperature) : null;
}
