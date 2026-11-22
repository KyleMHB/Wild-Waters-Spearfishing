using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: threat events ticket 01 (spec stories 1-6, ADR 0015 revised): the urchin and invasive predator incidents
// can fire only while their own switch and fish stock management are both on, never before day 15, never on a map with no
// target (urchins need reef or kelp in the sea, predators any fishing water) and never while an outbreak of that kind is
// active there. Firing records the outbreak in the map's registry and sends a letter naming the water. Turning a kind's switch
// off ends only that kind's outbreak, turning management off ends both, and turning either back on brings nothing back. A
// save and reload keeps the registry, and a switch turned off without the game noticing (as at the main menu) ends that
// kind's outbreak when the map loads.
// Mechanical setup: every fishing water cell of the map is turned to soil and the reef grid cleared, so the map has no target;
// then a cleared area gets deep ocean and a deep lake, and later one reef cell. Incidents are checked and fired with forced
// parms, which skip the storyteller's day and refire limits but still run the worker's own checks. CanFireNow caches its
// answer for the tick, so each state change waits a tick before asking again, and CanFire clears the cache an earlier game
// in the same launch may have left at the same tick number.
//
// Ticket 02's urchin barren cases run in segments 2 and 3 (ThreatsBatch.Urchins.cs).
public partial class ThreatsBatch : Batch
{
    private const int Width = 16, Height = 10, Land = 4;
    private const string NoTargetCase = "spearfishing.threats-refuse-no-target";
    private const string SwitchesCase = "spearfishing.threats-fire-only-with-switches";
    private const string FireCase = "spearfishing.threats-fire-records-and-letters";
    private const string ActiveCase = "spearfishing.threats-refuse-while-active";
    private const string SwitchOffCase = "spearfishing.threats-switch-off-ends-outbreak";
    private const string ReloadCase = "spearfishing.threats-reload-keeps-registry";

