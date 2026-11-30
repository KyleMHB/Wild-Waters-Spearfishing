using System;
using System.Collections.Generic;

namespace Spearfishing;

// The terrain a cell holds for reef beyond the edge: only vanilla ocean is reef-able, any other terrain is land, and None is a
// cell nothing is known about (past Endless Horizon's ring), which is neither land nor crossed, as the open map edge is for
// GenStep_Reef.
public enum EdgeTerrain : byte
{
    None = 0,
    Land = 1,
    Shallow = 2,
    Deep = 3,
}

// GenStep_Reef's tuning values (Defs/MapGeneration/GenStep_Reef.xml), copied so the layout needs no RimWorld types.
public sealed class ReefTuning
{
    public int MinShoreDistance, MaxShoreDistance;
    public float NearThreshold, FarThreshold;
    public float KelpNearThreshold, KelpFarThreshold;
    public int KelpMinShoreDistance, KelpFadeCells;
    public float KelpFadeRaise;
}

// Reef and kelp beyond the map edge (horizon-edge ticket 02, spec "Reef and kelp beyond the edge", ADRs 0021 and 0024), laid out by
// GenStep_Reef's own rules over the map and the ring around it, [-ring, size + ring) on both axes: distance to land counted in
// steps across ocean, reef where the reef noise passes a threshold rising from near to far, kelp from the kelp noise on the
// cells that aren't reef, out of the shallows. GenStep_Reef's noise seed isn't saved, so the noises here are new ones; just
// past the edge, in the carry-over band, a cell copies the nearest edge cell's reef or kelp first, so a patch crossing the
// edge carries on. Only cells beyond the edge get marks; a map whose reef grid holds none gets none beyond it either.
// Terrain and distances are found when the layout is made; a mark is worked out the first time it is asked for and kept, so
// the noise only runs where something is drawn. Plain C# with no RimWorld references, so the unit tests compile it in.
public sealed class EdgeReefLayout
{
    private const byte Unknown = 255;

    private readonly int width, height, ring, band, gridWidth, gridHeight;
    private readonly EdgeTerrain[] terrain;
    private readonly int[] distance;
    private readonly byte[] marks;
    private readonly Func<int, int, FloorMark> mapMark;
    private readonly ReefTuning tuning;
    private readonly FloorMark kelp;
    private readonly Func<int, int, double> reefNoise, kelpNoise;
    private readonly bool any;

    // mapMark is the map's generated mark at an edge cell (only asked for map cells); kelp is the kelp look for the tile's
    // temperature, Bare for none.
    public EdgeReefLayout(int width, int height, int ring, int band, Func<int, int, EdgeTerrain> terrainAt, Func<int, int, FloorMark> mapMark,
        ReefTuning tuning, FloorMark kelp, Func<int, int, double> reefNoise, Func<int, int, double> kelpNoise, bool mapHasMarks)
    {
        this.width = width;
        this.height = height;
        this.ring = ring;
        this.band = band;
        this.mapMark = mapMark;
        this.tuning = tuning;
        this.kelp = kelp;
        this.reefNoise = reefNoise;
        this.kelpNoise = kelpNoise;
        any = mapHasMarks;
        gridWidth = width + 2 * ring;
        gridHeight = height + 2 * ring;
        int count = gridWidth * gridHeight;
        terrain = new EdgeTerrain[count];
        distance = new int[count];
        marks = new byte[count];
        if (!any) return;
        for (int i = 0; i < count; i++)
        {
            terrain[i] = terrainAt(i % gridWidth - ring, i / gridWidth - ring);
            marks[i] = Unknown;
        }
        FindShoreDistances();
    }

    public int Ring => ring;

    // Whether the map's reef grid held any marks, so anything can show beyond the edge.
    public bool Any => any;

    public bool Covers(int x, int z) => x >= -ring && z >= -ring && x < width + ring && z < height + ring;

    private bool OnMap(int x, int z) => x >= 0 && z >= 0 && x < width && z < height;

    private int Index(int x, int z) => (z + ring) * gridWidth + x + ring;

