using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldDevTests;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 09, the gear tiers spec and ADR 0012. Every diving item past the wooden gear is unlocked by the
// Spearfishing research plus the vanilla project of its era, and by no smaller set of them; it is made at its era's bench.
// Masks raise the dive success stat, which multiplies each catch roll's chance and the dive's length. Spearguns are ranged
// weapons that dive with Shooting. Over the same number of catch rolls in equal zones, a diver with the best gear lands more
// fish and stays down longer than one with the pole spear alone.
//
// Ticket 39 merged this batch's per-item cases. The research gates and the masks', snorkels' and rebreather's stats are rows
// of one table-driven case, spearfishing.gear-defs, which names each failing row by item and stat. The four "lands more
// fish" comparisons (steel-tipped spear and glass mask, low-volume mask, band speargun, pneumatic speargun) are one, with
// the best tier: a pneumatic speargun diver in the low-volume mask (Shooting 10) against a pole spear diver with no mask
// (Melee 10). The same run shows that speargun dives train Shooting alone and that the low-volume mask stays drawn on a
// swimmer. The tiers between are checked by their stats here and by the dive formulas under dotnet test
// (Tests/Spearfishing.Tests/DiveRulesTests.cs).
//
// Mechanical setup: the harness has no coastal start, so the developer paints two equal 12x10 strips of WaterOceanDeep either
// side of a 6-cell land strip and zones each. Each diver is pinned to one strip and its half of the land by an allowed area,
// because the work giver picks the nearer zone by its first cell. Both are held rested, have hypothermia removed every tick
// so the cold (ticket 10's subject) cannot end a trip early, and both strips are refilled to full stock every tick, so the
// better catcher does not thin its own water. Waves' swim limits are off for the comparison, so no dive is cut for Rest or
// cold and the dive lengths differ by dive success alone. Catch rolls are counted every tick from the trip's roll count
// (ticket 21: several rolls a dive), caught if the stringer grew in the same tick. After its Nth roll a diver's Spearfishing
// priority goes to 0 and its trip ends.
public class GearBatch : Batch
{
    private const int SeaWidth = 12, LandWidth = 6, Height = 10;
    // Pole spear at Melee 10: 0.56 x 0.65 x 0.6 = 0.22 a roll. Pneumatic speargun and low-volume mask at Shooting 10:
    // 0.56 x 0.65 x 1.15 x 1.35 = 0.57 a roll. Over 100 rolls each the expected gap is about 35 fish with a standard deviation
    // of about 6.5, so luck alone never decides it. The best diver fills its stringer in about 7 rolls, so it walks home about
    // 14 times; the tick budget allows for that.
    private const int DiveSkill = 10, RollsEach = 100, CompareTicks = 90000;

    private const string BandSpeargunDefName = "Spearfishing_BandSpeargun"; // not translated
    private const string PneumaticSpeargunDefName = "Spearfishing_PneumaticSpeargun"; // not translated
    private const int SpeargunShots = 3;

