using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: tickets 13 and 37, spec "Waves bridge module" and story 52. If a Waves update removes something a bridge
// feature needs, the game loads with no errors, exactly one warning names that feature, only that feature turns off and falls
// back as its ticket says, and the rest of the mod keeps working. If the sea check or the swimming setting is the missing
// piece, spearfishing work turns off politely rather than throwing. If Waves' public API itself is missing (a Waves older than
// 1.3.3), one warning names Waves 1.3.3, every API-backed feature turns off without a warning of its own, and spearfishing
// work turns off politely. On a Living Waters older than 1.4.2 only the art over its veil (and the lake art over its surface,
// which builds on it) turns off, with one warning naming 1.4.2.
//
// Mechanical setup: Waves is not changed. Each batch runs under its own mod set, whose settings file lists the features to
// treat as missing (SpearfishingSettings.simulateMissingWavesFeatures); BridgeFeature.Resolve then skips their lookups at
// load, as it would for a missing target. Run each batch with `--mods <its set>`; under any other set it skips as
// blocked. The settings are process-wide, so these batches are not in run-all.
public abstract class WavesFailureBatch : Batch
{
    // The features this batch's mod set marks missing, and that set's name in devtests.json.
    protected abstract string[] Simulated { get; }
    protected abstract string ModSet { get; }
    protected abstract string LoadCase { get; }
    // Features this batch expects off: the simulated ones, plus any that depend on a simulated one and turn off silently.
    protected virtual bool ExpectedOff(string feature) => Simulated.Contains(feature);
    // Text every bridge warning of this batch must contain, or null.
    protected virtual string WarningMustName => null;

    protected static WorkGiver_Spearfish Giver => (WorkGiver_Spearfish)DefDatabase<WorkGiverDef>.GetNamed("Spearfishing_Spearfish").Worker;

    protected static FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    protected static void SetSea(BatchContext ctx, float? temperature)
    {
        TestTemperature.SetValue(null, temperature);
        ctx.Setup(temperature == null ? "Developer cleared Waves' test temperature" : $"Developer set Waves' test temperature (the sea) to {temperature:0.#} C");
    }

    protected static StatDef SwimStamina => DefDatabase<StatDef>.GetNamed("Waves_SwimStamina"); // not translated
    protected static StatDef WaterInsulation => DefDatabase<StatDef>.GetNamed("Waves_WaterInsulation"); // not translated

    protected static bool InDeepWater(Pawn pawn) => pawn.Spawned && pawn.Position.GetTerrain(pawn.Map) == TerrainDefOf.WaterOceanDeep;

