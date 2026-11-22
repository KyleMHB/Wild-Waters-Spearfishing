using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: threat events ticket 03 (spec stories 17-26, ADR 0017): an invasive predator outbreak gives one body
// of fishing water a predator count. It cuts that water's regrowth by half of count / maximum, shown on the zone's inspect
// panel ("Invasive lionfish: 40, cutting regrowth by 20%") and in the regrowth tooltip, and never changes the stock or
// capacity. A diver's successful catches there are predators with chance count / maximum: each lowers the count by one and
// still lands as raw fish. Culling the last one ends the outbreak with a letter. Lakes get snakeheads. Switching the event
// off clears the count at once, and a save and reload keeps it.
// Mechanical setup: a land strip beside deep sea, and a 3x3 deep lake on the land. The outbreak is started through the
// registry at a chosen cell (the incident worker picks a random one; ticket 01's spearfishing-threats batch covers firing),
// and the count is set directly where a case needs a known one. Waves' developer test temperature pins the water at 20 C
// for the diver, who is held rested.
public class PredatorsBatch : Batch
{
    private const int Width = 20, Height = 12, Land = 6, TripLimit = 30000;
    private const float WarmSea = 20f;
    private const string CutCase = "spearfishing.predators-cut-regrowth";
    private const string LakeCase = "spearfishing.predators-lake-snakeheads-and-switch-off";
    private const string CullCase = "spearfishing.predators-diver-culls";
    private const string LastCase = "spearfishing.predators-last-cull-letter";
    private const string ReloadCase = "spearfishing.predators-reload-keeps-count";
    private const string FishDrawnCase = "spearfishing.predators-fish-drawn";

