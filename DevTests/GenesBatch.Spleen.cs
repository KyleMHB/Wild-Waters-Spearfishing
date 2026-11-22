using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: diving genes ticket 05, spec stories 11 to 14 and "Breath hold". The enlarged spleen gene raises the
// base-folder breath hold stat from 100% to 150%, and every dive and freedive lasts 1.5 times as long: at Melee 0 with no
// mask a dive goes from 1,200 ticks to 1,800, and at Melee 0 a freedive from 600 to 900. A tired spleen diver still turns home for
// Rest through the safety exits and reaches shore on their feet.
//
// Mechanical setup: like spearfishing-exits, a steel-walled area so the land strip is the only shore, deep sea beside it and
// a zone 7 to 10 cells out. Waves' developer test temperature pins the sea at 20 C so cold is no exit, and is cleared after.
// The diver's Melee is pinned at 0 and the snorkeler's at 10, so a level-up doesn't change the expected lengths. The snorkeler's
// timetable is all recreation and the developer makes them bored of every other recreation type, as in spearfishing-recreation.
public partial class GenesBatch
{
    private const string SpleenStatId = "spearfishing.genes-spleen-breath-hold";
    private const string SpleenDivesId = "spearfishing.genes-spleen-longer-dives";
    private const string SpleenTiredId = "spearfishing.genes-spleen-tired-diver-heads-home";

    private const int SpleenWidth = 22, SpleenHeight = 9, SpleenLand = 4, SpleenZoneFrom = 10, SpleenZoneTo = 13;
    // A Melee 0 diver: a whole Melee 10 spleen dive (3,600 ticks) is longer than a full Rest bar allows this far out, so the
    // safety exits cut it (2,908 in run 20261122-120959). The shortest dive always fits, and Melee 0 lands fewer fish, so
    // fewer dives end on a full stringer. The snorkeler freedives at Melee 10.
    private const int SpleenDiverMelee = 0, SpleenSnorkelerMelee = 10;
    private const float SpleenWarmSea = 20f;

    private static System.Reflection.FieldInfo SpleenTestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private static readonly AccessTools.FieldRef<JobDriver_SeaTrip, Toil> DiveToilOf =
        AccessTools.FieldRefAccess<JobDriver_SeaTrip, Toil>("diveToil"); // not translated

    private static readonly AccessTools.FieldRef<JobDriver_SeaTrip, IntVec3> NearestShoreOf =
        AccessTools.FieldRefAccess<JobDriver_SeaTrip, IntVec3>("nearestShore"); // not translated

    private static bool SpleenOnDryLand(Pawn pawn) => pawn.Spawned && SpearfishingUtility.IsDryLand(pawn.Map, pawn.Position);

    private static void PinMelee(Pawn pawn, int level)
    {
        var melee = pawn.skills.GetSkill(SkillDefOf.Melee);
        melee.Level = level;
        melee.xpSinceLastLevel = 0f;
    }

    private static System.Action HoldRestFull(Pawn pawn) => () => pawn.needs.rest.CurLevelPercentage = 1f;

    // One dive or freedive seen from the tick it goes under to the tick it comes up.
    private sealed class Swim
    {
        public int Planned = -1, Under, StartTick = -1;
        public bool Done, StringerFull;
    }

    // Feeds one tick of a pawn's trip into swim, starting it on the tick the pawn goes under (when start allows it).
    private static void WatchSwim(Pawn pawn, Swim swim, bool start, BatchContext ctx)
    {
        if (swim.Done || pawn.jobs.curDriver is not JobDriver_SeaTrip d) return;
        if (d.Submerged)
        {
            if (swim.StartTick < 0)
            {
                if (!start) return;
                swim.StartTick = ctx.Now;
                swim.Planned = DiveToilOf(d)?.defaultDuration ?? -1;
            }
            swim.Under++;
        }
        else if (swim.StartTick >= 0)
        {
            swim.Done = true;
            swim.StringerFull = d is JobDriver_DiveTrip dt && dt.FishOnStringer >= SpearfishingUtility.StringerCapacity(pawn);
        }
    }

