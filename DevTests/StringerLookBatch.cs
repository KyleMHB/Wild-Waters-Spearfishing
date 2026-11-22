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

// Readability ticket 01: in-game stills of the stringer (the user's pick, candidate A) at each fill stage, on land in each
// facing and afloat, at a normal play zoom, for the user's last check of its placement. Not a gameplay test and not in
// run-all: the case passes when its stills were taken and every pawn's stringer was drawn at its stage.
//
// Setup: one cleared area, the west columns Sand and the rest WaterOceanDeep; Waves' test temperature 20 C, midday, clear.
// Six drafted divers with a pole spear: three on the sand and three in deep water, carrying 1, 2 and 4 fish through the real
// path for a trip that ended at sea (SpearfishingUtility.CarryCatch), which on the bare stringer of 4 is stages 1, 2 and 3.
// Then ticking stops and each facing is shot with every pawn turned to it (BuoyLookBatch.Pose holds the facing and hides the
// name labels).
public sealed class StringerLookBatch : Batch
{
    private const int Width = 40, Height = 16, Land = 14, Spacing = 3;
    private const float WarmWater = 20f, NormalZoom = 12f;
    private static readonly int[] Fish = { 1, 2, 4 };
    private static readonly Rot4[] Facings = { Rot4.South, Rot4.East, Rot4.North, Rot4.West };

