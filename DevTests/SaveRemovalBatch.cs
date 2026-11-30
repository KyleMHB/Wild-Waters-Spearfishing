using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: tickets 14 and 19 and spec "Saves" (story 50): removing the mod leaves a save loadable. The harness cannot
// load a save without Spearfishing, because its runner ships inside the mod, so this batch makes the save a player would remove
// the mod from and lists everything in it that names the mod; tools/removal-check/removal_check.py then loads it without the
// mod. The zone manager's saved list must hold no spearfishing zone (ADR 0009), and after the reload with the mod both the
// spearfishing zone and the stockpile are back whole and the diver's trip still finds its zone.
//
// Fish balance ticket 01 (ADR 0013): the fished-down stock of the sea's body of water comes back at the same fraction. A
// second reload then saves the map the way a save from before ADR 0013 did, with a per-cell "fishDepletion" grid and no
// body stock; that grid is ignored on load and every body of water starts full. That save also holds restoration designations
// and no reef nursery, as saves before fish recovery ticket 08 did; on load each becomes a nursery cell and no designation is
// left (ADR 0022).
//
// Setup: a strip of land beside deep sea, half bare ocean and half deep reef, all zoned except the cells in vanilla's no-zone
// band along the map edge, which zoning refuses (Kit.Area can reach it). Spearfishing research is done. A
// fully geared diver (steel-tipped pole spear, fins, buoy, glass mask, wetsuit) is mid-trip with fish on the stringer and the
// zone depleted; a second colonist carries raw fish; raw fish and one of every gear item lie on land; the second colonist has
// swimming tolerance. The runner saves and reloads the game with the mod, and archives the save in the run folder.
public class SaveRemovalBatch : Batch
{
    private const int Width = 20, Height = 12, Land = 5, TripLimit = 8000;
    private const float WarmSea = 20f;
    private const string PackageId = "kylemhb.wildwaters.spearfishing";
    private const string CaseId = "spearfishing.removal-save-contents";
    private const string ZonesCase = "spearfishing.zones-survive-reload";
    private const string OldSaveCase = "spearfishing.old-depletion-grid-loads-full";
    private const string OldMarksCase = "spearfishing.old-restoration-marks-become-nursery";