    private IEnumerable<Wait> Spleen(BatchContext ctx)
    {
        var map = ctx.Map;
        var spleen = DefDatabase<GeneDef>.GetNamedSilentFail("Spearfishing_EnlargedSpleen"); // not translated
        var breathHold = DefDatabase<StatDef>.GetNamedSilentFail("Spearfishing_BreathHold"); // not translated
        if (!Kit.Require(ctx, SpleenStatId,
                (spleen != null, "the enlarged spleen gene loaded"),
                (breathHold != null, "the breath hold stat loaded"),
                (SpleenTestTemperature != null, "Waves' Swimming.TestTemperature was found")))
        {
            Kit.SkipRemaining(ctx, this, "the spleen setup failed", CoverageReasons.Blocked);
            yield break;
        }

        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, SpleenWidth, SpleenHeight);
        foreach (var c in area.Cells.Where(c => c.x == area.minX || c.x == area.maxX || c.z == area.minZ || c.z == area.maxZ))
            Kit.Place(ctx, ThingDefOf.Wall, c, Rot4.North, ThingDefOf.Steel, quiet: true);
        var inside = area.ContractedBy(1);
        var land = inside.Cells.Where(c => c.x - inside.minX < SpleenLand).ToList();
        var sea = inside.Cells.Where(c => c.x - inside.minX >= SpleenLand).ToList();
        foreach (var c in sea) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        var zoneCells = sea.Where(c => c.x - inside.minX >= SpleenZoneFrom && c.x - inside.minX <= SpleenZoneTo).ToList();
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(zoneCells);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault(z => zoneCells.Contains(z.Cells.FirstOrDefault()));
        var stockpile = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(stockpile);
        foreach (var c in land.Where(c => c.x == inside.minX)) stockpile.AddCell(c);
        ctx.Setup($"Developer walled {area} in steel, painted {sea.Count} cells of WaterOceanDeep beside {land.Count} land cells, zoned " +
                  $"{zone?.Cells.Count ?? 0} sea cells {SpleenZoneFrom - SpleenLand + 1} to {SpleenZoneTo - SpleenLand + 1} cells off shore, " +
                  $"and made a {stockpile.Cells.Count}-cell stockpile on the land's outer column");

