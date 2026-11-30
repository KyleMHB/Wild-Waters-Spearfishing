using System.Collections.Generic;
using System.Linq;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Spearfishing;

// The stringer on a diver carrying catch (readability ticket 01), so catches piling up show on screen. Drawn from the first
// catch until the fish are dropped ashore: nothing with an empty stringer, and never for a snorkeler, whose trip is not a
// dive trip. A trip that ends away from dry land (drafted, or an exhausted buoy wearer floating home) puts the catch in the
// inventory, and the stringer stays drawn while the pawn still carries those fish, until they are dropped or unloaded. That
// leg is not saved: after a load it is not drawn. The stage follows the fill over the stringer's capacity, in thirds rounded
// up: a few fish, about half, full.
//
// The art is the user's pick, candidate A, the cord loop (art/stringer/APPROVAL.md).
//
// Our own Graphics.DrawMesh, like the buoy afloat and the swim spear, because a worn graphic would need a worn item and the
// game drops apparel from a swimmer's draw. On land the hanging layer (Graphic_Multi, four facings) sits at the pawn's left
// hip, over the body like a belt. In the water it trails at the swimmer's left side, opposite the spear and the buoy, turned
// with the dive visuals' heading (face down or up), or with the facing when there is none. The cutout shader at the pawn's
// altitude keeps it in the pawn's own place among the water layers, so the shore veil covers it as it covers the pawn. Under
// the water it is hidden with the pawn (DiveVisuals.LookOf), and the dive shadow stands in.
//
// The dive visuals setting does not turn it off: like the buoy afloat, it shows gameplay (the catch so far), not water
// effects. With the setting off a diving pawn stays in view, and so does their stringer.
//
// Cost: the dive trip registers its driver here when its toils are built (again on load), CarryCatch registers a pawn
// carrying a catch home, and the frame hook returns at once while both lists are empty. Read only: nothing here changes the catch, the stock or the random stream, and nothing is saved.
public static class StringerDraw
{
    public const int Stages = 3;
    private const string Hanging = "Things/Spearfishing/Stringer/Stringer_", Afloat = "Things/Spearfishing/Stringer/StringerAfloat_"; // not translated
    private const float LayerSize = 1f;
    // Over the body and its worn layers, like a belt.
    private const float OverBody = 0.032f;
    // Under the sunk head of a swimmer.
    private const float UnderHead = 0.05f;
    // The afloat layer's centre from the body's centre in the heading's frame (right, forward): left of the body, and back so
    // the tie point at the top of the layer sits beside the swimmer.
    private static readonly Vector3 AfloatAt = new(-0.42f, 0f, -0.35f);

    private sealed class Carrier
    {
        public JobDriver_DiveTrip Driver;
        public Pawn Pawn;
        public Game Game;
    }

    // A pawn carrying a trip's catch home in the inventory, after the trip ended away from dry land: the fish of each species
    // that went in, so fish the pawn held before or picks up later never count.
    private sealed class Home
    {
        public Pawn Pawn;
        public Game Game;
        public Dictionary<ThingDef, int> Fish;
        // CarriedHome's answer and the frame it was counted on: the frame hook asks on every map's update, and again to draw.
        public int Carried, CarriedFrame = -1;
    }

    private static readonly List<Carrier> carriers = new();
    private static readonly List<Home> homes = new();
    private static Graphic[] hanging, afloat;

    // Developer diagnostics: stringer draws since the game started, and, for the developer tests only, each one's pawn,
    // stage, whether it was the afloat layer, and the layer's centre as drawn. Null in play.
    public static int Drawn { get; private set; }
    public static System.Action<Pawn, int, bool, Vector3> DrawnHook;

    // The stage for this many fish on a stringer of this capacity: 0 for none, then thirds of the capacity rounded up.
    public static int StageFor(int fish, int capacity)
    {
        if (fish <= 0) return 0;
        capacity = Mathf.Max(1, capacity);
        return Mathf.Clamp((fish * Stages + capacity - 1) / capacity, 1, Stages);
    }

    internal static void Register(JobDriver_DiveTrip driver)
    {
        carriers.RemoveAll(c => c.Game != Current.Game);
        for (int i = 0; i < carriers.Count; i++)
            if (carriers[i].Driver == driver) return;
        carriers.Add(new Carrier { Driver = driver, Pawn = driver.pawn, Game = Current.Game });
    }

    // The trip ended away from dry land and its catch went into the inventory (SpearfishingUtility.CarryCatch): the stringer
    // stays drawn on the swim or float home, and ashore, until those fish are dropped or unloaded (the user, 2026-11-21). A
    // pawn still carrying an earlier trip's catch adds this one to it, species by species.
    public static void CarryHome(Pawn pawn, Dictionary<ThingDef, int> fish)
    {
        homes.RemoveAll(h => h.Game != Current.Game);
        if (pawn == null || fish.Values.Sum() <= 0) return;
        Home home = homes.FirstOrDefault(h => h.Pawn == pawn);
        if (home == null)
        {
            homes.Add(new Home { Pawn = pawn, Game = Current.Game, Fish = new Dictionary<ThingDef, int>(fish) });
            return;
        }
        foreach (KeyValuePair<ThingDef, int> species in fish)
            home.Fish[species.Key] = (home.Fish.TryGetValue(species.Key, out int carried) ? carried : 0) + species.Value;
        home.CarriedFrame = -1;
    }