    public override string Id => "spearfishing-save-removal";
    public override int SegmentCount => 3;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase(CaseId, Levels.Mechanical),
        new PlannedCase(ZonesCase, Levels.Mechanical),
        new PlannedCase(OldSaveCase, Levels.Mechanical),
        new PlannedCase(OldMarksCase, Levels.Mechanical),
    };

    // While set, saving writes the map's fish stock as a save from before ADR 0013 did: a fully fished per-cell depletion grid.
    private static bool writeOldGrid;
    private static Harmony oldGridHarmony;

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private static ThingDef[] Gear => new[]
    {
        SpearfishingDefOf.Spearfishing_PoleSpear, DiveGearDefOf.Spearfishing_SteelPoleSpear, Kit.Def("Spearfishing_WoodenFins"),
        Kit.Def("Spearfishing_WoodenBuoy"), DiveGearDefOf.Spearfishing_GlassMask, DiveGearDefOf.Spearfishing_BasicWetsuit,
    };

    private static Thing Make(ThingDef def) => ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        if (index == 2)
        {
            OldGridLoaded(ctx);
            OldMarksLoaded(ctx);
            yield break;
        }
        if (index == 1)
        {
            // Segment 0 records the case itself when its setup fails, and then remembers no diver.
            if (ctx.Recall("diver") == null)
            {
                ctx.Begin(OldSaveCase).SetupFailed("the first segment's setup failed");
                ctx.Begin(OldMarksCase).SetupFailed("the first segment's setup failed");
                yield break;
            }
            Reloaded(ctx);
            PlaceOldRestorationMarks(ctx);
            foreach (var w in SaveAsOld(ctx)) yield return w;
            yield break;
        }
        var map = ctx.Map;
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked);
            yield break;
        }
        Kit.Research(ctx, "Smithing", "Spearfishing_Spearfishing");
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        var land = area.Cells.Where(c => c.x - area.minX < Land).ToList();
        var sea = area.Cells.Where(c => c.x - area.minX >= Land && !c.InNoZoneEdgeArea(map)).ToList();
        int reefFrom = area.minX + Land + (Width - Land) / 2;
        var reefGrid = MapComponent_FishStock.Of(map);
        foreach (var c in sea)
        {
            map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
            reefGrid.SetReef(c, c.x >= reefFrom);
        }
        // Fish recovery tickets 03 and 08: one restored cell beside the reef, in the reef nursery, and a nursery cell two cells
        // further out with no reef or kelp beside it, so it waits and the diver keeps to the trip. No designation: the removal
        // check loads this save to show the nursery adds no error.
        IntVec3 restored = new(reefFrom - 1, 0, area.minZ + 5), marked = new(reefFrom - 3, 0, area.minZ + 5);
        reefGrid.Grow(restored, FloorMark.Reef);
        reefGrid.Nursery.Set(restored, true);
        reefGrid.Nursery.Set(marked, true);
        ctx.Setup($"Developer grew {restored} as reef (grown floor) and painted it and {marked} into the reef nursery");
        ctx.Remember("restoredCell", map.cellIndices.CellToIndex(restored).ToString(CultureInfo.InvariantCulture));
        ctx.Remember("markedCell", map.cellIndices.CellToIndex(marked).ToString(CultureInfo.InvariantCulture));
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(sea);
        var zone = map.zoneManager.ZoneAt(sea[0]) as Zone_Spearfishing;
        // Fish recovery ticket 02, after zoning: an artificial reef a quarter grown and a blueprint for another, on bare floor out of the reef.
        IntVec3 builtReef = new(reefFrom - 5, 0, area.minZ + 3), reefBlueprint = new(reefFrom - 5, 0, area.minZ + 7);
        reefGrid.Nursery.Set(builtReef, true);
        reefGrid.Nursery.Set(reefBlueprint, true);
        var artificial = Kit.Place(ctx, ArtificialReef.StarterDef, builtReef, Rot4.North, null).TryGetComp<CompArtificialReef>();
        artificial.Advance(artificial.TicksToReef / 4);
        // Fish recovery tickets 10 and 12: the built reef starter plans kelp, and the blueprint of another plans kelp too (the planned
        // kind is saved with the map component, the growth with the building's comp).
        reefGrid.PlanKind(builtReef, FloorMark.KelpBrown);
        new Designator_Build(ArtificialReef.StarterDef).DesignateSingleCell(reefBlueprint);
        reefGrid.PlanKind(reefBlueprint, FloorMark.KelpOlive);
        ctx.Remember("artificialPlanBuilt", reefGrid.PlannedKind(builtReef).ToString());
        ctx.Remember("artificialPlanBlueprint", reefGrid.PlannedKind(reefBlueprint).ToString());
        IntVec3 reefFrameCell = new(reefFrom - 5, 0, area.minZ + 5);
        var reefFrame = (Frame)ThingMaker.MakeThing(ArtificialReef.Def.frameDef);
        reefFrame.SetFactionDirect(Faction.OfPlayer);
        GenSpawn.Spawn(reefFrame, reefFrameCell, map);
        var frameSteel = ThingMaker.MakeThing(ThingDefOf.Steel);
        frameSteel.stackCount = 20;
        reefFrame.resourceContainer.TryAdd(frameSteel);
        // Forbidden, so the diver in this case doesn't build the full frame before the save (ticket 13).
        reefFrame.SetForbidden(true, warnOnFail: false);
        ctx.Setup($"Developer spawned an artificial reef frame at {reefFrameCell} holding 20 steel, forbidden");
        ctx.Remember("artificialFrameCell", map.cellIndices.CellToIndex(reefFrameCell).ToString(CultureInfo.InvariantCulture));
        ctx.Setup($"Developer grew the artificial reef at {builtReef} to {artificial.TicksGrown} ticks and placed an artificial reef blueprint at {reefBlueprint}");
        ctx.Remember("artificialReefCell", map.cellIndices.CellToIndex(builtReef).ToString(CultureInfo.InvariantCulture));
        ctx.Remember("artificialReefTicks", artificial.TicksGrown.ToString(CultureInfo.InvariantCulture));
        ctx.Remember("artificialBlueprintCell", map.cellIndices.CellToIndex(reefBlueprint).ToString(CultureInfo.InvariantCulture));
        // Fish recovery ticket 04: a fed hatchery on land (no power net, so it stands idle and its batch holds) with its water
        // chosen as the far side of the sea, and a full pail of fry on the ground bound for the same water.
        var hatchery = Kit.Place(ctx, HatcheryDefOf.Spearfishing_Hatchery, new IntVec3(area.minX + 3, 0, area.minZ + 9), Rot4.North, null);
        var hatcheryComp = hatchery.TryGetComp<CompHatchery>();
        var hatcheryFeed = hatchery.TryGetComp<CompRefuelable>();
        hatcheryFeed.Refuel(hatcheryFeed.Props.fuelCapacity);
        IntVec3 fryWater = sea.Last();
        hatcheryComp.SetTarget(fryWater);
        hatcheryComp.Progress = 0.4f;
        var pail = (FryBatch)ThingMaker.MakeThing(HatcheryDefOf.Spearfishing_FryBatch);
        pail.Init(hatcheryComp.Props.batchFish, hatchery, fryWater);
        GenSpawn.Spawn(pail, new IntVec3(area.minX + 4, 0, area.minZ + 1), map);
        ctx.Setup($"Developer placed a hatchery at {hatchery.Position} with {hatcheryFeed.Fuel:0} feed, its batch at 40% and its water at {fryWater}, " +
                  $"and a pail of {pail.Fish} fry for that water at {pail.Position}");
        ctx.Remember("hatcheryId", hatchery.ThingID);
        ctx.Remember("hatcheryFeed", hatcheryFeed.Fuel.ToString("R", CultureInfo.InvariantCulture));
        ctx.Remember("fryWater", map.cellIndices.CellToIndex(fryWater).ToString(CultureInfo.InvariantCulture));
        ctx.Remember("pailId", pail.ThingID);
        var stockpile = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(stockpile);
        foreach (var c in land.Where(c => c.x == area.minX)) stockpile.AddCell(c);
        int reef = sea.Count(reefGrid.IsReef);
        ctx.Setup($"Developer painted {sea.Count} cells of WaterOceanDeep in {area} ({reef} marked deep reef in the reef grid), zoned them ({zone?.Cells.Count ?? 0} cells) " +
                  $"and made a {stockpile.Cells.Count}-cell stockpile on the land's outer column");

        var diver = Kit.Worker(ctx, new IntVec3(area.minX + 2, 0, area.minZ + 2), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        diver.equipment.AddEquipment((ThingWithComps)Make(DiveGearDefOf.Spearfishing_SteelPoleSpear));
        foreach (var def in Gear.Where(d => d.IsApparel)) diver.apparel.Wear((Apparel)Make(def), dropReplacedApparel: false, locked: true);
        ctx.Setup($"{diver.LabelShort} holds {diver.equipment.Primary?.def.defName} and wears {string.Join(", ", diver.apparel.WornApparel.Select(a => a.def.defName))}");

        var holder = Kit.Worker(ctx, new IntVec3(area.minX + 2, 0, area.maxZ - 2), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        holder.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        holder.equipment.DestroyAllEquipment();
        holder.equipment.AddEquipment((ThingWithComps)Make(SpearfishingDefOf.Spearfishing_PoleSpear));
        var carried = Make(SpearfishingDefOf.Spearfishing_RawFish);
        carried.stackCount = 3;
        holder.inventory.innerContainer.TryAdd(carried);
        holder.needs.joy.GainJoy(0.05f, SpearfishingDefOf.Spearfishing_Swimming);
        ctx.Setup($"{holder.LabelShort} has Spearfishing work off, a pole spear, 3 raw fish in their inventory and swimming tolerance " +
                  $"{holder.needs.joy.tolerances[SpearfishingDefOf.Spearfishing_Swimming]:0.000}");

        FirePredators(ctx);

        var ground = Make(SpearfishingDefOf.Spearfishing_RawFish);
        ground.stackCount = 5;
        GenSpawn.Spawn(ground, new IntVec3(area.minX + 1, 0, area.minZ + 5), map);
        var gear = Gear;
        for (int i = 0; i < gear.Length; i++) GenSpawn.Spawn(Make(gear[i]), new IntVec3(area.minX + 1 + i % 3, 0, area.minZ + 6 + i / 3), map);
        ctx.Setup($"Developer spawned 5 raw fish and one each of {string.Join(", ", Gear.Select(d => d.defName))} on land");

        if (!Kit.Require(ctx, CaseId,
                (zone != null && zone.Cells.Count == sea.Count && zone.WorthADive, "the zone covers the sea and is worth a dive"),
                (reef > 0, "part of the zone is reef"),
                (diver.CanReach(sea.Last(), PathEndMode.OnCell, Danger.Some), "the diver can swim to the far side of the zone")))
        {
            Kit.SkipRemaining(ctx, this, "the setup failed", CoverageReasons.Blocked);
            yield break;
        }

        // The case stays open over the reload, so the runner's archived save path lands in its evidence.
        ctx.Begin(CaseId).Subject(diver, holder);
        var wait = Wait.Until(() => diver.jobs.curDriver is JobDriver_Spearfish d && d.FishOnStringer >= 1 && !d.HeadingHome, TripLimit, Kit.KeepRested(diver));
        try
        {
            TestTemperature.SetValue(null, WarmSea);
            yield return wait;
        }
        finally
        {
            TestTemperature.SetValue(null, null);
        }
        var driver = diver.jobs.curDriver as JobDriver_Spearfish;
        float fraction = MapComponent_FishStock.Of(map).StockFractionAt(sea[0]);
        ctx.Setup($"Mid-trip after the wait (timed out {wait.TimedOut}): {driver?.FishOnStringer ?? -1} fish on the stringer, the sea's stock at " +
                  $"{fraction:0.000} of capacity; Waves' test temperature cleared");
        ctx.Remember("diver", diver.ThingID);
        ctx.Remember("holder", holder.ThingID);
        ctx.Remember("stringer", (driver?.FishOnStringer ?? -1).ToString(CultureInfo.InvariantCulture));
        ctx.Remember("fraction", fraction.ToString("R", CultureInfo.InvariantCulture));
        ctx.Remember("seaCell", map.cellIndices.CellToIndex(sea[0]).ToString(CultureInfo.InvariantCulture));
        ctx.Remember("reef", reef.ToString(CultureInfo.InvariantCulture));
        ctx.Remember("zoneCells", (zone?.Cells.Count ?? 0).ToString(CultureInfo.InvariantCulture));
        ctx.Remember("zoneId", (zone?.ID ?? -1).ToString(CultureInfo.InvariantCulture));
        ctx.Remember("stockpileId", stockpile.ID.ToString(CultureInfo.InvariantCulture));
        ctx.Remember("stockpileCells", stockpile.Cells.Count.ToString(CultureInfo.InvariantCulture));
        ctx.Remember("tripZoneId", ((driver as JobDriver_DiveTrip)?.Zone?.ID ?? -1).ToString(CultureInfo.InvariantCulture));
        ctx.Remember("predatorCount", MapComponent_FishStock.For(map).PredatorCount.ToString("R", CultureInfo.InvariantCulture));
        // Threat events ticket 02: the urchin outbreak fires only now, with the trip under way and nothing ticking before the save,
        // so the diver keeps to the trip rather than taking the cull job (ahead of trips in the work type), and the barren is
        // saved as it fired.
        FireUrchins(ctx, map);
        yield return Wait.Reload();
    }

    // Threat events ticket 02: an urchin outbreak fired the way the storyteller fires it, so the save holds the barren, the
    // outbreak registry and the incident def in the map's incident history. Returns whether it fired.
    private static bool FireUrchins(BatchContext ctx, Map map)
    {
        var def = DefDatabase<IncidentDef>.GetNamed("Spearfishing_Urchins");
        var parms = StorytellerUtility.DefaultParmsNow(def.category, map);
        parms.forced = true;
        bool fired = Find.Storyteller.TryFire(new FiringIncident(def, null, parms));
        var floor = MapComponent_FishStock.Of(map);
        ctx.Setup($"Developer fired {def.defName} through the storyteller (forced): fired {fired}, {floor.BarrenCellCount} barren cells");
        ctx.Remember("urchinBarren", string.Join(";", floor.BarrenCells.Select(c => map.cellIndices.CellToIndex(c)).OrderBy(i => i)));
        return fired && floor.BarrenCellCount > 0;
    }

    private static void Reloaded(BatchContext ctx)
    {
        var map = ctx.Map;
        var diver = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.ThingID == ctx.Recall("diver"));
        var holder = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.ThingID == ctx.Recall("holder"));
        var driver = diver?.jobs.curDriver as JobDriver_Spearfish;
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        int reef = MapComponent_FishStock.Of(map).ReefCellCount;
        var seaCell = map.cellIndices.IndexToCell(int.Parse(ctx.Recall("seaCell") ?? "0", CultureInfo.InvariantCulture));
        float fractionSaved = ctx.RecallFloat("fraction"), fraction = MapComponent_FishStock.Of(map).StockFractionAt(seaCell);
        bool stockKept = fractionSaved < 1f && Kit.Near(fraction, fractionSaved, 0.001f);
        int worn = diver?.apparel.WornApparel.Count(a => a.def.modContentPack?.PackageId == PackageId) ?? -1;
        int carried = holder?.inventory.innerContainer.Where(t => t.def == SpearfishingDefOf.Spearfishing_RawFish).Sum(t => t.stackCount) ?? -1;
        int onGround = map.listerThings.AllThings.Count(t => t.Spawned && t.def.modContentPack?.PackageId == PackageId);
        int stringerBefore = int.Parse(ctx.Recall("stringer") ?? "-1", CultureInfo.InvariantCulture);
        var restoredCell = map.cellIndices.IndexToCell(int.Parse(ctx.Recall("restoredCell") ?? "0", CultureInfo.InvariantCulture));
        var markedCell = map.cellIndices.IndexToCell(int.Parse(ctx.Recall("markedCell") ?? "0", CultureInfo.InvariantCulture));
        bool restoredKept = MapComponent_FishStock.Of(map).IsGrown(restoredCell) && MapComponent_FishStock.Of(map).MarkAt(restoredCell) == FloorMark.Reef;
        var nursery = MapComponent_FishStock.Of(map).Nursery;
        bool markKept = nursery.Count == 4 && nursery[markedCell] && nursery[restoredCell];
        IntVec3 Cell(string key) => map.cellIndices.IndexToCell(int.Parse(ctx.Recall(key) ?? "0", CultureInfo.InvariantCulture));
        var artificial = Cell("artificialReefCell").GetThingList(map).FirstOrDefault(t => t.def == ArtificialReef.StarterDef)?.TryGetComp<CompArtificialReef>();
        // Its long tick may have run between remembering and saving, so growth is at least what was remembered.
        bool artificialKept = artificial != null && artificial.TicksGrown >= int.Parse(ctx.Recall("artificialReefTicks") ?? "-1", CultureInfo.InvariantCulture);
        var hatchery = map.listerThings.ThingsOfDef(HatcheryDefOf.Spearfishing_Hatchery).FirstOrDefault(t => t.ThingID == ctx.Recall("hatcheryId"));
        var hatcheryComp = hatchery?.TryGetComp<CompHatchery>();
        float hatcheryFeed = hatchery?.TryGetComp<CompRefuelable>()?.Fuel ?? -1f;
        var pail = map.listerThings.ThingsOfDef(HatcheryDefOf.Spearfishing_FryBatch).OfType<FryBatch>().FirstOrDefault(t => t.ThingID == ctx.Recall("pailId"));
        IntVec3 fryWater = Cell("fryWater");
        // Unpowered, so the batch and feed hold through the trip.
        bool hatcheryKept = hatcheryComp != null && Kit.Near(hatcheryComp.Progress, 0.4f, 0.0001f) && Kit.Near(hatcheryFeed, ctx.RecallFloat("hatcheryFeed"), 0.01f) &&
                            hatcheryComp.TargetCell == fryWater;
        bool pailKept = pail != null && pail.Fish == HatcheryDefOf.Spearfishing_Hatchery.GetCompProperties<CompProperties_Hatchery>().batchFish && pail.Target == fryWater;
        var planFloor = MapComponent_FishStock.Of(map);
        bool planKept = planFloor.PlannedKind(Cell("artificialReefCell")).ToString() == ctx.Recall("artificialPlanBuilt") && planFloor.PlannedKind(Cell("artificialBlueprintCell")).ToString() == ctx.Recall("artificialPlanBlueprint") &&
                        planFloor.PlannedKind(Cell("artificialBlueprintCell")) == FloorMark.KelpOlive && planFloor.PlannedKind(Cell("artificialReefCell")).IsKelp() && artificial != null;
        bool blueprintKept = Cell("artificialBlueprintCell").GetThingList(map).Any(t => t is Blueprint && t.def.entityDefToBuild == ArtificialReef.StarterDef);
        var urchinFloor = MapComponent_FishStock.Of(map);
        string urchinBarren = string.Join(";", urchinFloor.BarrenCells.Select(c => map.cellIndices.CellToIndex(c)).OrderBy(i => i));
        bool urchinsKept = urchinBarren.Length > 0 && urchinBarren == ctx.Recall("urchinBarren") && ThreatEvents.Of(map).IsActive(ThreatKind.Urchins);
        bool frameKept = Cell("artificialFrameCell").GetThingList(map).OfType<Frame>().Any(f => f.def.entityDefToBuild == ArtificialReef.Def && f.resourceContainer.TotalStackCountOfDef(ThingDefOf.Steel) == 20);

        // The runner moved its save into this run's folder; it is the newest file of this batch there.
        string evidence = Path.Combine(GenFilePaths.SaveDataFolderPath, Harness.Settings.EvidenceFolder);
        var save = Directory.Exists(evidence)
            ? new DirectoryInfo(evidence).GetFiles("*spearfishing-save-removal-0*", SearchOption.AllDirectories).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
            : null;

        // Every element that names the mod: a class from its assembly, or a def it adds. Harness entries are listed apart.
        var modDefs = new HashSet<string>(GenDefDatabase.AllDefTypesWithDatabases()
            .SelectMany(GenDefDatabase.GetAllDefsInDatabaseForDef).Where(d => d.modContentPack?.PackageId == PackageId).Select(d => d.defName));
        var classes = new Dictionary<string, int>();
        var defs = new Dictionary<string, int>();
        var harness = new Dictionary<string, int>();
        void Count(Dictionary<string, int> into, string key) => into[key] = into.TryGetValue(key, out int n) ? n + 1 : 1;
        string error = null;
        int zoneManagerModZones = 0, curJobModDefs = 0, oldMarks = 0;
        if (save != null)
        {
            try
            {
                var doc = new XmlDocument();
                doc.Load(save.FullName);
                foreach (XmlElement e in doc.GetElementsByTagName("*"))
                {
                    string cls = e.GetAttribute("Class");
                    if (cls.StartsWith("Spearfishing.DevTests.") || cls.StartsWith("RimWorldDevTests.")) Count(harness, cls);
                    else if (cls.StartsWith("Spearfishing.")) Count(classes, $"{cls} (in {e.ParentNode?.Name})");
                    if (e.ChildNodes.Count == 1 && e.FirstChild is XmlText text && modDefs.Contains(text.Value.Trim()))
                    {
                        Count(defs, $"{text.Value.Trim()} (as {e.ParentNode?.Name}/{e.Name})");
                        // A current job saved with our def would break its pawn without the mod (ADR 0009).
                        if (e.Name == "def" && e.ParentNode?.Name == "curJob") curJobModDefs++;
                    }
                    if (e.Name.StartsWith("fishBody") || e.Name.StartsWith("reef") || e.Name.StartsWith("predator") ||
                        e.Name is "spearfishingZones" or "spearfishingJobDef" or "threatOutbreaks") Count(classes, e.Name + " (in " + e.ParentNode?.Name + ")");
                    if (e.Name.StartsWith("urchin")) Count(classes, e.Name + " (in " + e.ParentNode?.Name + ")");
                    // Ticket 08: the nursery replaced restoration designations, so this save must hold none.
                    if (e.Name == "def" && e.InnerText.Trim() == RestorationDefOf.Spearfishing_RestoreSeaFloor.defName && e.ParentNode?.ParentNode?.Name == "allDesignations") oldMarks++;
                    // The zone manager's own saved list must hold no spearfishing zone, or a save without the mod loses every zone.
                    if (e.Name == "allZones" && e.ParentNode?.Name == "zoneManager")
                        foreach (XmlNode li in e.ChildNodes)
                            if (li is XmlElement z && z.GetAttribute("Class").StartsWith("Spearfishing.")) zoneManagerModZones++;
                }
            }
            catch (XmlException ex)
            {
                error = ex.Message;
            }
        }
        string List(Dictionary<string, int> d) => d.Count == 0 ? "none" : string.Join("; ", d.OrderBy(p => p.Key).Select(p => $"{p.Key} x{p.Value}"));

        var scope = ctx.Begin(CaseId).Subject(diver, holder)
            .Expect("saveFound", true).Expect("modClassesInSave", "> 0").Expect("modDefsInSave", "> 0")
            .Expect("zoneCellsAfterLoad", ctx.Recall("zoneCells")).Expect("reefAfterLoad", ctx.Recall("reef")).Expect("seaStockFractionAfterLoad", $"{fractionSaved:0.000} (< 1)")
            .Expect("stringerAfterLoad", stringerBefore).Expect("modApparelWorn", 4).Expect("fishCarried", 3)
            .Observe("saveFound", save != null).Observe("saveFile", save?.FullName ?? "none").Observe("saveKB", save == null ? -1 : save.Length / 1024)
            .Observe("zoneCellsAfterLoad", zone?.Cells.Count ?? -1).Observe("reefAfterLoad", reef).Observe("seaStockFractionAfterLoad", fraction.ToString("0.000", CultureInfo.InvariantCulture))
            .Observe("stringerAfterLoad", driver?.FishOnStringer ?? -1).Observe("modApparelWorn", worn).Observe("fishCarried", carried)
            .Observe("modThingsSpawned", onGround)
            .Observe("modClassesInSave", List(classes)).Observe("modDefsInSave", List(defs)).Observe("harnessEntriesInSave", List(harness))
            .Expect("modZonesInZoneManagerSave", 0).Observe("modZonesInZoneManagerSave", zoneManagerModZones)
            .Expect("modDefsAsCurrentJob", 0).Observe("modDefsAsCurrentJob", curJobModDefs)
            .Expect("diverJobAfterLoad", "Spearfishing_Spearfish").Observe("diverJobAfterLoad", diver?.CurJobDef?.defName ?? "none")
            .Expect("restoredCellAfterLoad", true).Observe("restoredCellAfterLoad", restoredKept)
            .Expect("reefNurseryAfterLoad", "both cells").Observe("reefNurseryAfterLoad", markKept).Observe("reefNurseryCells", nursery.Count)
            .Expect("restorationDesignationsInSave", 0).Observe("restorationDesignationsInSave", oldMarks)
            .Expect("artificialReefAfterLoad", true).Observe("artificialReefAfterLoad", artificialKept).Observe("artificialReefTicks", artificial?.TicksGrown ?? -1)
            .Expect("artificialReefKindAndSeedAfterLoad", true).Observe("artificialReefKindAndSeedAfterLoad", planKept)
            .Expect("artificialReefBlueprintAfterLoad", true).Observe("artificialReefBlueprintAfterLoad", blueprintKept)
            .Expect("artificialReefFrameAfterLoad", "holding 20 steel").Observe("artificialReefFrameAfterLoad", frameKept)
            .Expect("hatcheryAfterLoad", "batch 40%, feed kept, water kept").Observe("hatcheryAfterLoad", hatcheryKept)
            .Observe("hatcheryProgress", hatcheryComp?.Progress ?? -1f).Observe("hatcheryFeed", hatcheryFeed).Observe("hatcheryWater", hatcheryComp?.TargetCell.ToString() ?? "none")
            .Expect("fryPailAfterLoad", "full, bound for the same water").Observe("fryPailAfterLoad", pailKept).Observe("fryPailFish", pail?.Fish ?? -1)
            .Expect("predatorsAfterLoad", $"active, count {ctx.Recall("predatorCount")} (or an hour's growth more)").Observe("predatorsAfterLoad", PredatorsAfterLoad(ctx, out bool predatorsKept))
            .Evidence("Invasive predators are a count saved in MapComponent_FishStock (predatorCell, predatorCount, predatorMax) and an outbreak in its threatOutbreaks list; the fired incident's def may be named in the storyteller's incident history (threat events ticket 03).")
            .Expect("urchinBarrenAfterLoad", "same cells, outbreak active").Observe("urchinBarrenAfterLoad", urchinsKept).Observe("urchinBarrenCells", urchinFloor.BarrenCellCount)
            .Evidence("The urchin barren and the outbreak registry are lists in MapComponent_FishStock, and every barren cell keeps its reef or kelp mark in the reef grid, so without the mod they go with the component and the reef is whole. The incident fired through the storyteller: wherever the save names Spearfishing_Urchins (see modDefsInSave), expect one missing-def warning for it without the mod (threat events ticket 02).")
            .Evidence("The hatchery is a vanilla Building with a Spearfishing def and the fry pail a Spearfishing class (FryBatch): without the mod each logs one-time missing-def or missing-class errors on load and is dropped (fish recovery ticket 04).")
            .Evidence("The reef starter and the artificial reef, with their blueprints and frames, are vanilla classes with Spearfishing defs: without the mod each logs one missing-def error on load and is dropped (fish recovery tickets 02 and 12).")
            .Evidence("The planned kind of each artificial reef cell is a pair of lists in MapComponent_FishStock (framePlanCells, framePlanKinds), written only while a cell has a plan, so without the mod they go with the component and add no error beyond the reef's missing defs (fish recovery tickets 10 and 12, ADR 0025).")
            .Evidence("The reef nursery is a grid saved in MapComponent_FishStock (reefNursery, one bool per cell, nurseryBlueprintCells and nurseryBlueprintIds) and grown floor a list of cell indices (grownCells), so without the mod it goes with the component and adds no error (fish recovery ticket 08, ADR 0022).")
            .Evidence("Reef is the reef grid in MapComponent_FishStock (ADR 0008), so no Spearfishing terrain is saved; spearfishing zones are saved there too (ADR 0009).")
            .Evidence("Load this save without Spearfishing: python tools/removal-check/removal_check.py <save> (docs/review-checklist.md).");
        if (error != null) scope.Evidence("XML parse error: " + error);
        scope.Check(save != null && error == null && zoneManagerModZones == 0 && curJobModDefs == 0 && diver?.CurJobDef?.defName == "Spearfishing_Spearfish" && classes.Count > 0 && defs.Count > 0 && zone != null &&
                    zone.Cells.Count.ToString(CultureInfo.InvariantCulture) == ctx.Recall("zoneCells") &&
                    reef.ToString(CultureInfo.InvariantCulture) == ctx.Recall("reef") && stockKept && stringerBefore >= 1 &&
                    driver != null && driver.FishOnStringer == stringerBefore && worn == 4 && carried == 3 && restoredKept && markKept && oldMarks == 0 && artificialKept && planKept && blueprintKept && frameKept && hatcheryKept && pailKept && predatorsKept && urchinsKept,
            "the save did not keep the mod's state through a reload with the mod, or could not be read");

        // Spearfishing zones load from MapComponent_FishStock, not the zone manager (ADR 0009): both kinds of zone come back
        // with their cells, in the zone grid, and the trip still finds its zone through the grid.
        var stockpile = map.zoneManager.AllZones.OfType<Zone_Stockpile>().FirstOrDefault(z => z.ID.ToString(CultureInfo.InvariantCulture) == ctx.Recall("stockpileId"));
        int fishingInGrid = zone == null ? -1 : zone.Cells.Count(c => map.zoneManager.ZoneAt(c) == zone);
        int stockpileInGrid = stockpile == null ? -1 : stockpile.Cells.Count(c => map.zoneManager.ZoneAt(c) == stockpile);
        var tripZone = (driver as JobDriver_DiveTrip)?.Zone;
        int fishingZones = map.zoneManager.AllZones.Count(z => z is Zone_Spearfishing);
        ctx.Begin(ZonesCase).Subject(diver)
            .Expect("spearfishingZoneId", ctx.Recall("zoneId")).Expect("spearfishingZones", 1).Expect("spearfishingCellsInZoneGrid", ctx.Recall("zoneCells"))
            .Expect("stockpileCells", ctx.Recall("stockpileCells")).Expect("stockpileCellsInZoneGrid", ctx.Recall("stockpileCells"))
            .Expect("tripZoneId", ctx.Recall("tripZoneId")).Expect("zoneManagerLinked", true)
            .Observe("spearfishingZoneId", zone?.ID ?? -1).Observe("spearfishingZones", fishingZones).Observe("spearfishingCellsInZoneGrid", fishingInGrid)
            .Observe("stockpileCells", stockpile?.Cells.Count ?? -1).Observe("stockpileCellsInZoneGrid", stockpileInGrid)
            .Observe("tripZoneId", tripZone?.ID ?? -1).Observe("zoneManagerLinked", zone?.zoneManager == map.zoneManager)
            .Observe("zoneSaveSplitOn", ZoneSaveSplit.On)
            .Check(zone != null && stockpile != null && fishingZones == 1 && ZoneSaveSplit.On && zone.zoneManager == map.zoneManager &&
                   zone.ID.ToString(CultureInfo.InvariantCulture) == ctx.Recall("zoneId") &&
                   fishingInGrid.ToString(CultureInfo.InvariantCulture) == ctx.Recall("zoneCells") &&
                   stockpile.Cells.Count.ToString(CultureInfo.InvariantCulture) == ctx.Recall("stockpileCells") && stockpileInGrid == stockpile.Cells.Count &&
                   tripZone == zone && ctx.Recall("tripZoneId") == zone.ID.ToString(CultureInfo.InvariantCulture),
                "a spearfishing zone or the stockpile did not come back whole after a reload, or the trip lost its zone");
    }

    // Threat events ticket 03: an invasive predator incident fired through the storyteller, so its def is in the incident
    // history as a player's would be, with the count set to its maximum so the trip's catches cull without clearing it.
    private static void FirePredators(BatchContext ctx)
    {
        var map = ctx.Map;
        var def = DefDatabase<IncidentDef>.GetNamed("Spearfishing_InvasivePredators");
        var parms = StorytellerUtility.DefaultParmsNow(def.category, map);
        parms.forced = true;
        bool fired = Find.Storyteller.TryFire(new FiringIncident(def, null, parms));
        var model = MapComponent_FishStock.For(map);
        int cell = model.PredatorCell;
        float max = model.PredatorMaximum;
        if (cell >= 0) model.SetPredators(cell, max, max);
        ctx.Setup($"Storyteller fired {def.defName} (fired {fired}) at {(cell >= 0 ? map.cellIndices.IndexToCell(cell).ToString() : "none")}; developer set its count to its maximum {max}");
    }

    private static string PredatorsAfterLoad(BatchContext ctx, out bool kept)
    {
        var model = MapComponent_FishStock.For(ctx.Map);
        float saved = ctx.RecallFloat("predatorCount");
        bool active = ThreatEvents.Of(ctx.Map).IsActive(ThreatKind.InvasivePredators);
        kept = active && saved > 0f && model.PredatorCount >= saved - 0.0001f && model.PredatorCount <= PredatorRules.GrowOneHour(saved, model.PredatorMaximum) + 0.0001f;
        return $"active {active}, count {model.PredatorCount.ToString("R", CultureInfo.InvariantCulture)} of {model.PredatorMaximum}";
    }

    // Fish recovery ticket 08: the map as a save from before the reef nursery holds it, with restoration designations and no
    // nursery. The next segment loads it.
    private static void PlaceOldRestorationMarks(BatchContext ctx)
    {
        var map = ctx.Map;
        var floor = MapComponent_FishStock.Of(map);
        floor.Nursery.Clear();
        IntVec3 first = map.cellIndices.IndexToCell(int.Parse(ctx.Recall("markedCell") ?? "0", CultureInfo.InvariantCulture));
        var cells = new[] { first, first + new IntVec3(0, 0, 2) };
        foreach (var cell in cells) map.designationManager.AddDesignation(new Designation(cell, RestorationDefOf.Spearfishing_RestoreSeaFloor));
        ctx.Remember("oldMarkCells", string.Join(";", cells.Select(c => map.cellIndices.CellToIndex(c))));
        ctx.Setup($"Developer cleared the reef nursery ({floor.Nursery.Count} cells left) and placed {RestorationDefOf.Spearfishing_RestoreSeaFloor.defName} " +
                  $"designations at {string.Join(", ", cells)}, as restoration marks were saved before ticket 08");
    }

    private static void OldMarksLoaded(BatchContext ctx)
    {
        var map = ctx.Map;
        var nursery = MapComponent_FishStock.Of(map).Nursery;
        var cells = (ctx.Recall("oldMarkCells") ?? "").Split(new[] { ';' }, System.StringSplitOptions.RemoveEmptyEntries)
            .Select(s => map.cellIndices.IndexToCell(int.Parse(s, CultureInfo.InvariantCulture))).ToList();
        string evidence = Path.Combine(GenFilePaths.SaveDataFolderPath, Harness.Settings.EvidenceFolder);
        var save = Directory.Exists(evidence)
            ? new DirectoryInfo(evidence).GetFiles("*spearfishing-save-removal-1*", SearchOption.AllDirectories).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
            : null;
        int marksInSave = 0, nurseryInSave = 0;
        if (save != null)
        {
            var doc = new XmlDocument();
            doc.Load(save.FullName);
            foreach (XmlElement e in doc.GetElementsByTagName("*"))
            {
                if (e.Name == "def" && e.InnerText.Trim() == RestorationDefOf.Spearfishing_RestoreSeaFloor.defName && e.ParentNode?.ParentNode?.Name == "allDesignations") marksInSave++;
                if (e.Name == "reefNursery") nurseryInSave++;
            }
        }
        int converted = cells.Count(c => nursery[c]);
        int marksLeft = map.designationManager.SpawnedDesignationsOfDef(RestorationDefOf.Spearfishing_RestoreSeaFloor).Count();
        ctx.Begin(OldMarksCase)
            .Expect("saveFound", true).Expect("designationsInSave", cells.Count).Expect("nurseryInSave", 0)
            .Expect("markedCellsInNursery", cells.Count).Expect("nurseryCells", cells.Count).Expect("designationsAfterLoad", 0)
            .Observe("saveFile", save?.FullName ?? "none").Observe("designationsInSave", marksInSave).Observe("nurseryInSave", nurseryInSave)
            .Observe("markedCellsInNursery", converted).Observe("nurseryCells", nursery.Count).Observe("designationsAfterLoad", marksLeft)
            .Observe("fishStockManagement", FishStockManagement.On)
            .Check(save != null && cells.Count > 0 && marksInSave == cells.Count && nurseryInSave == 0 && converted == cells.Count && nursery.Count == cells.Count && marksLeft == 0,
                "a save holding restoration designations and no nursery did not load with those cells in the nursery and no designations left");
    }

    // Saves the map as a save from before ADR 0013: the sea refilled, so no body stock is written, and a fully fished
    // per-cell depletion grid written in its place. The next segment loads it.
    private static IEnumerable<Wait> SaveAsOld(BatchContext ctx)
    {
        var map = ctx.Map;
        MapComponent_FishStock.For(map).RefillAll();
        oldGridHarmony = new Harmony(Harness.Settings.HarmonyId + ".old-depletion-grid");
        oldGridHarmony.Patch(AccessTools.Method(typeof(MapComponent_FishStock), nameof(MapComponent_FishStock.ExposeData)),
            postfix: new HarmonyMethod(typeof(SaveRemovalBatch), nameof(WriteOldGrid)));
        writeOldGrid = true;
        var cell = map.cellIndices.IndexToCell(int.Parse(ctx.Recall("seaCell") ?? "0", CultureInfo.InvariantCulture));
        ctx.Setup($"Developer refilled the sea's fish stock ({MapComponent_FishStock.Of(map).StockFractionAt(cell):0.000}) and patched saving to " +
                  "write a fully fished per-cell fishDepletion grid, as saves before ADR 0013 held");
        yield return Wait.Reload();
    }

    private static void WriteOldGrid(MapComponent_FishStock __instance)
    {
        if (!writeOldGrid || Scribe.mode != LoadSaveMode.Saving) return;
        byte[] grid = new byte[__instance.map.cellIndices.NumGridCells];
        for (int i = 0; i < grid.Length; i++) grid[i] = 255;
        DataExposeUtility.LookByteArray(ref grid, "fishDepletion");
    }

    private static void OldGridLoaded(BatchContext ctx)
    {
        writeOldGrid = false;
        oldGridHarmony?.UnpatchAll(oldGridHarmony.Id);
        oldGridHarmony = null;
        var map = ctx.Map;
        string evidence = Path.Combine(GenFilePaths.SaveDataFolderPath, Harness.Settings.EvidenceFolder);
        var save = Directory.Exists(evidence)
            ? new DirectoryInfo(evidence).GetFiles("*spearfishing-save-removal-1*", SearchOption.AllDirectories).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
            : null;
        int oldGrids = 0, bodyEntries = 0;
        if (save != null)
        {
            var doc = new XmlDocument();
            doc.Load(save.FullName);
            foreach (XmlElement e in doc.GetElementsByTagName("*"))
            {
                // LookByteArray names the element with a suffix (fishDepletionDeflate).
                if (e.Name.StartsWith("fishDepletion")) oldGrids++;
                if (e.Name.StartsWith("fishBody")) bodyEntries++;
            }
        }
        var model = MapComponent_FishStock.For(map);
        var seaCell = map.cellIndices.IndexToCell(int.Parse(ctx.Recall("seaCell") ?? "0", CultureInfo.InvariantCulture));
        float fraction = MapComponent_FishStock.Of(map).StockFractionAt(seaCell);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        ctx.Begin(OldSaveCase)
            .Expect("saveFound", true).Expect("fishDepletionGridsInSave", "> 0").Expect("bodyStockEntriesInSave", 0)
            .Expect("bodiesBelowCapacity", 0).Expect("seaStockFraction", 1).Expect("zoneWorthADive", true)
            .Observe("saveFile", save?.FullName ?? "none").Observe("fishDepletionGridsInSave", oldGrids).Observe("bodyStockEntriesInSave", bodyEntries)
            .Observe("bodies", model.BodyCount).Observe("bodiesBelowCapacity", model.BodiesBelowCapacity)
            .Observe("seaStockFraction", fraction.ToString("0.000", CultureInfo.InvariantCulture)).Observe("zoneWorthADive", zone?.WorthADive ?? false)
            .Evidence("The grid is all 255, every cell fished out under the old per-cell model, so reading it would have emptied the sea.")
            .Check(save != null && oldGrids > 0 && bodyEntries == 0 && model.BodiesBelowCapacity == 0 && Kit.Near(fraction, 1f, 0.0001f) && zone != null && zone.WorthADive,
                "a save holding an old depletion grid did not load with every body of water full");
    }
}