        var diver = Kit.Worker(ctx, new IntVec3(inside.minX + 2, 0, inside.CenterCell.z), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        diver.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        diver.equipment.AddEquipment(spear);
        diver.inventory.DestroyAll();
        PinMelee(diver, SpleenDiverMelee);
        ctx.Setup($"Developer equipped {diver.LabelShort} with a normal pole spear, emptied their inventory, set Melee to {SpleenDiverMelee} " +
                  "and Spearfishing priority to 0");

        // ---- The stat and the cycle lengths the safety checks read ----
        float success = diver.GetStatValue(DiveGearDefOf.Spearfishing_DiveSuccess);
        float restFactor = SpearfishingUtility.SurfaceRestFactor(diver);
        float holdBare = SpearfishingUtility.BreathHold(diver);
        if (!Kit.Require(ctx, SpleenStatId,
                (diver.genes != null, "the diver has a gene tracker"),
                (System.Math.Abs(success - 1f) < 0.001f, $"dive success is 100% without a mask (read {success:0.000})"),
                (System.Math.Abs(restFactor - 1f) < 0.001f, $"surface rest is 100% without breathing gear (read {restFactor:0.000})"),
                (System.Math.Abs(holdBare - 1f) < 0.001f, $"breath hold is 100% before the gene (read {holdBare:0.000})")))
        {
            Kit.SkipRemaining(ctx, this, "the spleen setup failed", CoverageReasons.Blocked);
            yield break;
        }
        int freediveBare = SpearfishingUtility.FreediveCycleTicks(diver) - DiveRules.FloatTicks;
        int shortestCycleBare = SpearfishingUtility.ShortestDiveCycleTicks(diver);
        var gene = diver.genes.AddGene(spleen, xenogene: true);
        float holdWith = SpearfishingUtility.BreathHold(diver);
        int freediveWith = SpearfishingUtility.FreediveCycleTicks(diver) - DiveRules.FloatTicks;
        int shortestCycleWith = SpearfishingUtility.ShortestDiveCycleTicks(diver);
        string shown = breathHold.ValueToString(holdWith);
        diver.genes.RemoveGene(gene);
        float holdAfter = SpearfishingUtility.BreathHold(diver);
        ctx.Setup($"Developer added the enlarged spleen to {diver.LabelShort} as a xenogene, read the stat, then removed it");
        var geneErrors = spleen.ConfigErrors().ToList();
        var statErrors = breathHold.ConfigErrors().ToList();
        ctx.Begin(SpleenStatId).Subject(diver)
            .Expect("breathHoldBare", "100%").Expect("breathHoldWithGene", "150%").Expect("breathHoldAfterRemoval", "100%")
            .Expect("freediveTicksAtMelee0", "600 -> 900").Expect("shortestDiveCycleTicks", "1800 -> 2700 (1200 + 600 -> 1800 + 900)")
            .Expect("geneCategory", "Spearfishing_Diving").Expect("complexity", 1).Expect("metabolism", -1)
            .Expect("hiddenAt", 1f).Expect("configErrors", 0)
            .Observe("breathHoldBare", breathHold.ValueToString(holdBare)).Observe("breathHoldWithGene", shown)
            .Observe("breathHoldAfterRemoval", breathHold.ValueToString(holdAfter))
            .Observe("freediveTicksAtMelee0", $"{freediveBare} -> {freediveWith}").Observe("shortestDiveCycleTicks", $"{shortestCycleBare} -> {shortestCycleWith}")
            .Observe("geneCategory", spleen.displayCategory?.defName).Observe("complexity", spleen.biostatCpx).Observe("metabolism", spleen.biostatMet)
            .Observe("hiddenAt", breathHold.hideAtValue).Observe("configErrors", geneErrors.Count + statErrors.Count)
            .Check(System.Math.Abs(holdWith - 1.5f) < 0.001f && System.Math.Abs(holdAfter - 1f) < 0.001f &&
                   freediveBare == 600 && freediveWith == 900 && shortestCycleBare == 1800 && shortestCycleWith == 2700 &&
                   spleen.displayCategory?.defName == "Spearfishing_Diving" && spleen.biostatCpx == 1 && spleen.biostatMet == -1 &&
                   breathHold.hideAtValue == 1f && geneErrors.Count + statErrors.Count == 0,
                $"the spleen did not raise breath hold to 150% and lengthen the cycles by half, or a def is wrong: {string.Join("; ", geneErrors.Concat(statErrors))}");

        // ---- Real dives and a real freedive ----
        // A hunter, so Melee is never disabled (a pawn incapable of violence reads Melee 0); hunting is then turned off.
        var snorkeler = Kit.Worker(ctx, new IntVec3(inside.minX + 1, 0, inside.minZ + 1), WorkTypeDefOf.Hunting, SkillDefOf.Melee);
        snorkeler.workSettings.SetPriority(WorkTypeDefOf.Hunting, 0);
        snorkeler.equipment.DestroyAllEquipment();
        snorkeler.inventory.DestroyAll();
        for (int h = 0; h < 24; h++) snorkeler.timetable.SetAssignment(h, TimeAssignmentDefOf.Joy);
        foreach (var kind in DefDatabase<JoyKindDef>.AllDefsListForReading.Where(k => k != SpearfishingDefOf.Spearfishing_Swimming))
            snorkeler.needs.joy.tolerances.Notify_JoyGained(1f, kind);
        snorkeler.needs.joy.CurLevel = 0.4f;
        PinMelee(snorkeler, SpleenSnorkelerMelee);
        Gene snorkelerGene = snorkeler.genes?.AddGene(spleen, xenogene: true);
        ctx.Setup($"Developer added {snorkeler.LabelShort}, a snorkeler with no weapon, work off, every hour recreation, bored of every other " +
                  $"recreation type, recreation 0.4, Melee {snorkeler.skills.GetSkill(SkillDefOf.Melee).Level} and the enlarged spleen (breath hold {SpearfishingUtility.BreathHold(snorkeler):0.00})");

        Gene diverGene = null;
        try
        {
            SpleenTestTemperature.SetValue(null, SpleenWarmSea);
            ctx.Setup($"Developer set Waves' test temperature (the sea) to {SpleenWarmSea:0.#} C");
            diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
            ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority to 1 and holds their Rest full");

            var bare = new Swim();
            var withGene = new Swim();
            var freedive = new Swim();
            int geneTick = -1;
            var dives = Wait.Until(() => withGene.Done && freedive.Done, 20000, () =>
            {
                PinMelee(diver, SpleenDiverMelee);
                PinMelee(snorkeler, SpleenSnorkelerMelee);
                HoldRestFull(diver)();
                Kit.KeepRested(snorkeler)();
                WatchSwim(diver, bare, true, ctx);
                if (bare.Done && diverGene == null)
                {
                    diverGene = diver.genes.AddGene(spleen, xenogene: true);
                    geneTick = ctx.Now;
                }
                // The next dive that starts after the gene went in, a tick later at the soonest.
                WatchSwim(diver, withGene, diverGene != null && ctx.Now > geneTick, ctx);
                WatchSwim(snorkeler, freedive, true, ctx);
            });
            dives.While(() => diver.Downed || snorkeler.Downed ? "a test pawn was downed" : null);
            yield return dives;
            if (diverGene != null) ctx.Setup($"Developer added the enlarged spleen to {diver.LabelShort} at tick {geneTick}, after their first dive");
            for (int h = 0; h < 24; h++) snorkeler.timetable.SetAssignment(h, TimeAssignmentDefOf.Anything);
            ctx.Setup($"Developer set {snorkeler.LabelShort}'s timetable to anything, so they swim home");

            // The stringer filling ends a dive early, so the time under is checked only on a dive it didn't fill.
            bool UnderRight(Swim s) => s.StringerFull ? s.Under <= s.Planned + 10 : System.Math.Abs(s.Under - s.Planned) <= 10;
            ctx.Begin(SpleenDivesId).Subject(diver)
                .Expect("diveTicksBare", 1200).Expect("diveTicksWithGene", 1800).Expect("ratio", "1.50")
                .Expect("freediveTicksWithGene", 1800).Expect("ticksUnder", "planned +/- 10 (at most planned on a dive the stringer filled)")
                .Observe("diveTicksBare", bare.Planned).Observe("diveTicksWithGene", withGene.Planned)
                .Observe("ratio", bare.Planned > 0 ? (withGene.Planned / (float)bare.Planned).ToString("0.00") : "n/a")
                .Observe("freediveTicksWithGene", freedive.Planned)
                .Observe("ticksUnder", $"bare {bare.Under}{(bare.StringerFull ? " (stringer full)" : "")}, with gene {withGene.Under}" +
                                       $"{(withGene.StringerFull ? " (stringer full)" : "")}, freedive {freedive.Under}")
                .Observe("breathHoldDiver", SpearfishingUtility.BreathHold(diver).ToString("0.00"))
                .Observe("breathHoldSnorkeler", SpearfishingUtility.BreathHold(snorkeler).ToString("0.00"))
                .Observe("timedOut", dives.TimedOut)
                .Check(!dives.TimedOut && bare.Planned == 1200 && withGene.Planned == 1800 && freedive.Planned == 1800 &&
                       UnderRight(bare) && UnderRight(withGene) && UnderRight(freedive),
                    "a spleen diver's dive or freedive did not last 1.5 times as long as without the gene");

            // ---- A tired spleen diver turns home ----
            foreach (var wait in SpleenTired(ctx, diver)) yield return wait;
        }
        finally
        {
            SpleenTestTemperature.SetValue(null, null);
            diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
            if (diverGene != null && diver.genes.HasActiveGene(spleen)) diver.genes.RemoveGene(diverGene);
            if (snorkelerGene != null && snorkeler.genes.HasActiveGene(spleen)) snorkeler.genes.RemoveGene(snorkelerGene);
            ctx.Setup($"Developer cleared Waves' test temperature, set {diver.LabelShort}'s Spearfishing priority to 0 and removed both pawns' spleens");
        }
    }

