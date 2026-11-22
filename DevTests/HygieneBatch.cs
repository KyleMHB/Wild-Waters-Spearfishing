using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 16 and spec "Dubs Bad Hygiene": with Dubs Bad Hygiene loaded, a diver's Hygiene need rises
// while they are in the water on a spearfishing trip, at about the rate DBH washes a pawn in open water (0.001 per tick);
// without DBH a trip runs as before with no errors. Run on both sets: `run spearfishing-hygiene --mods dbh` for the first
// case and `run spearfishing-hygiene` (default) for the second; each run marks the other case not applicable. Ticket 29
// adds a snorkeler's hygiene rising at sea with DBH, through the same at-sea pre-tick (ticket 17).
//
// Mechanical setup, as in TripBatch: a strip of WaterOceanDeep painted beside land and zoned, the quickstart colonists
// removed, the diver kept rested. With DBH, the developer lowers the diver's hygiene only once the trip has started and the
// diver is in the water, so DBH's own wash job (which a pawn below its threshold takes instead of work) cannot be what
// raises it, and keeps DBH's Bladder need full so a toilet trip does not end the dive.
public class HygieneBatch : Batch
{
    private const int Land = 4, Width = 16, Height = 10;
    private const int TripTicks = 30000;
    private const float LoweredHygiene = 0.1f, MeasureUntil = 0.6f;

