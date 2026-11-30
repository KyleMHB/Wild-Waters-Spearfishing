using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: threat events ticket 02 (spec stories 7-16 and 26, ADR 0017): an urchin outbreak turns a connected patch
// of 10 to 20 reef or kelp cells barren. Barren cells keep their mark but leave the water's reef share, so its regrowth falls,
// and lose the floor catch bonus. The barren spreads to one reef or kelp neighbour after 3 days and not before. A diver on
// Spearfishing work culls a barren cell on their own, gaining Melee experience, and the cell regrows its reef or kelp 5 days
// later. A save and reload keeps the barren and the recovering cells. Turning the urchin switch off gives every cell back at
// once, with no letter; culling the last barren cell ends the outbreak with an "Urchins culled" letter and leaves the culled
// cells to regrow on their own time, and the reef nursery's expand tool refuses a culled cell as already growing back.
// Mechanical setup: a cleared area, its left columns land, the rest deep ocean with reef and brown kelp blocks in the reef grid.
// The incident is fired with forced parms. Spread and recovery are driven through MapComponent_FishStock.AdvanceUrchins, the
// hourly tick's own call, so days need no 60,000 ticks. Waves' water temperature is held warm while the diver works.
public partial class ThreatsBatch
{
    private const int UrchinWidth = 20, UrchinHeight = 12, UrchinLand = 4, CullLimit = 8000;
    private const float WarmSea = 20f;
    private const string UrchinShareCase = "spearfishing.threats-urchin-barren-lowers-reef-share";
    private const string UrchinSpreadCase = "spearfishing.threats-urchin-barren-spreads";
    private const string UrchinCullCase = "spearfishing.threats-urchin-diver-culls-and-recovers";
    private const string UrchinReloadCase = "spearfishing.threats-urchin-reload-keeps-barren";
    private const string UrchinOffCase = "spearfishing.threats-urchin-switch-off-clears-barren";
    private const string UrchinClearedCase = "spearfishing.threats-urchin-culled-out-ends-outbreak";

    private static readonly PlannedCase[] UrchinPlan =
    {
        new(UrchinShareCase, Levels.Mechanical),
        new(UrchinSpreadCase, Levels.Mechanical),
        new(UrchinCullCase, Levels.Mechanical),
        new(UrchinReloadCase, Levels.Mechanical),
        new(UrchinOffCase, Levels.Mechanical),
        new(UrchinClearedCase, Levels.Mechanical),
    };

    private static readonly string[] AfterUrchinSegment = { UrchinShareCase, UrchinSpreadCase, UrchinCullCase, UrchinReloadCase, UrchinOffCase, UrchinClearedCase };

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private static string Idx(Map map, IntVec3 c) => map.cellIndices.CellToIndex(c).ToString(CultureInfo.InvariantCulture);

    private static IntVec3 FromIdx(Map map, string value) =>
        value == null ? IntVec3.Invalid : map.cellIndices.IndexToCell(int.Parse(value, CultureInfo.InvariantCulture));

    private IEnumerable<Wait> UrchinSegment(int index, BatchContext ctx)
    {
        if (index == 3)
        {
            UrchinReloaded(ctx);
            yield break;
        }
        var map = ctx.Map;
        if (TestTemperature == null)
        {
            foreach (string id in AfterUrchinSegment) ctx.Begin(id).SetupFailed("Waves' Swimming.TestTemperature was not found");
            yield break;
        }
        SetAll(true, true, true);
        var floor = MapComponent_FishStock.Of(map);
        var registry = ThreatEvents.Of(map);
        registry.End(ThreatKind.Urchins);
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, UrchinWidth, UrchinHeight);
        IntVec3 At(int x, int z) => new(area.minX + x, 0, area.minZ + z);
        var sea = area.Cells.Where(c => c.x - area.minX >= UrchinLand).ToList();
        foreach (var cell in sea) map.terrainGrid.SetTerrain(cell, TerrainDefOf.WaterOceanDeep);
        // Reef in columns 6-11 and brown kelp in 12-17, leaving bare sea at the edges; nothing else on the map is reef or kelp,
        // so the outbreak strikes here.
        foreach (var cell in map.AllCells) floor.SetMark(cell, FloorMark.Bare);
        foreach (var cell in sea)
        {
            int x = cell.x - area.minX, z = cell.z - area.minZ;
            if (z < 1 || z > UrchinHeight - 2) continue;
            if (x is >= 6 and <= 11) floor.SetMark(cell, FloorMark.Reef);
            else if (x is >= 12 and <= 17) floor.SetMark(cell, FloorMark.KelpBrown);
        }
        int body = floor.BodyAt(At(10, 5));
        floor.Stock.SetStockFraction(body, 0.5f);
        ctx.Setup($"Developer painted {sea.Count} cells of WaterOceanDeep in {area} from column {UrchinLand}, cleared the reef grid map-wide, marked reef " +
                  $"in columns 6-11 and brown kelp in 12-17 (rows 1-{UrchinHeight - 2}; {floor.ReefCellCount} reef, {floor.KelpCellCount} kelp), " +
                  $"and set the sea's stock to half");
        yield return Wait.Ticks(1);