    public EdgeTerrain TerrainAt(int x, int z) => Covers(x, z) ? terrain[Index(x, z)] : EdgeTerrain.None;

    private static bool IsOcean(EdgeTerrain t) => t == EdgeTerrain.Shallow || t == EdgeTerrain.Deep;

    // Steps across ocean to the nearest land, 1 next to it; -1 off ocean or further than MaxShoreDistance.
    public int ShoreDistance(int x, int z) => Covers(x, z) ? distance[Index(x, z)] : -1;

    // The mark beyond the edge at a cell: Bare on map cells and outside the ring.
    public FloorMark MarkAt(int x, int z)
    {
        if (!any || !Covers(x, z) || OnMap(x, z)) return FloorMark.Bare;
        int i = Index(x, z);
        if (marks[i] == Unknown) marks[i] = (byte)Decide(x, z, i);
        return (FloorMark)marks[i];
    }

    private FloorMark Decide(int x, int z, int i)
    {
        if (!IsOcean(terrain[i])) return FloorMark.Bare;
        // The carry-over band: the nearest edge cell is the map cell the position clamps to, a corner for a corner.
        int ex = Math.Min(Math.Max(x, 0), width - 1), ez = Math.Min(Math.Max(z, 0), height - 1);
        if (Math.Max(Math.Abs(x - ex), Math.Abs(z - ez)) <= band)
        {
            var edge = mapMark(ex, ez);
            if (edge == FloorMark.Reef || edge.IsKelp()) return edge;
        }
        int dist = distance[i];
        if (dist < tuning.MinShoreDistance) return FloorMark.Bare;
        float span = Math.Max(1, tuning.MaxShoreDistance - tuning.MinShoreDistance);
        float along = (dist - tuning.MinShoreDistance) / span;
        if (reefNoise(x, z) > Lerp(tuning.NearThreshold, tuning.FarThreshold, along)) return FloorMark.Reef;
        if (kelp != FloorMark.Bare && dist >= tuning.KelpMinShoreDistance && kelpNoise(x, z) > KelpThreshold(dist, along)) return kelp;
        return FloorMark.Bare;
    }

    private float KelpThreshold(int dist, float along)
    {
        float fade = tuning.KelpFadeCells > 0 ? 1f - Clamp01((dist - tuning.KelpMinShoreDistance) / (float)tuning.KelpFadeCells) : 0f;
        return Lerp(tuning.KelpNearThreshold, tuning.KelpFarThreshold, along) + tuning.KelpFadeRaise * fade;
    }

    private static float Clamp01(float t) => t < 0f ? 0f : t > 1f ? 1f : t;

    private static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

    // Breadth-first from the ocean cells that touch land, as GenStep_Reef, over the map and the ring together.
    private void FindShoreDistances()
    {
        var queue = new Queue<int>();
        for (int i = 0; i < distance.Length; i++)
        {
            distance[i] = -1;
            if (!IsOcean(terrain[i])) continue;
            int x = i % gridWidth, z = i / gridWidth;
            if (Land(x - 1, z) || Land(x + 1, z) || Land(x, z - 1) || Land(x, z + 1))
            {
                distance[i] = 1;
                queue.Enqueue(i);
            }
        }
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            int next = distance[i] + 1;
            if (next > tuning.MaxShoreDistance) continue;
            int x = i % gridWidth, z = i / gridWidth;
            Visit(x - 1, z);
            Visit(x + 1, z);
            Visit(x, z - 1);
            Visit(x, z + 1);

            void Visit(int gx, int gz)
            {
                if (gx < 0 || gz < 0 || gx >= gridWidth || gz >= gridHeight) return;
                int n = gz * gridWidth + gx;
                if (distance[n] != -1 || !IsOcean(terrain[n])) return;
                distance[n] = next;
                queue.Enqueue(n);
            }
        }

        bool Land(int gx, int gz) => gx >= 0 && gz >= 0 && gx < gridWidth && gz < gridHeight && terrain[gz * gridWidth + gx] == EdgeTerrain.Land;
    }
}