    protected static Pawn Diver(BatchContext ctx, IntVec3 cell)
    {
        var diver = Kit.Worker(ctx, cell, SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        diver.equipment.AddEquipment(spear);
        diver.inventory.DestroyAll();
        ctx.Setup($"Developer equipped {diver.LabelShort} with a normal pole spear and emptied their inventory");
        return diver;
    }

    // Every bridge feature's name and state. BridgeFeature is internal to the mod, so it is read by reflection; this is the
    // setup guard and the observation that the right feature is off, not a pass condition on its own.
    protected static List<(string name, bool available)> Features()
    {
        var list = new List<(string, bool)>();
        foreach (var field in typeof(WavesBridge).GetFields(BindingFlags.NonPublic | BindingFlags.Static))
        {
            if (field.FieldType.Name != "BridgeFeature" || field.GetValue(null) is not { } feature) continue;
            var type = feature.GetType();
            list.Add(((string)type.GetProperty("Name").GetValue(feature), (bool)type.GetProperty("Available").GetValue(feature)));
        }
        return list;
    }

    // Lines of this session's Player.log that are the bridge's warning for the named feature.
    private static int WarningsFor(string[] log, string name) =>
        log.Count(l => l.Contains("[Spearfishing] Waves bridge: '" + name + "'")); // not translated

    private static string[] ReadLog()
    {
        using var stream = new FileStream(UnityEngine.Application.consoleLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n');
    }

    // The load case shared by every batch. False when this process was not launched with the batch's mod set, after skipping
    // every case as blocked.
    protected bool Loaded(BatchContext ctx)
    {
        var configured = SpearfishingMod.Settings?.simulateMissingWavesFeatures ?? new List<string>();
        ctx.Setup($"Mod set's simulated missing Waves features: {(configured.Count == 0 ? "none" : string.Join(", ", configured))}");
        if (!configured.OrderBy(n => n).SequenceEqual(Simulated.OrderBy(n => n)))
        {
            Kit.SkipRemaining(ctx, this, $"this process was not launched with the '{ModSet}' mod set (run with --mods {ModSet})", CoverageReasons.Blocked);
            return false;
        }
        var features = Features();
        var log = ReadLog();
        var unknown = Simulated.Where(n => features.All(f => f.name != n)).ToList();
        var rows = features.Select(f => (f.name, f.available, off: ExpectedOff(f.name), simulated: Simulated.Contains(f.name), warnings: WarningsFor(log, f.name))).ToList();
        var wrong = rows.Where(r => r.available == r.off || r.warnings != (r.simulated ? 1 : 0)).Select(r => r.name).ToList();
        var warningLines = log.Where(l => l.Contains("[Spearfishing] Waves bridge:")).ToList(); // not translated
        int bridgeWarnings = warningLines.Count;
        int unnamed = WarningMustName == null ? 0 : warningLines.Count(l => !l.Contains(WarningMustName));
        var c = ctx.Begin(LoadCase)
            .Expect("featuresOff", string.Join(", ", rows.Where(r => r.off).Select(r => r.name))).Expect("warningsPerSimulatedFeature", 1)
            .Expect("warningsForOtherFeatures", 0).Expect("unknownNames", 0).Expect("featuresWrong", "none")
            .Expect("warningsNotNaming", WarningMustName == null ? "not checked" : $"0 (each names '{WarningMustName}')")
            .Observe("featureCount", features.Count).Observe("unknownNames", unknown.Count)
            .Observe("featuresOff", string.Join(", ", rows.Where(r => !r.available).Select(r => r.name)))
            .Observe("bridgeWarningsInLog", bridgeWarnings)
            .Observe("featuresWrong", wrong.Count == 0 ? "none" : string.Join(", ", wrong))
            .Observe("warningsNotNaming", WarningMustName == null ? "not checked" : unnamed.ToString())
            .Observe("log", UnityEngine.Application.consoleLogPath);
        foreach (var r in rows) c.Observe("feature '" + r.name + "'", $"{(r.available ? "on" : "off")}, {r.warnings} warning(s)");
        foreach (var line in warningLines) c.Evidence(line.Trim());
        c.Evidence("Errors logged during load are counted in the run summary; the run must show 0.");
        c.Check(unknown.Count == 0 && wrong.Count == 0 && bridgeWarnings == Simulated.Length && unnamed == 0,
            "a simulated feature stayed on, another feature turned off, a feature was not named in exactly one warning, or a warning missed its advice");
        return true;
    }

    // With the sea check or the swimming setting missing: a rested diver with a spear beside a stocked zone is offered no trip
    // and takes none, and a trip the player forces anyway ends at once without an exception.
    protected IEnumerable<Wait> NoWork(BatchContext ctx, string id, Zone_Spearfishing zone, Pawn diver)
    {
        if (!Kit.Require(ctx, id,
                (zone != null && zone.WorthADive, "the zone is stocked and worth a dive"),
                (SpearfishingUtility.Spear(diver) != null, "the diver holds a spear"),
                (SpearfishingUtility.RestedForATrip(diver), "the diver is rested")))
            yield break;
        bool skips = true, offered = false;
        string giverError = null;
        try
        {
            skips = Giver.ShouldSkip(diver);
            offered = Giver.NonScanJob(diver) != null;
        }
        catch (Exception e) { giverError = e.GetType().Name + ": " + e.Message; }
        int tripTicks = 0;
        yield return Wait.Ticks(2500, Kit.All(Kit.KeepRested(diver), () =>
        {
            if (diver.jobs.curDriver is JobDriver_DiveTrip) tripTicks++;
        }));

        var spot = zone.Cells.OrderBy(c => c.DistanceToSquared(diver.Position)).First();
        string forceError = null;
        bool started = false;
        try
        {
            started = diver.jobs.TryTakeOrderedJob(JobMaker.MakeJob(SpearfishingDefOf.Spearfishing_Spearfish, spot), JobTag.Misc);
        }
        catch (Exception e) { forceError = e.GetType().Name + ": " + e.Message; }
        ctx.Setup($"Developer ordered {diver.LabelShort} onto a spearfishing trip to {spot}, as a player-forced job; accepted {started}");
        var ended = Wait.Until(() => diver.jobs.curDriver is not JobDriver_DiveTrip, 120);
        yield return ended;
        ctx.Begin(id).Subject(diver)
            .Expect("swimmingOnReported", false).Expect("giverSkips", true).Expect("giverOffersJob", false).Expect("ticksOnTrip", 0)
            .Expect("forcedTripEnded", true).Expect("exceptions", "none")
            .Observe("swimmingOnReported", WavesBridge.SwimmingOn).Observe("giverSkips", skips).Observe("giverOffersJob", offered)
            .Observe("ticksOnTrip", tripTicks).Observe("forcedTripAccepted", started).Observe("forcedTripEnded", !ended.TimedOut)
            .Observe("jobAfterForcedTrip", diver.CurJobDef?.defName ?? "none").Observe("diverPosition", diver.Position.ToString())
            .Observe("exceptions", giverError ?? forceError ?? "none")
            .Observe("zoneStock", zone.FishStock.ToString("0.0")).Observe("zoneCapacity", zone.FishCapacity.ToString("0.0"))
            .Check(!WavesBridge.SwimmingOn && skips && !offered && tripTicks == 0 && !ended.TimedOut && giverError == null && forceError == null,
                "spearfishing work was offered or ran, or turning it off threw");
    }

    // Deep ocean beside a land strip inside a cleared area: (land, sea).
    protected static (List<IntVec3> land, List<IntVec3> sea) Coast(BatchContext ctx, CellRect area, int landColumns)
    {
        var land = area.Cells.Where(c => c.x - area.minX < landColumns).ToList();
        var sea = area.Cells.Where(c => c.x - area.minX >= landColumns).ToList();
        foreach (var c in sea) ctx.Map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        ctx.Setup($"Developer painted {sea.Count} cells of WaterOceanDeep in {area} beside {land.Count} land cells");
        return (land, sea);
    }
}

// The sea check (Waves' IsSwimCell) is missing: no zone can be painted, and a zone that exists anyway gets no trips.
public class WavesNoSeaBatch : WavesFailureBatch
{
    public override string Id => "spearfishing-waves-no-sea";
    protected override string[] Simulated => new[] { "swimmable sea cells" };
    protected override string ModSet => "waves-no-sea";
    protected override string LoadCase => "spearfishing.no-sea-load";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.no-sea-load", Levels.Mechanical),
        new PlannedCase("spearfishing.no-sea-zone-refused", Levels.Mechanical),
        new PlannedCase("spearfishing.no-sea-rest-works", Levels.Mechanical),
        new PlannedCase("spearfishing.no-sea-no-work", Levels.PlayerWorkflow),
    };

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        if (!Loaded(ctx)) yield break;
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, 16, 10);
        var (land, sea) = Coast(ctx, area, 4);
        yield return Wait.Frames(30);