    // How many of this def the pawn holds in the inventory.
    public static int HeldOf(Pawn pawn, ThingDef def)
    {
        var held = pawn.inventory?.innerContainer;
        if (held == null) return 0;
        int n = 0;
        for (int i = 0; i < held.Count; i++)
            if (held[i].def == def) n += held[i].stackCount;
        return n;
    }

    // The trip's catch the pawn still carries home: per species, what went in, or fewer once some were dropped. Counted once
    // a frame.
    private static int CarriedHome(Home home)
    {
        if (home.CarriedFrame == Time.frameCount) return home.Carried;
        int n = 0;
        foreach (KeyValuePair<ThingDef, int> species in home.Fish) n += Mathf.Min(species.Value, HeldOf(home.Pawn, species.Key));
        home.Carried = n;
        home.CarriedFrame = Time.frameCount;
        return n;
    }

    // Called once per map per frame (Map.MapUpdate postfix).
    internal static void MapUpdate(Map map)
    {
        if (carriers.Count == 0 && homes.Count == 0) return;
        for (int i = carriers.Count - 1; i >= 0; i--)
        {
            var c = carriers[i];
            if (c.Game != Current.Game || c.Pawn == null || !c.Pawn.Spawned || c.Pawn.jobs?.curDriver != c.Driver) carriers.RemoveAt(i);
        }
        for (int i = homes.Count - 1; i >= 0; i--)
        {
            var h = homes[i];
            // Fish dropped, unloaded or eaten, or the pawn gone: the walk home is over, whatever is in the inventory later.
            if (h.Game != Current.Game || !h.Pawn.Spawned || h.Pawn.Dead || CarriedHome(h) <= 0) homes.RemoveAt(i);
        }
        if ((carriers.Count == 0 && homes.Count == 0) || !WorldRendererUtility.DrawingMap || Find.CurrentMap != map) return;
        for (int i = 0; i < carriers.Count; i++)
        {
            var c = carriers[i];
            if (c.Pawn.Map != map || c.Driver.FishOnStringer <= 0) continue;
            Draw(c.Pawn, c.Driver.FishOnStringer);
        }
        for (int i = 0; i < homes.Count; i++)
        {
            var h = homes[i];
            // One stringer a pawn: a new trip that has caught fish shows its own.
            if (h.Pawn.Map != map || h.Pawn.jobs?.curDriver is JobDriver_DiveTrip { FishOnStringer: > 0 }) continue;
            Draw(h.Pawn, CarriedHome(h));
        }
    }

    private static void Draw(Pawn pawn, int fish)
    {
        if (DiveVisuals.LookOf(pawn) == DiveVisuals.Look.Hidden) return;
        int stage = StageFor(fish, SpearfishingUtility.StringerCapacity(pawn));
        EnsureGraphics();
        if (Swimming(pawn)) DrawAfloat(pawn, stage);
        else DrawHanging(pawn, stage);
    }

    private static bool Swimming(Pawn pawn) =>
        WavesBridge.KnowsSwimming ? WavesBridge.IsSwimming(pawn) : pawn.Position.GetTerrain(pawn.Map).IsWater;

    private static void DrawHanging(Pawn pawn, int stage)
    {
        Rot4 facing = pawn.Rotation;
        // The left hip as each facing shows it, in cells from the body's centre; facing east the left hip is away from the
        // viewer, so the stringer peeks out at the back of the hip (it would not read hidden behind the body).
        Vector3 hip = facing.AsInt switch
        {
            0 => new Vector3(-0.30f, 0f, -0.30f), // north
            1 => new Vector3(-0.16f, 0f, -0.30f), // east
            2 => new Vector3(0.30f, 0f, -0.30f), // south
            _ => new Vector3(0.10f, 0f, -0.30f), // west
        };
        Vector3 at = pawn.DrawPos + hip;
        at.y = pawn.DrawPos.y + OverBody;
        Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(at, Quaternion.identity, new Vector3(LayerSize, 1f, LayerSize)), hanging[stage - 1].MatAt(facing), 0);
        Notify(pawn, stage, false, at);
    }

    private static void DrawAfloat(Pawn pawn, int stage)
    {
        float heading = DiveVisuals.DiveShadowHeadingOf(pawn);
        if (float.IsNaN(heading)) heading = pawn.Rotation.AsAngle;
        Quaternion turn = Quaternion.AngleAxis(heading, Vector3.up);
        Vector3 at = pawn.DrawPos + turn * AfloatAt;
        at.y = pawn.DrawPos.y - UnderHead;
        Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(at, turn, new Vector3(LayerSize, 1f, LayerSize)), afloat[stage - 1].MatSingle, 0);
        Notify(pawn, stage, true, at);
    }

    private static void Notify(Pawn pawn, int stage, bool floating, Vector3 at)
    {
        Drawn++;
        DrawnHook?.Invoke(pawn, stage, floating, at);
    }

    private static void EnsureGraphics()
    {
        if (hanging != null) return;
        hanging = new Graphic[Stages];
        afloat = new Graphic[Stages];
        var size = new Vector2(LayerSize, LayerSize);
        for (int s = 0; s < Stages; s++)
        {
            hanging[s] = GraphicDatabase.Get<Graphic_Multi>(Hanging + (s + 1), ShaderDatabase.Cutout, size, Color.white);
            afloat[s] = GraphicDatabase.Get<Graphic_Single>(Afloat + (s + 1), ShaderDatabase.Cutout, size, Color.white);
        }
    }
}
