using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: tickets 21 and 25. Dives of any length keep one catch roll per CatchRollCycleTicks of dive and surface,
// so catch rolls per hour at the spot are the same at every skill, and fish per hour moves with skill only through the
// catch chance's skill factor. Fish per hour at the spot is expected at the analytic rate: catch rolls per spot hour times
// DiveRules.CatchChance for the window's skill and gear on full water, times the difficulty's fishing yield factor. Ticket
// 25's Comments record the runs against the old measured baseline (4.35 per spot hour at Melee 10, run 20261116-000451).
//
// Mechanical setup: a large painted strip of WaterOceanDeep beside land, all zoned. The fish stock belongs to the whole body
// of water (ADR 0013) and the catch chance scales with it, so the developer holds it full every tick: this batch measures
// skill and gear, not the stock. Six divers with normal pole spears share it, to cut the noise of the catch rolls. Rest is held
// full, hypothermia removed and the Melee and Shooting levels pinned every tick, so the safety exits never cut a trip short and
// every roll is at the window's skill. Each window after the first starts on a freshly painted zone.
// Fish per hour is fish onto stringers divided by ticks on a spearfishing trip, swims out and home included; per hour at
// the spot it is divided by ticks under the water or resting at the surface.
//
// Gear tiers ticket 04: two more windows, Melee 0 and Melee 20 again with every diver in the dry snorkel (surface rest factor
// 0.75). Catch rolls stay one per CatchRollTicks under the water, so rolls per spot hour rise to TicksPerHour /
// (CatchRollTicks x (1 + 0.375)), about 11.36 against 10.42, and fish per spot hour rise by the same 1.5 / 1.375 (about 1.09)
// at each skill: more dives, not a better roll.
//
// Fish balance ticket 04: two work-day windows at skill 10. With the first-release gear (normal pole spear, no mask, no other
// gear) a diver lands about 15 fish per 8 hours of trips (DiveRules.BaseChanceScale is tuned to it); with the best gear on
// this branch (normal pneumatic speargun at Shooting 10, low-volume mask, rebreather, long carbon fins, thermal wetsuit, foam
// buoy) about 45. The ticket's Comments hold the arithmetic: per trip hour = stringer / (trip overhead + stringer / rate at
// the spot), with this layout's overhead of about 940 ticks a trip measured in run 20261116-000451.
public class CatchRateBatch : Batch
{
    private const int Land = 4, Width = 29, Height = 24, Divers = 6;
    // 60,000 ticks per skill window, not 30,000: a skill-0 window with three divers landed only about 55 fish, so at 30,000 one
    // run in about a dozen fell below the 25% band by chance (run 20261116-022751). Fish balance ticket 04 cut the chance by the
    // base chance scale and doubled the divers, so a skill-0 window lands about 110. The rates are per tick, so the window's
    // length changes only the noise. The work-day windows at skill 10 land well over 100 fish in 30,000 ticks.
    private const int WindowTicks = 60000, WorkDayWindowTicks = 30000;
    private const float Tolerance = 0.25f, RollTolerance = 0.05f;
    // Fish per 8 hours of trips at skill 10 on full water at fishing yield factor 1 (fish balance ticket 04).
    private const float StartingFishPerWorkDay = 15f, BestFishPerWorkDay = 45f, WorkDayHours = 8f;

    private enum Gear { Plain, DrySnorkel, Best }