        // The outbreak: the reef share and regrowth fall by the barren cells, which lose the catch bonus and keep their marks.
        int reefCountBefore = floor.Stock.ReefCellCount(body);
        float shareBefore = floor.Stock.ReefShare(body), regrowBefore = floor.Stock.RegrowthPerDay(body, FishStockManagement.Rule);
        bool fired = UrchinDef.Worker.TryExecute(Forced(UrchinDef, map));
        var outbreak = registry.Get(ThreatKind.Urchins);
        var barren = floor.BarrenCells.ToList();
        int reefCountAfter = floor.Stock.ReefCellCount(body);
        float shareAfter = floor.Stock.ReefShare(body), regrowAfter = floor.Stock.RegrowthPerDay(body, FishStockManagement.Rule);
        var factors = barren.Select(floor.FloorFactorAt).Distinct().ToList();
        int unmarked = barren.Count(c => floor.MarkAt(c) == FloorMark.Bare);
        float healthyFactor = floor.FloorFactorAt(sea.First(c => floor.IsReefOrKelp(c)));
        bool connected = Connected(barren);
        ctx.Begin(UrchinShareCase)
            .Expect("fired", true).Expect("barrenCells", $"{UrchinBarren.MinPatch}-{UrchinBarren.MaxPatch}").Expect("barrenConnected", true)
            .Expect("reefCountDrop", "= barren cells").Expect("shareAfter", $"< {shareBefore:0.000}").Expect("regrowthAfter", $"< {regrowBefore:0.00}")
            .Expect("barrenFloorFactors", FloorRules.BareFloorFactor.ToString(CultureInfo.InvariantCulture)).Expect("barrenCellsWithoutMark", 0)
            .Observe("fired", fired).Observe("outbreakAt", outbreak?.Cell.ToString() ?? "none").Observe("barrenCells", barren.Count).Observe("barrenConnected", connected)
            .Observe("reefCountDrop", reefCountBefore - reefCountAfter).Observe("shareBefore", shareBefore).Observe("shareAfter", shareAfter)
            .Observe("regrowthBefore", regrowBefore).Observe("regrowthAfter", regrowAfter)
            .Observe("barrenFloorFactors", string.Join(", ", factors.Select(f => f.ToString(CultureInfo.InvariantCulture)))).Observe("healthyFloorFactor", healthyFactor)
            .Observe("barrenCellsWithoutMark", unmarked)
            .Check(fired && outbreak != null && barren.Count is >= UrchinBarren.MinPatch and <= UrchinBarren.MaxPatch && connected &&
                   reefCountBefore - reefCountAfter == barren.Count && shareAfter < shareBefore && regrowAfter < regrowBefore &&
                   factors.Count == 1 && Kit.Near(factors[0], FloorRules.BareFloorFactor, 0.0001f) && healthyFactor > FloorRules.BareFloorFactor && unmarked == 0,
                "an urchin outbreak did not turn a connected patch barren, or the barren still counted toward the reef share or the catch bonus");

        // Spread: nothing until the 3 days are up, then one reef or kelp cell beside the barren.
        int hoursToSpread = floor.HoursToUrchinSpread;
        var before = barren.ToHashSet();
        int early = 0;
        for (int h = 0; h < hoursToSpread - 1; h++) early += floor.AdvanceUrchins(1);
        int due = floor.AdvanceUrchins(1);
        var added = floor.BarrenCells.Where(c => !before.Contains(c)).ToList();
        bool beside = added.All(c => GenAdj.CardinalDirections.Any(d => before.Contains(c + d)));
        bool onFloor = added.All(c => floor.MarkAt(c) != FloorMark.Bare);
        ctx.Begin(UrchinSpreadCase)
            .Expect("hoursToFirstSpread", $"<= {UrchinBarren.SpreadIntervalHours}").Expect("spreadsBeforeDue", 0).Expect("spreadsWhenDue", 1)
            .Expect("newBarrenCells", 1).Expect("besideTheBarren", true).Expect("onReefOrKelp", true).Expect("hoursToNextSpread", UrchinBarren.SpreadIntervalHours)
            .Observe("hoursToFirstSpread", hoursToSpread).Observe("spreadsBeforeDue", early).Observe("spreadsWhenDue", due).Observe("newBarrenCells", added.Count)
            .Observe("newBarrenCell", added.Count == 0 ? "none" : string.Join(", ", added)).Observe("besideTheBarren", beside).Observe("onReefOrKelp", onFloor)
            .Observe("hoursToNextSpread", floor.HoursToUrchinSpread)
            .Check(hoursToSpread is > 0 and <= UrchinBarren.SpreadIntervalHours && early == 0 && due == 1 && added.Count == 1 && beside && onFloor &&
                   floor.HoursToUrchinSpread == UrchinBarren.SpreadIntervalHours,
                "the barren did not spread to one reef or kelp cell beside it after 3 days, or spread before");