    // As spearfishing-exits' tired diver, with the spleen: between dives, Rest is lowered to just above the safety margin,
    // which with the gene holds Rest for a 1,800-tick shortest dive and its surface. The diver turns home within one safety check of falling short and reaches shore on their feet.
    private IEnumerable<Wait> SpleenTired(BatchContext ctx, Pawn diver)
    {
        // In the zone and not under the water, the swim out included: a dive that fills the stringer sends the diver home
        // with no rest at the surface.
        var outbound = Wait.Until(() => diver.jobs.curDriver is JobDriver_DiveTrip d && !d.HeadingHome && !d.Submerged &&
                                        d.FishOnStringer < SpearfishingUtility.StringerCapacity(diver) && diver.Spawned &&
                                        diver.Position.GetTerrain(diver.Map) == TerrainDefOf.WaterOceanDeep && d.Zone != null && d.Zone.ContainsCell(diver.Position),
            10000, Kit.All(HoldRestFull(diver), () => PinMelee(diver, SpleenDiverMelee)));
        yield return outbound;
        if (outbound.TimedOut)
        {
            ctx.Begin(SpleenTiredId).Subject(diver).SetupFailed("the spleen diver was not in the zone above the water within 10,000 ticks");
            yield break;
        }
        var shore = SpearfishingUtility.ShoreCellNear(diver);
        float margin = DiveSafety.RestToReachShore(diver, shore);
        float distance = diver.Position.DistanceTo(shore);
        float setTo = margin + 0.03f;
        if (!Kit.Require(ctx, SpleenTiredId,
                (shore.IsValid, "a shore is reachable"),
                (SpearfishingUtility.BreathHold(diver) > 1.4f, "the diver still has the spleen"),
                (setTo < 0.95f, $"the Rest margin {margin:0.000} leaves room below a full bar")))
            yield break;
        diver.needs.rest.CurLevel = setTo;
        ctx.Setup($"{diver.LabelShort} at the surface at {diver.Position}, {distance:0.0} cells from shore {shore}; the safety margin reads {margin:0.000} Rest; " +
                  $"developer lowered Rest to {setTo:0.000} and stopped topping it up");

        int lowered = ctx.Now, headedTick = -1, unsafeTick = -1, tiredDive = -1;
        float restAshore = -1f, minRest = setTo;
        DiveSafety.Exit exit = DiveSafety.Exit.None;
        bool downed = false;
        var home = Wait.Until(() => diver.jobs.curDriver is not JobDriver_DiveTrip && SpleenOnDryLand(diver), 10000, () =>
        {
            PinMelee(diver, SpleenDiverMelee);
            float rest = diver.needs.rest.CurLevel;
            if (rest < minRest) minRest = rest;
            downed |= diver.Downed;
            if (diver.jobs.curDriver is JobDriver_DiveTrip d)
            {
                if (tiredDive < 0 && d.Submerged) tiredDive = d.DiveTicks;
                if (headedTick < 0 && !d.HeadingHome)
                {
                    IntVec3 checkShore = NearestShoreOf(d).IsValid ? NearestShoreOf(d) : SpearfishingUtility.ShoreCellNear(diver);
                    if (DiveSafety.MustHeadHome(diver, checkShore) != DiveSafety.Exit.Tired) unsafeTick = -1;
                    else if (unsafeTick < 0) unsafeTick = ctx.Now;
                }
                if (headedTick < 0 && d.HeadingHome)
                {
                    headedTick = ctx.Now;
                    exit = d.SafetyExit;
                    if (unsafeTick < 0) unsafeTick = headedTick;
                }
            }
            if (restAshore < 0f && SpleenOnDryLand(diver)) restAshore = rest;
        });
        yield return home;
        if (restAshore < 0f && SpleenOnDryLand(diver)) restAshore = diver.needs.rest.CurLevel;

        int turnBound = DiveRules.SafetyCheckTicks + 1;
        int turnDelay = headedTick < 0 || unsafeTick < 0 ? -1 : headedTick - unsafeTick;
        ctx.Begin(SpleenTiredId).Subject(diver)
            .Expect("headedHome", true).Expect("exit", "Tired").Expect("ticksFromShortOfRestToTurn", $"0 to {turnBound}")
            .Expect("diveWhileTired", "none, or 1800 (the shortest spleen dive)")
            .Expect("reachedShore", true).Expect("downed", false).Expect("restAshore", "> 0.01")
            .Observe("margin", margin.ToString("0.000")).Observe("distanceToShore", distance.ToString("0.0"))
            .Observe("diveWhileTired", tiredDive).Observe("headedHome", headedTick >= 0).Observe("exit", exit.ToString())
            .Observe("ticksFromShortOfRestToTurn", turnDelay).Observe("ticksToTurn", headedTick < 0 ? -1 : headedTick - lowered)
            .Observe("minRest", minRest.ToString("0.000")).Observe("reachedShore", !home.TimedOut)
            .Observe("restAshore", restAshore.ToString("0.000")).Observe("downed", downed)
            .Check(headedTick >= 0 && exit == DiveSafety.Exit.Tired && turnDelay >= 0 && turnDelay <= turnBound &&
                   (tiredDive < 0 || tiredDive == 1800) && !home.TimedOut && !downed && restAshore > 0.01f,
                "the tired spleen diver did not turn home for Rest promptly, or did not reach shore on their feet");
    }
}
