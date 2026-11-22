using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 03 and spec "Reef terrain": reef behaves as ocean water for Waves (swimmable, counted as sea), a
// pawn swims across it as across ocean, and a spearfishing zone painted on reef keeps its cells across save and load.
// Mechanical setup: the harness has no coastal quickstart, so the developer walls in a cleared area and paints a mirror-symmetric
// sea inside it, with a two-column beach of the area's own land at each end. Deep ocean (bottom lane) mirrors deep reef (top
// lane) across the middle row; shallow ocean (middle band, left) mirrors shallow reef (middle band, right) across the middle
// column. Every reef cell has an ocean twin at the same distance from land, and Waves must answer the same for both.
// Reef is a grid over vanilla ocean terrain (ADR 0008), so Waves sees ocean on every reef cell with no patch; the twins check that
// reef stays exactly as swimmable as bare ocean, shallow reef included (Waves' shore field decides that). The sea has at least 900
// cells because Waves treats a smaller enclosed sea as a calm pocket, which would not look like open ocean in the screenshots.
// The walls stop the crossing pawn walking around the water; the middle band stays deep until the crossings are done, so the
// pawn can't wade through shallows instead of swimming its lane.
// The batch also saves screenshots of the reef beside bare ocean for the art review: the deployed texture, then each candidate
// PNG in <evidence root>/reef-candidates (developer-provided, optional), swapped into the reef material in turn.
public class ReefBatch : Batch
{
    // Walls on the edge; beaches in columns 1-2 and Width-3..Width-2; sea in columns 3..Width-4, rows 1..Height-2.
    private const int Width = 40, Height = 30;
    private const int SeaMinX = 3, SeaMaxX = Width - 4, SeaMinZ = 1, SeaMaxZ = Height - 2;
    // Bottom lane rows 1-9, middle band rows 10-19, top lane rows 20-28; the middle band splits after column 19.
    private const int BandMinZ = 10, BandMaxZ = 19, OceanMaxX = 19;
    private const int OceanLaneZ = 5, ReefLaneZ = Height - 1 - OceanLaneZ;

