using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Readability ticket 03's look batch: films the catch look the user picked, "fish rides", on fresh water at normal zoom
// (camera size 12), since the options were filmed at sea only. Run it with --record and --mods living-waters, so the lake is
// drawn with Living Waters' lake surface, which the riding fish must draw over. Not a gameplay test and not in run-all: each
// case passes when a catch on its water was filmed through to the surface flash.
//
// The waters are painted over one strip, as in DepthFadeLookBatch, big enough for Living Waters' lake surface layers. For
// each, the diver is sent out at test speed until the first dive, then the game runs at 1x. The batch waits for a catch
// under the water and then for the diver to surface, and writes the times to catch-look.jsonl in the run folder, on the
// game's QPC clock like recording.json's videoOriginMonotonicSeconds, so clips can be cut by subtracting it.
public sealed class CatchLookBatch : Batch
{
    private const int Width = 44, Height = 32, Land = 8;
    private const float WarmWater = 20f;
    private const double TicksPerSecond = 60;

    private static readonly (string name, TerrainDef water)[] Waters =
    {
        ("lake", TerrainDefOf.WaterDeep), ("river", TerrainDefOf.WaterMovingChestDeep), // not translated
    };

    public override string Id => "spearfishing-catch-look"; // not translated
    public override bool IsShowcase => true;
    public override int MapSize => 125;
    public override TimeSpan WallLimit => TimeSpan.FromMinutes(15);
    public override int SegmentCount => 1;