        // Painting the zone as a player would.
        var designator = new Designator_ZoneAdd_Spearfishing();
        int accepted = 0;
        string error = null;
        try
        {
            accepted = sea.Count(c => designator.CanDesignateCell(c).Accepted);
            Find.Selector.ClearSelection();
            designator.DesignateMultiCell(sea);
        }
        catch (Exception e) { error = e.GetType().Name + ": " + e.Message; }
        var painted = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        int swimmable = sea.Count(c => WavesBridge.IsSwimmableSea(map, c));
        ctx.Begin("spearfishing.no-sea-zone-refused")
            .Expect("cellsAccepted", 0).Expect("zoneMade", false).Expect("swimmableCells", 0).Expect("exceptions", "none")
            .Observe("seaCells", sea.Count).Observe("cellsAccepted", accepted).Observe("zoneMade", painted != null)
            .Observe("swimmableCells", swimmable).Observe("refusal", designator.CanDesignateCell(sea[0]).Reason ?? "")
            .Observe("exceptions", error ?? "none")
            .Check(accepted == 0 && painted == null && swimmable == 0 && error == null, "the zone accepted sea cells without Waves' sea check, or painting threw");

        // A zone that exists anyway, as in a save from before the Waves update.
        var zone = new Zone_Spearfishing(map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        foreach (var c in sea) zone.AddCell(c);
        ctx.Setup($"Developer made a spearfishing zone of {zone.Cells.Count} sea cells directly, as one saved before the Waves change would be");

        var diver = Diver(ctx, land.First(c => c.x == area.minX + 2 && c.z == area.minZ + 2));
        float limitBare = WavesBridge.WaterColdLimit(diver);
        var wetsuit = (Apparel)ThingMaker.MakeThing(DiveGearDefOf.Spearfishing_BasicWetsuit, GenStuff.DefaultStuffFor(DiveGearDefOf.Spearfishing_BasicWetsuit));
        diver.apparel.Wear(wetsuit, dropReplacedApparel: false, locked: true);
        float limitSuited = WavesBridge.WaterColdLimit(diver);
        float insulation = diver.GetStatValue(WaterInsulation);
        ctx.Begin("spearfishing.no-sea-rest-works").Subject(diver)
            .Setup($"Developer put a {wetsuit.Label} on {diver.LabelShort}")
            .Expect("zoneCapacity", "> 0").Expect("swimmingSettingRead", true).Expect("stayAfloatOn", true)
            .Expect("waterColdLimitChange", (-insulation).ToString("0.0"))
            .Observe("zoneCapacity", zone.FishCapacity.ToString("0.0")).Observe("zoneInspect", zone.GetInspectString().Replace("\n", " | "))
            .Observe("swimmingSettingRead", Features().Any(f => f.name == "Waves swimming setting" && f.available))
            .Observe("stayAfloatOn", WavesBridge.StayAfloatOn)
            .Observe("waterColdLimitBare", limitBare.ToString("0.0")).Observe("waterColdLimitSuited", limitSuited.ToString("0.0"))
            .Observe("waterColdLimitChange", (limitSuited - limitBare).ToString("0.0"))
            .Check(zone.FishCapacity > 0f && WavesBridge.StayAfloatOn && insulation > 0f && Kit.Near(limitBare - limitSuited, insulation, 0.01f),
                "the fish stock, stay-afloat or wetsuit features stopped working with only the sea check missing");
        diver.apparel.Remove(wetsuit);

        foreach (var wait in NoWork(ctx, "spearfishing.no-sea-no-work", zone, diver)) yield return wait;
    }
}

// The swimming setting (Waves' Swimming.On) is missing: zones still paint, and no trip is offered or runs.
public class WavesNoSwimmingSettingBatch : WavesFailureBatch
{
    public override string Id => "spearfishing-waves-no-swimming-setting";
    protected override string[] Simulated => new[] { "Waves swimming setting" };
    protected override string ModSet => "waves-no-swimming-setting";
    protected override string LoadCase => "spearfishing.no-swimming-setting-load";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.no-swimming-setting-load", Levels.Mechanical),
        new PlannedCase("spearfishing.no-swimming-setting-zone-paints", Levels.Mechanical),
        new PlannedCase("spearfishing.no-swimming-setting-no-work", Levels.PlayerWorkflow),
    };

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        if (!Loaded(ctx)) yield break;
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, 16, 10);
        var (land, sea) = Coast(ctx, area, 4);
        yield return Wait.Frames(30);
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(sea);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        ctx.Begin("spearfishing.no-swimming-setting-zone-paints")
            .Expect("zoneCells", sea.Count).Expect("zoneCapacity", "> 0")
            .Observe("zoneCells", zone?.Cells.Count ?? 0).Observe("zoneCapacity", zone?.FishCapacity.ToString("0.0") ?? "no zone")
            .Check(zone != null && zone.Cells.Count == sea.Count && zone.FishCapacity > 0f, "the sea check or the fish stock stopped working with only the swimming setting missing");

        var diver = Diver(ctx, land.First(c => c.x == area.minX + 2 && c.z == area.minZ + 2));
        foreach (var wait in NoWork(ctx, "spearfishing.no-swimming-setting-no-work", zone, diver)) yield return wait;
    }
}