    public override string Id => "spearfishing-hygiene";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.hygiene-rises-on-trip-with-dbh", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.trip-without-dbh-no-errors", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.snorkel-hygiene-rises-with-dbh", Levels.PlayerWorkflow),
    };

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        bool dbhLoaded = ModsConfig.IsActive("Dubwise.DubsBadHygiene") || ModsConfig.IsActive("Dubwise.DubsBadHygiene.Lite");
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; Dubs Bad Hygiene loaded {dbhLoaded}; " +
                  $"compat active {BadHygieneCompat.Active}; outdoor temperature {map.mapTemperature.OutdoorTemp:0.#} C");
        if (dbhLoaded) ctx.Begin("spearfishing.trip-without-dbh-no-errors").NotApplicable("Dubs Bad Hygiene is loaded (run on the default set)");
        else
        {
            ctx.Begin("spearfishing.hygiene-rises-on-trip-with-dbh").NotApplicable("Dubs Bad Hygiene is not loaded (run with --mods dbh)");
            ctx.Begin("spearfishing.snorkel-hygiene-rises-with-dbh").NotApplicable("Dubs Bad Hygiene is not loaded (run with --mods dbh)");
        }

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
        var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        diver.equipment.AddEquipment(spear);
        ctx.Setup($"Developer equipped {diver.LabelShort} with a normal pole spear");

        string caseId = dbhLoaded ? "spearfishing.hygiene-rises-on-trip-with-dbh" : "spearfishing.trip-without-dbh-no-errors";
        if (!Kit.Require(ctx, caseId,
                (zone != null && zone.Cells.Count == sea.Count, "the spearfishing zone covers the sea strip"),
                (diver.CanReach(sea.Last(), Verse.AI.PathEndMode.OnCell, Danger.Some), "the diver can swim to the far side of the zone"),
                (WavesBridge.SwimmingOn, "Waves swimming is on")))
            yield break;

        if (dbhLoaded)
        {
            foreach (var wait in WithDbh(ctx, map, diver)) yield return wait;
            foreach (var wait in SnorkelWithDbh(ctx, map, diver, area, land, sea)) yield return wait;
        }
        else foreach (var wait in WithoutDbh(ctx, map, diver)) yield return wait;
    }

    private static IEnumerable<Wait> WithDbh(BatchContext ctx, Map map, Pawn diver)
    {
        const string id = "spearfishing.hygiene-rises-on-trip-with-dbh";
        var hygieneDef = DefDatabase<NeedDef>.GetNamedSilentFail("Hygiene");
        var bladderDef = DefDatabase<NeedDef>.GetNamedSilentFail("Bladder");
        Need hygiene = hygieneDef == null ? null : diver.needs.TryGetNeed(hygieneDef);
        if (!Kit.Require(ctx, id,
                (BadHygieneCompat.Active, "the Dubs Bad Hygiene compat is active"),
                (hygiene != null, "the diver has DBH's Hygiene need")))
            yield break;

        bool lowered = false, tripEnded = false;
        int ticksInWater = 0, loweredTick = -1;
        float level = 0f;
        long errorsBefore = CaseErrors.ModMark;
        void Watch()
        {
            var bladder = bladderDef == null ? null : diver.needs.TryGetNeed(bladderDef);
            if (bladder != null && bladder.CurLevel < 0.5f) bladder.CurLevel = 1f;
            bool onTrip = diver.jobs.curDriver is JobDriver_DiveTrip;
            if (lowered && !onTrip) tripEnded = true;
            if (tripEnded || !onTrip || !diver.Position.GetTerrain(map).IsWater) return;
            if (!lowered)
            {
                lowered = true;
                loweredTick = Find.TickManager.TicksGame;
                hygiene.CurLevel = LoweredHygiene;
                ctx.Setup($"Developer lowered {diver.LabelShort}'s hygiene to {LoweredHygiene} once they were in the water on the trip");
                return;
            }
            ticksInWater++;
            level = hygiene.CurLevel;
        }
        var trip = Wait.Until(() => tripEnded || (lowered && hygiene.CurLevel >= MeasureUntil), TripTicks, Kit.All(Kit.KeepRested(diver), Watch));
        trip.While(() => diver.Dead || diver.Downed ? $"the diver was {(diver.Dead ? "killed" : "downed")}" : null);
        yield return trip;
        level = hygiene.CurLevel;

        // The wash during the tick after the last in-water sample has also landed, so count it.
        float rise = level - LoweredHygiene;
        float rate = ticksInWater > 0 ? rise / (ticksInWater + 1) : 0f;
        ctx.Begin(id).Subject(diver)
            .Expect("tripStarted", true).Expect("hygieneRise", ">= 0.2").Expect("risePerTickInWater", "about 0.001 (0.0007 to 0.0012)")
            .Observe("tripStarted", lowered).Observe("tripEndedBeforeMeasured", tripEnded).Observe("timedOut", trip.TimedOut)
            .Observe("hygieneBefore", LoweredHygiene).Observe("hygieneAfter", level).Observe("hygieneRise", rise)
            .Observe("ticksInWater", ticksInWater).Observe("ticksSinceLowered", loweredTick < 0 ? 0 : Find.TickManager.TicksGame - loweredTick)
            .Observe("risePerTickInWater", rate).Observe("spearfishingErrors", CaseErrors.ModMark - errorsBefore)
            .Check(lowered && rise >= 0.2f && rate >= 0.0007f && rate <= 0.0012f,
                "the diver's hygiene did not rise at about the open-water wash rate while diving");
    }

    // Ticket 17 and 29: snorkeling washes through the same at-sea pre-tick as a work trip.
    private static IEnumerable<Wait> SnorkelWithDbh(BatchContext ctx, Map map, Pawn diver, CellRect area, List<IntVec3> land, List<IntVec3> sea)
    {
        const string id = "spearfishing.snorkel-hygiene-rises-with-dbh";
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        if (diver.Spawned)
        {
            diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
            diver.DeSpawn();
        }
        ctx.Setup($"Developer removed the diver {diver.LabelShort} from the map");

        var snorkeler = Kit.Worker(ctx, land.First(c => c.x == area.minX + 2 && c.z == area.minZ + 5), WorkTypeDefOf.Cleaning);
        snorkeler.workSettings.SetPriority(WorkTypeDefOf.Cleaning, 0);
        snorkeler.equipment.DestroyAllEquipment();
        var hygieneDef = DefDatabase<NeedDef>.GetNamedSilentFail("Hygiene");
        var bladderDef = DefDatabase<NeedDef>.GetNamedSilentFail("Bladder");
        Need hygiene = hygieneDef == null ? null : snorkeler.needs.TryGetNeed(hygieneDef);
        var spot = sea.First(c => c.x - area.minX == Land + 2 && c.z == area.minZ + 5);
        if (!Kit.Require(ctx, id,
                (BadHygieneCompat.Active, "the Dubs Bad Hygiene compat is active"),
                (hygiene != null, "the snorkeler has DBH's Hygiene need"),
                (snorkeler.needs.joy != null, "the snorkeler has a recreation need"),
                (snorkeler.CanReach(spot, Verse.AI.PathEndMode.OnCell, Danger.Some), "the snorkeler can swim to the snorkeling spot")))
            yield break;

        var job = JobMaker.MakeJob(SnorkelDefOf.Spearfishing_Snorkeling, spot);
        job.ignoreJoyTimeAssignment = true;
        // The runner tops recreation up to full when it runs low, which would end the session; hold it in between.
        snorkeler.needs.joy.CurLevel = 0.4f;
        snorkeler.jobs.StartJob(job, Verse.AI.JobCondition.InterruptForced);
        ctx.Setup($"Developer started {snorkeler.LabelShort} snorkeling at {spot} (recreation held at 0.4, any hour)");

        bool lowered = false, sessionEnded = false;
        int ticksInWater = 0, loweredTick = -1;
        float level = 0f;
        long errorsBefore = CaseErrors.ModMark;
        void Watch()
        {
            snorkeler.needs.joy.CurLevel = 0.4f;
            var bladder = bladderDef == null ? null : snorkeler.needs.TryGetNeed(bladderDef);
            if (bladder != null && bladder.CurLevel < 0.5f) bladder.CurLevel = 1f;
            bool snorkeling = snorkeler.jobs.curDriver is JobDriver_Snorkel;
            if (lowered && !snorkeling) sessionEnded = true;
            if (sessionEnded || !snorkeling || !snorkeler.Position.GetTerrain(map).IsWater) return;
            if (!lowered)
            {
                lowered = true;
                loweredTick = Find.TickManager.TicksGame;
                hygiene.CurLevel = LoweredHygiene;
                ctx.Setup($"Developer lowered {snorkeler.LabelShort}'s hygiene to {LoweredHygiene} once they were in the water snorkeling");
                return;
            }
            ticksInWater++;
            level = hygiene.CurLevel;
        }
        var session = Wait.Until(() => sessionEnded || (lowered && hygiene.CurLevel >= MeasureUntil), TripTicks, Kit.All(Kit.KeepRested(snorkeler), Watch));
        session.While(() => snorkeler.Dead || snorkeler.Downed ? $"the snorkeler was {(snorkeler.Dead ? "killed" : "downed")}" : null);
        yield return session;
        level = hygiene.CurLevel;

        // The wash during the tick after the last in-water sample has also landed, so count it.
        float rise = level - LoweredHygiene;
        float rate = ticksInWater > 0 ? rise / (ticksInWater + 1) : 0f;
        ctx.Begin(id).Subject(snorkeler)
            .Expect("snorkelingStarted", true).Expect("hygieneRise", ">= 0.2").Expect("risePerTickInWater", "about 0.001 (0.0007 to 0.0012)")
            .Observe("snorkelingStarted", lowered).Observe("sessionEndedBeforeMeasured", sessionEnded).Observe("timedOut", session.TimedOut)
            .Observe("hygieneBefore", LoweredHygiene).Observe("hygieneAfter", level).Observe("hygieneRise", rise)
            .Observe("ticksInWater", ticksInWater).Observe("ticksSinceLowered", loweredTick < 0 ? 0 : Find.TickManager.TicksGame - loweredTick)
            .Observe("risePerTickInWater", rate).Observe("spearfishingErrors", CaseErrors.ModMark - errorsBefore)
            .Check(lowered && rise >= 0.2f && rate >= 0.0007f && rate <= 0.0012f,
                "the snorkeler's hygiene did not rise at about the open-water wash rate while snorkeling");
        if (snorkeler.jobs.curDriver is JobDriver_Snorkel) snorkeler.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
    }

    private static IEnumerable<Wait> WithoutDbh(BatchContext ctx, Map map, Pawn diver)
    {
        const string id = "spearfishing.trip-without-dbh-no-errors";
        int fishBefore = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);
        long errorsBefore = CaseErrors.Mark;
        bool tripSeen = false;
        var trip = Wait.Until(() => tripSeen && diver.jobs.curDriver is not JobDriver_DiveTrip, TripTicks,
            Kit.All(Kit.KeepRested(diver), () => tripSeen |= diver.jobs.curDriver is JobDriver_DiveTrip));
        trip.While(() => diver.Dead || diver.Downed ? $"the diver was {(diver.Dead ? "killed" : "downed")}" : null);
        yield return trip;

        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        long errors = CaseErrors.Mark - errorsBefore;
        int fishAshore = map.listerThings.ThingsOfDef(SpearfishingDefOf.Spearfishing_RawFish)
            .Where(t => t.Spawned && !t.Position.GetTerrain(map).IsWater).Sum(t => t.stackCount);
        bool hasHygiene = diver.needs.AllNeeds.Any(n => n.def.defName == "Hygiene");
        ctx.Begin(id).Subject(diver)
            .Expect("tripEnded", true).Expect("fishAshore", ">= 1").Expect("errorsDuringTrip", 0)
            .Expect("compatActive", false).Expect("hygieneNeed", false)
            .Observe("tripEnded", tripSeen && !trip.TimedOut).Observe("fishAshore", fishAshore)
            .Observe("fishCaught", Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish) - fishBefore)
            .Observe("errorsDuringTrip", errors).Observe("compatActive", BadHygieneCompat.Active).Observe("hygieneNeed", hasHygiene)
            .Check(tripSeen && !trip.TimedOut && fishAshore >= 1 && errors == 0 && !BadHygieneCompat.Active && !hasHygiene,
                "a trip without Dubs Bad Hygiene did not run cleanly");
    }
}
