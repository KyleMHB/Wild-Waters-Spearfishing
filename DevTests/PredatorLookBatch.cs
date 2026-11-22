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

// Ticket 42's look check: real in-game stills of the invasive predator fish among a snorkeler's shoals over sea, lake and
// river, for the user to confirm the approved candidate (art/predator-fish/APPROVAL.md). Not a gameplay test and not in
// run-all: each case passes when its stills were taken. Each water gets one still at the closest camera size (the earlier
// gear-look stills' scale) and one at camera size 12; a still is taken only once the predators have faded in and sit in
// view. Every still adds a line to predator-look.jsonl in the run folder with the pixels per cell and the snorkeler's and
// predators' screen positions (top-left pixel origin).
//
// Setup: one cleared area, the west columns Sand and the rest painted with each water in turn; the snorkeler in a glass
// mask and snorkel is put back on the shore before each repaint. The water's predators are set to their maximum (two
// shown). Waves' test temperature holds the water at 20 C; midday and clear weather.
public sealed class PredatorLookBatch : Batch
{
    private const int Width = 34, Height = 20, Land = 8;
    private const float WarmWater = 20f, NormalSize = 12f;

    public override string Id => "spearfishing-predator-look"; // not translated
    public override bool IsShowcase => true;
    public override int MapSize => 125;
    public override TimeSpan WallLimit => TimeSpan.FromMinutes(15);
    public override int SegmentCount => 1;

    private static readonly (string name, TerrainDef water)[] Waters =
    {
        ("sea", TerrainDefOf.WaterOceanDeep), ("lake", TerrainDefOf.WaterDeep), ("river", TerrainDefOf.WaterMovingChestDeep), // not translated
    };