// Every other API-backed feature is missing at once; each falls back as its ticket promised, and spearfishing still works.
// The fins and wetsuit act through Waves' own stats, which Waves applies with or without the bridge, so only the bridge's
// readings fall back to Waves' known, unscaled values.
// Mechanical setup: a cleared area of deep ocean beside a land strip, with a shallow ocean patch far from land, and shallow
// reef (the reef grid over shallow ocean) filling the far end of the sea. Reef needs no Waves hook since ticket 19 (ADR 0008),
// so with every hook off, shallow reef far from any shore is still swimmable sea. The sea exceeds 900 cells, so Waves treats it
// as open sea. Two drafted pawns hold still in deep water:
// one bare, one with fins, a wetsuit and (later) a buoy. Both wear parkas. Waves' test temperature sets the sea and is always
// cleared again.
public class WavesNoHooksBatch : WavesFailureBatch
{
    // Ocean in columns 4-27, reef in 28-63. Reef from column 46 was over 16 cells from bare ocean, beyond Waves' river-mouth
    // rule, which once made it swimmable only through the old reef hook.
    private const int Width = 64, Height = 26, Land = 4, ReefFrom = 28, FarReefFrom = 46;
    private const float WarmSea = 20f, ColdSea = 10f, ExhaustedRest = 0.02f;
    // Waves 1.7's own values, which the bridge falls back to (ticket 05).
    private const float KnownRestDrainPer60 = 0.008571428f, KnownColdLimit = 15f;
    private const int KnownMoveCost = 38;

    public override string Id => "spearfishing-waves-no-hooks";
    protected override string[] Simulated => new[]
    {
        "reef drawn under Waves' water", "divers stay out at sea", "stay afloat", "Waves swim limits setting",
        "deep-water Rest drain", "deep-water move cost", "water cold limit", "water temperature",
    };
    protected override string ModSet => "waves-no-hooks";
    protected override string LoadCase => "spearfishing.no-hooks-load";
    public override int MapSize => 125;
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.no-hooks-load", Levels.Mechanical),
        new PlannedCase("spearfishing.no-hooks-known-values", Levels.Mechanical),
        new PlannedCase("spearfishing.no-hooks-far-reef-swimmable", Levels.Mechanical),
        new PlannedCase("spearfishing.no-hooks-divers-sent-ashore", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.no-hooks-buoy-capacity-only", Levels.Mechanical),
    };

