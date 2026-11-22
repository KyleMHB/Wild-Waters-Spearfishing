using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: fish recovery ticket 02 (spec stories 7-11 and 28-32, ADR 0015 revised, ADR 0016): after the Spearfishing
// and Smithing research the artificial reef is in the architect menu and goes only on bare sea floor; a constructor swims out
// and builds it from 40 steel; 15 days after it is built its cell is reef, the water's reef share rose and the frame is gone
// with no steel back. Turning fish stock management off removes the architect entry, cancels its blueprints and frames with
// vanilla's refund and pauses built reefs; turning it on resumes them. A save and reload keeps a reef's growth.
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

    public override string Id => "spearfishing-artificial-reef";
    public override int SegmentCount => 2;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase(BuildCase, Levels.Mechanical),
        new PlannedCase(ManagementCase, Levels.Mechanical),
        new PlannedCase(ReloadCase, Levels.Mechanical),
    };

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private static ThingDef Reef => ArtificialReef.Def;

    private static Thing BuiltAt(Map map, IntVec3 cell) => cell.GetThingList(map).FirstOrDefault(t => t.def == Reef);

    private static int Unbuilt(Map map) =>
        map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
            .Count(t => t.def.entityDefToBuild == Reef);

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

        // The menu entry: hidden before the research (god mode held off while reading), shown after it.
        var designator = new Designator_Build(Reef);
        bool godMode = DebugSettings.godMode;
        DebugSettings.godMode = false;
        bool visibleBefore = designator.Visible;
        Kit.Research(ctx, "Smithing", "Spearfishing_Spearfishing");
        bool visibleAfter = designator.Visible;
        DebugSettings.godMode = godMode;
        var refusals = new (string what, IntVec3 cell)[] { ("land", land), ("lake", lake), ("river", river), ("reef", naturalReef) };
        var accepted = refusals.Where(r => designator.CanDesignateCell(r.cell).Accepted).Select(r => r.what).ToList();

        // A real build: a blueprint three cells out in deep water, 60 steel ashore and one constructor.
        IntVec3 site = At(7, 5);
        bool siteAccepted = designator.CanDesignateCell(site).Accepted;
        if (siteAccepted) designator.DesignateSingleCell(site);
        var steel = ThingMaker.MakeThing(ThingDefOf.Steel);
        steel.stackCount = 60;
        GenSpawn.Spawn(steel, At(1, 5), map);
        steel.SetForbidden(false, warnOnFail: false);
        var builder = Kit.Worker(ctx, At(2, 5), WorkTypeDefOf.Construction, SkillDefOf.Construction);
        ctx.Setup($"Placed an artificial reef blueprint at {site} (accepted {siteAccepted}) and 60 steel at {At(1, 5)}");
        int body = floor.BodyAt(site);
        float shareBefore = floor.Stock.ReefShare(body);
        int reefBefore = floor.Stock.ReefCellCount(body);
        TestTemperature.SetValue(null, WarmSea);
        bool sawInWater = false;
        var build = Wait.Until(() =>
        {
            sawInWater |= builder.Position.x - area.minX >= Land;
            return BuiltAt(map, site) != null;
        }, BuildLimit, Kit.KeepRested(builder));
        try
        {
            yield return build;
        }
        finally
        {
            TestTemperature.SetValue(null, null);
        }
        builder.workSettings.SetPriority(WorkTypeDefOf.Construction, 0);
        var built = BuiltAt(map, site);
        var comp = built?.TryGetComp<CompArtificialReef>();
        int steelAfterBuild = Kit.CountOnMap(map, ThingDefOf.Steel);
        // Most of the 15 days at once, then the real long tick finishes it.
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
            .Expect("built", true).Expect("builderSwamOut", true).Expect("stages", "0, 1, 2").Expect("markAfter", "Reef").Expect("frameGone", true)
            .Expect("reefShareRose", true).Expect("steelBack", 0)
            .Observe("visibleBeforeResearch", visibleBefore).Observe("visibleAfterResearch", visibleAfter)
            .Observe("acceptedNotBareSea", accepted.Count == 0 ? "none" : string.Join(", ", accepted)).Observe("siteAccepted", siteAccepted)
            .Observe("reefRefusal", designator.CanDesignateCell(naturalReef).Reason ?? "").Observe("lakeRefusal", designator.CanDesignateCell(lake).Reason ?? "")
            .Observe("built", comp != null).Observe("timedOut", build.TimedOut)
            .Observe("builderSwamOut", sawInWater).Observe("stages", string.Join(", ", stages)).Observe("markAfter", floor.MarkAt(site)).Observe("frameGone", gone)
            .Observe("reefShareBefore", shareBefore).Observe("reefShareAfter", floor.Stock.ReefShare(body))
            .Observe("reefCellsBefore", reefBefore).Observe("reefCellsAfter", floor.Stock.ReefCellCount(body))
            .Observe("reefShareRose", floor.Stock.ReefShare(body) > shareBefore)
            .Observe("steelBack", Kit.CountOnMap(map, ThingDefOf.Steel) - steelAfterBuild)
            .Check(!visibleBefore && visibleAfter && accepted.Count == 0 && siteAccepted && comp != null && sawInWater && string.Join(", ", stages) == "0, 1, 2" &&
                   floor.MarkAt(site) == FloorMark.Reef && gone && floor.Stock.ReefShare(body) > shareBefore &&
                   floor.Stock.ReefCellCount(body) == reefBefore + 1 && Kit.CountOnMap(map, ThingDefOf.Steel) == steelAfterBuild,
                "the artificial reef was not built at sea, or did not turn its cell to reef and leave after 15 days");

        // Management off: a blueprint, a frame holding 40 steel and a built reef a quarter grown. The blueprint and frame go and
        // the frame's steel comes back; the menu entry goes; the built reef stays and its growth waits. On again, it grows.
        IntVec3 blueprintCell = At(9, 2), frameCell = At(11, 2), grownCell = At(13, 5);
        designator.DesignateSingleCell(blueprintCell);
        var frame = (Frame)ThingMaker.MakeThing(Reef.frameDef);
        frame.SetFactionDirect(Faction.OfPlayer);
        GenSpawn.Spawn(frame, frameCell, map);
        var delivered = ThingMaker.MakeThing(ThingDefOf.Steel);
        delivered.stackCount = 40;
        frame.resourceContainer.TryAdd(delivered);
        var grown = Kit.Place(ctx, Reef, grownCell, Rot4.North, null);
        var grownComp = grown.TryGetComp<CompArtificialReef>();
        grownComp.Advance(grownComp.TicksToReef / 4);
        ctx.Setup($"Placed a reef blueprint at {blueprintCell}, spawned a reef frame holding 40 steel at {frameCell}, god-mode built a reef at {grownCell} grown to {grownComp.TicksGrown} ticks");
        int unbuiltBefore = Unbuilt(map);
        int steelBefore = Kit.CountOnMap(map, ThingDefOf.Steel);
        ManagementGate.Set(false);
        DebugSettings.godMode = false;
        bool visibleOff = designator.Visible;
        DebugSettings.godMode = godMode;
        int unbuiltOff = Unbuilt(map);
        int refunded = Kit.CountOnMap(map, ThingDefOf.Steel) - steelBefore;
        int grownOff = grownComp.TicksGrown;
        bool placeRefusedOff = !designator.CanDesignateCell(At(9, 8)).Accepted;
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
            .Expect("unbuiltBeforeOff", 2).Expect("unbuiltAfterOff", 0).Expect("steelRefunded", 40).Expect("visibleOff", false).Expect("placeRefusedOff", true)
            .Expect("builtKept", true).Expect("growthWhileOff", 0).Expect("visibleOn", true).Expect("growthAfterOn", LongTick)
            .Observe("unbuiltBeforeOff", unbuiltBefore).Observe("unbuiltAfterOff", unbuiltOff).Observe("steelRefunded", refunded).Observe("visibleOff", visibleOff)
            .Observe("placeRefusedOff", placeRefusedOff).Observe("builtKept", grown.Spawned).Observe("growthWhileOff", grownAfterWait - grownOff)
            .Observe("inspectOff", inspectOff).Observe("visibleOn", visibleOn).Observe("growthAfterOn", grownOn - grownAfterWait)
            .Check(unbuiltBefore == 2 && unbuiltOff == 0 && refunded == 40 && !visibleOff && placeRefusedOff && grown.Spawned && grownAfterWait == grownOff &&
                   visibleOn && grownOn - grownAfterWait == LongTick,
                "turning fish stock management off did not cancel the reef's blueprint and frame with a refund, hide it and pause built reefs, or turning it on did not resume them");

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
        ManagementGate.Set(bool.Parse(ctx.Recall("managementBefore") ?? "True"));
    }
}
