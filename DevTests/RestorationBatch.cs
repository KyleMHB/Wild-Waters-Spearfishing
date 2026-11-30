using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: fish recovery tickets 03, 08, 09 and 12 (spec stories 12-18 and 28-31, ADR 0015 revised, ADR 0022, ADR 0025):
// the "Expand reef nursery" tool paints only bare sea floor and "Clear reef nursery" takes any nursery cell out; a reef starter
// is refused outside the nursery and on floor that is not bare; a built starter turns its cell into its kind after 15 days and the
// cell becomes grown floor; the nursery then places artificial reef blueprints of that kind on bare painted cells beside grown
// floor and none beside natural reef; a built frame turns after 7 days and the next ring's blueprints follow; clearing a cell
// cancels the blueprint the nursery placed and keeps a hand-placed one, and a frame under construction; turning fish stock
// management off clears the nursery, hides the tools and stops the placing, and turning it on resumes it. Ticket 09: with no
// tool selected the nursery is drawn while "show reef nursery" is on and not while it is off, grown cells shade apart from
// waiting ones, the bottom-left readout's line carries the counts, and a spearfishing zone's material follows the zone opacity
// setting while its saved colour stays.
// Mechanical setup: a cleared area, its left columns land, the rest deep ocean with one reef cell and one brown kelp cell in the
// reef grid; a lake cell and a river cell on land for the order's refusals. The growth runs through CompArtificialReef.Advance,
// which the long tick calls, so 15 days need no 900,000 ticks. Blueprints are refused within a few cells of the map edge, so the
// nursery sits in rows 8 to 10 of the test area.
public class RestorationBatch : Batch
{
    private const int Width = 18, Height = 11, Land = 4;
    private const float WarmMap = 30f, ColdSea = 5f;
    private const string DesignatorCase = "spearfishing.restore-order-cells";
    private const string RefusedCase = "spearfishing.starter-refused-outside-nursery";
    private const string TurnsCase = "spearfishing.starter-turns-after-15-days";
    private const string RingCase = "spearfishing.nursery-places-frames-beside-grown-floor";
    private const string NextRingCase = "spearfishing.frame-turns-after-7-days-next-ring";
    private const string CancelCase = "spearfishing.nursery-clear-cancels-own-blueprints-only";
    private const string ManagementCase = "spearfishing.restore-management-off";
    private const string OverlayCase = "spearfishing.restore-nursery-overlay";
    private const string ZoneOpacityCase = "spearfishing.restore-zone-opacity";