    private static Apparel Wear(Pawn pawn, ThingDef def)
    {
        var apparel = (Apparel)ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
        pawn.apparel.Wear(apparel, dropReplacedApparel: false, locked: true);
        return apparel;
    }

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        if (!Loaded(ctx)) yield break;
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked);
            yield break;
        }
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        IntVec3 At(int x, int z) => new(area.minX + x, 0, area.minZ + z);
        var (land, sea) = Coast(ctx, area, Land);
        var shallowOcean = sea.Where(c => c.x - area.minX is >= 14 and <= 17 && c.z - area.minZ is >= 10 and <= 15).ToList();
        var shallowReef = sea.Where(c => c.x - area.minX >= ReefFrom).ToList();
        foreach (var c in shallowOcean) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanShallow);
        foreach (var c in shallowReef)
        {
            map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanShallow);
            MapComponent_FishStock.Of(map).SetReef(c, true);
        }
        ctx.Setup($"Developer painted {shallowOcean.Count} cells of WaterOceanShallow at x 14-17, rows 10-15 (at least 10 cells from land), and " +
                  $"{shallowReef.Count} of WaterOceanShallow marked reef over columns {ReefFrom}-{Width - 1}");
        // Waves builds its shore field when it draws the map.
        yield return Wait.Frames(30);

        var bare = Kit.Worker(ctx, At(1, 20), SpearfishingDefOf.Spearfishing);
        var geared = Kit.Worker(ctx, At(1, 23), SpearfishingDefOf.Spearfishing);
        foreach (var p in new[] { bare, geared })
        {
            p.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
            p.apparel.DestroyAll();
            p.equipment.DestroyAllEquipment();
            p.inventory.DestroyAll();
            Wear(p, Kit.Def("Apparel_Parka"));
        }
        Wear(geared, Kit.Def("Spearfishing_WoodenFins"));
        Wear(geared, DiveGearDefOf.Spearfishing_BasicWetsuit);
        ctx.Setup($"Developer stripped {bare.LabelShort} and {geared.LabelShort}, turned off their Spearfishing, gave each a parka and put wooden fins " +
                  $"and a basic wetsuit on {geared.LabelShort}");

        KnownValues(ctx, bare, geared);
        // Far reef stays at least 6 cells inside the area, clear of whatever shore lies beyond it.
        FarReefSwimmable(ctx, shallowOcean, shallowReef.Where(c => c.x - area.minX is >= FarReefFrom and <= Width - 7 && c.z - area.minZ is >= 6 and <= Height - 7).ToList());

        var diver = Diver(ctx, At(2, 3));
        foreach (var wait in SentAshore(ctx, diver, sea.Where(c => c.x - area.minX is >= 8 and <= 12 && c.z - area.minZ <= 6).ToList())) yield return wait;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);

        try
        {
            SetSea(ctx, WarmSea);
            foreach (var wait in Pair(ctx, bare, geared, At(24, 20), At(24, 23))) yield return wait;
        }
        finally
        {
            SetSea(ctx, null);
        }
    }

    // The limits lookups fall back to Waves 1.7's known values, and each disabled feature reports itself off.
    private static void KnownValues(BatchContext ctx, Pawn bare, Pawn geared)
    {
        var map = ctx.Map;
        float air = map.mapTemperature.OutdoorTemp;
        float drainBare = WavesBridge.DeepWaterRestDrainPerTick(bare), drainGeared = WavesBridge.DeepWaterRestDrainPerTick(geared);
        float limitBare = WavesBridge.WaterColdLimit(bare), limitGeared = WavesBridge.WaterColdLimit(geared);
        float stamina = geared.GetStatValue(SwimStamina), insulation = geared.GetStatValue(WaterInsulation);
        float seaRead;
        try
        {
            TestTemperature.SetValue(null, ColdSea);
            seaRead = WavesBridge.WaterTemperature(map);
        }
        finally
        {
            TestTemperature.SetValue(null, null);
        }
        bool ok = WavesBridge.SwimLimitsOn && WavesBridge.DeepWaterMoveCost == KnownMoveCost &&
                  Kit.Near(drainBare * 60f, KnownRestDrainPer60, 1e-6f) && Kit.Near(drainGeared, drainBare, 1e-9f) && stamina > 1f &&
                  Kit.Near(limitBare, KnownColdLimit, 0.001f) && Kit.Near(limitGeared, KnownColdLimit, 0.001f) && insulation > 0f &&
                  Kit.Near(seaRead, air, 0.001f) && WavesBridge.UnderwaterRenderQueue == null &&
                  !WavesBridge.StayAfloatOn && WavesBridge.SwimmingOn;
        ctx.Begin("spearfishing.no-hooks-known-values").Subject(bare, geared)
            .Setup($"Developer set Waves' test temperature to {ColdSea:0.#} C for the water temperature reading only, then cleared it")
            .Expect("swimLimitsOn", true).Expect("deepWaterMoveCost", KnownMoveCost).Expect("restDrainPer60", KnownRestDrainPer60.ToString("0.000000"))
            .Expect("restDrainFinsVsBare", "equal").Expect("waterColdLimitBare", "15.0").Expect("waterColdLimitWetsuit", "15.0")
            .Expect("waterTemperature", $"outdoor {air:0.0}, not the test temperature").Expect("underwaterRenderQueue", "none")
            .Expect("stayAfloatOn", false).Expect("spearfishingOn", true)
            .Observe("swimLimitsOn", WavesBridge.SwimLimitsOn).Observe("deepWaterMoveCost", WavesBridge.DeepWaterMoveCost)
            .Observe("restDrainPer60", (drainBare * 60f).ToString("0.000000")).Observe("restDrainPer60WithFins", (drainGeared * 60f).ToString("0.000000"))
            .Observe("wavesSwimStaminaWithFins", stamina.ToString("0.00"))
            .Observe("waterColdLimitBare", limitBare.ToString("0.0")).Observe("waterColdLimitWetsuit", limitGeared.ToString("0.0"))
            .Observe("wavesWaterInsulationWithWetsuit", insulation.ToString("0.0"))
            .Observe("waterTemperature", seaRead.ToString("0.0")).Observe("outdoorTemperature", air.ToString("0.0"))
            .Observe("underwaterRenderQueue", WavesBridge.UnderwaterRenderQueue?.ToString() ?? "none")
            .Observe("stayAfloatOn", WavesBridge.StayAfloatOn)
            .Observe("spearfishingOn", WavesBridge.SwimmingOn)
            .Check(ok, "a fallback did not use Waves' known value, or a disabled feature still reported itself on");
    }

    // Reef is a grid over plain ocean, so with every Waves hook off, shallow reef far beyond Waves' river-mouth reach is
    // swimmable like any shallow ocean that far from shore, and still counts as reef for the fish stock.
    private static void FarReefSwimmable(BatchContext ctx, List<IntVec3> shallowOcean, List<IntVec3> farReef)
    {
        var map = ctx.Map;
        var reef = MapComponent_FishStock.Of(map);
        int oceanSwimmable = shallowOcean.Count(c => WavesBridge.IsSwimmableSea(map, c));
        int farSwimmable = farReef.Count(c => WavesBridge.IsSwimmableSea(map, c));
        int farIsReef = farReef.Count(reef.IsReef);
        ctx.Begin("spearfishing.no-hooks-far-reef-swimmable")
            .Expect("shallowOceanSwimmable", shallowOcean.Count).Expect("farShallowReefSwimmable", farReef.Count)
            .Expect("farReefIsReef", farReef.Count)
            .Observe("shallowOceanSwimmable", oceanSwimmable).Observe("farShallowReefCells", farReef.Count)
            .Observe("farShallowReefSwimmable", farSwimmable).Observe("farReefIsReef", farIsReef)
            .Check(shallowOcean.Count > 0 && oceanSwimmable == shallowOcean.Count && farReef.Count > 0 && farSwimmable == farReef.Count &&
                   farIsReef == farReef.Count,
                "shallow reef far from shore was not swimmable with the Waves hooks off, or lost its reef");
    }

    // Without "divers stay out at sea", Waves' send-ashore order ends a trip early while the diver is still out; the catch is
    // kept and nothing throws.
    private IEnumerable<Wait> SentAshore(BatchContext ctx, Pawn diver, List<IntVec3> zoneCells)
    {
        const string id = "spearfishing.no-hooks-divers-sent-ashore";
        var map = ctx.Map;
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(zoneCells);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        ctx.Setup($"Developer zoned {zone?.Cells.Count ?? 0} deep sea cells 4 to 8 cells from shore");
        float air = map.mapTemperature.OutdoorTemp;
        if (!Kit.Require(ctx, id,
                (zone != null && zone.WorthADive, "the zone is worth a dive"),
                (!DiveSafety.TooColdToStart(diver), $"the sea, read as the outdoor temperature ({air:0.#} C) without the water temperature lookup, is warm enough to set out")))
            yield break;

        // Ticket 39: a wooden buoy (stringer 8), so a lucky first dive cannot fill the stringer before Waves' send-ashore ends
        // the trip. With the base stringer of 4 a Melee 10 diver (0.22 a roll) filled it in one 2,160-tick dive in the batch's
        // first scheduled run (20261117-144356), and the case could not tell a full stringer from the send-ashore.
        diver.apparel.Wear((Apparel)ThingMaker.MakeThing(Kit.Def("Spearfishing_WoodenBuoy")), dropReplacedApparel: false, locked: true); // not translated
        int capacity = SpearfishingUtility.StringerCapacity(diver);
        ctx.Setup($"Developer put a wooden buoy on {diver.LabelShort}: stringer capacity {capacity}");
        bool tripSeen = false, endedAtSea = false, headingHomeAtEnd = false;
        int stringerAtEnd = 0, endTick = -1, dives = 0;
        string jobAfter = null, exitAtEnd = null;
        bool wasSubmerged = false;
        void Watch()
        {
            if (diver.jobs.curDriver is JobDriver_DiveTrip d)
            {
                tripSeen = true;
                stringerAtEnd = d.FishOnStringer;
                headingHomeAtEnd = d.HeadingHome;
                exitAtEnd = d.SafetyExit.ToString();
                endedAtSea = InDeepWater(diver);
                if (d.Submerged && !wasSubmerged) dives++;
                wasSubmerged = d.Submerged;
            }
            else if (tripSeen && endTick < 0)
            {
                endTick = ctx.Now;
                jobAfter = diver.CurJobDef?.defName ?? "none";
            }
        }
        var trip = Wait.Until(() => endTick >= 0, 8000, Kit.All(Kit.KeepRested(diver), Watch));
        trip.While(() => diver.Dead || diver.Downed ? $"the diver was {(diver.Dead ? "killed" : "downed")}" : null);
        yield return trip;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        // Waves' order heads to the nearest standable cell, which may be shallow water rather than dry land.
        var ashore = Wait.Until(() => diver.Spawned && !InDeepWater(diver) && !diver.pather.Moving, 3000, Kit.KeepRested(diver));
        yield return ashore;
        int fish = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);
        ctx.Begin(id).Subject(diver)
            .Expect("tripEnded", true).Expect("endedAtSea", true).Expect("headingHomeByOwnRules", false).Expect("stringerAtEnd", $"< {capacity}")
            .Expect("jobAfter", "Goto (Waves' send-ashore)").Expect("outOfDeepWater", true).Expect("catchKept", stringerAtEnd)
            .Observe("tripEnded", endTick >= 0).Observe("ticksToEnd", endTick).Observe("dives", dives).Observe("endedAtSea", endedAtSea)
            .Observe("headingHomeByOwnRules", headingHomeAtEnd).Observe("safetyExit", exitAtEnd ?? "none")
            .Observe("stringerAtEnd", stringerAtEnd).Observe("stringerCapacity", capacity).Observe("jobAfter", jobAfter ?? "none")
            .Observe("outOfDeepWater", !ashore.TimedOut).Observe("stoppedAt", diver.Position.GetTerrain(map).defName)
            .Observe("onDryLand", SpearfishingUtility.IsDryLand(map, diver.Position)).Observe("catchKept", fish)
            .Evidence("With the feature on (spearfishing-trip, spearfishing-exits) the trip runs until the stringer is full or a safety exit fires.")
            .Check(endTick >= 0 && endedAtSea && !headingHomeAtEnd && stringerAtEnd < capacity && jobAfter == JobDefOf.Goto.defName &&
                   !ashore.TimedOut && fish == stringerAtEnd,
                "the trip did not end early at sea through Waves' send-ashore, or the catch was lost");
    }

    private IEnumerable<Wait> Pair(BatchContext ctx, Pawn bare, Pawn geared, IntVec3 spotBare, IntVec3 spotGeared)
    {
        bare.drafter.Drafted = true;
        geared.drafter.Drafted = true;
        bare.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, spotBare), JobTag.Misc);
        geared.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, spotGeared), JobTag.Misc);
        ctx.Setup($"Developer drafted both and ordered {bare.LabelShort} to {spotBare} and {geared.LabelShort} to {spotGeared}, in deep water");
        var keep = Kit.All(Kit.KeepRested(bare), Kit.KeepRested(geared));
        var arrive = Wait.Until(() => bare.Position == spotBare && geared.Position == spotGeared, 4000, keep);
        yield return arrive;
        ctx.Setup($"Both pawns reached their deep-water spots: {!arrive.TimedOut && InDeepWater(bare) && InDeepWater(geared)}");

        // Stay afloat: the buoy still adds stringer capacity, but an exhausted wearer is knocked out like anyone else.
        const string buoyId = "spearfishing.no-hooks-buoy-capacity-only";
        float capacityBefore = geared.GetStatValue(SpearfishingDefOf.Spearfishing_StringerCapacity);
        Wear(geared, Kit.Def("Spearfishing_WoodenBuoy"));
        float capacityAfter = geared.GetStatValue(SpearfishingDefOf.Spearfishing_StringerCapacity);
        ctx.Setup($"Developer put a wooden buoy on {geared.LabelShort}");
        if (!Kit.Require(ctx, buoyId, (InDeepWater(bare) && InDeepWater(geared), "both pawns are in deep water")))
            yield break;
        bare.needs.rest.CurLevel = ExhaustedRest;
        geared.needs.rest.CurLevel = ExhaustedRest;
        ctx.Setup($"Developer set both pawns' Rest to {ExhaustedRest}, below Waves' knockout step");
        int start = ctx.Now, downedBare = -1, downedGeared = -1;
        bool floated = false;
        var down = Wait.Until(() => downedBare >= 0 && downedGeared >= 0, 900, () =>
        {
            if (downedBare < 0 && bare.Downed) downedBare = ctx.Now - start;
            if (downedGeared < 0 && geared.Downed) downedGeared = ctx.Now - start;
            floated |= Buoy.FloatingHome(geared);
        });
        yield return down;
        ctx.Begin(buoyId).Subject(geared)
            .Expect("stringerCapacityWithBuoy", capacityBefore + 4f).Expect("buoyWearerDowned", true).Expect("floatedHome", false)
            .Observe("stringerCapacityWithout", capacityBefore).Observe("stringerCapacityWithBuoy", capacityAfter)
            .Observe("buoyWearerDowned", downedGeared >= 0).Observe("ticksToDownedWithBuoy", downedGeared)
            .Observe("bareDowned", downedBare >= 0).Observe("ticksToDownedBare", downedBare).Observe("floatedHome", floated)
            .Observe("knockedOut", geared.health.hediffSet.HasHediff(HediffDefOf.Anesthetic))
            .Check(Kit.Near(capacityAfter, capacityBefore + 4f, 0.001f) && downedGeared >= 0 && downedBare >= 0 && !floated,
                "the buoy stopped adding stringer capacity, or kept its exhausted wearer afloat without the stay-afloat hook");
    }
}

