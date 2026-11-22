using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 30. A swimmer at the surface plays a stroke now and then (at most about once a second), a diver
// plays a splash going under and another coming up, once each per dive, and a bubble sound with each bubble cluster the dive
// visuals draw (the first as the going-under ripple ends, then one every 1.4 s), never at the surface. With the dive visuals
// setting off nothing plays. How it sounds is the user's to judge; these cases read DiveSounds' counters, which count the
// decision to play just before PlayOneShot. Vanilla can still drop a sound (too many playing, camera too far) without a trace.
//
// Mechanical setup as in VisualsBatch: a strip of WaterOceanDeep beside land, zoned whole, the camera framed on it by the
// harness, the quickstart colonists removed and one rested diver. The watched trip runs at game pace, because strokes and
// bubbles are timed on frames, which draw only then. Every window stays at 1x unrecorded too (ticket 36): the checks count
// sounds against seconds on the real-time sound clock, and the setting-off windows must give those timers real seconds to fire.
//
// Ticket 45's event and work sounds, after the dive: a shark's strike plays one thrash on the tick it bites or is driven off
// (the chance forced to 100% for this part, as the shark batch does); a diver ordered to cull a barren cell plays a crack
// as the work starts and every EventSounds.CullInterval ticks after (six over the 420-tick cull), and none on the way out; a
// hauler releasing a fry pail plays one splash on the tick the pail empties; and an artificial reef plays one settle as it
// is placed, one for each stage it grows and one as it becomes reef, none within a stage. These count the decision to play,
// like the swim sounds, and play with the dive visuals setting on or off (none of them reads it).
public class SoundsBatch : Batch
{
    private const int Land = 4, Width = 16, Height = 10;
    private const int TripTicks = 30000;
    private const int MaxPaceWindows = 60;
    private const float StrokeMinSeconds = 1f, BubbleDelay = 0.8f, BubblePeriod = 1.4f;
    private const int CullLimit = 6000, ReleaseLimit = 9000, CullWorkTicks = JobDriver_CullUrchins.WorkTicks;
    private const string SharkCase = "spearfishing.sounds-shark-at-strike";
    private const string CullCase = "spearfishing.sounds-cull-while-working";
    private const string FryCase = "spearfishing.sounds-fry-release";
    private const string ReefCase = "spearfishing.sounds-artificial-reef";

    public override string Id => "spearfishing-sounds";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.sounds-defs-resolve", Levels.Mechanical),
        new PlannedCase("spearfishing.sounds-stroke-while-swimming", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.sounds-dive-and-surface", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.sounds-bubbles-with-animation", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.sounds-setting-off", Levels.PlayerWorkflow),
        new PlannedCase(SharkCase, Levels.PlayerWorkflow),
        new PlannedCase(CullCase, Levels.PlayerWorkflow),
        new PlannedCase(FryCase, Levels.PlayerWorkflow),
        new PlannedCase(ReefCase, Levels.Mechanical),
    };

    // The four counters at one moment.
    private readonly struct Counts
    {
        public readonly int Strokes, Dives, Surfaces, Bubbles;

        private Counts(int strokes, int dives, int surfaces, int bubbles)
        {
            Strokes = strokes;
            Dives = dives;
            Surfaces = surfaces;
            Bubbles = bubbles;
        }

        public static Counts Now() => new(DiveSounds.StrokesPlayed, DiveSounds.DivesPlayed, DiveSounds.SurfacesPlayed, DiveSounds.BubblesPlayed);
        public Counts Minus(Counts b) => new(Strokes - b.Strokes, Dives - b.Dives, Surfaces - b.Surfaces, Bubbles - b.Bubbles);
        public int Total => Strokes + Dives + Surfaces + Bubbles;
        public override string ToString() => $"strokes {Strokes}, dives {Dives}, surfaces {Surfaces}, bubbles {Bubbles}"; // not translated
    }

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; dive visuals setting {DiveVisuals.On}");