    public override string Id => "spearfishing-threats";
    public override int SegmentCount => 4;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase(NoTargetCase, Levels.Mechanical),
        new PlannedCase(SwitchesCase, Levels.Mechanical),
        new PlannedCase(FireCase, Levels.Mechanical),
        new PlannedCase(ActiveCase, Levels.Mechanical),
        new PlannedCase(SwitchOffCase, Levels.Mechanical),
        new PlannedCase(ReloadCase, Levels.Mechanical),
    }.Concat(UrchinPlan).ToArray();

    private static IncidentDef UrchinDef => DefDatabase<IncidentDef>.GetNamed("Spearfishing_Urchins");
    private static IncidentDef PredatorDef => DefDatabase<IncidentDef>.GetNamed("Spearfishing_InvasivePredators");

    private static IncidentParms Forced(IncidentDef def, Map map)
    {
        var parms = StorytellerUtility.DefaultParmsNow(def.category, map);
        parms.forced = true;
        return parms;
    }

    // Vanilla's CanFireNow caches its answer for one game tick (lastCheckCanRunTick), on a worker shared by every game in the
    // launch and whatever the target. In run-all an earlier game's answer at the same tick number came back here, so each
    // question clears it first. Gameplay is unaffected: TryExecuteWorker asks ThreatEvents.CanStart again.
    private static readonly AccessTools.FieldRef<IncidentWorker, int> LastCheckTick =
        AccessTools.FieldRefAccess<IncidentWorker, int>("lastCheckCanRunTick"); // not translated

    private static bool CanFire(IncidentDef def, Map map)
    {
        LastCheckTick(def.Worker) = -1;
        return def.Worker.CanFireNow(Forced(def, map));
    }

    private static void SetAll(bool management, bool urchins, bool predators)
    {
        ManagementGate.Set(management);
        ThreatEvents.Set(ThreatKind.Urchins, urchins);
        ThreatEvents.Set(ThreatKind.InvasivePredators, predators);
    }

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        if (index == 1)
        {
            Reloaded(ctx);
            yield break;
        }
        if (index >= 2)
        {
            foreach (var w in UrchinSegment(index, ctx)) yield return w;
            yield break;
        }
        var map = ctx.Map;
        var settings = SpearfishingMod.Settings;
        ctx.Remember("managementBefore", settings.fishStockManagement.ToString());
        ctx.Remember("urchinsBefore", settings.urchinEvents.ToString());
        ctx.Remember("predatorsBefore", settings.invasivePredatorEvents.ToString());
        SetAll(true, true, true);
        var floor = MapComponent_FishStock.Of(map);
        var registry = ThreatEvents.Of(map);

        // No target anywhere: every fishing water cell becomes soil and the reef grid is cleared.
        var water = map.AllCells.Where(c => floor.BodyAt(c) >= 0).ToList();
        foreach (var cell in water) map.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
        foreach (var cell in map.AllCells) floor.SetMark(cell, FloorMark.Bare);
        ctx.Setup($"Developer turned all {water.Count} fishing water cells of the map to Soil and cleared the reef grid");
        yield return Wait.Ticks(1);
        bool urchinsNone = CanFire(UrchinDef, map), predatorsNone = CanFire(PredatorDef, map);
        int bodiesNone = floor.Stock.BodyCount;

        // A sea with no reef or kelp, and a lake: predators may come, urchins not.
        var area = Kit.Area(ctx, Width, Height);
        IntVec3 At(int x, int z) => new(area.minX + x, 0, area.minZ + z);
        var sea = area.Cells.Where(c => c.x - area.minX >= Land).ToList();
        foreach (var cell in sea) map.terrainGrid.SetTerrain(cell, TerrainDefOf.WaterOceanDeep);
        var lake = new List<IntVec3>();
        for (int x = 0; x < 2; x++)
            for (int z = 0; z < 2; z++)
                lake.Add(At(x, z));
        foreach (var cell in lake) map.terrainGrid.SetTerrain(cell, TerrainDefOf.WaterDeep);
        ctx.Setup($"Developer painted {sea.Count} cells of WaterOceanDeep in {area} from column {Land} and a 2x2 WaterDeep lake at {At(0, 0)}");
        yield return Wait.Ticks(1);
        bool urchinsBareSea = CanFire(UrchinDef, map), predatorsWater = CanFire(PredatorDef, map);
        IntVec3 reef = At(10, 5);
        floor.SetMark(reef, FloorMark.Reef);
        floor.SetMark(At(11, 5), FloorMark.KelpBrown);
        // Ticket 02: the outbreak grazes the connected reef and kelp, so a separate reef cell stays a target while it is active.
        floor.SetMark(At(14, 2), FloorMark.Reef);
        ctx.Setup($"Marked reef at {reef} and {At(14, 2)}, and brown kelp at {At(11, 5)}");
        yield return Wait.Ticks(1);
        bool urchinsReef = CanFire(UrchinDef, map);
        ctx.Begin(NoTargetCase)
            .Expect("urchinsNoWater", false).Expect("predatorsNoWater", false).Expect("urchinsBareSea", false).Expect("predatorsWithWater", true)
            .Expect("urchinsWithReef", true)
            .Observe("bodiesNoWater", bodiesNone).Observe("urchinsNoWater", urchinsNone).Observe("predatorsNoWater", predatorsNone)
            .Observe("urchinsBareSea", urchinsBareSea).Observe("predatorsWithWater", predatorsWater).Observe("urchinsWithReef", urchinsReef)
            .Check(!urchinsNone && !predatorsNone && !urchinsBareSea && predatorsWater && urchinsReef,
                "an incident fired with no target, or refused a map that had one");

        // The switch matrix, for both kinds: only both on lets an incident fire.
        var states = new (string name, bool management, bool urchins, bool predators)[]
        {
            ("allOn", true, true, true), ("urchinsOff", true, false, true), ("predatorsOff", true, true, false), ("managementOff", false, true, true),
        };
        var results = new Dictionary<string, (bool urchins, bool predators)>();
        foreach (var state in states)
        {
            SetAll(state.management, state.urchins, state.predators);
            yield return Wait.Ticks(1);
            results[state.name] = (CanFire(UrchinDef, map), CanFire(PredatorDef, map));
        }
        SetAll(true, true, true);
        yield return Wait.Ticks(1);
        // Story 5: unforced, the storyteller's own parms refuse before day 15.
        int daysPassed = GenDate.DaysPassedSinceSettle;
        LastCheckTick(UrchinDef.Worker) = -1;
        LastCheckTick(PredatorDef.Worker) = -1;
        bool unforcedEarly = UrchinDef.Worker.CanFireNow(StorytellerUtility.DefaultParmsNow(UrchinDef.category, map)) ||
                             PredatorDef.Worker.CanFireNow(StorytellerUtility.DefaultParmsNow(PredatorDef.category, map));
        string Pair((bool u, bool p) r) => $"urchins {r.u}, predators {r.p}";
        bool matrixOk = results["allOn"] == (true, true) && results["urchinsOff"] == (false, true) && results["predatorsOff"] == (true, false) &&
                        results["managementOff"] == (false, false);
        ctx.Begin(SwitchesCase)
            .Expect("allOn", Pair((true, true))).Expect("urchinsOff", Pair((false, true))).Expect("predatorsOff", Pair((true, false)))
            .Expect("managementOff", Pair((false, false))).Expect("category", "Misc, Misc").Expect("earliestDay", "15, 15")
            .Expect("unforcedBeforeDay15", daysPassed < 15 ? "False" : "not checked")
            .Observe("allOn", Pair(results["allOn"])).Observe("urchinsOff", Pair(results["urchinsOff"])).Observe("predatorsOff", Pair(results["predatorsOff"]))
            .Observe("managementOff", Pair(results["managementOff"])).Observe("category", $"{UrchinDef.category.defName}, {PredatorDef.category.defName}")
            .Observe("earliestDay", $"{UrchinDef.earliestDay}, {PredatorDef.earliestDay}").Observe("minRefireDays", $"{UrchinDef.minRefireDays}, {PredatorDef.minRefireDays}")
            .Observe("baseChance", $"{UrchinDef.baseChance}, {PredatorDef.baseChance}").Observe("daysPassed", daysPassed)
            .Observe("unforcedBeforeDay15", daysPassed < 15 ? unforcedEarly.ToString() : "not checked")
            .Check(matrixOk && UrchinDef.category == IncidentCategoryDefOf.Misc && PredatorDef.category == IncidentCategoryDefOf.Misc &&
                   UrchinDef.earliestDay == 15 && PredatorDef.earliestDay == 15 && (daysPassed >= 15 || !unforcedEarly),
                "an incident could fire with its switch or fish stock management off, or not with both on, or before day 15");

        // Fire both: the registry records each outbreak and a letter names the water.
        string Fire(IncidentDef def, ThreatKind kind, out string letterLabel, out string letterText)
        {
            int before = Find.LetterStack.LettersListForReading.Count;
            bool fired = def.Worker.TryExecute(Forced(def, map));
            var letters = Find.LetterStack.LettersListForReading;
            var letter = letters.Count > before ? letters[letters.Count - 1] : null;
            letterLabel = letter?.Label.ToString() ?? "none";
            letterText = (letter as ChoiceLetter)?.Text.ToString() ?? "none";
            var outbreak = registry.Get(kind);
            return outbreak == null ? $"fired {fired}, none active" : $"fired {fired}, active at {outbreak.Cell}";
        }
        string urchinResult = Fire(UrchinDef, ThreatKind.Urchins, out string urchinLabel, out string urchinText);
        string predatorResult = Fire(PredatorDef, ThreatKind.InvasivePredators, out string predatorLabel, out string predatorText);
        var urchinOutbreak = registry.Get(ThreatKind.Urchins);
        var predatorOutbreak = registry.Get(ThreatKind.InvasivePredators);
        string urchinWater = urchinOutbreak == null ? "none" : FryRelease.WaterLabel(map, urchinOutbreak.Cell);
        string predatorWater = predatorOutbreak == null ? "none" : FryRelease.WaterLabel(map, predatorOutbreak.Cell);
        string predatorName = predatorOutbreak == null ? "none" : PredatorThreat.PredatorName(map, predatorOutbreak.Cell);
        // The struck cell is barren now (ticket 02), so it keeps its mark but no longer counts as reef or kelp.
        bool urchinOnReef = urchinOutbreak != null && floor.MarkAt(urchinOutbreak.Cell) != FloorMark.Bare;
        bool predatorInWater = predatorOutbreak != null && floor.BodyAt(predatorOutbreak.Cell) >= 0;
        ctx.Begin(FireCase)
            .Expect("urchinsActiveOnReefOrKelp", true).Expect("urchinWater", "sea").Expect("predatorsActiveInWater", true)
            .Expect("urchinLetterNamesWater", true).Expect("predatorLetterNamesWaterAndFish", true)
            .Observe("urchins", urchinResult).Observe("predators", predatorResult).Observe("urchinsActiveOnReefOrKelp", urchinOnReef)
            .Observe("urchinWater", urchinWater).Observe("predatorsActiveInWater", predatorInWater).Observe("predatorWater", predatorWater)
            .Observe("predatorName", predatorName).Observe("urchinLetter", $"{urchinLabel}: {urchinText}").Observe("predatorLetter", $"{predatorLabel}: {predatorText}")
            .Observe("urchinLetterNamesWater", urchinText.Contains("the " + urchinWater))
            .Observe("predatorLetterNamesWaterAndFish", predatorText.Contains("the " + predatorWater) && predatorLabel.Contains(predatorName))
            .Check(urchinOnReef && urchinWater == "sea" && predatorInWater && urchinText.Contains("the " + urchinWater) &&
                   predatorText.Contains("the " + predatorWater) && predatorLabel.Contains(predatorName) && !predatorText.Contains("{"),
                "firing did not record an outbreak in the registry or send a letter naming the water");

        // Active: neither fires again, though both still have targets.
        yield return Wait.Ticks(1);
        bool urchinsAgain = CanFire(UrchinDef, map), predatorsAgain = CanFire(PredatorDef, map);
        bool urchinsHaveTarget = ThreatEvents.Urchins.TryFindTarget(map, out _), predatorsHaveTarget = ThreatEvents.InvasivePredators.TryFindTarget(map, out _);
        ctx.Begin(ActiveCase)
            .Expect("urchinsFireAgain", false).Expect("predatorsFireAgain", false).Expect("targetsLeft", "True, True").Expect("activeCount", 2)
            .Observe("urchinsFireAgain", urchinsAgain).Observe("predatorsFireAgain", predatorsAgain)
            .Observe("targetsLeft", $"{urchinsHaveTarget}, {predatorsHaveTarget}").Observe("activeCount", registry.Count)
            .Check(!urchinsAgain && !predatorsAgain && urchinsHaveTarget && predatorsHaveTarget && registry.Count == 2,
                "an incident could fire while its kind was already active on the map");

        // Switching off: the urchin switch ends only urchins and turning it back on brings nothing back; management off ends
        // predators too. Running the gate and the end action again changes nothing.
        ThreatEvents.Set(ThreatKind.Urchins, false);
        string afterUrchinsOff = $"urchins {registry.IsActive(ThreatKind.Urchins)}, predators {registry.IsActive(ThreatKind.InvasivePredators)}";
        ThreatEvents.Set(ThreatKind.Urchins, true);
        string afterUrchinsOn = $"urchins {registry.IsActive(ThreatKind.Urchins)}, predators {registry.IsActive(ThreatKind.InvasivePredators)}";
        ManagementGate.Set(false);
        string afterManagementOff = $"urchins {registry.IsActive(ThreatKind.Urchins)}, predators {registry.IsActive(ThreatKind.InvasivePredators)}";
        ManagementGate.Apply(map);
        ThreatEvents.EndDisallowed(map);
        ManagementGate.Set(true);
        ManagementGate.Apply(map);
        string afterManagementOn = $"urchins {registry.IsActive(ThreatKind.Urchins)}, predators {registry.IsActive(ThreatKind.InvasivePredators)}";
        ctx.Begin(SwitchOffCase)
            .Expect("afterUrchinsOff", "urchins False, predators True").Expect("afterUrchinsOn", "urchins False, predators True")
            .Expect("afterManagementOff", "urchins False, predators False").Expect("afterManagementOnAndRepeats", "urchins False, predators False")
            .Observe("afterUrchinsOff", afterUrchinsOff).Observe("afterUrchinsOn", afterUrchinsOn).Observe("afterManagementOff", afterManagementOff)
            .Observe("afterManagementOnAndRepeats", afterManagementOn)
            .Check(afterUrchinsOff == "urchins False, predators True" && afterUrchinsOn == afterUrchinsOff &&
                   afterManagementOff == "urchins False, predators False" && afterManagementOn == afterManagementOff,
                "switching an event or fish stock management off did not end its outbreak, or switching on brought one back");

        // Save and reload: both kinds active again, then the urchin switch is turned off behind the game's back, as at the main
        // menu. After loading, predators are kept as saved and urchins ended at the map's FinalizeInit.
        yield return Wait.Ticks(1);
        Fire(UrchinDef, ThreatKind.Urchins, out _, out _);
        Fire(PredatorDef, ThreatKind.InvasivePredators, out _, out _);
        var kept = registry.Get(ThreatKind.InvasivePredators);
        ctx.Remember("urchinsActiveBeforeSave", registry.IsActive(ThreatKind.Urchins).ToString());
        ctx.Remember("predatorCell", kept == null ? "none" : kept.Cell.ToString());
        ctx.Remember("predatorStart", kept == null ? "none" : kept.StartTick.ToString(CultureInfo.InvariantCulture));
        settings.urchinEvents = false;
        ctx.Setup("Fired both incidents again, then set the urchin switch off directly (no hook, as at the main menu) before saving");
        yield return Wait.Reload();
    }

    private static void Reloaded(BatchContext ctx)
    {
        var map = ctx.Map;
        var registry = ThreatEvents.Of(map);
        var kept = registry.Get(ThreatKind.InvasivePredators);
        string cell = kept == null ? "none" : kept.Cell.ToString();
        string start = kept == null ? "none" : kept.StartTick.ToString(CultureInfo.InvariantCulture);
        bool urchins = registry.IsActive(ThreatKind.Urchins);
        string savedCell = ctx.Recall("predatorCell") ?? "not recorded", savedStart = ctx.Recall("predatorStart") ?? "not recorded";
        string urchinsBefore = ctx.Recall("urchinsActiveBeforeSave") ?? "not recorded";
        ctx.Begin(ReloadCase)
            .Expect("urchinsActiveBeforeSave", "True").Expect("predatorCell", savedCell).Expect("predatorStartTick", savedStart).Expect("urchinsAfterLoad", false)
            .Observe("urchinsActiveBeforeSave", urchinsBefore).Observe("predatorCell", cell).Observe("predatorStartTick", start).Observe("urchinsAfterLoad", urchins)
            .Check(urchinsBefore == "True" && savedCell != "none" && cell == savedCell && start == savedStart && !urchins,
                "the outbreak registry was not kept through a save and reload, or a switch turned off before loading did not end its outbreak");
        SpearfishingMod.Settings.urchinEvents = true;
        ManagementGate.Set(bool.Parse(ctx.Recall("managementBefore") ?? "True"));
        ThreatEvents.Set(ThreatKind.Urchins, bool.Parse(ctx.Recall("urchinsBefore") ?? "True"));
        ThreatEvents.Set(ThreatKind.InvasivePredators, bool.Parse(ctx.Recall("predatorsBefore") ?? "True"));
    }
}
