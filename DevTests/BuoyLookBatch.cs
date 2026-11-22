using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;

namespace Spearfishing.DevTests;

// Ticket 44: in-game stills of the buoy beside a pawn floating home on it, for the user's approval of look D. Not a gameplay
// test and not in run-all: the case passes when its stills were taken. Since phase 2 the buoy is the mod's own draw
// (Source/Visuals/BuoyAfloat.cs); phase 1 drew candidates A to C here from layers copied into the evidence folder.
//
// Setup: one cleared area, the west columns Sand and the rest WaterOceanDeep; Waves' test temperature 20 C, midday, clear. Two
// pawns, one per buoy, are put far out in deep water at Rest 0.02 so the buoy keeps them afloat and they start floating home.
// Then ticking stops and each facing is shot with both pawns turned to it, so the pose holds. The bob and drift stop with the
// game paused.
public sealed class BuoyLookBatch : Batch
{
    private const int Width = 40, Height = 20, Land = 4, Out = 20, Spacing = 5;
    private const float WarmWater = 20f, ExhaustedRest = 0.02f;
    private static readonly string[] Candidates = { "D" };
    private static readonly (string tex, string def)[] Buoys = { ("WoodenBuoy", "Spearfishing_WoodenBuoy"), ("FoamBuoy", "Spearfishing_FoamBuoy") };
    private static readonly Rot4[] Facings = { Rot4.South, Rot4.East, Rot4.North, Rot4.West };

