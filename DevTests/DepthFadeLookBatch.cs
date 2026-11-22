using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;

namespace Spearfishing.DevTests;

// Readability ticket 02's look check: before and after stills of the dive shadow and shoal fish under a diver over a deep
// lake, a river and the deep sea, at normal zoom (camera size 12), for the user's approval. Run it with Living Waters loaded
// (--mods living-waters) so the lake and river are drawn as its water. Not a gameplay test and not in run-all: each case
// passes when its stills were taken.
//
// Each water is painted over one strip and the diver is sent spearfishing in the middle of it, far enough from land for the
// deepest swim depth. Once the diver holds at the bottom of a dive, one still is taken with the shipped look: the fade floor
// on fresh water, and on a lake the art over Living Waters' lake surface (approved 2026-11-21). Every still adds a line to
// depth-fade-look.jsonl with the swim depth, the render queues and the draws in the frames before it.
public sealed class DepthFadeLookBatch : Batch
{
    private const int Width = 44, Height = 32, Land = 8;
    private const float WarmWater = 20f;

    public override string Id => "spearfishing-depth-fade-look"; // not translated
    public override bool IsShowcase => true;
    public override int MapSize => 125;
    public override TimeSpan WallLimit => TimeSpan.FromMinutes(15);
    public override int SegmentCount => 1;

    private static readonly (string name, TerrainDef water)[] Waters =
    {
        ("sea", TerrainDefOf.WaterOceanDeep), ("lake", TerrainDefOf.WaterDeep), ("river", TerrainDefOf.WaterMovingChestDeep), // not translated
    };