    public override IReadOnlyList<PlannedCase> Plan { get; } =
        Waters.Select(w => new PlannedCase("spearfishing.predator-look-" + w.name, Levels.Diagnostic)).ToList(); // not translated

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
        var spot = new IntVec3(area.minX + Land + 9, 0, area.minZ + Height / 2);
        var snorkeler = Kit.Worker(ctx, shore, WorkTypeDefOf.Cleaning);
        snorkeler.workSettings.SetPriority(WorkTypeDefOf.Cleaning, 0);
        snorkeler.equipment.DestroyAllEquipment();
        foreach (var def in new[] { DiveGearDefOf.Spearfishing_GlassMask, DiveGearDefOf.Spearfishing_Snorkel })
            snorkeler.apparel.Wear((Apparel)ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null), dropReplacedApparel: false);
        ctx.Setup($"Developer painted {area} Sand in the west {Land} columns and put {snorkeler.LabelShort} in a glass mask and snorkel on the shore at {shore}"); // not translated
        var harmony = new Harmony(Harness.Settings.HarmonyId + ".predator-look"); // not translated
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
                foreach (var w in OneWater(ctx, name, terrain, snorkeler, water, shore, spot)) yield return w;
        }
        finally
        {
            PromoCamera.Stop();
            harmony.UnpatchAll(harmony.Id);
            TestTemperature.SetValue(null, null);
            Find.PlaySettings.showZones = showZones;
            MapComponent_FishStock.Of(map)?.Stock.ClearPredators();
            if (!snorkeler.Destroyed) snorkeler.Destroy();
            ctx.Setup("Developer cleared the predators, the snorkeler, the hooks and Waves' test temperature"); // not translated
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

    private IEnumerable<Wait> OneWater(BatchContext ctx, string name, TerrainDef terrain, Pawn snorkeler, List<IntVec3> water, IntVec3 shore, IntVec3 spot)
    {
        var map = ctx.Map;
        snorkeler.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        snorkeler.Position = shore;
        snorkeler.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
        foreach (var c in water) map.terrainGrid.SetTerrain(c, terrain);
        var model = MapComponent_FishStock.For(map);
        int spotIndex = map.cellIndices.CellToIndex(spot);
        int body = model.BodyAt(spotIndex);
        float maximum = body >= 0 ? PredatorRules.Maximum(model.Capacity(body)) : 0f;
        model.SetPredators(spotIndex, maximum, maximum);
        Verse.AI.Job Snorkel()
        {
            var job = JobMaker.MakeJob(SnorkelDefOf.Spearfishing_Snorkeling, spot);
            job.ignoreJoyTimeAssignment = true;
            return job;
        }
        void Hold()
        {
            if (snorkeler.needs?.joy != null) snorkeler.needs.joy.CurLevel = 0.4f;
            if (snorkeler.needs?.rest != null) snorkeler.needs.rest.CurLevel = 1f;
            if (snorkeler.jobs.curDriver is not JobDriver_Snorkel && !snorkeler.Downed) snorkeler.jobs.StartJob(Snorkel(), Verse.AI.JobCondition.InterruptForced);
        }
        snorkeler.jobs.StartJob(Snorkel(), Verse.AI.JobCondition.InterruptForced);
        ctx.Setup($"Developer painted the {water.Count} water cells {terrain.defName}, set its predators to {model.PredatorCount:0} of {maximum:0} " +
                  $"and started {snorkeler.LabelShort} snorkeling at {spot}"); // not translated
        var there = Wait.Until(() => snorkeler.jobs.curDriver is JobDriver_Snorkel { AtDiveSpot: true, Submerged: false }, 4000, Hold);
        yield return there;
        var taken = new List<string>();
        var notes = new List<string>();
        foreach (bool close in new[] { true, false })
        {
            string shot = $"predator-{name}-{(close ? "close" : "normal")}"; // not translated
            PromoCamera.Follow(snorkeler, close);
            // Up to 40 s at game pace for the predators to fade in and swim into view (both, or one after 20 s), with the
            // snorkeler at the surface.
            double started = Time.realtimeSinceStartup;
            int inView = 0;
            while (Time.realtimeSinceStartup - started < 40)
            {
                yield return GamePace.Watch(0.25, Hold);
                DiveVisuals.PredatorStats(snorkeler, out int shown, out _);
                var rect = Find.CameraDriver.CurrentViewRect.ContractedBy(2);
                inView = DiveVisuals.PredatorPositions(snorkeler).Count(p => rect.Contains(p.ToIntVec3()));
                bool settled = Time.realtimeSinceStartup - started > 3 && snorkeler.jobs.curDriver is JobDriver_Snorkel { Submerged: false };
                if (settled && shown > 0 && (inView >= shown || (inView > 0 && Time.realtimeSinceStartup - started > 20))) break;
            }
            foreach (var w in Shoot(shot, snorkeler, taken)) yield return w;
            notes.Add($"{shot}: {inView} predator(s) in view, camera size {Find.CameraDriver.RootSize:0.0}"); // not translated
        }
        PromoCamera.Stop();
        ctx.Begin("spearfishing.predator-look-" + name).Subject(snorkeler) // not translated
            .Expect("stills", 2).Observe("stills", taken.Count).Observe("names", string.Join(", ", taken)).Observe("notes", string.Join("; ", notes))
            .Observe("reachedSpot", !there.TimedOut).Observe("shoals", DiveVisuals.ShoalDiagnosis(snorkeler))
            .Check(taken.Count == 2 && !there.TimedOut, $"only {taken.Count} of 2 stills taken"); // not translated
        model.ClearPredators();
    }

    // One still between ticks, so the pose holds, with its subjects' screen positions logged.
    private IEnumerable<Wait> Shoot(string name, Pawn snorkeler, List<string> taken)
    {
        yield return Wait.Frames(8);
        var cam = Find.Camera;
        float ppc = Screen.height / (2f * cam.orthographicSize);
        string F(float f) => f.ToString("0.0", CultureInfo.InvariantCulture);
        string At(string label, Vector3 pos)
        {
            var p = cam.WorldToScreenPoint(pos);
            return $"{{\"label\": \"{label}\", \"x\": {F(p.x)}, \"y\": {F(Screen.height - p.y)}}}";
        }
        var subjects = new List<string> { At("snorkeler", snorkeler.DrawPos) }; // not translated
        subjects.AddRange(DiveVisuals.PredatorPositions(snorkeler).Select(p => At("predator", p))); // not translated
        var line = new StringBuilder();
        line.Append($"{{\"name\": \"{name}\", \"screen\": [{Screen.width}, {Screen.height}], \"pxPerCell\": {F(ppc)}, \"tick\": {Find.TickManager.TicksGame}, \"subjects\": [");
        line.Append(string.Join(", ", subjects));
        line.Append("]}\n");
        File.AppendAllText(Path.Combine(dir, "predator-look.jsonl"), line.ToString()); // not translated
        string path = Path.Combine(dir, name + ".png");
        ScreenCapture.CaptureScreenshot(path);
        int i = 0;
        for (; i < 300 && !(File.Exists(path) && new FileInfo(path).Length > 0); i++) yield return Wait.Frames(2);
        if (i < 300) taken.Add(name);
    }
}
