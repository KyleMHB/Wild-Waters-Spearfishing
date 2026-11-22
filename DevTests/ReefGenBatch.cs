using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 11 and spec "Reef terrain" / "Fish stock module": a new coastal map gets reef patches in its coastal
// ocean, in a mix of good and poor stretches and not over the whole coast, at no noticeable generation cost; a zone over reef
// and an equal zone over bare ocean read the same fish stock, the sea's, shown in their inspect panels (fish balance ticket 01,
// ADR 0013: reef adds no fish); a map without reef (as from a save made before the mod) is left as it is on load and still
// fishes, at the same capacity.
// Setup: the harness quickstart tile is not coastal, so the batch settles a second player home on a coastal tile and generates
// a large (300x300) map there with the game's own map generator, timing the reef step with a developer-only Harmony patch.
// The capacity zones are 5x5 squares of deep water found on that map: deep water is swimmable by its def, so neither zone
// depends on Waves' shore field. For the existing-map case the developer clears that map's reef grid, which is what the map
// would hold had it been generated before the mod, then saves and reloads.
public class ReefGenBatch : Batch
{
    private const int GeneratedSize = 300, Square = 5, Block = 25;
    // Generation budget for the reef step on a large coastal map. A full map takes seconds; 100 ms is not noticeable.
    private const double BudgetMs = 100;