    public override string Id => "spearfishing-reef";
    // The default 75-cell map has no open 40x30 rectangle beside the colony.
    public override int MapSize => 125;
    public override int SegmentCount => 2;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.reef-swim", Levels.Mechanical),
        new PlannedCase("spearfishing.reef-is-sea", Levels.Mechanical),
        new PlannedCase("spearfishing.reef-zone-reload", Levels.Mechanical),
        new PlannedCase("spearfishing.reef-catch-chance", Levels.Mechanical),
        new PlannedCase("spearfishing.reef-dive-spot-ranking", Levels.Mechanical),
    };

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        if (index == 1)
        {
            Reloaded(ctx);
            yield break;
        }

        var map = ctx.Map;
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; bridge: " +
                  $"underwater render queue {WavesBridge.UnderwaterRenderQueue?.ToString(CultureInfo.InvariantCulture) ?? "unavailable"}");
        var area = SeaArea(ctx);
        IntVec3 At(int x, int z) => new(area.minX + x, 0, area.minZ + z);
        int walls = 0;
        foreach (var c in area.EdgeCells)
        {
            Kit.Place(ctx, ThingDefOf.Wall, c, Rot4.North, ThingDefOf.Steel, quiet: true);
            walls++;
        }
        var sea = new List<IntVec3>();
        for (int x = SeaMinX; x <= SeaMaxX; x++)
            for (int z = SeaMinZ; z <= SeaMaxZ; z++)
                sea.Add(At(x, z));
        bool InBand(IntVec3 c) => c.z - area.minZ is >= BandMinZ and <= BandMaxZ;
        bool OceanSide(IntVec3 c) => InBand(c) ? c.x - area.minX <= OceanMaxX : c.z - area.minZ < BandMinZ;
        var reefGrid = MapComponent_FishStock.Of(map);
        foreach (var c in sea)
        {
            map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
            reefGrid.SetReef(c, !OceanSide(c));
        }
        ctx.Setup($"God-mode placed {walls} steel walls on the edge of {area}; developer painted {sea.Count} sea cells (columns {SeaMinX}-{SeaMaxX}, " +
                  $"rows {SeaMinZ}-{SeaMaxZ}) as WaterOceanDeep, bare in rows below {BandMinZ} and the middle band up to column {OceanMaxX}, " +
                  $"and marked reef in the reef grid in the rest; beaches of {map.terrainGrid.TerrainAt(At(1, 1)).defName} in columns 1-2 and {SeaMaxX + 1}-{Width - 2}");
        yield return Wait.Frames(30);

        // One drafted pawn crosses the deep ocean lane left to right, walks along the right beach, then crosses the mirrored deep
        // reef lane right to left. The lanes mirror each other, so the crossings should take about as long.
        var pawn = Kit.Worker(ctx, At(1, OceanLaneZ), WorkTypeDefOf.Hauling);
        pawn.drafter.Drafted = true;
        var oceanCrossing = Cross(pawn, At(Width - 2, OceanLaneZ), out var oceanCells);
        yield return oceanCrossing.Wait;
        var walk = Cross(pawn, At(Width - 2, ReefLaneZ), out _);
        yield return walk.Wait;
        var reefCrossing = Cross(pawn, At(1, ReefLaneZ), out var reefCells);
        yield return reefCrossing.Wait;
        int oceanTicks = oceanCrossing.End - oceanCrossing.Start, reefTicks = reefCrossing.End - reefCrossing.Start;
        int reefCellsSwum = reefCells.Count(c => reefGrid.IsReef(c) && map.terrainGrid.TerrainAt(c) == TerrainDefOf.WaterOceanDeep);
        float ratio = oceanTicks > 0 ? reefTicks / (float)oceanTicks : 0f;
        bool arrived = pawn.Position == At(1, ReefLaneZ) && !oceanCrossing.Wait.TimedOut && !reefCrossing.Wait.TimedOut;
        int laneCells = SeaMaxX - SeaMinX + 1;
        ctx.Begin("spearfishing.reef-swim").Subject(pawn)
            .Expect("arrived", true).Expect("deepReefCellsSwum", ">= " + (laneCells - 2)).Expect("reefToOceanTimeRatio", "0.9-1.1")
            .Observe("arrived", arrived).Observe("deepReefCellsSwum", reefCellsSwum).Observe("reefToOceanTimeRatio", ratio.ToString("0.00", CultureInfo.InvariantCulture))
            .Observe("oceanTicks", oceanTicks).Observe("reefTicks", reefTicks)
            .Observe("deepOceanCellsSwum", oceanCells.Count(c => map.terrainGrid.TerrainAt(c) == TerrainDefOf.WaterOceanDeep))
            .Check(arrived && reefCellsSwum >= laneCells - 2 && ratio is >= 0.9f and <= 1.1f, "the pawn did not swim across reef as it swims across ocean");
        pawn.drafter.Drafted = false;

        foreach (var c in sea.Where(InBand))
            map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanShallow);
        ctx.Setup($"Developer repainted the middle band (rows {BandMinZ}-{BandMaxZ}) as WaterOceanShallow; its reef beyond column {OceanMaxX} stays in the grid as shallow reef");
        // Waves builds its shore field when it draws the map, so let the repainted sections render before reading it.
        yield return Wait.Frames(30);

        var reef = sea.Where(reefGrid.IsReef).ToList();
        // Twin of a reef cell: deep reef mirrors across the middle row, shallow reef across the middle column.
        IntVec3 Twin(IntVec3 c) => InBand(c) ? At(Width - 1 - (c.x - area.minX), c.z - area.minZ) : At(c.x - area.minX, Height - 1 - (c.z - area.minZ));
        var shallowReef = reef.Where(c => map.terrainGrid.TerrainAt(c) == TerrainDefOf.WaterOceanShallow).ToList();
        var deepReef = reef.Where(c => map.terrainGrid.TerrainAt(c) == TerrainDefOf.WaterOceanDeep).ToList();
        int expectedReef = sea.Count(c => !OceanSide(c));
        int notSea = reef.Count(c => !WavesBridge.IsSea(map.terrainGrid.TerrainAt(c)));
        int differFromTwin = reef.Count(c => WavesBridge.IsSwimmableSea(map, c) != WavesBridge.IsSwimmableSea(map, Twin(c)));
        int twinsNotOcean = reef.Count(c => !map.terrainGrid.TerrainAt(Twin(c)).defName.StartsWith("WaterOcean") || reefGrid.IsReef(Twin(c)));
        int shallowSwimmable = shallowReef.Count(c => WavesBridge.IsSwimmableSea(map, c));
        int deepSwimmable = deepReef.Count(c => WavesBridge.IsSwimmableSea(map, c));
        int twinShallowSwimmable = shallowReef.Count(c => WavesBridge.IsSwimmableSea(map, Twin(c)));
        ctx.Begin("spearfishing.reef-is-sea")
            .Expect("reefCells", expectedReef).Expect("reefNotSea", 0).Expect("twinsNotOcean", 0)
            .Expect("reefDifferingFromOceanTwin", 0).Expect("deepReefSwimmable", deepReef.Count).Expect("shallowReefSwimmable", "> 0")
            .Observe("reefCells", reef.Count).Observe("reefNotSea", notSea).Observe("twinsNotOcean", twinsNotOcean)
            .Observe("reefDifferingFromOceanTwin", differFromTwin).Observe("deepReefSwimmable", deepSwimmable)
            .Observe("shallowReefSwimmable", shallowSwimmable).Observe("shallowOceanTwinsSwimmable", twinShallowSwimmable)
            .Observe("shallowReefCells", shallowReef.Count)
            .Check(reef.Count == expectedReef && notSea == 0 && twinsNotOcean == 0 && differFromTwin == 0 && deepSwimmable == deepReef.Count && shallowSwimmable > 0,
                "reef is not sea, or Waves treats a reef cell differently from its ocean twin");

        foreach (var wait in Screenshots(ctx, area)) yield return wait;

        var designator = new Designator_ZoneAdd_Spearfishing();
        Find.Selector.ClearSelection();
        designator.DesignateMultiCell(area.Cells);
        var zoneCells = Zones(map).SelectMany(z => z.Cells).ToHashSet();
        int swimmableReef = reef.Count(c => WavesBridge.IsSwimmableSea(map, c));
        int zonedReef = reef.Count(zoneCells.Contains);
        ctx.Remember("zoneCells", zoneCells.Count.ToString(CultureInfo.InvariantCulture));
        ctx.Remember("zonedReef", zonedReef.ToString(CultureInfo.InvariantCulture));
        ctx.Remember("swimmableReef", swimmableReef.ToString(CultureInfo.InvariantCulture));
        ctx.Remember("reefCells", string.Join(";", reef.Where(zoneCells.Contains).Select(c => c.x + "," + c.z)));

        var zone = Zones(map).OrderByDescending(z => z.Cells.Count).FirstOrDefault();
        CatchChanceByFloor(ctx, zone, deepReef.FirstOrFallback(zoneCells.Contains, IntVec3.Invalid), Twin, At(SeaMinX + 2, OceanLaneZ + 2));
        DiveSpotRanking(ctx, zone);
        yield return Wait.Reload();
    }

    // Fish-balance ticket 03: the catch roll's chance over deep reef, its bare twin and a deep cell briefly marked kelp, through
    // the calls a diver's catch roll makes (the stock fraction and floor factor at the cell into DiveRules.CatchChance). Skill 0
    // and dive power 1 keep the chance below the cap, so the floor factor shows whole. Marking kelp must not change the stock.
    private static void CatchChanceByFloor(BatchContext ctx, Zone_Spearfishing zone, IntVec3 reefCell, System.Func<IntVec3, IntVec3> twin, IntVec3 kelpCell)
    {
        var report = ctx.Begin("spearfishing.reef-catch-chance");
        var fish = MapComponent_FishStock.Of(ctx.Map);
        if (zone == null || !reefCell.IsValid || !zone.Cells.Contains(kelpCell) || fish.MarkAt(kelpCell) != FloorMark.Bare)
        {
            report.SetupFailed($"no spearfishing zone with deep reef and bare deep ocean (zone {zone?.Cells.Count ?? 0} cells, reef cell {reefCell}, kelp cell {kelpCell})");
            return;
        }
        IntVec3 bareCell = twin(reefCell);
        float Chance(IntVec3 c) => DiveRules.CatchChance(0, 1f, fish.StockFractionAt(c), 1f, fish.FloorFactorAt(c));
        float capacityBefore = zone.FishCapacity, stockBefore = zone.FishStock;
        fish.SetMark(kelpCell, FloorMark.KelpBrown);
        float kelp = Chance(kelpCell);
        float capacityKelp = zone.FishCapacity, stockKelp = zone.FishStock;
        fish.SetMark(kelpCell, FloorMark.Bare);
        float clearedKelp = Chance(kelpCell);
        float reef = Chance(reefCell), bare = Chance(bareCell);
        float ratio = bare > 0f ? reef / bare : 0f;
        ctx.Setup($"Developer marked deep ocean {kelpCell} as brown kelp for the reading, then cleared it; reef cell {reefCell}, bare twin {bareCell}");
        bool pass = Mathf.Approximately(ratio, FloorRules.DenseFloorFactor) && Mathf.Approximately(kelp, reef) &&
                    Mathf.Approximately(clearedKelp, bare) && bare > 0f &&
                    Mathf.Approximately(capacityKelp, capacityBefore) && Mathf.Approximately(stockKelp, stockBefore);
        report.Expect("reefToBareChanceRatio", FloorRules.DenseFloorFactor.ToString("0.00", CultureInfo.InvariantCulture))
            .Expect("kelpChance", "= reef").Expect("clearedKelpChance", "= bare")
            .Expect("zoneCapacityAndStockWithKelp", "unchanged")
            .Observe("reefToBareChanceRatio", ratio.ToString("0.00", CultureInfo.InvariantCulture))
            .Observe("chances", $"reef {reef:0.000}, kelp {kelp:0.000}, bare {bare:0.000}")
            .Observe("kelpChance", kelp.ToString("0.000", CultureInfo.InvariantCulture))
            .Observe("clearedKelpChance", clearedKelp.ToString("0.000", CultureInfo.InvariantCulture))
            .Observe("zoneCapacityAndStockWithKelp", $"capacity {capacityBefore:0.##} -> {capacityKelp:0.##}, stock {stockBefore:0.##} -> {stockKelp:0.##}")
            .Check(pass, "reef and kelp did not raise the catch chance alike by the floor factor, or kelp changed the zone's fish");
    }

    // Fish-balance ticket 03: divers' spot picking ranks its samples reef and kelp first, and the fit test (ticket 28) still
    // wins: with reef ruled out, every pick is bare floor. Picks go through the zone, as WorkGiver_Spearfish's do.
    private static void DiveSpotRanking(BatchContext ctx, Zone_Spearfishing zone)
    {
        var report = ctx.Begin("spearfishing.reef-dive-spot-ranking");
        var fish = MapComponent_FishStock.Of(ctx.Map);
        int zoneReef = zone?.Cells.Count(fish.IsReefOrKelp) ?? 0;
        if (zone == null || zoneReef == 0 || zoneReef == zone.Cells.Count)
        {
            report.SetupFailed($"no spearfishing zone over both reef and bare floor (zone {zone?.Cells.Count ?? 0} cells, {zoneReef} reef)");
            return;
        }
        const int Picks = 400;
        float zoneShare = zoneReef / (float)zone.Cells.Count;
        int reefPicks = 0, fitPicks = 0, reefWhenRuledOut = 0;
        for (int i = 0; i < Picks; i++)
        {
            if (fish.IsReefOrKelp(zone.PickDiveSpot())) reefPicks++;
            IntVec3 bare = zone.PickDiveSpot(c => !fish.IsReefOrKelp(c));
            if (!bare.IsValid) continue;
            fitPicks++;
            if (fish.IsReefOrKelp(bare)) reefWhenRuledOut++;
        }
        float pickShare = reefPicks / (float)Picks;
        // Eight samples all miss reef (1 - zoneShare)^8 of the time; without ranking reef would win zoneShare of the picks.
        float expected = 1f - Mathf.Pow(1f - zoneShare, 8);
        bool pass = pickShare >= expected - 0.05f && pickShare > zoneShare && reefWhenRuledOut == 0 && fitPicks > 0;
        report.Expect("reefShareOfPicks", $">= {expected - 0.05f:0.00} (ranked samples)").Expect("reefPicksWhenReefDoesNotFit", 0)
            .Expect("picksWhenReefDoesNotFit", "> 0")
            .Observe("reefShareOfPicks", pickShare.ToString("0.00", CultureInfo.InvariantCulture))
            .Observe("reefShareOfZone", $"{zoneShare:0.00} ({zoneReef} of {zone.Cells.Count} cells)")
            .Observe("reefPicksWhenReefDoesNotFit", reefWhenRuledOut).Observe("picksWhenReefDoesNotFit", $"{fitPicks} of {Picks}")
            .Check(pass, "divers did not prefer reef among their sampled spots, or picked reef the fit test ruled out");
    }

    private static void Reloaded(BatchContext ctx)
    {
        var map = ctx.Map;
        var zoneCells = Zones(map).SelectMany(z => z.Cells).ToHashSet();
        var reefZoned = (ctx.Recall("reefCells") ?? "").Split(';').Where(s => s.Length > 0)
            .Select(s => s.Split(',')).Select(p => new IntVec3(int.Parse(p[0], CultureInfo.InvariantCulture), 0, int.Parse(p[1], CultureInfo.InvariantCulture))).ToList();
        int stillReef = reefZoned.Count(MapComponent_FishStock.Of(map).IsReef);
        int stillZoned = reefZoned.Count(zoneCells.Contains);
        int before = int.Parse(ctx.Recall("zonedReef") ?? "-1", CultureInfo.InvariantCulture);
        ctx.Begin("spearfishing.reef-zone-reload")
            .Expect("zonedReefBeforeReload", ctx.Recall("swimmableReef") ?? "not recorded")
            .Expect("zoneCellsAfterReload", ctx.Recall("zoneCells") ?? "not recorded")
            .Expect("zonedReefStillReef", before).Expect("zonedReefStillZoned", before)
            .Observe("zonedReefBeforeReload", before).Observe("zoneCellsAfterReload", zoneCells.Count)
            .Observe("zonedReefStillReef", stillReef).Observe("zonedReefStillZoned", stillZoned)
            .Check(before > 0 && ctx.Recall("swimmableReef") == before.ToString(CultureInfo.InvariantCulture) &&
                   zoneCells.Count.ToString(CultureInfo.InvariantCulture) == ctx.Recall("zoneCells") && stillReef == before && stillZoned == before,
                "the zone tool refused swimmable reef, or the zone or the reef grid changed across save and reload");
    }

    // Kit.Area wants heavy-buildable ground throughout, which a 40x30 rectangle rarely has on the quickstart map. The whole area is
    // repainted here anyway, so this accepts any open, unroofed ground without buildings or pawns, removes plants and loose
    // things, and lays soil (walls and beaches need buildable ground) before the sea is painted.
    private static CellRect SeaArea(BatchContext ctx)
    {
        var map = ctx.Map;
        foreach (var anchor in GenRadial.RadialCellsAround(map.Center, GenRadial.MaxRadialPatternRadius - 1f, true))
        {
            var rect = new CellRect(anchor.x - Width / 2, anchor.z - Height / 2, Width, Height);
            if (!rect.Cells.All(c => c.InBounds(map) && !c.Fogged(map) && !c.Roofed(map) && c.GetEdifice(map) == null &&
                                     c.GetThingList(map).All(t => t.def.category is ThingCategory.Plant or ThingCategory.Item or ThingCategory.Filth))) continue;
            var removed = rect.Cells.SelectMany(c => c.GetThingList(map)).Distinct().ToList();
            string labels = string.Join(", ", removed.GroupBy(t => t.def.category).Select(g => g.Count() + " " + g.Key));
            foreach (var t in removed) t.Destroy();
            foreach (var c in rect) map.terrainGrid.SetTerrain(c, TerrainDefOf.Soil);
            ctx.Setup($"Layout area {rect}: developer removed {(removed.Count == 0 ? "nothing" : labels)} and laid Soil over it");
            TestCamera.Area(map, rect);
            return rect;
        }
        throw new SetupException($"no open {Width}x{Height} area near the map centre");
    }

    private sealed class Crossing
    {
        public UntilWait Wait;
        public int Start, End;
    }

    private static Crossing Cross(Pawn pawn, IntVec3 dest, out HashSet<IntVec3> visited)
    {
        var cells = new HashSet<IntVec3>();
        visited = cells;
        var crossing = new Crossing { Start = Find.TickManager.TicksGame };
        pawn.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, dest), JobTag.DraftedOrder);
        crossing.Wait = Wait.Until(() =>
        {
            if (pawn.Position != dest) return false;
            crossing.End = Find.TickManager.TicksGame;
            return true;
        }, 6000, () => cells.Add(pawn.Position));
        return crossing;
    }

    // Screenshots for the art review, saved in the run's evidence folder. Not a case: the user judges what they show.
    // The quickstart begins near dawn, so the batch first runs on to midday to light the water as a player usually sees it.
    private static IEnumerable<Wait> Screenshots(BatchContext ctx, CellRect area)
    {
        int hour = GenLocalDate.HourOfDay(ctx.Map);
        if (hour < 11) yield return Wait.Ticks((12 - hour) * GenDate.TicksPerHour);
        string dir = RunDir();
        var material = typeof(SectionLayer_Reef).GetField("material", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as Material;
        var shots = new List<string>();
        yield return Wait.Frames(30);
        shots.Add(Capture(dir, "reef-deployed"));
        yield return Wait.Frames(10);
        string candidates = Path.Combine(TestRunner.EvidenceRoot, "reef-candidates");
        if (material != null && Directory.Exists(candidates))
        {
            var deployed = material.mainTexture;
            foreach (var file in Directory.GetFiles(candidates, "*.png").OrderBy(f => f))
            {
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                texture.LoadImage(File.ReadAllBytes(file));
                texture.wrapMode = TextureWrapMode.Repeat;
                texture.Apply(true, false);
                material.mainTexture = texture;
                yield return Wait.Frames(10);
                shots.Add(Capture(dir, "reef-" + Path.GetFileNameWithoutExtension(file)));
                yield return Wait.Frames(10);
            }
            material.mainTexture = deployed;
        }
        ctx.Setup($"Screenshots of {area} at {GenLocalDate.HourOfDay(ctx.Map)}h: " + string.Join(", ", shots));
    }

    internal static string Capture(string dir, string name)
    {
        string path = Path.Combine(dir, name + ".png");
        ScreenCapture.CaptureScreenshot(path);
        return path;
    }

    // The active run's evidence folder (the runner writes it to active.txt), or the evidence root.
    internal static string RunDir()
    {
        string pointer = Path.Combine(TestRunner.EvidenceRoot, "active.txt");
        string dir = File.Exists(pointer) ? File.ReadAllText(pointer).Trim() : null;
        return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? dir : TestRunner.EvidenceRoot;
    }

    private static List<Zone_Spearfishing> Zones(Map map) => map.zoneManager.AllZones.OfType<Zone_Spearfishing>().ToList();
}
