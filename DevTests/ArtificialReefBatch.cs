using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: fish recovery tickets 02 and 12 (spec stories 7-11 and 28-32, ADR 0015 revised, ADR 0016, ADR 0025): after
// the Spearfishing and Smithing research the reef starter is in the architect menu and goes only on a bare sea cell inside the
// reef nursery; a constructor delivers 150 steel but leaves the full frame, and a diver (Spearfishing work) swims out and builds it; 15 days after it is built its cell is reef and grown
// floor, the water's reef share rose and the starter is gone with no steel back. Turning fish stock management off removes the
// architect entry, cancels the starter's and the artificial reef's blueprints and frames with vanilla's refund and pauses built
// ones; turning it on resumes them. The kind switch is on a starter's blueprint and frame only, kelp only where the map grows
// it; a built starter and the artificial reef have none. A save and reload keeps a starter's kind and growth.
// Mechanical setup: a cleared area, its left columns land, the rest deep ocean with one reef cell in the reef grid, and a lake
// cell and a river cell on land for the refusals. Waves' water temperature is held warm so the constructor's swim is not cut
// short by cold. Most of the 15 days pass through CompArtificialReef.Advance, which the long tick calls; the last stretch and
// the management checks run on the real long tick.
public class ArtificialReefBatch : Batch
{
    private const int Width = 18, Height = 11, Land = 4, BuildLimit = 20000, LongTick = 2000;
    private const float WarmSea = 20f;
    private const string BuildCase = "spearfishing.artificial-reef-build-turns-to-reef";
    private const string ManagementCase = "spearfishing.artificial-reef-management-off";
    private const string ReloadCase = "spearfishing.artificial-reef-reload-keeps-growth";
    private const string KindCase = "spearfishing.artificial-reef-kind-plan-and-gizmo";
    private const string ColourCase = "spearfishing.artificial-reef-kelp-takes-map-colour";
    private const string ReloadKindCase = "spearfishing.artificial-reef-reload-keeps-kind";
    private const string SettingsCase = "spearfishing.artificial-reef-nursery-settings";
    private const string BlockedCase = "spearfishing.artificial-reef-diver-skips-blocked-frame";
    // Construction skill both buildings need (ADR 0025, amended 2026-11-23); the harness gives test workers 10.
    private const int BuildSkill = 12;
    private const string SkillCase = "spearfishing.artificial-reef-building-needs-construction-12";

