using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: fish recovery ticket 03 (spec stories 12-18 and 28-31, ADR 0015 revised): the "Restore sea floor" order
// marks only bare sea floor; a diver restores a marked cell beside reef or kelp, giving it that neighbour's kind and training
// Plants; a marked cell further out waits until the one beside it is restored; restored floor spreads to one marked
// neighbour after 15 days and never outside the marks; turning fish stock management off removes the marks, hides the order
// and pauses the spread, and turning it on resumes it.
// Mechanical setup: a cleared area, its left columns land, the rest deep ocean with one reef cell and one brown kelp cell in
// the reef grid; a lake cell and a river cell on land for the order's refusals. Waves' water temperature is held warm so the
// diver may set out. The spread is driven through MapComponent_FishStock.AdvanceRestoration, the hourly tick's own call, so
// 15 days need no 900,000 ticks; the management case then checks the tick drives it only while management is on.
public class RestorationBatch : Batch
{
    private const int Width = 18, Height = 11, Land = 4, WorkLimit = 8000;
    private const float WarmSea = 20f;
    private const string DesignatorCase = "spearfishing.restore-order-cells";
    private const string NextToReefCase = "spearfishing.restore-next-to-reef";
    private const string WaitingCase = "spearfishing.restore-waiting-cell";
    private const string SpreadCase = "spearfishing.restore-spread-stays-marked";
    private const string ManagementCase = "spearfishing.restore-management-off";