        // A diver culls on their own: one cell is enough, then the diver's work is turned off.
        var diver = Kit.Worker(ctx, At(1, 5), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        var giver = (WorkGiver_CullUrchins)DefDatabase<WorkGiverDef>.GetNamed("Spearfishing_CullUrchins").Worker;
        TestTemperature.SetValue(null, WarmSea);
        var target = floor.BarrenCells.OrderBy(c => c.x).First();
        bool offered = giver.HasJobOnCell(diver, target);
        float MeleeXp() => diver.skills.GetSkill(SkillDefOf.Melee).XpTotalEarned + diver.skills.GetSkill(SkillDefOf.Melee).xpSinceLastLevel;
        float xpBefore = MeleeXp();
        int barrenBefore = floor.BarrenCellCount;
        bool sawJob = false;
        var work = Wait.Until(() =>
        {
            sawJob |= diver.CurJobDef == UrchinDefOf.Spearfishing_CullUrchinsJob;
            return floor.RecoveringCellCount > 0;
        }, CullLimit, Kit.KeepRested(diver));
        try
        {
            yield return work;
        }
        finally
        {
            TestTemperature.SetValue(null, null);
        }
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        float xpGained = MeleeXp() - xpBefore;
        var culled = sea.FirstOrDefault(floor.IsRecovering);
        FloorMark culledMark = culled.IsValid ? floor.MarkAt(culled) : FloorMark.Bare;
        int hoursToRecover = culled.IsValid ? floor.HoursToRecover(culled) : -1;
        string recoveringBefore = "none", recoveredAfter = "none";
        if (culled.IsValid && hoursToRecover > 0)
        {
            for (int h = 0; h < hoursToRecover - 1; h++) floor.AdvanceUrchins(1);
            recoveringBefore = $"recovering {floor.IsRecovering(culled)}, counts {floor.IsReefOrKelp(culled)}, live {floor.LiveMarkAt(culled)}";
            floor.AdvanceUrchins(1);
            recoveredAfter = $"recovering {floor.IsRecovering(culled)}, counts {floor.IsReefOrKelp(culled)}, live {floor.LiveMarkAt(culled)}";
        }
        ctx.Begin(UrchinCullCase).Subject(diver)
            .Expect("offeredBarrenCell", true).Expect("sawCullJob", true).Expect("meleeXpGained", "> 0").Expect("barrenCellsCulled", ">= 1")
            .Expect("hoursToRecover", UrchinBarren.RecoveryHours)
            .Expect("hourBeforeRecovery", "recovering True, counts False, live Bare").Expect("afterRecovery", $"recovering False, counts True, live {culledMark}")
            .Observe("offeredBarrenCell", offered).Observe("sawCullJob", sawJob).Observe("timedOut", work.TimedOut).Observe("meleeXpGained", xpGained)
            .Observe("barrenCellsCulled", barrenBefore - floor.BarrenCellCount).Observe("culledCell", culled.IsValid ? culled.ToString() : "none")
            .Observe("hoursToRecover", hoursToRecover).Observe("hourBeforeRecovery", recoveringBefore).Observe("afterRecovery", recoveredAfter)
            .Check(offered && sawJob && xpGained > 0f && culled.IsValid && culledMark != FloorMark.Bare && hoursToRecover == UrchinBarren.RecoveryHours &&
                   recoveringBefore == "recovering True, counts False, live Bare" && recoveredAfter == $"recovering False, counts True, live {culledMark}",
                "a diver did not cull a barren cell on their own with Melee experience, or the cell did not regrow 5 days later");

        // Before saving: cull one more cell by hand so a recovering cell is saved too.
        var recovering = floor.BarrenCells.OrderBy(c => c.x).First();
        floor.CullUrchins(recovering);
        ctx.Remember("urchinBarren", string.Join(";", floor.BarrenCells.Select(c => Idx(map, c)).OrderBy(s => s)));
        ctx.Remember("urchinRecovering", Idx(map, recovering));
        ctx.Remember("urchinRecoveringHours", floor.HoursToRecover(recovering).ToString(CultureInfo.InvariantCulture));
        ctx.Remember("urchinSpreadHours", floor.HoursToUrchinSpread.ToString(CultureInfo.InvariantCulture));
        ctx.Remember("urchinBody", Idx(map, At(10, 5)));
        ctx.Remember("urchinReefCount", floor.Stock.ReefCellCount(body).ToString(CultureInfo.InvariantCulture));
        ctx.Setup($"Developer culled {recovering} by hand so a recovering cell is saved; {floor.BarrenCellCount} barren cells remain");
        yield return Wait.Reload();
    }