        var defs = new[]
        {
            DiveSoundDefOf.Spearfishing_SwimStroke, DiveSoundDefOf.Spearfishing_DiveDown, DiveSoundDefOf.Spearfishing_Surface, DiveSoundDefOf.Spearfishing_Bubbles,
            EventSoundDefOf.Spearfishing_SharkThrash, EventSoundDefOf.Spearfishing_CullUrchins, EventSoundDefOf.Spearfishing_FryRelease, EventSoundDefOf.Spearfishing_ReefSettle,
        };
        var grains = defs.Select(d => d?.subSounds?.Sum(s => s.grains.Sum(g => g.GetResolvedGrains().Count())) ?? 0).ToArray();
        var grainText = string.Join(", ", defs.Select((d, i) => $"{d?.defName ?? "missing"} {grains[i]}"));
        ctx.Begin("spearfishing.sounds-defs-resolve")
            .Expect("clipsPerSound", $"> 0 for all {defs.Length}").Observe("clipsPerSound", grainText)
            .Evidence("A clip path that is not in Core resolves to no clips (and a load error), so a sound would play nothing.")
            .Check(grains.All(g => g > 0), "a Spearfishing sound resolved to no Core clips");

        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        var land = area.Cells.Where(c => c.x - area.minX < Land).ToList();
        var sea = area.Cells.Where(c => c.x - area.minX >= Land).ToList();
        foreach (var c in sea) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        ctx.Setup($"Developer painted {sea.Count} cells of WaterOceanDeep in {area} beside {land.Count} land cells");
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(sea);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        ctx.Setup($"Developer painted a spearfishing zone over the sea strip: {zone?.Cells.Count ?? 0} cells");