// A Waves internal soft surf needs is missing (soft surf ticket 01): the setting is saved on, but its row is greyed with a
// reason, Waves' surf materials keep their shipped textures, no soft surf layer builds a mesh, and spearfishing still works.
public class WavesNoSurfBatch : WavesFailureBatch
{
    private static readonly string[] WavesMaterials = { "Veil", "VeilTurned", "Lace", "LaceTurned", "Roller", "RollerTurned" }; // not translated

    public override string Id => "spearfishing-waves-no-surf";
    protected override string[] Simulated => new[] { "soft surf" };
    protected override string ModSet => "waves-no-surf";
    protected override string LoadCase => "spearfishing.no-surf-load";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.no-surf-load", Levels.Mechanical),
        new PlannedCase("spearfishing.no-surf-row-greyed", Levels.Mechanical),
        new PlannedCase("spearfishing.no-surf-waves-as-shipped", Levels.Mechanical),
        new PlannedCase("spearfishing.no-surf-zone-paints", Levels.Mechanical),
    };

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        if (!Loaded(ctx)) yield break;
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, 16, 10);
        var (_, sea) = Coast(ctx, area, 4);
        yield return Wait.Frames(30);

        bool saved = SpearfishingMod.Settings.softSurf;
        string note = SoftSurf.RowNote;
        ctx.Begin("spearfishing.no-surf-row-greyed")
            .Expect("settingSaved", true).Expect("rowEnabled", false).Expect("rowNote", "Spearfishing_SettingSoftSurfUnavailable".Translate().ToString())
            .Observe("settingSaved", saved).Observe("rowEnabled", SoftSurf.RowEnabled).Observe("rowNote", note ?? "none")
            .Check(saved && !SoftSurf.RowEnabled && note == "Spearfishing_SettingSoftSurfUnavailable".Translate(),
                "the mod set's saved setting was lost, or the Soft surf row was not greyed with its reason");

        var textures = WavesMaterials.Select(n => (n, (AccessTools.Field("RimWorldWaves.WaveMaterials:" + n)?.GetValue(null) as UnityEngine.Material)?.mainTexture)).ToList(); // not translated
        int blank = textures.Count(t => t.mainTexture != null && t.mainTexture.width == 1 && t.mainTexture.height == 1);
        int missing = textures.Count(t => t.mainTexture == null);
        int layerMeshes = 0;
        for (int z = 0; z < map.Size.z; z += 17)
            for (int x = 0; x < map.Size.x; x += 17)
            {
                var section = map.mapDrawer.SectionAt(new IntVec3(x, 0, z));
                if (section?.GetLayer(typeof(SectionLayer_SurfFoam)) is SectionLayer_SurfFoam { HasMesh: true }) layerMeshes++;
                foreach (var type in new[] { typeof(SectionLayer_SurfVeil), typeof(SectionLayer_SurfRoller), typeof(SectionLayer_Swell) })
                    if (section?.GetLayer(type) is { } layer && layer.subMeshes.Any(s => s.finalized && s.mesh != null && s.mesh.vertexCount > 0)) layerMeshes++;
            }
        ctx.Begin("spearfishing.no-surf-waves-as-shipped")
            .Expect("applied", false).Expect("blankWavesTextures", 0).Expect("missingWavesTextures", 0).Expect("softSurfLayerMeshes", 0)
            .Observe("applied", SoftSurf.Applied).Observe("blankWavesTextures", blank).Observe("missingWavesTextures", missing)
            .Observe("softSurfLayerMeshes", layerMeshes)
            .Observe("wavesTextures", string.Join(", ", textures.Select(t => t.n + " " + (t.mainTexture?.name ?? "none"))))
            .Check(!SoftSurf.Applied && blank == 0 && missing == 0 && layerMeshes == 0,
                "soft surf hid Waves' surf or built a layer with its Waves internals missing");

        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(sea);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        ctx.Begin("spearfishing.no-surf-zone-paints")
            .Expect("zoneCells", sea.Count).Expect("zoneCapacity", "> 0").Expect("swimmingOn", true)
            .Observe("zoneCells", zone?.Cells.Count ?? 0).Observe("zoneCapacity", zone?.FishCapacity.ToString("0.0") ?? "no zone")
            .Observe("swimmingOn", WavesBridge.SwimmingOn)
            .Check(zone != null && zone.Cells.Count == sea.Count && zone.FishCapacity > 0f && WavesBridge.SwimmingOn,
                "spearfishing stopped working with only soft surf's Waves internals missing");
    }
}

