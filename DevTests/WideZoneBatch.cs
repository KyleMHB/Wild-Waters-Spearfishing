using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 28.
// - A zone whose far side no rested diver can afford, but whose near side they can, still gets a trip every time: the spot
//   is the best-stocked sample that fits, or the edge cell nearest the shore.
// - One SwimUnderwater call makes as many random draws with a fish shoal in sight as without one (ADR 0002).
// - A zone wholly out of reach starts no trip, and the work giver says why.
//
// Mechanical setup: like spearfishing-exits, a steel-walled strip of WaterOceanDeep beside a land strip, but much longer, with
// the zone running from a short swim out to the far wall. The near, affordable cells are fished out so the stock-biased pick
// before ticket 28 would land on the far side every time. Waves' developer test temperature pins the sea at 20 C, so cold
// never limits the reach; it is always cleared again. The quickstart colonists are removed.
public class WideZoneBatch : Batch
{
    private const int Width = 60, Height = 9, Land = 4, ZoneFrom = 12, Tries = 10;
    private const float WarmSea = 20f, LowRest = 0.61f;

    public override string Id => "spearfishing-wide-zone";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.wide-zone-sets-out", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.waypoint-draws-steady", Levels.Mechanical),
        new PlannedCase("spearfishing.zone-out-of-reach", Levels.Mechanical),
    };

    private static FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated
    private static readonly FieldInfo RandIterations = AccessTools.Field(typeof(Rand), "iterations"); // not translated
    private static readonly MethodInfo SwimUnderwater = AccessTools.Method(typeof(JobDriver_SeaTrip), "SwimUnderwater"); // not translated
    private static readonly MethodInfo InDiveWater = AccessTools.Method(typeof(JobDriver_DiveTrip), "InDiveWater"); // not translated
    private static readonly MethodInfo TryStalkTarget = AccessTools.Method(typeof(DiveVisuals), nameof(DiveVisuals.TryStalkTarget));

    // The shoal the patched TryStalkTarget reports, or none.
    private static bool shoalInSight;
    private static Vector3 shoalAt;

    private static bool StalkTargetPrefix(ref bool __result, ref Vector3 at)
    {
        __result = shoalInSight;
        at = shoalAt;
        return false;
    }

    private static void SetSea(BatchContext ctx, float? temperature)
    {
        TestTemperature.SetValue(null, temperature);
        ctx.Setup(temperature == null ? "Developer cleared Waves' test temperature" : $"Developer set Waves' test temperature (the sea) to {temperature:0.#} C");
    }

    private static bool Fits(Pawn diver, IntVec3 c) => DiveSafety.FitToSetOut(diver, c, SpearfishingUtility.ShortestDiveCycleTicks(diver));

    private static WorkGiver_Spearfish Giver => (WorkGiver_Spearfish)DefDatabase<WorkGiverDef>.GetNamed("Spearfishing_Spearfish").Worker; // not translated

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        if (TestTemperature == null || RandIterations == null || SwimUnderwater == null || InDiveWater == null || TryStalkTarget == null)
        {
            Kit.SkipRemaining(ctx, this, "a reflected member (Waves' Swimming.TestTemperature, Rand.iterations or a trip driver method) was not found", CoverageReasons.Blocked);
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
        var zoneCells = sea.Where(c => c.x - inside.minX >= ZoneFrom).ToList();
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(zoneCells);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        var stockpile = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(stockpile);
        foreach (var c in land.Where(c => c.x == inside.minX)) stockpile.AddCell(c);
        ctx.Setup($"Developer walled {area} with {walls} steel walls, painted {sea.Count} cells of WaterOceanDeep beside {land.Count} land cells, " +
                  $"zoned {zone?.Cells.Count ?? 0} of {zoneCells.Count} sea cells from {ZoneFrom} cells out to the far wall " +
                  $"(x {zone?.Cells.Min(c => c.x)}..{zone?.Cells.Max(c => c.x)}, the strip x {zoneCells.Min(c => c.x)}..{zoneCells.Max(c => c.x)}), and made a {stockpile.Cells.Count}-cell stockpile on the land's outer column");

        var diver = Kit.Worker(ctx, new IntVec3(inside.minX + 2, 0, inside.CenterCell.z), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        diver.equipment.AddEquipment(spear);
        diver.inventory.DestroyAll();
        ctx.Setup($"Developer equipped {diver.LabelShort} with a normal pole spear and emptied their inventory");

        try
        {
            SetSea(ctx, WarmSea);
            diver.needs.rest.CurLevelPercentage = 1f;
            var affordable = zone == null ? new List<IntVec3>() : zone.Cells.Where(c => Fits(diver, c)).ToList();
            // The designator leaves a few of the strip's cells out (the outer columns, seen on every seed), so the near and far
            // cells are the zone's own; the case needs only a zone running from affordable water to water nobody can afford.
            var zoned = zone?.Cells ?? new List<IntVec3>();
            IntVec3 near = zoned.OrderBy(c => SpearfishingUtility.DistanceToShoreSquared(map, c)).FirstOrDefault();
            IntVec3 far = zoned.OrderByDescending(c => c.x).FirstOrDefault();
            if (!Kit.Require(ctx, "spearfishing.wide-zone-sets-out",
                    (zoned.Count * 4 >= zoneCells.Count * 3, $"most of the strip was zoned ({zoned.Count} of {zoneCells.Count})"),
                    (diver.CanReach(far, PathEndMode.OnCell, Danger.Some), "the diver can swim to the zone's far side"),
                    (Fits(diver, near), "a fully rested diver can set out for the zone's nearest cell"),
                    (!Fits(diver, far), "a fully rested diver can't set out for the zone's far side"),
                    (affordable.Count * 2 < (zone?.Cells.Count ?? 0), $"fewer than half the zone's cells are affordable ({affordable.Count} of {zone?.Cells.Count ?? 0})")))
            {
                Kit.SkipRemaining(ctx, this, "the setup failed", CoverageReasons.Blocked);
                yield break;
            }

            // The stock belongs to the whole body of water (ADR 0013), so no cell is better stocked than another: the pick
            // without the affordability test lands on the far side as often as the far side is most of the zone.
            ctx.Setup($"{affordable.Count} affordable zone cells (x {affordable.Min(c => c.x)}..{affordable.Max(c => c.x)}); " +
                      $"zone stock {zone.FishStockFraction:0.000}, worth a dive {zone.WorthADive}");
            var asked = AskForWork(ctx, diver, zone);

            // Then let the diver choose work for themselves.
            diver.needs.rest.CurLevelPercentage = 1f;
            var started = Wait.Until(() => diver.jobs.curDriver is JobDriver_DiveTrip, 4000, HoldRested(diver));
            yield return started;
            string trip = started.TimedOut ? "none within 4,000 ticks" : ((JobDriver_DiveTrip)diver.jobs.curDriver).job.targetA.Cell.ToString();
            ctx.Begin("spearfishing.wide-zone-sets-out").Subject(diver)
                .Expect("jobs", Tries).Expect("affordableTargets", Tries).Expect("tripStarted", true)
                .Observe("nearestCell", near).Observe("farCell", far)
                .Observe("zoneStockFraction", zone.FishStockFraction.ToString("0.000"))
                .Observe("oldPicksAffordable", $"{asked.oldAffordable} of {Tries}")
                .Observe("jobs", asked.jobs).Observe("affordableTargets", asked.fitting)
                .Observe("targets", asked.targets).Observe("tripTo", trip)
                .Check(asked.jobs == Tries && asked.fitting == Tries && !started.TimedOut,
                    "a rested diver was offered no trip, or a trip they can't afford, to a zone whose near side they can afford");

            // Under the water, on a tick the swim picks a new waypoint.
            var submerged = Wait.Until(() => diver.jobs.curDriver is JobDriver_DiveTrip d && d.Submerged && diver.IsHashIntervalTick(15), 8000, HoldRested(diver));
            yield return submerged;
            if (submerged.TimedOut)
                ctx.Begin("spearfishing.waypoint-draws-steady").Subject(diver).SetupFailed("the diver was not under the water within 8,000 ticks");
            else
                DrawsSteady(ctx, diver);

            OutOfReach(ctx, diver, zone);
        }
        finally
        {
            SetSea(ctx, null);
        }
    }

    private static Action HoldRested(Pawn diver) => () => diver.needs.rest.CurLevelPercentage = 1f;

    // A rested diver asked for work again and again gets a trip each time, to a spot they can afford.
    private static (int jobs, int fitting, int oldAffordable, string targets) AskForWork(BatchContext ctx, Pawn diver, Zone_Spearfishing zone)
    {
        int oldAffordable = 0, jobs = 0, fitting = 0;
        var targets = new List<IntVec3>();
        for (int i = 0; i < Tries; i++)
        {
            // What the pick before ticket 28 would have done: a sample, taken only if affordable.
            IntVec3 old = zone.PickDiveSpot();
            if (old.IsValid && Fits(diver, old)) oldAffordable++;
            Job job = Giver.NonScanJob(diver);
            if (job == null) continue;
            jobs++;
            targets.Add(job.targetA.Cell);
            if (Fits(diver, job.targetA.Cell)) fitting++;
        }
        ctx.Setup($"Developer asked the work giver for {diver.LabelShort}'s spearfishing job {Tries} times at full Rest");
        return (jobs, fitting, oldAffordable, string.Join(" ", targets));
    }

    // Four SwimUnderwater calls from the same Rand seed: the trip's own water test, or none passing, each with and without a
    // shoal in sight. The draws must not depend on the shoal.
    private static void DrawsSteady(BatchContext ctx, Pawn diver)
    {
        const string id = "spearfishing.waypoint-draws-steady";
        var driver = (JobDriver_DiveTrip)diver.jobs.curDriver;
        var inDiveWater = (Func<IntVec3, bool>)Delegate.CreateDelegate(typeof(Func<IntVec3, bool>), driver, InDiveWater);
        Func<IntVec3, bool> noWater = c => false;
        const int seed = 2828;
        // A shoal a few cells off, so some waypoints are nearer it than others.
        Vector3 shoal = diver.DrawPos + new Vector3(3f, 0f, 2f);
        var harmony = new Harmony(Harness.Settings.HarmonyId + ".widezone"); // not translated
        var results = new Dictionary<string, (uint draws, string dest, LocomotionUrgency urgency)>();
        try
        {
            harmony.Patch(TryStalkTarget, prefix: new HarmonyMethod(typeof(WideZoneBatch), nameof(StalkTargetPrefix)));
            foreach (var (name, cellOk, withShoal) in new[]
                     {
                         ("water", inDiveWater, false), ("water+shoal", inDiveWater, true),
                         ("none", noWater, false), ("none+shoal", noWater, true),
                     })
            {
                diver.pather.StopDead();
                shoalInSight = withShoal;
                shoalAt = shoal;
                Rand.PushState(seed);
                uint before = (uint)RandIterations.GetValue(null);
                SwimUnderwater.Invoke(driver, new object[] { cellOk, null, true });
                uint after = (uint)RandIterations.GetValue(null);
                Rand.PopState();
                results[name] = (after - before, diver.pather.Moving ? diver.pather.Destination.Cell.ToString() : "none", driver.job.locomotionUrgency);
                diver.pather.StopDead();
            }
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            shoalInSight = false;
        }
        ctx.Setup($"With {diver.LabelShort} under the water at {diver.Position}, developer called SwimUnderwater four times from Rand seed {seed}: " +
                  $"with the trip's water test and with none passing, each with no shoal and with a shoal reported at {shoal.ToIntVec3()}");
        var scope = ctx.Begin(id).Subject(diver)
            .Expect("drawsWithShoal", "same as without").Expect("drawsNoWaypoint", 6);
        foreach (var r in results)
            scope.Observe($"{r.Key}.draws", r.Value.draws).Observe($"{r.Key}.destination", r.Value.dest).Observe($"{r.Key}.urgency", r.Value.urgency);
        scope.Check(results["water"].draws == results["water+shoal"].draws && results["none"].draws == results["none+shoal"].draws &&
                    results["none"].draws == 6 && results["water"].dest != "none",
            "a shoal in sight changed the number of random draws, or the swim drew other than six waypoints");
    }

    // A diver too tired for any of the zone gets no trip, and the work giver gives the reason.
    private static void OutOfReach(BatchContext ctx, Pawn diver, Zone_Spearfishing zone)
    {
        const string id = "spearfishing.zone-out-of-reach";
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        diver.jobs.EndCurrentJob(JobCondition.InterruptForced);
        diver.needs.rest.CurLevel = LowRest;
        var reachable = zone.Cells.Where(c => Fits(diver, c)).ToList();
        foreach (var c in reachable) zone.RemoveCell(c);
        ctx.Setup($"Developer ended {diver.LabelShort}'s trip, set their Spearfishing priority to 0 and Rest to {LowRest:0.00}, " +
                  $"and took the {reachable.Count} zone cells they could afford at that Rest out of the zone");
        if (!Kit.Require(ctx, id,
                (zone.Cells.Count > 0 && zone.WorthADive, $"the rest of the zone ({zone.Cells.Count} cells) is worth a dive"),
                (!Giver.ShouldSkip(diver), "the work giver doesn't skip the diver")))
            return;
        JobFailReason.Clear();
        Job job = Giver.NonScanJob(diver);
        string reason = JobFailReason.Reason;
        string expected = "Spearfishing_ZoneTooFarToDive".Translate().ToString();
        bool fitsAny = zone.Cells.Any(c => Fits(diver, c));
        diver.needs.rest.CurLevelPercentage = 1f;
        ctx.Begin(id).Subject(diver)
            .Expect("job", "none").Expect("failReason", expected)
            .Observe("anyCellAffordable", fitsAny)
            .Observe("job", job == null ? "none" : $"{job.def.defName} at {job.targetA.Cell}")
            .Observe("failReason", reason ?? "none")
            .Check(job == null && reason == expected, "a zone wholly out of reach started a trip, or gave no reason why not");
    }
}