    public override IReadOnlyList<PlannedCase> Plan { get; } =
        Waters.Select(w => new PlannedCase("spearfishing.depth-fade-look-" + w.name, Levels.Diagnostic)).ToList(); // not translated

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private string dir;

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
        foreach (var c in area.Cells.Where(c => c.x - area.minX < Land)) map.terrainGrid.SetTerrain(c, TerrainDefOf.Sand);
        var water = area.Cells.Where(c => c.x - area.minX >= Land).ToList();
        var shore = new IntVec3(area.minX + Land - 2, 0, area.minZ + Height / 2);
        var spot = new IntVec3(area.minX + Land + 16, 0, area.minZ + Height / 2);
        var diver = Kit.Worker(ctx, shore, SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        diver.equipment.AddEquipment(spear);
        diver.skills.GetSkill(SkillDefOf.Melee).Level = 10;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        var mask = DiveGearDefOf.Spearfishing_GlassMask;
        diver.apparel.Wear((Apparel)ThingMaker.MakeThing(mask, mask.MadeFromStuff ? GenStuff.DefaultStuffFor(mask) : null), dropReplacedApparel: false);
        ctx.Setup($"Developer painted {area} Sand in the west {Land} columns and put {diver.LabelShort} (Melee 10, normal pole spear, glass mask) on the shore at {shore}"); // not translated
        var harmony = new Harmony(Harness.Settings.HarmonyId + ".depth-fade-look"); // not translated
        bool showZones = Find.PlaySettings.showZones;
        try
        {
            Find.PlaySettings.showZones = false;
            TestTemperature.SetValue(null, WarmWater);
            harmony.Patch(AccessTools.Method(typeof(Map), nameof(Map.MapUpdate)),
                prefix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Prefix)),
                postfix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Postfix)));
            Daylight(ctx);
            foreach (var (name, terrain) in Waters)
                foreach (var w in OneWater(ctx, name, terrain, diver, water, shore, spot)) yield return w;
        }
        finally
        {
            PromoCamera.Stop();
            harmony.UnpatchAll(harmony.Id);
            TestTemperature.SetValue(null, null);
            Find.PlaySettings.showZones = showZones;
            if (!diver.Destroyed) diver.Destroy();
            ctx.Setup("Developer cleared the diver, the hooks and Waves' test temperature"); // not translated
        }
    }

    private static void Daylight(BatchContext ctx)
    {
        var map = ctx.Map;
        int dayTick = GenLocalDate.DayTick(map);
        const int Target = 11 * 2500;
        if (dayTick < 9 * 2500 || dayTick >= 15 * 2500)
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + (Target - dayTick + GenDate.TicksPerDay) % GenDate.TicksPerDay);
        map.weatherManager.curWeather = map.weatherManager.lastWeather = WeatherDefOf.Clear;
        map.weatherDecider.DisableRainFor(GenDate.TicksPerDay);
        ctx.Setup($"Developer set the hour to {GenLocalDate.HourOfDay(map)} (11:00 if outside 09-15) and the weather to clear"); // not translated
    }

    private IEnumerable<Wait> OneWater(BatchContext ctx, string name, TerrainDef terrain, Pawn diver, List<IntVec3> water, IntVec3 shore, IntVec3 spot)
    {
        var map = ctx.Map;
        diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        diver.Position = shore;
        diver.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
        foreach (var c in water) map.terrainGrid.SetTerrain(c, terrain);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        if (zone == null || zone.Cells.Count != water.Count)
        {
            zone?.Delete();
            Find.Selector.ClearSelection();
            new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(water);
            Find.Selector.ClearSelection();
        }
        Verse.AI.Job Spearfish() => JobMaker.MakeJob(SpearfishingDefOf.Spearfishing_Spearfish, spot);
        void Hold()
        {
            if (diver.needs?.rest != null) diver.needs.rest.CurLevel = 1f;
            // A trip that ended (a full stringer, a turn home) is started again; one walking out is left to go.
            if (diver.jobs.curDriver is not JobDriver_DiveTrip && !diver.Downed && diver.jobs.curJob?.def != SpearfishingDefOf.Spearfishing_Spearfish)
                diver.jobs.StartJob(Spearfish(), Verse.AI.JobCondition.InterruptForced);
        }
        diver.jobs.StartJob(Spearfish(), Verse.AI.JobCondition.InterruptForced);
        ctx.Setup($"Developer painted the {water.Count} water cells {terrain.defName}, zoned them and sent {diver.LabelShort} spearfishing at {spot}"); // not translated
        PromoCamera.Follow(diver, close: false);
        // Just past the descent (DiveVisuals' 0.35 share), then three seconds at 1x so the shoals gather and the eases (timed
        // in real seconds) settle, still well before the ascent at 0.65. Midday is set again each time: the fast waits pass hours.
        float Fraction() => diver.jobs.curDriver is JobDriver_DiveTrip { Submerged: true } d ? d.SubmergedFraction : -1f;
        bool reached = false;
        for (int tries = 0; tries < 8 && !reached; tries++)
        {
            var bottom = Wait.Until(() => Fraction() is > 0.36f and < 0.42f, 8000, Hold);
            yield return bottom;
            if (bottom.TimedOut) break;
            Daylight(ctx);
            var settle = Wait.Seconds(3, true, 1);
            settle.EveryTick = Hold;
            yield return settle;
            yield return Wait.Frames(4);
            // Over deep water on the sea and the lake (the diver drifts under the water), any depth on the river.
            reached = Fraction() is > 0.36f and < 0.62f && (name == "river" || MapComponent_FishStock.SwimDepthAt(map, diver.Position) >= 0.7f);
            if (!reached) yield return Wait.Until(() => Fraction() < 0f, 4000, Hold);
        }
        var taken = new List<string>();
        float depth = MapComponent_FishStock.SwimDepthAt(map, diver.Position);
        if (reached)
            foreach (var w in Shoot($"depth-fade-{name}", diver, depth, taken)) yield return w;
        PromoCamera.Stop();
        ctx.Begin("spearfishing.depth-fade-look-" + name).Subject(diver) // not translated
            .Expect("stills", 1).Observe("stills", taken.Count).Observe("names", string.Join(", ", taken))
            .Observe("swimDepth", depth.ToString("0.00", CultureInfo.InvariantCulture)).Observe("reachedBottom", reached)
            .Observe("shoals", DiveVisuals.ShoalDiagnosis(diver))
            .Check(taken.Count == 1 && reached, "the still was not taken"); // not translated
    }

    // One still with the game held between ticks. The dive shadow and shoal fish draws over the 8 frames before it are
    // logged, as proof they were drawn in the still.
    private IEnumerable<Wait> Shoot(string name, Pawn diver, float depth, List<string> taken)
    {
        int shadows = DiveVisuals.DiveShadowsDrawn, fish = DiveVisuals.ShadowsDrawn;
        yield return Wait.Frames(8);
        string F(float f) => f.ToString("0.00", CultureInfo.InvariantCulture);
        File.AppendAllText(Path.Combine(dir, "depth-fade-look.jsonl"), // not translated
            $"{{\"name\": \"{name}\", \"tick\": {Find.TickManager.TicksGame}, \"swimDepth\": {F(depth)}, " +
            $"\"lakeShadowQueue\": {DiveVisuals.LakeDiveShadowRenderQueue()}, \"lakeFishQueue\": {DiveVisuals.LakeFishRenderQueue()}, " +
            $"\"riverShadowQueue\": {DiveVisuals.DiveShadowRenderQueue(true)}, \"cameraSize\": {F(Find.CameraDriver.RootSize)}, " +
            $"\"bottomSize\": {F(DiveVisuals.DiveShadowBottomSizeOf(diver))}, \"blurLevel\": {F(DiveVisuals.DiveShadowBlurOf(diver))}, " +
            $"\"diveShadowDraws\": {DiveVisuals.DiveShadowsDrawn - shadows}, \"fishDraws\": {DiveVisuals.ShadowsDrawn - fish}}}\n");
        string path = Path.Combine(dir, name + ".png");
        ScreenCapture.CaptureScreenshot(path);
        int i = 0;
        for (; i < 300 && !(File.Exists(path) && new FileInfo(path).Length > 0); i++) yield return Wait.Frames(2);
        if (i < 300) taken.Add(name);
    }
}
