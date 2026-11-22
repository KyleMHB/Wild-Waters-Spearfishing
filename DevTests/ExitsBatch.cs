using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 05 and spec "Work and job" (exit conditions) and "Saves".
// - A diver heads home while they still have the Rest to reach shore, and gets there without being downed.
// - A drafted diver keeps the catch: it is carried, ends up ashore with them, and is unloaded once they are free.
// - The catch on the stringer survives a save and load mid-trip.
// - When the sea turns too cold for the diver's gear, they head home, and the work giver starts no trip.
//
// Mechanical setup: like spearfishing-trip, the developer paints WaterOceanDeep beside a land strip, here inside a steel
// wall so the land strip is the only shore and the zone sits 19 to 22 cells out: far enough for the exits to bite, near enough
// that a fully rested diver can set out for any of it with ticket 25's shortest dive (a wider zone left the far, untouched
// cells as the best-stocked picks, which no diver could afford, so the diver idled). The outbound waits hold Rest full. The quickstart colonists are removed.
// Waves' developer test temperature pins the sea at 20 C during the Rest and drafting cases, so cold is not an exit there, and
// sets it cold for the cold cases; it is always cleared again.
public class ExitsBatch : Batch
{
    private const int Width = 36, Height = 9, Land = 4, ZoneFrom = 22, ZoneTo = 25;
    private const float WarmSea = 20f;