    public override string Id => "spearfishing-restoration";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase(DesignatorCase, Levels.Mechanical),
        new PlannedCase(RefusedCase, Levels.Mechanical),
        new PlannedCase(TurnsCase, Levels.Mechanical),
        new PlannedCase(RingCase, Levels.Mechanical),
        new PlannedCase(NextRingCase, Levels.Mechanical),
        new PlannedCase(OverlayCase, Levels.Mechanical),
        new PlannedCase(CancelCase, Levels.Mechanical),
        new PlannedCase(ManagementCase, Levels.Mechanical),
        new PlannedCase(ZoneOpacityCase, Levels.Mechanical),
    };

    private static int Marks(Map map) => MapComponent_FishStock.Of(map).Nursery.Count;

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        bool managementBefore = SpearfishingMod.Settings.fishStockManagement;
        // A cold map, so kelp is offered and its colour is brown.
        float tileTemperatureBefore = TileTemperature.Get(map);
        TileTemperature.Set(map, ColdSea);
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
        FloorMark mapKelp = ArtificialReef.KelpMark(map);
        ctx.Setup($"Developer painted {sea.Count} cells of WaterOceanDeep in {area} from column {Land}, marked reef at {reef} and brown kelp at {kelp} " +
                  $"in the reef grid, a WaterDeep lake cell at {lake} and a WaterMovingChestDeep river cell at {river}");

        // The order: hidden before the research (god mode held off while reading), shown after it, in the Orders menu, and
        // accepting only bare sea floor.
        var designator = new Designator_ReefNurseryExpand();
        var clear = new Designator_ReefNurseryClear();
        bool godMode = DebugSettings.godMode;
        DebugSettings.godMode = false;
        bool visibleBefore = designator.Visible || clear.Visible;
        Kit.Research(ctx, "Spearfishing_Spearfishing");
        bool visibleAfter = designator.Visible && clear.Visible;
        DebugSettings.godMode = godMode;
        var orders = DefDatabase<DesignationCategoryDef>.GetNamed("Orders").AllResolvedDesignators;
        bool inOrders = orders.Count(d => d is Designator_ReefNurseryExpand) == 1 && orders.Any(d => d is Designator_ReefNurseryClear);
        var refusals = new (string what, IntVec3 cell)[] { ("land", land), ("lake", lake), ("river", river), ("reef", reef), ("kelp", kelp) };
        var accepted = refusals.Where(r => designator.CanDesignateCell(r.cell).Accepted).Select(r => r.what).ToList();
        IntVec3 probe = At(12, 3);
        bool bareAccepted = designator.CanDesignateCell(probe).Accepted;
        // Clear: refuses a cell outside the nursery, takes a painted one out, and the nursery is empty again.
        bool clearRefusesOutside = !clear.CanDesignateCell(probe).Accepted;
        designator.DesignateSingleCell(probe);
        bool painted = floor.InNursery(probe) && !designator.CanDesignateCell(probe).Accepted;
        bool clearAccepts = clear.CanDesignateCell(probe).Accepted;
        clear.DesignateSingleCell(probe);
        bool cleared = !floor.InNursery(probe) && Marks(map) == 0;
        ctx.Begin(DesignatorCase)
            .Expect("visibleBeforeResearch", false).Expect("visibleAfterResearch", true).Expect("inOrdersMenu", true)
            .Expect("acceptedNonBareOrNotSea", "none").Expect("bareSeaAccepted", true)
            .Expect("clearRefusesOutsideNursery", true).Expect("expandPainted", true).Expect("clearAcceptsNurseryCell", true).Expect("clearedNursery", true)
            .Observe("visibleBeforeResearch", visibleBefore).Observe("visibleAfterResearch", visibleAfter).Observe("inOrdersMenu", inOrders)
            .Observe("acceptedNonBareOrNotSea", accepted.Count == 0 ? "none" : string.Join(", ", accepted)).Observe("bareSeaAccepted", bareAccepted)
            .Observe("reefRefusal", designator.CanDesignateCell(reef).Reason ?? "").Observe("lakeRefusal", designator.CanDesignateCell(lake).Reason ?? "")
            .Observe("clearRefusesOutsideNursery", clearRefusesOutside).Observe("expandPainted", painted).Observe("clearAcceptsNurseryCell", clearAccepts)
            .Observe("clearedNursery", cleared)
            .Check(!visibleBefore && visibleAfter && inOrders && accepted.Count == 0 && bareAccepted && clearRefusesOutside && painted && clearAccepts && cleared,
                "the nursery tools were not limited to bare sea floor after the Spearfishing research, or clearing did not take a cell out");

        // The nursery: the main one, columns 6 to 13 of rows 8 to 10 around the starter S, and a trio at columns 15 to 17 whose ends
        // are grown floor of two kinds (reef and the map's kelp) with a bare cell between. Natural reef N sits at column 14,
        // beside the main nursery's last column and the trio.
        IntVec3 s = At(9, 9), n = At(14, 9), duoReef = At(15, 9), duoMid = At(16, 9), duoKelp = At(17, 9);
        var mainNursery = new List<IntVec3>();
        for (int x = 6; x <= 13; x++)
            for (int z = 8; z <= 10; z++)
                mainNursery.Add(At(x, z));
        foreach (var cell in mainNursery) designator.DesignateSingleCell(cell);
        foreach (var cell in new[] { duoReef, duoMid, duoKelp }) designator.DesignateSingleCell(cell);
        floor.SetMark(n, FloorMark.Reef);
        floor.Grow(duoReef, FloorMark.Reef);
        floor.Grow(duoKelp, mapKelp);
        ctx.Setup($"Painted {Marks(map)} nursery cells: columns 6 to 13 of rows 8 to 10 (the starter at {s}) and the trio {duoReef} {duoMid} {duoKelp}, " +
                  $"the ends grown reef and grown {mapKelp}; natural reef at {n}");

        // The starter: placed through the architect's build order, which asks its place worker.
        ThingDef starterDef = ArtificialReef.StarterDef;
        bool PlaceAccepted(IntVec3 cell) => GenConstruct.CanPlaceBlueprintAt(starterDef, cell, Rot4.North, map).Accepted;
        IntVec3 outsideNursery = At(12, 3), onReef = At(10, 5);
        floor.PaintNursery(onReef, true);
        floor.SetMark(onReef, FloorMark.Reef);
        bool refusedOutside = !PlaceAccepted(outsideNursery);
        string outsideReason = GenConstruct.CanPlaceBlueprintAt(starterDef, outsideNursery, Rot4.North, map).Reason ?? "";
        bool refusedOnReef = !PlaceAccepted(onReef), refusedOnLand = !PlaceAccepted(land), refusedOnNatural = !PlaceAccepted(n);
        bool acceptedInside = PlaceAccepted(s);
        floor.SetMark(onReef, FloorMark.Bare);
        floor.PaintNursery(onReef, false);
        ctx.Begin(RefusedCase)
            .Expect("refusedOutsideNursery", true).Expect("refusedOnReef", true).Expect("refusedOnLand", true).Expect("refusedOnNaturalReefOutsideNursery", true)
            .Expect("acceptedOnBareNurseryCell", true)
            .Observe("refusedOutsideNursery", refusedOutside).Observe("outsideReason", outsideReason).Observe("refusedOnReef", refusedOnReef)
            .Observe("refusedOnLand", refusedOnLand).Observe("refusedOnNaturalReefOutsideNursery", refusedOnNatural).Observe("acceptedOnBareNurseryCell", acceptedInside)
            .Check(refusedOutside && refusedOnReef && refusedOnLand && refusedOnNatural && acceptedInside,
                "a reef starter was accepted outside the nursery or on floor that is not bare sea, or refused on a bare nursery cell");

        // The built starter, planned kelp: no kind switch once built, an inspect line naming the kind and the days left, still there
        // a tick before 15 days, and then its cell is the kind, grown floor, with the starter and its plan gone.
        Thing starter = Kit.Place(ctx, starterDef, s, Rot4.North, null);
        floor.PlanKind(s, mapKelp);
        var starterComp = starter.TryGetComp<CompArtificialReef>();
        string inspect = starterComp.CompInspectStringExtra() ?? "";
        bool noSwitch = !starter.GetGizmos().OfType<Command_Action>().Any(g => g.defaultDesc == (string)"Spearfishing_FrameSwitchToDesc".Translate());
        bool fifteenDays = starterComp.TicksToReef == 15 * GenDate.TicksPerDay;
        starterComp.Advance(starterComp.TicksToReef - 1);
        bool beforeDue = starter.Spawned && floor.MarkAt(s) == FloorMark.Bare && !floor.IsGrown(s);
        starterComp.Advance(1);
        bool turned = !starter.Spawned && floor.MarkAt(s) == mapKelp && floor.IsGrown(s) && floor.InNursery(s) && !floor.HasPlan(s);
        ctx.Begin(TurnsCase)
            .Expect("growsFor", "15 days").Expect("noSwitchOnBuiltStarter", true).Expect("inspectNamesKindAndDays", true).Expect("stillThereOneTickBefore", true)
            .Expect("turnedIntoKindAndGrown", true)
            .Observe("growsFor", $"{starterComp.TicksToReef / (float)GenDate.TicksPerDay:0.#} days").Observe("noSwitchOnBuiltStarter", noSwitch)
            .Observe("inspect", inspect).Observe("inspectNamesKindAndDays", inspect.Contains(ArtificialReef.KelpMark(map) == FloorMark.KelpBrown ? "brown kelp" : "olive kelp") && inspect.Contains("15"))
            .Observe("stillThereOneTickBefore", beforeDue).Observe("turnedIntoKindAndGrown", turned).Observe("mark", floor.MarkAt(s)).Observe("grownCells", floor.GrownCellCount)
            .Check(fifteenDays && noSwitch && inspect.Contains("15") && beforeDue && turned,
                "the reef starter had a kind switch once built, or did not turn its cell into its kind and grown floor after 15 days");

        // First ring: with Spearfishing and Smithing done, the nursery places a blueprint on each bare cell beside grown floor, planned
        // as that neighbour's kind: the four cells round S in the map's kelp, the trio's middle either kind, nothing beside natural
        // reef or beside a cell that is not grown, and nothing before the research.
        bool smithingBefore = DefDatabase<ResearchProjectDef>.GetNamed("Smithing").IsFinished;
        bool godBefore = DebugSettings.godMode;
        DebugSettings.godMode = false;
        int placedBeforeResearch = smithingBefore ? 0 : floor.PlaceNurseryFrames();
        DebugSettings.godMode = godBefore;
        Kit.Research(ctx, "Smithing");
        int placed = floor.PlaceNurseryFrames();
        bool Has(IntVec3 cell) => ArtificialReef.HasReefThing(map, cell);
        IntVec3[] ringOne = { At(8, 9), At(10, 9), At(9, 8), At(9, 10) };
        bool ringOneBlueprints = ringOne.All(cell => Has(cell) && cell.GetThingList(map).OfType<Blueprint>().Any(b => b.Faction == Faction.OfPlayer));
        bool ringOnePlans = ringOne.All(cell => floor.PlannedKind(cell) == mapKelp);
        bool duoPlanned = Has(duoMid) && floor.PlannedKind(duoMid) is var duoKind && (duoKind == FloorMark.Reef || duoKind == mapKelp);
        var shouldHave = ringOne.Append(duoMid).ToHashSet();
        var strays = mainNursery.Concat(new[] { duoReef, duoKelp }).Where(cell => Has(cell) && !shouldHave.Contains(cell)).ToList();
        var steelCost = ArtificialReef.Def.costList;
        bool costs20 = steelCost.Count == 1 && steelCost[0].thingDef == ThingDefOf.Steel && steelCost[0].count == 20 && !new Designator_Build(ArtificialReef.Def).Visible;
        bool placesOnce = floor.PlaceNurseryFrames() == 0;
        ctx.Begin(RingCase)
            .Expect("placedBeforeResearch", 0).Expect("placed", 5).Expect("blueprintsRoundStarterForPlayer", true).Expect("plannedAsNeighbourKind", true)
            .Expect("trioMiddlePlannedEitherKind", true).Expect("blueprintsElsewhere", "none").Expect("frameCosts20SteelAndLeavesTheMenu", true).Expect("placedOnce", true)
            .Observe("placedBeforeResearch", placedBeforeResearch).Observe("placed", placed).Observe("blueprintsRoundStarterForPlayer", ringOneBlueprints)
            .Observe("plannedAsNeighbourKind", ringOnePlans).Observe("trioMiddlePlannedEitherKind", duoPlanned).Observe("trioMiddleKind", floor.PlannedKind(duoMid))
            .Observe("blueprintsElsewhere", strays.Count == 0 ? "none" : string.Join(", ", strays)).Observe("beside natural reef", Has(At(13, 9)))
            .Observe("frameCosts20SteelAndLeavesTheMenu", costs20).Observe("placedOnce", placesOnce)
            .Check(placedBeforeResearch == 0 && placed == 5 && ringOneBlueprints && ringOnePlans && duoPlanned && strays.Count == 0 && costs20 && placesOnce,
                "the nursery did not place a blueprint of its neighbour's kind on exactly the bare cells beside grown floor, or placed one beside natural reef, or before the research");

        // Next ring: a built frame turns after 7 days, not a tick before, into the planned kind and grown floor; the next hour's
        // placing then puts blueprints on the cells beside those.
        var frames = new List<Thing>();
        foreach (var cell in ringOne)
        {
            foreach (var blueprint in cell.GetThingList(map).OfType<Blueprint>().ToList()) blueprint.Destroy(DestroyMode.Vanish);
            frames.Add(Kit.Place(ctx, ArtificialReef.Def, cell, Rot4.North, null));
            floor.PlanKind(cell, mapKelp);
        }
        var comps = frames.Select(f => f.TryGetComp<CompArtificialReef>()).ToList();
        bool sevenDays = comps.All(c => c.TicksToReef == 7 * GenDate.TicksPerDay);
        foreach (var c in comps) c.Advance(c.TicksToReef - 1);
        bool framesWait = frames.All(f => f.Spawned) && ringOne.All(cell => floor.MarkAt(cell) == FloorMark.Bare);
        foreach (var c in comps) c.Advance(1);
        bool ringTurned = frames.All(f => !f.Spawned) && ringOne.All(cell => floor.MarkAt(cell) == mapKelp && floor.IsGrown(cell) && !floor.HasPlan(cell));
        int placedNext = floor.PlaceNurseryFrames();
        IntVec3[] ringTwo = { At(7, 9), At(11, 9), At(8, 8), At(8, 10), At(10, 8), At(10, 10) };
        bool ringTwoBlueprints = ringTwo.All(cell => cell.GetThingList(map).OfType<Blueprint>().Any() && floor.PlannedKind(cell) == mapKelp);
        var shouldHaveNow = ringTwo.Append(duoMid).ToHashSet();
        var straysNow = mainNursery.Where(cell => Has(cell) && !shouldHaveNow.Contains(cell)).ToList();
        ctx.Begin(NextRingCase)
            .Expect("frameGrowsFor", "7 days").Expect("framesWaitOneTickBefore", true).Expect("ringTurnedIntoKindAndGrown", true).Expect("nextRingPlaced", 6)
            .Expect("nextRingBlueprintsPlannedKelp", true).Expect("blueprintsElsewhere", "none")
            .Observe("frameGrowsFor", sevenDays ? "7 days" : "other").Observe("framesWaitOneTickBefore", framesWait).Observe("ringTurnedIntoKindAndGrown", ringTurned)
            .Observe("nextRingPlaced", placedNext).Observe("nextRingBlueprintsPlannedKelp", ringTwoBlueprints)
            .Observe("blueprintsElsewhere", straysNow.Count == 0 ? "none" : string.Join(", ", straysNow)).Observe("grownCells", floor.GrownCellCount)
            .Check(sevenDays && framesWait && ringTurned && placedNext == 6 && ringTwoBlueprints && straysNow.Count == 0,
                "a built frame did not turn after 7 days into grown floor of its kind, or the next ring's blueprints did not follow");

        // A frame under construction in the second ring, for the picture and the clearing below: its blueprint is replaced by the
        // frame the builder would make.
        var worker = Kit.Worker(ctx, At(2, 5), WorkTypeDefOf.Cleaning);
        Blueprint toFrame = ringTwo[0].GetThingList(map).OfType<Blueprint>().First();
        toFrame.TryReplaceWithSolidThing(worker, out Thing underConstruction, out _);

        // A spearfishing zone away from the nursery, for the zone opacity case below.
        var zoneCells = new List<IntVec3>();
        for (int x = 9; x <= 14; x++)
            for (int z = 1; z <= 4; z++)
                zoneCells.Add(At(x, z));
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(zoneCells);
        var zone = map.zoneManager.ZoneAt(At(9, 1)) as Zone_Spearfishing;

        // Ticket 09, reworked by ticket 12: with no tool selected the nursery is drawn while "show reef nursery" is on and not
        // while it is off; a grown cell shades apart from a waiting one; the bottom-left readout's line carries the counts. A
        // picture of the nursery partway grown. Every setting is put back at the end.
        var settings = SpearfishingMod.Settings;
        bool showBefore = settings.showReefNursery;
        float nurseryOpacityBefore = settings.reefNurseryOpacity, zoneOpacityBefore = settings.spearfishingZoneOpacity;
        Find.Selector.ClearSelection();
        Find.DesignatorManager.Deselect();
        IntVec3 waitingCell = At(13, 8);
        try
        {
            settings.showReefNursery = true;
            yield return Wait.Frames(3);
            bool drawnOn = floor.Nursery.Drawn;
            settings.showReefNursery = false;
            yield return Wait.Frames(3);
            bool drawnOff = floor.Nursery.Drawn;
            settings.showReefNursery = true;
            UnityEngine.Color grownShade = floor.Nursery.GetCellExtraColor(map.cellIndices.CellToIndex(s));
            UnityEngine.Color waitingShade = floor.Nursery.GetCellExtraColor(map.cellIndices.CellToIndex(waitingCell));
            var lines = ReefNurseryOverlay.ReadoutLines(map, s);
            var linesOff = ReefNurseryOverlay.ReadoutLines(map, At(12, 3));
            int grownInNursery = floor.Nursery.Cells.Count(floor.IsGrown);
            int waitingInNursery = floor.Nursery.Cells.Count(cell => HabitatRestoration.IsBareSeaFloor(map, cell));
            string expectedLine = "Spearfishing_ReefNurseryReadout".Translate(grownInNursery, waitingInNursery);
            bool linesRight = lines.Count == 1 && lines[0] == expectedLine && linesOff.Count == 0 && floor.NurseryGrownCount == grownInNursery && floor.NurseryWaitingCount == waitingInNursery;
            ctx.Begin(OverlayCase)
                .Expect("drawnWithNoToolSettingOn", true).Expect("drawnWithNoToolSettingOff", false).Expect("grownShadeDiffers", true)
                .Expect("readoutLine", expectedLine).Expect("readoutLinesOffNursery", 0).Expect("readoutPatchApplied", true)
                .Observe("readoutPatchApplied", ReefNurseryReadoutPatch.Applied)
                .Observe("drawnWithNoToolSettingOn", drawnOn).Observe("drawnWithNoToolSettingOff", drawnOff)
                .Observe("grownShade", grownShade).Observe("waitingShade", waitingShade).Observe("grownShadeDiffers", grownShade != waitingShade)
                .Observe("readoutLine", string.Join(" / ", lines)).Observe("readoutLinesOffNursery", linesOff.Count)
                .Check(drawnOn && !drawnOff && grownShade != waitingShade && linesRight && ReefNurseryReadoutPatch.Applied,
                    "the nursery was not drawn by the setting alone, or grown and waiting cells shaded alike, or the readout line was wrong");

            // The picture: overlays are not drawn closer than the game's closest zoom (ticket 06), so the view is widened to camera
            // size 11.5 or more, then put back.
            ReefNurseryOverlay.SetOpacity(ReefNurseryOverlay.DefaultOpacity);
            TestCamera.Area(map, area.ExpandedBy(4));
            yield return Wait.Frames(30);
            string shot = ReefBatch.Capture(MapScreenshot.RunDir(), "reef-nursery-grown-from-starter");
            for (int i = 0; i < 300 && !(System.IO.File.Exists(shot) && new System.IO.FileInfo(shot).Length > 0); i++) yield return Wait.Frames(1);
            float shotSize = Find.CameraDriver.RootSize;
            TestCamera.Area(map, area);
            ctx.Setup($"Screenshot of the reef nursery partway grown from a starter ({floor.GrownCellCount} grown cells, {floor.Nursery.Cells.Count(cell => Has(cell))} cells with a " +
                      $"blueprint or frame), camera size {shotSize:0.0}: {shot}"); // not translated
        }
        finally
        {
            settings.showReefNursery = showBefore;
            ReefNurseryOverlay.SetOpacity(nurseryOpacityBefore);
            Zone_Spearfishing.SetOpacity(zoneOpacityBefore);
        }

        // Clearing: the frame under construction (R) stays with its plan, the blueprint the nursery placed on B1 is cancelled,
        // the one on B2 is cancelled by hand and a hand-placed one put there before the next hourly pass stays when the cell is
        // cleared, and a hand-placed blueprint on a nursery cell with no grown neighbour stays too.
        IntVec3 b1 = ringTwo[1], b2 = ringTwo[5], hand = At(13, 8);
        bool rememberedB1 = floor.NurseryPlacedBlueprintAt(b1), rememberedB2 = floor.NurseryPlacedBlueprintAt(b2);
        Blueprint handOnHand = GenConstruct.PlaceBlueprintForBuild(ArtificialReef.Def, hand, map, Rot4.North, Faction.OfPlayer, null);
        floor.PlanKind(hand, FloorMark.Reef);
        b2.GetThingList(map).OfType<Blueprint>().First().Destroy(DestroyMode.Cancel);
        Blueprint handOnB2 = GenConstruct.PlaceBlueprintForBuild(ArtificialReef.Def, b2, map, Rot4.North, Faction.OfPlayer, null);
        bool handNotOwn = handOnB2 != null && !floor.NurseryPlacedBlueprintAt(b2);
        foreach (var cell in new[] { ringTwo[0], b1, b2, hand }) clear.DesignateSingleCell(cell);
        bool frameStays = underConstruction is { Spawned: true } && !floor.InNursery(ringTwo[0]) && floor.HasPlan(ringTwo[0]);
        bool ownCancelled = !b1.GetThingList(map).OfType<Blueprint>().Any() && !floor.NurseryPlacedBlueprintAt(b1);
        bool handStays = handOnHand is { Spawned: true } && handOnB2 is { Spawned: true } && !floor.InNursery(hand) && !floor.InNursery(b2);
        bool nothingNew = floor.PlaceNurseryFrames() == 0;
        ctx.Begin(CancelCase)
            .Expect("nurseryRememberedItsBlueprints", true).Expect("frameUnderConstructionStays", true).Expect("ownBlueprintCancelled", true)
            .Expect("handPlacedBlueprintsStay", true).Expect("handPlacedNotTreatedAsOwn", true).Expect("nothingPlacedAgain", true)
            .Observe("nurseryRememberedItsBlueprints", rememberedB1 && rememberedB2).Observe("frameUnderConstructionStays", frameStays)
            .Observe("ownBlueprintCancelled", ownCancelled).Observe("handPlacedBlueprintsStay", handStays).Observe("handPlacedNotTreatedAsOwn", handNotOwn)
            .Observe("nothingPlacedAgain", nothingNew).Observe("nurseryBlueprintsLeft", floor.NurseryBlueprintCount)
            .Check(rememberedB1 && rememberedB2 && frameStays && ownCancelled && handStays && handNotOwn && nothingNew,
                "clearing a nursery cell did not cancel the blueprint the nursery placed, or touched a frame under construction or a blueprint the player placed");
        handOnHand?.Destroy(DestroyMode.Cancel);
        handOnB2?.Destroy(DestroyMode.Cancel);

        // Management off: a starter blueprint is cancelled, the nursery is cleared, the tools hide, grown floor stays and nothing is
        // placed beside it. On again, the nursery places again.
        IntVec3 starterBlueprintCell = At(6, 10), besideGrown = ringTwo[1];
        floor.PaintNursery(starterBlueprintCell, true);
        Blueprint starterBlueprint = GenConstruct.PlaceBlueprintForBuild(starterDef, starterBlueprintCell, map, Rot4.North, Faction.OfPlayer, null);
        int marksBeforeOff = Marks(map), grownCount = floor.GrownCellCount;
        ManagementGate.Set(false);
        int marksOff = Marks(map);
        // The gate's off action runs again on every map load, so it must leave a cleared nursery as it is.
        ManagementGate.Apply(map);
        marksOff += Marks(map);
        bool visibleOff = designator.Visible || clear.Visible;
        bool starterBlueprintGone = starterBlueprint.Destroyed;
        floor.PaintNursery(besideGrown, true);
        int placedWhileOff = floor.PlaceNurseryFrames();
        int grownOff = floor.GrownCellCount;
        ManagementGate.Set(true);
        bool visibleOn = designator.Visible;
        int placedOn = floor.PlaceNurseryFrames();
        ManagementGate.Set(managementBefore);
        TileTemperature.Set(map, tileTemperatureBefore);
        ctx.Begin(ManagementCase)
            .Expect("marksBeforeOff", "> 0").Expect("marksAfterOff", 0).Expect("starterBlueprintCancelled", true).Expect("visibleOff", false).Expect("grownFloorKept", grownCount)
            .Expect("placedWhileOff", 0).Expect("visibleOn", true).Expect("placedWhenOn", 1)
            .Observe("marksBeforeOff", marksBeforeOff).Observe("marksAfterOff", marksOff).Observe("starterBlueprintCancelled", starterBlueprintGone)
            .Observe("visibleOff", visibleOff).Observe("grownFloorKept", grownOff).Observe("placedWhileOff", placedWhileOff).Observe("visibleOn", visibleOn).Observe("placedWhenOn", placedOn)
            .Check(marksBeforeOff > 0 && marksOff == 0 && starterBlueprintGone && !visibleOff && grownOff == grownCount && placedWhileOff == 0 && visibleOn && placedOn == 1,
                "turning fish stock management off did not clear the nursery, cancel the starter blueprint and stop the placing, or turning it on did not resume it");

        // The zone's material alpha at the default, then at a raised setting, against its saved colour.
        try
        {
            UnityEngine.Color savedColor = zone.color;
            Zone_Spearfishing.SetOpacity(SpearfishingZoneColors.Alpha);
            float alphaDefault = zone.Material.color.a;
            Zone_Spearfishing.SetOpacity(0.5f);
            float alphaRaised = zone.Material.color.a;
            bool colorKept = zone.color == savedColor;
            const float Step = 1f / 255f; // Color32 rounding in SolidColorMaterials
            ctx.Begin(ZoneOpacityCase)
                .Expect("alphaAtDefault", SpearfishingZoneColors.Alpha.ToString("0.000")).Expect("alphaRaised", "0.500").Expect("savedColorUnchanged", true)
                .Observe("alphaAtDefault", alphaDefault.ToString("0.000")).Observe("alphaRaised", alphaRaised.ToString("0.000"))
                .Observe("savedColor", savedColor).Observe("savedColorUnchanged", colorKept)
                .Check(System.Math.Abs(alphaDefault - SpearfishingZoneColors.Alpha) <= Step && System.Math.Abs(alphaRaised - 0.5f) <= Step && colorKept,
                    "the spearfishing zone's material did not follow the zone opacity setting, or its saved colour changed");
        }
        finally
        {
            Zone_Spearfishing.SetOpacity(zoneOpacityBefore);
        }
    }
}
