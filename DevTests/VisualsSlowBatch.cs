using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;
using EngineApplication = Waylith.EngineApplication;
using EngineWindow = Waylith.EngineWindow;
using VSyncMode = Waylith.Graphics.VSyncMode;

namespace Spearfishing.DevTests;

// Ticket 37: the visuals cases that take the most real time, split from VisualsBatch so that batch stays quick to rerun.
// Ticket 22's depth steering runs at game pace because its eases are timed in real seconds; ticket 34's every-frame checks
// on sea, lake and river draw one frame per four ticks. Both run in run-all. Rerun this batch with spearfishing-visuals
// when a change touches the dive shadow's depth, blur or heading, fish blur, per-frame shadow or shoal draws, or the
// water layers' render queues.
//
// Setup as in VisualsBatch: a strip of WaterOceanDeep beside land with a wading strip, zoned whole; the quickstart
// colonists removed; one diver with a normal pole spear, Melee 0 and a glass mask (as these cases had in VisualsBatch,
// where they ran after the snorkeler), kept rested. Unlike there, the stock is full: VisualsBatch fished out the
// snorkeler's corner, which the steering row ran through.
public class VisualsSlowBatch : Batch
{
    private const int Land = 4, Width = 16, Height = 10;

    public override string Id => "spearfishing-visuals-slow";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.visuals-dive-shadow-follows-depth", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-dive-shadow-heading", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-dive-shadow-turns-about-body", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-dive-shadow-blur-follows-depth", Levels.Mechanical),
        new PlannedCase("spearfishing.visuals-fish-blur-follows-depth", Levels.Mechanical),
        new PlannedCase("spearfishing.visuals-shadow-every-frame-sea", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-fish-every-frame-sea", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-shadow-every-frame-lake", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-fish-every-frame-lake", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-shadow-every-frame-river", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-fish-every-frame-river", Levels.PlayerWorkflow),
    };

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; dive visuals setting {DiveVisuals.On}");
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        var land = area.Cells.Where(c => c.x - area.minX < Land).ToList();
        var sea = area.Cells.Where(c => c.x - area.minX >= Land).ToList();
        foreach (var c in sea) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        ctx.Setup($"Developer painted {sea.Count} cells of WaterOceanDeep in {area} beside {land.Count} land cells");
        var shallows = land.Where(c => c.x == area.minX + Land - 1).ToList();
        foreach (var c in shallows) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterShallow);
        ctx.Setup($"Developer painted the {shallows.Count} land cells beside the deep water as WaterShallow");
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(sea);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        ctx.Setup($"Developer painted a spearfishing zone over the sea strip: {zone?.Cells.Count ?? 0} cells");

        var diver = Kit.Worker(ctx, land.First(c => c.x == area.minX + 2 && c.z == area.minZ + 2), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        diver.equipment.AddEquipment(spear);
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        diver.skills.GetSkill(SkillDefOf.Melee).Level = 0;
        var mask = DiveGearDefOf.Spearfishing_GlassMask;
        diver.apparel.Wear((Apparel)ThingMaker.MakeThing(mask, mask.MadeFromStuff ? GenStuff.DefaultStuffFor(mask) : null), dropReplacedApparel: false);
        ctx.Setup($"Developer equipped {diver.LabelShort} with a normal pole spear and a glass mask, set Melee to 0 and held their Spearfishing priority at 0");

        if (!Kit.Require(ctx, "spearfishing.visuals-dive-shadow-follows-depth",
                (zone != null && zone.Cells.Count == sea.Count, "the spearfishing zone covers the sea strip"),
                (WavesBridge.SwimmingOn, "Waves swimming is on"),
                (DiveVisuals.On, "the dive visuals setting is on")))
        {
            Kit.SkipRemaining(ctx, this, "the visuals setup failed", CoverageReasons.Blocked);
            yield break;
        }

        // A --case run skips each part whose cases it leaves out; the runner reports those as not selected.
        if (new[] { "dive-shadow-follows-depth", "dive-shadow-heading", "dive-shadow-turns-about-body", "dive-shadow-blur-follows-depth", "fish-blur-follows-depth" }
                .Any(c => ctx.Selected("spearfishing.visuals-" + c)))
            foreach (var wait in DepthAndHeading(ctx, diver, area, sea)) yield return wait;
        foreach (var wait in EveryWater(ctx, diver, area, sea, land)) yield return wait;
    }

    // Ticket 22: under the water the dive shadow's bottom follows the water under the diver and the shadow turns to the way
    // they swim. A band of chest-deep river is painted along the shore as the shallow end; the diver is steered, while under,
    // from open deep water to the band and back, at game speed, which is also the recording of a diver swimming toward shore.
    private IEnumerable<Wait> DepthAndHeading(BatchContext ctx, Pawn diver, CellRect area, List<IntVec3> sea)
    {
        var map = ctx.Map;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        if (diver.jobs.curDriver is JobDriver_DiveTrip) diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        int z = area.minZ + Height / 2;
        var deepSpot = new IntVec3(area.minX + Land + 7, 0, z);
        var shallowSpot = new IntVec3(area.minX + Land + 1, 0, z);
        float shallowBefore = MapComponent_FishStock.SwimDepthAt(map, shallowSpot);
        int buildsBefore = SwimDepthGrid.Builds;
        var band = sea.Where(c => c.x - area.minX < Land + 3).ToList();
        foreach (var c in band) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterMovingChestDeep);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        if (zone == null || zone.Cells.Count != sea.Count)
        {
            Find.Selector.ClearSelection();
            new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(sea);
            zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        }
        float deepDepth = MapComponent_FishStock.SwimDepthAt(map, deepSpot), shallowDepth = MapComponent_FishStock.SwimDepthAt(map, shallowSpot);
        int builds = SwimDepthGrid.Builds - buildsBefore;
        ctx.Setup(string.Format(CultureInfo.InvariantCulture,
            "Developer painted {0} cells of WaterMovingChestDeep along the shore (left painted for the rest of the batch); zone {1} cells; " +
            "swim depth at {2} {3:0.00}, at {4} {5:0.00} (was {6:0.00}), {7} rebuild(s)",
            band.Count, zone?.Cells.Count ?? 0, deepSpot, deepDepth, shallowSpot, shallowDepth, shallowBefore, builds)); // not translated
        diver.jobs.StartJob(JobMaker.MakeJob(SpearfishingDefOf.Spearfishing_Spearfish, deepSpot), Verse.AI.JobCondition.InterruptForced);
        ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority to 0, sent them spearfishing at {deepSpot} and steers them under the water: hold, swim to {shallowSpot}, hold, swim back, hold");

        // Phases: 0 hold deep, 1 swim west, 2 hold shallow, 3 swim east, 4 hold deep, 5 done. Paused at the surface.
        int phase = 0, held = 0, dives = 0, restarts = 0, shallowHold = 0;
        bool wasUnder = false;
        float bottomDeep = float.NaN, bottomShallow = float.NaN, bottomDeepAgain = float.NaN;
        float blurDeep = float.NaN, blurShallow = float.NaN, blurDeepAgain = float.NaN;
        float headingWest = float.NaN, headingEast = float.NaN;
        // Ticket 27: the diver's shoals swim over the band and the open water too; their settled fish are sampled every tick.
        float fishShallowSum = 0f, fishDeepSum = 0f;
        int fishShallowN = 0, fishDeepN = 0;
        // Ticket 47: the shadow's pose every tick under the water, relative to the pawn, for the turn about the body.
        var poses = new List<(int Tick, int Dive, float Heading, Vector3 Centre, Vector3 Head, float Speed)>();
        const int HoldTicks = 60, ShallowSettleTicks = 900;
        IntVec3 Target() => phase is 1 or 2 ? shallowSpot : deepSpot;
        void Steer()
        {
            if (phase >= 5) return;
            DiveVisuals.FishBlurSample(diver, ref fishShallowSum, ref fishShallowN, ref fishDeepSum, ref fishDeepN);
            if (diver.jobs.curDriver is not JobDriver_DiveTrip d)
            {
                // A full stringer or a turn home ends the trip; start another so the walk goes on.
                if (!diver.Downed && diver.jobs.curJob?.def != SpearfishingDefOf.Spearfishing_Spearfish)
                {
                    diver.jobs.StartJob(JobMaker.MakeJob(SpearfishingDefOf.Spearfishing_Spearfish, Target()), Verse.AI.JobCondition.InterruptForced);
                    restarts++;
                }
                wasUnder = false;
                return;
            }
            if (!d.Submerged) { wasUnder = false; held = 0; return; }
            if (!wasUnder) dives++;
            wasUnder = true;
            if (DiveVisuals.DiveShadowPoseOf(diver, out float poseHeading, out Vector3 poseCentre, out Vector3 poseHead))
                poses.Add((Find.TickManager.TicksGame, dives, poseHeading, poseCentre, poseHead, DiveVisuals.DiveSpeedOf(diver)));
            IntVec3 target = Target();
            bool there = diver.Position == target && !diver.pather.Moving;
            if (!there && (!diver.pather.Moving || diver.pather.Destination.Cell != target)) diver.pather.StartPath(target, Verse.AI.PathEndMode.OnCell);
            float bottom = DiveVisuals.DiveShadowBottomSizeOf(diver), blur = DiveVisuals.DiveShadowBlurOf(diver);
            switch (phase)
            {
                case 0 or 2 or 4:
                    if (diver.Position.DistanceTo(target) > 1.5f) { held = 0; break; }
                    if (++held < HoldTicks) break;
                    // Ticket 39: the shallow hold also waits, up to ShallowSettleTicks, until a shoal fish has eased over the
                    // band. A spearfisher's shoals scatter away from the diver, so over a 3-cell band a 60-tick hold sometimes
                    // ended before any fish settled there ("no shoal fish settled over shallow water", ticket 36).
                    if (phase == 2 && fishShallowN == 0 && held < ShallowSettleTicks) break;
                    if (phase == 0) { bottomDeep = bottom; blurDeep = blur; }
                    else if (phase == 2) { bottomShallow = bottom; blurShallow = blur; shallowHold = held; }
                    else { bottomDeepAgain = bottom; blurDeepAgain = blur; }
                    phase++;
                    held = 0;
                    break;
                case 1 or 3:
                    // Sample the heading well into the swim, two or more cells from either end.
                    int x = diver.Position.x;
                    if (x > shallowSpot.x + 1 && x < deepSpot.x - 1 && diver.pather.Moving)
                    {
                        if (phase == 1 && x <= shallowSpot.x + 3) headingWest = DiveVisuals.DiveShadowHeadingOf(diver);
                        if (phase == 3 && x >= deepSpot.x - 3) headingEast = DiveVisuals.DiveShadowHeadingOf(diver);
                    }
                    if (diver.Position == target) { phase++; held = 0; }
                    break;
            }
        }
        var tick = Kit.All(Kit.KeepRested(diver), Steer);
        // Kept at game pace (ticket 36): the shadow's bottom and blur ease over half a real second, and each reading follows a
        // 60-tick hold, a second at 1x. At 3x the hold is a third of a second and the value would be read before it settled.
        for (int i = 0; i < 160 && phase < 5; i++)
        {
            var pace = Wait.Seconds(0.5, simulate: true);
            pace.EveryTick = tick;
            yield return pace;
        }
        diver.pather.StopDead();

        static string F(float v) => float.IsNaN(v) ? "none" : v.ToString("0.000", CultureInfo.InvariantCulture); // not translated
        bool depthOk = !float.IsNaN(bottomDeep) && !float.IsNaN(bottomShallow) && !float.IsNaN(bottomDeepAgain) &&
                       bottomShallow > bottomDeep + 0.05f && bottomDeepAgain < bottomShallow - 0.05f;
        ctx.Begin("spearfishing.visuals-dive-shadow-follows-depth").Subject(diver)
            .Expect("bottomSizeShallow", "> bottomSizeDeep + 0.05").Expect("bottomSizeDeepAgain", "< bottomSizeShallow - 0.05")
            .Expect("swimDepthShallow", 0)
            .Observe("swimDepthDeep", F(deepDepth)).Observe("swimDepthShallow", F(shallowDepth)).Observe("swimDepthShallowBeforePaint", F(shallowBefore))
            .Observe("gridRebuilds", builds).Observe("bottomSizeDeep", F(bottomDeep)).Observe("bottomSizeShallow", F(bottomShallow))
            .Observe("bottomSizeDeepAgain", F(bottomDeepAgain)).Observe("dives", dives).Observe("tripRestarts", restarts).Observe("phaseReached", phase)
            .Evidence("Bottom sizes are the renderer's eased per-diver value, read after the diver held a second over each spot; the chest-deep band reads 0 only if the grid rebuilt after the paint.")
            .Check(depthOk && shallowDepth == 0f && deepDepth > 0.3f, "the dive shadow's bottom did not grow over shallow water and shrink again over deep water");
        bool blurOk = !float.IsNaN(blurDeep) && !float.IsNaN(blurShallow) && !float.IsNaN(blurDeepAgain) &&
                      blurShallow < blurDeep - 0.1f && blurDeepAgain > blurShallow + 0.1f;
        ctx.Begin("spearfishing.visuals-dive-shadow-blur-follows-depth").Subject(diver)
            .Expect("blurShallow", "< blurDeep - 0.1").Expect("blurDeepAgain", "> blurShallow + 0.1")
            .Observe("blurDeep", F(blurDeep)).Observe("blurShallow", F(blurShallow)).Observe("blurDeepAgain", F(blurDeepAgain))
            .Observe("swimDepthDeep", F(deepDepth)).Observe("swimDepthShallow", F(shallowDepth)).Observe("phaseReached", phase)
            .Evidence("Blur is the renderer's eased per-diver level, 0 crisp, 1 medium, 2 soft, read after the diver held a second over each spot.")
            .Check(blurOk, "the dive shadow's edge was not sharper over shallow water than over deep water");
        float fishShallow = fishShallowN > 0 ? fishShallowSum / fishShallowN : float.NaN;
        float fishDeep = fishDeepN > 0 ? fishDeepSum / fishDeepN : float.NaN;
        ctx.Begin("spearfishing.visuals-fish-blur-follows-depth").Subject(diver)
            .Expect("fishSamplesShallow", "> 0").Expect("fishSamplesDeep", "> 0").Expect("fishBlurShallow", "< fishBlurDeep - 0.1")
            .Observe("fishSamplesShallow", fishShallowN).Observe("fishSamplesDeep", fishDeepN)
            .Observe("fishBlurShallow", F(fishShallow)).Observe("fishBlurDeep", F(fishDeep))
            .Observe("swimDepthDeep", F(deepDepth)).Observe("swimDepthShallow", F(shallowDepth)).Observe("phaseReached", phase)
            .Observe("shallowHoldTicks", shallowHold)
            .Evidence("Each tick of the swim, the diver's shoal fish that had eased to their cell's depth were sampled: blur is the renderer's level, 0 crisp, 1 medium, 2 soft; shallow means swim depth under 0.1, deep over 0.3.")
            .Check(fishShallowN > 0 && fishDeepN > 0 && fishShallow < fishDeep - 0.1f,
                fishShallowN == 0 ? "no shoal fish settled over shallow water during the swim"
                : fishDeepN == 0 ? "no shoal fish settled over deep water during the swim"
                : "shoal fish over shallow water were not sharper than fish over deep water"); // not translated
        bool headingOk = !float.IsNaN(headingWest) && !float.IsNaN(headingEast) &&
                         Mathf.Abs(Mathf.DeltaAngle(headingWest, 270f)) <= 30f && Mathf.Abs(Mathf.DeltaAngle(headingEast, 90f)) <= 30f;
        ctx.Begin("spearfishing.visuals-dive-shadow-heading").Subject(diver)
            .Expect("headingSwimmingWest", "270 +- 30").Expect("headingSwimmingEast", "90 +- 30")
            .Observe("headingSwimmingWest", F(headingWest)).Observe("headingSwimmingEast", F(headingEast)).Observe("phaseReached", phase)
            .Evidence("Headings are degrees clockwise from north, read from the renderer while the diver swam under the water, two or more cells into each swim.")
            .Check(headingOk, "the dive shadow did not turn to the way the diver swam");

        // Ticket 47: the shadow turns about the middle of the body. Over the largest heading change within one dive (any two
        // poses up to TurnWindow ticks apart, so the reversal at the shallow spot is in reach whichever dive it falls in), the
        // shadow's centre, relative to the pawn, must move less than its head does. Relative to the pawn so travel cancels:
        // pinned at the head, the head stays put and the centre swings round it.
        const int TurnWindow = 180;
        int best0 = -1, best1 = -1;
        float bestTurn = 0f;
        for (int j = 0; j < poses.Count; j++)
            for (int i = j - 1; i >= 0 && poses[i].Dive == poses[j].Dive && poses[j].Tick - poses[i].Tick <= TurnWindow; i--)
            {
                float turn = Mathf.Abs(Mathf.DeltaAngle(poses[i].Heading, poses[j].Heading));
                if (turn > bestTurn) { bestTurn = turn; best0 = i; best1 = j; }
            }
        float centreMoved = float.NaN, headMoved = float.NaN;
        string trace = "none"; // not translated
        int turnTicks = -1;
        if (best0 >= 0)
        {
            var p0 = poses[best0];
            var p1 = poses[best1];
            centreMoved = (p1.Centre - p0.Centre).magnitude;
            headMoved = (p1.Head - p0.Head).magnitude;
            turnTicks = p1.Tick - p0.Tick;
            // Heading and smoothed speed (cells per real second) through the turn, every few ticks, to tune the slow roll.
            var parts = new List<string>();
            for (int k = Math.Max(0, best0 - 20); k <= Math.Min(poses.Count - 1, best1 + 20); k += 4)
                if (poses[k].Dive == p0.Dive)
                    parts.Add(string.Format(CultureInfo.InvariantCulture, "{0}:{1:0}@{2:0.00}", poses[k].Tick - p0.Tick, poses[k].Heading, poses[k].Speed));
            trace = string.Join(" ", parts); // not translated
        }
        bool pivotOk = bestTurn >= 90f && centreMoved < headMoved;
        ctx.Begin("spearfishing.visuals-dive-shadow-turns-about-body").Subject(diver)
            .Expect("largestTurnDegrees", ">= 90").Expect("centreMovedCells", "< headMovedCells")
            .Observe("largestTurnDegrees", F(bestTurn)).Observe("turnTicks", turnTicks)
            .Observe("centreMovedCells", F(centreMoved)).Observe("headMovedCells", F(headMoved))
            .Observe("poses", poses.Count).Observe("dives", dives).Observe("phaseReached", phase).Observe("trace", trace)
            .Evidence("Poses are the renderer's last drawn shadow, read each tick under the water: centre and head relative to the pawn's draw position, in cells; the turn is the largest heading change between two poses of one dive at most 180 ticks apart. Trace: ticks from the turn's start:heading@speed.")
            .Check(pivotOk, bestTurn < 90f ? "no heading change of 90 degrees or more under the water"
                : "the dive shadow turned about its head: its centre moved as much as its head or more"); // not translated
    }

    // Ticket 34: on the sea, a lake and a river, one dive trip each from the shore: the dive shadow must be drawn on every
    // frame the diver is under the water and in view, and the shoal fish on every frame the diver is in the water and in
    // view. In the water means Waves has the diver swimming, or they are under, on fishing water a pawn can swim in.
    // Frames are counted by a hook at the end of the renderer's frame (DiveVisuals.FrameHook), which runs whether or not
    // anything was drawn; the view is the camera's own rect. The strip is repainted for each water and put back afterwards.
    private IEnumerable<Wait> EveryWater(BatchContext ctx, Pawn diver, CellRect area, List<IntVec3> sea, List<IntVec3> land)
    {
        var map = ctx.Map;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        if (diver.jobs.curDriver is JobDriver_SeaTrip) diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        var before = sea.ToDictionary(c => c, c => c.GetTerrain(map));
        int z = area.minZ + Height / 2;
        var start = new IntVec3(area.minX + 1, 0, z);
        var spot = new IntVec3(area.minX + Land + 7, 0, z);
        var waters = new[] { TerrainDefOf.WaterOceanDeep, TerrainDefOf.WaterDeep, TerrainDefOf.WaterMovingChestDeep };
        // Warm water, as in the freshwater batch, so cold never ends a trip before its dive.
        var testTemperature = HarmonyLib.AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated
        testTemperature?.SetValue(null, 20f);
        ctx.Setup($"Developer set Waves' test temperature (the water) to 20 C: {(testTemperature != null ? "done" : "not found")}");
        foreach (var water in waters)
        {
            string name = water == TerrainDefOf.WaterOceanDeep ? "sea" : water == TerrainDefOf.WaterDeep ? "lake" : "river"; // not translated
            if (!ctx.Selected($"spearfishing.visuals-shadow-every-frame-{name}") && !ctx.Selected($"spearfishing.visuals-fish-every-frame-{name}")) continue;
            foreach (var c in sea) map.terrainGrid.SetTerrain(c, water);
            var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
            if (zone == null || zone.Cells.Count != sea.Count)
            {
                zone?.Delete();
                Find.Selector.ClearSelection();
                new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(sea);
                Find.Selector.ClearSelection();
                zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
            }
            diver.Position = start;
            diver.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
            diver.jobs.StartJob(JobMaker.MakeJob(SpearfishingDefOf.Spearfishing_Spearfish, spot), Verse.AI.JobCondition.InterruptForced);
            ctx.Setup($"Developer painted the {sea.Count} sea cells {water.defName} (zone {zone?.Cells.Count ?? 0} cells), put {diver.LabelShort} on the shore at {start} and sent them spearfishing at {spot}");

            int under = 0, shadow = 0, wet = 0, fish = 0, framesOut = 0, dives = 0, restarts = 0;
            string firstNoShadow = null, firstNoFish = null;
            bool wasUnder = false, done = false;
            DiveVisuals.FrameHook = m =>
            {
                if (m != map || Find.CurrentMap != map || !diver.Spawned || diver.jobs.curDriver is not JobDriver_DiveTrip d) return;
                if (!Find.CameraDriver.CurrentViewRect.Contains(diver.Position)) { framesOut++; return; }
                bool submerged = d.Submerged;
                if (submerged)
                {
                    under++;
                    if (DiveVisuals.DiveShadowDrawnThisFrame(diver)) shadow++;
                    else firstNoShadow ??= $"frame {Time.frameCount} tick {Find.TickManager.TicksGame} at {diver.Position}"; // not translated
                }
                if ((submerged || diver.Swimming) && WavesBridge.IsSwimmableFishingWater(map, diver.Position) && Find.CameraDriver.ZoomRootSize <= 40f)
                {
                    wet++;
                    if (DiveVisuals.FishDrawnThisFrame(diver)) fish++;
                    else firstNoFish ??= $"frame {Time.frameCount} tick {Find.TickManager.TicksGame} at {diver.Position}, under {submerged}: {DiveVisuals.ShoalDiagnosis(diver)}"; // not translated
                }
            };
            void Tick()
            {
                // A trip that ends before its dive (a turn home) is started again, so each water gets a whole dive.
                if (dives == 0 && diver.jobs.curDriver is not JobDriver_DiveTrip && !diver.Downed && restarts < 5)
                {
                    diver.jobs.StartJob(JobMaker.MakeJob(SpearfishingDefOf.Spearfishing_Spearfish, spot), Verse.AI.JobCondition.InterruptForced);
                    restarts++;
                }
                bool u = diver.jobs.curDriver is JobDriver_DiveTrip { Submerged: true };
                if (u && !wasUnder) dives++;
                if (!u && wasUnder) done = true;
                wasUnder = u;
            }
            var tick = Kit.All(Kit.KeepRested(diver), Tick);
            // Waves' veil and Living Waters' water animate only while the game reports itself unpaused in the map's frame update.
            var harmony = new HarmonyLib.Harmony(Harness.Settings.HarmonyId + ".visuals-water"); // not translated
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(Map), nameof(Map.MapUpdate)),
                prefix: new HarmonyLib.HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Prefix)),
                postfix: new HarmonyLib.HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Postfix)));
            bool Finished() => done && !wasUnder && diver.jobs.curDriver is JobDriver_DiveTrip { AtDiveSpot: true };
            FrameCap cap = null;
            try
            {
                if (RunRecording.Enabled)
                {
                    // Recorded: game speed, for the approval clip.
                    for (int i = 0; i < 120 && !Finished(); i++)
                    {
                        var pace = Wait.Seconds(1, simulate: true);
                        pace.EveryTick = tick;
                        yield return pace;
                    }
                    var after = Wait.Seconds(2, simulate: true);
                    after.EveryTick = tick;
                    yield return after;
                }
                else
                {
                    // Ticket 37: the frame rate is uncapped for these loops only, as each pair waits for a drawn frame.
                    cap = FrameCap.Lift();
                    int framesBefore = Time.frameCount, pairs = 0;
                    var clock = Stopwatch.StartNew();
                    // Four ticks a frame, so every frame of the swim out, a whole dive and the time back at the surface is drawn.
                    for (int f = 0; f < 4000 && !Finished(); f++, pairs++)
                    {
                        yield return Wait.Ticks(4, tick);
                        yield return Wait.Frames(1);
                    }
                    // A little more at the surface, so the shoals are watched after the dive too.
                    for (int f = 0; f < 60; f++, pairs++)
                    {
                        yield return Wait.Ticks(4, tick);
                        yield return Wait.Frames(1);
                    }
                    double seconds = clock.Elapsed.TotalSeconds;
                    ctx.Setup(string.Format(CultureInfo.InvariantCulture,
                        "Frame cap lifted for the {0} loops ({1}): {2} tick-and-frame pairs, {3} frames in {4:0.0} s, {5:0.00} ms a pair", // not translated
                        water.defName, cap.Description, pairs, Time.frameCount - framesBefore, seconds, pairs > 0 ? seconds * 1000 / pairs : 0));
                }
            }
            finally
            {
                cap?.Restore();
                DiveVisuals.FrameHook = null;
                harmony.UnpatchAll(harmony.Id);
            }
            // Where the art sits among the water layers: at sea over Waves' veil, on fresh water over Living Waters' veil.
            bool fresh = water != TerrainDefOf.WaterOceanDeep;
            int shadowQueue = DiveVisuals.DiveShadowRenderQueue(fresh), fishQueue = DiveVisuals.FishRenderQueue(fresh);
            int cover = fresh ? LivingWatersBodyQueue() : WavesVeilQueue();
            ctx.Begin($"spearfishing.visuals-shadow-every-frame-{name}").Subject(diver)
                .Expect("dives", ">= 1").Expect("framesUnderInView", "> 0").Expect("framesWithShadow", "= framesUnderInView")
                .Observe("water", water.defName).Observe("dives", dives).Observe("tripRestarts", restarts).Observe("framesUnderInView", under).Observe("framesWithShadow", shadow)
                .Observe("firstFrameWithoutShadow", firstNoShadow ?? "none").Observe("framesOutOfView", framesOut)
                .Evidence("Counted at the end of each frame's dive visuals: the diver on a dive trip, under the water and inside the camera's view rect, " +
                          "against the frames the shadow was drawn for them.")
                .Expect("shadowQueue", fresh ? "> Living Waters' veil (when loaded)" : "> Waves' shore veil")
                .Observe("shadowQueue", shadowQueue).Observe("coveringLayerQueue", cover < 0 ? "none loaded" : cover.ToString())
                .Check(dives >= 1 && under > 0 && shadow == under && shadowQueue > cover, $"the dive shadow was missing on some frames under the {name} water, or drawn under the water's top layer");
            ctx.Begin($"spearfishing.visuals-fish-every-frame-{name}").Subject(diver)
                .Expect("framesInWaterInView", "> 0").Expect("framesWithFish", "= framesInWaterInView")
                .Observe("water", water.defName).Observe("framesInWaterInView", wet).Observe("framesWithFish", fish)
                .Observe("firstFrameWithoutFish", firstNoFish ?? "none")
                .Evidence("Counted at the end of each frame: the diver swimming (Waves' answer) or under, on swimmable fishing water, in the camera's " +
                          "view and zoomed in enough for fish, against the frames at least one of their shoal fish was drawn. Full stock.")
                .Expect("fishQueue", fresh ? "> Living Waters' veil (when loaded)" : "> Waves' shore veil")
                .Observe("fishQueue", fishQueue).Observe("coveringLayerQueue", cover < 0 ? "none loaded" : cover.ToString())
                .Check(wet > 0 && fish == wet && fishQueue > cover, $"the shoals were missing on some frames in the {name} water, or drawn under the water's top layer");
            diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
            if (diver.jobs.curDriver is JobDriver_SeaTrip) diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        }
        testTemperature?.SetValue(null, null);
        foreach (var pair in before) map.terrainGrid.SetTerrain(pair.Key, pair.Value);
        diver.Position = start;
        diver.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
        ctx.Setup($"Developer painted the sea cells back as they were and put {diver.LabelShort} back on the shore");
    }

    // The queue of Waves' shore veil (its later pass), read from Waves; -1 if not found.
    private static int WavesVeilQueue() =>
        HarmonyLib.AccessTools.Field("RimWorldWaves.WaveMaterials:VeilTurned")?.GetValue(null) is Material m ? m.renderQueue : -1; // not translated

    // The top queue of Living Waters' water body layers and its veil; -1 when Living Waters is not loaded, which leaves fresh
    // water with nothing drawn over the art (the default mod set).
    private static int LivingWatersBodyQueue()
    {
        if (!ModsConfig.IsActive("patrickschwarzer.rivers")) return -1; // not translated
        int top = -1;
        foreach (string name in new[] { "Wet", "Body", "Shallows", "Silt", "Veil" }) // not translated
            if (HarmonyLib.AccessTools.Field("RimWorldRivers.RiverMaterials:" + name)?.GetValue(null) is Material m) top = Mathf.Max(top, m.renderQueue); // not translated
        return top;
    }

    // Ticket 37: lifts the game's frame cap for a loop that waits for each drawn frame, and puts it back. RimWorld 1.7 runs on
    // Waylith, where QualitySettings.vSyncCount only logs a stub warning: vsync is the window's present mode, and the game's
    // target frame rate (the monitor's refresh rate, set at startup) is a separate cap. Both are lifted, never while recording.
    private sealed class FrameCap
    {
        private readonly int targetFrameRate;
        private readonly VSyncMode? vSync;
        public string Description { get; }

        private FrameCap(int targetFrameRate, VSyncMode? vSync, string presentMode)
        {
            this.targetFrameRate = targetFrameRate;
            this.vSync = vSync;
            Description = $"was target {targetFrameRate} fps, present mode {presentMode}"; // not translated
        }

        public static FrameCap Lift()
        {
            // Read by reflection: the present mode's type is in an assembly the cases do not reference. A change waits for the next
            // frame, and the previous water's restore has had none, so a pending mode is the one to put back.
            var context = HarmonyLib.AccessTools.Property(typeof(EngineApplication), "RenderContext")?.GetValue(EngineApplication.Instance); // not translated
            object mode = context == null ? null
                : HarmonyLib.AccessTools.Field(context.GetType(), "_pendingPresentMode")?.GetValue(context) ?? // not translated
                  HarmonyLib.AccessTools.Property(context.GetType(), "PresentMode")?.GetValue(context); // not translated
            // Vulkan present modes: 0 immediate, 1 mailbox, 2 FIFO, 3 FIFO relaxed.
            VSyncMode? vSync = mode == null ? null : Convert.ToInt32(mode) switch { 0 => VSyncMode.Off, 1 => VSyncMode.TripleBuffer, _ => VSyncMode.VSync };
            var cap = new FrameCap(Application.targetFrameRate, vSync, mode?.ToString() ?? "unknown"); // not translated
            Application.targetFrameRate = 1000;
            if (vSync.HasValue && vSync != VSyncMode.Off) EngineWindow.SetVSyncMode(VSyncMode.Off);
            return cap;
        }

        public void Restore()
        {
            Application.targetFrameRate = targetFrameRate;
            if (vSync.HasValue && vSync != VSyncMode.Off) EngineWindow.SetVSyncMode(vSync.Value);
        }
    }
}