    public override string Id => "spearfishing-catch-rate";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.catch-rate-holds", Levels.Mechanical),
        new PlannedCase("spearfishing.catch-rate-starting-gear-work-day", Levels.Mechanical),
        new PlannedCase("spearfishing.catch-rate-holds-dry-snorkel", Levels.Mechanical),
        new PlannedCase("spearfishing.catch-rate-best-gear-work-day", Levels.Mechanical),
    };

    private struct Result
    {
        public int Skill;
        public Gear Gear;
        public float PerHour, PerSpotHour, RollsPerSpotHour, Stock;
        public int Fish, Rolls, TripTicks, SpotTicks, Trips;
        public float PerWorkDay => PerHour * WorkDayHours;
    }

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        const string id = "spearfishing.catch-rate-holds";
        var map = ctx.Map;
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        var land = area.Cells.Where(c => c.x - area.minX < Land).ToList();
        var sea = area.Cells.Where(c => c.x - area.minX >= Land).ToList();
        foreach (var c in sea) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        ctx.Setup($"Developer painted {sea.Count} cells of WaterOceanDeep in {area} beside {land.Count} land cells");
        var zone = PaintZone(ctx, sea);

        var divers = new List<Pawn>();
        for (int i = 0; i < Divers; i++)
        {
            var diver = Kit.Worker(ctx, new IntVec3(area.minX + 2, 0, area.minZ + 2 + i * 3), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
            Arm(diver, SpearfishingDefOf.Spearfishing_PoleSpear);
            divers.Add(diver);
        }
        float yieldFactor = Find.Storyteller.difficulty.fishingYieldFactor;
        ctx.Setup($"Developer equipped {Divers} divers with normal pole spears; Rest is held full, hypothermia removed and Melee and Shooting " +
                  $"pinned every tick; the difficulty's fishing yield factor is {yieldFactor:0.00}");
        if (!Kit.Require(ctx, id,
                (zone != null && zone.Cells.Count >= 400, "the spearfishing zone holds at least 400 cells of the strip"),
                (WavesBridge.SwimmingOn, "Waves swimming is on"),
                (divers.All(d => d.CanReach(zone.Cells.Last(), Verse.AI.PathEndMode.OnCell, Danger.Some)), "every diver can swim to the far side of the zone")))
            yield break;

        int skill = 0;
        int fish = 0, rolls = 0, tripTicks = 0, spotTicks = 0, trips = 0;
        var lastDriver = new JobDriver_DiveTrip[Divers];
        var lastStringer = new int[Divers];
        var lastRolls = new int[Divers];
        var fishStock = MapComponent_FishStock.For(map);
        void Hold()
        {
            fishStock.RefillAll();
            foreach (var d in divers)
            {
                // A killed pawn loses its trackers; the window's While then ends the case with the death as its reason.
                if (d.Dead) continue;
                if (d.needs?.rest != null) d.needs.rest.CurLevelPercentage = 1f;
                var cold = d.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia);
                if (cold != null) d.health.RemoveHediff(cold);
                foreach (var def in new[] { SkillDefOf.Melee, SkillDefOf.Shooting })
                {
                    var record = d.skills.GetSkill(def);
                    if (record.TotallyDisabled) continue;
                    record.Level = skill;
                    record.xpSinceLastLevel = 0f;
                }
            }
        }
        void Watch()
        {
            Hold();
            for (int i = 0; i < Divers; i++)
            {
                if (divers[i].jobs?.curDriver is not JobDriver_DiveTrip driver) continue;
                tripTicks++;
                if (driver.AtDiveSpot) spotTicks++;
                if (driver != lastDriver[i])
                {
                    lastDriver[i] = driver;
                    lastStringer[i] = 0;
                    lastRolls[i] = 0;
                    trips++;
                }
                if (driver.FishOnStringer > lastStringer[i])
                {
                    fish += driver.FishOnStringer - lastStringer[i];
                    lastStringer[i] = driver.FishOnStringer;
                }
                if (driver.CatchRolls > lastRolls[i])
                {
                    rolls += driver.CatchRolls - lastRolls[i];
                    lastRolls[i] = driver.CatchRolls;
                }
            }
        }

        var results = new List<Result>();
        var failedAt = new Dictionary<Gear, string>();
        string failed = null;
        float snorkelFactor = -1f, bestRestFactor = -1f, bestSuccess = -1f, bestPower = -1f, bestStringer = -1f;
        bool bestOnShooting = false;
        Gear worn = Gear.Plain;
        var windows = new[]
        {
            (0, Gear.Plain, WindowTicks), (20, Gear.Plain, WindowTicks), (10, Gear.Plain, WorkDayWindowTicks),
            (0, Gear.DrySnorkel, WindowTicks), (20, Gear.DrySnorkel, WindowTicks), (10, Gear.Best, WorkDayWindowTicks),
        };
        bool first = true;
        int stalksBefore = DiveVisuals.StalkPathsStarted;
        foreach (var (level, gear, ticks) in windows)
        {
            if (!first)
            {
                // A fresh zone for each window: delete the old one, let every trip end, repaint. The stock is held full throughout.
                zone.Delete();
                ctx.Setup("Developer deleted the spearfishing zone and waited for every trip to end");
                var ended = Wait.Until(() => divers.All(d => d.jobs?.curDriver is not JobDriver_DiveTrip), 6000, Hold);
                yield return ended;
                if (ended.TimedOut)
                {
                    failed = "the trips did not end within 6,000 ticks of deleting the zone";
                    break;
                }
                zone = PaintZone(ctx, sea);
                if (zone == null)
                {
                    failed = "the zone could not be painted again";
                    break;
                }
                if (gear != worn)
                {
                    Dress(ctx, divers, gear);
                    worn = gear;
                    if (gear == Gear.DrySnorkel) snorkelFactor = divers.Min(d => SpearfishingUtility.SurfaceRestFactor(d));
                    if (gear == Gear.Best)
                    {
                        bestRestFactor = divers.Min(d => SpearfishingUtility.SurfaceRestFactor(d));
                        bestSuccess = divers.Min(d => d.GetStatValue(DiveGearDefOf.Spearfishing_DiveSuccess));
                        bestPower = divers.Min(d => SpearfishingUtility.Spear(d)?.GetStatValue(SpearfishingDefOf.Spearfishing_DivePower) ?? 0f);
                        bestStringer = divers.Min(d => (float)SpearfishingUtility.StringerCapacity(d));
                        bestOnShooting = divers.All(d => SpearfishingUtility.Spear(d) is { } s && SpearfishingUtility.DiveSkill(s) == SkillDefOf.Shooting &&
                                                         !d.skills.GetSkill(SkillDefOf.Shooting).TotallyDisabled);
                    }
                }
            }
            first = false;
            skill = level;
            fish = rolls = tripTicks = spotTicks = trips = 0;
            System.Array.Clear(lastDriver, 0, Divers);
            ctx.Setup($"Developer pinned every diver's Melee and Shooting at {level} for a {ticks:N0}-tick window ({gear})");
            var window = Wait.Ticks(ticks, Watch);
            window.While(() => divers.FirstOrDefault(d => d.Dead || d.Downed) is { } lost
                ? $"{lost.LabelShort} was {(lost.Dead ? "killed" : "downed")} at {lost.PositionHeld} ({lost.health.hediffSet.hediffs.Select(h => h.LabelCap).ToCommaList()})" // not translated
                : null);
            yield return window;
            if (window.Problem != null)
            {
                failed = window.Problem;
                break;
            }
            float hours = DiveRules.TicksPerHour;
            results.Add(new Result
            {
                Skill = level, Gear = gear, Fish = fish, Rolls = rolls, TripTicks = tripTicks, SpotTicks = spotTicks, Trips = trips, Stock = zone.FishStockFraction,
                PerHour = tripTicks > 0 ? fish * hours / tripTicks : 0f, PerSpotHour = spotTicks > 0 ? fish * hours / spotTicks : 0f,
                RollsPerSpotHour = spotTicks > 0 ? rolls * hours / spotTicks : 0f,
            });
        }

        // Rolls per spot hour for a surface rest factor, and the chance of one roll on full water at the window's skill and gear.
        float RollsPerSpotHour(float restFactor) => DiveRules.TicksPerHour / (DiveRules.CatchRollTicks * (1f + DiveRules.SurfaceShare(restFactor)));
        float Chance(int level, float power, float success) => DiveRules.CatchChance(level, power, 1f, success, 1f, yieldFactor);
        const float PolePower = 0.6f;

        void Describe(CaseScope report, Result r, float expectSpot)
        {
            report.Expect($"fishPerSpotHourAtSkill{r.Skill}", $"{expectSpot:0.00} +/- {Tolerance:P0}")
                .Observe($"catchRollsPerSpotHourAtSkill{r.Skill}", r.RollsPerSpotHour.ToString("0.00"))
                .Observe($"fishPerSpotHourAtSkill{r.Skill}", r.PerSpotHour.ToString("0.00"))
                .Observe($"fishPerHourAtSkill{r.Skill}", r.PerHour.ToString("0.00"))
                .Observe($"fishPer8TripHoursAtSkill{r.Skill}", r.PerWorkDay.ToString("0.0"))
                .Observe($"fishPerRollAtSkill{r.Skill}", (r.Rolls > 0 ? (float)r.Fish / r.Rolls : 0f).ToString("0.000"))
                .Observe($"fishAtSkill{r.Skill}", r.Fish).Observe($"rollsAtSkill{r.Skill}", r.Rolls)
                .Observe($"tripTicksAtSkill{r.Skill}", r.TripTicks).Observe($"spotTicksAtSkill{r.Skill}", r.SpotTicks)
                .Observe($"tripsAtSkill{r.Skill}", r.Trips)
                .Observe($"overheadTicksPerTripAtSkill{r.Skill}", r.Trips > 0 ? (r.TripTicks - r.SpotTicks) / r.Trips : 0)
                .Observe($"stockFractionAtSkill{r.Skill}", r.Stock.ToString("0.00"));
        }
        bool Within(float observed, float expected, float tolerance) => System.Math.Abs(observed - expected) <= expected * tolerance;

        // Without gear: rolls per spot hour at the base rest, and fish per spot hour at the analytic rate.
        float expectedRolls = RollsPerSpotHour(1f);
        var plainResults = results.Where(r => r.Gear == Gear.Plain && r.Skill != 10).ToList();
        // Ticket 39: this batch is the catch rate's one measurement. It runs with the dive visuals on, so its divers stalk shoals
        // under the water; the rolls holding here show that stalking leaves the rate alone (spearfishing.visuals-catch-rate-unchanged
        // used to measure it again on one trip).
        int stalks = DiveVisuals.StalkPathsStarted - stalksBefore;
        var report = ctx.Begin(id)
            .Expect("catchRollsPerSpotHour", $"{expectedRolls:0.00} +/- {RollTolerance:P0} at Melee 0 and Melee 20")
            .Expect("diveVisualsOn", true).Expect("stalkingPaths", "> 0")
            .Observe("fishingYieldFactor", yieldFactor.ToString("0.00"))
            .Observe("diveVisualsOn", DiveVisuals.On).Observe("stalkingPaths", stalks);
        bool pass = plainResults.Count == 2 && DiveVisuals.On && stalks > 0;
        foreach (var r in plainResults)
        {
            float expectSpot = expectedRolls * Chance(r.Skill, PolePower, 1f);
            Describe(report, r, expectSpot);
            pass &= r.Fish > 0 && Within(r.RollsPerSpotHour, expectedRolls, RollTolerance) && Within(r.PerSpotHour, expectSpot, Tolerance);
        }
        string plainFailed = plainResults.Count == 2 ? null : failed;
        if (plainFailed != null) report.Observe("setup", plainFailed);
        report.Check(pass, plainFailed ?? "catch rolls per hour at the spot, or fish per hour at the spot, moved beyond the tolerance at Melee 0 or Melee 20, " +
                                          "or the divers did not stalk shoals with the dive visuals on");

        // Fish balance ticket 04: a skill-10 diver with the first-release gear lands about 15 fish per 8 hours of trips.
        const string startId = "spearfishing.catch-rate-starting-gear-work-day";
        var start = results.FirstOrDefault(r => r.Gear == Gear.Plain && r.Skill == 10);
        bool haveStart = results.Any(r => r.Gear == Gear.Plain && r.Skill == 10);
        float expectStartDay = StartingFishPerWorkDay * yieldFactor;
        var startReport = ctx.Begin(startId)
            .Expect("fishPer8TripHours", $"{expectStartDay:0.0} +/- {Tolerance:P0} (normal pole spear, no mask, Melee 10, full water)")
            .Observe("fishingYieldFactor", yieldFactor.ToString("0.00"));
        bool startPass = haveStart;
        if (haveStart)
        {
            float expectSpot = expectedRolls * Chance(10, PolePower, 1f);
            Describe(startReport, start, expectSpot);
            startReport.Observe("fishPer8TripHours", start.PerWorkDay.ToString("0.0"));
            startPass &= Within(start.PerSpotHour, expectSpot, Tolerance) && Within(start.PerWorkDay, expectStartDay, Tolerance);
        }
        else startReport.Observe("setup", failed);
        startReport.Check(startPass, haveStart ? "fish per 8 hours of trips, or fish per hour at the spot, moved beyond the tolerance at Melee 10 with starting gear" : failed);

        // Gear tiers ticket 04: in the dry snorkel the rest after each dive is SurfaceShare(0.75) of it, so a dive cycle is
        // that much shorter and rolls and fish per spot hour rise by (1 + 0.5) / (1 + 0.375), with the chance per roll as before.
        const string snorkelId = "spearfishing.catch-rate-holds-dry-snorkel";
        float factor = snorkelFactor < 0f ? 0.75f : snorkelFactor;
        float expectedSnorkelRolls = RollsPerSpotHour(factor);
        var snorkelResults = results.Where(r => r.Gear == Gear.DrySnorkel).ToList();
        var snorkelReport = ctx.Begin(snorkelId)
            .Expect("surfaceRestFactor", "0.75")
            .Expect("catchRollsPerSpotHour", $"{expectedSnorkelRolls:0.00} +/- {RollTolerance:P0} at Melee 0 and Melee 20 (without gear {expectedRolls:0.00})")
            .Observe("surfaceRestFactor", snorkelFactor.ToString("0.00"));
        bool snorkelPass = snorkelResults.Count == 2 && Kit.Near(snorkelFactor, 0.75f, 0.001f);
        foreach (var r in snorkelResults)
        {
            float expectSpot = expectedSnorkelRolls * Chance(r.Skill, PolePower, 1f);
            Describe(snorkelReport, r, expectSpot);
            snorkelPass &= r.Fish > 0 && Within(r.RollsPerSpotHour, expectedSnorkelRolls, RollTolerance) && Within(r.PerSpotHour, expectSpot, Tolerance);
        }
        string snorkelFailed = snorkelResults.Count == 2 ? null : failed;
        if (snorkelFailed != null) snorkelReport.Observe("setup", snorkelFailed);
        snorkelReport.Check(snorkelPass, snorkelFailed ?? "in the dry snorkel, catch rolls per hour at the spot did not rise by the shorter rest, " +
                                                          "or fish per hour at the spot moved beyond the tolerance at Melee 0 or Melee 20");

        // Fish balance ticket 04: the best gear on this branch. The roll is BaseChanceScale x SkillFactor(10) x 1.15 x 1.35,
        // about 0.57; the rebreather's rest (0.6) gives about 12.02 rolls per spot hour; the foam buoy's stringer of 10 and the
        // fins' faster swim cut the trips' overhead per fish.
        const string bestId = "spearfishing.catch-rate-best-gear-work-day";
        var best = results.FirstOrDefault(r => r.Gear == Gear.Best);
        bool haveBest = results.Any(r => r.Gear == Gear.Best);
        float expectBestDay = BestFishPerWorkDay * yieldFactor;
        var bestReport = ctx.Begin(bestId)
            .Expect("divePower", "1.15").Expect("diveSuccess", "1.35").Expect("surfaceRestFactor", "0.60").Expect("stringerCapacity", "10")
            .Expect("diveSkill", "Shooting")
            .Expect("fishPer8TripHours", $"{expectBestDay:0.0} +/- {Tolerance:P0} (Shooting 10, full water)")
            .Observe("divePower", bestPower.ToString("0.00")).Observe("diveSuccess", bestSuccess.ToString("0.00"))
            .Observe("surfaceRestFactor", bestRestFactor.ToString("0.00")).Observe("stringerCapacity", bestStringer.ToString("0"))
            .Observe("diveSkillIsShooting", bestOnShooting).Observe("fishingYieldFactor", yieldFactor.ToString("0.00"));
        bool bestPass = haveBest && bestOnShooting && Kit.Near(bestPower, 1.15f, 0.001f) && Kit.Near(bestSuccess, 1.35f, 0.001f) &&
                        Kit.Near(bestRestFactor, 0.6f, 0.001f) && Kit.Near(bestStringer, 10f, 0.001f);
        if (haveBest)
        {
            float bestRolls = RollsPerSpotHour(bestRestFactor);
            float expectSpot = bestRolls * Chance(10, bestPower, bestSuccess);
            Describe(bestReport, best, expectSpot);
            bestReport.Expect("catchRollsPerSpotHour", $"{bestRolls:0.00} +/- {RollTolerance:P0}")
                .Observe("fishPer8TripHours", best.PerWorkDay.ToString("0.0"))
                .Observe("versusStartingGear", haveStart && start.PerWorkDay > 0f ? (best.PerWorkDay / start.PerWorkDay).ToString("0.00") : "n/a");
            bestPass &= Within(best.RollsPerSpotHour, bestRolls, RollTolerance) && Within(best.PerSpotHour, expectSpot, Tolerance) &&
                        Within(best.PerWorkDay, expectBestDay, Tolerance);
        }
        else bestReport.Observe("setup", failed);
        bestReport.Check(bestPass, haveBest ? "the best gear's stats, its rolls or fish per hour at the spot, or its fish per 8 hours of trips moved beyond the tolerance" : failed);
    }

    private static void Arm(Pawn diver, ThingDef weapon)
    {
        diver.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(weapon);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        diver.equipment.AddEquipment(spear);
    }

    private static void Dress(BatchContext ctx, List<Pawn> divers, Gear gear)
    {
        string[] apparel = gear == Gear.DrySnorkel
            ? new[] { DrySnorkelDefOf.Spearfishing_DrySnorkel.defName }
            : new[] { "Spearfishing_LowVolumeMask", "Spearfishing_Rebreather", "Spearfishing_LongCarbonFins", "Spearfishing_ThermalWetsuit", "Spearfishing_FoamBuoy" }; // not translated
        foreach (var d in divers)
        {
            if (gear == Gear.Best)
            {
                // The rebreather takes the dry snorkel's slot.
                foreach (var old in d.apparel.WornApparel.Where(a => a.def == DrySnorkelDefOf.Spearfishing_DrySnorkel).ToList())
                {
                    d.apparel.Unlock(old);
                    d.apparel.Remove(old);
                    old.Destroy();
                }
                Arm(d, Kit.Def("Spearfishing_PneumaticSpeargun")); // not translated
            }
            foreach (var name in apparel)
            {
                var item = ThingMaker.MakeThing(Kit.Def(name));
                item.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
                d.apparel.Wear((Apparel)item, dropReplacedApparel: false, locked: true);
            }
        }
        ctx.Setup(gear == Gear.DrySnorkel
            ? $"Developer put a dry snorkel on every diver; surface rest factor {string.Join(", ", divers.Select(d => SpearfishingUtility.SurfaceRestFactor(d).ToString("0.00")))}"
            : "Developer gave every diver a normal pneumatic speargun and put on a low-volume mask, rebreather, long carbon fins, thermal wetsuit and foam buoy " +
              $"(normal quality); stringer capacity {string.Join(", ", divers.Select(d => SpearfishingUtility.StringerCapacity(d)))}");
    }

    private static Zone_Spearfishing PaintZone(BatchContext ctx, List<IntVec3> sea)
    {
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(sea);
        var zone = ctx.Map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        ctx.Setup($"Developer painted a spearfishing zone over the sea strip: {zone?.Cells.Count ?? 0} cells");
        return zone;
    }
}