    private static bool Connected(List<IntVec3> cells)
    {
        if (cells.Count == 0) return false;
        var set = cells.ToHashSet();
        var seen = new HashSet<IntVec3> { cells[0] };
        var stack = new Stack<IntVec3>();
        stack.Push(cells[0]);
        while (stack.Count > 0)
        {
            var c = stack.Pop();
            foreach (var d in GenAdj.CardinalDirections)
                if (set.Contains(c + d) && seen.Add(c + d)) stack.Push(c + d);
        }
        return seen.Count == set.Count;
    }

    private static void UrchinReloaded(BatchContext ctx)
    {
        var map = ctx.Map;
        var floor = MapComponent_FishStock.Of(map);
        var registry = ThreatEvents.Of(map);
        string barrenSaved = ctx.Recall("urchinBarren") ?? "not recorded";
        string barrenNow = string.Join(";", floor.BarrenCells.Select(c => Idx(map, c)).OrderBy(s => s));
        var recovering = FromIdx(map, ctx.Recall("urchinRecovering"));
        int hoursSaved = int.Parse(ctx.Recall("urchinRecoveringHours") ?? "-1", CultureInfo.InvariantCulture);
        int spreadSaved = int.Parse(ctx.Recall("urchinSpreadHours") ?? "-1", CultureInfo.InvariantCulture);
        int hoursNow = recovering.IsValid ? floor.HoursToRecover(recovering) : -1;
        int body = floor.BodyAt(FromIdx(map, ctx.Recall("urchinBody")));
        string reefCountSaved = ctx.Recall("urchinReefCount") ?? "not recorded";
        int reefCountNow = floor.Stock.ReefCellCount(body);
        // An hourly tick may fall between remembering and saving, so a count may be one hour lower.
        bool hoursKept = hoursNow >= 0 && hoursSaved - hoursNow is 0 or 1;
        bool spreadKept = spreadSaved - floor.HoursToUrchinSpread is 0 or 1;
        ctx.Begin(UrchinReloadCase)
            .Expect("barrenCells", barrenSaved).Expect("outbreakActive", true).Expect("recoveringHours", $"{hoursSaved} (or one less)")
            .Expect("hoursToSpread", $"{spreadSaved} (or one less)").Expect("reefCount", reefCountSaved)
            .Observe("barrenCells", barrenNow).Observe("outbreakActive", registry.IsActive(ThreatKind.Urchins)).Observe("recoveringHours", hoursNow)
            .Observe("hoursToSpread", floor.HoursToUrchinSpread).Observe("reefCount", reefCountNow)
            .Check(barrenNow.Length > 0 && barrenNow == barrenSaved && registry.IsActive(ThreatKind.Urchins) && hoursKept && spreadKept &&
                   reefCountNow.ToString(CultureInfo.InvariantCulture) == reefCountSaved,
                "the urchin barren, its recovering cell or the reef count were not kept through a save and reload");

        // Switching urchins off gives every barren and recovering cell back at once, and the reef count with them.
        var grazed = floor.BarrenCells.Append(recovering).ToList();
        int grazedCount = floor.BarrenCellCount + floor.RecoveringCellCount;
        int lettersBeforeOff = Find.LetterStack.LettersListForReading.Count;
        ThreatEvents.Set(ThreatKind.Urchins, false);
        int lettersOff = Find.LetterStack.LettersListForReading.Count - lettersBeforeOff;
        int barrenOff = floor.BarrenCellCount, recoveringOff = floor.RecoveringCellCount;
        int reefCountOff = floor.Stock.ReefCellCount(body);
        bool allBack = grazed.All(floor.IsReefOrKelp);
        ThreatEvents.Set(ThreatKind.Urchins, true);
        ctx.Begin(UrchinOffCase)
            .Expect("barrenCells", 0).Expect("recoveringCells", 0).Expect("outbreakActive", false).Expect("grazedCellsBack", true)
            .Expect("reefCountRise", grazedCount).Expect("barrenAfterSwitchOn", 0).Expect("lettersSent", 0)
            .Observe("barrenCells", barrenOff).Observe("recoveringCells", recoveringOff).Observe("outbreakActive", registry.IsActive(ThreatKind.Urchins))
            .Observe("grazedCellsBack", allBack).Observe("reefCountRise", reefCountOff - reefCountNow).Observe("barrenAfterSwitchOn", floor.BarrenCellCount)
            .Observe("lettersSent", lettersOff)
            .Check(barrenOff == 0 && recoveringOff == 0 && !registry.IsActive(ThreatKind.Urchins) && allBack && reefCountOff - reefCountNow == grazedCount &&
                   floor.BarrenCellCount == 0 && lettersOff == 0,
                "turning the urchin switch off did not give every barren and recovering cell back at once, or it sent a letter");

        // Culled out: a fresh outbreak, every barren cell culled by hand. The last cull ends the outbreak; the culled cells keep
        // recovering on their own time, the last cull sends a positive letter, and the reef nursery's expand tool refuses a culled cell.
        bool fired = UrchinDef.Worker.TryExecute(Forced(UrchinDef, map));
        var cells = floor.BarrenCells.ToList();
        int lettersBefore = Find.LetterStack.LettersListForReading.Count;
        int lettersBeforeLast = 0;
        bool activeBeforeLast = false;
        for (int i = 0; i < cells.Count; i++)
        {
            if (i == cells.Count - 1)
            {
                activeBeforeLast = registry.IsActive(ThreatKind.Urchins);
                lettersBeforeLast = Find.LetterStack.LettersListForReading.Count;
            }
            floor.CullUrchins(cells[i]);
        }
        bool activeAfter = registry.IsActive(ThreatKind.Urchins);
        int recoveringAfter = floor.RecoveringCellCount;
        var letters = Find.LetterStack.LettersListForReading;
        var letter = letters.Count > lettersBeforeLast ? letters[letters.Count - 1] : null;
        string label = letter?.Label.ToString() ?? "none", text = (letter as ChoiceLetter)?.Text.ToString() ?? "none";
        bool positive = letter?.def == LetterDefOf.PositiveEvent;
        int lettersEarlier = lettersBeforeLast - lettersBefore, lettersLast = letters.Count - lettersBeforeLast;
        string refusal = cells.Count > 0 ? new Designator_ReefNurseryExpand().CanDesignateCell(cells[0]).Reason ?? "accepted" : "none";
        string refusalExpected = "Spearfishing_RestoreRefused_Recovering".Translate();
        ctx.Begin(UrchinClearedCase)
            .Expect("fired", true).Expect("activeBeforeLastCull", true).Expect("activeAfterLastCull", false).Expect("recoveringCells", cells.Count)
            .Expect("lettersBeforeLastCull", 0).Expect("lettersOnLastCull", 1).Expect("letter", "Urchins culled (positive): ... in the sea ...")
            .Expect("restoreRefusal", refusalExpected)
            .Observe("fired", fired).Observe("barrenCells", cells.Count).Observe("activeBeforeLastCull", activeBeforeLast).Observe("activeAfterLastCull", activeAfter)
            .Observe("recoveringCells", recoveringAfter).Observe("lettersBeforeLastCull", lettersEarlier).Observe("lettersOnLastCull", lettersLast)
            .Observe("letter", $"{label} ({(positive ? "positive" : letter?.def?.defName ?? "none")}): {text}").Observe("restoreRefusal", refusal)
            .Check(fired && cells.Count > 0 && activeBeforeLast && !activeAfter && recoveringAfter == cells.Count &&
                   lettersEarlier == 0 && lettersLast == 1 && label == "Urchins culled" && positive && text.Contains("in the sea") && refusal == refusalExpected,
                "culling the last barren cell did not end the outbreak with one letter, ending it cut the culled cells' recovery short, or the reef nursery's expand tool did not say a culled cell is growing back");
        // Leave the map clean of grazing for any later batch, then the switches as they were.
        floor.EndBarren(andRecovering: true);
        ManagementGate.Set(bool.Parse(ctx.Recall("managementBefore") ?? "True"));
        ThreatEvents.Set(ThreatKind.Urchins, bool.Parse(ctx.Recall("urchinsBefore") ?? "True"));
        ThreatEvents.Set(ThreatKind.InvasivePredators, bool.Parse(ctx.Recall("predatorsBefore") ?? "True"));
    }
}
