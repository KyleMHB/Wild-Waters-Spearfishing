using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: tickets 10 and 37, spec "Waves bridge module" (water cold limit), "Stats" and "Gear, first release".
// - The Spearfishing research unlocks a basic wetsuit, made at a tailoring bench, on the skin layer, so it combines with every
//   jacket, parka and armour on the middle and shell layers.
// - The wetsuit raises Waves' own insulation in cold water (Waves_WaterInsulation), which shows in the stat panel, and the
//   water temperature at which Waves starts chilling a swimmer drops by exactly that much: Waves' own limit, as the bridge
//   reads it, not a separate copy.
// - Ordinary clothing still gives no warmth in the water: a parka lowers a pawn's comfortable minimum but not their water
//   cold limit.
// - Trip safety uses the shifted limit: at a sea too cold for an unsuited diver, a wetsuited one may still set out and stay.
// - In cold water a diver with a wetsuit gets no hypothermia at a temperature that chills one without.
//
// - Gear tiers tickets 05 and 10: the neoprene (insulation 20, twice the basic suit's) and thermal (35) wetsuits take the basic
//   suit's slot, are not made from stuff, and lower the limit by their insulation; in water too cold even for a suit, less the
//   safety margin, trip safety sends its wearer home.
//
// Ticket 39 made the three suits' stats rows of one case, spearfishing.wetsuit-defs, and kept one workflow per mechanism with
// the best tier: the chill comparison and trip safety use the thermal wetsuit against the neoprene one, the tier below. The
// basic and neoprene suits are checked by their rows and the safety formulas under dotnet test.
//
// Mechanical setup: the developer paints a strip of WaterOceanDeep beside a land strip and zones its far part. Two colonists
// are stripped and given a parka each; one ends in the neoprene wetsuit, the other in the thermal one. Waves' developer test
// temperature pins the sea just above the thermal diver's water cold limit; it is always cleared again. For the chill
// comparison both are drafted and ordered into deep water while the sea is warm, so neither Waves nor the work giver moves
// them, then the sea turns cold; both are kept rested so Waves' exhaustion can't end it. Last the sea is pinned below the
// thermal suit's limit less the safety margin.
public class WetsuitBatch : Batch
{
    private const int Width = 24, Height = 8, Land = 4, ZoneFrom = 12, ChillTicks = 2500;
    private const float WarmSea = 20f;

    public override string Id => "spearfishing-wetsuit";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.wetsuit-recipe", Levels.Mechanical),
        new PlannedCase("spearfishing.parka-no-water-warmth", Levels.Mechanical),
        new PlannedCase("spearfishing.wetsuit-defs", Levels.Mechanical),
        new PlannedCase("spearfishing.wetsuit-no-hypothermia", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.wetsuit-trip-safety", Levels.Mechanical),
    };

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private static void SetSea(BatchContext ctx, float? temperature)
    {
        TestTemperature.SetValue(null, temperature);
        ctx.Setup(temperature == null ? "Developer cleared Waves' test temperature" : $"Developer set Waves' test temperature (the sea) to {temperature:0.#} C");
    }

