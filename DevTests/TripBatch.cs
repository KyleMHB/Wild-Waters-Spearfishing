using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 04 and spec "Work and job", "Dive resolution", "Catch output": a colonist with Spearfishing
// work and a spear swims to a stocked zone, dives, and leaves raw fish (meat) ashore for haulers; a colonist without a
// spear takes no spearfishing work; the zone's stock falls by about the catch; with Waves' swimming setting off no
// spearfishing work is offered. The stock surviving save and load is ticket 02's, checked here because nothing had
// depleted a zone in game before. Readability ticket 01: the stringer is drawn on the diver while it holds fish, at the stage
// the catch over capacity gives, never under the water and never after the drop.
//
// Mechanical setup: the harness has no coastal start, so the developer paints a strip of WaterOceanDeep beside land in a
// cleared area and zones all of it. The quickstart colonists are removed so only the two test pawns act. The diver is kept
// rested (Waves drains Rest in deep water; the safe exits are ticket 05). After the first trip ends, the diver's
// Spearfishing priority is set to 0 so the stock reading isn't moved by a second trip.
public class TripBatch : Batch
{
    private const int Land = 4, Width = 16, Height = 10;
    private const int TripTicks = 30000;

    public override string Id => "spearfishing-trip";
    public override int SegmentCount => 2;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.diver-brings-fish-ashore", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.dive-moves-underwater", Levels.Mechanical),
        new PlannedCase("spearfishing.no-spear-no-work", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.stock-falls-after-trip", Levels.Mechanical),
        new PlannedCase("spearfishing.stock-survives-reload", Levels.Mechanical),
        new PlannedCase("spearfishing.swimming-off-no-work", Levels.Mechanical),
        new PlannedCase("spearfishing.stringer-drawn-with-catch", Levels.Mechanical),
        new PlannedCase("spearfishing.stringer-catches-carried-home-add-up", Levels.Mechanical),
    };

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        StringerDraw.DrawnHook = null;
        if (index == 1)
        {
            foreach (var wait in Reloaded(ctx)) yield return wait;
            yield break;
        }

        var map = ctx.Map;
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; Odyssey active {ModsConfig.OdysseyActive}; " +
                  $"outdoor temperature {map.mapTemperature.OutdoorTemp:0.#} C");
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

        // A stockpile on the land strip, so the check that haulers can store the catch has somewhere to look.
        var stockpile = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(stockpile);
        foreach (var c in land.Where(c => c.x == area.minX)) stockpile.AddCell(c);
        ctx.Setup($"Developer made a default stockpile of {stockpile.Cells.Count} cells on the land strip's outer column");

        var diver = Kit.Worker(ctx, land.First(c => c.x == area.minX + 2 && c.z == area.minZ + 2), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        diver.equipment.AddEquipment(spear);
        ctx.Setup($"Developer equipped {diver.LabelShort} with a normal pole spear");
        var unarmed = Kit.Worker(ctx, land.First(c => c.x == area.minX + 2 && c.z == area.maxZ - 2), SpearfishingDefOf.Spearfishing);
        unarmed.equipment.DestroyAllEquipment();
        ctx.Setup($"Developer removed all equipment from {unarmed.LabelShort}");

        var giver = (WorkGiver_Spearfish)DefDatabase<WorkGiverDef>.GetNamed("Spearfishing_Spearfish").Worker;
        float stockBefore = zone?.FishStock ?? 0f, capacity = zone?.FishCapacity ?? 0f;
        int stockBeforeTick = ctx.Now;
        int fishBefore = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);
        float xpBefore = MeleeXp(diver);
        if (!Kit.Require(ctx, "spearfishing.diver-brings-fish-ashore",
                (zone != null && zone.Cells.Count == sea.Count, "the spearfishing zone covers the sea strip"),
                (capacity > 0f && stockBefore >= capacity - 0.01f, "the zone starts at full stock"),
                (diver.CanReach(sea.Last(), Verse.AI.PathEndMode.OnCell, Danger.Some), "the diver can swim to the far side of the zone"),
                (WavesBridge.SwimmingOn, "Waves swimming is on"),
                (SpearfishingUtility.Spear(diver) != null, "the diver holds a spear")))
        {
            Kit.SkipRemaining(ctx, this, "the trip's setup failed", CoverageReasons.Blocked);
            yield break;
        }

        int maxStringer = 0, diverTripTicks = 0, unarmedTripTicks = 0, firstTripTick = -1;
        float maxHypothermia = 0f;
        bool tripSeen = false;
        // Ticket 21: each dive's planned length, ticks under, and where the diver went under and came up; ticks under the
        // water off the zone or off water; the most catch rolls in one dive.
        var diveTicks = new List<int>();
        var diveUnder = new List<int>();
        // What each dive should be planned at: the full length cut to the Rest and warmth for it and the swim home from the
        // diver's place as it goes under (ticket 25), measured the tick after the dive's start sets it.
        var diveFit = new List<int>();
        var diveUnderPlanned = new List<int>();
        float success0 = diver.GetStatValue(DiveGearDefOf.Spearfishing_DiveSuccess);
        int fullTicks = DiveRules.DiveTicksFor(SpearfishingUtility.DiveSkillLevel(diver), success0);
        var diveMoved = new List<bool>();
        var diveSurfacedAway = new List<bool>();
        int underTicks = 0, underOffZone = 0, rollsAtDive = 0, maxRollsInDive = 0, filledDives = 0;
        IntVec3 wentUnderAt = IntVec3.Invalid;
        bool wasUnder = false, movedThisDive = false;
        void Watch()
        {
            bool under = diver.jobs.curDriver is JobDriver_DiveTrip u && u.Submerged;
            if (diver.jobs.curDriver is JobDriver_DiveTrip driver)
            {
                tripSeen = true;
                diverTripTicks++;
                if (firstTripTick < 0) firstTripTick = ctx.Now;
                if (driver.FishOnStringer > maxStringer) maxStringer = driver.FishOnStringer;
                if (under && !wasUnder)
                {
                    diveTicks.Add(driver.DiveTicks);
                    diveFit.Add(DiveSafety.DiveTicksToFit(diver, SpearfishingUtility.ShoreCellNear(diver), DiveRules.ShortestDiveTicks(success0), fullTicks));
                    wentUnderAt = diver.Position;
                    movedThisDive = false;
                    underTicks = 0;
                    rollsAtDive = driver.CatchRolls;
                }
                if (under)
                {
                    underTicks++;
                    movedThisDive |= diver.Position != wentUnderAt;
                    if (map.zoneManager.ZoneAt(diver.Position) != zone || !diver.Position.GetTerrain(map).IsWater) underOffZone++;
                    maxRollsInDive = System.Math.Max(maxRollsInDive, driver.CatchRolls - rollsAtDive);
                }
                // A whole dive: the same trip came up to its rest at the surface.
                if (!under && wasUnder && driver.AtDiveSpot && wentUnderAt.IsValid)
                {
                    // A dive the stringer filled ends early (ticket 21), so neither its length nor its movement is checked: it can
                    // fill before the diver leaves the cell it went under at (fish recovery ticket 01's run 20261118-081239).
                    bool filled = driver.FishOnStringer >= SpearfishingUtility.StringerCapacity(diver);
                    if (!filled)
                    {
                        diveUnder.Add(underTicks);
                        diveUnderPlanned.Add(driver.DiveTicks);
                    }
                    diveMoved.Add(movedThisDive || filled);
                    if (filled) filledDives++;
                    diveSurfacedAway.Add(diver.Position != wentUnderAt);
                }
            }
            wasUnder = under;
            if (unarmed.jobs.curDriver is JobDriver_DiveTrip) unarmedTripTicks++;
            var cold = diver.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia);
            if (cold != null && cold.Severity > maxHypothermia) maxHypothermia = cold.Severity;
        }
        // Rest held full and hypothermia cleared, not just topped up: since ticket 25 a dive is cut short when Rest or warmth
        // will not last it and the swim home, and this case checks that every dive runs its whole length. Seeds with a colder
        // sea cut the dive on warmth. Watch runs first so it still records the trip's worst hypothermia.
        void HoldRestedAndWarm()
        {
            if (diver.needs?.rest != null) diver.needs.rest.CurLevel = 1f;
            var chill = diver.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia);
            if (chill != null) diver.health.RemoveHediff(chill);
        }
        ctx.Setup($"Developer holds {diver.LabelShort}'s Rest full and clears hypothermia every tick of the first trip");
        // Readability ticket 01: every stringer draw on the diver, against the catch and capacity at that moment. The stage is
        // the fill over capacity in thirds, rounded up.
        int stringerDraws = 0, stringerLand = 0, stringerAfloat = 0, stageWrong = 0, drawnUnder = 0, drawnEmpty = 0;
        var stagesSeen = new SortedSet<string>();
        StringerDraw.DrawnHook = (pawn, stage, floating, _) =>
        {
            if (pawn != diver) return;
            var d = diver.jobs.curDriver as JobDriver_DiveTrip;
            int onStringer = d?.FishOnStringer ?? 0, cap = SpearfishingUtility.StringerCapacity(diver);
            int expected = onStringer <= 0 ? 0 : System.Math.Min(3, (int)System.Math.Ceiling(onStringer * 3.0 / cap));
            stringerDraws++;
            if (floating) stringerAfloat++;
            else stringerLand++;
            if (stage != expected) stageWrong++;
            if (d != null && d.Submerged) drawnUnder++;
            if (onStringer <= 0) drawnEmpty++;
            stagesSeen.Add($"{onStringer}/{cap} stage {stage}"); // not translated
        };
        // Waits for a trip that has had a whole dive the stringer did not fill, the only kind whose length is checked: the seam run
        // 20261118-101326 and its rerun had a first trip whose one dive filled the stringer, so the diver keeps taking trips.
        var trip = Wait.Until(() => tripSeen && diver.jobs.curDriver is not JobDriver_DiveTrip && diveUnder.Count > 0 &&
                                    Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish) > fishBefore,
            TripTicks, Kit.All(Watch, HoldRestedAndWarm));
        trip.While(() => diver.Dead || diver.Downed ? $"the diver was {(diver.Dead ? "killed" : "downed")}" : null);
        yield return trip;

        // Stop further trips before reading the stock. A trip started in the same tick has not dived yet.
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        bool cutShort = diver.jobs.curDriver is JobDriver_DiveTrip;
        if (cutShort) diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority to 0 after the first trip" + (cutShort ? " and ended a second trip that had just started" : ""));

        // After the drop: the diver is ashore with an empty stringer (the catch is on the ground), so nothing may be drawn.
        int drawsDuringTrip = stringerDraws;
        const int AfterDropFrames = 30;
        yield return Wait.Frames(AfterDropFrames);
        int drawsAfterDrop = stringerDraws - drawsDuringTrip;
        StringerDraw.DrawnHook = null;
        ctx.Begin("spearfishing.stringer-drawn-with-catch").Subject(diver)
            .Expect("drawsWhileCarrying", "> 0").Expect("stageMismatches", 0).Expect("drawsUnderTheWater", 0).Expect("drawsWithEmptyStringer", 0)
            .Expect("drawsAfterDrop", 0)
            .Observe("drawsWhileCarrying", drawsDuringTrip).Observe("landDraws", stringerLand).Observe("afloatDraws", stringerAfloat)
            .Observe("stageMismatches", stageWrong).Observe("drawsUnderTheWater", drawnUnder).Observe("drawsWithEmptyStringer", drawnEmpty)
            .Observe("drawsAfterDrop", drawsAfterDrop).Observe("framesAfterDrop", AfterDropFrames)
            .Observe("fishCapacityStage", string.Join(", ", stagesSeen))
            .Check(drawsDuringTrip > 0 && stageWrong == 0 && drawnUnder == 0 && drawnEmpty == 0 && drawsAfterDrop == 0,
                "the stringer was not drawn while the diver carried catch, showed the wrong stage for the catch, showed under the water or with no fish, or was drawn after the drop");

        // A pawn may already be hauling the catch from the shore by now (seam run 20261117-150845 read 0 ashore with the
        // diver mid-HaulToCell), so fish carried by a pawn standing on land count as ashore.
        var fish = map.listerThings.ThingsOfDef(SpearfishingDefOf.Spearfishing_RawFish).Where(t => t.Spawned)
            .Concat(map.mapPawns.AllPawnsSpawned.Select(p => p.carryTracker?.CarriedThing)
                .Where(t => t != null && t.def == SpearfishingDefOf.Spearfishing_RawFish))
            .ToList();
        int fishAshore = fish.Where(t => !t.PositionHeld.GetTerrain(map).IsWater).Sum(t => t.stackCount);
        int fishCaught = fish.Sum(t => t.stackCount) - fishBefore;
        bool anyForbidden = fish.Any(t => t.IsForbidden(Faction.OfPlayer));
        // A stack already being hauled has found its store cell.
        bool storable = fish.Count > 0 && fish.All(t => !t.Spawned || StoreUtility.TryFindBestBetterStoreCellFor(t, null, map, StoragePriority.Unstored, Faction.OfPlayer, out _));
        float xpGained = MeleeXp(diver) - xpBefore;
        int capacityStat = SpearfishingUtility.StringerCapacity(diver);

        ctx.Begin("spearfishing.diver-brings-fish-ashore").Subject(diver)
            .Expect("tripEnded", true).Expect("fishAshore", ">= 1").Expect("isRawMeat", true).Expect("forbidden", false)
            .Expect("storable", true).Expect("meleeXpGained", "> 0").Expect("maxOnStringer", $"<= {capacityStat}")
            .Observe("tripEnded", !trip.TimedOut).Observe("ticksOnTrip", diverTripTicks).Observe("firstTripTick", firstTripTick)
            .Observe("fishAshore", fishAshore).Observe("stacks", fish.Count)
            .Observe("isRawMeat", SpearfishingDefOf.Spearfishing_RawFish.IsMeat && SpearfishingDefOf.Spearfishing_RawFish.thingCategories.Contains(ThingCategoryDefOf.MeatRaw))
            .Observe("forbidden", anyForbidden).Observe("storable", storable).Observe("meleeXpGained", xpGained)
            .Observe("maxOnStringer", maxStringer).Observe("stringerCapacity", capacityStat).Observe("maxHypothermia", maxHypothermia)
            .Check(!trip.TimedOut && fishAshore >= 1 && fishAshore == fishCaught && SpearfishingDefOf.Spearfishing_RawFish.IsMeat &&
                   !anyForbidden && storable && xpGained > 0f && maxStringer <= capacityStat,
                "the diver did not bring raw fish ashore for hauling, or the trip broke a rule");

        int level = SpearfishingUtility.DiveSkillLevel(diver);
        float success = diver.GetStatValue(DiveGearDefOf.Spearfishing_DiveSuccess);
        int expectedTicks = DiveRules.DiveTicksFor(level, success);
        int at0 = DiveRules.DiveTicksFor(0, success), at10 = DiveRules.DiveTicksFor(10, success), at20 = DiveRules.DiveTicksFor(20, success);
        int wholeDives = diveMoved.Count;
        // Each dive is planned at its full length unless the Rest or warmth for it and the swim home is short, then at that
        // fit; the case's fit is measured a tick later, a cell's swim at most from the diver's own. The dive toil counts down
        // from its length, so a whole dive is under for its length, give or take the few ticks around going under and up (2394
        // of 2400 in seam run 20261118-101326, so 10).
        var planRight = diveTicks.Select((t, i) => diveFit[i] >= expectedTicks ? t == expectedTicks : t <= expectedTicks && System.Math.Abs(t - diveFit[i]) <= 30).ToList();
        int fullDives = diveTicks.Count(t => t == expectedTicks);
        bool lengthsRight = diveTicks.Count > 0 && planRight.All(r => r) && diveUnder.Select((t, i) => System.Math.Abs(t - diveUnderPlanned[i]) <= 10).All(r => r);
        ctx.Begin("spearfishing.dive-moves-underwater").Subject(diver)
            .Expect("diveTicksAtSkill0", (int)(1200 * success + 0.5f)).Expect("diveTicksAtSkill10", (int)(2400 * success + 0.5f))
            .Expect("diveTicksAtSkill20", (int)(3600 * success + 0.5f))
            .Expect("diveTicks", $"{expectedTicks}, or the Rest and warmth fit +/- 30 when that is shorter").Expect("ticksUnderPerDive", "planned +/- 10")
            .Expect("wholeDivesWithMovement", "= whole dives (a dive the stringer filled counts as moved), with at least one dive the stringer did not fill").Expect("ticksUnderOffZoneWater", 0).Expect("divesSurfacingElsewhere", ">= 1")
            .Expect("maxCatchRollsInOneDive", ">= 2")
            .Observe("diveSkill", level).Observe("diveSuccess", success.ToString("0.000"))
            .Observe("diveTicksAtSkill0", at0).Observe("diveTicksAtSkill10", at10).Observe("diveTicksAtSkill20", at20)
            .Observe("diveTicks", string.Join(", ", diveTicks)).Observe("fitAtGoingUnder", string.Join(", ", diveFit))
            .Observe("fullLengthDives", fullDives).Observe("ticksUnderPerDive", string.Join(", ", diveUnder))
            .Observe("dives", diveTicks.Count).Observe("wholeDives", wholeDives).Observe("wholeDivesWithMovement", diveMoved.Count(m => m)).Observe("divesTheStringerFilled", filledDives)
            .Observe("ticksUnderOffZoneWater", underOffZone).Observe("divesSurfacingElsewhere", diveSurfacedAway.Count(a => a))
            .Observe("maxCatchRollsInOneDive", maxRollsInDive)
            .Check(at0 == (int)(1200 * success + 0.5f) && at10 == (int)(2400 * success + 0.5f) && at20 == (int)(3600 * success + 0.5f) && lengthsRight && wholeDives >= 1 &&
                   diveMoved.All(m => m) && wholeDives - filledDives >= 1 && underOffZone == 0 && diveSurfacedAway.Any(a => a) && maxRollsInDive >= 2,
                "a dive's length did not follow skill and dive success, or the diver did not move over zoned water under the water and surface elsewhere");

        // Not ShouldSkip: with dive gear fetching on (the default) a pawn without a spear is no longer skipped outright, since
        // they may fetch one from storage (DiveKit). The map holds no spare spear, so the giver still has no job for them.
        bool unarmedSkips = giver.NonScanJob(unarmed) == null;
        ctx.Begin("spearfishing.no-spear-no-work").Subject(unarmed)
            .Expect("ticksOnTrip", 0).Expect("giverOffersJob", false)
            .Observe("ticksOnTrip", unarmedTripTicks).Observe("giverOffersJob", !unarmedSkips)
            .Observe("spearfishingPriority", unarmed.workSettings.GetPriority(SpearfishingDefOf.Spearfishing))
            .Observe("controlDiverTookTrip", tripSeen)
            .Check(tripSeen && unarmedTripTicks == 0 && unarmedSkips,
                tripSeen ? "a pawn without a spear took spearfishing work" : "the armed control diver never took a trip, so the comparison says nothing");

        float stockAfter = zone.FishStock;
        float drop = stockBefore - stockAfter;
        // The body of water regrows each hour (ADR 0013), which can win back part of the catch. The flat share bounds it: with
        // fish stock management on (the default), logistic regrowth peaks at that share at half full and is lower elsewhere.
        float regrowth = capacity * FishStockRules.FlatRegrowthShare / FishStockRules.HoursPerDay * ((ctx.Now - stockBeforeTick) / 2500 + 1);
        ctx.Begin("spearfishing.stock-falls-after-trip")
            .Expect("stockDrop", $"{fishCaught} (the catch) less at most {regrowth:0.00} of hourly regrowth")
            .Observe("stockBefore", stockBefore).Observe("stockAfter", stockAfter).Observe("stockDrop", drop)
            .Observe("fishCaught", fishCaught).Observe("fraction", zone.FishStockFraction).Observe("capacity", capacity)
            .Check(fishCaught > 0 && (drop > 0f || regrowth >= fishCaught) && drop <= fishCaught + 0.01f && drop >= fishCaught - regrowth - 0.01f,
                "the zone's stock did not fall by about the catch");

        foreach (var wait in CatchesCarriedHomeAddUp(ctx, land.First(c => c.x == area.minX + 1 && c.z == area.minZ + 5), sea.First())) yield return wait;

        ctx.Remember("zoneId", zone.ID.ToString(CultureInfo.InvariantCulture));
        ctx.Remember("stock", stockAfter.ToString("R", CultureInfo.InvariantCulture));
        ctx.Remember("diver", diver.ThingID);
        ctx.Remember("savedTick", ctx.Now.ToString(CultureInfo.InvariantCulture));
        yield return Wait.Reload();
    }

    // Readability 01's carry home, two trips in a row: a pawn still carrying one trip's catch home in the inventory takes in a
    // second trip's, and the stringer shows both. 1 fish and then 2 on the bare stringer of 4 is 3 of 4, stage 3; the
    // second catch alone would be stage 2.
    private IEnumerable<Wait> CatchesCarriedHomeAddUp(BatchContext ctx, IntVec3 at, IntVec3 water)
    {
        const string id = "spearfishing.stringer-catches-carried-home-add-up";
        var pawn = Kit.Worker(ctx, at, SpearfishingDefOf.Spearfishing);
        pawn.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        pawn.equipment.DestroyAllEquipment();
        pawn.inventory.DestroyAll();
        pawn.drafter.Drafted = true;
        int capacity = SpearfishingUtility.StringerCapacity(pawn), draws = 0, lastStage = -1;
        StringerDraw.DrawnHook = (p, stage, _, _) =>
        {
            if (p != pawn) return;
            draws++;
            lastStage = stage;
        };
        try
        {
            SpearfishingUtility.CarryCatch(pawn, 1, water);
            SpearfishingUtility.CarryCatch(pawn, 2, water);
            pawn.inventory.UnloadEverything = false;
            ctx.Setup($"Developer drafted {pawn.LabelShort} on land with an empty inventory and put two trips' catches, 1 fish then 2, " +
                      "into it through CarryCatch, then cleared the unload flag so the fish stay");
            yield return Wait.Frames(10);
        }
        finally
        {
            StringerDraw.DrawnHook = null;
        }
        int held = pawn.inventory.innerContainer.Sum(t => t.stackCount);
        ctx.Begin(id).Subject(pawn)
            .Expect("stringerCapacity", 4).Expect("fishHeld", 3).Expect("draws", "> 0").Expect("stage", 3)
            .Observe("stringerCapacity", capacity).Observe("fishHeld", held).Observe("draws", draws).Observe("stage", lastStage)
            .Check(capacity == 4 && held == 3 && draws > 0 && lastStage == 3,
                "the stringer of a pawn carrying two trips' catches home did not show both");
        pawn.Destroy();
    }

    // XpTotalEarned counts only completed levels, so add the progress into the current one.
    private static float MeleeXp(Pawn pawn)
    {
        var skill = pawn.skills.GetSkill(SkillDefOf.Melee);
        return skill.XpTotalEarned + skill.xpSinceLastLevel;
    }

    private IEnumerable<Wait> Reloaded(BatchContext ctx)
    {
        var map = ctx.Map;
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault(z => z.ID.ToString(CultureInfo.InvariantCulture) == ctx.Recall("zoneId"));
        float saved = ctx.RecallFloat("stock");
        string inspect = null, inspectError = null;
        try { inspect = zone?.GetInspectString(); }
        catch (System.Exception e) { inspectError = e.GetType().Name + ": " + e.Message; }
        float loaded = zone?.FishStock ?? float.NaN;
        ctx.Begin("spearfishing.stock-survives-reload")
            .Expect("stock", saved).Expect("inspectShowsStock", true)
            .Observe("stock", loaded).Observe("fraction", zone?.FishStockFraction ?? float.NaN)
            .Observe("inspect", inspect?.Replace("\n", " | ") ?? inspectError ?? "zone missing")
            .Check(zone != null && Kit.Near(loaded, saved, 0.05f) && loaded < zone.FishCapacity && inspectError == null && inspect != null && inspect.Contains("%"),
                "the zone's depleted stock or its inspect text did not survive save and load");

        var diver = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.ThingID == ctx.Recall("diver"));
        var giver = (WorkGiver_Spearfish)DefDatabase<WorkGiverDef>.GetNamed("Spearfishing_Spearfish").Worker;
        if (!Kit.Require(ctx, "spearfishing.swimming-off-no-work",
                (diver != null && SpearfishingUtility.Spear(diver) != null, "the diver is back with the spear after reload"),
                (zone != null && zone.WorthADive, "the zone is still worth a dive")))
            yield break;
        diver.needs.rest.CurLevelPercentage = 1f;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
        bool offeredWithSwimming = giver.NonScanJob(diver) != null;
        ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority back to 1 and Rest to full; with swimming on the giver offers a trip: {offeredWithSwimming}");

        // Waves' setting is internal to Waves; the developer flips it the way its settings window does and restores it after.
        var settings = AccessTools.PropertyGetter("RimWorldWaves.WavesMod:Settings")?.Invoke(null, null); // not translated
        var swimming = settings == null ? null : AccessTools.Field(settings.GetType(), "swimming");
        var apply = AccessTools.Method("RimWorldWaves.WavesMod:ApplyChanges");
        if (!Kit.Require(ctx, "spearfishing.swimming-off-no-work",
                (swimming != null && apply != null, "Waves' swimming setting and ApplyChanges were found"),
                (offeredWithSwimming, "with swimming on, the diver is offered a trip")))
            yield break;

        int tripTicks = 0;
        try
        {
            swimming.SetValue(settings, false);
            apply.Invoke(null, null);
            ctx.Setup("Developer turned Waves' swimming setting off and applied it as the settings window does");
            bool skipped = giver.ShouldSkip(diver) && giver.NonScanJob(diver) == null;
            bool bridgeOff = !WavesBridge.SwimmingOn;
            var window = Wait.Ticks(2500, Kit.All(Kit.KeepRested(diver), () =>
            {
                if (diver.jobs.curDriver is JobDriver_DiveTrip) tripTicks++;
            }));
            yield return window;
            ctx.Begin("spearfishing.swimming-off-no-work").Subject(diver)
                .Expect("bridgeReportsSwimming", false).Expect("giverOffersJob", false).Expect("ticksOnTrip", 0)
                .Observe("bridgeReportsSwimming", !bridgeOff).Observe("giverOffersJob", !skipped).Observe("ticksOnTrip", tripTicks)
                .Evidence("With swimming off Waves also makes deep water impassable; the bridge's swimming check in the work giver is the gate under test.")
                .Check(bridgeOff && skipped && tripTicks == 0, "spearfishing work was offered with Waves' swimming off");
        }
        finally
        {
            swimming.SetValue(settings, true);
            apply.Invoke(null, null);
            ctx.Setup("Developer turned Waves' swimming setting back on");
        }
    }
}