// Living Waters is older than 1.4.2 (its API version 1, without OverVeilQueue; ADR 0020): only the art over its veil turns off,
// with one warning naming Living Waters 1.4.2, and the lake art over its surface, which builds on it, turns off without a
// warning of its own. The dive art on lakes and rivers falls back to Living Waters' UnderwaterQueue, under the veil. Runs with
// Living Waters loaded (the waves-old-living-waters set).
public class WavesOldLivingWatersBatch : WavesFailureBatch
{
    private static readonly string[] Off = { "art drawn over Living Waters' veil", "art drawn over Living Waters' lake surface" };

    public override string Id => "spearfishing-waves-old-living-waters";
    protected override string[] Simulated => new[] { "art drawn over Living Waters' veil" };
    protected override string ModSet => "waves-old-living-waters";
    protected override string LoadCase => "spearfishing.old-living-waters-load";
    protected override bool ExpectedOff(string feature) => Off.Contains(feature);
    protected override string WarningMustName => "Living Waters 1.4.2";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.old-living-waters-load", Levels.Mechanical),
        new PlannedCase("spearfishing.old-living-waters-art-under-veil", Levels.Mechanical),
    };

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        if (!Loaded(ctx)) yield break;
        yield return Wait.Frames(30);
        int? underwater = WavesBridge.FreshwaterUnderwaterRenderQueue, river = WavesBridge.ArtQueue(true, false), lake = WavesBridge.ArtQueue(true, true);
        ctx.Begin("spearfishing.old-living-waters-art-under-veil")
            .Expect("riverArtQueue", "= Living Waters' UnderwaterQueue").Expect("lakeArtQueue", "= Living Waters' UnderwaterQueue")
            .Observe("livingWatersUnderwaterQueue", underwater?.ToString() ?? "none").Observe("riverArtQueue", river?.ToString() ?? "none")
            .Observe("lakeArtQueue", lake?.ToString() ?? "none").Observe("seaArtQueue", WavesBridge.SeaArtRenderQueue?.ToString() ?? "none")
            .Check(underwater != null && river == underwater && lake == underwater,
                "with Living Waters' over-veil queue missing, the dive art on lakes and rivers did not fall back to its UnderwaterQueue");
    }
}