    public override string Id => "spearfishing-restoration";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase(DesignatorCase, Levels.Mechanical),
        new PlannedCase(NextToReefCase, Levels.Mechanical),
        new PlannedCase(WaitingCase, Levels.Mechanical),
        new PlannedCase(SpreadCase, Levels.Mechanical),
        new PlannedCase(ManagementCase, Levels.Mechanical),
    };

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private static DesignationDef Mark => RestorationDefOf.Spearfishing_RestoreSeaFloor;

    private static int Marks(Map map) => map.designationManager.SpawnedDesignationsOfDef(Mark).Count();

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked);
            yield break;
        }
        bool managementBefore = SpearfishingMod.Settings.fishStockManagement;
        ManagementGate.Set(true);
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        IntVec3 At(int x, int z) => new(area.minX + x, 0, area.minZ + z);
        var floor = MapComponent_FishStock.Of(map);
        var sea = area.Cells.Where(cell => cell.x - area.minX >= Land).ToList();
        foreach (var cell in sea) map.terrainGrid.SetTerrain(cell, TerrainDefOf.WaterOceanDeep);
        IntVec3 lake = At(1, 8), river = At(2, 8), land = At(1, 2);
        map.terrainGrid.SetTerrain(lake, TerrainDefOf.WaterDeep);
        map.terrainGrid.SetTerrain(river, TerrainDefOf.WaterMovingChestDeep);
        IntVec3 reef = At(8, 5), kelp = At(8, 2);
        floor.SetMark(reef, FloorMark.Reef);
        floor.SetMark(kelp, FloorMark.KelpBrown);
        ctx.Setup($"Developer painted {sea.Count} cells of WaterOceanDeep in {area} from column {Land}, marked reef at {reef} and brown kelp at {kelp} " +
                  $"in the reef grid, a WaterDeep lake cell at {lake} and a WaterMovingChestDeep river cell at {river}");

        // The order: hidden before the research (god mode held off while reading), shown after it, in the Orders menu, and
        // accepting only bare sea floor.
        var designator = new Designator_RestoreSeaFloor();
        bool godMode = DebugSettings.godMode;
        DebugSettings.godMode = false;
        bool visibleBefore = designator.Visible;
        Kit.Research(ctx, "Spearfishing_Spearfishing");
        bool visibleAfter = designator.Visible;
        DebugSettings.godMode = godMode;
        bool inOrders = DefDatabase<DesignationCategoryDef>.GetNamed("Orders").AllResolvedDesignators.Any(d => d is Designator_RestoreSeaFloor);
        var refusals = new (string what, IntVec3 cell)[] { ("land", land), ("lake", lake), ("river", river), ("reef", reef), ("kelp", kelp) };
        var accepted = refusals.Where(r => designator.CanDesignateCell(r.cell).Accepted).Select(r => r.what).ToList();
        bool bareAccepted = designator.CanDesignateCell(At(12, 8)).Accepted;
        ctx.Begin(DesignatorCase)
            .Expect("visibleBeforeResearch", false).Expect("visibleAfterResearch", true).Expect("inOrdersMenu", true)
            .Expect("acceptedNonBareOrNotSea", "none").Expect("bareSeaAccepted", true)
            .Observe("visibleBeforeResearch", visibleBefore).Observe("visibleAfterResearch", visibleAfter).Observe("inOrdersMenu", inOrders)
            .Observe("acceptedNonBareOrNotSea", accepted.Count == 0 ? "none" : string.Join(", ", accepted)).Observe("bareSeaAccepted", bareAccepted)
            .Observe("reefRefusal", designator.CanDesignateCell(reef).Reason ?? "").Observe("lakeRefusal", designator.CanDesignateCell(lake).Reason ?? "")
            .Check(!visibleBefore && visibleAfter && inOrders && accepted.Count == 0 && bareAccepted,
                "the restore order was not limited to bare sea floor after the Spearfishing research");

        // A beside the reef, B beyond A (waits for A), C beside the kelp.
        IntVec3 a = At(9, 5), b = At(10, 5), c = At(9, 2);
        foreach (var cell in new[] { a, b, c }) designator.DesignateSingleCell(cell);

        // Ticket 06: a picture of the mod's own mark on bare sea floor beside the reef and kelp, for the author to review, with
        // a vanilla cell mark (smooth floor) on deep ocean and on land for comparison, removed after. The harness frames this
        // small area closer than the game's closest zoom, which puts the camera below the designation altitude
        // (MetaOverlays, about 14.3; the camera stands at 15 at the closest zoom, lower below it), so every designation,
        // vanilla's too, went undrawn. The view is widened to at least the closest zoom for the picture, then put back.
        IntVec3 vanillaDeep = At(12, 9), vanillaLand = At(2, 2);
        var vanillaMarks = new[] { vanillaDeep, vanillaLand }.Select(cell => new Designation(cell, DesignationDefOf.SmoothFloor)).ToList();
        foreach (var d in vanillaMarks) map.designationManager.AddDesignation(d);
        TestCamera.Area(map, area.ExpandedBy(4));
        yield return Wait.Frames(30);
        string shot = ReefBatch.Capture(MapScreenshot.RunDir(), "restoration-marks");
        for (int i = 0; i < 300 && !(System.IO.File.Exists(shot) && new System.IO.FileInfo(shot).Length > 0); i++) yield return Wait.Frames(1);
        float shotSize = Find.CameraDriver.RootSize;
        TestCamera.Area(map, area);
        foreach (var d in vanillaMarks) map.designationManager.RemoveDesignation(d);
        ctx.Setup($"Screenshot of the marks at {a}, {b} and {c}, with vanilla smooth-floor marks on deep ocean {vanillaDeep} and land {vanillaLand}, " +
                  $"camera size {shotSize:0.0}: {shot}"); // not translated

        var diver = Kit.Worker(ctx, At(2, 5), SpearfishingDefOf.Spearfishing, SkillDefOf.Plants);
        var giver = (WorkGiver_RestoreSeaFloor)DefDatabase<WorkGiverDef>.GetNamed("Spearfishing_RestoreSeaFloor").Worker;
        // Warm water from here to the end of the work, so the offer's safety check reads the same sea the diver swims in.
        TestTemperature.SetValue(null, WarmSea);
        bool aOffered = giver.HasJobOnCell(diver, a), bOffered = giver.HasJobOnCell(diver, b);
        ctx.Setup($"Marked {a} (beside the reef), {b} (beyond it) and {c} (beside the kelp); the work giver offers A {aOffered}, B {bOffered}");
        if (!Kit.Require(ctx, NextToReefCase, (Marks(map) == 3, "three cells are marked"), (aOffered, "the work giver offers the cell beside the reef"),
                (!bOffered, "the work giver holds back the cell with no reef or kelp beside it")))
        {
            Kit.SkipRemaining(ctx, this, "the setup failed", CoverageReasons.Blocked);
            TestTemperature.SetValue(null, null);
            ManagementGate.Set(managementBefore);
            yield break;
        }

        // XpTotalEarned counts only whole levels, so add the progress into the current one.
        float PlantsXp() => diver.skills.GetSkill(SkillDefOf.Plants).XpTotalEarned + diver.skills.GetSkill(SkillDefOf.Plants).xpSinceLastLevel;
        float xpBefore = PlantsXp();
        int reefBefore = floor.ReefCellCount;
        var restoredAt = new Dictionary<IntVec3, int>();
        bool sawJob = false;
        var work = Wait.Until(() =>
        {
            sawJob |= diver.CurJobDef == RestorationDefOf.Spearfishing_RestoreSeaFloorJob;
            foreach (var cell in new[] { a, b, c })
                if (!restoredAt.ContainsKey(cell) && floor.IsRestored(cell)) restoredAt[cell] = Find.TickManager.TicksGame;
            return restoredAt.Count == 3;
        }, WorkLimit, Kit.KeepRested(diver));
        try
        {
            yield return work;
        }
        finally
        {
            TestTemperature.SetValue(null, null);
        }
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        float xpGained = PlantsXp() - xpBefore;
        ctx.Begin(NextToReefCase).Subject(diver)
            .Expect("aMark", "Reef").Expect("cMark", "KelpBrown").Expect("aRestored", true).Expect("cRestored", true).Expect("plantsXpGained", "> 0")
            .Expect("marksLeft", 0).Expect("reefCellsAdded", ">= 2").Expect("sawRestoreJob", true)
            .Observe("aMark", floor.MarkAt(a)).Observe("cMark", floor.MarkAt(c)).Observe("aRestored", floor.IsRestored(a)).Observe("cRestored", floor.IsRestored(c))
            .Observe("plantsXpGained", xpGained).Observe("marksLeft", Marks(map)).Observe("reefCellsAdded", floor.ReefCellCount - reefBefore)
            .Observe("sawRestoreJob", sawJob).Observe("timedOut", work.TimedOut)
            .Check(floor.MarkAt(a) == FloorMark.Reef && floor.MarkAt(c) == FloorMark.KelpBrown && floor.IsRestored(a) && floor.IsRestored(c) &&
                   xpGained > 0f && Marks(map) == 0 && floor.ReefCellCount - reefBefore >= 2 && sawJob,
                "the diver did not restore the marked cells beside reef and kelp with their neighbour's kind");
        bool bAfterA = restoredAt.TryGetValue(a, out int aTick) && restoredAt.TryGetValue(b, out int bTick) && bTick > aTick;
        ctx.Begin(WaitingCase).Subject(diver)
            .Expect("offeredBeforeAWasRestored", false).Expect("bMark", "Reef").Expect("bRestoredAfterA", true)
            .Observe("offeredBeforeAWasRestored", bOffered).Observe("bMark", floor.MarkAt(b)).Observe("bRestoredAfterA", bAfterA)
            .Observe("restoredAtTicks", string.Join(", ", restoredAt.Select(p => $"{p.Key}@{p.Value}")))
            .Check(!bOffered && floor.MarkAt(b) == FloorMark.Reef && bAfterA, "the cell beyond waited for nothing, or was never restored once reached");

        // Spread: a 3x3 marked patch past B, and every other bare cell unmarked. B spreads only into the patch, and not before
        // its 15 days are up.
        var patch = new List<IntVec3>();
        for (int x = 11; x <= 13; x++)
            for (int z = 4; z <= 6; z++)
                patch.Add(At(x, z));
        foreach (var cell in patch) designator.DesignateSingleCell(cell);
        var patchSet = patch.ToHashSet();
        var restoredBefore = sea.Where(floor.IsRestored).ToHashSet();
        var unmarkedBare = sea.Where(cell => !patchSet.Contains(cell) && floor.MarkAt(cell) == FloorMark.Bare).ToList();
        int hoursToB = floor.HoursToSpread(b);
        int earlySpreads = 0;
        for (int h = 0; h < hoursToB - 1; h++) earlySpreads += floor.AdvanceRestoration(1);
        int dueSpreads = floor.AdvanceRestoration(1);
        // Then 15 more days, so every restored cell has come due at least once more.
        int laterSpreads = 0;
        for (int h = 0; h < RestorationSpread.IntervalHours; h++) laterSpreads += floor.AdvanceRestoration(1);
        var newRestored = sea.Where(cell => floor.IsRestored(cell) && !restoredBefore.Contains(cell)).ToList();
        int outside = newRestored.Count(cell => !patchSet.Contains(cell));
        int unmarkedChanged = unmarkedBare.Count(cell => floor.MarkAt(cell) != FloorMark.Bare);
        ctx.Begin(SpreadCase)
            .Expect("hoursToFirstSpread", $"<= {RestorationSpread.IntervalHours}").Expect("spreadsBeforeDue", 0).Expect("spreadsWhenDue", 1)
            .Expect("newRestoredOutsideMarks", 0).Expect("unmarkedBareChanged", 0).Expect("newRestoredKinds", "Reef")
            .Observe("hoursToFirstSpread", hoursToB).Observe("spreadsBeforeDue", earlySpreads).Observe("spreadsWhenDue", dueSpreads)
            .Observe("spreadsInNext15Days", laterSpreads).Observe("newRestored", newRestored.Count).Observe("newRestoredOutsideMarks", outside)
            .Observe("unmarkedBareChanged", unmarkedChanged)
            .Observe("newRestoredKinds", string.Join(", ", newRestored.Select(cell => floor.MarkAt(cell).ToString()).Distinct()))
            .Check(hoursToB is > 0 and <= RestorationSpread.IntervalHours && earlySpreads == 0 && dueSpreads == 1 && newRestored.Count >= 2 &&
                   outside == 0 && unmarkedChanged == 0 && newRestored.All(cell => floor.MarkAt(cell) == FloorMark.Reef),
                "restored floor did not spread once every 15 days, inside the marks only, with its own kind");

        // Management off: marks go, the order hides, restored floor stays and the hourly tick leaves the spread count alone.
        // On again: the tick counts down from where it was.
        int marksBeforeOff = Marks(map), restoredCount = floor.RestoredCellCount;
        int hoursBefore = floor.HoursToSpread(b);
        ManagementGate.Set(false);
        int marksOff = Marks(map);
        bool visibleOff = designator.Visible;
        yield return Wait.Ticks(GenDate.TicksPerHour * 2);
        int hoursOff = floor.HoursToSpread(b);
        int restoredOff = floor.RestoredCellCount;
        ManagementGate.Set(true);
        yield return Wait.Ticks(GenDate.TicksPerHour * 2);
        int hoursOn = floor.HoursToSpread(b);
        bool visibleOn = designator.Visible;
        ManagementGate.Set(managementBefore);
        ctx.Begin(ManagementCase)
            .Expect("marksBeforeOff", "> 0").Expect("marksAfterOff", 0).Expect("visibleOff", false).Expect("restoredKept", restoredCount)
            .Expect("hoursToSpreadOff", hoursBefore).Expect("hoursToSpreadOn", hoursBefore - 2).Expect("visibleOn", true)
            .Observe("marksBeforeOff", marksBeforeOff).Observe("marksAfterOff", marksOff).Observe("visibleOff", visibleOff).Observe("restoredKept", restoredOff)
            .Observe("hoursToSpreadOff", hoursOff).Observe("hoursToSpreadOn", hoursOn).Observe("visibleOn", visibleOn)
            .Check(marksBeforeOff > 0 && marksOff == 0 && !visibleOff && restoredOff == restoredCount && hoursOff == hoursBefore && hoursOn == hoursBefore - 2 && visibleOn,
                "turning fish stock management off did not clear the marks and pause the spread, or turning it on did not resume it");
    }
}
