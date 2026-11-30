using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Spearfishing;

// The buoy beside a pawn floating home on it (ticket 44), so the slow swim reads as a rescue. Look D, "alongside, no arm"
// (art/buoy-afloat, provisional in each buoy's APPROVAL.md): the worn buoy floats lengthwise at the swimmer's right side, half
// sunk, a little behind the head, with a gentle bob and drift. No rope is drawn to the pawn.
//
// Waves draws a floating pawn in its plain swimmer look (the body hidden, the head sunk 0.5 cells, four facings), so the art
// is one 2-cell layer per facing (Graphic_Multi), centred on where the game draws the swimmer's head and drawn under it. A worn
// graphic can't do this: it would also draw ashore, and the game drops apparel from a swimmer's draw. So it is our own
// Graphics.DrawMesh, like the swim spear, shown only while the pawn floats home (JobDriver_FloatHome) and Waves has them
// swimming. The dive visuals setting does not turn it off (the user's answer, 2026-11-19): the buoy explains the movement.
// Without Waves' swimming question nothing is drawn.
//
// Cost: the float-home job registers its pawn here when its toils are built (again on load), and the frame hook returns at
// once while the list is empty. Cosmetic only: nothing here is saved, ticked or a Thing.
public static class BuoyAfloat
{
    // Where each buoy's afloat layers live: Things/Spearfishing/Apparel/Afloat/<item texture name>_<facing>.
    private const string AfloatFolder = "Afloat/";
    private const float LayerSize = 2f, SwimHeadSink = 0.5f, UnderHead = 0.1f;
    // The bob: up and down this far in cells over this period in seconds; the drift: along the facing and across it, slower.
    private const float BobCells = 0.025f, BobSeconds = 2.4f;
    private const float DriftCells = 0.04f, DriftSeconds = 5.3f, DriftDegrees = 2.5f;

    private sealed class Floater
    {
        public JobDriver_FloatHome Driver;
        public Pawn Pawn;
        public Game Game;
    }

    private static readonly List<Floater> floaters = new();
    private static readonly Dictionary<ThingDef, Graphic> graphics = new();
    private static float clock;
    private static int lastFrame = -1;

    // Developer diagnostics: buoy draws since the game started, and, for the developer tests only, each one's pawn and the
    // layer's centre as drawn. Null in play.
    public static int Drawn { get; private set; }
    public static System.Action<Pawn, Vector3> DrawnHook;

    internal static void Register(JobDriver_FloatHome driver)
    {
        floaters.RemoveAll(f => f.Game != Current.Game);
        for (int i = 0; i < floaters.Count; i++)
            if (floaters[i].Driver == driver) return;
        floaters.Add(new Floater { Driver = driver, Pawn = driver.pawn, Game = Current.Game });
    }

    // Whether the buoy is drawn on this pawn now. Read only.
    public static bool Shows(Pawn pawn) => Buoy.FloatingHome(pawn) && WavesBridge.IsSwimming(pawn) && WornBuoy(pawn) != null;

    // Called once per map per frame (Map.MapUpdate postfix).
    internal static void MapUpdate(Map map)
    {
        if (floaters.Count == 0) return;
        if (Time.frameCount != lastFrame)
        {
            lastFrame = Time.frameCount;
            if (!Find.TickManager.Paused) clock += Time.deltaTime;
        }
        for (int i = floaters.Count - 1; i >= 0; i--)
        {
            var f = floaters[i];
            if (f.Game != Current.Game || f.Pawn == null || !f.Pawn.Spawned || f.Pawn.jobs?.curDriver != f.Driver) floaters.RemoveAt(i);
        }
        if (floaters.Count == 0 || !WorldRendererUtility.DrawingMap || Find.CurrentMap != map) return;
        for (int i = 0; i < floaters.Count; i++)
        {
            Pawn pawn = floaters[i].Pawn;
            if (pawn.Map != map || !WavesBridge.IsSwimming(pawn)) continue;
            Graphic graphic = GraphicFor(WornBuoy(pawn));
            if (graphic != null) Draw(pawn, graphic);
        }
    }

    private static void Draw(Pawn pawn, Graphic graphic)
    {
        Rot4 facing = pawn.Rotation;
        // Each pawn bobs on its own phase, so two floating together do not move in step.
        float phase = (pawn.thingIDNumber % 97) * 0.37f;
        float bob = Mathf.Sin((clock / BobSeconds + phase) * 2f * Mathf.PI) * BobCells;
        float drift = Mathf.Sin((clock / DriftSeconds + phase) * 2f * Mathf.PI);
        Vector3 along = facing.FacingCell.ToVector3();
        Vector3 at = pawn.DrawPos + pawn.Drawer.renderer.BaseHeadOffsetAt(facing) - new Vector3(0f, 0f, SwimHeadSink)
                     + along * (drift * DriftCells) + new Vector3(0f, 0f, bob);
        at.y = pawn.DrawPos.y - UnderHead;
        var turn = Quaternion.AngleAxis(drift * DriftDegrees, Vector3.up);
        Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(at, turn, new Vector3(LayerSize, 1f, LayerSize)), graphic.MatAt(facing), 0);
        Drawn++;
        DrawnHook?.Invoke(pawn, at);
    }

    private static Apparel WornBuoy(Pawn pawn)
    {
        var worn = pawn.apparel?.WornApparel;
        if (worn == null) return null;
        for (int i = 0; i < worn.Count; i++)
            if (worn[i].def.HasModExtension<BuoyExtension>()) return worn[i];
        return null;
    }

    // The afloat layers of a buoy, from its item texture's name, or null for a buoy with none.
    private static Graphic GraphicFor(Apparel buoy)
    {
        if (buoy == null) return null;
        if (graphics.TryGetValue(buoy.def, out Graphic graphic)) return graphic;
        string item = buoy.def.graphicData?.texPath;
        if (item != null)
        {
            int slash = item.LastIndexOf('/');
            string path = item.Substring(0, slash + 1) + AfloatFolder + item.Substring(slash + 1);
            if (ContentFinder<Texture2D>.Get(path + "_south", reportFailure: false) != null) // not translated
                graphic = GraphicDatabase.Get<Graphic_Multi>(path, ShaderDatabase.Transparent, new Vector2(LayerSize, LayerSize), Color.white);
        }
        graphics[buoy.def] = graphic;
        return graphic;
    }
}