        var diver = Kit.Worker(ctx, land.First(c => c.x == area.minX + 2 && c.z == area.minZ + 2), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        diver.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear));
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        // Melee 0, so a full stringer rarely cuts a dive short.
        diver.skills.GetSkill(SkillDefOf.Melee).Level = 0;
        ctx.Setup($"Developer equipped {diver.LabelShort} with a pole spear, set Melee to 0 and held their Spearfishing priority at 0");

        if (!Kit.Require(ctx, "spearfishing.sounds-stroke-while-swimming",
                (zone != null && zone.Cells.Count == sea.Count, "the spearfishing zone covers the sea strip"),
                (WavesBridge.SwimmingOn, "Waves swimming is on"),
                (DiveVisuals.On, "the dive visuals setting is on")))
        {
            Kit.SkipRemaining(ctx, this, "the sounds setup failed", CoverageReasons.Blocked);
            yield break;
        }

        // Watched every tick: dives and surfacings seen, sound-clock time spent swimming at the surface and under, and any
        // stroke played under the water or bubble played at the surface. Frames draw between ticks, so a sound counts as
        // under (or at the surface) only when the ticks either side agree.
        int dives = 0, surfacings = 0, strokesUnder = 0, bubblesAtSurface = 0, lastStrokes = DiveSounds.StrokesPlayed, lastBubbles = DiveSounds.BubblesPlayed;
        int surfaceDivesAtFirstSurfacing = -1;
        bool wasSubmerged = false;
        float lastClock = DiveSounds.Clock, surfaceSeconds = 0f, underSeconds = 0f;
        var bubblesPerDive = new List<int>();
        var underSecondsPerDive = new List<float>();
        int bubblesAtDiveStart = 0;
        void Watch()
        {
            float clock = DiveSounds.Clock, delta = clock - lastClock;
            lastClock = clock;
            bool submerged = diver.jobs.curDriver is JobDriver_SeaTrip { Submerged: true };
            bool atSea = diver.jobs.curDriver is JobDriver_SeaTrip && diver.Position.GetTerrain(map).IsWater;
            if (DiveSounds.StrokesPlayed > lastStrokes && submerged && wasSubmerged) strokesUnder++;
            if (DiveSounds.BubblesPlayed > lastBubbles && !submerged && !wasSubmerged) bubblesAtSurface++;
            lastStrokes = DiveSounds.StrokesPlayed;
            lastBubbles = DiveSounds.BubblesPlayed;
            if (submerged && !wasSubmerged)
            {
                dives++;
                bubblesAtDiveStart = DiveSounds.BubblesPlayed;
                underSecondsPerDive.Add(0f);
            }
            if (!submerged && wasSubmerged)
            {
                surfacings++;
                bubblesPerDive.Add(DiveSounds.BubblesPlayed - bubblesAtDiveStart);
                if (surfaceDivesAtFirstSurfacing < 0) surfaceDivesAtFirstSurfacing = dives;
            }
            if (submerged)
            {
                underSeconds += delta;
                underSecondsPerDive[underSecondsPerDive.Count - 1] += delta;
            }
            else if (atSea) surfaceSeconds += delta;
            wasSubmerged = submerged;
        }

        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
        ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority to 1");
        var before = Counts.Now();
        // At game pace from the start of the trip until a whole dive has been seen and the diver has been back up a while.
        int windows = 0;
        float surfacedAt = -1f;
        // A --case run that leaves out all three game-pace cases skips their watch; the runner reports them as not selected.
        bool paceWanted = new[] { "stroke-while-swimming", "dive-and-surface", "bubbles-with-animation" }.Any(c => ctx.Selected("spearfishing.sounds-" + c));
        for (; paceWanted && windows < MaxPaceWindows; windows++)
        {
            var pace = Wait.Seconds(2, simulate: true);
            pace.EveryTick = Kit.All(Kit.KeepRested(diver), Watch);
            yield return pace;
            if (surfacings > 0 && surfacedAt < 0f) surfacedAt = DiveSounds.Clock;
            if (surfacedAt >= 0f && DiveSounds.Clock - surfacedAt >= 4f && !wasSubmerged) break;
        }
        var on = Counts.Now().Minus(before);
        // Dive sounds come from the dive toil, so they also play between frames; strokes and bubbles only on frames.
        bool wholeDive = dives > 0 && surfacings > 0;

        ctx.Begin("spearfishing.sounds-stroke-while-swimming").Subject(diver)
            .Expect("strokes", $"> 0 and <= surfaceSeconds / {StrokeMinSeconds} + 1").Expect("strokesUnderWater", 0)
            .Observe("strokes", on.Strokes).Observe("surfaceSeconds", surfaceSeconds.ToString("0.0")).Observe("strokesUnderWater", strokesUnder)
            .Observe("paceWindows", windows)
            .Evidence("Strokes play while swimming out and while floating between dives, on the sound clock, rate-limited per swimmer.")
            .Check(on.Strokes > 0 && on.Strokes <= surfaceSeconds / StrokeMinSeconds + 1 && strokesUnder == 0,
                on.Strokes == 0 ? "no stroke played while the diver swam at the surface" : "strokes played too often or under the water");

        ctx.Begin("spearfishing.sounds-dive-and-surface").Subject(diver)
            .Expect("diveSounds", "== dives seen (>= 1)").Expect("surfaceSounds", "== surfacings seen (>= 1)")
            .Observe("diveSounds", on.Dives).Observe("dives", dives).Observe("surfaceSounds", on.Surfaces).Observe("surfacings", surfacings)
            .Check(wholeDive && on.Dives == dives && on.Surfaces == surfacings,
                wholeDive ? "the dive or surface splash did not play once per dive" : "no whole dive was seen at game pace");

        // Per finished dive: one bubble sound per cluster drawn, floor((under - 0.8) / 1.4) + 1, give or take one for the
        // frame the diver went under on and the frame they came up on.
        var perDive = new List<string>();
        bool bubblesMatch = bubblesPerDive.Count > 0;
        for (int i = 0; i < bubblesPerDive.Count; i++)
        {
            float under = underSecondsPerDive[i];
            int expected = under < BubbleDelay ? 0 : Mathf.FloorToInt((under - BubbleDelay) / BubblePeriod) + 1;
            perDive.Add($"{under:0.0}s under: {bubblesPerDive[i]} played, {expected} expected"); // not translated
            if (Mathf.Abs(bubblesPerDive[i] - expected) > 1 || bubblesPerDive[i] == 0) bubblesMatch = false;
        }
        ctx.Begin("spearfishing.sounds-bubbles-with-animation").Subject(diver)
            .Expect("perDive", "bubble sounds == clusters drawn (first after 0.8 s, then every 1.4 s), +-1").Expect("bubblesAtSurface", 0)
            .Observe("perDive", perDive.Count == 0 ? "no finished dive" : string.Join("; ", perDive))
            .Observe("bubbles", on.Bubbles).Observe("underSeconds", underSeconds.ToString("0.0")).Observe("bubblesAtSurface", bubblesAtSurface)
            .Evidence("The timing is DiveVisuals' bubble timing, on the same frame clock; a bubble burst is the start of each cluster.")
            .Check(bubblesMatch && bubblesAtSurface == 0,
                bubblesAtSurface > 0 ? "a bubble sound played at the surface" : "bubble sounds did not match the bubble clusters");

        void EndTrip()
        {
            diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
            if (diver.jobs.curDriver is JobDriver_SeaTrip) diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
            ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority to 0 and ended the trip");
        }
        if (ctx.Selected("spearfishing.sounds-setting-off"))
            foreach (var w in SettingOff(ctx, diver)) yield return w;
        EndTrip();

        foreach (var w in Shark(ctx, diver)) yield return w;
        if (diver.Spawned)
        {
            diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
            if (diver.jobs.curDriver is JobDriver_SeaTrip) diver.jobs.EndCurrentJob(JobCondition.InterruptForced);
            diver.DeSpawn();
            Find.WorldPawns.PassToWorld(diver);
            ctx.Setup($"Developer passed {diver.LabelShort} to world pawns");
        }

        bool managementBefore = SpearfishingMod.Settings.fishStockManagement;
        ManagementGate.Set(true);
        ctx.Setup("Developer turned fish stock management on for the cull, the fry and the artificial reef");
        try
        {
            IntVec3 At(int x, int z) => new(area.minX + x, 0, area.minZ + z);
            foreach (var w in Cull(ctx, At(Land + 1, 5), At(1, 5))) yield return w;
            foreach (var w in Fry(ctx, At(Land + 1, 8), At(1, 8), At(2, 8))) yield return w;
            Reef(ctx, At(Land + 4, 2));
        }
        finally
        {
            ManagementGate.Set(managementBefore);
        }
    }

    private IEnumerable<Wait> SettingOff(BatchContext ctx, Pawn diver)
    {
        // The setting off: a whole dive, fast between frames for the toil hooks and at game pace under the water and at
        // the surface for the frame-timed sounds. Nothing may play.
        int offDives = 0, offSurfacings = 0;
        bool offWasSubmerged = diver.jobs.curDriver is JobDriver_SeaTrip { Submerged: true };
        void WatchOff()
        {
            bool submerged = diver.jobs.curDriver is JobDriver_SeaTrip { Submerged: true };
            if (submerged && !offWasSubmerged) offDives++;
            if (!submerged && offWasSubmerged) offSurfacings++;
            offWasSubmerged = submerged;
        }
        var offBefore = Counts.Now();
        bool offTimedOut = false;
        SpearfishingMod.Settings.diveVisuals = false;
        try
        {
            ctx.Setup("Developer turned the dive visuals setting off");
            var down = Wait.Until(() => offDives > 0, TripTicks, Kit.All(Kit.KeepRested(diver), WatchOff));
            yield return down;
            var under = Wait.Seconds(5, simulate: true);
            under.EveryTick = Kit.All(Kit.KeepRested(diver), WatchOff);
            yield return under;
            var up = Wait.Until(() => offSurfacings > 0, TripTicks, Kit.All(Kit.KeepRested(diver), WatchOff));
            yield return up;
            var surface = Wait.Seconds(5, simulate: true);
            surface.EveryTick = Kit.All(Kit.KeepRested(diver), WatchOff);
            yield return surface;
            offTimedOut = down.TimedOut || up.TimedOut;
        }
        finally
        {
            SpearfishingMod.Settings.diveVisuals = true;
        }
        ctx.Setup("Developer turned the dive visuals setting back on");
        var off = Counts.Now().Minus(offBefore);
        ctx.Begin("spearfishing.sounds-setting-off").Subject(diver)
            .Expect("dives", ">= 1").Expect("surfacings", ">= 1").Expect("soundsPlayed", "none")
            .Observe("dives", offDives).Observe("surfacings", offSurfacings).Observe("soundsPlayed", off.ToString())
            .Check(!offTimedOut && offDives > 0 && offSurfacings > 0 && off.Total == 0,
                off.Total > 0 ? "a swim or dive sound played with the dive visuals off" : "no whole dive was seen with the setting off");
    }

    // A strike plays one thrash on its own tick: the watch counts any tick where the strikes and the thrashes moved apart.
    private IEnumerable<Wait> Shark(BatchContext ctx, Pawn diver)
    {
        if (!ctx.Selected(SharkCase)) yield break;
        int Strikes() => SharkEncounter.Bites + SharkEncounter.DrivenOff;
        int strikes0 = Strikes(), sounds0 = EventSounds.SharkPlayed, lastStrikes = strikes0, lastSounds = sounds0, apart = 0;
        void Watch()
        {
            int strikes = Strikes(), sounds = EventSounds.SharkPlayed;
            if (strikes - lastStrikes != sounds - lastSounds) apart++;
            lastStrikes = strikes;
            lastSounds = sounds;
        }
        UntilWait strike;
        SharkBatch.Active = true;
        SharkEncounter.ForcedChance = 1f;
        try
        {
            diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
            ctx.Setup($"Developer forced the shark chance to 100% and set {diver.LabelShort}'s Spearfishing priority to 1");
            strike = Wait.Until(() => Strikes() > strikes0, TripTicks, Kit.All(Kit.KeepRested(diver), Watch));
            yield return strike;
            // The strike's own tick, then a few more for anything late.
            var after = Wait.Ticks(60, Kit.All(Kit.KeepRested(diver), Watch));
            yield return after;
        }
        finally
        {
            SharkEncounter.ForcedChance = 0f;
            SharkBatch.Active = false;
        }
        ctx.Setup("Developer put the shark chance back to 0");
        int strikes = Strikes() - strikes0, sounds = EventSounds.SharkPlayed - sounds0;
        ctx.Begin(SharkCase).Subject(diver)
            .Expect("strikes", 1).Expect("thrashes", 1).Expect("ticksStrikeAndThrashApart", 0)
            .Observe("strikes", strikes).Observe("thrashes", sounds).Observe("ticksStrikeAndThrashApart", apart)
            .Observe("timedOut", strike.TimedOut)
            .Check(!strike.TimedOut && strikes == 1 && sounds == 1 && apart == 0,
                strike.TimedOut ? "no shark struck at a 100% chance" : "the shark's strike did not play one thrash on its own tick");
    }

    // An ordered cull of one barren cell: cracks only while the diver works at the cell, one as the work starts and one every
    // CullInterval ticks after.
    private IEnumerable<Wait> Cull(BatchContext ctx, IntVec3 cell, IntVec3 start)
    {
        if (!ctx.Selected(CullCase)) yield break;
        var map = ctx.Map;
        var floor = MapComponent_FishStock.Of(map);
        floor.SetMark(cell, FloorMark.Reef);
        bool grazed = floor.Graze(cell);
        ctx.Setup($"Developer marked reef at {cell} and grazed it barren ({grazed})");
        var culler = Kit.Worker(ctx, start, SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        culler.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        bool ordered = culler.jobs.TryTakeOrderedJob(JobMaker.MakeJob(UrchinDefOf.Spearfishing_CullUrchinsJob, cell), JobTag.Misc);
        ctx.Setup($"Developer set {culler.LabelShort}'s Spearfishing priority to 0 and ordered them to cull {cell} ({ordered})");
        int sounds0 = EventSounds.CullPlayed, last = sounds0, away = 0, workTicks = 0;
        void Watch()
        {
            bool working = culler.CurJobDef == UrchinDefOf.Spearfishing_CullUrchinsJob && culler.Position == cell;
            int sounds = EventSounds.CullPlayed;
            if (sounds > last && !working) away += sounds - last;
            if (working) workTicks++;
            last = sounds;
        }
        var cull = Wait.Until(() => !floor.IsBarren(cell), CullLimit, Kit.All(Kit.KeepRested(culler), Watch));
        yield return cull;
        var after = Wait.Ticks(60, Kit.All(Kit.KeepRested(culler), Watch));
        yield return after;
        int played = EventSounds.CullPlayed - sounds0;
        int expected = (CullWorkTicks - 1) / EventSounds.CullInterval + 1;
        ctx.Begin(CullCase).Subject(culler)
            .Expect("culled", true).Expect("cracks", expected).Expect("cracksAwayFromTheWork", 0)
            .Observe("culled", !floor.IsBarren(cell)).Observe("cracks", played).Observe("cracksAwayFromTheWork", away).Observe("ticksAtTheCell", workTicks)
            .Observe("grazed", grazed).Observe("ordered", ordered).Observe("timedOut", cull.TimedOut)
            .Check(grazed && ordered && !cull.TimedOut && played == expected && away == 0,
                cull.TimedOut ? "the diver did not cull the barren cell" : "the cull did not crack once per interval of its work, only while working");
        culler.DeSpawn();
        Find.WorldPawns.PassToWorld(culler);
        ctx.Setup($"Developer passed {culler.LabelShort} to world pawns");
    }

    // A hauler releases a pail into the sea strip: one splash, on the tick the pail empties.
    private IEnumerable<Wait> Fry(BatchContext ctx, IntVec3 target, IntVec3 start, IntVec3 pailAt)
    {
        if (!ctx.Selected(FryCase)) yield break;
        var map = ctx.Map;
        var hauler = Kit.Worker(ctx, start, WorkTypeDefOf.Hauling);
        var pail = (FryBatch)ThingMaker.MakeThing(HatcheryDefOf.Spearfishing_FryBatch);
        pail.Init(10, null, target);
        GenSpawn.Spawn(pail, pailAt, map);
        ctx.Setup($"Developer spawned a fry pail of 10 fish for {target} at {pailAt}");
        int sounds0 = EventSounds.FryPlayed, last = sounds0, early = 0;
        bool sawJob = false;
        void Watch()
        {
            sawJob |= hauler.CurJobDef == HatcheryDefOf.Spearfishing_ReleaseFry;
            int sounds = EventSounds.FryPlayed;
            if (sounds > last && !pail.Destroyed) early += sounds - last;
            last = sounds;
        }
        var release = Wait.Until(() => pail.Destroyed, ReleaseLimit, Kit.All(Kit.KeepRested(hauler), Watch));
        yield return release;
        var after = Wait.Ticks(60, Kit.All(Kit.KeepRested(hauler), Watch));
        yield return after;
        int played = EventSounds.FryPlayed - sounds0;
        ctx.Begin(FryCase).Subject(hauler)
            .Expect("released", true).Expect("splashes", 1).Expect("splashesBeforeTheRelease", 0)
            .Observe("released", pail.Destroyed).Observe("sawReleaseJob", sawJob).Observe("splashes", played).Observe("splashesBeforeTheRelease", early)
            .Observe("timedOut", release.TimedOut)
            .Check(!release.TimedOut && played == 1 && early == 0,
                release.TimedOut ? "the hauler did not release the fry pail" : "the release did not play one splash as the pail emptied");
        hauler.DeSpawn();
        Find.WorldPawns.PassToWorld(hauler);
        ctx.Setup($"Developer passed {hauler.LabelShort} to world pawns");
    }

    // An artificial reef placed in the sea strip, then grown through CompArtificialReef.Advance: one settle as it goes in,
    // none within a stage, one for each stage and one as it becomes reef.
    private void Reef(BatchContext ctx, IntVec3 site)
    {
        if (!ctx.Selected(ReefCase)) return;
        int Played() => EventSounds.ReefPlayed;
        int s = Played();
        var reef = Kit.Place(ctx, ArtificialReef.Def, site, Rot4.North, null);
        int placed = Played() - s;
        var comp = reef.TryGetComp<CompArtificialReef>();
        var steps = new List<string>();
        var counts = new List<int>();
        void Grow(string label, int ticks)
        {
            int before = Played();
            comp.Advance(ticks);
            counts.Add(Played() - before);
            steps.Add($"{label}: stage {(reef.Destroyed ? "reef" : comp.Stage.ToString())}, {Played() - before} played"); // not translated
        }
        int third = comp.TicksToReef / 3;
        Grow("a sixth", third / 2);
        Grow("to a half", third);
        Grow("to five sixths", third);
        Grow("to the end", comp.TicksToReef);
        ctx.Setup($"Developer grew the reef at {site} through CompArtificialReef.Advance in four steps");
        ctx.Begin(ReefCase)
            .Expect("onPlacing", 1).Expect("perStep", "0, 1, 1, 1 (within stage 0, to stage 1, to stage 2, to reef)").Expect("becameReef", true)
            .Observe("onPlacing", placed).Observe("perStep", string.Join(", ", counts)).Observe("steps", string.Join("; ", steps)).Observe("becameReef", reef.Destroyed)
            .Check(placed == 1 && counts.SequenceEqual(new[] { 0, 1, 1, 1 }) && reef.Destroyed,
                "the artificial reef did not settle once on placing and once for each stage it grew");
    }
}