    public override string Id => "spearfishing-gear";
    // On the default 75-cell map a 54-cell-wide layout reached the 5-cell edge band where zones cannot be painted.
    public override int MapSize => 125;
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.gear-defs", Levels.Mechanical),
        new PlannedCase("spearfishing.steel-tipped-spear", Levels.Mechanical),
        new PlannedCase("spearfishing.speargun-range-no-ammo", Levels.Mechanical),
        new PlannedCase("spearfishing.pneumatic-speargun-range-no-ammo", Levels.Mechanical),
        new PlannedCase("spearfishing.gear-lands-more-fish", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.speargun-trains-shooting", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.low-volume-mask-drawn-in-water", Levels.PlayerWorkflow),
    };

    // One craftable item's research gate: exactly these projects, none of them alone or in any smaller set. Benches: the
    // recipe's users must include these (or be exactly these). Tech level when the spec names one.
    private sealed record Unlock(string Def, string[] Projects, string[] Benches = null, bool ExactBenches = false, TechLevel? Tech = null,
        string[] NotAt = null, bool BenchBuildable = false);

    private const string S = "Spearfishing_Spearfishing", Biofuel = "BiofuelRefining", Machining = "Machining"; // not translated
    private const string AdvFab = "AdvancedFabrication", Recon = "ReconArmor"; // not translated
    private static readonly string[] Tailoring = { "HandTailoringBench", "ElectricTailoringBench" }; // not translated

    private static readonly Unlock[] Unlocks =
    {
        new("Spearfishing_SteelPoleSpear", new[] { S }),
        new("Spearfishing_GlassMask", new[] { S }),
        new("Spearfishing_PlasticFins", new[] { S, Biofuel }),
        new("Spearfishing_FoamBuoy", new[] { S, Biofuel }, Tailoring, Tech: TechLevel.Industrial, NotAt: new[] { "CraftingSpot" }),
        new("Spearfishing_NeopreneWetsuit", new[] { S, Biofuel }, Tailoring),
        new("Spearfishing_ThermalWetsuit", new[] { S, Recon }, new[] { "FabricationBench" }, ExactBenches: true),
        new("Spearfishing_LowVolumeMask", new[] { S, Machining }, new[] { "TableMachining" }, Tech: TechLevel.Industrial),
        new(BandSpeargunDefName, new[] { S, Machining }, new[] { "TableMachining" }),
        new(PneumaticSpeargunDefName, new[] { S, AdvFab }),
        new("Spearfishing_LongCarbonFins", new[] { S, AdvFab }),
        // The author moved the dry snorkel to the machining table on 2026-11-17, so it needs Machining as well.
        new("Spearfishing_DrySnorkel", new[] { S, Biofuel, Machining }, new[] { "TableMachining" }, ExactBenches: true, Tech: TechLevel.Industrial, BenchBuildable: true),
        new("Spearfishing_Rebreather", new[] { S, AdvFab }, new[] { "FabricationBench" }, ExactBenches: true, Tech: TechLevel.Spacer),
    };

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; Odyssey active {ModsConfig.OdysseyActive}; Ideology active {ModsConfig.IdeologyActive}; " +
                  $"outdoor temperature {map.mapTemperature.OutdoorTemp:0.#} C");
        var defs = new DefTable();
        ResearchRows(ctx, defs);
        SnorkelRows(defs);
        Kit.RemoveStartingColonists(ctx);
        foreach (var wait in SpeargunRange(ctx, BandSpeargunDefName, "spearfishing.speargun-range-no-ammo", 4.9f, 3f, 4, new IntVec3(6, 0, 2))) yield return wait;
        foreach (var wait in SpeargunRange(ctx, PneumaticSpeargunDefName, "spearfishing.pneumatic-speargun-range-no-ammo", 5.9f, 2.6f, 5, new IntVec3(7, 0, 1)))
            yield return wait;

        var area = Kit.Area(ctx, SeaWidth * 2 + LandWidth, Height);
        var seaA = area.Cells.Where(c => c.x - area.minX < SeaWidth).ToList();
        var seaB = area.Cells.Where(c => c.x - area.minX >= SeaWidth + LandWidth).ToList();
        var landA = area.Cells.Where(c => c.x - area.minX >= SeaWidth && c.x - area.minX < SeaWidth + LandWidth / 2).ToList();
        var landB = area.Cells.Where(c => c.x - area.minX >= SeaWidth + LandWidth / 2 && c.x - area.minX < SeaWidth + LandWidth).ToList();
        foreach (var c in seaA.Concat(seaB)) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(seaA);
        var zoneA = map.zoneManager.ZoneAt(seaA[0]) as Zone_Spearfishing;
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(seaB);
        var zoneB = map.zoneManager.ZoneAt(seaB[0]) as Zone_Spearfishing;
        ctx.Setup($"Developer painted two {SeaWidth}x{Height} strips of WaterOceanDeep in {area} either side of a {LandWidth}-cell land strip, " +
                  $"and a spearfishing zone over each: {zoneA?.Cells.Count ?? 0} and {zoneB?.Cells.Count ?? 0} cells");

        var plain = Kit.Worker(ctx, landA[landA.Count / 2], SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        var best = Kit.Worker(ctx, landB[landB.Count / 2], SpearfishingDefOf.Spearfishing, SkillDefOf.Shooting);
        Equip(ctx, plain, SpearfishingDefOf.Spearfishing_PoleSpear);
        // The steel-tipped spear's case reads it in a diver's hands; the best diver holds it for that reading only.
        var steel = Equip(ctx, best, DiveGearDefOf.Spearfishing_SteelPoleSpear);
        SteelSpear(ctx, steel, plain);
        Equip(ctx, best, Kit.Def(PneumaticSpeargunDefName));
        MaskRows(ctx, defs, plain);
        defs.Report(ctx.Begin("spearfishing.gear-defs"), "gear");

        var mask = (Apparel)ThingMaker.MakeThing(DiveGearDefOf.Spearfishing_LowVolumeMask);
        best.apparel.Wear(mask, dropReplacedApparel: false, locked: true);
        var plainSkill = plain.skills.GetSkill(SkillDefOf.Melee);
        var bestSkill = best.skills.GetSkill(SkillDefOf.Shooting);
        foreach (var skill in new[] { plainSkill, bestSkill })
        {
            skill.Level = DiveSkill;
            skill.xpSinceLastLevel = skill.XpRequiredForLevelUp / 2f;
        }
        ctx.Setup($"Developer set {plain.LabelShort}'s Melee and {best.LabelShort}'s Shooting to {DiveSkill}, halfway to the next level; {best.LabelShort} wears " +
                  $"{string.Join(", ", best.apparel.WornApparel.Select(a => a.def.defName))}; {plain.LabelShort} wears " +
                  string.Join(", ", plain.apparel.WornApparel.Select(a => a.def.defName)));
        Pin(ctx, plain, landA.Concat(seaA), "plain");
        Pin(ctx, best, landB.Concat(seaB), "best gear");

        if (!Kit.Require(ctx, "spearfishing.gear-lands-more-fish",
                (zoneA != null && zoneB != null && zoneA != zoneB && zoneA.Cells.Count == zoneB.Cells.Count, "two separate zones of equal size"),
                (Kit.Near(zoneA?.FishCapacity ?? 0f, zoneB?.FishCapacity ?? -1f, 0.01f), "both zones read the same capacity"),
                (SpearfishingUtility.Spear(plain) != null && SpearfishingUtility.Spear(best) != null, "both divers hold a spear or speargun"),
                (SpearfishingUtility.DiveSkill(SpearfishingUtility.Spear(best)) == SkillDefOf.Shooting && !bestSkill.TotallyDisabled,
                 "the speargun diver dives with an enabled Shooting skill"),
                (SpearfishingUtility.DiveSkillLevel(plain) == DiveSkill && SpearfishingUtility.DiveSkillLevel(best) == DiveSkill, $"both dive skills are {DiveSkill}"),
                (WavesBridge.SwimmingOn, "Waves swimming is on")))
        {
            Kit.SkipRemaining(ctx, this, "the comparison's setup failed", CoverageReasons.Blocked);
            yield break;
        }

        foreach (var wait in Compare(ctx, plain, best, zoneA, zoneB)) yield return wait;
    }

    // ---- Defs table ------------------------------------------------------------------------------------------------------

    // The Spearfishing project's place in the tree, then each item's research gate. Every subset of an item's projects is set
    // directly in the research manager's progress table and AvailableNow read; the table is put back in the same call (no tick
    // passes), so the readings do not depend on each other's order. Spearfishing is then finished for the rest of the batch.
    private static void ResearchRows(BatchContext ctx, DefTable defs)
    {
        var project = DiveGearDefOf.Spearfishing_Spearfishing;
        string name = project.defName;
        var overlaps = DefDatabase<ResearchProjectDef>.AllDefsListForReading
            .Where(p => p != project && p.tab == project.tab && System.Math.Abs(p.ResearchViewX - project.ResearchViewX) < 0.9f &&
                        System.Math.Abs(p.ResearchViewY - project.ResearchViewY) < 0.6f)
            .Select(p => p.defName).ToList();
        defs.Row(name, "techLevel", "Medieval", project.techLevel, project.techLevel == TechLevel.Medieval)
            .Row(name, "prerequisites", "Smithing", string.Join(", ", project.prerequisites?.Select(p => p.defName) ?? Enumerable.Empty<string>()),
                project.prerequisites?.Any(p => p.defName == "Smithing") == true) // not translated
            .Is(name, "finishedAtStart", false, project.IsFinished)
            .Row(name, "overlappingNodes", 0, overlaps.Count == 0 ? "0" : string.Join(", ", overlaps), overlaps.Count == 0)
            .Info(name, "position", $"({project.ResearchViewX:0.00}, {project.ResearchViewY:0.00}) on {project.tab?.defName ?? "none"}")
            .Info(name, "cost", project.baseCost);

        var progress = HarmonyLib.AccessTools.FieldRefAccess<ResearchManager, Dictionary<ResearchProjectDef, float>>("progress")(Find.ResearchManager); // not translated
        var finishedBefore = DefDatabase<ResearchProjectDef>.AllDefsListForReading.Where(p => p.IsFinished).ToList();
        foreach (var unlock in Unlocks)
        {
            var item = Kit.DefOrNull(unlock.Def);
            if (item == null)
            {
                defs.Row(unlock.Def, "loaded", true, false, false);
                continue;
            }
            var recipes = DefDatabase<RecipeDef>.AllDefsListForReading.Where(r => r.ProducedThingDef == item).ToList();
            defs.Row(unlock.Def, "recipes", 1, recipes.Count, recipes.Count == 1);
            var recipe = recipes.FirstOrDefault();
            if (recipe == null) continue;
            var needs = new[] { recipe.researchPrerequisite }.Concat(recipe.researchPrerequisites ?? new List<ResearchProjectDef>())
                .Where(p => p != null).Select(p => p.defName).Distinct().OrderBy(n => n).ToList();
            var expected = unlock.Projects.OrderBy(n => n).ToList();
            defs.Row(unlock.Def, "research", string.Join(", ", expected), string.Join(", ", needs), needs.SequenceEqual(expected));

            var gates = unlock.Projects.Select(p => DefDatabase<ResearchProjectDef>.GetNamedSilentFail(p)).ToArray();
            if (gates.Any(g => g == null))
            {
                defs.Row(unlock.Def, "researchLoaded", string.Join(", ", unlock.Projects), "missing", false);
                continue;
            }
            var had = new bool[gates.Length];
            var before = new float[gates.Length];
            for (int i = 0; i < gates.Length; i++) had[i] = progress.TryGetValue(gates[i], out before[i]);
            void Set(int set)
            {
                for (int i = 0; i < gates.Length; i++) progress[gates[i]] = (set & (1 << i)) != 0 ? gates[i].baseCost : 0f;
            }
            int all = (1 << gates.Length) - 1;
            var unlockedBy = new List<string>();
            for (int set = 0; set < all; set++)
            {
                Set(set);
                if (recipe.AvailableNow)
                    unlockedBy.Add(set == 0 ? "none" : string.Join("+", gates.Where((g, i) => (set & (1 << i)) != 0).Select(g => g.defName)));
            }
            Set(all);
            bool withAll = recipe.AvailableNow;
            var users = recipe.AllRecipeUsers.ToList();
            // The bench the recipe is made at can be built with the item's own research done (the dry snorkel's machining table).
            bool benchBuildable = users.Any(u => u.researchPrerequisites == null || u.researchPrerequisites.All(p => p.IsFinished));
            for (int i = 0; i < gates.Length; i++)
            {
                if (had[i]) progress[gates[i]] = before[i];
                else progress.Remove(gates[i]);
            }
            defs.Row(unlock.Def, "unlockedByFewerProjects", "none", unlockedBy.Count == 0 ? "none" : string.Join("; ", unlockedBy), unlockedBy.Count == 0)
                .Is(unlock.Def, "availableWithAllProjects", true, withAll)
                .Info(unlock.Def, "cost", string.Join(", ", recipe.ingredients.Select(i => i.Summary)));
            var userNames = users.Select(u => u.defName).ToList();
            if (unlock.Benches != null)
            {
                bool ok = unlock.ExactBenches ? userNames.OrderBy(n => n).SequenceEqual(unlock.Benches.OrderBy(n => n)) : unlock.Benches.All(userNames.Contains);
                defs.Row(unlock.Def, "benches", (unlock.ExactBenches ? "exactly " : "") + string.Join(", ", unlock.Benches), string.Join(", ", userNames), ok);
                if (unlock.BenchBuildable) defs.Is(unlock.Def, "benchBuildableWithItsResearch", true, benchBuildable);
            }
            else defs.Info(unlock.Def, "benches", string.Join(", ", userNames));
            foreach (var bench in unlock.NotAt ?? new string[0]) defs.Is(unlock.Def, "madeAt" + bench, false, userNames.Contains(bench));
            if (unlock.Tech != null) defs.Row(unlock.Def, "techLevel", unlock.Tech, item.techLevel, item.techLevel == unlock.Tech);
        }
        bool restored = DefDatabase<ResearchProjectDef>.AllDefsListForReading.All(p => p.IsFinished == finishedBefore.Contains(p));
        defs.Is("research", "restoredAfterReadings", true, restored);

        Find.ResearchManager.FinishProject(project, doCompletionDialog: false);
        ctx.Setup("Developer read every item's research gate in the research manager's progress table, put it back, then finished the Spearfishing research project");
    }

    // The snorkel slot, read from the defs and the game's own slot rule: snorkeling enjoyment and session, surface rest and dive
    // success offsets (gear tiers tickets 04 and 09), and which masks and snorkels each is worn with.
    private static void SnorkelRows(DefTable defs)
    {
        var body = BodyDefOf.Human;
        var wooden = DiveGearDefOf.Spearfishing_Snorkel;
        var dry = DrySnorkelDefOf.Spearfishing_DrySnorkel;
        var reb = RebreatherDefOf.Spearfishing_Rebreather;
        var glass = DiveGearDefOf.Spearfishing_GlassMask;
        var lowVolume = DiveGearDefOf.Spearfishing_LowVolumeMask;
        foreach (var (def, enjoyment, session, rest) in new[] { (wooden, 0.35f, 0.6f, 0f), (dry, 0.5f, 0.8f, -0.25f), (reb, 0.6f, 1f, -0.4f) })
        {
            float Offset(StatDef stat) => def.equippedStatOffsets?.GetStatOffsetFromList(stat) ?? 0f;
            defs.Near(def.defName, "snorkelingEnjoymentOffset", enjoyment, Offset(SnorkelDefOf.Spearfishing_SnorkelingEnjoyment))
                .Near(def.defName, "snorkelingSessionOffset", session, Offset(SnorkelDefOf.Spearfishing_SnorkelingSession))
                .Near(def.defName, "surfaceRestOffset", rest, Offset(SurfaceRestDefOf.Spearfishing_SurfaceRest))
                .Near(def.defName, "diveSuccessOffset", 0f, Offset(DiveGearDefOf.Spearfishing_DiveSuccess))
                .Is(def.defName, "wornWithGlassMask", true, ApparelUtility.CanWearTogether(glass, def, body))
                .Is(def.defName, "wornWithLowVolumeMask", true, ApparelUtility.CanWearTogether(lowVolume, def, body));
        }
        defs.Is(dry.defName, "wornWithWoodenSnorkel", false, ApparelUtility.CanWearTogether(wooden, dry, body))
            .Is(reb.defName, "wornWithWoodenSnorkel", false, ApparelUtility.CanWearTogether(wooden, reb, body))
            .Is(reb.defName, "wornWithDrySnorkel", false, ApparelUtility.CanWearTogether(dry, reb, body))
            .Row(reb.defName, "recipeTechLevel", "Spacer", reb.techLevel, reb.techLevel == TechLevel.Spacer);
    }

    // The masks on a diver: dive success shown in the stat panel, 1 bare and 1 + the mask's offset with it (glass 0.2,
    // low-volume 0.35), the explanation naming the mask, every headgear worn with it, and a longer dive. The low-volume mask
    // takes the glass mask's slot and is worn with the snorkel and a helmet. Each is taken off again after its reading.
    private static void MaskRows(BatchContext ctx, DefTable defs, Pawn pawn)
    {
        var stat = DiveGearDefOf.Spearfishing_DiveSuccess;
        var body = BodyDefOf.Human;
        float bare = pawn.GetStatValue(stat);
        bool shownBare = stat.Worker.ShouldShowFor(StatRequest.For(pawn));
        int level = SpearfishingUtility.DiveSkillLevel(pawn);
        var headgear = DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.IsApparel && d.apparel.layers.Contains(ApparelLayerDefOf.Overhead)).ToList();
        int ticksGlass = 0;
        foreach (var (def, expected, withSnorkel) in new[] { (DiveGearDefOf.Spearfishing_GlassMask, 0.2f, false), (DiveGearDefOf.Spearfishing_LowVolumeMask, 0.35f, true) })
        {
            string item = def.defName;
            float offset = def.equippedStatOffsets.GetStatOffsetFromList(stat);
            var conflicts = headgear.Where(d => !ApparelUtility.CanWearTogether(def, d, body)).Select(d => d.defName).ToList();
            var worn = new List<Apparel> { (Apparel)ThingMaker.MakeThing(Kit.Def("Apparel_SimpleHelmet"), ThingDefOf.Steel) }; // not translated
            if (withSnorkel) worn.Add((Apparel)ThingMaker.MakeThing(DiveGearDefOf.Spearfishing_Snorkel));
            var mask = (Apparel)ThingMaker.MakeThing(def);
            worn.Add(mask);
            foreach (var a in worn) pawn.apparel.Wear(a, dropReplacedApparel: false, locked: true);
            bool allWorn = worn.All(pawn.apparel.Contains);
            float with = pawn.GetStatValue(stat);
            bool shown = shownBare && stat.Worker.ShouldShowFor(StatRequest.For(pawn));
            string explanation = stat.Worker.GetExplanationFull(StatRequest.For(pawn), ToStringNumberSense.Absolute, with).Replace("\n", " | ");
            int ticksBare = DiveRules.DiveTicksFor(level, bare), ticksWith = DiveRules.DiveTicksFor(level, with);
            defs.Near(item, "diveSuccessOffset", expected, offset)
                .Is(item, "shownInStatPanel", true, shown)
                .Near(item, "diveSuccessWithout", 1f, bare)
                .Near(item, "diveSuccessWith", 1f + expected, with)
                .Is(item, "explanationNamesMask", true, explanation.IndexOf(def.label, System.StringComparison.OrdinalIgnoreCase) >= 0)
                .Row(item, "headgearConflicts", 0, conflicts.Count == 0 ? "0" : string.Join(", ", conflicts), conflicts.Count == 0)
                .Is(item, withSnorkel ? "helmetSnorkelAndMaskWornTogether" : "helmetAndMaskWornTogether", true, allWorn)
                .Row(item, "diveTicks", $"> {(withSnorkel ? ticksGlass : ticksBare)}", ticksWith, ticksWith > (withSnorkel ? ticksGlass : ticksBare))
                .Info(item, "layers", string.Join(", ", def.apparel.layers.Select(l => l.defName)))
                .Info(item, "bodyPartGroups", string.Join(", ", def.apparel.bodyPartGroups.Select(g => g.defName)))
                .Info(item, "explanation", explanation);
            if (withSnorkel)
                defs.Is(item, "wornWithGlassMask", false, ApparelUtility.CanWearTogether(def, DiveGearDefOf.Spearfishing_GlassMask, body))
                    .Is(item, "wornWithSnorkel", true, ApparelUtility.CanWearTogether(def, DiveGearDefOf.Spearfishing_Snorkel, body));
            else ticksGlass = ticksWith;
            foreach (var a in worn)
            {
                pawn.apparel.Unlock(a);
                pawn.apparel.Remove(a);
                a.Destroy();
            }
        }
        defs.Info("masks", "headgearChecked", headgear.Count);
        ctx.Setup($"Developer put a steel simple helmet and each mask in turn (the low-volume mask with a wooden snorkel) on {pawn.LabelShort}, read dive success and took them off");
    }

    // ---- Comparison ------------------------------------------------------------------------------------------------------

    private IEnumerable<Wait> Compare(BatchContext ctx, Pawn plain, Pawn best, Zone_Spearfishing zoneA, Zone_Spearfishing zoneB)
    {
        var map = ctx.Map;
        var divers = new[] { plain, best };
        float powerPlain = SpearfishingUtility.Spear(plain).GetStatValue(SpearfishingDefOf.Spearfishing_DivePower);
        float powerBest = SpearfishingUtility.Spear(best).GetStatValue(SpearfishingDefOf.Spearfishing_DivePower);
        float successPlain = plain.GetStatValue(DiveGearDefOf.Spearfishing_DiveSuccess);
        float successBest = best.GetStatValue(DiveGearDefOf.Spearfishing_DiveSuccess);
        float chancePlain = DiveRules.CatchChance(DiveSkill, powerPlain, 1f, successPlain);
        float chanceBest = DiveRules.CatchChance(DiveSkill, powerBest, 1f, successBest);
        double gap = RollsEach * (chanceBest - chancePlain);
        double spread = System.Math.Sqrt(RollsEach * (chancePlain * (1 - chancePlain) + chanceBest * (1 - chanceBest)));
        double falseFail = UpperTail((gap - 0.5) / spread);

        var grid = MapComponent_FishStock.For(map);
        int refills = 0;
        void Refill()
        {
            if (!grid.AnyBelowCapacity) return;
            grid.RefillAll();
            refills++;
        }
        bool limitsOff = SetWavesSwimLimits(false);
        ctx.Setup(limitsOff ? "Developer turned Waves' swim limits setting off for the comparison, so no dive is cut for Rest or cold"
                            : "Waves' swim limits setting was not found, so dives may be cut for Rest or cold");
        ctx.Setup($"Developer counts each diver's catch rolls from the trip's roll count; each stops after {RollsEach}; Rest held full, " +
                  "hypothermia removed and both zones refilled to full stock every tick");

        // Experience in a skill: the levels' worth plus progress into the current one. Only the rises are added up, so skill
        // decay (which lowers skills of 10 and above, and keeps on while an early finisher waits) cannot cancel what dives taught.
        float Xp(Pawn p, SkillDef def)
        {
            var s = p.skills.GetSkill(def);
            return s.XpTotalEarned + s.xpSinceLastLevel;
        }
        var skills = new[] { SkillDefOf.Melee, SkillDefOf.Shooting };
        var last = divers.ToDictionary(p => p, p => skills.ToDictionary(s => s, s => Xp(p, s)));
        var learned = divers.ToDictionary(p => p, p => skills.ToDictionary(s => s, s => 0f));
        var counts = new Dictionary<Pawn, RollCount> { [plain] = new(), [best] = new() };
        var drawn = new LowVolumeDrawWatch();
        int hypothermiaRemoved = 0;
        void Watch()
        {
            Refill();
            foreach (var p in divers)
            {
                foreach (var s in skills)
                {
                    float now = Xp(p, s);
                    if (now > last[p][s]) learned[p][s] += now - last[p][s];
                    last[p][s] = now;
                }
                if (p.needs?.rest != null) p.needs.rest.CurLevel = 1f;
                var h = p.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia);
                if (h != null) { p.health.RemoveHediff(h); hypothermiaRemoved++; }
                var count = counts[p];
                count.Watch(p);
                if (!count.Stopped && count.Rolls.Count >= RollsEach)
                {
                    count.Stopped = true;
                    p.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
                    if (p.jobs.curDriver is JobDriver_DiveTrip) p.jobs.EndCurrentJob(JobCondition.InterruptForced);
                }
            }
            drawn.Watch(best);
        }
        var run = Wait.Until(() => divers.All(p => counts[p].Stopped), CompareTicks, Watch);
        run.While(() => divers.FirstOrDefault(p => p.Dead || p.Downed) is Pawn down ? $"{down.LabelShort} was {(down.Dead ? "killed" : "downed")}" : null);
        yield return run;
        if (limitsOff)
        {
            SetWavesSwimLimits(true);
            ctx.Setup("Developer turned Waves' swim limits setting back on");
        }

        var plainCount = counts[plain];
        var bestCount = counts[best];
        int caughtPlain = plainCount.Rolls.Take(RollsEach).Count(c => c), caughtBest = bestCount.Rolls.Take(RollsEach).Count(c => c);
        bool allRolled = plainCount.Rolls.Count >= RollsEach && bestCount.Rolls.Count >= RollsEach;
        bool longer = plainCount.DiveTicks.Count > 0 && bestCount.DiveTicks.Count > 0 && bestCount.DiveTicks.Average() > plainCount.DiveTicks.Average();
        string Lengths(RollCount c) => c.DiveTicks.Count == 0 ? "none" : $"{c.DiveTicks.Average():0.0} ticks over {c.DiveTicks.Count} dives";
        var fish = ctx.Begin("spearfishing.gear-lands-more-fish").Subject(plain, best)
            .Setup($"Hypothermia removed {hypothermiaRemoved} times across both divers; {refills} refills")
            .Expect("catchRolls", $"{RollsEach} each").Expect("bestGearCatchesMore", true).Expect("bestGearStaysDownLonger", true)
            .Expect("plainChancePerRoll", chancePlain.ToString("0.000")).Expect("bestGearChancePerRoll", chanceBest.ToString("0.000"))
            .Expect("plainExpectedCatch", (chancePlain * RollsEach).ToString("0.0")).Expect("bestGearExpectedCatch", (chanceBest * RollsEach).ToString("0.0"))
            .Expect("plainDiveTicks", DiveRules.DiveTicksFor(DiveSkill, successPlain)).Expect("bestGearDiveTicks", DiveRules.DiveTicksFor(DiveSkill, successBest))
            .Observe("timedOut", run.TimedOut).Observe("catchRollsPlain", plainCount.Rolls.Count).Observe("catchRollsBestGear", bestCount.Rolls.Count)
            .Observe("caughtPlain", caughtPlain).Observe("caughtBestGear", caughtBest).Observe("bestGearCatchesMore", caughtBest > caughtPlain)
            .Observe("plainDiveLength", Lengths(plainCount)).Observe("bestGearDiveLength", Lengths(bestCount)).Observe("bestGearStaysDownLonger", longer)
            .Observe("divePowerPlain", powerPlain).Observe("divePowerBestGear", powerBest)
            .Observe("diveSuccessPlain", successPlain).Observe("diveSuccessBestGear", successBest)
            .Observe("diveSkillAtEnd", $"{SpearfishingUtility.DiveSkillLevel(plain)} and {SpearfishingUtility.DiveSkillLevel(best)}")
            .Observe("zoneStockPlain", zoneA.FishStock).Observe("zoneStockBestGear", zoneB.FishStock).Observe("zoneCapacity", zoneA.FishCapacity)
            .Observe("chanceOfFailingByLuck", falseFail.ToString("0.000000")).Observe("swimLimitsOffForComparison", limitsOff)
            .Evidence($"Catches are counted per catch roll within each diver's first {RollsEach}; fish still on a stringer when a diver is stopped " +
                      $"are counted as caught but not ashore. At full stock the expected gap is {gap:0.0} fish with a standard deviation of {spread:0.0}.");
        if (run.Problem != null) fish.SetupFailed(run.Problem);
        else fish.Check(!run.TimedOut && allRolled && caughtBest > caughtPlain && longer,
            run.TimedOut ? "the divers did not both make their catch rolls in time" :
            "the diver with the pneumatic speargun and low-volume mask did not land more fish, or did not stay down longer, than the one with the pole spear");

        string Learned(Pawn p, SkillDef s) => learned[p][s].ToString("0");
        bool gunTrainsShooting = learned[best][SkillDefOf.Shooting] > 0f && learned[best][SkillDefOf.Melee] <= 0f;
        bool spearTrainsMelee = learned[plain][SkillDefOf.Melee] > 0f && learned[plain][SkillDefOf.Shooting] <= 0f;
        var xp = ctx.Begin("spearfishing.speargun-trains-shooting").Subject(plain, best)
            .Expect("speargunShootingLearned", "> 0").Expect("speargunMeleeLearned", 0)
            .Expect("spearMeleeLearned", "> 0").Expect("spearShootingLearned", 0)
            .Observe("speargunShootingLearned", Learned(best, SkillDefOf.Shooting)).Observe("speargunMeleeLearned", Learned(best, SkillDefOf.Melee))
            .Observe("spearMeleeLearned", Learned(plain, SkillDefOf.Melee)).Observe("spearShootingLearned", Learned(plain, SkillDefOf.Shooting))
            .Observe("catchRolls", $"{plainCount.Rolls.Count} and {bestCount.Rolls.Count}").Observe("timedOut", run.TimedOut);
        if (run.Problem != null) xp.SetupFailed(run.Problem);
        else xp.Check(allRolled && gunTrainsShooting && spearTrainsMelee,
            "speargun dives did not train Shooting alone, or pole spear dives did not train Melee alone");

        var look = ctx.Begin("spearfishing.low-volume-mask-drawn-in-water").Subject(best)
            .Expect("ticksInWaterDrawn", "> 0").Expect("ticksFaceDown", "> 0").Expect("ticksSwimmingNormalLook", "> 0").Expect("ticksWithoutMask", 0)
            .Observe("ticksInWaterDrawn", drawn.InWater).Observe("ticksNotRendered", drawn.Unrendered).Observe("ticksFaceDown", drawn.FaceDown)
            .Observe("ticksSwimmingNormalLook", drawn.NormalSwim).Observe("ticksWithoutMask", drawn.Missing).Observe("firstMiss", drawn.FirstMiss ?? "none")
            .Evidence("Each tick the best-gear diver is in the water and not under it, the draw list its render tree built for the frames since the " +
                      "last tick is searched for the low-volume mask's node; ticks with no draw list yet are counted apart.");
        if (run.Problem != null) look.SetupFailed(run.Problem);
        else look.Check(drawn.InWater > 0 && drawn.FaceDown > 0 && drawn.NormalSwim > 0 && drawn.Missing == 0,
            "the low-volume mask was not drawn on a swimmer in the water, face down or swimming out and home");
    }

    private static void SteelSpear(BatchContext ctx, ThingWithComps steel, Pawn plain)
    {
        var def = steel.def;
        float steelPower = steel.GetStatValue(SpearfishingDefOf.Spearfishing_DivePower);
        float polePower = SpearfishingUtility.Spear(plain).GetStatValue(SpearfishingDefOf.Spearfishing_DivePower);
        var verbs = steel.GetComp<CompEquippable>()?.AllVerbs ?? new List<Verb>();
        var tools = def.tools ?? new List<Tool>();
        var recipe = DefDatabase<RecipeDef>.AllDefsListForReading.FirstOrDefault(r => r.ProducedThingDef == def);
        var users = recipe?.AllRecipeUsers.Select(u => u.defName).ToList() ?? new List<string>();
        var owner = steel.ParentHolder is Pawn_EquipmentTracker eq ? eq.pawn : null;
        bool counts = owner != null && SpearfishingUtility.Spear(owner) == steel;
        ctx.Begin("spearfishing.steel-tipped-spear").Subject(owner)
            .Expect("meleeWeapon", true).Expect("meleeVerbs", "> 0").Expect("divePowerAbovePoleSpear", true).Expect("countsAsSpear", true)
            .Expect("madeAtSmithy", true).Expect("craftingSpot", false)
            .Observe("meleeWeapon", def.IsMeleeWeapon).Observe("meleeVerbs", verbs.Count(v => v.IsMeleeAttack))
            .Observe("tools", string.Join("; ", tools.Select(t => $"{t.label} {t.power} ({string.Join("/", t.capacities.Select(c => c.defName))}), AP {t.armorPenetration:0.00}")))
            .Observe("divePowerSteelTipped", steelPower).Observe("divePowerPoleSpear", polePower).Observe("divePowerAbovePoleSpear", steelPower > polePower)
            .Observe("quality", steel.TryGetComp<CompQuality>()?.Quality.ToString() ?? "none").Observe("countsAsSpear", counts)
            .Observe("weaponTags", string.Join(", ", def.weaponTags ?? new List<string>())).Observe("recipeUsers", string.Join(", ", users))
            .Observe("madeAtSmithy", users.Contains("FueledSmithy") && users.Contains("ElectricSmithy")).Observe("craftingSpot", users.Contains("CraftingSpot"))
            .Observe("cost", recipe == null ? "none" : string.Join(", ", recipe.ingredients.Select(i => i.Summary)))
            .Check(def.IsMeleeWeapon && verbs.Any(v => v.IsMeleeAttack) && tools.Any(t => t.capacities.Contains(DefDatabase<ToolCapacityDef>.GetNamed("Stab"))) &&
                   steelPower > polePower && counts && users.Contains("FueledSmithy") && !users.Contains("CraftingSpot"),
                "the steel-tipped pole spear is not a real melee weapon, is not a spear, or does not out-dive the pole spear");
    }

    private static ThingWithComps Equip(BatchContext ctx, Pawn pawn, ThingDef def)
    {
        pawn.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(def);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        pawn.equipment.AddEquipment(spear);
        ctx.Setup($"Developer equipped {pawn.LabelShort} with a normal {def.label}");
        return spear;
    }

    private static void Pin(BatchContext ctx, Pawn pawn, IEnumerable<IntVec3> cells, string name)
    {
        var map = ctx.Map;
        if (!map.areaManager.TryMakeNewAllowed(out Area_Allowed allowed)) throw new SetupException("no room for another allowed area");
        int count = 0;
        foreach (var c in cells) { allowed[c] = true; count++; }
        pawn.playerSettings.AreaRestrictionInPawnCurrentMap = allowed;
        ctx.Setup($"Developer restricted {pawn.LabelShort} ({name}) to an allowed area of {count} cells: its sea strip and half the land");
    }

    // Sets WavesMod.Settings.swimLimits (test only, by reflection); false when the setting is not found.
    private static bool SetWavesSwimLimits(bool on)
    {
        var mod = HarmonyLib.AccessTools.TypeByName("WavesMod"); // not translated
        var settings = mod == null ? null : HarmonyLib.AccessTools.Property(mod, "Settings")?.GetValue(null); // not translated
        var field = settings == null ? null : HarmonyLib.AccessTools.Field(settings.GetType(), "swimLimits"); // not translated
        if (field == null) return false;
        field.SetValue(settings, on);
        return WavesBridge.SwimLimitsOn == on;
    }

    // Catch rolls and dive lengths of one diver, read from the trip's own counts every tick: at most one roll a tick; only a
    // roll adds to the stringer, and it empties only when a trip ends. Each dive's planned length is read on its first tick
    // (ticket 25), since a dive can end early when the stringer fills.
    private sealed class RollCount
    {
        public readonly List<bool> Rolls = new();
        public readonly List<int> DiveTicks = new();
        public bool Stopped;
        private JobDriver_DiveTrip driver;
        private int rollsSeen, stringerSeen;
        private bool inDive;

        public void Watch(Pawn pawn)
        {
            var current = pawn.jobs.curDriver as JobDriver_DiveTrip;
            bool diving = current != null && current.CurToilString == "Dive"; // the dive toil's debug name, not translated
            if (diving && !inDive) DiveTicks.Add(current.DiveTicks);
            inDive = diving;
            if (current != null && current == driver && current.CatchRolls > rollsSeen) Rolls.Add(current.FishOnStringer > stringerSeen);
            driver = current;
            rollsSeen = current?.CatchRolls ?? 0;
            stringerSeen = current?.FishOnStringer ?? 0;
        }
    }

    private static readonly HarmonyLib.AccessTools.FieldRef<PawnRenderTree, List<PawnGraphicDrawRequest>> DrawRequests =
        HarmonyLib.AccessTools.FieldRefAccess<PawnRenderTree, List<PawnGraphicDrawRequest>>("drawRequests"); // not translated

    // Each tick a sea-trip pawn is in the water and not under it, whether the low-volume mask is in its render tree's draw list,
    // as VisualsBatch's MaskWatch does for the glass mask and snorkel.
    private sealed class LowVolumeDrawWatch
    {
        public int InWater, Unrendered, FaceDown, NormalSwim, Missing;
        public string FirstMiss;

        public void Watch(Pawn pawn)
        {
            if (pawn.jobs.curDriver is not JobDriver_SeaTrip driver || driver.Submerged || !pawn.Spawned || !pawn.Position.GetTerrain(pawn.Map).IsWater) return;
            var requests = pawn.Drawer.renderer.renderTree == null ? null : DrawRequests(pawn.Drawer.renderer.renderTree);
            if (requests == null || requests.Count == 0) { Unrendered++; return; }
            InWater++;
            bool faceDown = pawn.Swimming && DiveVisuals.LookOf(pawn) == DiveVisuals.Look.FaceDown;
            if (faceDown) FaceDown++;
            else if (pawn.Swimming) NormalSwim++;
            if (requests.Any(r => r.node?.apparel?.def == DiveGearDefOf.Spearfishing_LowVolumeMask)) return;
            Missing++;
            FirstMiss ??= $"at {pawn.Position}, swimming {pawn.Swimming}, look {DiveVisuals.LookOf(pawn)}"; // not translated
        }
    }

    // P(Z > z) for a standard normal Z (Numerical Recipes' erfc, accurate to about 1e-7).
    private static double UpperTail(double z)
    {
        double x = System.Math.Abs(z) / System.Math.Sqrt(2), t = 1 / (1 + 0.5 * x);
        double erfc = t * System.Math.Exp(-x * x - 1.26551223 + t * (1.00002368 + t * (0.37409196 + t * (0.09678418 + t * (-0.18628806 +
                      t * (0.27886807 + t * (-1.13520398 + t * (1.48851587 + t * (-0.82215223 + t * 0.17087277)))))))));
        return z >= 0 ? 0.5 * erfc : 1 - 0.5 * erfc;
    }

    // ---- Spearguns in a fight (gear tiers tickets 01 and 07) --------------------------------------------------------------
    // A ranged weapon that hits a wall just inside its range, not one just past it, and fires shot after shot at a wall with
    // nothing hauled or carried, one shot each cooldown plus the aimed warmup (0.8 s before the shooter's aiming factor), so 0
    // to 120 ticks over the cooldown. A drafted shooter on a forced attack, so no faction or hostile is needed. The band
    // speargun: walls at 4 and 6.3 cells, range 4.9, cooldown 3 s. The pneumatic: 5 and 7.1 cells, 5.9, 2.6 s (the far wall
    // stays inside the 10x5 area). Each leaves the map as it found it: the shooter passed to world pawns, the walls removed.
    private static IEnumerable<Wait> SpeargunRange(BatchContext ctx, string defName, string caseId, float expectRange, float expectCooldown,
        int nearCells, IntVec3 farOffset)
    {
        var map = ctx.Map;
        var def = Kit.Def(defName);
        var area = Kit.Area(ctx, 10, 5);
        var at = new IntVec3(area.minX + 1, 0, area.minZ + 2);
        var shooter = Kit.Worker(ctx, at, SpearfishingDefOf.Spearfishing, SkillDefOf.Shooting);
        shooter.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        var gun = Equip(ctx, shooter, def);
        Thing Wall(IntVec3 c) => GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), c, map);
        var near = Wall(at + new IntVec3(nearCells, 0, 0));
        var far = Wall(at + farOffset);
        shooter.drafter.Drafted = true;
        ctx.Setup($"Developer built steel walls {nearCells} cells ({near.Position}) and {at.DistanceTo(far.Position):0.0} cells ({far.Position}) from {shooter.LabelShort} at {at}, " +
                  "drafted them and ordered a forced attack on the near wall");

        var verb = gun.GetComp<CompEquippable>()?.PrimaryVerb;
        bool hitsNear = verb != null && verb.CanHitTarget(near);
        bool hitsFar = verb != null && verb.CanHitTarget(far);
        int carriedBefore = shooter.inventory?.innerContainer.TotalStackCount ?? 0;
        var ammoComps = (def.comps ?? new List<CompProperties>())
            .Select(c => c.compClass?.Name ?? c.GetType().Name).Where(n => n.Contains("Reload") || n.Contains("Refuel") || n.Contains("Ammo")).ToList();
        var shots = new List<int>();
        int lastSeen = verb?.LastShotTick ?? 0;
        if (verb != null) shooter.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.AttackStatic, near));
        var fire = Wait.Until(() => shots.Count >= SpeargunShots, 1500, () =>
        {
            if (verb != null && verb.LastShotTick != lastSeen) { lastSeen = verb.LastShotTick; shots.Add(lastSeen); }
        });
        fire.While(() => shooter.Dead || shooter.Downed ? $"{shooter.LabelShort} was downed" : null);
        yield return fire;

        var gaps = shots.Zip(shots.Skip(1), (a, b) => b - a).ToList();
        float range = verb?.verbProps.range ?? 0f;
        float cooldown = gun.GetStatValue(StatDefOf.RangedWeapon_Cooldown);
        int carriedAfter = shooter.inventory?.innerContainer.TotalStackCount ?? 0;
        int minGap = (int)(expectCooldown * 60f + 0.5f), maxGap = minGap + 120;
        string nearKey = $"hitsWallAt{nearCells}Cells";
        var check = ctx.Begin(caseId).Subject(shooter)
            .Expect("rangedWeapon", true).Expect("range", expectRange.ToString("0.0")).Expect("cooldownSeconds", expectCooldown.ToString("0.0")).Expect("ammoComps", 0)
            .Expect(nearKey, true).Expect("hitsFarWall", false).Expect("shots", $">= {SpeargunShots}")
            .Expect("ticksBetweenShots", $"{minGap} to {maxGap} each").Expect("carriedItems", "unchanged")
            .Observe("rangedWeapon", def.IsRangedWeapon).Observe("range", range.ToString("0.0")).Observe("cooldownSeconds", cooldown.ToString("0.0"))
            .Observe("warmupSeconds", verb?.verbProps.warmupTime ?? 0f).Observe("projectile", verb?.verbProps.defaultProjectile?.defName ?? "none")
            .Observe("damage", verb?.verbProps.defaultProjectile?.projectile?.GetDamageAmount(gun) ?? 0)
            .Observe("armorPenetration", (verb?.verbProps.defaultProjectile?.projectile?.GetArmorPenetration(gun) ?? 0f).ToString("0.00"))
            .Observe("ammoComps", ammoComps.Count).Observe("comps", string.Join(", ", (def.comps ?? new List<CompProperties>()).Select(c => c.compClass?.Name ?? c.GetType().Name)))
            .Observe(nearKey, hitsNear).Observe("hitsFarWall", hitsFar).Observe("farWallDistance", at.DistanceTo(far.Position).ToString("0.00"))
            .Observe("shots", shots.Count).Observe("ticksBetweenShots", gaps.Count == 0 ? "none" : string.Join(", ", gaps))
            .Observe("carriedBefore", carriedBefore).Observe("carriedAfter", carriedAfter).Observe("timedOut", fire.TimedOut)
            .Observe("nearWallHitPoints", $"{near.HitPoints} of {near.MaxHitPoints}");
        if (fire.Problem != null) check.SetupFailed(fire.Problem);
        else
            check.Check(def.IsRangedWeapon && Kit.Near(range, expectRange, 0.01f) && Kit.Near(cooldown, expectCooldown, 0.01f) && ammoComps.Count == 0 && hitsNear && !hitsFar &&
                        shots.Count >= SpeargunShots && gaps.All(g => g >= minGap && g <= maxGap) && carriedAfter == carriedBefore,
                $"the {def.label} is not a {expectRange:0.0}-cell ranged weapon with a {expectCooldown:0.0} s cooldown, or did not keep firing without ammo");

        shooter.jobs.EndCurrentJob(JobCondition.InterruptForced);
        shooter.drafter.Drafted = false;
        shooter.DeSpawn();
        Find.WorldPawns.PassToWorld(shooter);
        foreach (var t in new[] { near, far }) if (!t.Destroyed) t.Destroy(DestroyMode.Vanish);
        ctx.Setup("Developer passed the shooter to world pawns and removed both walls");
    }
}