    public override string Id => "spearfishing-artificial-reef";
    public override int SegmentCount => 2;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase(BuildCase, Levels.Mechanical),
        new PlannedCase(ManagementCase, Levels.Mechanical),
        new PlannedCase(ReloadCase, Levels.Mechanical),
        new PlannedCase(KindCase, Levels.Mechanical),
        new PlannedCase(ColourCase, Levels.Mechanical),
        new PlannedCase(ReloadKindCase, Levels.Mechanical),
        new PlannedCase(SettingsCase, Levels.Mechanical),
        new PlannedCase(BlockedCase, Levels.Mechanical),
        new PlannedCase(SkillCase, Levels.Mechanical),
    };

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private static ThingDef Reef => ArtificialReef.Def;

    private static ThingDef Starter => ArtificialReef.StarterDef;

    private static Thing BuiltAt(Map map, IntVec3 cell) => cell.GetThingList(map).FirstOrDefault(t => t.def == Starter || t.def == Reef);

    // The steel an unbuilt blueprint or frame still needs.
    // A diver (Spearfishing work only) whose Construction skill meets the buildings' minimum. A generated pawn can be unable to
    // do Construction at all, which no level fixes, so one that is gets replaced.
    private static Pawn BuildingDiver(BatchContext ctx, IntVec3 cell)
    {
        for (int i = 0; i < 20; i++)
        {
            var diver = Kit.Worker(ctx, cell, SpearfishingDefOf.Spearfishing, SkillDefOf.Construction);
            if (diver.WorkTypeIsDisabled(WorkTypeDefOf.Construction)) { diver.Destroy(DestroyMode.Vanish); continue; }
            diver.skills.GetSkill(SkillDefOf.Construction).Level = BuildSkill;
            ctx.Setup($"{diver.LabelShort} Construction set to {BuildSkill}");
            return diver;
        }
        throw new SetupException("no generated colonist could do Construction in 20 attempts");
    }

    private static int Needed(Thing thing) => ((IConstructible)thing).TotalMaterialCost().Sum(c => c.count);

    private static int Unbuilt(Map map) =>
        map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
            .Count(t => t.def.entityDefToBuild == Reef || t.def.entityDefToBuild == Starter);

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        if (index == 1)
        {
            Reloaded(ctx);
            yield break;
        }
        var map = ctx.Map;
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked);
            yield break;
        }
        bool managementBefore = SpearfishingMod.Settings.fishStockManagement;
        ctx.Remember("managementBefore", managementBefore.ToString());
        ManagementGate.Set(true);
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        IntVec3 At(int x, int z) => new(area.minX + x, 0, area.minZ + z);
        var floor = MapComponent_FishStock.Of(map);
        var sea = area.Cells.Where(cell => cell.x - area.minX >= Land).ToList();
        foreach (var cell in sea) map.terrainGrid.SetTerrain(cell, TerrainDefOf.WaterOceanDeep);
        IntVec3 lake = At(1, 8), river = At(2, 8), land = At(1, 2), naturalReef = At(12, 8);
        map.terrainGrid.SetTerrain(lake, TerrainDefOf.WaterDeep);
        map.terrainGrid.SetTerrain(river, TerrainDefOf.WaterMovingChestDeep);
        floor.SetMark(naturalReef, FloorMark.Reef);
        ctx.Setup($"Developer painted {sea.Count} cells of WaterOceanDeep in {area} from column {Land}, marked reef at {naturalReef}, " +
                  $"a WaterDeep lake cell at {lake} and a WaterMovingChestDeep river cell at {river}");

        // The menu entry: the starter's, hidden before the research (god mode held off while reading), shown after it; the
        // artificial reef has none. Both are checked with the research in place.
        var designator = new Designator_Build(Starter);
        bool godMode = DebugSettings.godMode;
        DebugSettings.godMode = false;
        bool visibleBefore = designator.Visible;
        Kit.Research(ctx, "Smithing", "Spearfishing_Spearfishing");
        bool visibleAfter = designator.Visible;
        bool reefHasNoMenuEntry = !new Designator_Build(Reef).Visible;
        DebugSettings.godMode = godMode;
        IntVec3 site = At(7, 5), outside = At(9, 7);
        floor.PaintNursery(site, true);
        floor.PaintNursery(naturalReef, true);
        var refusals = new (string what, IntVec3 cell)[] { ("land", land), ("lake", lake), ("river", river), ("reef", naturalReef), ("bareOutsideNursery", outside) };
        var accepted = refusals.Where(r => designator.CanDesignateCell(r.cell).Accepted).Select(r => r.what).ToList();

        // A real build: a starter blueprint three cells out in deep water inside the nursery, 160 steel ashore and one constructor.
        bool siteAccepted = designator.CanDesignateCell(site).Accepted;
        if (siteAccepted) designator.DesignateSingleCell(site);
        FloorMark plannedAtPlacing = floor.PlannedKind(site);
        bool planMade = floor.HasPlan(site);
        // 160 steel in three stacks (a stack holds 75), one per cell.
        int steelStack = 0;
        foreach (int count in new[] { 75, 75, 10 })
        {
            var steel = ThingMaker.MakeThing(ThingDefOf.Steel);
            steel.stackCount = count;
            GenSpawn.Spawn(steel, At(1, 3 + steelStack++), map);
            steel.SetForbidden(false, warnOnFail: false);
        }
        // Vanilla delivers the steel: a constructor with no Spearfishing work. Divers build (ticket 13): the constructor must leave
        // the full frame alone, and a diver with Spearfishing work and no Construction work finishes it.
        var constructor = Kit.Worker(ctx, At(2, 5), WorkTypeDefOf.Construction, SkillDefOf.Construction);
        // Vanilla's delivery jobs check the def's skill minimum too, so even the carrier needs it; the diver, not the constructor, does the building.
        constructor.skills.GetSkill(SkillDefOf.Construction).Level = BuildSkill;
        ctx.Setup($"Painted {site} into the nursery and placed a reef starter blueprint there (accepted {siteAccepted}) and 160 steel at {At(1, 3)} to {At(1, 5)}");
        int body = floor.BodyAt(site);
        float shareBefore = floor.Stock.ReefShare(body);
        int reefBefore = floor.Stock.ReefCellCount(body);
        TestTemperature.SetValue(null, WarmSea);
        Pawn builder = null;
        bool sawInWater = false, constructorTried = false, diverBuilding = false, frameWaited = false, buildTimedOut = false;
        Frame FrameAt() => site.GetThingList(map).OfType<Frame>().FirstOrDefault(f => f.def == Starter.frameDef);
        void Watch()
        {
            Kit.KeepRested(constructor)();
            Kit.KeepRested(builder)();
            constructorTried |= constructor.CurJobDef == JobDefOf.FinishFrame || constructor.CurJobDef == ReefFrameWorkDefOf.Spearfishing_BuildReefFrame;
            if (builder == null) return;
            sawInWater |= builder.Position.x - area.minX >= Land;
            diverBuilding |= builder.CurJobDef == ReefFrameWorkDefOf.Spearfishing_BuildReefFrame && builder.CurJob.targetA.Thing is Frame;
        }
        var deliver = Wait.Until(() => FrameAt() is { } f && f.IsCompleted(), BuildLimit, Watch);
        try
        {
            yield return deliver;
            // The full frame waits with only the constructor about.
            yield return Wait.Until(() => false, 600, Watch);
            var waiting = FrameAt();
            frameWaited = waiting != null && waiting.IsCompleted() && waiting.workDone == 0f && BuiltAt(map, site) == null && !constructorTried;
            constructor.workSettings.SetPriority(WorkTypeDefOf.Construction, 0);
            builder = BuildingDiver(ctx, At(2, 7)); // Construction 12, the defs' constructionSkillPrerequisite
            ctx.Setup($"{constructor.LabelShort} delivered the steel and left the full frame; spawned diver {builder.LabelShort} with only Spearfishing work");
            var build = Wait.Until(() => BuiltAt(map, site) != null, BuildLimit, Watch);
            yield return build;
            buildTimedOut = build.TimedOut;
        }
        finally
        {
            TestTemperature.SetValue(null, null);
        }
        var built = BuiltAt(map, site);
        var comp = built?.TryGetComp<CompArtificialReef>();
        int steelAfterBuild = Kit.CountOnMap(map, ThingDefOf.Steel);
        // Most of the 15 days at once, then the real long tick finishes it. The starter's cost and time are the def's.
        bool costAndTime = Starter.costList.Count == 1 && Starter.costList[0].thingDef == ThingDefOf.Steel && Starter.costList[0].count == 150 && comp != null &&
                           comp.TicksToReef == 15 * GenDate.TicksPerDay;
        var stages = new List<int>();
        if (comp != null)
        {
            stages.Add(comp.Stage);
            comp.Advance(comp.TicksToReef / 2);
            stages.Add(comp.Stage);
            comp.Advance(comp.TicksToReef - comp.TicksGrown - LongTick / 2);
            stages.Add(comp.Stage);
        }
        yield return Wait.Ticks(LongTick + 10);
        bool gone = BuiltAt(map, site) == null && !built?.Spawned == true;
        ctx.Begin(BuildCase).Subject(builder)
            .Expect("visibleBeforeResearch", false).Expect("visibleAfterResearch", true).Expect("acceptedNotBareSea", "none").Expect("siteAccepted", true)
            .Expect("frameHasNoMenuEntry", true).Expect("starterCostAndTime", true).Expect("grownFloor", true)
            .Expect("built", true).Expect("builderSwamOut", true).Expect("constructorLeftFullFrame", true).Expect("diverBuilt", true).Expect("stages", "0, 1, 2").Expect("markAfter", "Reef").Expect("frameGone", true)
            .Expect("reefShareRose", true).Expect("steelBack", 0).Expect("handPlacedPlan", "Reef").Expect("planAfterFinish", "gone")
            .Observe("handPlacedPlan", planMade ? plannedAtPlacing.ToString() : "none").Observe("planAfterFinish", floor.HasPlan(site) ? "kept" : "gone")
            .Observe("visibleBeforeResearch", visibleBefore).Observe("visibleAfterResearch", visibleAfter)
            .Observe("acceptedNotBareSea", accepted.Count == 0 ? "none" : string.Join(", ", accepted)).Observe("siteAccepted", siteAccepted)
            .Observe("frameHasNoMenuEntry", reefHasNoMenuEntry).Observe("starterCostAndTime", costAndTime).Observe("grownFloor", floor.IsGrown(site))
            .Observe("outsideRefusal", designator.CanDesignateCell(outside).Reason ?? "").Observe("reefRefusal", designator.CanDesignateCell(naturalReef).Reason ?? "").Observe("lakeRefusal", designator.CanDesignateCell(lake).Reason ?? "")
            .Observe("built", comp != null).Observe("timedOut", buildTimedOut)
            .Observe("builderSwamOut", sawInWater).Observe("constructorLeftFullFrame", frameWaited && !constructorTried).Observe("diverBuilt", diverBuilding).Observe("stages", string.Join(", ", stages)).Observe("markAfter", floor.MarkAt(site)).Observe("frameGone", gone)
            .Observe("reefShareBefore", shareBefore).Observe("reefShareAfter", floor.Stock.ReefShare(body))
            .Observe("reefCellsBefore", reefBefore).Observe("reefCellsAfter", floor.Stock.ReefCellCount(body))
            .Observe("reefShareRose", floor.Stock.ReefShare(body) > shareBefore)
            .Observe("steelBack", Kit.CountOnMap(map, ThingDefOf.Steel) - steelAfterBuild)
            .Check(!visibleBefore && visibleAfter && reefHasNoMenuEntry && costAndTime && floor.IsGrown(site) && accepted.Count == 0 && siteAccepted && comp != null && sawInWater && frameWaited && !constructorTried && diverBuilding && string.Join(", ", stages) == "0, 1, 2" &&
                   floor.MarkAt(site) == FloorMark.Reef && gone && floor.Stock.ReefShare(body) > shareBefore &&
                   floor.Stock.ReefCellCount(body) == reefBefore + 1 && Kit.CountOnMap(map, ThingDefOf.Steel) == steelAfterBuild &&
                   planMade && plannedAtPlacing == FloorMark.Reef && !floor.HasPlan(site),
                "the reef starter was not built at sea inside the nursery, or did not turn its cell to grown reef and leave after 15 days");

        // Management off: a starter blueprint, an artificial reef frame holding 20 steel and a built reef a quarter grown. The blueprint and frame go and
        // the frame's steel comes back; the menu entry goes; the built reef stays and its growth waits. On again, it grows.
        IntVec3 blueprintCell = At(9, 2), frameCell = At(11, 2), grownCell = At(13, 5);
        floor.PaintNursery(blueprintCell, true);
        designator.DesignateSingleCell(blueprintCell);
        var frame = (Frame)ThingMaker.MakeThing(Reef.frameDef);
        frame.SetFactionDirect(Faction.OfPlayer);
        GenSpawn.Spawn(frame, frameCell, map);
        var delivered = ThingMaker.MakeThing(ThingDefOf.Steel);
        delivered.stackCount = 20;
        frame.resourceContainer.TryAdd(delivered);
        var grown = Kit.Place(ctx, Reef, grownCell, Rot4.North, null);
        var grownComp = grown.TryGetComp<CompArtificialReef>();
        grownComp.Advance(grownComp.TicksToReef / 4);
        ctx.Setup($"Placed a reef blueprint at {blueprintCell}, spawned a reef frame holding 20 steel at {frameCell}, god-mode built a reef at {grownCell} grown to {grownComp.TicksGrown} ticks");
        int unbuiltBefore = Unbuilt(map);
        int steelBefore = Kit.CountOnMap(map, ThingDefOf.Steel);
        ManagementGate.Set(false);
        DebugSettings.godMode = false;
        bool visibleOff = designator.Visible;
        DebugSettings.godMode = godMode;
        int unbuiltOff = Unbuilt(map);
        int refunded = Kit.CountOnMap(map, ThingDefOf.Steel) - steelBefore;
        int grownOff = grownComp.TicksGrown;
        floor.PaintNursery(At(9, 8), true);
        bool placeRefusedOff = !designator.CanDesignateCell(At(9, 8)).Accepted || floor.Nursery.Count == 0;
        string inspectOff = grownComp.CompInspectStringExtra();
        yield return Wait.Ticks(LongTick + 10);
        int grownAfterWait = grownComp.TicksGrown;
        ManagementGate.Set(true);
        DebugSettings.godMode = false;
        bool visibleOn = designator.Visible;
        DebugSettings.godMode = godMode;
        yield return Wait.Ticks(LongTick + 10);
        int grownOn = grownComp.TicksGrown;
        ctx.Begin(ManagementCase)
            .Expect("unbuiltBeforeOff", 2).Expect("unbuiltAfterOff", 0).Expect("steelRefunded", 20).Expect("visibleOff", false).Expect("placeRefusedOff", true)
            .Expect("builtKept", true).Expect("growthWhileOff", 0).Expect("visibleOn", true).Expect("growthAfterOn", LongTick)
            .Observe("unbuiltBeforeOff", unbuiltBefore).Observe("unbuiltAfterOff", unbuiltOff).Observe("steelRefunded", refunded).Observe("visibleOff", visibleOff)
            .Observe("placeRefusedOff", placeRefusedOff).Observe("builtKept", grown.Spawned).Observe("growthWhileOff", grownAfterWait - grownOff)
            .Observe("inspectOff", inspectOff).Observe("visibleOn", visibleOn).Observe("growthAfterOn", grownOn - grownAfterWait)
            .Check(unbuiltBefore == 2 && unbuiltOff == 0 && refunded == 20 && !visibleOff && placeRefusedOff && grown.Spawned && grownAfterWait == grownOff &&
                   visibleOn && grownOn - grownAfterWait == LongTick,
                "turning fish stock management off did not cancel the reef's blueprint and frame with a refund, hide it and pause built reefs, or turning it on did not resume them");

        // The kind (tickets 10 and 12, ADR 0025): a starter blueprint plans reef; a gizmo on its blueprint and frame, and nowhere
        // else, switches reef and kelp for the whole selection, kelp only where the map grows it, under the colour's name; the
        // inspect line names the kind; a cancelled blueprint's plan is dropped. A built starter and the artificial reef have none.
        float tileBefore = TileTemperature.Get(map);
        var kindCells = new[] { At(6, 9), At(8, 9), At(10, 9) };
        foreach (var cell in kindCells) floor.PaintNursery(cell, true);
        foreach (var cell in kindCells) designator.DesignateSingleCell(cell);
        var blueprints = kindCells.Select(cell => cell.GetThingList(map).OfType<Blueprint_Build>().FirstOrDefault(t => t.def.entityDefToBuild == Starter)).ToList();
        bool allBlueprints = blueprints.All(b => b != null);
        bool plannedReef = kindCells.All(cell => floor.HasPlan(cell) && floor.PlannedKind(cell) == FloorMark.Reef);
        IEnumerable<Gizmo> Gizmos(Thing thing) => thing.GetGizmos();
        Command_Action SwitchGizmo(Thing thing, FloorMark target) =>
            Gizmos(thing).OfType<Command_Action>().FirstOrDefault(g => g.defaultLabel == (string)"Spearfishing_FrameSwitchTo".Translate(FrameKind.Label(target)));
        bool HasSwitch(Thing thing) => Gizmos(thing).OfType<Command_Action>().Any(g => g.defaultDesc == (string)"Spearfishing_FrameSwitchToDesc".Translate());
        TileTemperature.Set(map, 25f);
        bool kelpOfferedWarm = blueprints[0].GetGizmos().OfType<Command_Action>().Any(g => g.defaultLabel.Contains("kelp"));
        TileTemperature.Set(map, 5f);
        var brownGizmo = SwitchGizmo(blueprints[0], FloorMark.KelpBrown);
        TileTemperature.Set(map, 17f);
        var oliveGizmo = SwitchGizmo(blueprints[0], FloorMark.KelpOlive);
        TileTemperature.Set(map, 5f);
        // The starter's frame carries the same button; the built starter, the artificial reef and its blueprint and frame do not.
        IntVec3 kindFrameCell = At(14, 9);
        var kindFrame = (Frame)ThingMaker.MakeThing(Starter.frameDef);
        kindFrame.SetFactionDirect(Faction.OfPlayer);
        GenSpawn.Spawn(kindFrame, kindFrameCell, map);
        bool onFrame = SwitchGizmo(kindFrame, FloorMark.KelpBrown) != null;
        IntVec3 builtStarterCell = At(14, 7), plainReefCell = At(16, 7), plainBlueprintCell = At(16, 9);
        floor.PaintNursery(builtStarterCell, true);
        var builtStarter = Kit.Place(ctx, Starter, builtStarterCell, Rot4.North, null);
        var plainReef = Kit.Place(ctx, Reef, plainReefCell, Rot4.North, null);
        var plainBlueprint = GenConstruct.PlaceBlueprintForBuild(Reef, plainBlueprintCell, map, Rot4.North, Faction.OfPlayer, null);
        bool noSwitchWhenBuilt = !HasSwitch(builtStarter) && !HasSwitch(plainReef) && !HasSwitch(plainBlueprint);
        // The whole selection switches together, and grouped gizmos agree.
        Find.Selector.ClearSelection();
        foreach (var blueprint in blueprints) Find.Selector.Select(blueprint, playSound: false, forceDesignatorDeselect: false);
        var firstGizmo = SwitchGizmo(blueprints[0], FloorMark.KelpBrown);
        var secondGizmo = SwitchGizmo(blueprints[1], FloorMark.KelpBrown);
        bool groups = firstGizmo != null && secondGizmo != null && firstGizmo.GroupsWith(secondGizmo);
        firstGizmo?.action();
        bool allKelp = kindCells.All(cell => floor.PlannedKind(cell) == FloorMark.KelpBrown);
        string inspectKelp = blueprints[2].GetInspectString();
        var backGizmo = SwitchGizmo(blueprints[0], FloorMark.Reef);
        backGizmo?.action();
        bool allReefAgain = kindCells.All(cell => floor.PlannedKind(cell) == FloorMark.Reef);
        string inspectReef = blueprints[2].GetInspectString();
        Find.Selector.ClearSelection();
        // A cancelled blueprint's plan goes when the plans are next swept (the hourly tick); the others stay.
        blueprints[2].Destroy(DestroyMode.Cancel);
        bool keptUntilSwept = floor.HasPlan(kindCells[2]);
        floor.PruneStalePlans();
        bool droppedWhenCancelled = !floor.HasPlan(kindCells[2]) && floor.HasPlan(kindCells[0]) && floor.HasPlan(kindCells[1]);
        TileTemperature.Set(map, tileBefore);
        kindFrame.Destroy(DestroyMode.Cancel);
        plainBlueprint?.Destroy(DestroyMode.Cancel);
        ctx.Begin(KindCase)
            .Expect("blueprintsPlaced", true).Expect("startersPlanReef", "all reef").Expect("kelpGizmoOnWarmMap", false)
            .Expect("brownKelpLabelOnColdMap", "contains brown kelp").Expect("oliveKelpLabelOnMildMap", "contains olive kelp").Expect("gizmoOnFrame", true)
            .Expect("noSwitchOnBuiltStarterOrReef", true)
            .Expect("selectionGroups", true).Expect("selectionSwitchedToKelp", true).Expect("selectionSwitchedBack", true)
            .Expect("inspectNamesKelp", "growing into brown kelp").Expect("inspectNamesReef", "growing into reef")
            .Expect("planDroppedWhenCancelled", true)
            .Observe("blueprintsPlaced", allBlueprints).Observe("startersPlanReef", plannedReef ? "all reef" : "not all reef").Observe("kelpGizmoOnWarmMap", kelpOfferedWarm)
            .Observe("brownKelpLabelOnColdMap", brownGizmo?.defaultLabel ?? "none").Observe("oliveKelpLabelOnMildMap", oliveGizmo?.defaultLabel ?? "none")
            .Observe("gizmoOnFrame", onFrame).Observe("noSwitchOnBuiltStarterOrReef", noSwitchWhenBuilt).Observe("selectionGroups", groups)
            .Observe("selectionSwitchedToKelp", allKelp).Observe("selectionSwitchedBack", allReefAgain)
            .Observe("inspectNamesKelp", inspectKelp).Observe("inspectNamesReef", inspectReef)
            .Observe("planKeptUntilSwept", keptUntilSwept).Observe("planDroppedWhenCancelled", droppedWhenCancelled)
            .Check(allBlueprints && plannedReef && !kelpOfferedWarm && brownGizmo != null && brownGizmo.defaultLabel.Contains("brown kelp") && oliveGizmo != null &&
                   oliveGizmo.defaultLabel.Contains("olive kelp") && onFrame && noSwitchWhenBuilt && groups && allKelp && allReefAgain && inspectKelp.ToLowerInvariant().Contains("growing into brown kelp") &&
                   inspectReef.ToLowerInvariant().Contains("growing into reef") && keptUntilSwept && droppedWhenCancelled,
                "the kind gizmo was missing on a starter blueprint or frame, was offered for kelp on a warm map, did not switch the whole selection, was on a built starter or an artificial reef, or a cancelled blueprint's plan was kept");
        builtStarter.Destroy(DestroyMode.Vanish);
        plainReef.Destroy(DestroyMode.Vanish);
        floor.DropPlan(builtStarterCell);
        floor.DropPlan(plainReefCell);

        // A kelp starter or frame takes the map's colour when it finishes: brown on a cold map, olive on a mild one; a reef frame
        // reef; a cell that became reef meanwhile keeps its mark. Each plan goes with its building.
        IntVec3 brownCell = At(15, 2), oliveCell = At(15, 4), reefCell = At(15, 6), keptCell = At(15, 8);
        void Finish(Thing frame) => frame.TryGetComp<CompArtificialReef>().Advance(frame.TryGetComp<CompArtificialReef>().TicksToReef);
        foreach (var cell in new[] { brownCell, oliveCell }) floor.PaintNursery(cell, true);
        TileTemperature.Set(map, 5f);
        var brownFrame = Kit.Place(ctx, Starter, brownCell, Rot4.North, null);
        floor.PlanKind(brownCell, ArtificialReef.KelpMark(map));
        Finish(brownFrame);
        TileTemperature.Set(map, 17f);
        var oliveFrame = Kit.Place(ctx, Starter, oliveCell, Rot4.North, null);
        floor.PlanKind(oliveCell, ArtificialReef.KelpMark(map));
        Finish(oliveFrame);
        TileTemperature.Set(map, 5f);
        var reefFrame = Kit.Place(ctx, Reef, reefCell, Rot4.North, null);
        floor.PlanKind(reefCell, FloorMark.Reef);
        Finish(reefFrame);
        var keptFrame = Kit.Place(ctx, Reef, keptCell, Rot4.North, null);
        floor.PlanKind(keptCell, ArtificialReef.KelpMark(map));
        floor.SetMark(keptCell, FloorMark.Reef);
        Finish(keptFrame);
        TileTemperature.Set(map, tileBefore);
        var finished = new[] { brownCell, oliveCell, reefCell, keptCell };
        bool framesGone = finished.All(cell => !ArtificialReef.HasReefThing(map, cell));
        bool plansGone = finished.All(cell => !floor.HasPlan(cell));
        ctx.Begin(ColourCase)
            .Expect("coldMapKelp", "KelpBrown").Expect("mildMapKelp", "KelpOlive").Expect("reefFrame", "Reef").Expect("cellThatBecameReef", "Reef")
            .Expect("framesGone", true).Expect("plansGone", true)
            .Observe("coldMapKelp", floor.MarkAt(brownCell)).Observe("mildMapKelp", floor.MarkAt(oliveCell))
            .Observe("reefFrame", floor.MarkAt(reefCell)).Observe("cellThatBecameReef", floor.MarkAt(keptCell)).Observe("framesGone", framesGone)
            .Observe("plansGone", plansGone)
            .Check(floor.MarkAt(brownCell) == FloorMark.KelpBrown && floor.MarkAt(oliveCell) == FloorMark.KelpOlive && floor.MarkAt(reefCell) == FloorMark.Reef &&
                   floor.MarkAt(keptCell) == FloorMark.Reef && framesGone && plansGone,
                "a finished frame did not take its planned kind in the map's kelp colour, or a cell that was already reef lost its mark, or a plan was kept");

        // The nursery settings (ticket 14): the frame's and starter's steel and days are mod settings. Changing the frame's steel
        // changes the def's cost, a new blueprint's needed steel and what a frame under construction still wants (vanilla reads
        // costList live); changing the frame's days changes when a built frame turns, and a frame already past a shortened target
        // turns on its next growth step. Settings go back in a finally.
        var settings = SpearfishingMod.Settings;
        int frameSteelBefore = settings.frameSteel, frameDaysBefore = settings.frameDays, starterSteelBefore = settings.starterSteel, starterDaysBefore = settings.starterDays;
        int steelDefault = 0, steelChanged = 0, blueprintNeeds = 0, blueprintNeedsDefault = 0, frameWants = 0, starterSteelChanged = 0, starterSteelRestored = 0;
        int ticksDefault = 0, ticksChanged = 0, starterTicksChanged = 0;
        bool notTurnedEarly = false, turnedOnTime = false, shortenedTurnsAtOnce = false;
        IntVec3 settingsBlueprintCell = At(12, 4), settingsFrameCell = At(10, 6), settingsBuiltCell = At(12, 6), settingsLongCell = At(10, 4), settingsStarterCell = At(14, 5);
        Thing settingsBlueprint = null, settingsFrame = null;
        try
        {
            steelDefault = Reef.costList[0].count;
            settingsBlueprint = GenConstruct.PlaceBlueprintForBuild(Reef, settingsBlueprintCell, map, Rot4.North, Faction.OfPlayer, null);
            blueprintNeedsDefault = Needed(settingsBlueprint);
            settingsFrame = ThingMaker.MakeThing(Reef.frameDef);
            settingsFrame.SetFactionDirect(Faction.OfPlayer);
            GenSpawn.Spawn(settingsFrame, settingsFrameCell, map);
            settings.frameSteel = 35;
            NurserySettings.Apply();
            steelChanged = Reef.costList[0].count;
            blueprintNeeds = Needed(settingsBlueprint);
            frameWants = Needed(settingsFrame);
            settings.starterSteel = 200;
            NurserySettings.Apply();
            starterSteelChanged = Starter.costList[0].count;
            settings.starterSteel = starterSteelBefore;
            NurserySettings.Apply();
            starterSteelRestored = Starter.costList[0].count;
            // Days: a built frame measures against the setting live, so 3 days turns it after 3 days, not 7.
            var settingsBuilt = Kit.Place(ctx, Reef, settingsBuiltCell, Rot4.North, null);
            floor.PlanKind(settingsBuiltCell, FloorMark.Reef);
            var builtComp = settingsBuilt.TryGetComp<CompArtificialReef>();
            ticksDefault = builtComp.TicksToReef;
            floor.PaintNursery(settingsStarterCell, true);
            var starterBuilt = Kit.Place(ctx, Starter, settingsStarterCell, Rot4.North, null);
            floor.PlanKind(settingsStarterCell, FloorMark.Reef);
            settings.frameDays = 3;
            settings.starterDays = 20;
            ticksChanged = builtComp.TicksToReef;
            starterTicksChanged = starterBuilt.TryGetComp<CompArtificialReef>().TicksToReef;
            starterBuilt.Destroy(DestroyMode.Vanish);
            floor.DropPlan(settingsStarterCell);
            builtComp.Advance(builtComp.TicksToReef - LongTick);
            notTurnedEarly = settingsBuilt.Spawned;
            builtComp.Advance(LongTick);
            turnedOnTime = !settingsBuilt.Spawned && floor.MarkAt(settingsBuiltCell) == FloorMark.Reef;
            // A frame grown 5 of 7 days, then the setting drops to 2: it is past its target and turns on its next step.
            settings.frameDays = NurserySettings.DefaultFrameDays;
            var longGrown = Kit.Place(ctx, Reef, settingsLongCell, Rot4.North, null);
            floor.PlanKind(settingsLongCell, FloorMark.Reef);
            var longComp = longGrown.TryGetComp<CompArtificialReef>();
            longComp.Advance(5 * GenDate.TicksPerDay);
            bool stillThere = longGrown.Spawned;
            settings.frameDays = 2;
            longComp.Advance(LongTick);
            shortenedTurnsAtOnce = stillThere && !longGrown.Spawned && floor.MarkAt(settingsLongCell) == FloorMark.Reef;
        }
        finally
        {
            settings.frameSteel = frameSteelBefore;
            settings.frameDays = frameDaysBefore;
            settings.starterSteel = starterSteelBefore;
            settings.starterDays = starterDaysBefore;
            NurserySettings.Apply();
            settingsBlueprint?.Destroy(DestroyMode.Cancel);
            settingsFrame?.Destroy(DestroyMode.Cancel);
        }
        int steelRestored = Reef.costList[0].count;
        ctx.Begin(SettingsCase)
            .Expect("defaultFrameSteel", 20).Expect("frameSteelChanged", 35).Expect("blueprintNeedsDefault", 20).Expect("blueprintNeedsChanged", 35)
            .Expect("frameUnderConstructionWants", 35).Expect("starterSteelChanged", 200).Expect("starterSteelRestored", 150)
            .Expect("defaultFrameTicks", 7 * GenDate.TicksPerDay).Expect("frameTicksChanged", 3 * GenDate.TicksPerDay)
            .Expect("starterTicksChanged", 20 * GenDate.TicksPerDay).Expect("notTurnedEarly", true).Expect("turnedOnTime", true)
            .Expect("shortenedTurnsAtOnce", true).Expect("steelRestored", 20)
            .Observe("defaultFrameSteel", steelDefault).Observe("frameSteelChanged", steelChanged).Observe("blueprintNeedsDefault", blueprintNeedsDefault)
            .Observe("blueprintNeedsChanged", blueprintNeeds).Observe("frameUnderConstructionWants", frameWants).Observe("starterSteelChanged", starterSteelChanged)
            .Observe("starterSteelRestored", starterSteelRestored).Observe("defaultFrameTicks", ticksDefault).Observe("frameTicksChanged", ticksChanged)
            .Observe("starterTicksChanged", starterTicksChanged).Observe("notTurnedEarly", notTurnedEarly).Observe("turnedOnTime", turnedOnTime)
            .Observe("shortenedTurnsAtOnce", shortenedTurnsAtOnce).Observe("steelRestored", steelRestored)
            .Check(steelDefault == 20 && steelChanged == 35 && blueprintNeedsDefault == 20 && blueprintNeeds == 35 && frameWants == 35 && starterSteelChanged == 200 &&
                   starterSteelRestored == 150 && ticksDefault == 7 * GenDate.TicksPerDay && ticksChanged == 3 * GenDate.TicksPerDay &&
                   starterTicksChanged == 20 * GenDate.TicksPerDay && notTurnedEarly && turnedOnTime && shortenedTurnsAtOnce && steelRestored == 20,
                "a nursery setting did not change the def's steel, a blueprint's or frame's needed steel, or when a built frame or starter turns");

        // A full frame with a blocking tree on it: the diver's work giver skips it, and takes it once the tree is gone.
        IntVec3 blockedCell = At(13, 2);
        var blockedDiver = BuildingDiver(ctx, At(3, 3));
        var blockedFrame = (Frame)ThingMaker.MakeThing(Reef.frameDef);
        blockedFrame.SetFactionDirect(Faction.OfPlayer);
        GenSpawn.Spawn(blockedFrame, blockedCell, map);
        var blockedSteel = ThingMaker.MakeThing(ThingDefOf.Steel);
        blockedSteel.stackCount = Needed(blockedFrame);
        blockedFrame.resourceContainer.TryAdd(blockedSteel, blockedSteel.stackCount);
        // A tree blocks construction like a wall does but, unlike a building, doesn't wipe the frame when it is spawned.
        var blockedTree = ThingMaker.MakeThing(ThingDef.Named("Plant_TreeOak"));
        GenSpawn.Spawn(blockedTree, blockedCell, map);
        var giver = new WorkGiver_BuildReefFrame();
        Kit.KeepRested(blockedDiver)();
        bool blockedFull = blockedFrame.IsCompleted(), treeBlocks = GenConstruct.FirstBlockingThing(blockedFrame, blockedDiver) != null;
        bool skippedWhileBlocked = false, tookWhenClear = false;
        TestTemperature.SetValue(null, WarmSea);
        try
        {
            skippedWhileBlocked = giver.JobOnThing(blockedDiver, blockedFrame) == null;
            blockedTree.Destroy(DestroyMode.Vanish);
            tookWhenClear = giver.JobOnThing(blockedDiver, blockedFrame)?.def == ReefFrameWorkDefOf.Spearfishing_BuildReefFrame;
        }
        finally
        {
            TestTemperature.SetValue(null, null);
            blockedFrame.Destroy(DestroyMode.Vanish);
        }
        ctx.Begin(BlockedCase).Subject(blockedDiver)
            .Expect("frameFull", true).Expect("treeBlocks", true).Expect("skippedWhileBlocked", true).Expect("tookWhenClear", true)
            .Observe("frameFull", blockedFull).Observe("treeBlocks", treeBlocks).Observe("skippedWhileBlocked", skippedWhileBlocked).Observe("tookWhenClear", tookWhenClear)
            .Check(blockedFull && treeBlocks && skippedWhileBlocked && tookWhenClear,
                "a diver was sent to a reef frame with a blocking thing on it, or was not sent to the same frame once it was clear");

        // The skill minimum: one level short is refused, the minimum is sent, for a starter's frame and an artificial reef's.
        // Construction work enabled so the generated pawn is capable of it; the giver is called directly, so work settings do not matter.
        var skillDiver = Kit.Worker(ctx, At(3, 4), WorkTypeDefOf.Construction, SkillDefOf.Construction);
        var skillGiver = new WorkGiver_BuildReefFrame();
        Kit.KeepRested(skillDiver)();
        var skillDefs = new[] { Starter, Reef };
        var refusedAt = new List<string>();
        var sentAt = new List<string>();
        var prerequisites = new List<int>();
        TestTemperature.SetValue(null, WarmSea);
        try
        {
            foreach (var buildingDef in skillDefs)
            {
                prerequisites.Add(buildingDef.constructionSkillPrerequisite);
                var skillFrame = (Frame)ThingMaker.MakeThing(buildingDef.frameDef);
                skillFrame.SetFactionDirect(Faction.OfPlayer);
                GenSpawn.Spawn(skillFrame, blockedCell, map);
                var skillSteel = ThingMaker.MakeThing(ThingDefOf.Steel);
                skillSteel.stackCount = Needed(skillFrame);
                skillFrame.resourceContainer.TryAdd(skillSteel, skillSteel.stackCount);
                skillDiver.skills.GetSkill(SkillDefOf.Construction).Level = BuildSkill - 1;
                if (skillGiver.JobOnThing(skillDiver, skillFrame) == null) refusedAt.Add(buildingDef.defName);
                skillDiver.skills.GetSkill(SkillDefOf.Construction).Level = BuildSkill;
                if (skillGiver.JobOnThing(skillDiver, skillFrame)?.def == ReefFrameWorkDefOf.Spearfishing_BuildReefFrame) sentAt.Add(buildingDef.defName);
                skillFrame.Destroy(DestroyMode.Vanish);
            }
        }
        finally
        {
            TestTemperature.SetValue(null, null);
        }
        string both = string.Join(", ", skillDefs.Select(d => d.defName));
        ctx.Begin(SkillCase).Subject(skillDiver)
            .Expect("prerequisites", "12, 12").Expect("refusedAt11", both).Expect("sentAt12", both)
            .Observe("prerequisites", string.Join(", ", prerequisites)).Observe("refusedAt11", string.Join(", ", refusedAt)).Observe("sentAt12", string.Join(", ", sentAt))
            .Check(prerequisites.All(l => l == BuildSkill) && refusedAt.Count == skillDefs.Length && sentAt.Count == skillDefs.Length,
                "a diver with Construction 11 was given a reef frame's build job, or one with 12 was not");

        // A kelp starter a quarter grown for the reload: its kind and growth must survive.
        IntVec3 reloadCell = At(16, 5);
        TileTemperature.Set(map, 5f);
        floor.PaintNursery(reloadCell, true);
        var reloadFrame = Kit.Place(ctx, Starter, reloadCell, Rot4.North, null);
        var reloadComp = reloadFrame.TryGetComp<CompArtificialReef>();
        floor.PlanKind(reloadCell, ArtificialReef.KelpMark(map));
        reloadComp.Advance(reloadComp.TicksToReef / 4);
        TileTemperature.Set(map, tileBefore);
        ctx.Remember("reloadCell", map.cellIndices.CellToIndex(reloadCell).ToString(CultureInfo.InvariantCulture));
        ctx.Remember("reloadTicks", reloadComp.TicksGrown.ToString(CultureInfo.InvariantCulture));
        ctx.Remember("reloadKind", floor.PlannedKind(reloadCell).ToString());
        ctx.Setup($"Placed a kelp reef starter at {reloadCell}, grew it to {reloadComp.TicksGrown} ticks; planned {floor.PlannedKind(reloadCell)}");

        // Save and reload: the quarter-grown reef keeps its growth.
        ctx.Remember("grownCell", map.cellIndices.CellToIndex(grownCell).ToString(CultureInfo.InvariantCulture));
        ctx.Remember("grownTicks", grownComp.TicksGrown.ToString(CultureInfo.InvariantCulture));
        ctx.Remember("grownStage", grownComp.Stage.ToString(CultureInfo.InvariantCulture));
        yield return Wait.Reload();
    }

    private static void Reloaded(BatchContext ctx)
    {
        var map = ctx.Map;
        var cell = map.cellIndices.IndexToCell(int.Parse(ctx.Recall("grownCell") ?? "0", CultureInfo.InvariantCulture));
        var comp = BuiltAt(map, cell)?.TryGetComp<CompArtificialReef>();
        string saved = ctx.Recall("grownTicks") ?? "-1";
        string stage = ctx.Recall("grownStage") ?? "-1";
        ctx.Begin(ReloadCase)
            .Expect("reefAfterLoad", true).Expect("ticksGrown", saved).Expect("stage", stage)
            .Observe("reefAfterLoad", comp != null).Observe("ticksGrown", comp?.TicksGrown.ToString(CultureInfo.InvariantCulture) ?? "none")
            .Observe("stage", comp?.Stage.ToString(CultureInfo.InvariantCulture) ?? "none")
            .Check(comp != null && comp.TicksGrown.ToString(CultureInfo.InvariantCulture) == saved && comp.Stage.ToString(CultureInfo.InvariantCulture) == stage,
                "the artificial reef's growth was not kept through a save and reload");
        var reloadCell = map.cellIndices.IndexToCell(int.Parse(ctx.Recall("reloadCell") ?? "0", CultureInfo.InvariantCulture));
        var reloadComp = BuiltAt(map, reloadCell)?.TryGetComp<CompArtificialReef>();
        var floor = MapComponent_FishStock.Of(map);
        string kindSaved = ctx.Recall("reloadKind") ?? "none";
        int ticksSaved = int.Parse(ctx.Recall("reloadTicks") ?? "-1", CultureInfo.InvariantCulture);
        ctx.Begin(ReloadKindCase)
            .Expect("starterAfterLoad", true).Expect("plannedKind", kindSaved).Expect("ticksGrownAtLeast", ticksSaved)
            .Observe("starterAfterLoad", reloadComp != null).Observe("plannedKind", floor.PlannedKind(reloadCell).ToString())
            .Observe("ticksGrownAtLeast", reloadComp?.TicksGrown ?? -1).Observe("plansAfterLoad", floor.PlannedFrameCount)
            .Check(reloadComp != null && floor.HasPlan(reloadCell) && floor.PlannedKind(reloadCell).ToString() == kindSaved && reloadComp.TicksGrown >= ticksSaved,
                "the reef starter's planned kind or growth was not kept through a save and reload");
        ManagementGate.Set(bool.Parse(ctx.Recall("managementBefore") ?? "True"));
    }
}