    public override IReadOnlyList<PlannedCase> Plan { get; } =
        Waters.Select(w => new PlannedCase("spearfishing.catch-look-" + w.name, Levels.Diagnostic)).ToList(); // not translated

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked); // not translated
            yield break;
        }
        Kit.RemoveStartingColonists(ctx);
        string dir = MapScreenshot.RunDir();
        var area = Kit.Area(ctx, Width, Height);
        foreach (var c in area.Cells.Where(c => c.x - area.minX < Land)) map.terrainGrid.SetTerrain(c, TerrainDefOf.Sand);
        var water = area.Cells.Where(c => c.x - area.minX >= Land).ToList();
        var shore = new IntVec3(area.minX + Land - 2, 0, area.minZ + Height / 2);
        var spot = new IntVec3(area.minX + Land + 12, 0, area.minZ + Height / 2);
        var diver = Kit.Worker(ctx, shore, SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Excellent, ArtGenerationContext.Colony);
        diver.equipment.AddEquipment(spear);
        diver.skills.GetSkill(SkillDefOf.Melee).Level = 20;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        var mask = DiveGearDefOf.Spearfishing_GlassMask;
        diver.apparel.Wear((Apparel)ThingMaker.MakeThing(mask, mask.MadeFromStuff ? GenStuff.DefaultStuffFor(mask) : null), dropReplacedApparel: false);
        ctx.Setup($"Developer painted {area} Sand in the west {Land} columns and put {diver.LabelShort} (Melee 20, excellent pole spear, glass mask) on the shore at {shore}"); // not translated
        var harmony = new Harmony(Harness.Settings.HarmonyId + ".catch-look"); // not translated
        bool showZones = Find.PlaySettings.showZones;
        var filmed = new Dictionary<string, string>();
        try
        {
            Find.PlaySettings.showZones = false;
            TestTemperature.SetValue(null, WarmWater);
            harmony.Patch(AccessTools.Method(typeof(Map), nameof(Map.MapUpdate)),
                prefix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Prefix)),
                postfix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Postfix)));
            bool recording = false;
            foreach (var (name, terrain) in Waters)
            {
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
                ctx.Setup($"Developer painted the {water.Count} water cells {terrain.defName} and zoned them"); // not translated
                Daylight(ctx);
                Verse.AI.Job Spearfish() => JobMaker.MakeJob(SpearfishingDefOf.Spearfishing_Spearfish, spot);
                void Hold()
                {
                    if (diver.needs?.rest != null) diver.needs.rest.CurLevel = 1f;
                    // A trip that ended (a full stringer, a turn home) is started again; one walking out is left to go.
                    if (diver.jobs.curDriver is not JobDriver_DiveTrip && !diver.Downed && diver.jobs.curJob?.def != SpearfishingDefOf.Spearfishing_Spearfish)
                        diver.jobs.StartJob(Spearfish(), Verse.AI.JobCondition.InterruptForced);
                }
                bool Submerged() => diver.jobs.curDriver is JobDriver_DiveTrip { Submerged: true };
                diver.jobs.StartJob(Spearfish(), Verse.AI.JobCondition.InterruptForced);
                PromoCamera.Follow(diver, close: false);
                // Out to the spot at test speed, until the diver is up between dives, so the filming opens at the dive spot.
                yield return Wait.Until(Submerged, 6000, Hold);
                yield return Wait.Until(() => !Submerged(), 3000, Hold);
                Daylight(ctx);
                if (RunRecording.Enabled && !recording)
                {
                    recording = true;
                    RunRecording.Ready();
                    yield return Wait.Recorder();
                }
                yield return Wait.Frames(20);
                double set = Now();
                int effects = DiveVisuals.SpearEffects, rides = DiveVisuals.RidingFishDrawn, flashes = DiveVisuals.FishFlashesDrawn;
                // A catch under the water, at game pace.
                foreach (var w in Pace(() => DiveVisuals.SpearEffects > effects && Submerged(), 120, Hold)) yield return w;
                double caught = Now();
                bool got = DiveVisuals.SpearEffects > effects && Submerged();
                // Then until the diver comes up, and two seconds more for the surface flash.
                if (got) foreach (var w in Pace(() => !Submerged(), 45, Hold)) yield return w;
                double up = Now();
                foreach (var w in Pace(() => false, 2, Hold)) yield return w;
                double end = Now();
                int rideDraws = DiveVisuals.RidingFishDrawn - rides, flashDraws = DiveVisuals.FishFlashesDrawn - flashes;
                string F(double d) => d.ToString("0.000", CultureInfo.InvariantCulture);
                File.AppendAllText(Path.Combine(dir, "catch-look.jsonl"), // not translated
                    $"{{\"water\": \"{name}\", \"set\": {F(set)}, \"catch\": {(got ? F(caught) : "null")}, \"up\": {F(up)}, \"end\": {F(end)}, " +
                    $"\"ridingFishDraws\": {rideDraws}, \"fishFlashDraws\": {flashDraws}, \"rideQueue\": {DiveVisuals.RideFishRenderQueue(true, name == "lake")}}}\n");
                filmed[name] = got && rideDraws > 0 && flashDraws > 0
                    ? $"catch at +{F(caught - set)} s, up at +{F(up - set)} s, ride draws {rideDraws}, flash draws {flashDraws}" // not translated
                    : null;
                PromoCamera.Stop();
            }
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
        foreach (var (name, _) in Waters)
        {
            filmed.TryGetValue(name, out string what);
            ctx.Begin("spearfishing.catch-look-" + name) // not translated
                .Expect("filmed", true).Observe("filmed", what != null).Observe("times", what ?? "no catch")
                .Check(what != null, "no catch with its ride and surface flash was filmed on this water"); // not translated
        }
    }

    // Ticks at game pace (60 a real second) with a frame between, until done or the real-seconds limit passes.
    private static IEnumerable<Wait> Pace(Func<bool> done, double maxSeconds, Action everyTick)
    {
        double start = Now();
        int ticks = 0;
        while (!done() && Now() - start < maxSeconds)
        {
            int behind = (int)((Now() - start) * TicksPerSecond) - ticks;
            int n = Math.Min(behind, 30);
            if (n > 0)
            {
                yield return Wait.Ticks(n, everyTick);
                ticks += n;
            }
            yield return Wait.Frames(1);
        }
    }

    private static void Daylight(BatchContext ctx)
    {
        var map = ctx.Map;
        int dayTick = GenLocalDate.DayTick(map);
        const int Target = 11 * 2500;
        if (dayTick < 9 * 2500 || dayTick >= 13 * 2500)
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + (Target - dayTick + GenDate.TicksPerDay) % GenDate.TicksPerDay);
        map.weatherManager.curWeather = map.weatherManager.lastWeather = WeatherDefOf.Clear;
        map.weatherDecider.DisableRainFor(GenDate.TicksPerDay);
        ctx.Setup($"Developer set the hour to {GenLocalDate.HourOfDay(map)} (11:00 if outside 09-13) and the weather to clear"); // not translated
    }
}