    public override string Id => "spearfishing-stringer-look"; // not translated
    public override bool IsShowcase => true;
    public override int MapSize => 100;
    public override TimeSpan WallLimit => TimeSpan.FromMinutes(10);
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.stringer-look", Levels.Diagnostic),
    };

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private string dir;
    private readonly List<Thing> scene = new();
    // The last stringer draw per pawn this frame: stage, afloat, the layer's centre.
    private readonly Dictionary<Pawn, (int frame, int stage, bool afloat, Vector3 at)> drawn = new();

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
        var harmony = new Harmony(Harness.Settings.HarmonyId + ".stringer-look"); // not translated
        bool showZones = Find.PlaySettings.showZones;
        try
        {
            Find.PlaySettings.showZones = false;
            TestTemperature.SetValue(null, WarmWater);
            harmony.Patch(AccessTools.Method(typeof(Map), nameof(Map.MapUpdate)),
                prefix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Prefix)),
                postfix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Postfix)));
            foreach (var name in new[] { nameof(Pawn_RotationTracker.UpdateRotation), nameof(Pawn_RotationTracker.Face), nameof(Pawn_RotationTracker.FaceCell) })
                harmony.Patch(AccessTools.Method(typeof(Pawn_RotationTracker), name), prefix: new HarmonyMethod(typeof(BuoyLookBatch.Pose), nameof(BuoyLookBatch.Pose.KeepFacing)));
            harmony.Patch(AccessTools.Method(typeof(PawnUIOverlay), nameof(PawnUIOverlay.DrawPawnGUIOverlay)),
                prefix: new HarmonyMethod(typeof(BuoyLookBatch.Pose), nameof(BuoyLookBatch.Pose.NoLabel)));
            BuoyLookBatch.Daylight(ctx);
            StringerDraw.DrawnHook = (p, stage, afloat, at) => drawn[p] = (Time.frameCount, stage, afloat, at);
            ctx.Setup($"Developer set Waves' test temperature to {WarmWater:0.#} C and drew the map at normal speed"); // not translated
            yield return Wait.Frames(30);

            var pawns = new List<(string label, Pawn pawn, int stage)>();
            int z = area.minZ + Height / 2;
            foreach (bool afloat in new[] { false, true })
                for (int i = 0; i < Fish.Length; i++)
                {
                    var cell = new IntVec3(area.minX + (afloat ? Land + 6 : 4) + i * Spacing, 0, z);
                    var pawn = Kit.Worker(ctx, new IntVec3(area.minX + 1, 0, area.minZ + 1 + pawns.Count), SpearfishingDefOf.Spearfishing);
                    pawn.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
                    pawn.equipment.DestroyAllEquipment();
                    var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
                    spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
                    pawn.equipment.AddEquipment(spear);
                    pawn.inventory.DestroyAll();
                    pawn.drafter.Drafted = true;
                    pawn.pather.StopDead();
                    pawn.Position = cell;
                    pawn.Notify_Teleported();
                    pawn.needs.rest.CurLevelPercentage = 1f;
                    SpearfishingUtility.CarryCatch(pawn, Fish[i], cell);
                    pawn.inventory.UnloadEverything = false;
                    pawn.Drawer.renderer.SetAllGraphicsDirty();
                    scene.Add(pawn);
                    int stage = StringerDraw.StageFor(Fish[i], SpearfishingUtility.StringerCapacity(pawn));
                    BuoyLookBatch.Pose.Shown[pawn] = ("stringer", stage.ToString(CultureInfo.InvariantCulture)); // not translated
                    pawns.Add(($"{(afloat ? "afloat" : "land")} stage {stage}", pawn, stage)); // not translated
                }
            ctx.Setup($"Developer drafted {pawns.Count} colonists with pole spears, three on sand and three in deep water, carrying {string.Join(", ", Fish)} fish " +
                      $"(stringer capacity {SpearfishingUtility.StringerCapacity(pawns[0].pawn)}) through CarryCatch"); // not translated
            var afloatPawns = pawns.Where(p => p.label.StartsWith("afloat")).Select(p => p.pawn).ToList();
            var swimming = Wait.Until(() => afloatPawns.All(p => p.Swimming), 300);
            yield return swimming;
            ctx.Setup($"Swimming: {afloatPawns.Count(p => p.Swimming)}/{afloatPawns.Count}" + (swimming.TimedOut ? " (timed out)" : "")); // not translated

            BuoyLookBatch.Pose.Pinned = true;
            var centre = new Vector3(area.minX + Width / 2f, 0f, z);
            Find.CameraDriver.SetRootPosAndSize(centre, Mathf.Max(NormalZoom, Find.CameraDriver.config.sizeRange.min));
            var taken = new List<string>();
            int wrong = 0;
            foreach (var rot in Facings)
            {
                foreach (var p in pawns) p.pawn.Rotation = rot;
                foreach (var w in Shoot("stringer-" + Facing(rot), pawns, taken, () => wrong++)) yield return w;
            }
            ctx.Begin("spearfishing.stringer-look").Expect("stills", Facings.Length).Expect("pawnsDrawnWrong", 0)
                .Observe("stills", taken.Count).Observe("names", string.Join(", ", taken)).Observe("pawnsDrawnWrong", wrong)
                .Observe("cameraSize", Find.CameraDriver.RootSize.ToString("0.#", CultureInfo.InvariantCulture))
                .Observe("notes", $"stringer draws since start {StringerDraw.Drawn}") // not translated
                .Check(taken.Count >= Facings.Length && wrong == 0,
                    $"only {taken.Count} of {Facings.Length} stills taken, or a pawn's stringer was missing, at the wrong stage or the wrong layer"); // not translated
        }
        finally
        {
            StringerDraw.DrawnHook = null;
            foreach (var t in scene.Where(t => !t.Destroyed)) t.Destroy();
            scene.Clear();
            BuoyLookBatch.Pose.Reset();
            harmony.UnpatchAll(harmony.Id);
            TestTemperature.SetValue(null, null);
            Find.PlaySettings.showZones = showZones;
            ctx.Setup("Developer cleared the scene and Waves' test temperature"); // not translated
        }
    }

    private static string Facing(Rot4 rot) => rot.AsInt switch { 0 => "north", 1 => "east", 2 => "south", _ => "west" }; // not translated

    // One still at 1x and at 2x supersampling, logging each pawn's body and stringer layer on screen (top-left origin) and the
    // pixels per cell to stringer-look.jsonl, so the sheet can crop each pawn without guessing. A pawn whose stringer was not
    // drawn on the frame before the shot, or at the wrong stage or layer, counts as wrong.
    private IEnumerable<Wait> Shoot(string name, List<(string label, Pawn pawn, int stage)> pawns, List<string> taken, Action wrong)
    {
        foreach (var mote in Find.CurrentMap.listerThings.AllThings.OfType<MoteBubble>().ToList()) mote.Destroy();
        yield return Wait.Frames(8);
        var cam = Find.Camera;
        float ppc = Screen.height / (2f * cam.orthographicSize);
        string F(float f) => f.ToString("0.0", CultureInfo.InvariantCulture);
        var line = new StringBuilder();
        line.Append($"{{\"name\": \"{name}\", \"screen\": [{Screen.width}, {Screen.height}], \"pxPerCell\": {F(ppc)}, \"subjects\": [");
        line.Append(string.Join(", ", pawns.Select(s =>
        {
            bool afloat = s.label.StartsWith("afloat");
            bool ok = drawn.TryGetValue(s.pawn, out var d) && Time.frameCount - d.frame <= 2 && d.stage == s.stage && d.afloat == afloat;
            if (!ok) wrong();
            var body = cam.WorldToScreenPoint(s.pawn.DrawPos);
            var layer = cam.WorldToScreenPoint(ok ? d.at : s.pawn.DrawPos);
            return $"{{\"label\": \"{s.label}\", \"x\": {F(body.x)}, \"y\": {F(Screen.height - body.y)}, \"sx\": {F(layer.x)}, \"sy\": {F(Screen.height - layer.y)}, " +
                   $"\"rot\": \"{Facing(s.pawn.Rotation)}\", \"drawn\": {(ok ? "true" : "false")}, \"swimming\": {(s.pawn.Swimming ? "true" : "false")}}}";
        })));
        line.Append("]}\n");
        File.AppendAllText(Path.Combine(dir, "stringer-look.jsonl"), line.ToString());
        bool shot = true;
        foreach (int super in new[] { 1, 2 })
        {
            string path = Path.Combine(dir, name + (super > 1 ? "@2x" : "") + ".png");
            ScreenCapture.CaptureScreenshot(path, super);
            long last = -1;
            int i = 0;
            for (; i < 600 && !BuoyLookBatch.Written(path, ref last); i++) yield return Wait.Frames(2);
            shot &= i < 600;
        }
        if (shot) taken.Add(name);
    }
}