    public override string Id => "spearfishing-predators";
    public override int SegmentCount => 2;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase(LakeCase, Levels.Mechanical),
        new PlannedCase(CutCase, Levels.Mechanical),
        new PlannedCase(FishDrawnCase, Levels.PlayerWorkflow),
        new PlannedCase(CullCase, Levels.PlayerWorkflow),
        new PlannedCase(LastCase, Levels.PlayerWorkflow),
        new PlannedCase(ReloadCase, Levels.Mechanical),
    };

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private static string PredatorLine(Zone_Spearfishing zone) =>
        zone?.GetInspectString().Split('\n').FirstOrDefault(l => l.StartsWith("Invasive")) ?? "none";

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        if (index == 1)
        {
            Reloaded(ctx);
            yield break;
        }
        var map = ctx.Map;
        var settings = SpearfishingMod.Settings;
        ctx.Remember("managementBefore", settings.fishStockManagement.ToString());
        ctx.Remember("predatorsBefore", settings.invasivePredatorEvents.ToString());
        ManagementGate.Set(true);
        ThreatEvents.Set(ThreatKind.InvasivePredators, true);
        ctx.Setup("Developer turned fish stock management and invasive predator events on");
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked);
            yield break;
        }
        Kit.Research(ctx, "Spearfishing_Spearfishing");
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        IntVec3 At(int x, int z) => new(area.minX + x, 0, area.minZ + z);
        var sea = area.Cells.Where(c => c.x - area.minX >= Land && !c.InNoZoneEdgeArea(map)).ToList();
        foreach (var c in sea) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        var lake = new List<IntVec3>();
        for (int x = 1; x < 4; x++)
            for (int z = 7; z < 10; z++)
                lake.Add(At(x, z));
        foreach (var c in lake) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterDeep);
        ctx.Setup($"Developer painted {sea.Count} cells of WaterOceanDeep in {area} from column {Land} and a 3x3 WaterDeep lake at {At(1, 7)}");
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(lake);
        var lakeZone = map.zoneManager.ZoneAt(lake[0]) as Zone_Spearfishing;
        var fishStock = MapComponent_FishStock.Of(map);
        var model = fishStock.Stock;
        var registry = ThreatEvents.Of(map);
        int lakeBody = fishStock.BodyAt(lake[4]), seaBody = fishStock.BodyAt(sea[0]);
        model.SetStockFraction(lakeBody, 0.5f);
        model.SetStockFraction(seaBody, 0.7f);
        ctx.Setup($"Developer zoned the lake ({lakeZone?.Cells.Count ?? 0} cells), set its stock to half and the sea's to 0.7");
        if (!Kit.Require(ctx, LakeCase, (lakeZone != null && lakeBody >= 0 && seaBody >= 0 && lakeBody != seaBody, "the lake and sea are separate bodies and the lake is zoned")))
        {
            Kit.SkipRemaining(ctx, this, "the setup failed", CoverageReasons.Blocked);
            yield break;
        }

        // A lake gets snakeheads; switching the event off clears them and the cut, and switching on brings nothing back.
        float lakeRegrowthClear = model.RegrowthPerDay(lakeBody, FishStockManagement.Rule);
        bool lakeStarted = registry.Start(ThreatKind.InvasivePredators, lake[4]) != null;
        string lakeLine = PredatorLine(lakeZone);
        float lakeCount = model.Predators(lakeBody), lakeMax = model.PredatorMaximum, lakeCut = model.PredatorCut(lakeBody);
        float lakeRegrowthCut = model.RegrowthPerDay(lakeBody, FishStockManagement.Rule);
        ThreatEvents.Set(ThreatKind.InvasivePredators, false);
        bool offActive = registry.IsActive(ThreatKind.InvasivePredators), offAny = model.HasPredators;
        string offLine = PredatorLine(lakeZone);
        float offRegrowth = model.RegrowthPerDay(lakeBody, FishStockManagement.Rule);
        ThreatEvents.Set(ThreatKind.InvasivePredators, true);
        bool onAgainAny = model.HasPredators || registry.IsActive(ThreatKind.InvasivePredators);
        ctx.Begin(LakeCase)
            .Expect("started", true).Expect("lakeLine", "Invasive snakeheads: <count>, cutting regrowth by <cut>")
            .Expect("lakeStartCount", $"max(1, round(0.1 x {lakeMax:0}))").Expect("regrowthCut", $"{lakeRegrowthClear:0.000} x (1 - {lakeCut:0.000})")
            .Expect("afterSwitchOff", "inactive, no predators, no line, regrowth uncut").Expect("afterSwitchOn", "nothing back")
            .Observe("started", lakeStarted).Observe("lakeLine", lakeLine).Observe("lakeStartCount", lakeCount).Observe("lakeMax", lakeMax)
            .Observe("lakeCapacity", model.Capacity(lakeBody)).Observe("regrowthClear", lakeRegrowthClear).Observe("regrowthCut", lakeRegrowthCut)
            .Observe("afterSwitchOff", $"active {offActive}, predators {offAny}, line {offLine}, regrowth {offRegrowth:0.000}")
            .Observe("afterSwitchOnAnything", onAgainAny)
            .Check(lakeStarted && lakeLine.StartsWith("Invasive snakeheads: ") && lakeCount == PredatorRules.StartCount(PredatorRules.Maximum(model.Capacity(lakeBody))) &&
                   lakeCut > 0f && Kit.Near(lakeRegrowthCut, lakeRegrowthClear * (1f - lakeCut), 0.0005f) && !offActive && !offAny && offLine == "none" &&
                   Kit.Near(offRegrowth, lakeRegrowthClear, 0.0005f) && !onAgainAny,
                "a lake outbreak was not snakeheads with a regrowth cut, or switching the event off did not clear it");
        lakeZone.Delete();
        ctx.Setup("Developer deleted the lake zone");

        // The sea: lionfish at 40 of 100 cut its regrowth by 20%, shown on the inspect panel and in the tooltip.
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(sea);
        var zone = map.zoneManager.ZoneAt(sea[0]) as Zone_Spearfishing;
        IntVec3 seaCell = sea[sea.Count / 2];
        float clear = zone?.FishRegrowthPerDay ?? -1f, stockBefore = model.Stock(seaBody), capacityBefore = model.Capacity(seaBody);
        bool seaStarted = registry.Start(ThreatKind.InvasivePredators, seaCell) != null;
        float seaStartCount = model.Predators(seaBody), seaMax = model.PredatorMaximum;
        model.SetPredators(map.cellIndices.CellToIndex(seaCell), 40f, 100f);
        ctx.Setup($"Developer zoned the sea ({zone?.Cells.Count ?? 0} cells), started an outbreak at {seaCell} (count {seaStartCount}, max {seaMax}) and set its count to 40 of 100");
        string seaLine = PredatorLine(zone), tip = zone?.RegrowthTooltip ?? "none";
        float cutRegrowth = zone?.FishRegrowthPerDay ?? -1f;
        ctx.Begin(CutCase)
            .Expect("inspectLine", "Invasive lionfish: 40, cutting regrowth by 20%").Expect("regrowth", $"{clear * 0.8f:0.###} (0.8 x {clear:0.###})")
            .Expect("tooltipNamesCut", true).Expect("stockAndCapacity", $"{stockBefore:0.##} of {capacityBefore:0}")
            .Observe("inspectLine", seaLine).Observe("regrowth", cutRegrowth.ToString("0.###")).Observe("tooltip", tip)
            .Observe("tooltipNamesCut", tip.Contains("lionfish") && tip.Contains("20%")).Observe("stockAndCapacity", $"{model.Stock(seaBody):0.##} of {model.Capacity(seaBody):0}")
            .Observe("seaStartCount", seaStartCount).Observe("seaMax", seaMax)
            .Check(seaStarted && seaLine == "Invasive lionfish: 40, cutting regrowth by 20%" && clear > 0f && Kit.Near(cutRegrowth, clear * 0.8f, 0.001f) &&
                   tip.Contains("lionfish") && tip.Contains("20%") && model.Stock(seaBody) == stockBefore && model.Capacity(seaBody) == capacityBefore,
                "predators did not cut the sea's regrowth by half their share, show it on the inspect panel and tooltip, or they changed the stock");

        // Ticket 42: predator fish swim among a snorkeler's shoals while the water has predators, and stop after the event ends.
        foreach (var wait in FishDrawn(ctx, registry, model, seaCell, seaBody, At(Land - 2, Height / 2), At(Land + 5, Height / 2))) yield return wait;

        // A diver fishes the sea with the count at its maximum, so nearly every catch is a predator.
        model.SetPredators(map.cellIndices.CellToIndex(seaCell), 100f, 100f);
        var diver = Kit.Worker(ctx, At(2, 2), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        diver.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear));
        ctx.Setup($"Developer set the count to 100 of 100 and gave {diver.LabelShort} a pole spear");
        string lineBefore = PredatorLine(zone);
        float countBefore = model.PredatorCount, seaStock = model.Stock(seaBody);
        int fishBefore = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);
        var culled = Wait.Until(() => model.PredatorCount <= countBefore - 3f, TripLimit, Kit.KeepRested(diver));
        culled.While(() => diver.Dead || diver.Downed ? "the diver was downed" : null);
        try
        {
            TestTemperature.SetValue(null, WarmSea);
            yield return culled;
        }
        finally
        {
            TestTemperature.SetValue(null, null);
        }
        float countAfter = model.PredatorCount, stockTaken = seaStock - model.Stock(seaBody);
        int stringer = (diver.jobs.curDriver as JobDriver_Spearfish)?.FishOnStringer ?? 0;
        int fishLanded = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish) - fishBefore + stringer;
        string lineAfter = PredatorLine(zone);
        float culledCount = countBefore - countAfter;
        ctx.Begin(CullCase).Subject(diver)
            .Expect("culled", ">= 3").Expect("inspectLineFalls", true).Expect("stockTaken", ">= raw fish caught - 1 (catches come out of the stock, less the trip's regrowth)")
            .Expect("rawFishCaught", ">= culled (predators land as raw fish)")
            .Observe("timedOut", culled.TimedOut).Observe("culled", culledCount).Observe("lineBefore", lineBefore).Observe("lineAfter", lineAfter)
            .Observe("inspectLineFalls", lineAfter != lineBefore).Observe("stockTaken", stockTaken.ToString("0.##")).Observe("rawFishCaught", fishLanded)
            .Check(!culled.TimedOut && culledCount >= 3f && lineAfter != lineBefore && lineAfter.StartsWith("Invasive lionfish: ") &&
                   // Regrowth during the trip and the predators' hourly growth each shift these by a fraction of a fish
                   // (run 20261118-213624: 4 landed, 3.9 taken, 3.95 culled), so compare against whole fish.
                   stockTaken >= fishLanded - 1f && fishLanded >= (int)culledCount,
                "a diver's catches did not cull predators one by one, or a predator catch did not come out of the stock as raw fish");

        // The last one: one predator left at a maximum of one, so the next catch is it.
        model.SetPredators(map.cellIndices.CellToIndex(seaCell), 1f, 1f);
        int lettersBefore = Find.LetterStack.LettersListForReading.Count;
        var last = Wait.Until(() => !registry.IsActive(ThreatKind.InvasivePredators), TripLimit, Kit.KeepRested(diver));
        last.While(() => diver.Dead || diver.Downed ? "the diver was downed" : null);
        ctx.Setup("Developer set the count to 1 of 1, so the next catch is the last predator");
        try
        {
            TestTemperature.SetValue(null, WarmSea);
            yield return last;
        }
        finally
        {
            TestTemperature.SetValue(null, null);
        }
        var letters = Find.LetterStack.LettersListForReading;
        var letter = letters.Skip(lettersBefore).LastOrDefault();
        string label = letter?.Label.ToString() ?? "none", text = (letter as ChoiceLetter)?.Text.ToString() ?? "none";
        ctx.Begin(LastCase).Subject(diver)
            .Expect("outbreakActive", false).Expect("predatorsLeft", false).Expect("letter", "Invasive lionfish culled: ... in the sea ...").Expect("inspectLine", "none")
            .Observe("timedOut", last.TimedOut).Observe("outbreakActive", registry.IsActive(ThreatKind.InvasivePredators)).Observe("predatorsLeft", model.HasPredators)
            .Observe("letter", $"{label}: {text}").Observe("inspectLine", PredatorLine(zone))
            .Check(!last.TimedOut && !registry.IsActive(ThreatKind.InvasivePredators) && !model.HasPredators && label == "Invasive lionfish culled" &&
                   text.Contains("the sea") && !text.Contains("{") && PredatorLine(zone) == "none",
                "culling the last predator did not end the outbreak with a letter");

        // Save and reload: a new outbreak with a fractional count.
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        registry.Start(ThreatKind.InvasivePredators, seaCell);
        model.SetPredators(map.cellIndices.CellToIndex(seaCell), 37.25f, 100f);
        ctx.Remember("savedCount", model.PredatorCount.ToString("R", CultureInfo.InvariantCulture));
        ctx.Remember("savedLine", PredatorLine(zone));
        ctx.Remember("seaCell", map.cellIndices.CellToIndex(seaCell).ToString(CultureInfo.InvariantCulture));
        ctx.Setup($"Developer stopped the diver, started a new outbreak at {seaCell} and set its count to 37.25 of 100 before saving");
        yield return Wait.Reload();
    }

    // Ticket 42: a snorkeler (whose catches never cull predators) floats in the sea with the camera on them. At 40 of 100 one
    // predator fish shows, at 100 of 100 two (one per half of the maximum, capped at FishShoals.MaxPredators); after the
    // outbreak ends they fade out within the shoals' recheck and fade, and none is drawn while the shoal fish still are. The
    // windows run at 1x because the shoals move on real time. The outbreak is started again afterwards for the cull cases.
    private IEnumerable<Wait> FishDrawn(BatchContext ctx, Outbreaks registry, FishStockModel model, IntVec3 seaCell, int seaBody, IntVec3 shore, IntVec3 spot)
    {
        var map = ctx.Map;
        int seaIndex = map.cellIndices.CellToIndex(seaCell);
        model.SetPredators(seaIndex, 40f, 100f);
        var snorkeler = Kit.Worker(ctx, shore, WorkTypeDefOf.Cleaning);
        snorkeler.workSettings.SetPriority(WorkTypeDefOf.Cleaning, 0);
        snorkeler.equipment.DestroyAllEquipment();
        foreach (var def in new[] { DiveGearDefOf.Spearfishing_GlassMask, DiveGearDefOf.Spearfishing_Snorkel })
            snorkeler.apparel.Wear((Apparel)ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null), dropReplacedApparel: false);
        Verse.AI.Job Snorkel()
        {
            var job = JobMaker.MakeJob(SnorkelDefOf.Spearfishing_Snorkeling, spot);
            job.ignoreJoyTimeAssignment = true;
            return job;
        }
        int restarts = 0;
        void Hold()
        {
            // The runner tops recreation up when it runs low, which would end the session; a session that ends anyway is
            // started again.
            if (snorkeler.needs?.joy != null) snorkeler.needs.joy.CurLevel = 0.4f;
            if (snorkeler.jobs.curDriver is not JobDriver_Snorkel && !snorkeler.Downed && restarts < 5)
            {
                snorkeler.jobs.StartJob(Snorkel(), Verse.AI.JobCondition.InterruptForced);
                restarts++;
            }
        }
        var tick = Kit.All(Kit.KeepRested(snorkeler), Hold);
        snorkeler.jobs.StartJob(Snorkel(), Verse.AI.JobCondition.InterruptForced);
        ctx.Setup($"Developer set the sea's predators to 40 of 100, put {snorkeler.LabelShort} in a glass mask and snorkel on the shore at {shore} " +
                  $"and started them snorkeling at {spot} (recreation held at 0.4)");
        int shownMost = 0, visibleMost = 0, visibleAfterEnd = 0, drawn = 0, fishDrawn = 0;
        void Sample()
        {
            DiveVisuals.PredatorStats(snorkeler, out int shown, out int visible);
            shownMost = Mathf.Max(shownMost, shown);
            visibleMost = Mathf.Max(visibleMost, visible);
        }
        // One window at 1x, sampling the predators every tick: the most shown and drawn, and the predator and shoal fish draws.
        IEnumerable<Wait> Window(double seconds)
        {
            shownMost = visibleMost = 0;
            int predatorsBefore = DiveVisuals.PredatorFishDrawn, fishBefore = DiveVisuals.ShadowsDrawn;
            var w = Wait.Seconds(seconds, simulate: true);
            w.EveryTick = Kit.All(tick, Sample);
            yield return w;
            drawn = DiveVisuals.PredatorFishDrawn - predatorsBefore;
            fishDrawn = DiveVisuals.ShadowsDrawn - fishBefore;
        }
        try
        {
            TestTemperature.SetValue(null, WarmSea);
            var there = Wait.Until(() => snorkeler.jobs.curDriver is JobDriver_Snorkel { AtDiveSpot: true }, 4000, tick);
            yield return there;
            PromoCamera.Follow(snorkeler);
            ctx.Setup($"The camera follows {snorkeler.LabelShort} at camera size 12 (fish show at 40 or less); at the spot after {(there.TimedOut ? "a timeout" : "the swim out")}");
            foreach (var w in Window(5)) yield return w;
            int lowShown = shownMost, lowDrawn = drawn, lowFish = fishDrawn;
            model.SetPredators(seaIndex, 100f, 100f);
            foreach (var w in Window(6)) yield return w;
            int fullShown = shownMost, fullDrawn = drawn, fullFish = fishDrawn;
            bool ended = registry.End(ThreatKind.InvasivePredators);
            // The shoals re-read the count every 2 s and fade over 1 s.
            foreach (var w in Window(4)) yield return w;
            foreach (var w in Window(3)) yield return w;
            visibleAfterEnd = visibleMost;
            int endDrawn = drawn, endFish = fishDrawn;
            bool inWater = snorkeler.jobs.curDriver is JobDriver_Snorkel;
            ctx.Begin(FishDrawnCase).Subject(snorkeler)
                .Expect("shownAt40Of100", 1).Expect("drawnAt40Of100", "> 0").Expect("shownAt100Of100", 2).Expect("drawnAt100Of100", "> 0")
                .Expect("outbreakEnded", true).Expect("drawnAfterEnd", 0).Expect("visibleAfterEnd", 0).Expect("shoalFishDrawnAfterEnd", "> 0")
                .Observe("timedOutReachingSpot", there.TimedOut).Observe("shownAt40Of100", lowShown).Observe("drawnAt40Of100", lowDrawn).Observe("shoalFishAt40Of100", lowFish)
                .Observe("shownAt100Of100", fullShown).Observe("drawnAt100Of100", fullDrawn).Observe("shoalFishAt100Of100", fullFish)
                .Observe("outbreakEnded", ended).Observe("drawnAfterEnd", endDrawn).Observe("visibleAfterEnd", visibleAfterEnd).Observe("shoalFishDrawnAfterEnd", endFish)
                .Observe("snorkelingAtEnd", inWater).Observe("sessionRestarts", restarts).Observe("shoals", DiveVisuals.ShoalDiagnosis(snorkeler))
                .Evidence("Shown counts are the most predators live and not fading out on any tick of a 5 to 6 s window at 1x; draws are the renderer's " +
                          "predator and shoal fish draw counters over the window. The after-end window starts 4 s after the outbreak ended.")
                .Check(!there.TimedOut && lowShown == 1 && lowDrawn > 0 && fullShown == DiveVisuals.MaxPredatorFish && fullDrawn > 0 && ended &&
                       endDrawn == 0 && visibleAfterEnd == 0 && endFish > 0,
                    "predator fish were not drawn while the water had predators, did not scale with the count, or were still drawn after the event ended");
        }
        finally
        {
            TestTemperature.SetValue(null, null);
            PromoCamera.Stop();
            if (!snorkeler.Destroyed) snorkeler.Destroy();
        }
        registry.Start(ThreatKind.InvasivePredators, seaCell);
        model.SetPredators(seaIndex, 40f, 100f);
        ctx.Setup($"Developer removed the snorkeler, started a new outbreak at {seaCell} and set its count back to 40 of 100");
    }

    private static void Reloaded(BatchContext ctx)
    {
        var map = ctx.Map;
        var model = MapComponent_FishStock.For(map);
        var seaCell = map.cellIndices.IndexToCell(int.Parse(ctx.Recall("seaCell") ?? "0", CultureInfo.InvariantCulture));
        var zone = map.zoneManager.ZoneAt(seaCell) as Zone_Spearfishing;
        float saved = ctx.RecallFloat("savedCount");
        string savedLine = ctx.Recall("savedLine") ?? "not recorded", line = PredatorLine(zone);
        bool active = ThreatEvents.Of(map).IsActive(ThreatKind.InvasivePredators);
        // The count may have grown by an hour's tick between remembering and saving.
        float grownAtMost = PredatorRules.GrowOneHour(saved, 100f);
        ctx.Begin(ReloadCase)
            .Expect("count", $"{saved:0.###} to {grownAtMost:0.###}").Expect("maximum", 100).Expect("body", "the sea's").Expect("inspectLine", savedLine).Expect("outbreakActive", true)
            .Observe("count", model.PredatorCount.ToString("0.###", CultureInfo.InvariantCulture)).Observe("maximum", model.PredatorMaximum)
            .Observe("body", model.PredatorBody == model.BodyAt(map.cellIndices.CellToIndex(seaCell)) ? "the sea's" : $"body {model.PredatorBody}")
            .Observe("inspectLine", line).Observe("outbreakActive", active)
            .Check(active && model.PredatorCount >= saved - 0.0001f && model.PredatorCount <= grownAtMost + 0.0001f && model.PredatorMaximum == 100f &&
                   model.PredatorBody >= 0 && model.PredatorBody == model.BodyAt(map.cellIndices.CellToIndex(seaCell)) && line == savedLine,
                "the predator count was not kept through a save and reload");
        ThreatEvents.Of(map).End(ThreatKind.InvasivePredators);
        ManagementGate.Set(bool.Parse(ctx.Recall("managementBefore") ?? "True"));
        ThreatEvents.Set(ThreatKind.InvasivePredators, bool.Parse(ctx.Recall("predatorsBefore") ?? "True"));
    }
}
