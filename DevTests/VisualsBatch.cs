using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 12 and spec "Dive visuals", "Performance budget": a diver is hidden while under the water and
// shown again at the surface; a diver resting between dives and a floating snorkeler are drawn face down, and a pawn
// swimming out is not (ticket 18); since ticket 33 a swimmer at the spot is mostly face down with a look-up now and then,
// always face down in the second before a dive, and never face down while wading; fish shadows are drawn only while someone is diving; a catch, and only a catch, plays the
// speared-shadow effect; with nobody diving the renderer does no per-frame work; the setting turns all of it off and keeps
// divers in view; nothing it draws reaches the save. Since ticket 34, on sea, lake and river water the dive shadow is drawn on
// every frame under the water and the shoals on every frame in it, above the water layer that covers them, and a swimmer's
// mask and snorkel stay drawn in the water. How it looks is the user's review in ticket 14, so these cases check
// what is drawn and when, through the renderer's read-only counters and its per-pawn draw decision, not the look.
// Since ticket 37 the every-frame checks on each water and ticket 22's depth steering are in VisualsSlowBatch.
//
// Mechanical setup as in TripBatch: a strip of WaterOceanDeep beside land, zoned whole; the quickstart colonists removed;
// the diver kept rested. Windows that need frames drawn run at 3x, and at game pace (1x) when the run is recorded so a clip
// shows the game as played (ticket 36, GamePace).
public class VisualsBatch : Batch
{
    private const int Land = 4, Width = 16, Height = 10;
    private const int TripTicks = 30000;
    // The sea's stock fraction while the snorkeler swims: one shoal below a third, and the diver still dives above a quarter.
    private const float FishedDownTo = 0.3f;
    private const int IdleFrames = 30;