// Waves' public API is missing, as on a Waves older than 1.3.3 (API version 2, ADR 0020): the one warning says Spearfishing
// needs Waves 1.3.3, every other feature is off without a warning of its own (soft surf too, which needs the API's queues over
// the veil), no zone can be painted and spearfishing work turns off politely.
public class WavesNoApiBatch : WavesFailureBatch
{
    public override string Id => "spearfishing-waves-no-api";
    protected override string[] Simulated => new[] { "Waves API" };
    protected override string ModSet => "waves-no-api";
    protected override string LoadCase => "spearfishing.no-api-load";
    protected override bool ExpectedOff(string feature) => true;
    protected override string WarningMustName => "Waves 1.3.3";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.no-api-load", Levels.Mechanical),
        new PlannedCase("spearfishing.no-api-no-work", Levels.PlayerWorkflow),
    };

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        if (!Loaded(ctx)) yield break;
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, 16, 10);
        var (land, sea) = Coast(ctx, area, 4);
        yield return Wait.Frames(30);

        int accepted = 0;
        try
        {
            var designator = new Designator_ZoneAdd_Spearfishing();
            accepted = sea.Count(c => designator.CanDesignateCell(c).Accepted);
        }
        catch (Exception e) { ctx.Setup($"Checking the zone tool threw {e.GetType().Name}: {e.Message}"); }
        ctx.Setup($"The zone tool accepted {accepted} of {sea.Count} sea cells");

        // A zone that exists anyway, as in a save from before the Waves change.
        var zone = new Zone_Spearfishing(map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        foreach (var c in sea) zone.AddCell(c);
        ctx.Setup($"Developer made a spearfishing zone of {zone.Cells.Count} sea cells directly, as one saved before the Waves change would be");
        var diver = Diver(ctx, land.First(c => c.x == area.minX + 2 && c.z == area.minZ + 2));
        foreach (var wait in NoWork(ctx, "spearfishing.no-api-no-work", zone, diver)) yield return wait;
    }
}
