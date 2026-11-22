using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: tickets 01 and 24 and spec "Spearfishing zone": the zone tool accepts only fishing water Waves treats as
// swimmable (sea, deep lake and deep river), refuses land and shallow freshwater with a reason, and the zone survives save and
// load. Mechanical setup: the harness has no coastal quickstart, so the developer paints strips of terrain in a cleared area:
// land, WaterShallow (a pond Waves won't let colonists swim in), WaterDeep, WaterMovingChestDeep and WaterOceanDeep. Painting
// goes through the designator's DesignateMultiCell, the call the drag tool makes, with every cell of the area including the
// ones the drag tool would have filtered out. After the reload, ticket 02 of fish balance: landfill across the fished water
// splits its body, both halves keep the stock fraction, the zone shows the bigger half and a catch lowers only the half the
// diver is in.
public class ZoneBatch : Batch
{
    private const int Width = 12, Height = 4;

    public override string Id => "spearfishing-zone";
    public override int SegmentCount => 2;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.zone-swimmable-water", Levels.Mechanical),
        new PlannedCase("spearfishing.zone-refuses-shallow-pond", Levels.Mechanical),
        new PlannedCase("spearfishing.zone-inspect-management", Levels.Mechanical),
        new PlannedCase("spearfishing.zone-fish-down-limit", Levels.Mechanical),
        new PlannedCase("spearfishing.zone-reload", Levels.Mechanical),
        new PlannedCase("spearfishing.zone-landfill-split-keeps-stock", Levels.Mechanical),
        new PlannedCase("spearfishing.zone-fish-down-limit-reload", Levels.Mechanical),
        new PlannedCase("spearfishing.zone-icon", Levels.Mechanical),
    };

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        if (index == 1)
        {
            Reloaded(ctx);
            LandfillSplit(ctx);
            FishDownLimitReloaded(ctx);
            foreach (var wait in IconCase(ctx)) yield return wait;
            yield break;
        }

        var map = ctx.Map;
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; Odyssey active {ModsConfig.OdysseyActive}");
        var area = Kit.Area(ctx, Width, Height);
        // Columns 0-1 stay as the area's land, then two columns each of shallow pond, deep lake and chest-deep river, and the sea.
        var strips = new (int from, int to, TerrainDef terrain)[]
        {
            (2, 3, TerrainDefOf.WaterShallow),
            (4, 5, TerrainDefOf.WaterDeep),
            (6, 7, TerrainDefOf.WaterMovingChestDeep),
            (8, 11, TerrainDefOf.WaterOceanDeep),
        };
        foreach (var (from, to, terrain) in strips)
            foreach (var c in area.Cells.Where(c => c.x - area.minX >= from && c.x - area.minX <= to))
                map.terrainGrid.SetTerrain(c, terrain);
        var land = area.Cells.Where(c => c.x - area.minX <= 1).ToList();
        var shallow = area.Cells.Where(c => c.x - area.minX is >= 2 and <= 3).ToList();
        var water = area.Cells.Where(c => c.x - area.minX >= 4).ToList();
        ctx.Setup($"Developer painted terrain in {area}: land {land.Count} cells ({map.terrainGrid.TerrainAt(land[0]).defName}), " +
                  $"WaterShallow {shallow.Count} cells, WaterDeep/WaterMovingChestDeep/WaterOceanDeep {water.Count} cells");

        var designator = new Designator_ZoneAdd_Spearfishing();
        Find.Selector.ClearSelection();
        designator.DesignateMultiCell(land.Concat(shallow));
        int zonesAfterLand = Zones(map).Count;
        int zonedLandOrShallow = land.Concat(shallow).Count(c => map.zoneManager.ZoneAt(c) != null);
        var shallowReport = designator.CanDesignateCell(shallow[0]);
        var landReport = designator.CanDesignateCell(land[0]);

        Find.Selector.ClearSelection();
        designator.DesignateMultiCell(area.Cells);
        var zones = Zones(map);
        var zoneCells = zones.SelectMany(z => z.Cells).ToHashSet();
        int waterZoned = water.Count(zoneCells.Contains);
        int wrongZoned = land.Concat(shallow).Count(c => map.zoneManager.ZoneAt(c) != null);
        int dragAccepted = area.Cells.Count(c => designator.CanDesignateCell(c).Accepted);

        ctx.Begin("spearfishing.zone-swimmable-water")
            .Expect("zonesFromLandAndShallow", 0).Expect("landOrShallowCellsZoned", 0)
            .Expect("lakeRiverAndSeaCellsZoned", water.Count).Expect("zones", 1)
            .Observe("zonesFromLandAndShallow", zonesAfterLand).Observe("landOrShallowCellsZoned", wrongZoned)
            .Observe("lakeRiverAndSeaCellsZoned", waterZoned).Observe("zones", zones.Count)
            .Observe("zonedAfterFirstPaint", zonedLandOrShallow).Observe("cellsTheDragToolAccepts", dragAccepted)
            .Check(zonesAfterLand == 0 && zonedLandOrShallow == 0 && wrongZoned == 0 && waterZoned == water.Count && zones.Count == 1,
                "the zone tool accepted land or shallow water, or refused a swimmable lake, river or sea");

        string shallowReason = "Spearfishing_ZoneRefused_Shallow".Translate(), landReason = "Spearfishing_ZoneRefused_Land".Translate();
        ctx.Begin("spearfishing.zone-refuses-shallow-pond")
            .Expect("shallowAccepted", false).Expect("shallowReason", shallowReason).Expect("landReason", landReason)
            .Observe("shallowAccepted", shallowReport.Accepted).Observe("shallowReason", shallowReport.Reason ?? "none")
            .Observe("landReason", landReport.Reason ?? "none")
            .Check(!shallowReport.Accepted && shallowReport.Reason == shallowReason && landReport.Reason == landReason,
                "the zone tool did not refuse a WaterShallow pond with the shallow-water reason, or land with the land reason");

        ManagementInspectCase(ctx, zones.Count == 1 ? zones[0] : null);
        FishDownLimitCase(ctx, zones.Count == 1 ? zones[0] : null);

        if (zones.Count == 1)
        {
            ctx.Remember("zoneId", zones[0].ID.ToString(CultureInfo.InvariantCulture));
            ctx.Remember("zoneCells", zones[0].Cells.Count.ToString(CultureInfo.InvariantCulture));
            ctx.Remember("zoneLabel", zones[0].label);
        }
        ctx.Remember("areaX", area.minX.ToString(CultureInfo.InvariantCulture));
        ctx.Remember("areaZ", area.minZ.ToString(CultureInfo.InvariantCulture));
        yield return Wait.Reload();
    }

    // Ticket 06: with fish stock management on, the inspect panel adds the water's regrowth a day under the logistic rule and
    // a tooltip; with it off, neither. Flipping the setting leaves the stock alone. The water is held at a fifth full, where
    // the logistic and flat rules differ, and the setting and stock are put back afterwards. Fish recovery ticket 01: the zone's
    // sea column nearest the river is marked reef for the case, so the regrowth carries the reef boost and the tooltip adds the
    // base rate and the reef share; the marks are cleared afterwards.
    private static void ManagementInspectCase(BatchContext ctx, Zone_Spearfishing zone)
    {
        const string id = "spearfishing.zone-inspect-management";
        if (!Kit.Require(ctx, id, (zone != null && zone.FishCapacity > 0f, "the zone covers fishing water"), (SpearfishingMod.Settings != null, "the mod settings are loaded")))
            return;
        var map = ctx.Map;
        var model = MapComponent_FishStock.For(map);
        var floor = MapComponent_FishStock.Of(map);
        int body = model.BodyAt(map.cellIndices.CellToIndex(zone.Cells[0]));
        bool settingBefore = SpearfishingMod.Settings.fishStockManagement;
        float fractionBefore = model.StockFraction(body);
        int seaColumn = zone.Cells.Where(c => map.terrainGrid.TerrainAt(c) == TerrainDefOf.WaterOceanDeep).Select(c => c.x).DefaultIfEmpty(-1).Min();
        var reefCells = zone.Cells.Where(c => c.x == seaColumn).ToList();
        string inspectOn, inspectOff, tipOn, tipOff;
        float stockOn, stockOff, perDayOn, perDayOff, logistic, flat, basePerDay, share;
        try
        {
            foreach (var c in reefCells) floor.SetMark(c, FloorMark.Reef);
            share = model.ReefShare(body);
            model.SetStockFraction(body, 0.2f);
            logistic = model.RegrowthPerDay(body, RegrowthRule.Logistic);
            basePerDay = model.BaseRegrowthPerDay(body, RegrowthRule.Logistic);
            flat = model.RegrowthPerDay(body, RegrowthRule.Flat);
            SpearfishingMod.Settings.fishStockManagement = true;
            (inspectOn, tipOn, stockOn, perDayOn) = (zone.GetInspectString(), zone.RegrowthTooltip, zone.FishStock, zone.FishRegrowthPerDay);
            SpearfishingMod.Settings.fishStockManagement = false;
            (inspectOff, tipOff, stockOff, perDayOff) = (zone.GetInspectString(), zone.RegrowthTooltip, zone.FishStock, zone.FishRegrowthPerDay);
        }
        finally
        {
            SpearfishingMod.Settings.fishStockManagement = settingBefore;
            model.SetStockFraction(body, fractionBefore);
            foreach (var c in reefCells) floor.SetMark(c, FloorMark.Bare);
        }
        float shareAfter = model.ReefShare(body);
        ctx.Setup($"Developer marked {reefCells.Count} sea cells of the zone reef, held the zone's water at 0.2 of its {zone.FishCapacity:0} fish " +
                  "and switched fish stock management on, then off; then cleared the reef marks");
        string lineOn = "Spearfishing_ZoneFishRegrowth".Translate(logistic.ToString("0.#")).Resolve();
        // The regrowth line's words before its number, to find the line whatever number it shows.
        string lineStart = "Spearfishing_ZoneFishRegrowth".Translate("\u0001").Resolve().Split('\u0001')[0].Trim();
        string tip = "Spearfishing_ZoneFishRegrowthTip".Translate().Resolve() + "\n\n" +
                     "Spearfishing_ZoneFishRegrowthReefTip".Translate(basePerDay.ToString("0.#"), share.ToStringPercent()).Resolve();
        bool boosted = share > 0f && share < 1f && Kit.Near(logistic, basePerDay * (1f + share), 0.001f) && shareAfter == 0f;
        ctx.Begin(id)
            .Expect("inspectOnShowsRegrowth", lineOn).Expect("tooltipOn", tip).Expect("regrowthPerDayOn", logistic)
            .Expect("inspectOffShowsRegrowth", false).Expect("tooltipOff", "none").Expect("regrowthPerDayOff", flat)
            .Expect("stockUnchangedByFlip", true).Expect("reefBoost", "partial share; logistic = base x (1 + share); share 0 after clearing")
            .Observe("inspectOn", inspectOn.Replace("\n", " | ")).Observe("inspectOff", inspectOff.Replace("\n", " | "))
            .Observe("inspectOnShowsRegrowth", inspectOn.Contains(lineOn) ? lineOn : "missing").Observe("tooltipOn", tipOn ?? "none")
            .Observe("regrowthPerDayOn", perDayOn).Observe("inspectOffShowsRegrowth", inspectOff.Contains(lineStart))
            .Observe("tooltipOff", tipOff ?? "none").Observe("regrowthPerDayOff", perDayOff)
            .Observe("stockOn", stockOn).Observe("stockOff", stockOff).Observe("stockUnchangedByFlip", stockOn == stockOff)
            .Observe("reefBoost", $"{reefCells.Count} reef cells, share {share:0.000}, base {basePerDay:0.###}, boosted {logistic:0.###}, share after clearing {shareAfter:0.000}")
            .Check(inspectOn.Contains(lineOn) && tipOn == tip && Kit.Near(perDayOn, logistic, 0.001f) && logistic < flat && boosted &&
                   !inspectOff.Contains(lineStart) && tipOff == null && Kit.Near(perDayOff, flat, 0.001f) && stockOn == stockOff,
                "the inspect panel did not add the reef-boosted logistic regrowth and its tooltip breakdown with management on and drop them with it off, or the flip changed the stock");
    }

    // Ticket 07: two zones on one lake keep their own fish-down limits. With the lake at 45% and fish stock management on, the
    // zone at the default 50% is not worth a dive, so no diver sets out for it and a diver out there heads home (both read
    // WorthADive), while the zone lowered to 40% still is; the inspect panel shows each limit and says when the water is
    // below it. With management off both stop at the fixed quarter, so both are worth a dive. The lake is left at 45% and the
    // limits as set, for the reload case.
    private const float LimitLakeFraction = 0.45f, LoweredLimit = 0.4f;

    private static void FishDownLimitCase(BatchContext ctx, Zone_Spearfishing firstZone)
    {
        const string id = "spearfishing.zone-fish-down-limit";
        var map = ctx.Map;
        // A land border keeps the lake apart from the first strip's water.
        var area = Kit.Area(ctx, 12, 5);
        var lake = area.ContractedBy(1).Cells.ToList();
        foreach (var c in lake) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        int left = area.minX + 1;
        var restingCells = lake.Where(c => c.x - left <= 3).ToList();
        var famineCells = lake.Where(c => c.x - left >= 6).ToList();
        var designator = new Designator_ZoneAdd_Spearfishing();
        var before = Zones(map);
        Find.Selector.ClearSelection();
        designator.DesignateMultiCell(restingCells);
        var resting = Zones(map).FirstOrDefault(z => !before.Contains(z));
        Find.Selector.ClearSelection();
        designator.DesignateMultiCell(famineCells);
        var famine = Zones(map).FirstOrDefault(z => !before.Contains(z) && z != resting);
        Find.Selector.ClearSelection();
        ctx.Setup($"Developer painted a {lake.Count}-cell WaterOceanDeep lake inside a land border in {area} and zoned its west " +
                  $"{restingCells.Count} and east {famineCells.Count} cells as two zones, leaving the middle columns unzoned");
        var fishStock = MapComponent_FishStock.Of(map);
        int body = fishStock.BodyAt(lake[0]);
        if (!Kit.Require(ctx, id, (SpearfishingMod.Settings != null, "the mod settings are loaded"),
                (resting != null && famine != null && resting.Cells.Count == restingCells.Count && famine.Cells.Count == famineCells.Count, "the two zones cover their halves"),
                (body >= 0 && lake.All(c => fishStock.BodyAt(c) == body), "the lake is one body of water"),
                (firstZone == null || fishStock.BodyAt(firstZone.Cells[0]) != body, "the lake is apart from the first strip's water")))
            return;

        famine.FishDownLimit = LoweredLimit;
        fishStock.Stock.SetStockFraction(body, LimitLakeFraction);
        ctx.Setup($"Developer lowered the east zone's fish-down limit to {LoweredLimit:P0}, left the west zone's at the default, and set the lake to {LimitLakeFraction:P0}");
        bool settingBefore = SpearfishingMod.Settings.fishStockManagement;
        bool restingWorthOn, famineWorthOn, restingWorthOff, famineWorthOff;
        string restingInspectOn, famineInspectOn, restingInspectOff;
        try
        {
            SpearfishingMod.Settings.fishStockManagement = true;
            (restingWorthOn, famineWorthOn, restingInspectOn, famineInspectOn) = (resting.WorthADive, famine.WorthADive, resting.GetInspectString(), famine.GetInspectString());
            SpearfishingMod.Settings.fishStockManagement = false;
            (restingWorthOff, famineWorthOff, restingInspectOff) = (resting.WorthADive, famine.WorthADive, resting.GetInspectString());
        }
        finally
        {
            SpearfishingMod.Settings.fishStockManagement = settingBefore;
        }
        string restingLine = LimitLine(FishStockRules.DefaultFishDownLimit), famineLine = LimitLine(LoweredLimit);
        string below = "Spearfishing_ZoneBelowFishDownLimit".Translate().Resolve(), notWorth = "Spearfishing_ZoneNotWorthADive".Translate().Resolve();
        // The limit line's words before its number, to find the line whatever number it shows.
        string limitStart = "Spearfishing_ZoneFishDownLimit".Translate("\u0001").Resolve().Split('\u0001')[0].Trim();
        ctx.Begin(id)
            .Expect("restingLimit", 0.5f).Expect("famineLimit", LoweredLimit)
            .Expect("restingWorthADiveOn", false).Expect("famineWorthADiveOn", true)
            .Expect("restingInspectOn", $"{restingLine} | {below}").Expect("famineInspectOn", $"{famineLine}, no below-limit line")
            .Expect("restingWorthADiveOff", true).Expect("famineWorthADiveOff", true).Expect("restingInspectOffShowsLimit", false)
            .Observe("restingLimit", resting.FishDownLimit).Observe("famineLimit", famine.FishDownLimit)
            .Observe("lakeFraction", fishStock.Stock.StockFraction(body))
            .Observe("restingWorthADiveOn", restingWorthOn).Observe("famineWorthADiveOn", famineWorthOn)
            .Observe("restingInspectOnText", restingInspectOn.Replace("\n", " | ")).Observe("famineInspectOnText", famineInspectOn.Replace("\n", " | "))
            .Observe("restingInspectOffText", restingInspectOff.Replace("\n", " | "))
            .Observe("restingWorthADiveOff", restingWorthOff).Observe("famineWorthADiveOff", famineWorthOff)
            .Observe("restingInspectOffShowsLimit", restingInspectOff.Contains(limitStart))
            .Check(Kit.Near(resting.FishDownLimit, 0.5f, 0.0001f) && Kit.Near(famine.FishDownLimit, LoweredLimit, 0.0001f) &&
                   !restingWorthOn && famineWorthOn && restingInspectOn.Contains(restingLine) && restingInspectOn.Contains(below) &&
                   famineInspectOn.Contains(famineLine) && !famineInspectOn.Contains(below) &&
                   restingWorthOff && famineWorthOff && !restingInspectOff.Contains(limitStart) && !restingInspectOff.Contains(below) && !restingInspectOff.Contains(notWorth),
                "the two zones on one lake did not stop at their own fish-down limits with management on and the fixed quarter with it off, or the inspect text did not show it");
        ctx.Remember("restingZoneId", resting.ID.ToString(CultureInfo.InvariantCulture));
        ctx.Remember("famineZoneId", famine.ID.ToString(CultureInfo.InvariantCulture));
    }

    // After the reload each zone has its own limit back, and with management on they still stop apart on the same water.
    private static void FishDownLimitReloaded(BatchContext ctx)
    {
        const string id = "spearfishing.zone-fish-down-limit-reload";
        var zones = Zones(ctx.Map);
        var resting = zones.FirstOrDefault(z => z.ID.ToString(CultureInfo.InvariantCulture) == ctx.Recall("restingZoneId"));
        var famine = zones.FirstOrDefault(z => z.ID.ToString(CultureInfo.InvariantCulture) == ctx.Recall("famineZoneId"));
        if (!Kit.Require(ctx, id, (resting != null && famine != null, "both lake zones survived the reload"), (SpearfishingMod.Settings != null, "the mod settings are loaded")))
            return;
        bool settingBefore = SpearfishingMod.Settings.fishStockManagement;
        bool restingWorth, famineWorth;
        try
        {
            SpearfishingMod.Settings.fishStockManagement = true;
            (restingWorth, famineWorth) = (resting.WorthADive, famine.WorthADive);
        }
        finally
        {
            SpearfishingMod.Settings.fishStockManagement = settingBefore;
        }
        float fraction = resting.FishStockFraction;
        ctx.Begin(id)
            .Expect("restingLimit", 0.5f).Expect("famineLimit", LoweredLimit).Expect("lakeFraction", $">= {LimitLakeFraction:0.00} and < 0.50")
            .Expect("restingWorthADive", false).Expect("famineWorthADive", true)
            .Observe("restingLimit", resting.FishDownLimit).Observe("famineLimit", famine.FishDownLimit).Observe("lakeFraction", fraction)
            .Observe("restingWorthADive", restingWorth).Observe("famineWorthADive", famineWorth)
            // The lake may regrow a little in the hours the save and load take, never as far as the resting zone's limit.
            .Check(Kit.Near(resting.FishDownLimit, 0.5f, 0.0001f) && Kit.Near(famine.FishDownLimit, LoweredLimit, 0.0001f) &&
                   fraction >= LimitLakeFraction - 0.001f && fraction < 0.5f && !restingWorth && famineWorth,
                "a zone's fish-down limit was lost or shared across save and reload");
    }

    private static string LimitLine(float limit) => "Spearfishing_ZoneFishDownLimit".Translate(limit.ToStringPercent()).Resolve();

    private static void Reloaded(BatchContext ctx)
    {
        var zones = Zones(ctx.Map);
        var zone = zones.FirstOrDefault(z => z.ID.ToString(CultureInfo.InvariantCulture) == ctx.Recall("zoneId"));
        bool allSwimmable = zone != null && zone.Cells.All(c => WavesBridge.IsSwimmableFishingWater(ctx.Map, c));
        ctx.Begin("spearfishing.zone-reload")
            .Expect("zone", ctx.Recall("zoneLabel") ?? "not recorded").Expect("cells", ctx.Recall("zoneCells") ?? "not recorded")
            .Observe("zone", zone?.label ?? "missing").Observe("cells", zone?.Cells.Count ?? 0)
            .Observe("spearfishingZones", zones.Count).Observe("allCellsSwimmableFishingWater", allSwimmable)
            .Check(zone != null && zone.Cells.Count.ToString(CultureInfo.InvariantCulture) == ctx.Recall("zoneCells") && zone.label == ctx.Recall("zoneLabel"),
                "the spearfishing zone or its cells were lost across save and reload");
    }

    // The lake, river and sea strips (columns 4-11) are one body. Fished to half, landfill over column 9 leaves columns 4-8
    // (20 cells) and 10-11 (8 cells) as two bodies through the terrain-change patch, not a call from the test.
    private static void LandfillSplit(BatchContext ctx)
    {
        var map = ctx.Map;
        var fishStock = MapComponent_FishStock.Of(map);
        var zone = Zones(map).FirstOrDefault(z => z.ID.ToString(CultureInfo.InvariantCulture) == ctx.Recall("zoneId"));
        var origin = new IntVec3((int)ctx.RecallFloat("areaX"), 0, (int)ctx.RecallFloat("areaZ"));
        IntVec3 At(int x, int z) => origin + new IntVec3(x, 0, z);
        IntVec3 big = At(5, 0), small = At(11, 0);
        int before = fishStock.BodyAt(big);
        if (!Kit.Require(ctx, "spearfishing.zone-landfill-split-keeps-stock",
                (zone != null, "the zone survived the reload"),
                (before >= 0 && fishStock.BodyAt(small) == before, "the lake, river and sea strips are one body")))
            return;
        fishStock.Stock.SetStockFraction(before, 0.5f);
        for (int z = 0; z < Height; z++) map.terrainGrid.SetTerrain(At(9, z), TerrainDefOf.Soil);
        ctx.Setup($"Developer set the body's stock to half and laid soil over column 9 of {origin}");

        int bigBody = fishStock.BodyAt(big), smallBody = fishStock.BodyAt(small);
        float bigFraction = fishStock.StockFractionAt(big), smallFraction = fishStock.StockFractionAt(small);
        float smallBefore = fishStock.Stock.Stock(smallBody), bigBefore = fishStock.Stock.Stock(bigBody);
        float taken = zone.TakeCatch(small, 1f);
        float smallDrop = smallBefore - fishStock.Stock.Stock(smallBody), bigDrop = bigBefore - fishStock.Stock.Stock(bigBody);
        string F(float v) => v.ToString("0.000", CultureInfo.InvariantCulture);
        ctx.Begin("spearfishing.zone-landfill-split-keeps-stock")
            .Expect("twoBodies", true).Expect("bigHalfFraction", "0.500").Expect("smallHalfFraction", "0.500")
            .Expect("zoneShowsBigHalf", true).Expect("catchInSmallHalf", "1.000 from the small half, 0.000 from the big half")
            .Observe("twoBodies", bigBody >= 0 && smallBody >= 0 && bigBody != smallBody)
            .Observe("bigHalfFraction", F(bigFraction)).Observe("smallHalfFraction", F(smallFraction))
            .Observe("zoneShowsBigHalf", Kit.Near(zone.FishCapacity, fishStock.Stock.Capacity(bigBody), 0.001f))
            .Observe("catchInSmallHalf", $"{F(smallDrop)} from the small half, {F(bigDrop)} from the big half")
            .Check(bigBody >= 0 && smallBody >= 0 && bigBody != smallBody && Kit.Near(bigFraction, 0.5f, 0.001f) && Kit.Near(smallFraction, 0.5f, 0.001f)
                   && Kit.Near(zone.FishCapacity, fishStock.Stock.Capacity(bigBody), 0.001f) && Kit.Near(taken, 1f, 0.0001f) && Kit.Near(smallDrop, 1f, 0.0001f) && Kit.Near(bigDrop, 0f, 0.0001f),
                "landfill splitting fished water refilled a half, or the zone or the catch read the wrong half");
    }

    // Ticket 49: the zone tool and its "Expand zone" gizmo show the mod's fish-and-spear icon; "Shrink zone" and "Delete" keep
    // vanilla's. Screenshots of the selected zone's gizmo row and of the architect menu's Zone panel, for the author to review.
    private const string IconPath = "UI/Designators/Spearfishing_ZoneCreate";

    private static IEnumerable<Wait> IconCase(BatchContext ctx)
    {
        const string id = "spearfishing.zone-icon";
        var zone = Zones(ctx.Map).FirstOrDefault();
        var ours = ContentFinder<Texture2D>.Get(IconPath, reportFailure: false);
        if (!Kit.Require(ctx, id, (zone != null, "a spearfishing zone is on the map"), (ours != null, "the icon texture loaded")))
            yield break;
        var commands = zone.GetGizmos().OfType<Command>().ToList();
        var expand = commands.OfType<Designator_ZoneAdd_Spearfishing_Expand>().FirstOrDefault();
        var shrink = commands.OfType<Designator_ZoneDelete_Shrink>().FirstOrDefault();
        var others = commands.Where(c => c != expand).ToList();
        var tool = DefDatabase<DesignationCategoryDef>.AllDefs.SelectMany(d => d.AllResolvedDesignators)
            .FirstOrDefault(d => d.GetType() == typeof(Designator_ZoneAdd_Spearfishing));

        string dir = MapScreenshot.RunDir();
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        Find.Selector.ClearSelection();
        Find.Selector.Select(zone, playSound: false, forceDesignatorDeselect: false);
        yield return Wait.Frames(30);
        string gizmoShot = ReefBatch.Capture(dir, "zone-gizmos");
        for (int i = 0; i < 300 && !Written(gizmoShot); i++) yield return Wait.Frames(1);

        Find.Selector.ClearSelection();
        Find.MainTabsRoot.SetCurrentTab(MainButtonDefOf.Architect, playSound: false);
        yield return Wait.Frames(5);
        var architect = (MainTabWindow_Architect)MainButtonDefOf.Architect.TabWindow;
        var panels = (List<ArchitectCategoryTab>)AccessTools.Field(typeof(MainTabWindow_Architect), "desPanelsCached").GetValue(architect);
        architect.selectedDesPanel = panels?.FirstOrDefault(p => p.def == DesignationCategoryDefOf.Zone);
        yield return Wait.Frames(30);
        string menuShot = ReefBatch.Capture(dir, "zone-architect");
        for (int i = 0; i < 300 && !Written(menuShot); i++) yield return Wait.Frames(1);
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);

        ctx.Setup($"Screenshots of the selected zone's gizmos and of the architect menu's Zone panel: {gizmoShot}, {menuShot}"); // not translated
        ctx.Begin(id)
            .Expect("toolIcon", IconPath).Expect("expandIcon", IconPath).Expect("shrinkAndDelete", "vanilla icons")
            .Observe("toolIcon", tool?.icon?.name ?? "missing").Observe("expandIcon", expand?.icon?.name ?? "missing")
            .Observe("shrinkIcon", shrink?.icon?.name ?? "missing").Observe("otherGizmosWithIt", others.Count(c => c.icon == ours))
            .Check(tool?.icon == ours && expand?.icon == ours && shrink != null && shrink.icon != ours && others.All(c => c.icon != ours) &&
                   Written(gizmoShot) && Written(menuShot),
                "the zone tool or Expand gizmo does not show the fish-and-spear icon, a vanilla gizmo took it, or a screenshot was not written");
    }

    private static bool Written(string path) => File.Exists(path) && new FileInfo(path).Length > 0;

    private static List<Zone_Spearfishing> Zones(Map map) => map.zoneManager.AllZones.OfType<Zone_Spearfishing>().ToList();
}
