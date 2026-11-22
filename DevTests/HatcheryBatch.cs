using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: fish recovery ticket 04 (spec stories 19-31, ADR 0015 revised, ADR 0016): a hatchery that is powered,
// fed and has fish stock management on fills a batch of fry, using a batch's feed in step; the batch becomes a fry pail, a
// hauler carries it to the chosen water's edge and releases it, and that body's stock rises by the batch; the chosen water
// is a saved cell, so a terrain change that rebuilds the bodies keeps it; a release into nearly full water stops at capacity;
// and with management off the hatchery stands idle (no progress, no feed used, no release), its architect entry is hidden,
// and its blueprints and frames are cancelled with the frame's materials refunded, while turning management on resumes it.
// Mechanical setup: a cleared area, its left columns land, the right columns a WaterDeep lake (one body). The hatchery is
// god-mode placed on land and its power is held on (Kit.HoldPower, no power net); its feed is filled through CompRefuelable,
// with no loose feed on the map. Most of a 3-day cycle is skipped by setting the batch's progress near full; the last stretch
// runs on real ticks, so the rare tick path fills the batch. The only colonist is a hauler.
public class HatcheryBatch : Batch
{
    private const int Width = 20, Height = 12, LakeFrom = 12, ReleaseLimit = 9000, IdleHours = 3;
    private const float NearlyFull = 0.98f;
    // The half-full lake keeps regrowing while the hauler walks, so a rise may run past the batch by at most the model's
    // hourly regrowth at the start (logistic is fastest at half, so later hours regrow less) for each in-game hour that ticked
    // over, plus a float epsilon.
    private static float RegrowthBound(float perDay, int fromTick, int toTick) =>
        perDay * (toTick / GenDate.TicksPerHour - fromTick / GenDate.TicksPerHour) / GenDate.HoursPerDay + 0.01f;
    private const string ReleaseCase = "spearfishing.hatchery-fills-and-releases";
    private const string CappedCase = "spearfishing.hatchery-release-capped";
    private const string ManagementCase = "spearfishing.hatchery-management-off";