    public override string Id => "spearfishing-exits";
    public override int SegmentCount => 2;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.tired-diver-heads-home", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.drafted-diver-keeps-catch", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.catch-survives-reload", Levels.Mechanical),
        new PlannedCase("spearfishing.cold-diver-heads-home", Levels.Mechanical),
        new PlannedCase("spearfishing.too-cold-no-trip", Levels.Mechanical),
        new PlannedCase("spearfishing.skilled-diver-sets-out", Levels.Mechanical),
        new PlannedCase("spearfishing.dive-cut-short-on-low-rest", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.dry-snorkel-tired-diver-heads-home", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.dry-snorkel-cold-diver-heads-home", Levels.Mechanical),
    };

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    // The shore the trip's periodic safety check measures to, so the case can ask the same question the check asks.
    private static readonly AccessTools.FieldRef<JobDriver_SeaTrip, IntVec3> NearestShore =
        AccessTools.FieldRefAccess<JobDriver_SeaTrip, IntVec3>("nearestShore"); // not translated

    private static void SetSea(BatchContext ctx, float? temperature)
    {
        TestTemperature.SetValue(null, temperature);
        ctx.Setup(temperature == null ? "Developer cleared Waves' test temperature" : $"Developer set Waves' test temperature (the sea) to {temperature:0.#} C");
    }

    private static int FishIn(Pawn pawn) =>
        pawn.inventory.innerContainer.Where(t => t.def == SpearfishingDefOf.Spearfishing_RawFish).Sum(t => t.stackCount);

    private static bool InDeepWater(Pawn pawn) => pawn.Spawned && pawn.Position.GetTerrain(pawn.Map) == TerrainDefOf.WaterOceanDeep;

    private static bool OnDryLand(Pawn pawn) => pawn.Spawned && SpearfishingUtility.IsDryLand(pawn.Map, pawn.Position);

    // Out on a trip in deep water, diving rather than heading home.
    private static bool AtSea(Pawn pawn, int minFish = 0) =>
        pawn.jobs.curDriver is JobDriver_DiveTrip d && !d.HeadingHome && d.FishOnStringer >= minFish && InDeepWater(pawn) &&
        d.Zone != null && d.Zone.ContainsCell(pawn.Position);

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        if (index == 1)
        {
            foreach (var wait in Reloaded(ctx)) yield return wait;
            yield break;
        }

        var map = ctx.Map;
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; Odyssey active {ModsConfig.OdysseyActive}; " +
                  $"outdoor temperature {map.mapTemperature.OutdoorTemp:0.#} C");
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked);
            yield break;
        }
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        int walls = 0;
        foreach (var c in area.Cells.Where(c => c.x == area.minX || c.x == area.maxX || c.z == area.minZ || c.z == area.maxZ))
        {
            Kit.Place(ctx, ThingDefOf.Wall, c, Rot4.North, ThingDefOf.Steel, quiet: true);
            walls++;
        }
        var inside = area.ContractedBy(1);
        var land = inside.Cells.Where(c => c.x - inside.minX < Land).ToList();
        var sea = inside.Cells.Where(c => c.x - inside.minX >= Land).ToList();
        foreach (var c in sea) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        var zoneCells = sea.Where(c => c.x - inside.minX >= ZoneFrom && c.x - inside.minX <= ZoneTo).ToList();
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(zoneCells);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        var stockpile = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(stockpile);
        foreach (var c in land.Where(c => c.x == inside.minX)) stockpile.AddCell(c);
        ctx.Setup($"Developer walled {area} with {walls} steel walls, painted {sea.Count} cells of WaterOceanDeep beside {land.Count} land cells, " +
                  $"zoned {zone?.Cells.Count ?? 0} of {zoneCells.Count} sea cells from {ZoneFrom} to {ZoneTo} cells out (x {zone?.Cells.Min(c => c.x)}..{zone?.Cells.Max(c => c.x)}), and made a {stockpile.Cells.Count}-cell stockpile on the land's outer column");

        var diver = Kit.Worker(ctx, new IntVec3(inside.minX + 2, 0, inside.CenterCell.z), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        diver.equipment.AddEquipment(spear);
        diver.inventory.DestroyAll();
        ctx.Setup($"Developer equipped {diver.LabelShort} with a normal pole spear and emptied their inventory");
        if (!Kit.Require(ctx, "spearfishing.tired-diver-heads-home",
                (zone != null && zone.Cells.Count > 0 && zone.WorthADive, "the zone covers some of the far sea and is worth a dive"),
                (diver.CanReach(zoneCells.Last(), PathEndMode.OnCell, Danger.Some), "the diver can swim to the zone"),
                (FitForFarSide(diver, zoneCells), "a fully rested diver can set out for the zone's far side")))
        {
            Kit.SkipRemaining(ctx, this, "the setup failed", CoverageReasons.Blocked);
            yield break;
        }

        try
        {
            SetSea(ctx, WarmSea);
            SkilledSetsOut(ctx, diver, zone);
            foreach (var wait in Tired(ctx, diver)) yield return wait;
            foreach (var wait in Drafted(ctx, diver, inside)) yield return wait;
            foreach (var wait in CutShort(ctx, diver)) yield return wait;
            foreach (var wait in DrySnorkel(ctx, diver)) yield return wait;

            // Save mid-trip with fish on the stringer.
            diver.needs.rest.CurLevelPercentage = 1f;
            diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
            ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority back to 1 and Rest to full");
            var out3 = Wait.Until(() => AtSea(diver, 1), 10000, HoldRested(diver));
            yield return out3;
            if (out3.TimedOut)
            {
                ctx.Begin("spearfishing.catch-survives-reload").Subject(diver).SetupFailed("the diver had no fish on the stringer at sea within 10,000 ticks");
                Kit.SkipRemaining(ctx, this, "no mid-trip catch to save", CoverageReasons.Blocked);
                yield break;
            }
            var driver = (JobDriver_DiveTrip)diver.jobs.curDriver;
            ctx.Remember("diver", diver.ThingID);
            ctx.Remember("stringer", driver.FishOnStringer.ToString(CultureInfo.InvariantCulture));
            ctx.Remember("fishBefore", Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish).ToString(CultureInfo.InvariantCulture));
            ctx.Setup($"Saving with {diver.LabelShort} at {diver.Position} on a trip with {driver.FishOnStringer} fish on the stringer");
        }
        finally
        {
            SetSea(ctx, null);
        }
        yield return Wait.Reload();
    }

    // Rest held full on the way out, so whichever zone cell the stock-biased pick lands on, the diver can afford it.
    private static System.Action HoldRested(Pawn diver) => () => diver.needs.rest.CurLevelPercentage = 1f;

    // Whether a fully rested diver can set out for the zone's farthest column with the shortest dive, so a change to the
    // dive rules shows up as this setup message rather than an outbound timeout.
    private static bool FitForFarSide(Pawn diver, List<IntVec3> zoneCells)
    {
        float before = diver.needs.rest.CurLevelPercentage;
        diver.needs.rest.CurLevelPercentage = 1f;
        IntVec3 far = zoneCells.OrderByDescending(c => c.x).First();
        bool fit = DiveSafety.FitToSetOut(diver, far, SpearfishingUtility.ShortestDiveCycleTicks(diver));
        diver.needs.rest.CurLevelPercentage = before;
        return fit;
    }

    private IEnumerable<Wait> Tired(BatchContext ctx, Pawn diver, string id = "spearfishing.tired-diver-heads-home")
    {
        // Not under the water: mid-dive the margin also covers the rest of the dive, which can be most of a full Rest bar.
        // Any stringer short of full will do: since ticket 25 a skill-10 dive often lands three or four fish (the gear case's
        // plain diver: 18 over 5 dives), so asking for room for two more left almost no surface time to catch, and the safety
        // check comes before a full stringer.
        var outbound = Wait.Until(() => AtSea(diver) && !((JobDriver_DiveTrip)diver.jobs.curDriver).Submerged &&
                                        ((JobDriver_DiveTrip)diver.jobs.curDriver).FishOnStringer < SpearfishingUtility.StringerCapacity(diver),
            8000, HoldRested(diver));
        yield return outbound;
        if (outbound.TimedOut)
        {
            ctx.Begin(id).Subject(diver).SetupFailed("the diver was not diving in the zone within 8,000 ticks");
            yield break;
        }
        var shore = SpearfishingUtility.ShoreCellNear(diver);
        float margin = DiveSafety.RestToReachShore(diver, shore);
        float distance = diver.Position.DistanceTo(shore);
        float setTo = margin + 0.03f;
        if (!Kit.Require(ctx, id,
                (shore.IsValid, "a shore is reachable"),
                (margin > 0.3f && setTo < 0.95f, $"the Rest margin {margin:0.000} is above the old fixed 0.3 and leaves room")))
            yield break;
        diver.needs.rest.CurLevel = setTo;
        ctx.Setup($"{diver.LabelShort} diving at {diver.Position}, {distance:0.0} cells from shore {shore}; the safety margin reads {margin:0.000} Rest; " +
                  $"developer lowered Rest to {setTo:0.000}");

        // Rest falls in steps (Waves' deep-water drain and vanilla's need interval), and the margin moves with the diver, so
        // the time from lowering Rest to the turn depends on when the margin is crossed. What the safety check promises is the
        // delay after that: the turn comes within one check interval of the tick the diver first has too little Rest.
        int lowered = ctx.Now, headedTick = -1, unsafeTick = -1;
        float restAtTurn = -1f, minRest = setTo, restAshore = -1f, restAtUnsafe = -1f, marginAtUnsafe = -1f;
        DiveSafety.Exit exit = DiveSafety.Exit.None;
        bool downed = false, knockedOut = false;
        var home = Wait.Until(() => diver.jobs.curDriver is not JobDriver_DiveTrip && OnDryLand(diver), 8000, () =>
        {
            float rest = diver.needs.rest.CurLevel;
            if (rest < minRest) minRest = rest;
            downed |= diver.Downed;
            knockedOut |= diver.health.hediffSet.HasHediff(HediffDefOf.Anesthetic);
            // The margin is not monotonic (it changes between the surface and a dive, and when a dive is cut), so a shortfall
            // that clears before the next check is not a missed exit: the delay runs from the start of the last unbroken one.
            if (headedTick < 0 && diver.jobs.curDriver is JobDriver_DiveTrip u && !u.HeadingHome)
            {
                IntVec3 checkShore = NearestShore(u).IsValid ? NearestShore(u) : SpearfishingUtility.ShoreCellNear(diver);
                if (DiveSafety.MustHeadHome(diver, checkShore) != DiveSafety.Exit.Tired) unsafeTick = -1;
                else if (unsafeTick < 0)
                {
                    unsafeTick = ctx.Now;
                    restAtUnsafe = rest;
                    marginAtUnsafe = DiveSafety.RestToReachShore(diver, checkShore);
                }
            }
            if (headedTick < 0 && diver.jobs.curDriver is JobDriver_DiveTrip d && d.HeadingHome)
            {
                headedTick = ctx.Now;
                restAtTurn = rest;
                exit = d.SafetyExit;
                // Turned on the very tick Rest fell short, before this reading could see it.
                if (unsafeTick < 0) unsafeTick = headedTick;
            }
            if (restAshore < 0f && OnDryLand(diver)) restAshore = rest;
        });
        yield return home;
        // The wait ends on the tick the diver steps ashore, before its per-tick reading.
        if (restAshore < 0f && OnDryLand(diver)) restAshore = diver.needs.rest.CurLevel;

        // One tick of slack: the reading and the check can fall either side of the Rest step within a tick.
        int turnBound = DiveRules.SafetyCheckTicks + 1;
        int turnDelay = headedTick < 0 || unsafeTick < 0 ? -1 : headedTick - unsafeTick;
        ctx.Begin(id).Subject(diver)
            .Expect("headedHome", true).Expect("exit", "Tired").Expect("ticksFromShortOfRestToTurn", $"0 to {turnBound}")
            .Expect("reachedShore", true).Expect("downed", false).Expect("knockedOut", false).Expect("restAshore", "> 0.01")
            .Observe("margin", margin.ToString("0.000")).Observe("distanceToShore", distance.ToString("0.0"))
            .Observe("headedHome", headedTick >= 0).Observe("exit", exit.ToString())
            .Observe("ticksFromShortOfRestToTurn", turnDelay).Observe("ticksFromLoweredToShortOfRest", unsafeTick < 0 ? -1 : unsafeTick - lowered)
            .Observe("ticksToTurn", headedTick < 0 ? -1 : headedTick - lowered)
            .Observe("restWhenShort", restAtUnsafe.ToString("0.000")).Observe("marginWhenShort", marginAtUnsafe.ToString("0.000"))
            .Observe("restAtTurn", restAtTurn.ToString("0.000")).Observe("minRest", minRest.ToString("0.000"))
            .Observe("reachedShore", !home.TimedOut).Observe("ticksToShore", ctx.Now - lowered).Observe("restAshore", restAshore.ToString("0.000"))
            .Observe("downed", downed).Observe("knockedOut", knockedOut)
            .Check(headedTick >= 0 && exit == DiveSafety.Exit.Tired && turnDelay >= 0 && turnDelay <= turnBound && !home.TimedOut &&
                   !downed && !knockedOut && restAshore > 0.01f,
                "the diver did not turn home for Rest promptly, or did not reach shore on their feet");
    }

    // Gear tiers ticket 04: a diver in the dry snorkel rests a quarter less at the surface (surface rest factor 0.75), and the
    // safety exits count that shorter rest, so they must still turn home in time for Rest and for cold. The Rest case is the
    // tired case again with the snorkel on; the cold case turns the warm sea cold mid-trip, as the reloaded cold case does.
    // The snorkel comes off again afterwards, so the save and the cases after the reload keep their no-gear diver.
    private IEnumerable<Wait> DrySnorkel(BatchContext ctx, Pawn diver)
    {
        const string coldId = "spearfishing.dry-snorkel-cold-diver-heads-home";
        var snorkel = (Apparel)ThingMaker.MakeThing(DrySnorkelDefOf.Spearfishing_DrySnorkel);
        diver.apparel.Wear(snorkel, dropReplacedApparel: false, locked: true);
        diver.needs.rest.CurLevelPercentage = 1f;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
        float factor = SpearfishingUtility.SurfaceRestFactor(diver);
        ctx.Setup($"Developer put a dry snorkel on {diver.LabelShort} (surface rest factor {factor:0.00}), set Rest to full and Spearfishing priority to 1");
        try
        {
            if (!Kit.Require(ctx, "spearfishing.dry-snorkel-tired-diver-heads-home",
                    (diver.apparel.Contains(snorkel), "the diver wears the dry snorkel"),
                    (Kit.Near(factor, 0.75f, 0.001f), "the surface rest factor reads 0.75")))
            {
                ctx.Begin(coldId).Subject(diver).SetupFailed("the diver does not wear the dry snorkel, or its surface rest factor is not 0.75");
                yield break;
            }
            foreach (var wait in Tired(ctx, diver, "spearfishing.dry-snorkel-tired-diver-heads-home")) yield return wait;

            diver.needs.rest.CurLevelPercentage = 1f;
            ctx.Setup($"Developer restored {diver.LabelShort}'s Rest to full");
            var outbound = Wait.Until(() => AtSea(diver), 10000, HoldRested(diver));
            yield return outbound;
            if (outbound.TimedOut)
            {
                ctx.Begin(coldId).Subject(diver).SetupFailed("the diver in the dry snorkel was not diving in the zone within 10,000 ticks");
                yield break;
            }
            float limit = WavesBridge.WaterColdLimit(diver);
            float cold = limit - DiveRules.WaterColdMargin - 3f;
            SetSea(ctx, cold);
            ctx.Setup($"{diver.LabelShort}'s water cold limit reads {limit:0.#} C; the sea is now {cold:0.#} C; developer holds Rest full");
            int turned = ctx.Now, headedTick = -1;
            DiveSafety.Exit exit = DiveSafety.Exit.None;
            bool downed = false;
            var home = Wait.Until(() => diver.jobs.curDriver is not JobDriver_DiveTrip && OnDryLand(diver), 6000, Kit.All(HoldRested(diver), () =>
            {
                downed |= diver.Downed;
                if (headedTick < 0 && diver.jobs.curDriver is JobDriver_DiveTrip d && d.HeadingHome)
                {
                    headedTick = ctx.Now;
                    exit = d.SafetyExit;
                }
            }));
            yield return home;
            float chill = diver.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia)?.Severity ?? 0f;
            ctx.Begin(coldId).Subject(diver)
                .Expect("surfaceRestFactor", "0.75").Expect("exit", "Cold").Expect("ticksToTurn", $"<= {DiveRules.SafetyCheckTicks * 2}")
                .Expect("reachedShore", true).Expect("downed", false).Expect("hypothermia", "< 0.35 (serious)")
                .Observe("surfaceRestFactor", factor.ToString("0.00")).Observe("exit", exit.ToString())
                .Observe("ticksToTurn", headedTick < 0 ? -1 : headedTick - turned).Observe("reachedShore", !home.TimedOut)
                .Observe("downed", downed).Observe("hypothermia", chill.ToString("0.000"))
                .Check(exit == DiveSafety.Exit.Cold && headedTick >= 0 && headedTick - turned <= DiveRules.SafetyCheckTicks * 2 && !home.TimedOut &&
                       !downed && chill < 0.35f,
                    "the diver in the dry snorkel did not turn home promptly when the sea turned cold, or did not get home on their feet");
        }
        finally
        {
            SetSea(ctx, WarmSea);
            var h = diver.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia);
            if (h != null) diver.health.RemoveHediff(h);
            diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
            if (diver.apparel.Contains(snorkel))
            {
                diver.apparel.Unlock(snorkel);
                diver.apparel.Remove(snorkel);
            }
            snorkel.Destroy();
            diver.needs.rest.CurLevelPercentage = 1f;
            ctx.Setup($"Developer removed {diver.LabelShort}'s dry snorkel and hypothermia, set Spearfishing priority to 0 and Rest to full");
        }
    }

    private static float RestLossPerTick(Pawn pawn) => WavesBridge.DeepWaterRestDrainPerTick(pawn) + pawn.needs.rest.RestFallPerTick;

    // Ticket 25: setting out asks for the Rest of the shortest dive at any skill, so a skill-20 diver sets out for a spot
    // a skill-0 diver sets out for. Before, it asked for a whole dive at the diver's skill, so skill shrank the reach.
    private static void SkilledSetsOut(BatchContext ctx, Pawn diver, Zone_Spearfishing zone)
    {
        const string id = "spearfishing.skilled-diver-sets-out";
        var melee = diver.skills.GetSkill(SkillDefOf.Melee);
        int levelBefore = melee.Level;
        // The zone cell nearest shore, so the spot is within reach of a full Rest bar.
        IntVec3 spot = zone.Cells.OrderBy(c => SpearfishingUtility.DistanceToShoreSquared(diver.Map, c)).First();
        float cells = UnityEngine.Mathf.Sqrt(SpearfishingUtility.DistanceToShoreSquared(diver.Map, spot));
        float swim = DiveRules.TicksToShore(cells, DiveSafety.TicksPerSwimCell(diver));
        float loss = RestLossPerTick(diver);
        float success = diver.GetStatValue(DiveGearDefOf.Spearfishing_DiveSuccess);
        int shortestCycle = DiveRules.DiveCycleTicks(DiveRules.ShortestDiveTicks(success), SpearfishingUtility.SurfaceRestFactor(diver));
        int oldCycleAt20 = DiveRules.DiveCycleTicks(DiveRules.DiveTicksFor(20, success), SpearfishingUtility.SurfaceRestFactor(diver));
        float needNow = DiveRules.RestToReachShore(loss, swim, swim + shortestCycle);
        float needOldAt20 = DiveRules.RestToReachShore(loss, swim, swim + oldCycleAt20);
        float rest = UnityEngine.Mathf.Max(DiveRules.MinRestToStart, UnityEngine.Mathf.Min(1f, needNow + 0.03f));
        if (!Kit.Require(ctx, id,
                (needNow + 0.03f <= 1f, $"the nearest zone cell needs {needNow:0.000} Rest for the shortest dive, so a full bar reaches it"),
                (rest < needOldAt20, $"the Rest set, {rest:0.000}, is below the {needOldAt20:0.000} a whole skill-20 dive needed before ticket 25")))
            return;
        bool setsOutAt0, setsOutAt20, fitAt0, fitAt20;
        try
        {
            diver.needs.rest.CurLevel = rest;
            melee.Level = 0;
            fitAt0 = DiveSafety.FitToSetOut(diver, spot, SpearfishingUtility.ShortestDiveCycleTicks(diver));
            setsOutAt0 = SpearfishingUtility.FirstSpot(diver, (p, z) => spot).IsValid;
            melee.Level = 20;
            fitAt20 = DiveSafety.FitToSetOut(diver, spot, SpearfishingUtility.ShortestDiveCycleTicks(diver));
            setsOutAt20 = SpearfishingUtility.FirstSpot(diver, (p, z) => spot).IsValid;
        }
        finally
        {
            melee.Level = levelBefore;
            diver.needs.rest.CurLevel = 1f;
        }
        ctx.Setup($"Developer set {diver.LabelShort}'s Rest to {rest:0.000} and asked for a trip to {spot}, {cells:0.0} cells out, at Melee 0 and at Melee 20, " +
                  $"then put Melee back to {levelBefore} and Rest to full");
        ctx.Begin(id).Subject(diver)
            .Expect("setsOutAtSkill0", true).Expect("setsOutAtSkill20", true)
            .Expect("restSet", $"< {needOldAt20:0.000} (a whole skill-20 dive, the check before ticket 25)")
            .Observe("cellsOut", cells.ToString("0.0")).Observe("restLossPerTick", loss.ToString("0.000000"))
            .Observe("ticksPerSwimCell", DiveSafety.TicksPerSwimCell(diver).ToString("0.0"))
            .Observe("restSet", rest.ToString("0.000")).Observe("restNeededNow", needNow.ToString("0.000"))
            .Observe("restNeededBeforeAtSkill20", needOldAt20.ToString("0.000"))
            .Observe("fitAtSkill0", fitAt0).Observe("fitAtSkill20", fitAt20)
            .Observe("setsOutAtSkill0", setsOutAt0).Observe("setsOutAtSkill20", setsOutAt20)
            .Check(setsOutAt0 && setsOutAt20 && fitAt0 && fitAt20 && rest < needOldAt20,
                "a skill-20 diver did not set out for a spot a skill-0 diver sets out for");
    }

    // Ticket 25: with the Rest for more than the shortest dive but not a whole one, the next dive is cut short and the
    // diver then swims home on their feet.
    private IEnumerable<Wait> CutShort(BatchContext ctx, Pawn diver)
    {
        const string id = "spearfishing.dive-cut-short-on-low-rest";
        var melee = diver.skills.GetSkill(SkillDefOf.Melee);
        int levelBefore = melee.Level;
        // Melee 0 while waiting: a Melee 10 dive often fills the stringer, and then the diver heads home with no rest at the
        // surface to catch. Melee goes to 10 in the last ticks of the rest, before the next dive reads it.
        melee.Level = 0;
        melee.xpSinceLastLevel = 0f;
        diver.needs.rest.CurLevelPercentage = 1f;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
        ctx.Setup($"Developer set {diver.LabelShort}'s Melee to 0, Rest to full and Spearfishing priority to 1");
        try
        {
            // The last ticks of a rest at the surface, with room on the stringer.
            var surfacing = Wait.Until(() => diver.jobs.curDriver is JobDriver_DiveTrip d && AtSea(diver) && d.AtDiveSpot && !d.Submerged &&
                                             d.ticksLeftThisToil <= 30 && d.FishOnStringer < SpearfishingUtility.StringerCapacity(diver) - 1,
                12000, () => { if (diver.needs.rest.CurLevel < 0.95f) diver.needs.rest.CurLevel = 1f; });
            yield return surfacing;
            if (surfacing.TimedOut)
            {
                ctx.Begin(id).Subject(diver).SetupFailed("the diver was not resting at the surface in the zone within 12,000 ticks");
                yield break;
            }
            melee.Level = 10;
            melee.xpSinceLastLevel = 0f;
            ctx.Setup($"Developer set {diver.LabelShort}'s Melee to 10 before the next dive");
            var driver = (JobDriver_DiveTrip)diver.jobs.curDriver;
            var shore = SpearfishingUtility.ShoreCellNear(diver);
            float swim = DiveSafety.TicksToShore(diver, shore);
            float loss = RestLossPerTick(diver);
            float success = diver.GetStatValue(DiveGearDefOf.Spearfishing_DiveSuccess);
            int shortest = DiveRules.ShortestDiveTicks(success), full = DiveRules.DiveTicksFor(10, success);
            float needShortest = DiveRules.RestToReachShore(loss, swim, DiveRules.DiveCycleTicks(shortest, SpearfishingUtility.SurfaceRestFactor(diver)));
            float needFull = DiveRules.RestToReachShore(loss, swim, DiveRules.DiveCycleTicks(full, SpearfishingUtility.SurfaceRestFactor(diver)));
            // Halfway between the two when the dive starts, plus what the rest of the surface costs.
            float atDive = (needShortest + needFull) / 2f;
            float setTo = atDive + loss * driver.ticksLeftThisToil;
            if (!Kit.Require(ctx, id,
                    (shore.IsValid, "a shore is reachable"),
                    (full > shortest, $"a whole Melee 10 dive ({full} ticks) is longer than the shortest ({shortest})"),
                    (setTo <= 1f, $"the Rest to set, {setTo:0.000}, fits in the bar")))
                yield break;
            diver.needs.rest.CurLevel = setTo;
            ctx.Setup($"{diver.LabelShort} at the surface at {diver.Position}, {diver.Position.DistanceTo(shore):0.0} cells from shore; a shortest dive needs " +
                      $"{needShortest:0.000} Rest and a whole one {needFull:0.000}; developer set Rest to {setTo:0.000} and stopped topping it up");

            int diveTicks = -1, headedTick = -1;
            float restAtDive = -1f, restAshore = -1f, minRest = setTo;
            DiveSafety.Exit exit = DiveSafety.Exit.None;
            bool downed = false;
            var home = Wait.Until(() => diver.jobs.curDriver is not JobDriver_DiveTrip && OnDryLand(diver), 10000, () =>
            {
                float rest = diver.needs.rest.CurLevel;
                if (rest < minRest) minRest = rest;
                downed |= diver.Downed;
                if (diver.jobs.curDriver is JobDriver_DiveTrip d)
                {
                    if (diveTicks < 0 && d.Submerged)
                    {
                        diveTicks = d.DiveTicks;
                        restAtDive = rest;
                    }
                    if (headedTick < 0 && d.HeadingHome)
                    {
                        headedTick = ctx.Now;
                        exit = d.SafetyExit;
                    }
                }
                if (restAshore < 0f && OnDryLand(diver)) restAshore = rest;
            });
            yield return home;
            if (restAshore < 0f && OnDryLand(diver)) restAshore = diver.needs.rest.CurLevel;
            ctx.Begin(id).Subject(diver)
                .Expect("diveTicks", $"{shortest} to {full - 1}").Expect("reachedShore", true).Expect("downed", false).Expect("restAshore", "> 0.01")
                .Observe("shortestDive", shortest).Observe("wholeDive", full).Observe("diveTicks", diveTicks)
                .Observe("restAtDive", restAtDive.ToString("0.000")).Observe("headedHome", headedTick >= 0).Observe("exit", exit.ToString())
                .Observe("minRest", minRest.ToString("0.000")).Observe("reachedShore", !home.TimedOut)
                .Observe("restAshore", restAshore.ToString("0.000")).Observe("downed", downed)
                .Check(diveTicks >= shortest && diveTicks < full && !home.TimedOut && !downed && restAshore > 0.01f,
                    "the dive was not cut short to the Rest left, or the diver did not get home on their feet");
        }
        finally
        {
            melee.Level = levelBefore;
            diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
            diver.needs.rest.CurLevelPercentage = 1f;
            ctx.Setup($"Developer put {diver.LabelShort}'s Melee back to {levelBefore}, Spearfishing priority to 0 and Rest to full");
        }
    }

    private IEnumerable<Wait> Drafted(BatchContext ctx, Pawn diver, CellRect inside)
    {
        const string id = "spearfishing.drafted-diver-keeps-catch";
        var map = ctx.Map;
        diver.needs.rest.CurLevelPercentage = 1f;
        ctx.Setup($"Developer restored {diver.LabelShort}'s Rest to full");
        var outbound = Wait.Until(() => AtSea(diver, 1), 10000, HoldRested(diver));
        yield return outbound;
        if (outbound.TimedOut)
        {
            ctx.Begin(id).Subject(diver).SetupFailed("the diver had no fish on the stringer at sea within 10,000 ticks");
            yield break;
        }
        int onStringer = ((JobDriver_DiveTrip)diver.jobs.curDriver).FishOnStringer;
        int fishBefore = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);
        var at = diver.Position;
        diver.drafter.Drafted = true;
        bool tripEnded = diver.jobs.curDriver is not JobDriver_DiveTrip;
        int carriedOnDraft = FishIn(diver);
        var dest = new IntVec3(inside.minX + 2, 0, inside.CenterCell.z);
        diver.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, dest), JobTag.Misc);
        ctx.Setup($"Developer drafted {diver.LabelShort} at {at} with {onStringer} fish on the stringer and ordered them to {dest} on land");

        bool downed = false;
        var ashore = Wait.Until(() => diver.Position == dest, 5000, Kit.All(Kit.KeepRested(diver), () => downed |= diver.Downed));
        yield return ashore;
        int carriedAshore = FishIn(diver);
        int countAshore = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);

        // Free again: vanilla's unload job should take the catch to the stockpile.
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        diver.drafter.Drafted = false;
        ctx.Setup($"Developer undrafted {diver.LabelShort} and set their Spearfishing priority to 0");
        var unload = Wait.Until(() => FishIn(diver) == 0 && diver.carryTracker.CarriedThing == null, 4000, Kit.KeepRested(diver));
        yield return unload;
        var fish = map.listerThings.ThingsOfDef(SpearfishingDefOf.Spearfishing_RawFish).Where(t => t.Spawned).ToList();
        int stored = fish.Where(t => t.IsInAnyStorage()).Sum(t => t.stackCount);
        int onDryLand = fish.Where(t => SpearfishingUtility.IsDryLand(map, t.Position)).Sum(t => t.stackCount);

        ctx.Begin(id).Subject(diver)
            .Expect("tripEndedOnDraft", true).Expect("carriedOnDraft", onStringer).Expect("reachedShore", true).Expect("downed", false)
            .Expect("carriedAshore", onStringer).Expect("fishOnMap", fishBefore + onStringer).Expect("unloaded", true).Expect("onDryLand", fishBefore + onStringer)
            .Observe("onStringer", onStringer).Observe("tripEndedOnDraft", tripEnded).Observe("carriedOnDraft", carriedOnDraft)
            .Observe("reachedShore", !ashore.TimedOut).Observe("downed", downed).Observe("carriedAshore", carriedAshore)
            .Observe("fishOnMap", countAshore).Observe("unloaded", !unload.TimedOut).Observe("stored", stored).Observe("onDryLand", onDryLand)
            .Check(tripEnded && carriedOnDraft == onStringer && !ashore.TimedOut && !downed && carriedAshore == onStringer &&
                   countAshore == fishBefore + onStringer && !unload.TimedOut && onDryLand == fishBefore + onStringer,
                "the drafted diver lost the catch, or it did not come ashore with them");
    }

    private IEnumerable<Wait> Reloaded(BatchContext ctx)
    {
        // The first segment ended early and already settled every case.
        if (ctx.Recall("stringer") == null) yield break;
        var map = ctx.Map;
        var diver = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.ThingID == ctx.Recall("diver"));
        int saved = int.Parse(ctx.Recall("stringer") ?? "-1", CultureInfo.InvariantCulture);
        int fishBefore = int.Parse(ctx.Recall("fishBefore") ?? "-1", CultureInfo.InvariantCulture);
        var driver = diver?.jobs.curDriver as JobDriver_DiveTrip;
        ctx.Begin("spearfishing.catch-survives-reload").Subject(diver)
            .Expect("onTrip", true).Expect("onStringer", saved)
            .Observe("diverFound", diver != null).Observe("onTrip", driver != null).Observe("onStringer", driver?.FishOnStringer ?? -1)
            .Observe("job", diver?.CurJobDef?.defName ?? "none")
            .Check(driver != null && driver.FishOnStringer == saved && saved >= 1, "the trip or its catch did not survive save and load");
        if (diver == null || driver == null) yield break;

        // The sea turns cold mid-trip.
        var giver = (WorkGiver_Spearfish)DefDatabase<WorkGiverDef>.GetNamed("Spearfishing_Spearfish").Worker;
        float limit = WavesBridge.WaterColdLimit(diver);
        float cold = limit - DiveRules.WaterColdMargin - 3f;
        try
        {
            SetSea(ctx, cold);
            // Rest is held full: mid-dive the Rest margin covers the rest of a long dive, so a diver at half Rest would
            // turn home tired before the cold check is seen.
            diver.needs.rest.CurLevelPercentage = 1f;
            ctx.Setup($"{diver.LabelShort}'s water cold limit reads {limit:0.#} C; the sea is now {cold:0.#} C; developer holds Rest full");
            int turned = ctx.Now, headedTick = -1;
            DiveSafety.Exit exit = DiveSafety.Exit.None;
            bool downed = false;
            var home = Wait.Until(() => diver.jobs.curDriver is not JobDriver_DiveTrip && OnDryLand(diver), 6000, Kit.All(() => diver.needs.rest.CurLevelPercentage = 1f, () =>
            {
                downed |= diver.Downed;
                if (headedTick < 0 && diver.jobs.curDriver is JobDriver_DiveTrip d && d.HeadingHome)
                {
                    headedTick = ctx.Now;
                    exit = d.SafetyExit;
                }
            }));
            yield return home;
            int fishAfter = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);
            float chill = diver.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia)?.Severity ?? 0f;
            ctx.Begin("spearfishing.cold-diver-heads-home").Subject(diver)
                .Expect("exit", "Cold").Expect("ticksToTurn", $"<= {DiveRules.SafetyCheckTicks * 2}").Expect("reachedShore", true)
                .Expect("catchAshore", $">= {fishBefore + saved}").Expect("hypothermia", "< 0.35 (serious)")
                .Observe("exit", exit.ToString()).Observe("ticksToTurn", headedTick < 0 ? -1 : headedTick - turned)
                .Observe("reachedShore", !home.TimedOut).Observe("downed", downed).Observe("catchAshore", fishAfter).Observe("hypothermia", chill.ToString("0.000"))
                .Check(exit == DiveSafety.Exit.Cold && headedTick >= 0 && headedTick - turned <= DiveRules.SafetyCheckTicks * 2 && !home.TimedOut &&
                       !downed && fishAfter >= fishBefore + saved && chill < 0.35f,
                    "the diver did not turn home promptly when the sea turned cold, or lost the catch");

            var h = diver.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia);
            if (h != null) diver.health.RemoveHediff(h);
            diver.needs.rest.CurLevelPercentage = 1f;
            bool offered = !giver.ShouldSkip(diver) && giver.NonScanJob(diver) != null;
            ctx.Setup($"Developer removed {diver.LabelShort}'s hypothermia and restored Rest; the sea stays at {cold:0.#} C");
            int tripTicks = 0;
            yield return Wait.Ticks(2500, Kit.All(Kit.KeepRested(diver), () => { if (diver.jobs.curDriver is JobDriver_DiveTrip) tripTicks++; }));
            SetSea(ctx, WarmSea);
            // Rest is topped up again so the warm offer tests the sea, not Rest drained ashore against a long dive cycle.
            diver.needs.rest.CurLevelPercentage = 1f;
            // The spot pick is random and a far pick can miss the Rest check; in play the work giver is asked again on the
            // next scan, so a few asks stand for that.
            bool offeredWarm = false;
            for (int ask = 0; ask < 5 && !offeredWarm; ask++)
                offeredWarm = !giver.ShouldSkip(diver) && giver.NonScanJob(diver) != null;
            var warmZone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
            IntVec3 warmSpot = warmZone == null ? IntVec3.Invalid : warmZone.PickDiveSpot();
            ctx.Begin("spearfishing.too-cold-no-trip").Subject(diver)
                .Expect("giverOffersJob", false).Expect("ticksOnTrip", 0).Expect("offeredWhenWarm", true)
                .Observe("giverOffersJob", offered).Observe("ticksOnTrip", tripTicks).Observe("offeredWhenWarm", offeredWarm)
                .Observe("spearfishingPriority", diver.workSettings.GetPriority(SpearfishingDefOf.Spearfishing))
                .Observe("warmCanStartTrip", SpearfishingUtility.CanStartTrip(diver)).Observe("warmZoneWorthADive", warmZone?.WorthADive ?? false)
                .Observe("warmSpot", warmSpot.ToString())
                .Observe("warmFitToSetOut", warmSpot.IsValid && DiveSafety.FitToSetOut(diver, warmSpot, SpearfishingUtility.ShortestDiveCycleTicks(diver)))
                .Observe("hypothermia", (diver.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia)?.Severity ?? 0f).ToString("0.000"))
                .Check(!offered && tripTicks == 0 && offeredWarm, "a trip was offered in water too cold for the diver, or none when warm");
        }
        finally
        {
            SetSea(ctx, null);
        }
    }
}