    public override string Id => "spearfishing-reefgen";
    public override int SegmentCount => 2;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.reefgen-coast", Levels.Mechanical),
        new PlannedCase("spearfishing.reefgen-cost", Levels.Mechanical),
        new PlannedCase("spearfishing.reef-zone-inspect", Levels.Mechanical),
        new PlannedCase("spearfishing.reef-existing-map", Levels.Mechanical),
        new PlannedCase("spearfishing.kelp-by-climate", Levels.Mechanical),
        new PlannedCase("spearfishing.kelp-catch-like-reef", Levels.Mechanical),
        new PlannedCase("spearfishing.reefgen-sea-reef-share", Levels.Mechanical),
    };

    // Fish recovery ticket 01: each generated map's sea body and its reef and kelp share, the boost its regrowth gets.
    private static readonly List<(string name, int size, int cells, int reef, int counted, float share)> seaShares = new();

    // Ticket 38's climate maps: smaller than the main map, as they only need a stretch of coast each.
    private const int ClimateSize = 200;

    private static readonly Stopwatch reefStep = new();
    private static int reefStepRuns;

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        if (index == 1)
        {
            if (ctx.Selected("spearfishing.reef-existing-map")) Reloaded(ctx);
            yield break;
        }

        var home = ctx.Map;
        // Seeded from the world, so a seed always tests the same coast; simulation randomness after the quickstart is not.
        PlanetTile tile;
        Rand.PushState(Find.World.info.Seed);
        try
        {
            tile = TileFinder.RandomSettlementTileFor(Faction.OfPlayer, true, t => Coastal(t) && Temperate(t));
            if (!tile.Valid) tile = TileFinder.RandomSettlementTileFor(Faction.OfPlayer, true, Coastal);
        }
        finally
        {
            Rand.PopState();
        }
        if (!tile.Valid) throw new SetupException("no coastal tile for a new settlement in the seeded world");
        var settlement = SettleUtility.AddNewHome(tile, Faction.OfPlayer);

        var harmony = new Harmony(Harness.Settings.HarmonyId + ".reefgen");
        harmony.Patch(AccessTools.Method(typeof(GenStep_Reef), nameof(GenStep_Reef.Generate)),
            prefix: new HarmonyMethod(typeof(ReefGenBatch), nameof(StartTiming)), postfix: new HarmonyMethod(typeof(ReefGenBatch), nameof(StopTiming)));
        reefStep.Reset();
        reefStepRuns = 0;
        var whole = Stopwatch.StartNew();
        Map map;
        try
        {
            map = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(GeneratedSize, 1, GeneratedSize), null);
        }
        finally
        {
            whole.Stop();
            harmony.UnpatchAll(harmony.Id);
        }
        var biome = Find.WorldGrid[tile].PrimaryBiome;
        ctx.Setup($"Settled a second player home on coastal tile {(int)tile} ({biome.defName}, coast {Find.World.CoastDirectionAt(tile)}) " +
                  $"and generated its {map.Size.x}x{map.Size.z} map with {map.generatorDef.defName}");
        yield return Wait.Frames(5);

        // Coastal ocean: ocean cells (bare or reef) within the reef step's shore band, by the same water-steps distance it uses.
        var step = (GenStep_Reef)DefDatabase<GenStepDef>.GetNamed("Spearfishing_Reef").genStep;
        var distance = ShoreDistance(map, step.maxShoreDistance);
        var coastal = new List<IntVec3>();
        int oceanCells = 0, reefCells = 0;
        foreach (var c in map.AllCells)
        {
            var def = map.terrainGrid.TerrainAt(c);
            bool reef = MapComponent_FishStock.Of(map).IsReef(c);
            if (def != TerrainDefOf.WaterOceanDeep && def != TerrainDefOf.WaterOceanShallow) continue;
            oceanCells++;
            if (reef) reefCells++;
            if (distance[map.cellIndices.CellToIndex(c)] > 0) coastal.Add(c);
        }
        int coastalReef = coastal.Count(MapComponent_FishStock.Of(map).IsReef);
        float share = coastal.Count > 0 ? coastalReef / (float)coastal.Count : 0f;
        int patches = Patches(map);
        // Good and poor stretches: 25x25 blocks of the map with at least 100 coastal ocean cells, by their reef share.
        var blocks = coastal.GroupBy(c => (c.x / Block, c.z / Block)).Where(g => g.Count() >= 100)
            .Select(g => (block: g.Key, share: g.Count(MapComponent_FishStock.Of(map).IsReef) / (float)g.Count())).ToList();
        int rich = blocks.Count(b => b.share >= 0.35f), poor = blocks.Count(b => b.share <= 0.1f);
        ctx.Begin("spearfishing.reefgen-coast")
            .Expect("coastalReefShare", "0.08-0.5").Expect("reefPatches", ">= 3").Expect("richBlocks", ">= 1").Expect("poorBlocks", ">= 1")
            .Expect("reefOutsideShoreBand", 0)
            .Observe("coastalReefShare", share.ToString("0.000", CultureInfo.InvariantCulture)).Observe("reefPatches", patches)
            .Observe("richBlocks", rich).Observe("poorBlocks", poor).Observe("reefOutsideShoreBand", reefCells - coastalReef)
            .Observe("coastalOceanCells", coastal.Count).Observe("coastalReefCells", coastalReef).Observe("oceanCells", oceanCells)
            .Observe("blocks", string.Join(" ", blocks.Select(b => $"{b.block.Item1},{b.block.Item2}={b.share.ToString("0.00", CultureInfo.InvariantCulture)}")))
            .Check(share is >= 0.08f and <= 0.5f && patches >= 3 && rich >= 1 && poor >= 1 && reefCells == coastalReef,
                "reef was missing, covered too much of the coast, came in one even spread or lay outside the coastal band");

        double ms = reefStep.Elapsed.TotalMilliseconds, wholeMs = whole.Elapsed.TotalMilliseconds;
        ctx.Begin("spearfishing.reefgen-cost")
            .Expect("reefStepRuns", 1).Expect("reefStepMs", "< " + BudgetMs.ToString(CultureInfo.InvariantCulture))
            .Observe("reefStepRuns", reefStepRuns).Observe("reefStepMs", ms.ToString("0.0", CultureInfo.InvariantCulture))
            .Observe("wholeMapGenerationMs", wholeMs.ToString("0", CultureInfo.InvariantCulture))
            .Observe("reefStepShareOfGeneration", (wholeMs > 0 ? ms / wholeMs : 0).ToString("0.0000", CultureInfo.InvariantCulture))
            .Check(reefStepRuns == 1 && ms < BudgetMs, "the reef step did not run once, or took a noticeable time");

        Current.Game.CurrentMap = map;
        // A --case run skips each part whose cases it leaves out; the runner reports those as not selected.
        if (ctx.Selected("spearfishing.reefgen-coast"))
            foreach (var wait in Screenshots(ctx, map, blocks.Count > 0 ? blocks.OrderByDescending(b => b.share).First().block : (0, 0))) yield return wait;

        // Equal zones over deep reef and deep bare ocean: the first 5x5 square of each that is all that terrain and swimmable.
        var reefSquare = FindSquare(map, TerrainDefOf.WaterOceanDeep, FloorMark.Reef);
        var bareSquare = FindSquare(map, TerrainDefOf.WaterOceanDeep, FloorMark.Bare, reefSquare);
        if (reefSquare == null || bareSquare == null)
        {
            ctx.Begin("spearfishing.reef-zone-inspect").SetupFailed(
                $"no {Square}x{Square} square of swimmable {(reefSquare == null ? "deep reef" : "deep ocean")} on the generated map");
        }
        else
        {
            var reefZone = MakeZone(map, reefSquare.Value);
            var bareZone = MakeZone(map, bareSquare.Value);
            string reefInspect = reefZone.GetInspectString(), bareInspect = bareZone.GetInspectString();
            // The inspect panel's stock line as the zone itself should word it, capacity included.
            static string StockLine(Zone_Spearfishing z) => "Spearfishing_ZoneFishStock".Translate(
                z.FishStockFraction.ToStringPercent(), z.FishStock.ToString("0"), z.FishCapacity.ToString("0")).Resolve();
            string reefLine = StockLine(reefZone), bareLine = StockLine(bareZone);
            bool shown = reefInspect.Contains(reefLine) && bareInspect.Contains(bareLine);
            ctx.Setup($"Developer made spearfishing zones of {Square * Square} cells on deep reef at {reefSquare.Value} and deep ocean at {bareSquare.Value}");
            // Ticket 39: since fish balance reef adds no fish, which FloorTests checks under dotnet test, so this case keeps only the
            // inspect panel (it was spearfishing.reef-zone-capacity, with a reef-to-bare capacity ratio).
            ctx.Begin("spearfishing.reef-zone-inspect")
                .Expect("reefCells", Square * Square).Expect("bareCells", Square * Square).Expect("inspectShowsStockAndCapacity", true)
                .Observe("reefCells", reefZone.Cells.Count).Observe("bareCells", bareZone.Cells.Count)
                .Observe("reefCapacity", reefZone.FishCapacity).Observe("bareCapacity", bareZone.FishCapacity)
                .Observe("inspectShowsStockAndCapacity", shown)
                .Observe("reefInspect", reefInspect.Replace("\n", " | ")).Observe("bareInspect", bareInspect.Replace("\n", " | "))
                .Check(reefZone.Cells.Count == Square * Square && bareZone.Cells.Count == Square * Square && bareZone.FishCapacity > 0f && shown,
                    "a reef or bare-ocean zone's inspect panel does not show its water's fish stock and capacity");
            ctx.Remember("reefZone", reefZone.ID.ToString(CultureInfo.InvariantCulture));
            ctx.Remember("bareZone", bareZone.ID.ToString(CultureInfo.InvariantCulture));
            ctx.Remember("bareCapacity", bareZone.FishCapacity.ToString("R", CultureInfo.InvariantCulture));
        }

        seaShares.Clear();
        SeaShare(map, "temperate");
        // The sea-share case measures every climate map, so it runs them all as kelp-by-climate does.
        if (ctx.Selected("spearfishing.reefgen-sea-reef-share") || ctx.Selected("spearfishing.kelp-by-climate") ||
            ctx.Selected("spearfishing.kelp-catch-like-reef"))
            foreach (var wait in Climates(ctx)) yield return wait;
        SeaShareCase(ctx);
        Current.Game.CurrentMap = map;
        CameraJumper.TryHideWorld();

        // A map from before the mod: an empty reef grid over the same ocean.
        int reverted = 0;
        foreach (var c in map.AllCells)
        {
            if (!MapComponent_FishStock.Of(map).IsReefOrKelp(c)) continue;
            MapComponent_FishStock.Of(map).SetMark(c, FloorMark.Bare);
            reverted++;
        }
        ctx.Setup($"Developer cleared {reverted} reef and kelp cells from the generated map's reef grid, as a map from before the mod");
        ctx.Remember("tile", ((int)tile).ToString(CultureInfo.InvariantCulture));
        ctx.Remember("reverted", reverted.ToString(CultureInfo.InvariantCulture));
        ctx.Remember("settlement", settlement.ID.ToString(CultureInfo.InvariantCulture));
        Current.Game.CurrentMap = home;
        if (ctx.Selected("spearfishing.reef-existing-map")) yield return Wait.Reload();
    }

    private static void Reloaded(BatchContext ctx)
    {
        int tileId = int.Parse(ctx.Recall("tile") ?? "-1", CultureInfo.InvariantCulture);
        var map = Find.Maps.FirstOrDefault(m => (int)m.Tile == tileId);
        int reef = map == null ? -1 : MapComponent_FishStock.Of(map).ReefCellCount + MapComponent_FishStock.Of(map).KelpCellCount;
        var zones = map == null ? new List<Zone_Spearfishing>() : map.zoneManager.AllZones.OfType<Zone_Spearfishing>().ToList();
        var reefZone = zones.FirstOrDefault(z => z.ID.ToString(CultureInfo.InvariantCulture) == ctx.Recall("reefZone"));
        var bareZone = zones.FirstOrDefault(z => z.ID.ToString(CultureInfo.InvariantCulture) == ctx.Recall("bareZone"));
        float bareBefore = ctx.RecallFloat("bareCapacity");
        // With every reef cell back to ocean, both zones lie on deep bare ocean of the same size.
        bool bareCapacity = reefZone != null && bareZone != null && bareZone.FishCapacity > 0f &&
                            UnityEngine.Mathf.Approximately(bareZone.FishCapacity, bareBefore) && UnityEngine.Mathf.Approximately(reefZone.FishCapacity, bareBefore);
        ctx.Begin("spearfishing.reef-existing-map")
            .Expect("generatedMapLoaded", true).Expect("reefAfterLoad", 0).Expect("bareZoneCapacity", bareBefore)
            .Expect("formerReefZoneCapacity", bareBefore).Expect("zonesWorthADive", true)
            .Observe("generatedMapLoaded", map != null).Observe("reefAfterLoad", reef)
            .Observe("bareZoneCapacity", bareZone?.FishCapacity ?? -1f).Observe("formerReefZoneCapacity", reefZone?.FishCapacity ?? -1f)
            .Observe("zonesWorthADive", reefZone != null && bareZone != null && reefZone.WorthADive && bareZone.WorthADive)
            .Observe("revertedReefCells", ctx.Recall("reverted"))
            .Check(map != null && reef == 0 && bareCapacity && reefZone.WorthADive && bareZone.WorthADive,
                "loading changed a map without reef, or its zones lost their bare-ocean capacity");
    }

    // Ticket 38: kelp by the map's average yearly temperature. Reef is placed at every temperature; brown kelp joins it under
    // oliveKelpFrom, olive kelp from there to noKelpFrom, and none above. The batch settles a coastal tile in each band, generates
    // its map, counts each mark, shows the coast (held at 1x for the clip in a recorded run), then removes the map again so the
    // reload stays as before. On the cold map, equal zones over kelp and reef take the same catches.
    private static IEnumerable<Wait> Climates(BatchContext ctx)
    {
        var step = GenStep_Reef.Settings;
        var bands = new (string name, FloorMark kelp, System.Func<float, bool> ideal, System.Func<float, bool> allowed)[]
        {
            ("cold", FloorMark.KelpBrown, t => t >= -5f && t <= step.oliveKelpFrom - 3f, t => t < step.oliveKelpFrom),
            ("mild", FloorMark.KelpOlive, t => t >= step.oliveKelpFrom + 1f && t <= step.noKelpFrom - 1f, t => t >= step.oliveKelpFrom && t < step.noKelpFrom),
            ("hot", FloorMark.Bare, t => t >= step.noKelpFrom + 2f, t => t >= step.noKelpFrom),
        };
        var report = ctx.Begin("spearfishing.kelp-by-climate")
            .Expect("cold", "reef > 0, brown kelp > 0, olive kelp 0")
            .Expect("mild", $"{step.oliveKelpFrom:0}-{step.noKelpFrom:0} C: reef > 0, olive kelp > 0, brown kelp 0")
            .Expect("hot", $">= {step.noKelpFrom:0} C: reef > 0, no kelp");
        bool pass = true;
        string failed = null;
        for (int b = 0; b < bands.Length; b++)
        {
            var band = bands[b];
            // Only the cold map serves kelp-catch-like-reef.
            if (!ctx.Selected("spearfishing.kelp-by-climate") && !ctx.Selected("spearfishing.reefgen-sea-reef-share") &&
                band.kelp != FloorMark.KelpBrown) continue;
            PlanetTile tile;
            Rand.PushState(Find.World.info.Seed ^ (0x4b31 + b));
            try
            {
                tile = TileFinder.RandomSettlementTileFor(Faction.OfPlayer, true, t => Coastal(t) && Gentle(t) && band.ideal(Find.WorldGrid[t].temperature));
                if (!tile.Valid) tile = TileFinder.RandomSettlementTileFor(Faction.OfPlayer, true, t => Coastal(t) && band.allowed(Find.WorldGrid[t].temperature));
            }
            finally
            {
                Rand.PopState();
            }
            if (!tile.Valid)
            {
                report.Observe(band.name, "no coastal tile in this band in the seeded world");
                pass = false;
                failed ??= $"no {band.name} coastal tile to test";
                continue;
            }
            var settlement = SettleUtility.AddNewHome(tile, Faction.OfPlayer);
            var map = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(ClimateSize, 1, ClimateSize), null);
            float temperature = Find.WorldGrid[tile].temperature;
            var floor = MapComponent_FishStock.Of(map);
            int reef = 0, brown = 0, olive = 0;
            foreach (var c in map.AllCells)
            {
                var mark = floor.MarkAt(c);
                if (mark == FloorMark.Reef) reef++;
                else if (mark == FloorMark.KelpBrown) brown++;
                else if (mark == FloorMark.KelpOlive) olive++;
            }
            bool ok = reef > 0 && band.kelp switch
            {
                FloorMark.KelpBrown => brown > 0 && olive == 0,
                FloorMark.KelpOlive => olive > 0 && brown == 0,
                _ => brown == 0 && olive == 0,
            };
            if (!ok) { pass = false; failed ??= $"the {band.name} map's floor marks did not match its temperature"; }
            report.Observe(band.name, $"tile {(int)tile} ({Find.WorldGrid[tile].PrimaryBiome.defName}) at " +
                                      $"{temperature.ToString("0.0", CultureInfo.InvariantCulture)} C: reef {reef}, brown kelp {brown}, olive kelp {olive}");
            ctx.Setup($"Settled a {band.name} coastal tile {(int)tile} ({temperature.ToString("0.0", CultureInfo.InvariantCulture)} C) and generated its {map.Size.x}x{map.Size.z} map");

            Current.Game.CurrentMap = map;
            // Removing the previous climate map left the world view open.
            CameraJumper.TryHideWorld();
            foreach (var wait in ShowCoast(ctx, map, band.name, band.kelp)) yield return wait;
            if (band.kelp == FloorMark.KelpBrown) CatchLikeReef(ctx, map);
            SeaShare(map, band.name);

            Current.Game.DeinitAndRemoveMap(map, false);
            settlement.Destroy();
        }
        report.Check(pass, failed ?? "");
    }

    // Shows the richest 22x22 stretch of that map's coast at midday, in a screenshot, and holds it for a recorded clip.
    private static IEnumerable<Wait> ShowCoast(BatchContext ctx, Map map, string name, FloorMark kelp)
    {
        int hour = GenLocalDate.HourOfDay(map);
        if (hour != 12) yield return Wait.Ticks((12 - hour + 24) % 24 * GenDate.TicksPerHour);
        map.fogGrid.ClearAllFog();
        var floor = MapComponent_FishStock.Of(map);
        // The window with the most kelp (or, on a reef-only map, reef), so the art fills the frame.
        FloorMark wanted = kelp == FloorMark.Bare ? FloorMark.Reef : kelp;
        const int Frame = 22;
        CellRect best = CellRect.CenteredOn(map.Center, Frame / 2);
        int bestScore = -1;
        for (int z = 0; z + Frame <= map.Size.z; z += 10)
            for (int x = 0; x + Frame <= map.Size.x; x += 10)
            {
                var rect = new CellRect(x, z, Frame, Frame);
                int score = 0;
                foreach (var c in rect)
                {
                    var mark = floor.MarkAt(c);
                    if (mark == wanted) score += 2;
                    else if (mark != FloorMark.Bare) score++;
                }
                if (score > bestScore) { bestScore = score; best = rect; }
            }
        TestCamera.Area(map, best);
        yield return Wait.Frames(60);
        string shot = ReefBatch.Capture(ReefBatch.RunDir(), "kelp-" + name);
        yield return Wait.Frames(10);
        if (GamePace.Recording) yield return GamePace.Watch(5, null);
        ctx.Setup($"Screenshot of the {name} map's coast {best} at {GenLocalDate.HourOfDay(map)}h: {shot}");
    }

    // Equal deep (or else shallow) 5x5 zones over kelp and reef take catches at their centre through the same calls a diver's
    // catch roll makes: the stock fraction and floor factor at the cell into DiveRules.CatchChance, then the zone's TakeCatch.
    private static void CatchLikeReef(BatchContext ctx, Map map)
    {
        CellRect? kelpSquare = null, reefSquare = null;
        foreach (var terrain in new[] { TerrainDefOf.WaterOceanDeep, TerrainDefOf.WaterOceanShallow })
        {
            kelpSquare = FindSquare(map, terrain, FloorMark.KelpBrown);
            reefSquare = kelpSquare == null ? null : FindSquare(map, terrain, FloorMark.Reef, kelpSquare);
            if (kelpSquare != null && reefSquare != null) break;
        }
        var report = ctx.Begin("spearfishing.kelp-catch-like-reef");
        if (kelpSquare == null || reefSquare == null)
        {
            report.SetupFailed($"no pair of equal {Square}x{Square} squares of swimmable kelp and reef on the cold map");
            return;
        }
        var kelpZone = MakeZone(map, kelpSquare.Value);
        var reefZone = MakeZone(map, reefSquare.Value);
        ctx.Setup($"Developer made spearfishing zones of {Square * Square} cells on kelp at {kelpSquare.Value} and reef at {reefSquare.Value}, " +
                  $"over {map.terrainGrid.TerrainAt(kelpSquare.Value.CenterCell).defName}");
        const int Rolls = 30;
        float kelpChanceSum = 0f, reefChanceSum = 0f, kelpTaken = 0f, reefTaken = 0f;
        int differing = 0;
        for (int i = 0; i < Rolls; i++)
        {
            var fish = MapComponent_FishStock.Of(map);
            float kelpChance = DiveRules.CatchChance(10, 1f, fish.StockFractionAt(kelpSquare.Value.CenterCell), 1f, fish.FloorFactorAt(kelpSquare.Value.CenterCell));
            float reefChance = DiveRules.CatchChance(10, 1f, fish.StockFractionAt(reefSquare.Value.CenterCell), 1f, fish.FloorFactorAt(reefSquare.Value.CenterCell));
            if (!UnityEngine.Mathf.Approximately(kelpChance, reefChance)) differing++;
            kelpChanceSum += kelpChance;
            reefChanceSum += reefChance;
            kelpTaken += kelpZone.TakeCatch(kelpSquare.Value.CenterCell);
            reefTaken += reefZone.TakeCatch(reefSquare.Value.CenterCell);
        }
        bool pass = differing == 0 && UnityEngine.Mathf.Approximately(kelpZone.FishCapacity, reefZone.FishCapacity) &&
                    UnityEngine.Mathf.Approximately(kelpTaken, reefTaken) && UnityEngine.Mathf.Approximately(kelpZone.FishStock, reefZone.FishStock) &&
                    kelpTaken > 0f;
        report.Expect("capacity", "kelp = reef").Expect("rollsWithDifferingChance", 0).Expect("fishTaken", "kelp = reef, > 0")
            .Expect("stockAfter", "kelp = reef")
            .Observe("capacity", $"kelp {kelpZone.FishCapacity:0.##}, reef {reefZone.FishCapacity:0.##}")
            .Observe("rollsWithDifferingChance", differing)
            .Observe("meanChance", $"kelp {kelpChanceSum / Rolls:0.000}, reef {reefChanceSum / Rolls:0.000}")
            .Observe("fishTaken", $"kelp {kelpTaken:0.##}, reef {reefTaken:0.##} over {Rolls} catches")
            .Observe("stockAfter", $"kelp {kelpZone.FishStock:0.##}, reef {reefZone.FishStock:0.##}")
            .Check(pass, "a zone over kelp held or gave fish differently from an equal zone over reef");
    }

    // The sea body (the body of fishing water holding the most ocean cells) of a newly generated map: its cells, the model's
    // reef and kelp count and share, and the same count made here from the floor marks as a cross-check.
    private static void SeaShare(Map map, string name)
    {
        var model = MapComponent_FishStock.For(map);
        var floor = MapComponent_FishStock.Of(map);
        var oceanPerBody = new Dictionary<int, int>();
        foreach (var c in map.AllCells)
        {
            var def = map.terrainGrid.TerrainAt(c);
            if (def != TerrainDefOf.WaterOceanDeep && def != TerrainDefOf.WaterOceanShallow) continue;
            int b = model.BodyAt(map.cellIndices.CellToIndex(c));
            if (b < 0) continue;
            oceanPerBody.TryGetValue(b, out int n);
            oceanPerBody[b] = n + 1;
        }
        if (oceanPerBody.Count == 0)
        {
            seaShares.Add((name, map.Size.x, 0, 0, 0, 0f));
            return;
        }
        int sea = oceanPerBody.OrderByDescending(kv => kv.Value).First().Key;
        int counted = map.AllCells.Count(c => model.BodyAt(map.cellIndices.CellToIndex(c)) == sea && floor.IsReefOrKelp(c));
        seaShares.Add((name, map.Size.x, model.CellCount(sea), model.ReefCellCount(sea), counted, model.ReefShare(sea)));
    }

    // Fish recovery ticket 01: the measured shares behind FishStockRules.TypicalReefShare. Each map's sea share is in 0..1 and
    // the model's count matches the floor marks; the peak a full 2400-fish sea regrows at that share is observed for the retune.
    private static void SeaShareCase(BatchContext ctx)
    {
        var report = ctx.Begin("spearfishing.reefgen-sea-reef-share")
            .Expect("maps", "4 (temperate 300, cold, mild, hot 200)").Expect("modelCountMatchesMarks", true)
            .Expect("meanShare", "near FishStockRules.TypicalReefShare, " + FishStockRules.TypicalReefShare.ToString("0.00", CultureInfo.InvariantCulture));
        bool counts = seaShares.Count == 4;
        foreach (var s in seaShares)
        {
            counts &= s.cells > 0 && s.reef == s.counted && s.share is > 0f and < 1f;
            float peak = FishStockRules.CapacityCap * FishStockRules.LogisticGrowthRate / 4f * (1f + s.share);
            report.Observe(s.name, $"{s.size}x{s.size} map: sea {s.cells} cells, reef and kelp {s.reef} (marks {s.counted}), " +
                                   $"share {s.share.ToString("0.000", CultureInfo.InvariantCulture)}, full-sea peak {peak.ToString("0.0", CultureInfo.InvariantCulture)} fish a day");
        }
        float mean = seaShares.Count > 0 ? seaShares.Average(s => s.share) : 0f;
        report.Observe("maps", seaShares.Count).Observe("modelCountMatchesMarks", counts)
            .Observe("meanShare", mean.ToString("0.000", CultureInfo.InvariantCulture))
            .Check(counts, "a generated map had no sea body, a share outside 0..1, or a reef count that did not match its floor marks");
    }

    private static bool Gentle(PlanetTile tile) => Find.WorldGrid[tile].hilliness is Hilliness.Flat or Hilliness.SmallHills;

    private static void StartTiming()
    {
        reefStepRuns++;
        reefStep.Start();
    }

    private static void StopTiming() => reefStep.Stop();

    private static bool Coastal(PlanetTile tile) => Find.World.CoastDirectionAt(tile).IsValid;

    private static bool Temperate(PlanetTile tile)
    {
        var t = Find.WorldGrid[tile];
        return t.PrimaryBiome == BiomeDefOf.TemperateForest && (t.hilliness == Hilliness.Flat || t.hilliness == Hilliness.SmallHills);
    }

    // Steps across ocean or reef to the nearest land, 1 next to land; 0 beyond maxDistance or for cells that are not sea.
    private static int[] ShoreDistance(Map map, int maxDistance)
    {
        var indices = map.cellIndices;
        var distance = new int[indices.NumGridCells];
        var queue = new Queue<IntVec3>();
        bool Sea(IntVec3 c) => WavesBridge.IsSea(map.terrainGrid.TerrainAt(c));
        foreach (var c in map.AllCells)
        {
            if (!Sea(c) || !GenAdj.CardinalDirections.Any(d => (c + d).InBounds(map) && !Sea(c + d))) continue;
            distance[indices.CellToIndex(c)] = 1;
            queue.Enqueue(c);
        }
        while (queue.Count > 0)
        {
            var c = queue.Dequeue();
            int next = distance[indices.CellToIndex(c)] + 1;
            if (next > maxDistance) continue;
            foreach (var d in GenAdj.CardinalDirections)
            {
                var n = c + d;
                if (!n.InBounds(map) || distance[indices.CellToIndex(n)] != 0 || !Sea(n)) continue;
                distance[indices.CellToIndex(n)] = next;
                queue.Enqueue(n);
            }
        }
        return distance;
    }

    // Separate reef patches: 4-connected groups of reef cells of at least 9 cells.
    private static int Patches(Map map)
    {
        var grid = MapComponent_FishStock.Of(map);
        var seen = new HashSet<IntVec3>();
        int patches = 0;
        foreach (var start in map.AllCells)
        {
            if (seen.Contains(start) || !grid.IsReef(start)) continue;
            int size = 0;
            var stack = new Stack<IntVec3>();
            stack.Push(start);
            seen.Add(start);
            while (stack.Count > 0)
            {
                var c = stack.Pop();
                size++;
                foreach (var d in GenAdj.CardinalDirections)
                {
                    var n = c + d;
                    if (n.InBounds(map) && !seen.Contains(n) && grid.IsReef(n) && seen.Add(n)) stack.Push(n);
                }
            }
            if (size >= 9) patches++;
        }
        return patches;
    }

    private static CellRect? FindSquare(Map map, TerrainDef terrain, FloorMark mark, CellRect? apart = null)
    {
        for (int z = 0; z + Square <= map.Size.z; z++)
            for (int x = 0; x + Square <= map.Size.x; x++)
            {
                var rect = new CellRect(x, z, Square, Square);
                if (apart != null && rect.ExpandedBy(1).Overlaps(apart.Value)) continue;
                if (rect.Cells.All(c => map.terrainGrid.TerrainAt(c) == terrain && MapComponent_FishStock.Of(map).MarkAt(c) == mark && WavesBridge.IsSwimmableSea(map, c) && map.zoneManager.ZoneAt(c) == null))
                    return rect;
            }
        return null;
    }

    private static Zone_Spearfishing MakeZone(Map map, CellRect rect)
    {
        var zone = new Zone_Spearfishing(map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        foreach (var c in rect) zone.AddCell(c);
        return zone;
    }

    // For the user's review of how reef lies along the coast: the richest 25x25 block and its surroundings, at
    // midday on that map (its longitude sets its local time).
    private static IEnumerable<Wait> Screenshots(BatchContext ctx, Map map, (int x, int z) richest)
    {
        int hour = GenLocalDate.HourOfDay(map);
        if (hour != 12) yield return Wait.Ticks((12 - hour + 24) % 24 * GenDate.TicksPerHour);
        // The new home has no colonists, so its whole map starts fogged.
        map.fogGrid.ClearAllFog();
        string dir = ReefBatch.RunDir();
        var shots = new List<string>();
        var close = CellRect.CenteredOn(new IntVec3(richest.x * Block + Block / 2, 0, richest.z * Block + Block / 2), 40).ClipInsideMap(map);
        foreach (var (name, rect) in new[] { ("reefgen-close", close) })
        {
            TestCamera.Area(map, rect);
            yield return Wait.Frames(60);
            shots.Add(ReefBatch.Capture(dir, name));
            yield return Wait.Frames(10);
        }
        ctx.Setup($"Developer cleared the generated map's fog; screenshots of its coast at {GenLocalDate.HourOfDay(map)}h: " + string.Join(", ", shots));
    }
}