    public override string Id => "spearfishing-hatchery";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase(ReleaseCase, Levels.PlayerWorkflow),
        new PlannedCase(CappedCase, Levels.PlayerWorkflow),
        new PlannedCase(ManagementCase, Levels.Mechanical),
    };

    private static ThingDef Hatchery => HatcheryDefOf.Spearfishing_Hatchery;

    private static List<FryBatch> Pails(Map map) => map.listerThings.ThingsOfDef(HatcheryDefOf.Spearfishing_FryBatch).OfType<FryBatch>().ToList();

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        bool managementBefore = SpearfishingMod.Settings.fishStockManagement;
        ManagementGate.Set(true);
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        IntVec3 At(int x, int z) => new(area.minX + x, 0, area.minZ + z);
        var lake = area.Cells.Where(c => c.x - area.minX >= LakeFrom).ToList();
        foreach (var c in lake) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterDeep);
        var fishStock = MapComponent_FishStock.Of(map);
        int lakeBody = fishStock.BodyAt(lake[0]);
        float capacity = fishStock.Stock.Capacity(lakeBody);
        ctx.Setup($"Developer painted {lake.Count} cells of WaterDeep in {area} from column {LakeFrom}: body {lakeBody}, capacity {capacity}");

        var hatchery = Kit.Place(ctx, Hatchery, At(4, 5), Rot4.North, null);
        var comp = hatchery.TryGetComp<CompHatchery>();
        var feed = hatchery.TryGetComp<CompRefuelable>();
        Kit.HoldPower(ctx, hatchery, true);
        feed.Refuel(feed.Props.fuelCapacity);
        ctx.Setup($"Developer filled the hatchery with {feed.Fuel:0} feed; its batch is {comp.Props.batchFish} fry from {comp.Props.feedPerBatch} feed over {comp.Props.cycleDays} days");
        IntVec3 defaultTarget = comp.TargetCell;
        bool defaultInLake = fishStock.BodyAt(defaultTarget) == lakeBody;
        var hauler = Kit.Worker(ctx, At(1, 1), WorkTypeDefOf.Hauling);

        // 1. A batch fills on real ticks from nearly full, a hauler releases it into the half-full lake, and its stock rises by
        // the batch. Before the release a terrain change elsewhere rebuilds the bodies; the saved cell still finds the lake.
        fishStock.Stock.SetStockFraction(lakeBody, 0.5f);
        comp.Progress = NearlyFull;
        float feedBefore = feed.Fuel;
        int buildsBefore = fishStock.Stock.Builds;
        IntVec3 puddle = At(9, 11);
        map.terrainGrid.SetTerrain(puddle, TerrainDefOf.WaterDeep);
        lakeBody = fishStock.BodyAt(lake[0]);
        float stockBefore = fishStock.Stock.Stock(lakeBody);
        bool targetKept = comp.TargetCell == defaultTarget && fishStock.BodyAt(comp.TargetCell) == lakeBody;
        int rebuilds = fishStock.Stock.Builds - buildsBefore;
        ctx.Setup($"Developer set the lake to half ({stockBefore:0.#} fish) and the batch to {NearlyFull:P0}, and painted one WaterDeep cell at {puddle} " +
                  $"apart from the lake ({rebuilds} body rebuild(s)); the hatchery's water is {comp.TargetCell}");
        bool pailSeen = false, jobSeen = false;
        float feedAtPail = -1f;
        int releaseFrom = Find.TickManager.TicksGame;
        float lakeRate = fishStock.Stock.RegrowthPerDay(lakeBody, FishStockManagement.Rule);
        var release = Wait.Until(() =>
        {
            if (!pailSeen && Pails(map).Count > 0)
            {
                pailSeen = true;
                feedAtPail = feed.Fuel;
            }
            jobSeen |= hauler.CurJobDef == HatcheryDefOf.Spearfishing_ReleaseFry;
            return pailSeen && Pails(map).Count == 0 && hauler.carryTracker.CarriedThing == null && fishStock.Stock.Stock(lakeBody) > stockBefore;
        }, ReleaseLimit, Kit.KeepRested(hauler));
        yield return release;
        float risen = fishStock.Stock.Stock(lakeBody) - stockBefore;
        int releaseHours = Find.TickManager.TicksGame / GenDate.TicksPerHour - releaseFrom / GenDate.TicksPerHour;
        float regrowth = RegrowthBound(lakeRate, releaseFrom, Find.TickManager.TicksGame);
        float feedUsed = feedBefore - feedAtPail;
        float feedExpected = (1f - NearlyFull) * comp.Props.feedPerBatch;
        ctx.Begin(ReleaseCase).Subject(hauler)
            .Expect("defaultTargetInLake", true).Expect("targetKeptAfterRebuild", true).Expect("bodyRebuilds", ">= 1")
            .Expect("pailFilled", true).Expect("feedUsedForLastStretch", $"about {feedExpected:0.0}").Expect("sawReleaseJob", true)
            .Expect("stockRise", $"{comp.Props.batchFish} to {comp.Props.batchFish + regrowth:0.000} ({releaseHours} h of the lake's regrowth at {lakeRate:0.##} a day)").Expect("progressAfter", "< 0.05")
            .Observe("defaultTargetInLake", defaultInLake).Observe("targetKeptAfterRebuild", targetKept).Observe("bodyRebuilds", rebuilds)
            .Observe("pailFilled", pailSeen).Observe("feedUsedForLastStretch", feedUsed).Observe("sawReleaseJob", jobSeen)
            .Observe("stockRise", risen).Observe("progressAfter", comp.Progress).Observe("timedOut", release.TimedOut)
            .Check(defaultInLake && targetKept && rebuilds >= 1 && pailSeen && Kit.Near(feedUsed, feedExpected, 0.5f) && jobSeen &&
                   risen >= comp.Props.batchFish - 0.01f && risen <= comp.Props.batchFish + regrowth && comp.Progress < 0.05f,
                "a fed, powered hatchery did not fill a batch that a hauler released into the lake");

        // 2. Ten fish short of capacity: the release adds ten and the lake is full.
        comp.Progress = 0.9999f;
        comp.Advance(GenTicks.TickRareInterval);
        fishStock.Stock.SetStockFraction(lakeBody, (capacity - 10f) / capacity);
        float cappedBefore = fishStock.Stock.Stock(lakeBody);
        ctx.Setup($"Developer filled a second batch ({Pails(map).Count} pail on the map) and set the lake to {cappedBefore:0.#} of {capacity}");
        var capped = Wait.Until(() => Pails(map).Count == 0 && hauler.carryTracker.CarriedThing == null, ReleaseLimit, Kit.KeepRested(hauler));
        yield return capped;
        float cappedAdded = fishStock.Stock.Stock(lakeBody) - cappedBefore;
        ctx.Begin(CappedCase).Subject(hauler)
            .Expect("added", 10).Expect("stockAfter", capacity)
            .Observe("added", cappedAdded).Observe("stockAfter", fishStock.Stock.Stock(lakeBody)).Observe("timedOut", capped.TimedOut)
            .Check(!capped.TimedOut && Kit.Near(cappedAdded, 10f, 0.01f) && Kit.Near(fishStock.Stock.Stock(lakeBody), capacity, 0.01f),
                "a release into nearly full water went past capacity or added nothing");

        // 3. Management off. A blueprint and a frame holding steel are cancelled with the steel refunded; the architect entry
        // hides; the hatchery's batch and feed hold over several hours and a loose pail waits unreleased. On again: the batch
        // fills on, the entry shows, and the pail is released.
        Kit.Research(ctx, "Spearfishing_Spearfishing", "Electricity");
        fishStock.Stock.SetStockFraction(lakeBody, 0.5f);
        var blueprint = GenConstruct.PlaceBlueprintForBuild(Hatchery, At(1, 8), map, Rot4.North, Faction.OfPlayer, null);
        var frame = (Frame)ThingMaker.MakeThing(Hatchery.frameDef);
        frame.SetFactionDirect(Faction.OfPlayer);
        GenSpawn.Spawn(frame, At(5, 9), map);
        var steel = ThingMaker.MakeThing(ThingDefOf.Steel);
        steel.stackCount = 50;
        frame.resourceContainer.TryAdd(steel);
        var loose = (FryBatch)ThingMaker.MakeThing(HatcheryDefOf.Spearfishing_FryBatch);
        loose.Init(comp.Props.batchFish, null, lake[0]);
        GenSpawn.Spawn(loose, At(2, 3), map);
        comp.Progress = 0.5f;
        int steelBefore = Kit.CountOnMap(map, ThingDefOf.Steel);
        ctx.Setup($"Developer placed a hatchery blueprint at {blueprint.Position} and a frame at {frame.Position} holding 50 steel, a loose fry pail at {loose.Position}, " +
                  $"set the lake to half and the batch to 50%; {steelBefore} steel on the map");
        var designator = DefDatabase<DesignationCategoryDef>.GetNamed("Production").AllResolvedDesignators.OfType<Designator_Build>().FirstOrDefault(d => d.PlacingDef == Hatchery);
        bool godMode = DebugSettings.godMode;
        DebugSettings.godMode = false;
        bool visibleOn = designator?.Visible ?? false;
        DebugSettings.godMode = godMode;

        ManagementGate.Set(false);
        bool blueprintGone = blueprint.Destroyed, frameGone = frame.Destroyed;
        int steelRefunded = Kit.CountOnMap(map, ThingDefOf.Steel) - steelBefore;
        DebugSettings.godMode = false;
        bool visibleOff = designator?.Visible ?? true;
        bool placeAllowedOff = GenConstruct.CanPlaceBlueprintAt(Hatchery, At(1, 8), Rot4.North, map).Accepted;
        DebugSettings.godMode = godMode;
        float idleProgress = comp.Progress, idleFeed = feed.Fuel;
        yield return Wait.Ticks(IdleHours * GenDate.TicksPerHour, Kit.KeepRested(hauler));
        bool progressHeld = comp.Progress == idleProgress, feedHeld = feed.Fuel == idleFeed, pailWaited = !loose.Destroyed && loose.Spawned;
        bool offered = !new WorkGiver_ReleaseFry().ShouldSkip(hauler);

        ManagementGate.Set(true);
        float stockOn = fishStock.Stock.Stock(lakeBody);
        int resumeFrom = Find.TickManager.TicksGame;
        float resumeRate = fishStock.Stock.RegrowthPerDay(lakeBody, FishStockManagement.Rule);
        var resumed = Wait.Until(() => loose.Destroyed && hauler.carryTracker.CarriedThing == null, ReleaseLimit, Kit.KeepRested(hauler));
        yield return resumed;
        bool progressResumed = comp.Progress > idleProgress, feedResumed = feed.Fuel < idleFeed;
        float resumedRise = fishStock.Stock.Stock(lakeBody) - stockOn;
        float resumeRegrowth = RegrowthBound(resumeRate, resumeFrom, Find.TickManager.TicksGame);
        DebugSettings.godMode = false;
        bool visibleAgain = designator?.Visible ?? false;
        DebugSettings.godMode = godMode;
        ManagementGate.Set(managementBefore);
        ctx.Begin(ManagementCase)
            .Expect("visibleOn", true).Expect("blueprintCancelled", true).Expect("frameCancelled", true).Expect("steelRefunded", 50)
            .Expect("visibleOff", false).Expect("placeAllowedOff", false).Expect("progressHeldOff", true).Expect("feedHeldOff", true)
            .Expect("pailWaitedOff", true).Expect("releaseOfferedOff", false)
            .Expect("progressResumed", true).Expect("feedResumed", true).Expect("pailReleasedOn", $"{comp.Props.batchFish} to {comp.Props.batchFish + resumeRegrowth:0.000} with the lake's regrowth").Expect("visibleAgain", true)
            .Observe("visibleOn", visibleOn).Observe("blueprintCancelled", blueprintGone).Observe("frameCancelled", frameGone).Observe("steelRefunded", steelRefunded)
            .Observe("visibleOff", visibleOff).Observe("placeAllowedOff", placeAllowedOff).Observe("progressHeldOff", progressHeld).Observe("feedHeldOff", feedHeld)
            .Observe("pailWaitedOff", pailWaited).Observe("releaseOfferedOff", offered)
            .Observe("progressResumed", progressResumed).Observe("feedResumed", feedResumed).Observe("pailReleasedOn", resumedRise).Observe("visibleAgain", visibleAgain)
            .Observe("resumeTimedOut", resumed.TimedOut)
            .Check(visibleOn && blueprintGone && frameGone && steelRefunded == 50 && !visibleOff && !placeAllowedOff && progressHeld && feedHeld &&
                   pailWaited && !offered && progressResumed && feedResumed && resumedRise >= comp.Props.batchFish - 0.01f && resumedRise <= comp.Props.batchFish + resumeRegrowth && visibleAgain,
                "with fish stock management off the hatchery did not stand idle and its blueprints and frames were not cancelled, or it did not resume");
    }
}