    public override string Id => "spearfishing-visuals";
    public override int SegmentCount => 2;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.visuals-idle-no-work", Levels.Mechanical),
        new PlannedCase("spearfishing.visuals-diver-hidden-under-water", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-diver-face-down-at-surface", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-shadows-only-while-diving", Levels.Mechanical),
        new PlannedCase("spearfishing.visuals-dive-shadow-falls-and-rises", Levels.Mechanical),
        new PlannedCase("spearfishing.visuals-surface-animations-per-dive", Levels.Mechanical),
        new PlannedCase("spearfishing.visuals-spear-effect-on-catch-only", Levels.Mechanical),
        new PlannedCase("spearfishing.visuals-catch-fish-rides", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-no-ride-without-a-fish", Levels.Mechanical),
        new PlannedCase("spearfishing.visuals-setting-off", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-edge-dive-wades-in-normal-look", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-shadows-stay-over-water", Levels.Mechanical),
        new PlannedCase("spearfishing.visuals-snorkeler-face-down", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-mask-stays-on-in-water", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-wading-pawn-not-face-down", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-not-face-down-on-land", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-face-down-turns-with-travel", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-wading-pawn-faces-travel", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-face-down-starts-toward-travel", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-spear-at-swimmers-side", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-shoals-only-in-water", Levels.Mechanical),
        new PlannedCase("spearfishing.visuals-shoal-sizes", Levels.Mechanical),
        new PlannedCase("spearfishing.visuals-shoal-fewer-when-fished-out", Levels.Mechanical),
        new PlannedCase("spearfishing.visuals-shoal-scatters-and-regroups", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-shoal-fish-swim-on-their-own", Levels.Mechanical),
        new PlannedCase("spearfishing.visuals-shoal-circles-snorkeler", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-diver-stalks-shoal", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.visuals-not-saved", Levels.Mechanical),
    };

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        if (index == 1)
        {
            if (ctx.Selected("spearfishing.visuals-not-saved"))
                foreach (var wait in Reloaded(ctx)) yield return wait;
            yield break;
        }

        var map = ctx.Map;
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; dive visuals setting {DiveVisuals.On}");
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        var land = area.Cells.Where(c => c.x - area.minX < Land).ToList();
        var sea = area.Cells.Where(c => c.x - area.minX >= Land).ToList();
        foreach (var c in sea) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        ctx.Setup($"Developer painted {sea.Count} cells of WaterOceanDeep in {area} beside {land.Count} land cells");
        // A wading strip between the shore and the deep water (ticket 33): the swimmers walk through it on the way out and home.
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
        // Melee 0, so the catch chance is low enough that a 1,200-tick dive (ticket 25) rarely fills the stringer. A full
        // stringer ends the dive early, and the shadow case needs a dive watched to its planned end.
        diver.skills.GetSkill(SkillDefOf.Melee).Level = 0;
        // Ticket 39: a foam buoy raises the stringer from 4 to 10, so the one watched trip lasts about two and a half times as
        // long. Ticket 37's one-trip counts (stalks ending nearer 3, scatters ending farther away 1 to 3, catches 4) sat within
        // 1 or 2 of their floors; with the buoy they read 12, 5 and 10 (run 20261117-143735). Regroups need drawn frames, so
        // the game-pace window below gives them room instead.
        diver.apparel.Wear((Apparel)ThingMaker.MakeThing(Kit.Def("Spearfishing_FoamBuoy")), dropReplacedApparel: false, locked: true); // not translated
        ctx.Setup($"Developer equipped {diver.LabelShort} with a normal pole spear and a foam buoy (stringer {SpearfishingUtility.StringerCapacity(diver)}), " +
                  "set Melee to 0 and held their Spearfishing priority at 0");

        if (!Kit.Require(ctx, "spearfishing.visuals-idle-no-work",
                (zone != null && zone.Cells.Count == sea.Count, "the spearfishing zone covers the sea strip"),
                (WavesBridge.SwimmingOn, "Waves swimming is on"),
                (DiveVisuals.On, "the dive visuals setting is on")))
        {
            Kit.SkipRemaining(ctx, this, "the visuals setup failed", CoverageReasons.Blocked);
            yield break;
        }

        // Nobody diving: the frame hook must return before doing anything, and no pawn draw is changed.
        int framesBefore = DiveVisuals.FramesWorked, frameCountBefore = Time.frameCount, activeIdle = DiveVisuals.ActiveDivers;
        int faceDownIdleBefore = DiveVisuals.FaceDownDraws;
        var extrasIdle = Extras.Now();
        var shoalsIdleBefore = ShoalCounters.Now();
        yield return Wait.Frames(IdleFrames);
        int idleFrames = Time.frameCount - frameCountBefore, idleWorked = DiveVisuals.FramesWorked - framesBefore;
        int idleFaceDown = DiveVisuals.FaceDownDraws - faceDownIdleBefore;
        var idleExtras = Extras.Now().Minus(extrasIdle);
        int idleShoals = DiveVisuals.ShoalCount;
        var idleShoalEvents = ShoalCounters.Now().Minus(shoalsIdleBefore);
        ctx.Begin("spearfishing.visuals-idle-no-work")
            .Expect("activeDivers", 0).Expect("framesWorked", 0).Expect("faceDownDraws", 0).Expect("extraDraws", 0).Expect("framesElapsed", $">= {IdleFrames}")
            .Expect("shoals", 0).Expect("shoalEvents", "none")
            .Observe("activeDivers", activeIdle).Observe("framesWorked", idleWorked).Observe("faceDownDraws", idleFaceDown)
            .Observe("extraDraws", idleExtras.ToString()).Observe("framesElapsed", idleFrames)
            .Observe("shoals", idleShoals).Observe("shoalEvents", idleShoalEvents.ToString())
            .Evidence("Both pawn draw patches and the frame hook test the renderer's empty list first.")
            .Check(activeIdle == 0 && idleWorked == 0 && idleFaceDown == 0 && idleExtras.Total == 0 && idleFrames >= IdleFrames &&
                   idleShoals == 0 && idleShoalEvents.None,
                "the renderer did work, or kept shoals, with nobody diving");

        // A --case run skips the waits of each part no selected case reads; the runner reports the rest as not selected. The
        // wading, land and heading cases near the end read the first trip, the edge dive and the snorkeler together.
        bool Wants(params string[] cases) => cases.Any(c => ctx.Selected("spearfishing.visuals-" + c));
        string[] combined = { "wading-pawn-not-face-down", "not-face-down-on-land", "face-down-turns-with-travel", "wading-pawn-faces-travel",
            "face-down-starts-toward-travel", "shoal-fewer-when-fished-out" };
        bool firstTrip = Wants(combined) || Wants("diver-hidden-under-water", "diver-face-down-at-surface", "shadows-only-while-diving",
            "dive-shadow-falls-and-rises", "surface-animations-per-dive", "spear-effect-on-catch-only", "catch-fish-rides", "no-ride-without-a-fish", "shoals-only-in-water", "shoal-sizes",
            "shoal-scatters-and-regroups", "shoal-fish-swim-on-their-own", "diver-stalks-shoal");
        bool edgeDive = Wants("edge-dive-wades-in-normal-look", "shadows-stay-over-water", "wading-pawn-faces-travel", "face-down-starts-toward-travel");
        bool snorkel = Wants(combined) || Wants("snorkeler-face-down", "mask-stays-on-in-water", "shoal-circles-snorkeler");

        if (firstTrip) diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
        ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority to {(firstTrip ? 1 : 0)}");
        int fishBefore = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);
        int shadowsBefore = DiveVisuals.ShadowsDrawn, effectsBefore = DiveVisuals.SpearEffects;
        int dives = 0, rolls = 0, lastRolls = 0, catches = 0, lastStringer = 0, submergedTicks = 0, submergedShown = 0, surfaceTicks = 0, surfaceHidden = 0, maxActive = 0;
        bool tripSeen = false, wasSubmerged = false;
        int bubblesAtSurfaceTicks = 0, lastBubbles = DiveVisuals.BubblesDrawn;
        var faceDown = new FaceDownWatch();
        var shadowWatch = new ShadowWatch();
        var catchWatch = new CatchWatch();
        if (firstTrip) RandWatch.Start();
        var extrasTrip = Extras.Now();
        var shoalsTripBefore = ShoalCounters.Now();
        var motionTripBefore = FishMotion.Now();
        int maxShoals = 0, maxShoalTotal = 0, minShoalFish = int.MaxValue, maxShoalFish = 0, shoalTicks = 0, spotTicks = 0;
        float widestShoal = 0f;
        void Watch()
        {
            faceDown.Watch(diver);
            shadowWatch.Watch(diver);
            catchWatch.Watch(diver);
            DiveVisuals.ShoalStats(diver, out int shoals, out int shoalFish, out int fewest, out int most);
            if (shoals > 0)
            {
                shoalTicks++;
                maxShoals = Mathf.Max(maxShoals, shoals);
                maxShoalTotal = Mathf.Max(maxShoalTotal, shoalFish);
                minShoalFish = Mathf.Min(minShoalFish, fewest);
                maxShoalFish = Mathf.Max(maxShoalFish, most);
            }
            widestShoal = Mathf.Max(widestShoal, DiveVisuals.LargestShoalSpread);
            if (diver.jobs.curDriver is JobDriver_DiveTrip { AtDiveSpot: true }) spotTicks++;
            if (DiveVisuals.ActiveDivers > maxActive) maxActive = DiveVisuals.ActiveDivers;
            // Frames draw between ticks, so a bubble drawn while the diver was up at the ticks either side drew at the surface.
            bool nowSubmerged = diver.jobs.curDriver is JobDriver_DiveTrip d && d.Submerged;
            if (DiveVisuals.BubblesDrawn > lastBubbles && !nowSubmerged && !wasSubmerged) bubblesAtSurfaceTicks++;
            lastBubbles = DiveVisuals.BubblesDrawn;
            if (diver.jobs.curDriver is not JobDriver_DiveTrip driver)
            {
                wasSubmerged = false;
                return;
            }
            tripSeen = true;
            bool submerged = driver.Submerged, hidden = DiveVisuals.Hides(diver);
            if (submerged && !wasSubmerged) dives++;
            wasSubmerged = submerged;
            if (submerged) { submergedTicks++; if (!hidden) submergedShown++; }
            else { surfaceTicks++; if (hidden) surfaceHidden++; }
            if (driver.FishOnStringer > lastStringer) catches += driver.FishOnStringer - lastStringer;
            lastStringer = driver.FishOnStringer;
            // Several catch rolls a dive (ticket 21); the roll count starts at 0 on each trip.
            if (driver.CatchRolls > lastRolls) rolls += driver.CatchRolls - lastRolls;
            lastRolls = driver.CatchRolls;
        }
        // The wade in and the swim out with frames drawn, so a recording shows the swimmer switch looks on the way (ticket 33).
        // Not for the clip alone: the face-down heading, eased by the frame, and the face-down draws while wading are sampled on
        // frames, and a fast wait moves the pawn over a cell a frame, where the heading stops easing.
        for (int i = 0; firstTrip && i < 20 && !(diver.jobs.curDriver is JobDriver_DiveTrip { Submerged: true }); i++)
            yield return GamePace.Watch(2, Kit.All(Kit.KeepRested(diver), Watch));
        var reachSpot = Wait.Until(() => diver.jobs.curDriver is JobDriver_DiveTrip d && d.Submerged, TripTicks, Kit.All(Kit.KeepRested(diver), Watch));
        if (firstTrip) yield return reachSpot;
        // Readability 03: a catch that takes no shoal fish (none in reach) plays the burst but starts no riding fish. Fired once
        // as the diver goes under, before any catch of this dive, with the shoals' spear made to find nothing.
        int fakeCatches = 0;
        if (Wants("no-ride-without-a-fish"))
        {
            const string noRide = "spearfishing.visuals-no-ride-without-a-fish";
            var tripDriver = diver.jobs.curDriver as JobDriver_DiveTrip;
            bool ridingBefore = DiveVisuals.RidingFish(diver);
            if (reachSpot.TimedOut || tripDriver is not { Submerged: true } || ridingBefore)
                ctx.Begin(noRide).Subject(diver).SetupFailed($"the diver was not under the water with no fish riding (timed out {reachSpot.TimedOut}, riding {ridingBefore})");
            else
            {
                var harmony = new HarmonyLib.Harmony(Harness.Settings.HarmonyId + ".visuals-no-fish"); // not translated
                int effects = DiveVisuals.SpearEffects;
                bool riding;
                try
                {
                    harmony.Patch(HarmonyLib.AccessTools.Method(HarmonyLib.AccessTools.TypeByName("Spearfishing.FishShoals"), "Spear"), // not translated
                        prefix: new HarmonyLib.HarmonyMethod(typeof(VisualsBatch), nameof(NoFishSpeared)));
                    HarmonyLib.AccessTools.Method(typeof(DiveVisuals), "Notify_Speared").Invoke(null, new object[] { tripDriver }); // not translated
                    fakeCatches = DiveVisuals.SpearEffects - effects;
                    riding = DiveVisuals.RidingFish(diver);
                }
                finally
                {
                    harmony.UnpatchAll(harmony.Id);
                }
                ctx.Setup("Developer made the shoals' spear find no fish and played one catch notice for the diver just under the water");
                ctx.Begin(noRide).Subject(diver)
                    .Expect("spearEffects", 1).Expect("ridingFish", false)
                    .Observe("spearEffects", fakeCatches).Observe("ridingFish", riding)
                    .Check(fakeCatches == 1 && !riding, "a catch that took no shoal fish started a riding fish, or played no burst");
            }
        }
        // 12 game seconds of the dive with frames drawn, for the shadow, shoal and face-down draw counts (and a recording).
        if (firstTrip && !reachSpot.TimedOut)
        {
            yield return GamePace.Watch(12, Kit.All(Kit.KeepRested(diver), Watch));
            // A dive now outlasts that window (ticket 21), and fast waits draw few frames, so carry on with frames drawn
            // until the diver has come up and been drawn face down at the surface. The recording shows them surface elsewhere.
            for (int i = 0; i < 20 && faceDown.SpotDraws == 0; i++)
                yield return GamePace.Watch(2, Kit.All(Kit.KeepRested(diver), Watch));
            // Ticket 39: a few seconds of the surface rest at game pace. A shoal's scatter and regroup each last 1.5 real
            // seconds of drawn frames, and a diver under the water keeps scattering them, so regroups come almost only once the
            // diver is up; fast waits add none (a longer trip and a 20 s dive window both left them at 2).
            yield return GamePace.Watch(6, Kit.All(Kit.KeepRested(diver), Watch));
            // Readability 03: the surface flash is timed on the renderer's clock, which runs on drawn frames and fast waits
            // barely draw any. The same goes for the riding fish's draws. So until a ride was drawn and one flash has ended: on
            // to the next ride or surfacing with a fish, then a tick a frame through it (a trip has about 10 catches).
            bool OnTripOut() => diver.jobs.curDriver is JobDriver_DiveTrip { HeadingHome: false };
            bool Wanted() => (DiveVisuals.RidingFish(diver) && catchWatch.DrawsUnder < 30) || (DiveVisuals.FishFlashing(diver) && catchWatch.FlashesEnded == 0);
            for (int i = 0; Wants("catch-fish-rides") && i < 600 && (catchWatch.DrawsUnder < 30 || catchWatch.FlashesEnded == 0) && OnTripOut(); i++)
            {
                if (!Wanted())
                {
                    yield return Wait.Until(() => Wanted() || !OnTripOut(), 6000, Kit.All(Kit.KeepRested(diver), Watch));
                    continue;
                }
                yield return Wait.Ticks(1, Kit.All(Kit.KeepRested(diver), Watch));
                yield return Wait.Frames(1);
            }
        }
        // Fast to the swim home, then the swim home and the walk up the beach at game pace, for the recording (ticket 33) and
        // the same frame-sampled looks as on the way out. Kept at 1x unrecorded too (ticket 36): the trip ends in this window,
        // and the renderer drops a finished trip on its next frame, so at 3x the diver's next trip can start before that frame
        // and the shadows case reads two active divers (run 20261116-224100-spearfishing-visuals-s1-b4c67b0d).
        if (firstTrip) yield return Wait.Until(() => diver.jobs.curDriver is not JobDriver_DiveTrip { HeadingHome: false }, TripTicks,
            Kit.All(Kit.KeepRested(diver), Watch));
        // Ticket 37: the window ends with this trip's job, and no later trip starts. The window used to run while the diver was
        // on any trip, so the next trips started in it and it ran to its 40 s cap. Turning the priority off here would end the
        // trip before the fish are dropped, so the diver is held once this job ends, before Watch sees a new trip's tick.
        var homeTrip = diver.jobs.curDriver as JobDriver_DiveTrip;
        RealtimeWait swimHome = null;
        bool held = false;
        void HoldAfterFirstTrip()
        {
            if (homeTrip != null && diver.jobs.curDriver == homeTrip) return;
            if (swimHome != null) swimHome.Deadline = 0;
            if (!held)
            {
                held = true;
                diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
                ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority to 0 as the first trip's job ended, so no other trip starts");
            }
            if (diver.jobs.curDriver is JobDriver_DiveTrip) diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        }
        for (int i = 0; firstTrip && i < 20 && homeTrip != null && diver.jobs.curDriver == homeTrip; i++)
        {
            swimHome = (RealtimeWait)Wait.Seconds(2, simulate: true);
            swimHome.EveryTick = Kit.All(Kit.KeepRested(diver), HoldAfterFirstTrip, Watch);
            yield return swimHome;
        }
        swimHome = null;
        var trip = Wait.Until(() => tripSeen && diver.jobs.curDriver is not JobDriver_DiveTrip &&
                                    Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish) > fishBefore,
            TripTicks, Kit.All(Kit.KeepRested(diver), HoldAfterFirstTrip, Watch));
        trip.While(() => diver.Dead || diver.Downed ? $"the diver was {(diver.Dead ? "killed" : "downed")}" : null);
        if (firstTrip) yield return trip;

        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        if (diver.jobs.curDriver is JobDriver_DiveTrip) diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority to 0 after the first trip");
        RandWatch.Stop();
        int shadowsTrip = DiveVisuals.ShadowsDrawn - shadowsBefore, effectsTrip = DiveVisuals.SpearEffects - effectsBefore - fakeCatches;
        var tripExtras = Extras.Now().Minus(extrasTrip);
        var tripShoals = ShoalCounters.Now().Minus(shoalsTripBefore);
        var tripMotion = FishMotion.Now().Minus(motionTripBefore);
        yield return Wait.Frames(3);
        int activeAfter = DiveVisuals.ActiveDivers, workedAfter = DiveVisuals.FramesWorked, shadowsAfter = DiveVisuals.ShadowsDrawn;
        yield return Wait.Frames(IdleFrames);
        int workedLater = DiveVisuals.FramesWorked - workedAfter, shadowsLater = DiveVisuals.ShadowsDrawn - shadowsAfter;
        int shoalsAfter = DiveVisuals.ShoalCount;

        ctx.Begin("spearfishing.visuals-shoals-only-in-water").Subject(diver)
            .Expect("ticksWithShoalsOnTrip", "> 0").Expect("shoalsAfterTrip", 0)
            .Observe("ticksWithShoalsOnTrip", shoalTicks).Observe("shoalsAfterTrip", shoalsAfter).Observe("diverPositionAfterTrip", diver.Position.ToString())
            .Evidence("The idle and setting-off cases check there are no shoals with nobody in the water or the setting off.")
            .Check(!trip.TimedOut && shoalTicks > 0 && shoalsAfter == 0, "no shoal swam with the diver, or shoals stayed after they left the water");

        ctx.Begin("spearfishing.visuals-shoal-sizes").Subject(diver)
            .Expect("mostShoals", "1 to 3").Expect("fishInAShoal", "1 to 8").Expect("widestShoalCells", "<= 5")
            .Observe("mostShoals", maxShoals).Observe("fewestInAShoal", minShoalFish == int.MaxValue ? 0 : minShoalFish)
            .Observe("mostInAShoal", maxShoalFish).Observe("mostFishAtOnce", maxShoalTotal).Observe("widestShoalCells", widestShoal.ToString("0.00"))
            .Evidence("Sampled every tick of the trip at full fish stock; the spread is the farthest fish from its shoal's leader.")
            .Check(maxShoals >= 1 && maxShoals <= 3 && minShoalFish >= 1 && maxShoalFish <= 8 && widestShoal <= 5f,
                "a swimmer had too many shoals, a shoal had too many or no fish, or a shoal spread too wide");

        ctx.Begin("spearfishing.visuals-shoal-scatters-and-regroups").Subject(diver)
            .Expect("scatters", "> 0").Expect("regroups", "> 0").Expect("scattersEndingFartherAway", "> 0").Expect("degreesCircled", 0)
            .Observe("scatters", tripShoals.Scatters).Observe("regroups", tripShoals.Regroups)
            .Observe("scattersEndingFartherAway", tripShoals.MovedAway).Observe("degreesCircled", tripShoals.Circled.ToString("0"))
            .Evidence("The diver was the only pawn in the water; a spearfisher's shoals scatter and never circle.")
            .Check(tripShoals.Scatters > 0 && tripShoals.Regroups > 0 && tripShoals.MovedAway > 0 && tripShoals.Circled == 0f,
                "the diver's shoals did not scatter away from them and regroup, or circled them");

        float scatterFaceError = tripMotion.ScatterSteps > 0 ? tripMotion.ScatterFaceError / tripMotion.ScatterSteps : 0f;
        float turnFaceError = tripMotion.TurnSteps > 0 ? tripMotion.TurnFaceError / tripMotion.TurnSteps : 0f;
        ctx.Begin("spearfishing.visuals-shoal-fish-swim-on-their-own").Subject(diver)
            .Expect("scatterSteps", "> 0").Expect("turnSteps", "> 0").Expect("stepsOverCap", 0)
            .Expect("meanFacingErrorScatterDegrees", "<= 30").Expect("meanFacingErrorTurnDegrees", "<= 30")
            .Observe("scatterSteps", tripMotion.ScatterSteps).Observe("scatterStepsOverCap", tripMotion.ScatterOverCap)
            .Observe("turnSteps", tripMotion.TurnSteps).Observe("turnStepsOverCap", tripMotion.TurnOverCap)
            .Observe("stepsOverCap", tripMotion.ScatterOverCap + tripMotion.TurnOverCap)
            .Observe("meanFacingErrorScatterDegrees", scatterFaceError.ToString("0.0")).Observe("meanFacingErrorTurnDegrees", turnFaceError.ToString("0.0"))
            .Evidence("Each fish's step is measured from its drawn position frame to frame, during scatters and during cruising wander " +
                      "turns; the cap is the leader's speed x1.3 + 0.3 cells/s, with a 10% margin.")
            .Check(tripMotion.ScatterSteps > 0 && tripMotion.TurnSteps > 0 && tripMotion.ScatterOverCap + tripMotion.TurnOverCap == 0 &&
                   scatterFaceError <= 30f && turnFaceError <= 30f,
                "a shoal fish swam faster than its cap or sideways to where it faced, or no scatter or wander turn was measured");

        ctx.Begin("spearfishing.visuals-diver-stalks-shoal").Subject(diver)
            .Expect("stalkingPaths", "> 0").Expect("stalkingPathsEndingNearer", ">= 1")
            .Observe("stalkingPaths", tripShoals.Stalks).Observe("stalkingPathsEndingNearer", tripShoals.StalksNearer)
            .Observe("catchRollsPerSpotHour", (spotTicks > 0 ? rolls * (float)DiveRules.TicksPerHour / spotTicks : 0f).ToString("0.00"))
            .Evidence("Nearer is the distance to the nearest shoal at the path's end against its start.")
            .Check(tripShoals.Stalks > 0 && tripShoals.StalksNearer >= 1, "the diver never stalked a shoal, or never ended a stalk nearer one");

        // Ticket 39: spearfishing.catch-rate-holds is the catch rate's one measurement, with the dive visuals on and its divers
        // stalking; this trip's rolls per spot hour are shown only.
        ctx.Begin("spearfishing.visuals-diver-hidden-under-water").Subject(diver)
            .Expect("tripEnded", true).Expect("dives", ">= 1").Expect("ticksSubmergedButShown", 0).Expect("ticksAtSurfaceButHidden", 0)
            .Observe("tripEnded", !trip.TimedOut).Observe("dives", dives).Observe("ticksSubmerged", submergedTicks)
            .Observe("ticksSubmergedButShown", submergedShown).Observe("ticksOnTripNotSubmerged", surfaceTicks)
            .Observe("ticksAtSurfaceButHidden", surfaceHidden).Observe("hiddenAfterTrip", DiveVisuals.Hides(diver))
            .Evidence("Hidden is the answer the pawn draw prefix uses to skip every draw phase of the pawn.")
            .Check(!trip.TimedOut && dives >= 1 && submergedTicks > 0 && submergedShown == 0 && surfaceTicks > 0 && surfaceHidden == 0 && !DiveVisuals.Hides(diver),
                "the diver was shown under the water or hidden at the surface");

        ctx.Begin("spearfishing.visuals-diver-face-down-at-surface").Subject(diver)
            .Expect("shareFaceDownAtSurface", ">= 0.70").Expect("ticksAtSurfaceNormal", "> 0").Expect("faceDownDrawsAtSurface", "> 0")
            .Expect("dives", ">= 1").Expect("divesNotFaceDownInLastSecond", 0).Expect("shouldersAndRingDraws", "> 0")
            .Observe("ticksAtSurface", faceDown.SpotTicks).Observe("shareFaceDownAtSurface", faceDown.Share)
            .Observe("ticksAtSurfaceNormal", faceDown.SpotNormal).Observe("faceDownDrawsAtSurface", faceDown.SpotDraws)
            .Observe("dives", faceDown.Dives).Observe("divesNotFaceDownInLastSecond", faceDown.DivesNotFaceDownBefore)
            .Observe("firstLateDive", faceDown.FirstLateDive ?? "none")
            .Observe("ticksSwimming", faceDown.SwimTicks).Observe("ticksSwimmingFaceDown", faceDown.SwimFaceDown)
            .Observe("ticksWading", faceDown.WadeTicks).Observe("divesFromWading", faceDown.DivesFromWading)
            .Observe("shouldersAndRingDraws", tripExtras.FaceDownShapes)
            .Evidence("A face-down draw is one the draw-parameters patch turned to the north view with headgear and no body. " +
                      "The diver was the only pawn in the water, so every such draw was theirs. The last second is the 60 ticks before each dive, " +
                      "counting only ticks Waves has the pawn swimming: a dive from wading depth keeps the normal look to the end.")
            .Check(!trip.TimedOut && faceDown.SpotShare >= 0.70f && faceDown.SpotNormal > 0 && faceDown.SpotDraws > 0 &&
                   faceDown.Dives >= 1 && faceDown.DivesNotFaceDownBefore == 0 && tripExtras.FaceDownShapes > 0,
                "the diver was not mostly face down at the surface with a look-up, or was not face down in the second before a dive");

        ctx.Begin("spearfishing.visuals-dive-shadow-falls-and-rises").Subject(diver)
            .Expect("dives", ">= 1").Expect("divesFallingThenRising", "= whole dives").Expect("scaleAtSurfaceTicks", 0)
            .Expect("diveShadowDraws", "> 0")
            .Observe("dives", dives).Observe("wholeDives", shadowWatch.WholeDives).Observe("divesFallingThenRising", shadowWatch.FallThenRise)
            .Observe("firstDive", shadowWatch.FirstDive ?? "none").Observe("scaleAtSurfaceTicks", shadowWatch.ScaleWhileUp)
            .Observe("diveShadowDraws", tripExtras.DiveShadows)
            .Evidence("Scale is the renderer's per-pawn answer the draw uses, sampled every tick of each dive; a whole dive is one watched from its first tick to its last.")
            .Check(!trip.TimedOut && shadowWatch.WholeDives >= 1 && shadowWatch.FallThenRise == shadowWatch.WholeDives &&
                   shadowWatch.ScaleWhileUp == 0 && tripExtras.DiveShadows > 0,
                "the dive shadow did not shrink and grow back over each dive, drew at the surface, or never drew");

        ctx.Begin("spearfishing.visuals-surface-animations-per-dive").Subject(diver)
            .Expect("goingUnder", "= dives").Expect("comingUp", "= dives").Expect("bubbleDraws", "> 0").Expect("ticksWithBubblesAtSurface", 0)
            .Observe("dives", dives).Observe("goingUnder", tripExtras.GoingUnder).Observe("comingUp", tripExtras.ComingUp)
            .Observe("bubbleDraws", tripExtras.Bubbles).Observe("ticksWithBubblesAtSurface", bubblesAtSurfaceTicks)
            .Evidence("The diver was the only pawn in the water. Each ripple starts from the dive toil's start and finish; " +
                      "bubbles and their pops draw only while the diver is under.")
            .Check(!trip.TimedOut && dives >= 1 && tripExtras.GoingUnder == dives && tripExtras.ComingUp == dives &&
                   tripExtras.Bubbles > 0 && bubblesAtSurfaceTicks == 0,
                "a dive did not play exactly one ripple going under and one coming up, or bubbles never drew or drew at the surface");

        ctx.Begin("spearfishing.visuals-shadows-only-while-diving").Subject(diver)
            .Expect("shadowsDrawnOnTrip", "> 0").Expect("maxActiveDivers", 1).Expect("activeDiversAfterTrip", 0)
            .Expect("framesWorkedAfterTrip", 0).Expect("shadowsDrawnAfterTrip", 0)
            .Observe("shadowsDrawnOnTrip", shadowsTrip).Observe("maxActiveDivers", maxActive).Observe("activeDiversAfterTrip", activeAfter)
            .Observe("framesWorkedAfterTrip", workedLater).Observe("shadowsDrawnAfterTrip", shadowsLater)
            .Check(shadowsTrip > 0 && maxActive == 1 && activeAfter == 0 && workedLater == 0 && shadowsLater == 0,
                "shadows were not drawn during the dive, or the renderer kept working after it");

        ctx.Begin("spearfishing.visuals-spear-effect-on-catch-only").Subject(diver)
            .Expect("spearEffects", "= catches").Expect("failedRolls", ">= 1")
            .Observe("catches", catches).Observe("spearEffects", effectsTrip).Observe("dives", dives).Observe("catchRolls", rolls).Observe("failedRolls", rolls - catches)
            .Check(catches >= 1 && effectsTrip == catches && rolls > catches,
                catches < 1 || rolls <= catches ? "the trip had no catch or no failed catch roll, so the comparison says nothing" : "the speared-shadow effect did not match the catches");

        // Readability 03, the user's pick "fish rides": a catch under the water puts the speared fish on the spear tip, drawn
        // with the dive shadow until the diver comes up; then it flashes at the surface for about 1.2 s of the cosmetic clock (one frame either way) and is
        // gone. Cosmetic only (ADR 0002): the frame hook and the catch notice leave the game's random stream alone.
        ctx.Begin("spearfishing.visuals-catch-fish-rides").Subject(diver)
            .Expect("catchesUnder", ">= 1").Expect("ridesStarted", "= catchesUnder - catchesWithNoFishToTake, and >= 1").Expect("ridingFishDrawsUnder", "> 0")
            .Expect("ridingFishDrawsAtSurface", 0).Expect("surfacingsWithFish", ">= 1").Expect("flashesStarted", "= surfacingsWithFish")
            .Expect("flashesEnded", ">= 1").Expect("flashSeconds", "1.1 to 1.35").Expect("randCallsInVisuals", 0)
            .Observe("catchesUnder", catchWatch.CatchesUnder).Observe("ridesStarted", catchWatch.RidesStarted)
            .Observe("catchesWithNoFishToTake", catchWatch.NoFishUnder)
            .Observe("ridingFishDrawsUnder", catchWatch.DrawsUnder).Observe("ridingFishDrawsAtSurface", catchWatch.DrawsAtSurface)
            .Observe("surfacingsWithFish", catchWatch.Surfacings).Observe("flashesStarted", catchWatch.FlashesStarted)
            .Observe("flashesEnded", catchWatch.FlashesEnded).Observe("flashSeconds", catchWatch.FlashRange)
            .Observe("fishFlashDraws", catchWatch.FlashDraws).Observe("randCallsInVisuals", RandWatch.Calls)
            .Observe("visualsCallsWatched", RandWatch.Watched)
            .Evidence("Sampled every tick of the first trip. A ride surfaces when the diver comes up carrying it; the flash time " +
                      "is read on the renderer's own clock, which runs on drawn frames. Rand calls are Rand.iterations' change " +
                      "across each frame hook and catch notice.")
            .Check(!trip.TimedOut && catchWatch.CatchesUnder >= 1 && catchWatch.RidesStarted >= 1 &&
                   catchWatch.RidesStarted == catchWatch.CatchesUnder - catchWatch.NoFishUnder &&
                   catchWatch.DrawsUnder > 0 && catchWatch.DrawsAtSurface == 0 && catchWatch.Surfacings >= 1 &&
                   catchWatch.FlashesStarted == catchWatch.Surfacings && catchWatch.FlashesEnded >= 1 &&
                   catchWatch.MinFlash >= 1.1f && catchWatch.MaxFlash <= 1.35f && RandWatch.Calls == 0 && RandWatch.Watched > 0,
                "a catch under the water did not ride with the shadow until the diver came up, its flash did not end on time, " +
                "or the catch look used the game's random stream");

        if (ctx.Selected("spearfishing.visuals-setting-off"))
        {
            // The setting off: divers stay in view and nothing is drawn.
            int offDives = 0, offSubmerged = 0, offHidden = 0, offCatches = 0, offStringer = 0;
            bool offWasSubmerged = false;
            int offWorked = DiveVisuals.FramesWorked, offShadows = DiveVisuals.ShadowsDrawn, offEffects = DiveVisuals.SpearEffects;
            int offFaceDownBefore = DiveVisuals.FaceDownDraws, offFaceDownTicks = 0, offSurfaceTicks = 0, offShadowScaleTicks = 0, offHeadingTicks = 0;
            var offExtrasBefore = Extras.Now();
            var offShoalsBefore = ShoalCounters.Now();
            int offShoalTicks = 0;
            SpearfishingMod.Settings.diveVisuals = false;
            try
            {
                diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
                ctx.Setup("Developer turned the dive visuals setting off and set the diver's Spearfishing priority back to 1");
                var offWindow = Wait.Until(() => offDives >= 3 && !(diver.jobs.curDriver is JobDriver_DiveTrip d && d.Submerged), TripTicks,
                    Kit.All(Kit.KeepRested(diver), () =>
                    {
                        if (diver.jobs.curDriver is not JobDriver_DiveTrip driver) { offWasSubmerged = false; offStringer = 0; return; }
                        if (driver.Submerged && !offWasSubmerged) offDives++;
                        offWasSubmerged = driver.Submerged;
                        if (driver.Submerged) offSubmerged++;
                        if (DiveVisuals.Hides(diver)) offHidden++;
                        if (driver.AtDiveSpot && !driver.Submerged) offSurfaceTicks++;
                        if (DiveVisuals.LookOf(diver) == DiveVisuals.Look.FaceDown) offFaceDownTicks++;
                        if (DiveVisuals.DiveShadowScaleOf(diver) > 0f) offShadowScaleTicks++;
                        if (!float.IsNaN(DiveVisuals.DiveShadowHeadingOf(diver)) || !float.IsNaN(DiveVisuals.DiveShadowBottomSizeOf(diver)) ||
                            !float.IsNaN(DiveVisuals.DiveShadowBlurOf(diver))) offHeadingTicks++;
                        if (driver.FishOnStringer > offStringer) offCatches += driver.FishOnStringer - offStringer;
                        offStringer = driver.FishOnStringer;
                        if (DiveVisuals.ShoalCount > 0) offShoalTicks++;
                    }));
                yield return offWindow;
                yield return Wait.Frames(3);
                int workedOff = DiveVisuals.FramesWorked - offWorked, shadowsOff = DiveVisuals.ShadowsDrawn - offShadows, effectsOff = DiveVisuals.SpearEffects - offEffects;
                int faceDownOff = DiveVisuals.FaceDownDraws - offFaceDownBefore;
                var offExtras = Extras.Now().Minus(offExtrasBefore);
                var offShoalEvents = ShoalCounters.Now().Minus(offShoalsBefore);
                ctx.Begin("spearfishing.visuals-setting-off").Subject(diver)
                    .Expect("dives", ">= 3").Expect("ticksHidden", 0).Expect("framesWorked", 0).Expect("shadowsDrawn", 0).Expect("spearEffects", 0)
                    .Expect("ticksFaceDown", 0).Expect("faceDownDraws", 0).Expect("extraDraws", 0).Expect("ticksWithShadowScale", 0)
                    .Expect("ticksWithHeadingOrDepth", 0).Observe("ticksWithHeadingOrDepth", offHeadingTicks)
                    .Observe("extraDraws", offExtras.ToString()).Observe("ticksWithShadowScale", offShadowScaleTicks)
                    .Observe("dives", offDives).Observe("ticksSubmerged", offSubmerged).Observe("ticksHidden", offHidden)
                    .Observe("framesWorked", workedOff).Observe("shadowsDrawn", shadowsOff).Observe("spearEffects", effectsOff).Observe("catches", offCatches)
                    .Observe("ticksAtSurface", offSurfaceTicks).Observe("ticksFaceDown", offFaceDownTicks).Observe("faceDownDraws", faceDownOff)
                    .Expect("ticksWithShoals", 0).Expect("shoalEvents", "none")
                    .Observe("ticksWithShoals", offShoalTicks).Observe("shoalEvents", offShoalEvents.ToString())
                    .Check(!offWindow.TimedOut && offDives >= 3 && offSubmerged > 0 && offHidden == 0 && workedOff == 0 && shadowsOff == 0 && effectsOff == 0 &&
                           offSurfaceTicks > 0 && offFaceDownTicks == 0 && faceDownOff == 0 && offExtras.Total == 0 && offShadowScaleTicks == 0 && offHeadingTicks == 0 &&
                           offShoalTicks == 0 && offShoalEvents.None,
                        "with the setting off the diver was hidden, drawn face down, stalked, or the renderer drew something");
            }
            finally
            {
                SpearfishingMod.Settings.diveVisuals = true;
            }
            ctx.Setup("Developer turned the dive visuals setting back on");
        }

        // Next to the shore: the fish shadows circle up to two cells out, so some of each orbit is over land. Those must be
        // left out, never drawn on the dirt.
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        if (diver.jobs.curDriver is JobDriver_DiveTrip) diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        var shoreSpot = new IntVec3(area.minX + Land, 0, area.minZ + Height / 2);
        // Starting on the dry land behind the shallow strip, the diver wades one cell and dives on reaching the first swim
        // cell: the edge dive. Wading in, the look is the game's own until the pawn goes under (ticket 33; the user dropped
        // the wading duck on 2026-11-16).
        var shoreStart = new IntVec3(area.minX + Land - 2, 0, shoreSpot.z);
        diver.Position = shoreStart;
        diver.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
        diver.jobs.StartJob(JobMaker.MakeJob(SpearfishingDefOf.Spearfishing_Spearfish, shoreSpot), Verse.AI.JobCondition.InterruptForced);
        ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority to 0, put them on the shore at {shoreStart} and sent them spearfishing at {shoreSpot}, the sea cell beside the shallow strip");
        var edgeLook = new FaceDownWatch();
        int shoreDrawn = 0, shoreOffWater = 0, shoreSkippedBefore = DiveVisuals.ShadowsOffWaterSkipped, shoreAtSpotTicks = 0;
        int shoreTurnsBefore = DiveVisuals.ShoalShoreTurns;
        string firstOffWater = null;
        DiveVisuals.ShadowDrawnHook = at =>
        {
            shoreDrawn++;
            var cell = at.ToIntVec3();
            // Shoal fish keep to water a pawn could swim and fish in, the same test the shoals use.
            if (cell.InBounds(map) && WavesBridge.IsSwimmableFishingWater(map, cell)) return;
            shoreOffWater++;
            firstOffWater ??= $"{cell} {(cell.InBounds(map) ? cell.GetTerrain(map).defName : "out of bounds")}"; // not translated
        };
        try
        {
            var shoreTick = Kit.All(Kit.KeepRested(diver), () =>
            {
                edgeLook.Watch(diver);
                if (diver.jobs.curDriver is JobDriver_DiveTrip d && d.AtDiveSpot) shoreAtSpotTicks++;
            });
            // The walk and the wade into the edge dive with frames drawn, as the face-down draws while not swimming are counted
            // per frame, and at game speed when recorded so the clip shows them.
            for (int i = 0; edgeDive && i < 10 && edgeLook.Dives == 0; i++)
                yield return GamePace.Watch(2, shoreTick);
            ctx.Begin("spearfishing.visuals-edge-dive-wades-in-normal-look").Subject(diver)
                .Expect("dives", "> 0").Expect("ticksWading", "> 0").Expect("ticksWadingFaceDown", 0).Expect("ticksOnLandFaceDown", 0)
                .Expect("faceDownDrawsWhileNotSwimming", 0)
                .Observe("start", shoreStart.ToString()).Observe("diveSpot", shoreSpot.ToString()).Observe("dives", edgeLook.Dives)
                .Observe("divesFromWading", edgeLook.DivesFromWading)
                .Observe("ticksOnLand", edgeLook.LandOutTicks).Observe("ticksOnLandFaceDown", edgeLook.LandFaceDown)
                .Observe("ticksWading", edgeLook.WadeTicks).Observe("ticksWadingFaceDown", edgeLook.WadeFaceDown)
                .Observe("faceDownDrawsWhileNotSwimming", edgeLook.NotSwimmingDrawsChanged)
                .Observe("ticksSwimming", edgeLook.SwimTicks).Observe("divesNotFaceDownBefore", edgeLook.DivesNotFaceDownBefore)
                .Evidence("The user dropped the wading duck on 2026-11-16: until Waves has the pawn swimming, the mod changes nothing in its draw. " +
                          "A face-down draw is the only draw the mod re-faces or turns, and the diver was the only pawn in the water.")
                .Check(edgeLook.Dives > 0 && edgeLook.WadeTicks > 0 && edgeLook.WadeFaceDown == 0 && edgeLook.LandFaceDown == 0 &&
                       edgeLook.NotSwimmingDrawsChanged == 0,
                    "the diver did not wade into a dive at the edge, or was drawn face down before swimming");
            var shoreWindow = Wait.Until(() => diver.jobs.curDriver is JobDriver_DiveTrip d && d.Submerged, TripTicks, shoreTick);
            if (edgeDive) yield return shoreWindow;
            // Shadows draw once per frame, and a fast wait renders few frames, so watch with frames drawn until an orbit crosses land.
            int ShoreTests() => DiveVisuals.ShadowsOffWaterSkipped - shoreSkippedBefore + DiveVisuals.ShoalShoreTurns - shoreTurnsBefore;
            for (int i = 0; edgeDive && i < 10 && !shoreWindow.TimedOut && ShoreTests() == 0; i++)
                yield return GamePace.Watch(2, shoreTick);
            int shoreSkipped = DiveVisuals.ShadowsOffWaterSkipped - shoreSkippedBefore, shoreTurns = DiveVisuals.ShoalShoreTurns - shoreTurnsBefore;
            ctx.Begin("spearfishing.visuals-shadows-stay-over-water").Subject(diver)
                .Expect("shadowsDrawn", "> 0").Expect("shadowsDrawnOffWater", 0).Expect("leftOutOrTurnedAtShore", "> 0")
                .Observe("diveSpot", shoreSpot.ToString()).Observe("diverPosition", diver.Position.ToString())
                .Observe("ticksAtDiveSpot", shoreAtSpotTicks).Observe("shadowsDrawn", shoreDrawn).Observe("shadowsDrawnOffWater", shoreOffWater)
                .Observe("firstOffWater", firstOffWater ?? "none").Observe("shadowsLeftOutOverLand", shoreSkipped)
                .Observe("shoalLeadersTurnedAtShore", shoreTurns).Observe("leftOutOrTurnedAtShore", shoreSkipped + shoreTurns)
                .Evidence("Each drawn fish's cell is tested by the test for swimmable fishing water; the shoals' look-ahead turns and " +
                          "left-out fish show the shoals did meet the shore.")
                .Check(!shoreWindow.TimedOut && shoreDrawn > 0 && shoreOffWater == 0 && shoreSkipped + shoreTurns > 0,
                    "a fish was drawn over a cell that is not swimmable water, or no shoal met the shore so the case says nothing");
        }
        finally
        {
            DiveVisuals.ShadowDrawnHook = null;
        }

        // A snorkeler in a glass mask and snorkel floats beside the diver, now in a glass mask, for the face-down look and a
        // recording of both at the surface.
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        if (diver.jobs.curDriver is JobDriver_DiveTrip) diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        Wear(ctx, diver, DiveGearDefOf.Spearfishing_GlassMask);
        var snorkeler = Kit.Worker(ctx, land.First(c => c.x == area.minX + 1 && c.z == area.maxZ - 2), WorkTypeDefOf.Cleaning);
        snorkeler.workSettings.SetPriority(WorkTypeDefOf.Cleaning, 0);
        snorkeler.equipment.DestroyAllEquipment();
        Wear(ctx, snorkeler, DiveGearDefOf.Spearfishing_GlassMask, DiveGearDefOf.Spearfishing_Snorkel);
        var snorkelSpot = sea.Where(c => c.x - area.minX == Land + 3).OrderByDescending(c => c.z).Skip(1).First();
        // The sea is fished down first, so the snorkeler's shoals show the thinner stock (ticket 23). The stock belongs to the
        // whole body of water (ADR 0013), so wherever the snorkeler drifts the shoals read the same fraction: held at
        // FishedDownTo every tick, below a third (one shoal) and above the quarter where the diver stops.
        var fishStock = MapComponent_FishStock.Of(map);
        int seaBody = fishStock.BodyAt(snorkelSpot);
        void HoldFishedDown() => fishStock.Stock.SetStockFraction(seaBody, FishedDownTo);
        HoldFishedDown();
        float snorkelStock = fishStock.StockFractionAt(snorkelSpot);
        ctx.Setup($"Developer fished the sea down to {snorkelStock:0.00} of its capacity ({fishStock.Stock.Stock(seaBody):0} of " +
                  $"{fishStock.Stock.Capacity(seaBody):0} fish) and holds it there while the snorkeler swims");
        // Held to the painted area, so the walk out crosses the wading strip (the wading checks below) instead of going round
        // its end over the map's own land and straight into deep water at the area's edge.
        if (!map.areaManager.TryMakeNewAllowed(out Area_Allowed snorkelArea)) throw new SetupException("no room for another allowed area");
        foreach (var c in land.Concat(sea)) snorkelArea[c] = true;
        snorkeler.playerSettings.AreaRestrictionInPawnCurrentMap = snorkelArea;
        ctx.Setup($"Developer limited {snorkeler.LabelShort} to the {land.Count + sea.Count} cells of the painted land and sea");
        var snorkelJob = JobMaker.MakeJob(SnorkelDefOf.Spearfishing_Snorkeling, snorkelSpot);
        snorkelJob.ignoreJoyTimeAssignment = true;
        void KeepWantingFun()
        {
            // The runner tops recreation up to full when it runs low, which would end the session; hold it in between.
            if (snorkeler.needs?.joy != null) snorkeler.needs.joy.CurLevel = 0.4f;
        }
        KeepWantingFun();
        snorkeler.jobs.StartJob(snorkelJob, Verse.AI.JobCondition.InterruptForced);
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
        ctx.Setup($"Developer started {snorkeler.LabelShort} snorkeling at {snorkelSpot} (recreation held at 0.4, any hour) and set the diver's Spearfishing priority back to 1");
        int snorkelFloatTicks = 0, snorkelFreediveTicks = 0, snorkelFreediveShown = 0;
        var snorkelLook = new FaceDownWatch();
        int snorkelDrawsBefore = DiveVisuals.FaceDownDraws;
        bool snorkelSeen = false, snorkelWasUnder = false;
        int snorkelCameUp = 0;
        int snorkelMaxShoals = 0, snorkelMaxFish = 0, snorkelShoalTicks = 0;
        float snorkelStockMost = 0f;
        IntVec3 snorkelStockMostAt = IntVec3.Invalid;
        float circledBefore = DiveVisuals.ShoalCircledDegrees;
        var maskWatch = new MaskWatch();
        void WatchSnorkeler()
        {
            snorkelLook.Watch(snorkeler);
            maskWatch.Watch(snorkeler);
            if (snorkeler.jobs.curDriver is not JobDriver_Snorkel s) return;
            snorkelSeen = true;
            DiveVisuals.ShoalStats(snorkeler, out int shoals, out int shoalFish, out _, out _);
            if (shoals > 0) snorkelShoalTicks++;
            snorkelMaxShoals = Mathf.Max(snorkelMaxShoals, shoals);
            snorkelMaxFish = Mathf.Max(snorkelMaxFish, shoalFish);
            // The shoals read the stock of the body of water under the pawn's drawn position, so that is the stock watched here.
            var under = snorkeler.DrawPos.ToIntVec3();
            if (under.InBounds(map) && fishStock.BodyAt(under) >= 0)
            {
                float here = fishStock.StockFractionAt(under);
                if (here > snorkelStockMost) { snorkelStockMost = here; snorkelStockMostAt = under; }
            }
            if (snorkelWasUnder && !s.Submerged) snorkelCameUp++;
            snorkelWasUnder = s.Submerged;
            var look = DiveVisuals.LookOf(snorkeler);
            if (s.Submerged) { snorkelFreediveTicks++; if (look != DiveVisuals.Look.Hidden) snorkelFreediveShown++; }
            else if (s.AtDiveSpot) snorkelFloatTicks++;
        }
        var tick = Kit.All(Kit.KeepRested(diver), Kit.KeepRested(snorkeler), KeepWantingFun, HoldFishedDown, WatchSnorkeler);
        // The snorkeler's wade in and swim out with frames drawn, for the mask check's draw list on the way out, and at game
        // speed when recorded (ticket 33); the same game time at any speed, so the session lasts as before.
        for (int i = 0; snorkel && i < 12 && !(snorkeler.jobs.curDriver is JobDriver_Snorkel { AtDiveSpot: true }); i++)
            yield return GamePace.Watch(2, tick);
        // For the recording: both floating at once if it comes soon, else the snorkeler alone. Never long, so the snorkeling
        // session (4,000 ticks with a snorkel) is not used up before the checks below.
        if (snorkel) yield return Wait.Until(() =>
                snorkeler.jobs.curDriver is JobDriver_Snorkel s && s.AtDiveSpot && !s.Submerged &&
                diver.jobs.curDriver is JobDriver_DiveTrip d && d.AtDiveSpot && !d.Submerged, 1500, tick);
        // 12 game seconds of both at the surface with frames drawn, for the face-down draws and the shoals circling (and a recording).
        if (snorkel) yield return GamePace.Watch(12, tick);
        // Then on with frames drawn until the snorkeler has gone under and come up once, and looked up while floating
        // (ticket 33), so the recording shows both.
        int snorkelUpBefore = snorkelCameUp;
        for (int i = 0; snorkel && i < 12 && (snorkelCameUp == snorkelUpBefore || snorkelLook.SpotNormal == 0); i++)
            yield return GamePace.Watch(2, tick);
        // Until the snorkeler has freedived and been seen looking up while floating (ticket 33).
        var snorkelWindow = Wait.Until(() => snorkelFreediveTicks > 0 && snorkelFloatTicks > DiveRules.FloatTicks &&
                                             snorkelLook.SpotNormal > 0 && snorkelLook.Dives >= 1 &&
                                             snorkeler.jobs.curDriver is JobDriver_Snorkel { Submerged: false }, TripTicks, tick);
        if (snorkel) yield return snorkelWindow;
        int snorkelDraws = DiveVisuals.FaceDownDraws - snorkelDrawsBefore;
        ctx.Begin("spearfishing.visuals-snorkeler-face-down").Subject(snorkeler)
            .Expect("shareFaceDownFloating", ">= 0.70").Expect("ticksFloatingNormal", "> 0").Expect("freedives", ">= 1")
            .Expect("freedivesNotFaceDownInLastSecond", 0).Expect("ticksFreedivingShown", 0).Expect("faceDownDraws", "> 0")
            .Observe("worn", string.Join(", ", snorkeler.apparel.WornApparel.Select(a => a.def.defName)))
            .Observe("ticksFloating", snorkelLook.SpotTicks).Observe("shareFaceDownFloating", snorkelLook.Share)
            .Observe("ticksFloatingNormal", snorkelLook.SpotNormal).Observe("freedives", snorkelLook.Dives)
            .Observe("freedivesNotFaceDownInLastSecond", snorkelLook.DivesNotFaceDownBefore).Observe("firstLateFreedive", snorkelLook.FirstLateDive ?? "none")
            .Observe("ticksSwimming", snorkelLook.SwimTicks).Observe("ticksSwimmingFaceDown", snorkelLook.SwimFaceDown)
            .Observe("ticksWading", snorkelLook.WadeTicks)
            .Observe("ticksFreediving", snorkelFreediveTicks).Observe("ticksFreedivingShown", snorkelFreediveShown)
            .Observe("faceDownDraws", snorkelDraws).Observe("windowTimedOut", snorkelWindow.TimedOut)
            .Evidence("The diver was in the water too, so face-down draws count both pawns; the per-pawn decision is the one the draw patch reads. " +
                      "Floating is the float toil, where the snorkeler breathes at the surface; the last second is the 60 ticks before each freedive.")
            .Check(snorkelSeen && !snorkelWindow.TimedOut && snorkelLook.SpotShare >= 0.70f && snorkelLook.SpotNormal > 0 &&
                   snorkelLook.Dives >= 1 && snorkelLook.DivesNotFaceDownBefore == 0 && snorkelFreediveTicks > 0 && snorkelFreediveShown == 0 && snorkelDraws > 0,
                "the snorkeler was not mostly face down while floating with a look-up, was not face down before a freedive, or was shown freediving");

        // Ticket 34: the session ends (recreation full) and the snorkeler swims home, mask and snorkel on, with frames drawn for
        // the mask check's draw list (game speed when recorded).
        bool homeWanted = true;
        void Sated()
        {
            if (homeWanted && snorkeler.needs?.joy != null) snorkeler.needs.joy.CurLevel = 1f;
        }
        var homeTick = Kit.All(Kit.KeepRested(diver), Kit.KeepRested(snorkeler), Sated, HoldFishedDown, WatchSnorkeler);
        ctx.Setup($"Developer let {snorkeler.LabelShort}'s recreation fill so the session ends and they swim home");
        for (int i = 0; snorkel && i < 20 && snorkeler.jobs.curDriver is JobDriver_Snorkel; i++)
            yield return GamePace.Watch(2, homeTick);
        homeWanted = false;
        ctx.Begin("spearfishing.visuals-mask-stays-on-in-water").Subject(snorkeler)
            .Expect("ticksSwimmingOut", "> 0").Expect("ticksFaceDown", "> 0").Expect("ticksSwimmingHome", "> 0").Expect("ticksSwimmingNormalLook", "> 0")
            .Expect("ticksWithoutMask", 0).Expect("ticksWithoutSnorkel", 0)
            .Observe("ticksWading", maskWatch.Wading).Observe("ticksSwimmingOut", maskWatch.Out).Observe("ticksFaceDown", maskWatch.FaceDown)
            .Observe("ticksSwimmingNormalLook", maskWatch.Normal).Observe("ticksSwimmingHome", maskWatch.Home)
            .Observe("ticksWithoutMask", maskWatch.NoMask).Observe("ticksWithoutSnorkel", maskWatch.NoSnorkel)
            .Observe("ticksWithOtherHeadgear", maskWatch.OtherHeadgear).Observe("firstMiss", maskWatch.FirstMiss ?? "none")
            .Evidence("Each tick in the water and not under it, the pawn's render tree's draw list from the frames since the last tick: the glass mask " +
                      "and the snorkel must be in it. Swimming is Waves' answer; out is before the spot, home is after the turn for shore.")
            .Check(maskWatch.Out > 0 && maskWatch.FaceDown > 0 && maskWatch.Home > 0 && maskWatch.Normal > 0 && maskWatch.NoMask == 0 && maskWatch.NoSnorkel == 0,
                "the snorkeler's mask or snorkel was not drawn at some point in the water, or a phase was never seen");

        ctx.Begin("spearfishing.visuals-wading-pawn-not-face-down")
            .Expect("ticksWading", "> 0").Expect("ticksWadingFaceDown", 0)
            .Observe("ticksWading", faceDown.WadeTicks + snorkelLook.WadeTicks).Observe("ticksWadingFaceDown", faceDown.WadeFaceDown + snorkelLook.WadeFaceDown)
            .Observe("diverTicksWading", faceDown.WadeTicks).Observe("snorkelerTicksWading", snorkelLook.WadeTicks)
            .Expect("diverFaceDownDrawsWhileNotSwimming", 0).Observe("diverFaceDownDrawsWhileNotSwimming", faceDown.NotSwimmingDrawsChanged)
            .Evidence("A strip of WaterShallow lies between the shore and the deep water; wading is any tick in the water where Waves does not have " +
                      "the pawn swimming, including the last ticks before a dive from wading depth (the user dropped the wading duck on 2026-11-16). " +
                      "A face-down draw is the only draw the mod re-faces or turns; the draws are counted only on the diver's first trip, when it was alone in the water.")
            .Check(faceDown.WadeTicks + snorkelLook.WadeTicks > 0 && faceDown.WadeFaceDown + snorkelLook.WadeFaceDown == 0 &&
                   faceDown.NotSwimmingDrawsChanged == 0,
                "no pawn waded, or a wading pawn was drawn face down");

        // Ticket 33 fix-ups (the user saw a pawn face down out of the water, then sliding sideways as it entered the water):
        // on land during a sea trip, the walk out and the walk home, the look is the game's own. pawn.Swimming is logged on
        // land and in the shallow strip.
        int landFaceDown = faceDown.LandFaceDown + snorkelLook.LandFaceDown;
        ctx.Begin("spearfishing.visuals-not-face-down-on-land")
            .Expect("ticksOnLandWalkingOut", "> 0").Expect("ticksOnLandFaceDown", 0)
            .Observe("ticksOnLandWalkingOut", faceDown.LandOutTicks + snorkelLook.LandOutTicks)
            .Observe("ticksOnLandHeadingHome", faceDown.LandHomeTicks + snorkelLook.LandHomeTicks)
            .Observe("ticksOnLandFaceDown", landFaceDown)
            .Observe("ticksOnLandPawnSwimming", faceDown.LandSwimming + snorkelLook.LandSwimming)
            .Observe("ticksInShallowWater", faceDown.ShallowTicks + snorkelLook.ShallowTicks)
            .Observe("ticksInShallowWaterPawnSwimming", faceDown.ShallowSwimming + snorkelLook.ShallowSwimming)
            .Evidence("Land is any cell that is not water terrain, sampled every tick of the diver's first trip (out and home) and the snorkeler's " +
                      "walk out. Waves makes pawn.Swimming true only on its swim cells, so it should read false on land and in the shallow strip. " +
                      "The look on land is decided by the same per-pawn answer the draw patch reads, and only a face-down draw is re-faced or turned.")
            .Check(faceDown.LandOutTicks + snorkelLook.LandOutTicks > 0 && landFaceDown == 0,
                "no pawn walked on land during a sea trip, or one was drawn face down on land");

        // Ticket 33's second fix-up: face down, the draw is turned to the way the pawn travels instead of sliding sideways.
        int headingSamples = faceDown.HeadingSamples + snorkelLook.HeadingSamples;
        float headingMean = headingSamples > 0 ? (faceDown.HeadingErrorSum + snorkelLook.HeadingErrorSum) / headingSamples : float.NaN;
        ctx.Begin("spearfishing.visuals-face-down-turns-with-travel")
            .Expect("faceDownMovingSamples", "> 0").Expect("meanDegreesOffTravel", "< 45")
            .Observe("faceDownMovingSamples", headingSamples)
            .Observe("meanDegreesOffTravel", headingMean.ToString("0.0", CultureInfo.InvariantCulture))
            .Observe("samplesMoreThan90DegreesOff", faceDown.HeadingBackwards + snorkelLook.HeadingBackwards)
            .Evidence("Sampled on ticks the pawn was swimming face down, moving, and drawn since the last tick: the angle the draw patch turns the " +
                      "north view to, against the direction of the cell the pather steps into next. The angle is eased, so it lags a turn briefly.")
            .Check(headingSamples > 0 && headingMean < 45f,
                "no face-down pawn was seen moving, or the face-down draw did not face the way it travelled");

        // Ticket 33's third review: wading in, the pawn is drawn facing the way it walks.
        var watches = new[] { faceDown, edgeLook, snorkelLook };
        int wadeMoving = watches.Sum(w => w.WadeMovingTicks), wadeWrong = watches.Sum(w => w.WadeFacingWrong);
        string firstWrongWade = watches.Select(w => w.FirstWrongWadeFacing).FirstOrDefault(f => f != null) ?? "none"; // not translated
        ctx.Begin("spearfishing.visuals-wading-pawn-faces-travel")
            .Expect("ticksWadingMoving", "> 0").Expect("ticksFacingAwayFromStep", 0)
            .Observe("ticksWadingMoving", wadeMoving).Observe("ticksFacingAwayFromStep", wadeWrong).Observe("first", firstWrongWade)
            .Evidence("Sampled on ticks a sea-trip pawn was in water, not swimming, and stepping to a next cell: the game's facing against " +
                      "the step, either part of a diagonal step counting. The diver's wade in, the edge dive's and the snorkeler's.")
            .Check(wadeMoving > 0 && wadeWrong == 0, "no pawn was seen wading, or one was drawn facing away from its step");

        // And after each dive the face-down heading starts from the way the pawn sets off.
        int setOffs = watches.Sum(w => w.SetOffs);
        float setOffWorst = watches.Max(w => w.SetOffWorst);
        string worstSetOff = watches.OrderByDescending(w => w.SetOffWorst).Select(w => w.WorstSetOff).FirstOrDefault(f => f != null) ?? "none"; // not translated
        ctx.Begin("spearfishing.visuals-face-down-starts-toward-travel")
            .Expect("setOffsAfterDives", "> 0").Expect("worstDegreesOffStep", "< 45")
            .Observe("setOffsAfterDives", setOffs).Observe("worstDegreesOffStep", setOffWorst.ToString("0.0", CultureInfo.InvariantCulture))
            .Observe("worst", worstSetOff)
            .Evidence("After each dive, the first tick the pawn was swimming face down and stepping to a next cell: the heading the draw " +
                      "is turned to against that step. Before the fix it held the old heading and eased round over about 0.7 s.")
            .Check(setOffs > 0 && setOffWorst < 45f, "no pawn set off face down after a dive, or one started facing well away from its step");

        ctx.Begin("spearfishing.visuals-shoal-fewer-when-fished-out").Subject(snorkeler)
            .Expect("mostShoals", $"< {maxShoals} (the diver's at full stock)").Expect("mostFishAtOnce", $"< {maxShoalTotal} (the diver's at full stock)")
            .Observe("stockAtSnorkelingSpot", snorkelStock.ToString("0.00")).Observe("mostShoals", snorkelMaxShoals)
            .Observe("mostFishAtOnce", snorkelMaxFish).Observe("ticksWithShoals", snorkelShoalTicks)
            .Observe("diverMostShoalsAtFullStock", maxShoals).Observe("diverMostFishAtOnceAtFullStock", maxShoalTotal)
            .Expect("mostStockUnderSnorkeler", "< 0.33").Observe("mostStockUnderSnorkeler", snorkelStockMost.ToString("0.00"))
            .Observe("mostStockUnderSnorkelerAt", snorkelStockMostAt.ToString())
            .Evidence("Below a third of the stock a new shoal spawns alone, against three at full stock. The stock belongs to the whole " +
                      "body of water and is held fished down while the snorkeler swims; the stock under them is watched to show it.")
            .Check(snorkelShoalTicks > 0 && maxShoals >= 2 && snorkelStockMost < 0.33f && snorkelMaxShoals < maxShoals && snorkelMaxFish < maxShoalTotal,
                "the stock under the snorkeler was not fished down, or they had as many shoals or fish as the diver at full stock");

        float circled = DiveVisuals.ShoalCircledDegrees - circledBefore;
        ctx.Begin("spearfishing.visuals-shoal-circles-snorkeler").Subject(snorkeler)
            .Expect("degreesCircled", "> 0").Observe("degreesCircled", circled.ToString("0")).Observe("ticksFloating", snorkelFloatTicks)
            .Evidence("Only shoals round someone who is not spearfishing circle; the scatter case shows the diver's never did.")
            .Check(snorkelFloatTicks > 0 && circled > 0f, "no shoal circled the snorkeler");
        if (snorkeler.jobs.curDriver is JobDriver_Snorkel) snorkeler.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        snorkeler.DeSpawn();
        snorkelArea.Delete();
        fishStock.Stock.SetStockFraction(seaBody, 1f);
        ctx.Setup($"Developer removed {snorkeler.LabelShort} and their allowed area from the map and refilled the sea's fish stock");

        if (ctx.Selected("spearfishing.visuals-spear-at-swimmers-side"))
            foreach (var wait in SpearAtSide(ctx, diver, area)) yield return wait;
        if (!ctx.Selected("spearfishing.visuals-not-saved")) yield break;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
        ctx.Setup("Developer set the diver's Spearfishing priority back to 1");

        // Save in the middle of a dive, for the reload checks.
        var midDive = Wait.Until(() => diver.jobs.curDriver is JobDriver_DiveTrip d && d.Submerged, TripTicks, Kit.KeepRested(diver));
        yield return midDive;
        if (midDive.TimedOut)
        {
            ctx.Begin("spearfishing.visuals-not-saved").SetupFailed("the diver did not start another dive to save in the middle of");
            yield break;
        }
        ctx.Setup($"Developer saved and reloaded while {diver.LabelShort} was under the water");
        ctx.Remember("diver", diver.ThingID);
        yield return Wait.Reload();
    }

    // Ticket 35: a swimmer holds the spear at their right side, parallel to the way they swim with the tip forward, in both
    // postures, and never over the head. One trip from the shore: the wade in, the swim out and a stay at the spot until the
    // diver has been seen at the surface face down and face up and has switched between them. Each side-spear draw
    // (DiveVisuals.SwimSpearDrawnHook) is measured against the heading and against the head as the game draws it for that
    // look: face down the north view turned by the heading, face up the pawn's own facing, both sunk 0.5 cells. At the end of
    // each frame (FrameHook) the side spear must have been drawn while the diver swims at the surface in view, and never
    // while they walk or wade. Recorded, it runs at game speed for the approval clip.
    private IEnumerable<Wait> SpearAtSide(BatchContext ctx, Pawn diver, CellRect area)
    {
        const string Case = "spearfishing.visuals-spear-at-swimmers-side"; // not translated
        const float Clearance = 0.25f, SwimHeadSink = 0.5f, MaxDegreesOff = 5f;
        const int StaySurfaceTicks = 600;
        var map = ctx.Map;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        if (diver.jobs.curDriver is JobDriver_SeaTrip) diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        int z = area.minZ + Height / 2;
        var start = new IntVec3(area.minX + 1, 0, z);
        var spot = new IntVec3(area.minX + Land + 7, 0, z);
        diver.Position = start;
        diver.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
        diver.jobs.StartJob(JobMaker.MakeJob(SpearfishingDefOf.Spearfishing_Spearfish, spot), Verse.AI.JobCondition.InterruptForced);
        ctx.Setup($"Developer put {diver.LabelShort} (pole spear equipped) on the shore at {start} and sent them spearfishing at {spot}");

        int faceDown = 0, faceUp = 0, switches = 0, wrongSide = 0, overHead = 0, tipBack = 0, offHeading = 0;
        float worstDegrees = 0f, nearestHead = float.MaxValue, leastSide = float.MaxValue, switchTurn = 0f, switchShift = 0f;
        string firstBad = null;
        int spearFrame = -1;
        bool hasLast = false;
        var lastLook = DiveVisuals.Look.Normal;
        Vector3 lastMid = Vector3.zero;
        float lastAngle = 0f;
        static Vector3 Flat(Vector3 v) => new(v.x, 0f, v.z);
        DiveVisuals.SwimSpearDrawnHook = (pawn, butt, tip) =>
        {
            if (pawn != diver) return;
            bool lastFrameDrawn = spearFrame == Time.frameCount - 1;
            spearFrame = Time.frameCount;
            var look = DiveVisuals.LookOf(diver);
            float heading = DiveVisuals.FaceDownHeadingOf(diver);
            Quaternion turn = Quaternion.AngleAxis(heading, Vector3.up);
            Vector3 forward = turn * Vector3.forward, right = turn * Vector3.right, centre = Flat(diver.DrawPos);
            var renderer = diver.Drawer.renderer;
            Vector3 headOffset = look == DiveVisuals.Look.FaceDown
                ? turn * (renderer.BaseHeadOffsetAt(Rot4.North) - new Vector3(0f, 0f, SwimHeadSink))
                : renderer.BaseHeadOffsetAt(diver.Rotation) - new Vector3(0f, 0f, SwimHeadSink);
            Vector3 head = Flat(centre + headOffset), a = Flat(butt), b = Flat(tip), axis = b - a, mid = (a + b) / 2f;
            float angle = Mathf.Atan2(axis.x, axis.z) * Mathf.Rad2Deg;
            float degreesOff = Mathf.Abs(Mathf.DeltaAngle(angle, heading));
            float side = Vector3.Dot(mid - centre, right);
            float t = Mathf.Clamp01(Vector3.Dot(head - a, axis) / axis.sqrMagnitude);
            float headDistance = (head - (a + axis * t)).magnitude;
            if (look == DiveVisuals.Look.FaceDown) faceDown++;
            else faceUp++;
            worstDegrees = Mathf.Max(worstDegrees, degreesOff);
            nearestHead = Mathf.Min(nearestHead, headDistance);
            leastSide = Mathf.Min(leastSide, side);
            bool bad = false;
            if (degreesOff > MaxDegreesOff) { offHeading++; bad = true; }
            if (side <= 0f) { wrongSide++; bad = true; }
            if (headDistance < Clearance) { overHead++; bad = true; }
            if (Vector3.Dot(axis, forward) <= 0f) { tipBack++; bad = true; }
            if (bad)
                firstBad ??= string.Format(CultureInfo.InvariantCulture, "tick {0} {1} heading {2:0} spear {3:0} side {4:0.00} head {5:0.00}",
                    Find.TickManager.TicksGame, look, heading, angle, side, headDistance); // not translated
            // Only between draws on consecutive frames, so a dive in between does not count as a switch.
            if (hasLast && lastFrameDrawn && look != lastLook)
            {
                switches++;
                switchTurn = Mathf.Max(switchTurn, Mathf.Abs(Mathf.DeltaAngle(angle, lastAngle)));
                switchShift = Mathf.Max(switchShift, (mid - lastMid).magnitude);
            }
            hasLast = true;
            lastLook = look;
            lastMid = mid;
            lastAngle = angle;
        };
        int swimFrames = 0, swimFramesWithSpear = 0, dryFrames = 0, dryFramesWithSpear = 0, surfaceAtSpot = 0, dives = 0;
        bool wasUnder = false;
        DiveVisuals.FrameHook = m =>
        {
            if (m != map || Find.CurrentMap != map || !diver.Spawned || diver.jobs.curDriver is not JobDriver_DiveTrip d || d.Submerged) return;
            if (!Find.CameraDriver.CurrentViewRect.Contains(diver.Position)) return;
            bool drawn = spearFrame == Time.frameCount;
            if (WavesBridge.IsSwimming(diver)) { swimFrames++; if (drawn) swimFramesWithSpear++; }
            else { dryFrames++; if (drawn) dryFramesWithSpear++; }
        };
        bool recording = RunRecording.Enabled;
        int restarts = 0;
        void Tick()
        {
            if (diver.jobs.curDriver is not JobDriver_DiveTrip d)
            {
                // A trip that turns home before the stay is long enough is started again, so the case watches a stay at the spot.
                if (!Finished() && !diver.Downed && diver.jobs.curJob?.def != SpearfishingDefOf.Spearfishing_Spearfish && restarts < 5)
                {
                    diver.jobs.StartJob(JobMaker.MakeJob(SpearfishingDefOf.Spearfishing_Spearfish, spot), Verse.AI.JobCondition.InterruptForced);
                    restarts++;
                }
                return;
            }
            if (d.Submerged && !wasUnder) dives++;
            wasUnder = d.Submerged;
            if (d.AtDiveSpot && !d.Submerged) surfaceAtSpot++;
        }
        var tick = Kit.All(Kit.KeepRested(diver), Tick);
        bool Finished() => faceDown > 0 && faceUp > 0 && switches >= 2 && surfaceAtSpot >= StaySurfaceTicks;
        try
        {
            if (recording)
            {
                // Recorded: game speed, for the approval clip.
                for (int i = 0; i < 90 && !Finished(); i++)
                {
                    var pace = Wait.Seconds(1, simulate: true);
                    pace.EveryTick = tick;
                    yield return pace;
                }
            }
            else
            {
                // Four ticks a frame, so the whole swim out and stay is drawn.
                for (int f = 0; f < 2000 && !Finished(); f++)
                {
                    yield return Wait.Ticks(4, tick);
                    yield return Wait.Frames(1);
                }
            }
        }
        finally
        {
            DiveVisuals.SwimSpearDrawnHook = null;
            DiveVisuals.FrameHook = null;
        }

        static string F(float v) => v == float.MaxValue ? "none" : v.ToString("0.00", CultureInfo.InvariantCulture); // not translated
        ctx.Begin(Case).Subject(diver)
            .Expect("drawsFaceDown", "> 0").Expect("drawsFaceUp", "> 0").Expect("postureSwitches", "> 0")
            .Expect("drawsOnLeftSide", 0).Expect("drawsOverHead", $"0 (shaft nearer the head than {Clearance:0.00})").Expect("drawsTipBackward", 0)
            .Expect("drawsOffHeading", $"0 (more than {MaxDegreesOff:0} degrees)")
            .Expect("framesSwimmingWithoutSideSpear", 0).Expect("framesWadingOrAshoreWithSideSpear", 0)
            .Observe("drawsFaceDown", faceDown).Observe("drawsFaceUp", faceUp).Observe("postureSwitches", switches)
            .Observe("drawsOnLeftSide", wrongSide).Observe("drawsOverHead", overHead).Observe("drawsTipBackward", tipBack).Observe("drawsOffHeading", offHeading)
            .Observe("worstDegreesOffHeading", worstDegrees.ToString("0.0", CultureInfo.InvariantCulture))
            .Observe("nearestShaftToHead", F(nearestHead)).Observe("leastDistanceRightOfCentre", F(leastSide))
            .Observe("mostTurnAtSwitch", switchTurn.ToString("0.0", CultureInfo.InvariantCulture)).Observe("mostShiftAtSwitch", F(switchShift))
            .Observe("framesSwimming", swimFrames).Observe("framesSwimmingWithSideSpear", swimFramesWithSpear)
            .Observe("framesSwimmingWithoutSideSpear", swimFrames - swimFramesWithSpear)
            .Observe("framesWadingOrAshore", dryFrames).Observe("framesWadingOrAshoreWithSideSpear", dryFramesWithSpear)
            .Observe("ticksAtSpotAtSurface", surfaceAtSpot).Observe("dives", dives).Observe("tripRestarts", restarts).Observe("first", firstBad ?? "none").Observe("recorded", recording)
            .Evidence("Every side-spear draw of the diver's trip, measured flat: the shaft's angle against the eased heading, the shaft's middle " +
                      "right of the body's centre, the tip ahead of the butt, and the head point's distance to the shaft. Frames are the diver on the " +
                      "trip, at the surface and in the camera's view; swimming is Waves' answer. A switch is a draw whose look differs from the last.")
            .Check(faceDown > 0 && faceUp > 0 && switches > 0 && wrongSide == 0 && overHead == 0 && tipBack == 0 && offHeading == 0 &&
                   swimFrames > 0 && swimFramesWithSpear == swimFrames && dryFramesWithSpear == 0,
                "the side spear was not seen in both postures, was on the left, over the head, backward or off the heading, " +
                "was missing while swimming, or was drawn while wading or ashore"); // not translated
    }

    private static void Wear(BatchContext ctx, Pawn pawn, params ThingDef[] defs)
    {
        foreach (var def in defs)
            pawn.apparel.Wear((Apparel)ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null), dropReplacedApparel: false);
        ctx.Setup($"Developer put {string.Join(", ", defs.Select(d => d.defName))} on {pawn.LabelShort}");
    }

    // Each tick, how the pawn's sea-trip state lines up with the renderer's decision, and the face-down draws made since the
    // last tick. The runner calls this before the game tick, so the frames drawn since the last call showed the state read now.
    // Ticket 33: at the spot (resting or floating at the surface) the pawn is mostly face down with a look-up now and then;
    // swimming and wading are told apart as Waves draws them; the looks of the last second of swimming are kept for each
    // dive's start.
    private sealed class FaceDownWatch
    {
        public const int DiveLeadTicks = 60;
        public int SpotTicks, SpotFaceDown, SpotDraws, SwimTicks, SwimFaceDown, WadeTicks, WadeFaceDown, Dives, DivesNotFaceDownBefore, DivesFromWading;
        public int LandOutTicks, LandHomeTicks, LandFaceDown, LandSwimming, ShallowTicks, ShallowSwimming, NotSwimmingDrawsChanged;
        public int HeadingSamples, HeadingBackwards;
        public float HeadingErrorSum;
        public string FirstLateDive;
        // Ticket 33's third review: wading and moving, the facing the game draws against the step taken; and after each dive, the
        // heading on the first tick the pawn is face down and moving against that step.
        public int WadeMovingTicks, WadeFacingWrong, SetOffs;
        public float SetOffWorst;
        public string FirstWrongWadeFacing, WorstSetOff;
        private bool awaitSetOff;
        private readonly bool[] recent = new bool[DiveLeadTicks];
        private int lastDraws = -1, recentCount, recentNext;
        private bool wasUnder;

        public int SpotNormal => SpotTicks - SpotFaceDown;
        public float SpotShare => SpotTicks > 0 ? (float)SpotFaceDown / SpotTicks : 0f;
        public string Share => SpotShare.ToString("0.00", CultureInfo.InvariantCulture); // not translated

        public void Watch(Pawn pawn)
        {
            int draws = DiveVisuals.FaceDownDraws, delta = lastDraws < 0 ? 0 : draws - lastDraws;
            lastDraws = draws;
            if (pawn.jobs.curDriver is not JobDriver_SeaTrip driver)
            {
                Forget();
                awaitSetOff = false;
                return;
            }
            bool moving = pawn.pather.Moving && pawn.pather.curPath is { NodesLeftCount: >= 1 } && pawn.pather.nextCell != pawn.Position;
            IntVec3 next = moving ? pawn.pather.nextCell - pawn.Position : IntVec3.Zero;
            if (driver.Submerged)
            {
                awaitSetOff = true;
                if (!wasUnder)
                {
                    Dives++;
                    if (recentCount == 0) DivesFromWading++;
                    int notFaceDown = 0;
                    for (int i = 0; i < recentCount; i++) if (!recent[i]) notFaceDown++;
                    if (notFaceDown > 0)
                    {
                        DivesNotFaceDownBefore++;
                        FirstLateDive ??= $"dive {Dives} at {pawn.Position}: {notFaceDown} of the last {recentCount} ticks not face down"; // not translated
                    }
                }
                Forget();
                wasUnder = true;
                return;
            }
            wasUnder = false;
            bool faceDown = DiveVisuals.LookOf(pawn) == DiveVisuals.Look.FaceDown;
            bool inWater = pawn.Spawned && pawn.Position.GetTerrain(pawn.Map).IsWater;
            // What the game's swimming question says in the shallow strip by the shore, for the record.
            if (inWater && pawn.Position.GetTerrain(pawn.Map) == TerrainDefOf.WaterShallow) { ShallowTicks++; if (pawn.Swimming) ShallowSwimming++; }
            // Until Waves has the pawn swimming, the visuals change nothing (the user's second review): no face-down look,
            // and no face-down draw, which is the only draw the mod turns or re-faces. Only swimming time counts toward a
            // dive's last second, so a dive from wading depth is not held to the face-down lead.
            if (!WavesBridge.IsSwimming(pawn))
            {
                if (delta > 0) NotSwimmingDrawsChanged += delta;
                if (inWater) { WadeTicks++; if (faceDown) WadeFaceDown++; }
                // The game faces a walking pawn along the step's x first, then z (FaceAdjacentCell); either part is the way it goes.
                if (inWater && moving)
                {
                    WadeMovingTicks++;
                    Rot4 r = pawn.Rotation;
                    bool along = (next.x > 0 && r == Rot4.East) || (next.x < 0 && r == Rot4.West) ||
                                 (next.z > 0 && r == Rot4.North) || (next.z < 0 && r == Rot4.South);
                    if (!along)
                    {
                        WadeFacingWrong++;
                        FirstWrongWadeFacing ??= $"at {pawn.Position} stepping {next} drawn facing {r.ToStringHuman()}"; // not translated
                    }
                }
                else if (pawn.Spawned)
                {
                    // On land during the sea trip, out or home, and what the game's swimming question says there.
                    if (driver.HeadingHome) LandHomeTicks++; else LandOutTicks++;
                    if (faceDown) LandFaceDown++;
                    if (pawn.Swimming) LandSwimming++;
                }
                Forget();
                return;
            }
            recent[recentNext] = faceDown;
            recentNext = (recentNext + 1) % DiveLeadTicks;
            recentCount = Mathf.Min(recentCount + 1, DiveLeadTicks);
            if (driver.AtDiveSpot)
            {
                SpotTicks++;
                SpotDraws += delta;
                if (faceDown) SpotFaceDown++;
            }
            else { SwimTicks++; if (faceDown) SwimFaceDown++; }
            // Back up after a dive, the first tick face down and moving must already head the way the pawn goes, not spin
            // round from the old heading (the third review).
            if (awaitSetOff && faceDown && moving)
            {
                awaitSetOff = false;
                float setOff = Mathf.Abs(Mathf.DeltaAngle(DiveVisuals.FaceDownHeadingOf(pawn), Mathf.Atan2(next.x, next.z) * Mathf.Rad2Deg));
                SetOffs++;
                if (setOff >= SetOffWorst)
                {
                    SetOffWorst = setOff;
                    WorstSetOff = $"at {pawn.Position} stepping {next}: {setOff.ToString("0", CultureInfo.InvariantCulture)} degrees"; // not translated
                }
            }
            // Face down and moving, the drawn look must face the way the pawn travels, not slide sideways: the angle the draw
            // is turned to against the step the pather is taking (eased, so it lags a turn for a moment).
            if (faceDown && delta > 0 && pawn.pather.Moving && pawn.pather.nextCell != pawn.Position)
            {
                IntVec3 step = pawn.pather.nextCell - pawn.Position;
                float travel = Mathf.Atan2(step.x, step.z) * Mathf.Rad2Deg;
                float error = Mathf.Abs(Mathf.DeltaAngle(DiveVisuals.FaceDownHeadingOf(pawn), travel));
                HeadingSamples++;
                HeadingErrorSum += error;
                if (error > 90f) HeadingBackwards++;
            }
        }

        public float HeadingMeanError => HeadingSamples > 0 ? HeadingErrorSum / HeadingSamples : float.NaN;

        private void Forget()
        {
            recentCount = 0;
            recentNext = 0;
            wasUnder = false;
        }
    }

    // Ticket 34: each tick a sea-trip pawn is in the water and not under it, whether the glass mask and snorkel are in the
    // draw list the pawn's render tree built for the frames since the last tick (the nodes it actually draws).
    private sealed class MaskWatch
    {
        private static readonly HarmonyLib.AccessTools.FieldRef<PawnRenderTree, List<PawnGraphicDrawRequest>> DrawRequests =
            HarmonyLib.AccessTools.FieldRefAccess<PawnRenderTree, List<PawnGraphicDrawRequest>>("drawRequests"); // not translated
        public int Wading, Out, FaceDown, Normal, Home, NoMask, NoSnorkel, OtherHeadgear;
        public string FirstMiss;

        public void Watch(Pawn pawn)
        {
            if (pawn.jobs.curDriver is not JobDriver_SeaTrip driver || driver.Submerged || !pawn.Spawned || !pawn.Position.GetTerrain(pawn.Map).IsWater) return;
            var requests = pawn.Drawer.renderer.renderTree == null ? null : DrawRequests(pawn.Drawer.renderer.renderTree);
            bool mask = false, snorkel = false, other = false;
            if (requests != null)
                foreach (var r in requests)
                {
                    var def = r.node?.apparel?.def;
                    if (def == null) continue;
                    if (def == DiveGearDefOf.Spearfishing_GlassMask) mask = true;
                    else if (def == DiveGearDefOf.Spearfishing_Snorkel) snorkel = true;
                    else if (r.node.Worker is PawnRenderNodeWorker_Apparel_Head) other = true;
                }
            bool swimming = pawn.Swimming;
            if (!swimming) Wading++;
            else if (driver.HeadingHome) Home++;
            else if (!driver.AtDiveSpot) Out++;
            if (swimming)
            {
                if (DiveVisuals.LookOf(pawn) == DiveVisuals.Look.FaceDown) FaceDown++;
                else Normal++;
            }
            if (!mask) NoMask++;
            if (!snorkel) NoSnorkel++;
            if (other) OtherHeadgear++;
            if ((!mask || !snorkel) && FirstMiss == null)
                FirstMiss = $"at {pawn.Position}, swimming {swimming}, look {DiveVisuals.LookOf(pawn)}, mask {mask}, snorkel {snorkel}"; // not translated
        }
    }

    // Harmony prefix for the no-fish catch: skips the shoals' spear, so it reports no fish taken.
    private static bool NoFishSpeared() => false;

    // Readability 03: the catch look, sampled every tick. Frames draw between ticks, so a riding-fish draw counts as at the
    // surface only when the diver was up at the ticks either side of it.
    private sealed class CatchWatch
    {
        // NoFishUnder: catches under the water that found no shoal fish to take, with none already riding, so started no ride.
        public int CatchesUnder, RidesStarted, NoFishUnder, DrawsUnder, DrawsAtSurface, Surfacings, FlashesStarted, FlashesEnded, FlashDraws;
        public float MinFlash = float.MaxValue, MaxFlash;
        private int lastEffects = DiveVisuals.SpearEffects, lastRides = DiveVisuals.RidingFishDrawn, lastFlashes = DiveVisuals.FishFlashesDrawn;
        private int lastNoFish = DiveVisuals.CatchesWithoutShoalFish;
        private bool wasSubmerged, wasRiding, wasFlashing;
        private float flashFrom;

        public string FlashRange => FlashesEnded == 0 ? "none" : $"{MinFlash:0.00} to {MaxFlash:0.00}"; // not translated

        public void Watch(Pawn pawn)
        {
            bool onTrip = pawn.jobs?.curDriver is JobDriver_DiveTrip;
            bool submerged = pawn.jobs?.curDriver is JobDriver_DiveTrip { Submerged: true };
            bool riding = DiveVisuals.RidingFish(pawn), flashing = DiveVisuals.FishFlashing(pawn);
            int effects = DiveVisuals.SpearEffects, rides = DiveVisuals.RidingFishDrawn, flashes = DiveVisuals.FishFlashesDrawn;
            int noFish = DiveVisuals.CatchesWithoutShoalFish;
            if (effects > lastEffects && submerged)
            {
                CatchesUnder += effects - lastEffects;
                if (riding) RidesStarted += effects - lastEffects;
                else NoFishUnder += System.Math.Min(effects - lastEffects, noFish - lastNoFish);
            }
            lastNoFish = noFish;
            if (rides > lastRides)
            {
                if (submerged || wasSubmerged) DrawsUnder += rides - lastRides;
                else DrawsAtSurface += rides - lastRides;
            }
            FlashDraws += flashes - lastFlashes;
            if (wasSubmerged && !submerged && wasRiding)
            {
                Surfacings++;
                if (flashing && !riding) FlashesStarted++;
            }
            // A surfacing restarts a flash still showing: the renderer's clock runs on drawn frames, which fast waits barely
            // draw, so a flash can last until the next dive's.
            if (flashing && (!wasFlashing || (wasSubmerged && !submerged))) flashFrom = DiveVisuals.Clock;
            // A flash cut short because the trip ended (the renderer drops the diver) says nothing about its time.
            if (!flashing && wasFlashing && onTrip)
            {
                FlashesEnded++;
                float seconds = DiveVisuals.Clock - flashFrom;
                MinFlash = Mathf.Min(MinFlash, seconds);
                MaxFlash = Mathf.Max(MaxFlash, seconds);
            }
            lastEffects = effects;
            lastRides = rides;
            lastFlashes = flashes;
            wasSubmerged = submerged;
            wasRiding = riding;
            wasFlashing = flashing;
        }
    }

    // Readability 03, ADR 0002: Rand calls made inside the renderer's frame hook and catch notice, by Rand.iterations' change
    // across each call. Patched only while a trip is watched.
    private static class RandWatch
    {
        private static readonly System.Reflection.FieldInfo Iterations = HarmonyLib.AccessTools.Field(typeof(Rand), "iterations"); // not translated
        private static HarmonyLib.Harmony harmony;
        private static uint before;
        public static int Calls, Watched;

        public static void Start()
        {
            Calls = Watched = 0;
            if (Iterations == null) return;
            harmony = new HarmonyLib.Harmony(Harness.Settings.HarmonyId + ".visuals-rand"); // not translated
            var prefix = new HarmonyLib.HarmonyMethod(typeof(RandWatch), nameof(Prefix));
            var postfix = new HarmonyLib.HarmonyMethod(typeof(RandWatch), nameof(Postfix));
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(DiveVisuals), "MapUpdate"), prefix, postfix); // not translated
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(DiveVisuals), "Notify_Speared"), prefix, postfix); // not translated
        }

        public static void Stop()
        {
            harmony?.UnpatchAll(harmony.Id);
            harmony = null;
        }

        private static void Prefix() => before = (uint)Iterations.GetValue(null);

        private static void Postfix()
        {
            Watched++;
            Calls += (int)((uint)Iterations.GetValue(null) - before);
        }
    }

    // Ticket 20's draw and animation counters, read together, with readability 03's riding-fish and flash draws.
    private readonly struct Extras
    {
        public readonly int FaceDownShapes, DiveShadows, GoingUnder, ComingUp, Bubbles, CatchLook;

        private Extras(int faceDownShapes, int diveShadows, int goingUnder, int comingUp, int bubbles, int catchLook)
        {
            FaceDownShapes = faceDownShapes;
            DiveShadows = diveShadows;
            GoingUnder = goingUnder;
            ComingUp = comingUp;
            Bubbles = bubbles;
            CatchLook = catchLook;
        }

        public static Extras Now() =>
            new(DiveVisuals.FaceDownShapesDrawn, DiveVisuals.DiveShadowsDrawn, DiveVisuals.GoingUnderEffects, DiveVisuals.ComingUpEffects,
                DiveVisuals.BubblesDrawn, DiveVisuals.RidingFishDrawn + DiveVisuals.FishFlashesDrawn);

        public Extras Minus(Extras before) =>
            new(FaceDownShapes - before.FaceDownShapes, DiveShadows - before.DiveShadows, GoingUnder - before.GoingUnder, ComingUp - before.ComingUp,
                Bubbles - before.Bubbles, CatchLook - before.CatchLook);

        public int Total => FaceDownShapes + DiveShadows + GoingUnder + ComingUp + Bubbles + CatchLook;

        public override string ToString() =>
            $"shouldersAndRing {FaceDownShapes}, diveShadows {DiveShadows}, goingUnder {GoingUnder}, comingUp {ComingUp}, bubbles {Bubbles}, catchLook {CatchLook}"; // not translated
    }

    // Ticket 23's shoal and stalking counters, read together.
    private readonly struct ShoalCounters
    {
        public readonly int Scatters, Regroups, MovedAway, ShoreTurns, Stalks, StalksNearer;
        public readonly float Circled;

        private ShoalCounters(int scatters, int regroups, int movedAway, int shoreTurns, int stalks, int stalksNearer, float circled)
        {
            Scatters = scatters;
            Regroups = regroups;
            MovedAway = movedAway;
            ShoreTurns = shoreTurns;
            Stalks = stalks;
            StalksNearer = stalksNearer;
            Circled = circled;
        }

        public static ShoalCounters Now() =>
            new(DiveVisuals.ShoalScatters, DiveVisuals.ShoalRegroups, DiveVisuals.ShoalScattersMovedAway, DiveVisuals.ShoalShoreTurns,
                DiveVisuals.StalkPathsStarted, DiveVisuals.StalkPathsEndedNearer, DiveVisuals.ShoalCircledDegrees);

        public ShoalCounters Minus(ShoalCounters before) =>
            new(Scatters - before.Scatters, Regroups - before.Regroups, MovedAway - before.MovedAway, ShoreTurns - before.ShoreTurns,
                Stalks - before.Stalks, StalksNearer - before.StalksNearer, Circled - before.Circled);

        public bool None => Scatters == 0 && Regroups == 0 && MovedAway == 0 && ShoreTurns == 0 && Stalks == 0 && StalksNearer == 0 && Circled == 0f;

        public override string ToString() =>
            $"scatters {Scatters}, regroups {Regroups}, movedAway {MovedAway}, shoreTurns {ShoreTurns}, stalks {Stalks}, stalksNearer {StalksNearer}, circled {Circled:0}"; // not translated
    }

    // Ticket 32's per-fish motion counters, read together.
    private readonly struct FishMotion
    {
        public readonly int ScatterSteps, ScatterOverCap, TurnSteps, TurnOverCap;
        public readonly float ScatterFaceError, TurnFaceError;

        private FishMotion(int scatterSteps, int scatterOverCap, float scatterFaceError, int turnSteps, int turnOverCap, float turnFaceError)
        {
            ScatterSteps = scatterSteps;
            ScatterOverCap = scatterOverCap;
            ScatterFaceError = scatterFaceError;
            TurnSteps = turnSteps;
            TurnOverCap = turnOverCap;
            TurnFaceError = turnFaceError;
        }

        public static FishMotion Now() =>
            new(DiveVisuals.ShoalScatterSteps, DiveVisuals.ShoalScatterOverCap, DiveVisuals.ShoalScatterFaceError,
                DiveVisuals.ShoalTurnSteps, DiveVisuals.ShoalTurnOverCap, DiveVisuals.ShoalTurnFaceError);

        public FishMotion Minus(FishMotion before) =>
            new(ScatterSteps - before.ScatterSteps, ScatterOverCap - before.ScatterOverCap, ScatterFaceError - before.ScatterFaceError,
                TurnSteps - before.TurnSteps, TurnOverCap - before.TurnOverCap, TurnFaceError - before.TurnFaceError);
    }

    // Each tick, the dive shadow's scale. A whole dive (watched from its first tick to its last) falls and then rises when
    // it starts near full size, reaches clearly smaller, and ends near full size again.
    private sealed class ShadowWatch
    {
        public int WholeDives, FallThenRise, ScaleWhileUp;
        public string FirstDive;
        private bool under, whole;
        private float first, min, last;

        public void Watch(Pawn pawn)
        {
            var driver = pawn.jobs.curDriver as JobDriver_SeaTrip;
            bool submerged = driver != null && driver.Submerged;
            float scale = DiveVisuals.DiveShadowScaleOf(pawn);
            if (!submerged)
            {
                if (scale > 0f) ScaleWhileUp++;
                // A full stringer cuts a dive short (ticket 21), so it surfaces before the shadow has grown back: not a whole dive.
                bool cutShort = driver is JobDriver_DiveTrip trip && trip.FishOnStringer >= SpearfishingUtility.StringerCapacity(pawn);
                if (under && whole && !cutShort) Finish();
                under = false;
                return;
            }
            if (!under)
            {
                under = true;
                whole = driver.SubmergedFraction < 0.05f;
                first = min = scale;
            }
            min = Mathf.Min(min, scale);
            last = scale;
        }

        private void Finish()
        {
            WholeDives++;
            // Ticket 22: the bottom follows the water, 0.55 over the deepest to 0.85 over the shallowest.
            bool ok = first > 0.9f && min < 0.88f && last > 0.85f;
            if (ok) FallThenRise++;
            FirstDive ??= string.Format(CultureInfo.InvariantCulture, "first {0:0.00}, smallest {1:0.00}, last {2:0.00}", first, min, last); // not translated
        }
    }

    private IEnumerable<Wait> Reloaded(BatchContext ctx)
    {
        var map = ctx.Map;
        var diver = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.ThingID == ctx.Recall("diver"));
        bool submerged = diver?.jobs.curDriver is JobDriver_DiveTrip d && d.Submerged;
        bool hidden = diver != null && DiveVisuals.Hides(diver);
        int shadowsBefore = DiveVisuals.ShadowsDrawn;
        yield return Wait.Frames(3);
        int active = DiveVisuals.ActiveDivers, shadows = DiveVisuals.ShadowsDrawn - shadowsBefore;

        // The save the runner just loaded, which it archives into the run's evidence folder after loading: the newest one
        // there. None of the renderer's types or state may be in it.
        var evidence = new DirectoryInfo(Path.Combine(GenFilePaths.SaveDataFolderPath, new ModHarness().EvidenceFolder));
        string save = evidence.Exists
            ? evidence.GetFiles("*.rws", SearchOption.AllDirectories).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName
            : null;
        string text = save == null ? null : File.ReadAllText(save);
        bool mentionsVisuals = text != null && (text.Contains("DiveVisuals") || text.Contains("Spearfishing.Visuals") || text.Contains("diveToil"));
        ctx.Begin("spearfishing.visuals-not-saved").Subject(diver)
            .Expect("saveMentionsVisuals", false).Expect("submergedAfterLoad", true).Expect("hiddenAfterLoad", true).Expect("activeDivers", 1)
            .Observe("save", save == null ? "not found" : Path.GetFileName(save)).Observe("saveMentionsVisuals", mentionsVisuals)
            .Observe("submergedAfterLoad", submerged).Observe("hiddenAfterLoad", hidden).Observe("activeDivers", active)
            .Observe("shadowsDrawnAfterLoad", shadows)
            .Evidence("The renderer is a static list rebuilt from the trip's toils when the job loads; it has no ExposeData, Things or components.")
            .Check(diver != null && text != null && !mentionsVisuals && submerged && hidden && active == 1,
                "the visuals reached the save or did not come back for a diver loaded mid-dive");
        if (diver != null) diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
    }
}

// The runner keeps the game paused and steps ticks itself, so Waves' and Living Waters' water, which animate only while the
// game runs, would stand still. This reports normal speed for the map's own frame update, where those layers are drawn; the
// tick manager's update has already run paused by then, so the game still never ticks by itself (as ticket 31's promo does).
public static class RealTimeDraw
{
    private static readonly HarmonyLib.AccessTools.FieldRef<TickManager, TimeSpeed> Speed =
        HarmonyLib.AccessTools.FieldRefAccess<TickManager, TimeSpeed>("curTimeSpeed"); // not translated

    public static void Prefix(out TimeSpeed __state)
    {
        var manager = Find.TickManager;
        __state = Speed(manager);
        if (__state == TimeSpeed.Paused) Speed(manager) = TimeSpeed.Normal;
    }

    public static void Postfix(TimeSpeed __state) => Speed(Find.TickManager) = __state;
}