    private static float Hypothermia(Pawn pawn) => pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia)?.Severity ?? 0f;

    private static StatDef Insulation => DefDatabase<StatDef>.GetNamed("Waves_WaterInsulation"); // not translated
    private static ThingDef Wetsuit => DiveGearDefOf.Spearfishing_BasicWetsuit;
    private const string NeopreneDef = "Spearfishing_NeopreneWetsuit", ThermalDef = "Spearfishing_ThermalWetsuit"; // not translated

    private static Apparel Make(ThingDef def) => (Apparel)ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; Odyssey active {ModsConfig.OdysseyActive}; " +
                  $"outdoor temperature {map.mapTemperature.OutdoorTemp:0.#} C");
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked);
            yield break;
        }
        Recipe(ctx);
        Kit.RemoveStartingColonists(ctx);

        var area = Kit.Area(ctx, Width, Height);
        var land = area.Cells.Where(c => c.x - area.minX < Land).ToList();
        var seaCells = area.Cells.Where(c => c.x - area.minX >= Land).ToList();
        foreach (var c in seaCells) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        var zoneCells = seaCells.Where(c => c.x - area.minX >= ZoneFrom).ToList();
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(zoneCells);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        ctx.Setup($"Developer painted {seaCells.Count} cells of WaterOceanDeep in {area} beside {land.Count} land cells and zoned {zone?.Cells.Count ?? 0} of " +
                  $"{zoneCells.Count} sea cells from {ZoneFrom} cells out");

        var lower = Kit.Worker(ctx, new IntVec3(area.minX + 1, 0, area.minZ + 2), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        var best = Kit.Worker(ctx, new IntVec3(area.minX + 1, 0, area.minZ + 5), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        foreach (var p in new[] { lower, best })
        {
            p.apparel.DestroyAll();
            p.equipment.DestroyAllEquipment();
            var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
            spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
            p.equipment.AddEquipment(spear);
            p.inventory.DestroyAll();
        }
        ctx.Setup($"Developer removed all apparel from {lower.LabelShort} and {best.LabelShort} and gave each a normal pole spear");

        var neopreneDef = Kit.DefOrNull(NeopreneDef);
        var thermalDef = Kit.DefOrNull(ThermalDef);
        if (!Kit.Require(ctx, "spearfishing.parka-no-water-warmth",
                (Kit.Near(WavesBridge.WaterColdLimit(lower), WavesBridge.WaterColdLimit(best), 0.01f), "both pawns read the same water cold limit unclothed"),
                (zone != null && zone.WorthADive, "the zone is worth a dive"),
                (neopreneDef != null && thermalDef != null, "the neoprene and thermal wetsuit defs are loaded")))
        {
            Kit.SkipRemaining(ctx, this, "the setup failed", CoverageReasons.Blocked);
            yield break;
        }

        Parka(ctx, lower);
        best.apparel.Wear(Make(Kit.Def("Apparel_Parka")), dropReplacedApparel: false, locked: true);
        var defs = new DefTable();
        foreach (var def in new[] { Wetsuit, neopreneDef, thermalDef }) SuitRows(defs, best, def, lower);
        defs.Report(ctx.Begin("spearfishing.wetsuit-defs").Subject(best), "wetsuit");
        lower.apparel.Wear(Make(neopreneDef), dropReplacedApparel: false, locked: true);
        best.apparel.Wear(Make(thermalDef), dropReplacedApparel: false, locked: true);
        ctx.Setup($"Developer put the neoprene wetsuit on {lower.LabelShort} and the thermal wetsuit on {best.LabelShort}, both over a parka");

        float limitLower = WavesBridge.WaterColdLimit(lower), limitBest = WavesBridge.WaterColdLimit(best);
        float sea = limitBest + 1f;
        try
        {
            SetSea(ctx, sea);
            // Read before any tick passes, so neither pawn has started a trip.
            var giver = (WorkGiver_Spearfish)DefDatabase<WorkGiverDef>.GetNamed("Spearfishing_Spearfish").Worker;
            bool Offered(Pawn p) => !giver.ShouldSkip(p) && giver.NonScanJob(p) != null;
            bool tooColdLower = DiveSafety.TooColdToStart(lower), tooColdBest = DiveSafety.TooColdToStart(best);
            bool offeredLower = Offered(lower), offeredBest = Offered(best);
            // Warm while they swim out, so the comparison starts with both pawns unchilled in place.
            SetSea(ctx, WarmSea);

            // Into the water, drafted, so Waves doesn't send them ashore and the work giver starts no trip.
            var spots = new[] { new IntVec3(area.minX + Land + 3, 0, area.minZ + 2), new IntVec3(area.minX + Land + 3, 0, area.minZ + 5) };
            lower.drafter.Drafted = true;
            best.drafter.Drafted = true;
            lower.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, spots[0]), JobTag.Misc);
            best.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, spots[1]), JobTag.Misc);
            ctx.Setup($"Developer drafted both and ordered {lower.LabelShort} to {spots[0]} and {best.LabelShort} to {spots[1]}, in deep water");
            var keep = Kit.All(Kit.KeepRested(lower), Kit.KeepRested(best));
            var arrive = Wait.Until(() => lower.Position == spots[0] && best.Position == spots[1], 3000, keep);
            yield return arrive;
            SetSea(ctx, sea);
            foreach (var wait in Chill(ctx, lower, best, sea, limitLower, arrive.TimedOut, keep)) yield return wait;

            // Colder than even the thermal wetsuit allows, less the safety margin: trip safety sends its wearer home.
            var report = ctx.Begin("spearfishing.wetsuit-trip-safety").Subject(lower, best)
                .Expect("tooColdToStartNeoprene", true).Expect("tooColdToStartThermal", false)
                .Expect("tripOfferedNeoprene", false).Expect("tripOfferedThermal", true)
                .Expect("tooColdToStartThermalBelowItsLimit", true).Expect("exitThermalBelowItsLimit", "Cold")
                .Observe("seaJustAboveThermalLimit", sea.ToString("0.0"))
                .Observe("waterColdLimitNeoprene", limitLower.ToString("0.0")).Observe("waterColdLimitThermal", limitBest.ToString("0.0"))
                .Observe("coldMargin", DiveRules.WaterColdMargin)
                .Observe("tooColdToStartNeoprene", tooColdLower).Observe("tooColdToStartThermal", tooColdBest)
                .Observe("tripOfferedNeoprene", offeredLower).Observe("tripOfferedThermal", offeredBest);
            if (best.Position.GetTerrain(map) != TerrainDefOf.WaterOceanDeep)
            {
                report.SetupFailed("the thermal diver is not in deep water");
                yield break;
            }
            keep();
            float colder = limitBest - DiveRules.WaterColdMargin - 1f;
            SetSea(ctx, colder);
            bool tooColdNow = DiveSafety.TooColdToStart(best);
            var exitNow = DiveSafety.MustHeadHome(best, SpearfishingUtility.ShoreCellNear(best));
            report.Observe("seaBelowThermalLimit", WavesBridge.WaterTemperature(map).ToString("0.0")).Observe("hypothermiaThermal", Hypothermia(best).ToString("0.000"))
                .Observe("tooColdToStartThermalBelowItsLimit", tooColdNow).Observe("exitThermalBelowItsLimit", exitNow.ToString())
                .Check(tooColdLower && !tooColdBest && !offeredLower && offeredBest && tooColdNow && exitNow == DiveSafety.Exit.Cold,
                    "the work giver did not use the thermal wetsuit's lower cold limit, or trip safety did not send its wearer home from water too cold even for it");
        }
        finally
        {
            SetSea(ctx, null);
        }
    }

    private static void Recipe(BatchContext ctx)
    {
        var project = DiveGearDefOf.Spearfishing_Spearfishing;
        var recipe = DefDatabase<RecipeDef>.AllDefsListForReading.FirstOrDefault(r => r.ProducedThingDef == Wetsuit);
        var users = recipe?.AllRecipeUsers.Select(u => u.defName).ToList() ?? new List<string>();
        bool finishedBefore = project.IsFinished;
        bool availableBefore = recipe?.AvailableNow ?? false;
        if (!finishedBefore) Find.ResearchManager.FinishProject(project, doCompletionDialog: false);
        bool availableAfter = recipe?.AvailableNow ?? false;
        var apparel = Wetsuit.apparel;
        ctx.Begin("spearfishing.wetsuit-recipe")
            .Setup("Developer finished the Spearfishing research project after the first readings")
            .Expect("researchPrerequisite", project.defName).Expect("availableBeforeResearch", false).Expect("availableAfterResearch", true)
            .Expect("madeAtTailoringBench", true).Expect("layers", "OnSkin").Expect("techLevel", "Medieval").Expect("apparelTags", 0)
            .Observe("researchPrerequisite", recipe?.researchPrerequisite?.defName ?? "none").Observe("finishedBefore", finishedBefore)
            .Observe("availableBeforeResearch", availableBefore).Observe("availableAfterResearch", availableAfter)
            .Observe("recipeUsers", string.Join(", ", users)).Observe("madeAtTailoringBench", users.Contains("HandTailoringBench") && users.Contains("ElectricTailoringBench"))
            .Observe("cost", recipe == null ? "none" : string.Join(", ", recipe.ingredients.Select(i => i.Summary)))
            .Observe("stuffCategories", string.Join(", ", Wetsuit.stuffCategories?.Select(s => s.defName) ?? Enumerable.Empty<string>()))
            .Observe("skillRequirements", recipe == null ? "none" : string.Join(", ", recipe.skillRequirements?.Select(s => $"{s.skill.defName} {s.minLevel}") ?? Enumerable.Empty<string>()))
            .Observe("layers", string.Join(", ", apparel.layers.Select(l => l.defName)))
            .Observe("bodyPartGroups", string.Join(", ", apparel.bodyPartGroups.Select(g => g.defName)))
            .Observe("techLevel", Wetsuit.techLevel).Observe("apparelTags", apparel.tags?.Count ?? 0)
            .Check(recipe != null && recipe.researchPrerequisite == project && !availableBefore && availableAfter && users.Contains("HandTailoringBench") &&
                   apparel.layers.Count == 1 && apparel.layers[0] == ApparelLayerDefOf.OnSkin && Wetsuit.techLevel == TechLevel.Medieval && (apparel.tags?.Count ?? 0) == 0,
                "the wetsuit is not a Spearfishing-research skin-layer garment made at a tailoring bench");
    }

    // A parka lowers the comfortable minimum, but Waves strips that warmth from the water cold limit.
    private static void Parka(BatchContext ctx, Pawn pawn)
    {
        float comfyNaked = pawn.GetStatValue(StatDefOf.ComfyTemperatureMin), limitNaked = WavesBridge.WaterColdLimit(pawn);
        var parka = Make(Kit.Def("Apparel_Parka"));
        pawn.apparel.Wear(parka, dropReplacedApparel: false, locked: true);
        float comfy = pawn.GetStatValue(StatDefOf.ComfyTemperatureMin), limit = WavesBridge.WaterColdLimit(pawn);
        ctx.Begin("spearfishing.parka-no-water-warmth").Subject(pawn)
            .Setup($"Developer put a {parka.Label} on {pawn.LabelShort}")
            .Expect("comfortLowered", true).Expect("waterColdLimitChange", "0.0")
            .Observe("comfyTemperatureMinNaked", comfyNaked.ToString("0.0")).Observe("comfyTemperatureMinWithParka", comfy.ToString("0.0"))
            .Observe("comfortLowered", comfy < comfyNaked - 10f)
            .Observe("waterColdLimitNaked", limitNaked.ToString("0.0")).Observe("waterColdLimitWithParka", limit.ToString("0.0"))
            .Observe("waterColdLimitChange", (limit - limitNaked).ToString("0.0"))
            .Check(pawn.apparel.Contains(parka) && comfy < comfyNaked - 10f && Kit.Near(limit, limitNaked, 0.01f),
                "the parka was not worn, did not warm the pawn on land, or warmed them in the water");
    }

    // One wetsuit worn over the parka: Waves' water insulation shown and raised by the suit's offset (the basic suit's own; the
    // neoprene twice that; the thermal 35), the water cold limit lowered by exactly that, the explanation naming the suit, every
    // middle- and shell-layer garment still worn with it, and the tier suits on the basic suit's slot, from a fixed material.
    // Taken off again after the reading.
    private static void SuitRows(DefTable defs, Pawn pawn, ThingDef def, Pawn other)
    {
        var stat = Insulation;
        string item = def.defName;
        float basicOffset = Wetsuit.equippedStatOffsets.GetStatOffsetFromList(stat);
        float offsetDef = def.equippedStatOffsets.GetStatOffsetFromList(stat);
        float insulationBare = pawn.GetStatValue(stat), limitBare = WavesBridge.WaterColdLimit(pawn);
        var suit = Make(def);
        pawn.apparel.Wear(suit, dropReplacedApparel: false, locked: true);
        float insulation = pawn.GetStatValue(stat), limit = WavesBridge.WaterColdLimit(pawn);
        bool shown = stat.Worker.ShouldShowFor(StatRequest.For(pawn));
        string explanation = stat.Worker.GetExplanationFull(StatRequest.For(pawn), ToStringNumberSense.Absolute, insulation).Replace("\n", " | ");
        // Every middle- or shell-layer garment a human can wear must combine with it. Garments that are themselves on the skin
        // layer (tribalwear, for example) may not, and are listed.
        var outer = DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.IsApparel && !d.apparel.layers.Contains(ApparelLayerDefOf.OnSkin) &&
            (d.apparel.layers.Contains(ApparelLayerDefOf.Middle) || d.apparel.layers.Contains(ApparelLayerDefOf.Shell))).ToList();
        var outerConflicts = outer.Where(d => !ApparelUtility.CanWearTogether(def, d, BodyDefOf.Human)).Select(d => d.defName).ToList();
        bool parkaToo = pawn.apparel.WornApparel.Any(a => a.def.defName == "Apparel_Parka") && pawn.apparel.Contains(suit);

        if (def == Wetsuit) defs.Row(item, "insulationOffset", "> 0", offsetDef, offsetDef > 0f);
        else if (def.defName == NeopreneDef) defs.Near(item, "insulationOffset", 2f * basicOffset, offsetDef);
        else defs.Near(item, "insulationOffset", 35f, offsetDef);
        defs.Is(item, "shownInStatPanel", true, shown)
            .Near(item, "insulationWithout", 0f, insulationBare)
            .Near(item, "insulationWith", offsetDef, insulation)
            .Near(item, "waterColdLimitChange", -offsetDef, limit - limitBare, 0.01f)
            .Is(item, "explanationNamesSuit", true, explanation.IndexOf(def.label, System.StringComparison.OrdinalIgnoreCase) >= 0)
            .Row(item, "outerConflicts", 0, outerConflicts.Count == 0 ? "0" : string.Join(", ", outerConflicts), outerConflicts.Count == 0)
            .Is(item, "parkaAndSuitWornTogether", true, parkaToo)
            .Info(item, "statPanelValue", stat.ValueToString(insulation, ToStringNumberSense.Offset))
            .Info(item, "waterColdLimitWith", limit.ToString("0.0"))
            .Info(item, "otherPawnWaterColdLimit", WavesBridge.WaterColdLimit(other).ToString("0.0"));
        if (def != Wetsuit)
        {
            bool sameSlot = def.apparel.layers.SequenceEqual(Wetsuit.apparel.layers) &&
                            def.apparel.bodyPartGroups.OrderBy(g => g.defName).SequenceEqual(Wetsuit.apparel.bodyPartGroups.OrderBy(g => g.defName));
            var tiers = new[] { Wetsuit, Kit.DefOrNull(NeopreneDef), Kit.DefOrNull(ThermalDef) }.Where(d => d != null && d != def).ToList();
            var wornWith = tiers.Where(d => ApparelUtility.CanWearTogether(d, def, BodyDefOf.Human)).Select(d => d.defName).ToList();
            defs.Is(item, "sameLayerAndBodyPartsAsBasic", true, sameSlot)
                .Row(item, "wearableWithOtherWetsuits", "none", wornWith.Count == 0 ? "none" : string.Join(", ", wornWith), wornWith.Count == 0)
                .Is(item, "madeFromStuff", false, def.MadeFromStuff)
                .Row(item, "techLevel", def.defName == NeopreneDef ? "Industrial" : "Spacer", def.techLevel,
                    def.techLevel == (def.defName == NeopreneDef ? TechLevel.Industrial : TechLevel.Spacer))
                .Row(item, "apparelTags", 0, def.apparel.tags?.Count ?? 0, (def.apparel.tags?.Count ?? 0) == 0)
                .Info(item, "cost", string.Join(", ", def.costList?.Select(c => $"{c.thingDef.defName} {c.count}") ?? Enumerable.Empty<string>()));
        }
        pawn.apparel.Unlock(suit);
        pawn.apparel.Remove(suit);
        suit.Destroy();
    }

    // In water just above the thermal suit's limit: the neoprene diver, the tier below, is chilled and sent home; the thermal
    // diver stays unchilled and keeps working.
    private IEnumerable<Wait> Chill(BatchContext ctx, Pawn lower, Pawn best, float sea, float limitLower, bool arriveTimedOut, System.Action keep)
    {
        const string id = "spearfishing.wetsuit-no-hypothermia";
        var map = ctx.Map;
        var shoreLower = SpearfishingUtility.ShoreCellNear(lower);
        var shoreBest = SpearfishingUtility.ShoreCellNear(best);
        float air = map.mapTemperature.OutdoorTemp;
        float comfyLower = lower.GetStatValue(StatDefOf.ComfyTemperatureMin), comfyBest = best.GetStatValue(StatDefOf.ComfyTemperatureMin);
        if (!Kit.Require(ctx, id,
                (!arriveTimedOut, "both pawns reached their deep-water spots"),
                (lower.Position.GetTerrain(map) == TerrainDefOf.WaterOceanDeep && best.Position.GetTerrain(map) == TerrainDefOf.WaterOceanDeep, "both stand in deep water"),
                (air >= comfyLower && air >= comfyBest, $"the air ({air:0.#} C) is no colder than either pawn's comfortable minimum, so only the sea can chill them"),
                (Hypothermia(lower) < 0.001f && Hypothermia(best) < 0.001f, "neither pawn has hypothermia yet"),
                (sea < limitLower - DiveRules.WaterColdMargin, "the sea is below the neoprene suit's limit less the safety margin")))
            yield break;

        // The safety exit a diver at sea would take now.
        var exitLower = DiveSafety.MustHeadHome(lower, shoreLower);
        var exitBest = DiveSafety.MustHeadHome(best, shoreBest);
        float maxLower = 0f, maxBest = 0f;
        bool downed = false, moved = false;
        IntVec3 atLower = lower.Position, atBest = best.Position;
        yield return Wait.Ticks(ChillTicks, Kit.All(keep, () =>
        {
            if (Hypothermia(lower) > maxLower) maxLower = Hypothermia(lower);
            if (Hypothermia(best) > maxBest) maxBest = Hypothermia(best);
            downed |= lower.Downed || best.Downed;
            moved |= lower.Position != atLower || best.Position != atBest;
        }));
        ctx.Begin(id).Subject(lower, best)
            .Expect("hypothermiaNeoprene", "> 0").Expect("hypothermiaThermal", "0.000").Expect("exitNeoprene", "Cold").Expect("exitThermal", "None")
            .Observe("sea", sea.ToString("0.0")).Observe("air", air.ToString("0.0")).Observe("ticks", ChillTicks)
            .Observe("waterColdLimitNeoprene", limitLower.ToString("0.0")).Observe("waterColdLimitThermal", WavesBridge.WaterColdLimit(best).ToString("0.0"))
            .Observe("coldMargin", DiveRules.WaterColdMargin)
            .Observe("wornNeoprene", string.Join(", ", lower.apparel.WornApparel.Select(a => a.def.defName)))
            .Observe("wornThermal", string.Join(", ", best.apparel.WornApparel.Select(a => a.def.defName)))
            .Observe("hypothermiaNeoprene", maxLower.ToString("0.000")).Observe("hypothermiaThermal", maxBest.ToString("0.000"))
            .Observe("exitNeoprene", exitLower.ToString()).Observe("exitThermal", exitBest.ToString())
            .Observe("downed", downed).Observe("moved", moved)
            .Evidence("Hypothermia is the highest severity seen on any tick; vanilla rewarming takes some back between Waves' chills.")
            .Check(maxLower > 0.001f && maxBest < 0.0001f && exitLower == DiveSafety.Exit.Cold && exitBest == DiveSafety.Exit.None && !downed && !moved,
                "the neoprene diver was not chilled, the thermal one was, or the trip safety exits disagreed with the thermal wetsuit");
    }
}