    public override string Id => "spearfishing-buoy-look"; // not translated
    public override bool IsShowcase => true;
    public override int MapSize => 100;
    public override TimeSpan WallLimit => TimeSpan.FromMinutes(10);
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.buoy-look-afloat", Levels.Diagnostic),
    };

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private string dir;
    private readonly List<Thing> scene = new();

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked); // not translated
            yield break;
        }
        Kit.RemoveStartingColonists(ctx);
        dir = MapScreenshot.RunDir();
        var area = Kit.Area(ctx, Width, Height);
        foreach (var c in area.Cells)
            map.terrainGrid.SetTerrain(c, c.x - area.minX < Land ? TerrainDefOf.Sand : TerrainDefOf.WaterOceanDeep);
        ctx.Setup($"Developer painted {area} Sand in the west {Land} columns and WaterOceanDeep in the rest"); // not translated
        var harmony = new Harmony(Harness.Settings.HarmonyId + ".buoy-look"); // not translated
        bool showZones = Find.PlaySettings.showZones;
        try
        {
            Find.PlaySettings.showZones = false;
            TestTemperature.SetValue(null, WarmWater);
            harmony.Patch(AccessTools.Method(typeof(Map), nameof(Map.MapUpdate)),
                prefix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Prefix)),
                postfix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Postfix)));
            // The first run's facings were overridden by the travel direction between ticks, and the name labels sat in the crops:
            // for the scene's pawns the facing is pinned and the label left out.
            harmony.Patch(AccessTools.Method(typeof(Pawn_RotationTracker), nameof(Pawn_RotationTracker.UpdateRotation)),
                prefix: new HarmonyMethod(typeof(Pose), nameof(Pose.KeepFacing)));
            harmony.Patch(AccessTools.Method(typeof(Pawn_RotationTracker), nameof(Pawn_RotationTracker.Face)),
                prefix: new HarmonyMethod(typeof(Pose), nameof(Pose.KeepFacing)));
            harmony.Patch(AccessTools.Method(typeof(Pawn_RotationTracker), nameof(Pawn_RotationTracker.FaceCell)),
                prefix: new HarmonyMethod(typeof(Pose), nameof(Pose.KeepFacing)));
            harmony.Patch(AccessTools.Method(typeof(PawnUIOverlay), nameof(PawnUIOverlay.DrawPawnGUIOverlay)),
                prefix: new HarmonyMethod(typeof(Pose), nameof(Pose.NoLabel)));
            Daylight(ctx);
            ctx.Setup($"Developer set Waves' test temperature to {WarmWater:0.#} C and drew the map at normal speed"); // not translated
            yield return Wait.Frames(30);

            var pawns = new List<(string label, Pawn pawn)>();
            for (int b = 0; b < Buoys.Length; b++)
                for (int c = 0; c < Candidates.Length; c++)
                {
                    var cell = new IntVec3(area.minX + Out + c * Spacing, 0, area.minZ + Height / 2 + 2 - b * Spacing);
                    // Spawned ashore and moved out, as the buoy batch does.
                    var pawn = Kit.Worker(ctx, new IntVec3(area.minX + 1, 0, area.minZ + 2 + pawns.Count), SpearfishingDefOf.Spearfishing);
                    pawn.pather.StopDead();
                    pawn.Position = cell;
                    pawn.Notify_Teleported();
                    pawn.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
                    pawn.equipment.DestroyAllEquipment();
                    pawn.apparel.Wear((Apparel)ThingMaker.MakeThing(Kit.Def(Buoys[b].def)), dropReplacedApparel: false, locked: true);
                    pawn.needs.rest.CurLevel = ExhaustedRest;
                    pawn.Drawer.renderer.SetAllGraphicsDirty();
                    scene.Add(pawn);
                    Pose.Shown[pawn] = (Buoys[b].tex, Candidates[c]);
                    pawns.Add(($"{Buoys[b].tex} {Candidates[c]}", pawn));
                }
            ctx.Setup($"Developer put {pawns.Count} colonists in deep water {Out - Land}+ cells out, wooden buoys on the top row and foam on the bottom, at Rest {ExhaustedRest}"); // not translated
            var floating = Wait.Until(() => pawns.All(p => Buoy.FloatingHome(p.pawn) && p.pawn.Swimming), 600);
            yield return floating;
            ctx.Setup($"Floating home: {pawns.Count(p => Buoy.FloatingHome(p.pawn))}/{pawns.Count}, swimming {pawns.Count(p => p.pawn.Swimming)}" +
                      (floating.TimedOut ? " (timed out)" : "")); // not translated

            Pose.Pinned = true;
            var taken = new List<string>();
            PromoCamera.Fit(CellRect.FromLimits(pawns.Min(p => p.pawn.Position.x), pawns.Min(p => p.pawn.Position.z),
                pawns.Max(p => p.pawn.Position.x), pawns.Max(p => p.pawn.Position.z)), 0.6f);
            foreach (var rot in Facings)
            {
                foreach (var (_, p) in pawns) p.Rotation = rot;
                foreach (var w in Shoot("afloat-" + Facing(rot), pawns, taken)) yield return w;
            }
            Finish(ctx, "spearfishing.buoy-look-afloat", taken, Facings.Length, $"buoy draws since start {BuoyAfloat.Drawn}"); // not translated
        }
        finally
        {
            foreach (var t in scene.Where(t => !t.Destroyed)) t.Destroy();
            scene.Clear();
            Pose.Reset();
            PromoCamera.Stop();
            harmony.UnpatchAll(harmony.Id);
            TestTemperature.SetValue(null, null);
            Find.PlaySettings.showZones = showZones;
            ctx.Setup("Developer cleared the scene, the placeholder and Waves' test temperature"); // not translated
        }
    }

    private static string Facing(Rot4 rot) => rot.AsInt switch { 0 => "north", 1 => "east", 2 => "south", _ => "west" }; // not translated

    internal static void Daylight(BatchContext ctx)
    {
        var map = ctx.Map;
        int dayTick = GenLocalDate.DayTick(map);
        const int Target = 11 * 2500;
        if (dayTick < 9 * 2500 || dayTick >= 15 * 2500)
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + (Target - dayTick + GenDate.TicksPerDay) % GenDate.TicksPerDay);
        map.weatherManager.curWeather = map.weatherManager.lastWeather = WeatherDefOf.Clear;
        map.weatherDecider.DisableRainFor(GenDate.TicksPerDay);
    }

    internal static bool Written(string path, ref long last)
    {
        if (!File.Exists(path)) return false;
        long len = new FileInfo(path).Length;
        bool stable = len > 0 && len == last;
        last = len;
        return stable;
    }

    // One still at 1x and at 2x supersampling, logging each pawn's head position on screen (top-left origin) and the pixels per
    // cell to buoy-look.jsonl, so the sheet can crop each pawn without guessing.
    private IEnumerable<Wait> Shoot(string name, List<(string label, Pawn pawn)> pawns, List<string> taken)
    {
        // The second run caught a social interaction's speech bubble in a crop.
        foreach (var mote in Find.CurrentMap.listerThings.AllThings.OfType<MoteBubble>().ToList()) mote.Destroy();
        yield return Wait.Frames(8);
        var cam = Find.Camera;
        float ppc = Screen.height / (2f * cam.orthographicSize);
        string F(float f) => f.ToString("0.0", CultureInfo.InvariantCulture);
        var line = new StringBuilder();
        line.Append($"{{\"name\": \"{name}\", \"screen\": [{Screen.width}, {Screen.height}], \"pxPerCell\": {F(ppc)}, \"subjects\": [");
        line.Append(string.Join(", ", pawns.Select(s =>
        {
            var p = cam.WorldToScreenPoint(Pose.HeadAt(s.pawn));
            return $"{{\"label\": \"{s.label}\", \"x\": {F(p.x)}, \"y\": {F(Screen.height - p.y)}, \"rot\": \"{Facing(s.pawn.Rotation)}\", " +
                   $"\"floating\": {(Buoy.FloatingHome(s.pawn) ? "true" : "false")}, \"swimming\": {(s.pawn.Swimming ? "true" : "false")}}}";
        })));
        line.Append("]}\n");
        File.AppendAllText(Path.Combine(dir, "buoy-look.jsonl"), line.ToString());
        bool ok = true;
        foreach (int super in new[] { 1, 2 })
        {
            string path = Path.Combine(dir, name + (super > 1 ? "@2x" : "") + ".png");
            ScreenCapture.CaptureScreenshot(path, super);
            long last = -1;
            int i = 0;
            for (; i < 600 && !Written(path, ref last); i++) yield return Wait.Frames(2);
            ok &= i < 600;
        }
        if (ok) taken.Add(name);
    }

    private static void Finish(BatchContext ctx, string id, List<string> taken, int expected, string extra = null)
    {
        var scope = ctx.Begin(id).Expect("stills", expected).Observe("stills", taken.Count).Observe("names", string.Join(", ", taken));
        if (extra != null) scope.Observe("notes", extra);
        scope.Check(taken.Count >= expected, $"only {taken.Count} of {expected} stills taken"); // not translated
    }

    // Holds the scene's pose for the stills (developer only, never shipped): the facing is pinned and the name label left out.
    public static class Pose
    {
        private const float SwimHeadSink = 0.5f;
        public static readonly Dictionary<Pawn, (string buoy, string cand)> Shown = new();
        public static bool Pinned;
        private static readonly AccessTools.FieldRef<Pawn_RotationTracker, Pawn> TrackerPawn = AccessTools.FieldRefAccess<Pawn_RotationTracker, Pawn>("pawn"); // not translated
        private static readonly AccessTools.FieldRef<PawnUIOverlay, Pawn> OverlayPawn = AccessTools.FieldRefAccess<PawnUIOverlay, Pawn>("pawn"); // not translated

        public static bool KeepFacing(Pawn_RotationTracker __instance) => !Pinned || !Shown.ContainsKey(TrackerPawn(__instance));

        public static bool NoLabel(PawnUIOverlay __instance) => !Shown.ContainsKey(OverlayPawn(__instance));

        public static void Reset()
        {
            Shown.Clear();
            Pinned = false;
        }

        public static Vector3 HeadAt(Pawn pawn) =>
            pawn.DrawPos + pawn.Drawer.renderer.BaseHeadOffsetAt(pawn.Rotation) - new Vector3(0f, 0f, SwimHeadSink);
    }
}
