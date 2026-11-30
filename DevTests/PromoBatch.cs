using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorldDevTests;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace Spearfishing.DevTests;

// Ticket 31: the promo video's director. A showcase that films each shot of the story with --record, writing shots.json (when
// each shot starts and ends, with marks for the editor) and sounds.jsonl (every one-shot sound the game played, because the
// capture has no audio) into the run folder. tools/promo.py cuts the footage and builds the sound track from these.
// "spearfishing-promo" films every shot in one launch; "spearfishing-promo-<shot>" refilms one and "spearfishing-promo-shoals"
// refilms every shot with a shoal. Filmed under the "promo" mod set, which adds Odyssey (lakes), Living Waters and Endless Horizon.
//
// Shots play at normal game speed on generated maps: the sea shots on a coast, the freshwater shot on a lake with a river,
// and the wetsuit and urchin shots on a cold coast with brown kelp. Not a gameplay test: each case passes when its shot was
// filmed. Waves' test temperature holds the water at 20 C so cold never ends a trip (the wetsuit shot sets cold water), rest
// is held full and hypothermia cleared, the weather is held clear and each shot starts in daylight.
//
// Ticket 41 added the gallery video's shots after "gear": wetsuit, buoy, shark, hatchery, reef, urchins and predators. Each
// sets up from its feature's DevTests batch, on the generated maps instead of a painted area.
public sealed class PromoBatch : Batch
{
    public static readonly string[] AllShots = { "diver", "thinning", "freshwater", "snorkeler", "gear", "wetsuit", "buoy", "shark", "hatchery", "reef", "urchins", "predators",
        "seafloor", "shoal", "edge", "balance" };
    // The gallery cut's shots (ticket 46, round 2), which "spearfishing-promo" films in one launch: the diver (with the title's
    // zoom-in from past the map edge), freshwater, snorkeler, gear and shark, then the visuals section (the sea floor's reef and
    // kelp, a shoal, the sea past the map edge) and the balance section (a zone with its inspect pane). The rest of AllShots
    // still film on their own (spearfishing-promo-<shot>).
    public static readonly string[] GalleryShots = { "diver", "freshwater", "snorkeler", "gear", "shark", "seafloor", "shoal", "edge", "balance" };

    // Shots on the cold kelp coast; freshwater, surf and the surf clip have maps of their own, and every other shot is on
    // the temperate coast.
    private static readonly string[] ColdShots = { "kelp", "wetsuit", "urchins", "seafloor" };
    private static bool OnSea(string shot) => shot is not ("freshwater" or "surf" or SurfClipShot) && !ColdShots.Contains(shot); // not translated
    // Sea shots that take a scene of their own along the coast (the shark shot finds deep ocean instead).
    private static bool TakesSeaSpot(string shot) => OnSea(shot) && shot is not ("shark" or "edge"); // not translated

    // Game ticks per real second while filming: normal speed, which the edit keeps.
    private const double TicksPerSecond = 60;
    private const float WarmWater = 20f;
    private const int GeneratedSize = 150;
    private const int ZoneRadius = 6;
    // The share of the frame's width and height the gallery cut keeps (tools/promo.py's CROP): 1920x1080 out of the native
    // 2560x1440 capture, so the subject shows a third larger than at the game's closest zoom (ticket 46).
    private const float PromoCrop = 0.75f;

    // The shots that show a shoal, refilmed together in one launch whenever shoal motion changes ("spearfishing-promo-shoals").
    public static readonly string[] ShoalShots = { "diver", "thinning", "freshwater", "snorkeler" };

    private readonly string name;
    private readonly string[] shots;

    public PromoBatch() : this(null, GalleryShots) { }

    public PromoBatch(string shot) : this(shot, new[] { shot }) { }

    public PromoBatch(string name, string[] shots)
    {
        this.name = name;
        this.shots = shots;
    }

    private string[] Shots => shots;

    public override string Id => name == null ? "spearfishing-promo" : "spearfishing-promo-" + name; // not translated
    public override bool IsShowcase => true;
    public override int MapSize => 200;
    public override TimeSpan WallLimit => TimeSpan.FromMinutes(Math.Max(15, 9 * shots.Length));
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan => Shots.Select(s => new PlannedCase(CaseId(s), Levels.Diagnostic)).ToList();

    private static string CaseId(string s) => "spearfishing.promo-" + s; // not translated

    // Soft surf ticket 05's before/after clip for Discord: only the ocean, filmed twice with one scripted camera move.
    public const string SurfClipShot = "surf-clip"; // not translated

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    // One filmed shot, in the game's QPC seconds (the recorder's video origin is on the same clock).
    private sealed class Shot
    {
        public string Name;
        public double Start, End;
        public int Ticks;
        public double FilmedSeconds;
        // Whether soft surf was drawing when the shot started counting (Settle).
        public bool SoftSurfApplied;
        // A gallery shot: soft surf must draw on every frame Film plays, not only when the shot starts (ticket 46, round 2).
        public bool NeedsSoftSurf;
        public readonly List<(string name, double t)> Marks = new();
        public string Problem;
        public void Mark(string name) { if (!Has(name)) Marks.Add((name, Now())); }
        public bool Has(string name) => Marks.Any(m => m.name == name);
        public double TicksPerRealSecond => FilmedSeconds > 0 ? Ticks / FilmedSeconds : 0;
    }

    // Natural water for one scene: the cells to zone and a dry shore cell to start from.
    private sealed class Spot
    {
        public Map Map;
        public IntVec3 Shore;
        // The water cell the scene was found around.
        public IntVec3 Anchor;
        public List<IntVec3> Water;
        public CellRect Bounds => CellRect.FromLimits(Math.Min(Shore.x, Water.Min(c => c.x)), Math.Min(Shore.z, Water.Min(c => c.z)),
            Math.Max(Shore.x, Water.Max(c => c.x)), Math.Max(Shore.z, Water.Max(c => c.z)));
    }

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var home = ctx.Map;
        var filmed = new List<Shot>();
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked); // not translated
            yield break;
        }
        bool fresh = Shots.Contains("freshwater"), sea = Shots.Any(OnSea), cold = Shots.Any(ColdShots.Contains); // not translated
        if (fresh && (!ModsConfig.IsActive("patrickschwarzer.rivers") || !ModsConfig.OdysseyActive)) // not translated
        {
            Kit.SkipRemaining(ctx, this, "the freshwater shot needs Living Waters and Odyssey loaded (--mods promo)", CoverageReasons.Blocked); // not translated
            yield break;
        }
        Kit.RemoveStartingColonists(ctx);
        var harmony = new Harmony(Harness.Settings.HarmonyId + ".promo"); // not translated
        string dir = MapScreenshot.RunDir();
        // The zone overlay (green fill, white edge) spoils the footage; the zones still exist, they just aren't drawn.
        bool showZones = Find.PlaySettings.showZones;
        var settings = SpearfishingMod.Settings;
        bool managementBefore = settings.fishStockManagement, urchinsBefore = settings.urchinEvents, predatorsBefore = settings.invasivePredatorEvents;
        Map clipMap = null;
        Dictionary<IntVec3, FloorMark> clipMarks = null;
        try
        {
            Find.PlaySettings.showZones = false;
            TestTemperature.SetValue(null, WarmWater);
            // The hatchery, artificial reef and both threats need fish stock management and their switches on.
            ManagementGate.Set(true);
            ThreatEvents.Set(ThreatKind.Urchins, true);
            ThreatEvents.Set(ThreatKind.InvasivePredators, true);
            SoundLog.Start(Path.Combine(dir, "sounds.jsonl"));
            harmony.Patch(AccessTools.Method(typeof(SampleOneShot), nameof(SampleOneShot.TryMakeAndPlay)),
                postfix: new HarmonyMethod(typeof(SoundLog), nameof(SoundLog.Postfix)));
            harmony.Patch(AccessTools.Method(typeof(Map), nameof(Map.MapUpdate)),
                prefix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Prefix)),
                postfix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Postfix)));
            ctx.Setup($"Developer set Waves' test temperature (the water) to {WarmWater:0.#} C, started the sound log and drew maps at normal speed"); // not translated

            Map seaMap = null, freshMap = null;
            var seaSpots = new List<Spot>();
            Spot lake = null, river = null, deep = null;
            if (sea)
            {
                seaMap = Generate(ctx, CoastTile(), "coastal"); // not translated
                // Waves builds its shore field when the map is drawn; shallow sea is swimmable only after that.
                yield return Wait.Frames(10);
                // The diver's scene sits nearer the shore, in shallower water, so its catches show (ticket 46, round 2).
                seaSpots = SeaSpots(ctx, seaMap, Math.Max(1, Shots.Count(TakesSeaSpot)), shallowFirst: Shots.FirstOrDefault(TakesSeaSpot) == "diver"); // not translated
                if (seaSpots.Count == 0) throw new SetupException("no swimmable sea near the shore on the coastal map"); // not translated
                if (Shots.Contains("shark")) deep = DeepSpot(ctx, seaMap); // not translated
            }
            if (fresh)
            {
                freshMap = Generate(ctx, FreshwaterTile(true), "lake"); // not translated
                yield return Wait.Frames(10);
                (lake, river) = FreshSpots(ctx, freshMap);
                if (river == null)
                {
                    // The seeded world may have no lake tile with a river, so the river scene gets a map of its own.
                    var riverMap = Generate(ctx, FreshwaterTile(false), "river"); // not translated
                    yield return Wait.Frames(10);
                    river = FreshSpots(ctx, riverMap).river;
                }
            }
            Map kelpMap = null;
            Spot kelp = null;
            CellRect kelpFrame = default;
            if (cold)
            {
                kelpMap = Generate(ctx, ColdCoastTile(), "cold coastal"); // not translated
                kelpMap.fogGrid.ClearAllFog();
                yield return Wait.Frames(10);
                kelp = KelpSpot(ctx, kelpMap, out kelpFrame);
            }
            Map surfMap = null;
            Spot surf = null;
            CellRect surfFrame = default;
            if (Shots.Contains("surf")) // not translated
            {
                surfMap = Generate(ctx, CoastTile(), "coastal surf"); // not translated
                surfMap.fogGrid.ClearAllFog();
                yield return Wait.Frames(10);
                surf = KelpSpot(ctx, surfMap, out surfFrame, m => m != FloorMark.Bare);
                // SPEAR_SURF_STAY=1 with --keep-open: leave the game on the surf map with soft surf on, to look at by hand.
                if (Environment.GetEnvironmentVariable("SPEAR_SURF_STAY") == "1") stayOnSurf = (surfMap, surfFrame.CenterCell); // not translated
            }
            SurfClipPlan clipPlan = null;
            if (Shots.Contains(SurfClipShot))
            {
                // The clock moves to midsummer's golden hour before the map is made, so it is generated in summer.
                var tile = ClipCoastTile(ctx);
                if (tile.Valid) JumpTo(ctx, tile, AfternoonTick(tile, MidsummerDay(tile), GoldenGlow), "golden"); // not translated
                clipMap = Generate(ctx, tile, "cold coastal clip", SurfClipMapSize); // not translated
                clipMap.fogGrid.ClearAllFog();
                yield return Wait.Frames(10);
                // Planned on the natural floor, so the pan runs over reef and kelp; each pass then sets the floor it shows.
                clipMarks = FloorMarks(clipMap);
                clipPlan = PlanSurfClip(ctx, clipMap, clipMarks);
            }
            if (RunRecording.Enabled)
            {
                RunRecording.Ready();
                yield return Wait.Recorder();
            }

            int next = 0;
            foreach (string name in Shots)
            {
                var s = new Shot { Name = name };
                Current.Game.CurrentMap = name switch { "freshwater" => freshMap, "surf" => surfMap, SurfClipShot => clipMap, _ when ColdShots.Contains(name) => kelpMap, _ => seaMap }; // not translated
                // Ticket 46: the gallery shots are filmed with soft surf (a session override, cleared in finally) and cropped
                // by tools/promo.py to the middle PromoCrop of the frame, so the subject is larger than at the closest zoom. The
                // surf shots set soft surf themselves and keep the whole frame.
                bool gallery = AllShots.Contains(name);
                PromoCamera.CropShare = gallery ? PromoCrop : 1f;
                if (gallery) SoftSurf.SetForSession(true);
                s.NeedsSoftSurf = gallery;
                // The clip sets its own date and hour; Prepare would move it to the next morning.
                if (name != SurfClipShot) Prepare(ctx);
                var spot = TakesSeaSpot(name) ? seaSpots[next++ % seaSpots.Count] : null;
                IEnumerable<Wait> waits = name switch
                {
                    "diver" => Diver(ctx, s, spot),
                    "thinning" => Thinning(ctx, s, spot),
                    "freshwater" => Freshwater(ctx, s, lake, river),
                    "snorkeler" => Snorkeler(ctx, s, spot),
                    "kelp" => Kelp(ctx, s, kelp, kelpFrame), // not translated
                    "wetsuit" => Wetsuit(ctx, s, kelp), // not translated
                    "buoy" => BuoyShot(ctx, s, spot), // not translated
                    "shark" => Shark(ctx, s, deep), // not translated
                    "hatchery" => HatcheryShot(ctx, s, spot), // not translated
                    "reef" => Reef(ctx, s, spot), // not translated
                    "urchins" => Urchins(ctx, s, kelp), // not translated
                    "predators" => Predators(ctx, s, spot), // not translated
                    "seafloor" => Seafloor(ctx, s, kelpFrame), // not translated
                    "shoal" => Shoal(ctx, s, spot), // not translated
                    "edge" => Edge(ctx, s), // not translated
                    "balance" => Balance(ctx, s, spot), // not translated
                    "surf" => Surf(ctx, s, surf, surfFrame), // not translated
                    SurfClipShot => SurfClip(ctx, s, clipPlan),
                    "stringer" => Stringer(ctx, s, spot), // not translated
                    _ => Gear(ctx, s, spot),
                };
                foreach (var w in waits) yield return w;
                s.End = Now();
                PromoCamera.Stop();
                SharkBatch.Active = false;
                SharkEncounter.ForcedChance = 0f;
                TestTemperature.SetValue(null, WarmWater);
                if (gallery && !s.SoftSurfApplied && s.Problem == null) s.Problem = "soft surf was not drawing when the shot started"; // not translated
                filmed.Add(s);
                var shotMap = Find.CurrentMap;
                ctx.Begin(CaseId(name))
                    .Expect("filmed", true)
                    .Observe("filmed", s.Problem == null).Observe("seconds", (s.End - s.Start).ToString("0.0", CultureInfo.InvariantCulture))
                    .Observe("softSurf", s.SoftSurfApplied).Observe("horizonEdge", HorizonBridge.EdgeActive(shotMap))
                    .Observe("horizonRing", HorizonBridge.RingWidth(shotMap)).Observe("cameraSize", Find.CameraDriver.RootSize.ToString("0.#", CultureInfo.InvariantCulture))
                    .Observe("ticksPerRealSecond", s.TicksPerRealSecond.ToString("0.0", CultureInfo.InvariantCulture))
                    .Observe("marks", string.Join(", ", s.Marks.Select(m => m.name)))
                    .Check(s.Problem == null, "the shot was not filmed: " + s.Problem); // not translated
            }
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            SoundLog.Stop();
            TestTemperature.SetValue(null, null);
            SharkBatch.Active = false;
            SharkEncounter.ForcedChance = 0f;
            ManagementGate.Set(managementBefore);
            ThreatEvents.Set(ThreatKind.Urchins, urchinsBefore);
            ThreatEvents.Set(ThreatKind.InvasivePredators, predatorsBefore);
            Find.PlaySettings.showZones = showZones;
            PromoCamera.Stop();
            PromoCamera.CropShare = 1f;
            SoftSurf.SetForSession(null);
            // The clip leaves its map's reef and kelp as generated, even if a pass stopped with them cleared.
            if (clipMap is { Disposed: false } && clipMarks != null) SetClipFloor(ctx, clipMap, clipMarks, bare: false);
            StringerDraw.DrawnHook = null;
            if (stayOnSurf.map is { Disposed: false })
            {
                Current.Game.CurrentMap = stayOnSurf.map;
                Find.CameraDriver.JumpToCurrentMapLoc(stayOnSurf.at);
                SoftSurf.SetForSession(true);
            }
            else if (home is { Disposed: false }) Current.Game.CurrentMap = home;
            WriteShots(Path.Combine(dir, "shots.json"), filmed);
            ctx.Setup($"Developer cleared Waves' test temperature, stopped the sound log and wrote {filmed.Count} shot(s) to shots.json"); // not translated
        }
    }

    // A temperate coastal tile, as the performance batch picks one, seeded by the world.
    private static PlanetTile CoastTile()
    {
        Rand.PushState(Find.World.info.Seed);
        try
        {
            var tile = TileFinder.RandomSettlementTileFor(Faction.OfPlayer, true, t => Find.World.CoastDirectionAt(t).IsValid &&
                Find.WorldGrid[t].PrimaryBiome == BiomeDefOf.TemperateForest);
            return tile.Valid ? tile : TileFinder.RandomSettlementTileFor(Faction.OfPlayer, true, t => Find.World.CoastDirectionAt(t).IsValid);
        }
        finally
        {
            Rand.PopState();
        }
    }

    // A gentle cold coastal tile, where the reef step lays brown kelp (ticket 38), picked as the reef generation batch picks its
    // cold map, so the shot shows the same coast.
    private static PlanetTile ColdCoastTile()
    {
        var step = GenStep_Reef.Settings;
        bool Coast(PlanetTile t) => Find.World.CoastDirectionAt(t).IsValid;
        Rand.PushState(Find.World.info.Seed ^ 0x4b31);
        try
        {
            var tile = TileFinder.RandomSettlementTileFor(Faction.OfPlayer, true, t => Coast(t) &&
                Find.WorldGrid[t].hilliness is Hilliness.Flat or Hilliness.SmallHills &&
                Find.WorldGrid[t].temperature >= -5f && Find.WorldGrid[t].temperature <= step.oliveKelpFrom - 3f);
            return tile.Valid ? tile : TileFinder.RandomSettlementTileFor(Faction.OfPlayer, true, t => Coast(t) && Find.WorldGrid[t].temperature < step.oliveKelpFrom);
        }
        finally
        {
            Rand.PopState();
        }
    }

    // The 16:9 stretch of coast with the most brown kelp, and a zone of swimmable kelp water at its heart with the nearest dry
    // ground as the diver's start. The spot is null when the frame has no swimmable kelp.
    private static Spot KelpSpot(BatchContext ctx, Map map, out CellRect frame, Func<FloorMark, bool> marks = null)
    {
        var floor = MapComponent_FishStock.Of(map);
        marks ??= m => m == FloorMark.KelpBrown;
        bool Kelp(IntVec3 c) => marks(floor.MarkAt(c));
        bool Fish(IntVec3 c) => WavesBridge.IsSwimmableFishingWater(map, c) && WavesBridge.IsSea(c.GetTerrain(map));
        const int Width = 36, Height = 20;
        frame = CellRect.CenteredOn(map.Center, Width / 2, Height / 2);
        int best = -1;
        for (int z = 0; z + Height <= map.Size.z; z += 4)
            for (int x = 0; x + Width <= map.Size.x; x += 4)
            {
                var rect = new CellRect(x, z, Width, Height);
                int score = rect.Cells.Count(Kelp);
                if (score > best) { best = score; frame = rect; }
            }
        var centre = frame.CenterCell;
        var framed = frame;
        var anchor = framed.Cells.Where(c => Kelp(c) && Fish(c) && !c.InNoZoneEdgeArea(map)).OrderBy(c => c.DistanceToSquared(centre)).FirstOrDefault();
        Spot spot = null;
        if (anchor.IsValid && anchor != default)
        {
            var cells = GenRadial.RadialCellsAround(anchor, ZoneRadius, true).Where(c => c.InBounds(map) && !c.InNoZoneEdgeArea(map) && Fish(c)).ToList();
            var shore = GenRadial.RadialCellsAround(anchor, 50f, false).FirstOrDefault(c => c.InBounds(map) && c.Standable(map) && !c.GetTerrain(map).IsWater);
            if (cells.Count >= 6 && shore.IsValid && shore != default) spot = new Spot { Map = map, Shore = shore, Anchor = anchor, Water = cells };
        }
        ctx.Setup($"Developer framed the coast's richest {Width}x{Height} stretch of brown kelp {frame} ({best} kelp cells); " +
                  (spot == null ? "no swimmable kelp to zone" : $"zone of {spot.Water.Count} cells round {anchor}, shore {spot.Shore}")); // not translated
        return spot;
    }

    // A warm, open-air tile with Odyssey's lake landmark (or, for the river scene, any river), preferring the widest river and
    // temperate forest, so one map can have both. Cave tiles are skipped: water under a rock roof is never fishing water.
    private static PlanetTile FreshwaterTile(bool lake)
    {
        var surface = Find.WorldGrid.Surface;
        var best = PlanetTile.Invalid;
        float bestScore = -1f;
        Rand.PushState(Find.World.info.Seed);
        try
        {
            for (int i = 0; i < surface.TilesCount; i++)
            {
                var tile = Find.WorldGrid[i];
                var mutators = tile.Mutators ?? new List<TileMutatorDef>();
                if (lake && !mutators.Any(m => m.defName is "Lake" or "LakeWithIsland")) continue; // not translated
                if (mutators.Any(m => m.defName.Contains("Cave") || m.defName.Contains("Cavern"))) continue; // not translated
                if (tile.temperature < 10f || tile.temperature > 28f) continue;
                float river = tile.Rivers is { Count: > 0 } rivers ? rivers.Max(r => r.river.widthOnMap) : 0f;
                if (!lake && river <= 0f) continue;
                var t = surface.PlanetTileForID(i);
                if (!TileFinder.IsValidTileForNewSettlement(t)) continue;
                float score = river + (tile.PrimaryBiome == BiomeDefOf.TemperateForest ? 5f : 0f) + Rand.Value;
                if (score > bestScore) { bestScore = score; best = t; }
            }
        }
        finally
        {
            Rand.PopState();
        }
        return best;
    }

    // Settles a new player home on the tile and generates its map as the current map, without wild animals.
    private static Map Generate(BatchContext ctx, PlanetTile tile, string what, int size = GeneratedSize)
    {
        if (!tile.Valid) throw new SetupException($"no {what} tile for a new settlement in the seeded world"); // not translated
        SettleUtility.AddNewHome(tile, Faction.OfPlayer);
        var map = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(size, 1, size), null);
        Current.Game.CurrentMap = map;
        var wild = map.mapPawns.AllPawnsSpawned.Where(p => p.RaceProps.Animal && p.Faction == null).ToList();
        foreach (var p in wild) p.Destroy();
        var surface = Find.WorldGrid[tile];
        string rivers = (surface as SurfaceTile)?.Rivers is { Count: > 0 } r ? string.Join("/", r.Select(l => l.river.defName).Distinct()) : "none"; // not translated
        ctx.Setup($"Developer settled {what} tile {(int)tile} ({surface.PrimaryBiome.defName}, mutators {string.Join("/", surface.Mutators.Select(m => m.defName))}, " +
                  $"rivers {rivers}), generated its {size}x{size} map and removed {wild.Count} wild animals"); // not translated
        return map;
    }

    // Steps out from dry standable land through wet cells: each wet cell's distance off shore and the shore cell it came from.
    private static (int[] off, IntVec3[] from) ShoreDistances(Map map, Func<IntVec3, bool> wet, int max)
    {
        var indices = map.cellIndices;
        var off = new int[indices.NumGridCells];
        var from = new IntVec3[indices.NumGridCells];
        var queue = new Queue<IntVec3>();
        bool Wet(IntVec3 c) => c.InBounds(map) && wet(c);
        foreach (var c in map.AllCells)
        {
            if (!c.Standable(map) || c.GetTerrain(map).IsWater || c.Fogged(map)) continue;
            foreach (var d in GenAdj.CardinalDirections)
            {
                var n = c + d;
                if (!Wet(n) || off[indices.CellToIndex(n)] != 0) continue;
                off[indices.CellToIndex(n)] = 1;
                from[indices.CellToIndex(n)] = c;
                queue.Enqueue(n);
            }
        }
        while (queue.Count > 0)
        {
            var c = queue.Dequeue();
            int next = off[indices.CellToIndex(c)] + 1;
            if (next > max) continue;
            foreach (var d in GenAdj.CardinalDirections)
            {
                var n = c + d;
                if (!Wet(n) || off[indices.CellToIndex(n)] != 0) continue;
                off[indices.CellToIndex(n)] = next;
                from[indices.CellToIndex(n)] = from[indices.CellToIndex(c)];
                queue.Enqueue(n);
            }
        }
        return (off, from);
    }

    private static Spot MakeSpot(Map map, IntVec3 anchor, IntVec3[] from, Func<IntVec3, bool> water)
    {
        var cells = GenRadial.RadialCellsAround(anchor, ZoneRadius, true).Where(c => c.InBounds(map) && !c.InNoZoneEdgeArea(map) && water(c)).ToList();
        return cells.Count < 6 ? null : new Spot { Map = map, Shore = from[map.cellIndices.CellToIndex(anchor)], Anchor = anchor, Water = cells };
    }

    // The shark shot's scene: a zone of deep ocean (the only shark water) as near the shore as the coast has it, with the shore
    // cell it is reached from. Null when no deep ocean is swimmable within reach.
    private static Spot DeepSpot(BatchContext ctx, Map map)
    {
        var indices = map.cellIndices;
        bool Fish(IntVec3 c) => WavesBridge.IsSwimmableFishingWater(map, c) && WavesBridge.IsSea(c.GetTerrain(map));
        bool Deep(IntVec3 c) => c.InBounds(map) && Fish(c) && SharkEncounter.IsSharkWater(map, c);
        var (off, from) = ShoreDistances(map, c => Fish(c) || (c.GetTerrain(map).IsWater && c.Walkable(map)), 120);
        int Off(IntVec3 c) => off[indices.CellToIndex(c)];
        var inner = CellRect.WholeMap(map).ContractedBy(ZoneRadius + 3);
        // Two cells into the deep water at least, so most of the zone is deep.
        var anchor = inner.Cells.Where(c => Deep(c) && Off(c) > 0 && GenRadial.RadialCellsAround(c, 2f, true).All(Deep))
            .OrderBy(Off).ThenBy(c => c.DistanceToSquared(map.Center)).FirstOrDefault();
        var spot = anchor.IsValid && anchor != default ? MakeSpot(map, anchor, from, c => Deep(c) && Off(c) > 0) : null;
        ctx.Setup(spot == null ? "Developer found no swimmable deep ocean within reach for the shark scene" // not translated
            : $"Developer found the shark scene's deep ocean {Off(anchor)} cells out at {anchor}, shore {spot.Shore}, {spot.Water.Count} deep cells"); // not translated
        return spot;
    }

    // How far out a sea zone sits, in swim cells past the last wading cell. A diver swims about a cell a second, so a zone
    // from 6 to 9 swim cells out gives a swim of about 6 to 10 seconds before the first dive: long enough to show ticket 33's
    // face-up and face-down looks on the way out (the reshoot's spot was so close that the diver dived from wading depth).
    private const int SwimOutMin = 6, SwimOutMax = 9;

    // Each swim cell's distance from the nearest cell that isn't swim water (wading water, land or the map edge), 1 for the
    // first swim cell; 0 off swim water.
    private static int[] SwimDistances(Map map, Func<IntVec3, bool> swim)
    {
        var indices = map.cellIndices;
        var dist = new int[indices.NumGridCells];
        var queue = new Queue<IntVec3>();
        foreach (var c in map.AllCells)
        {
            if (!swim(c) || !GenAdj.CardinalDirections.Any(d => !(c + d).InBounds(map) || !swim(c + d))) continue;
            dist[indices.CellToIndex(c)] = 1;
            queue.Enqueue(c);
        }
        while (queue.Count > 0)
        {
            var c = queue.Dequeue();
            foreach (var d in GenAdj.CardinalDirections)
            {
                var n = c + d;
                if (!n.InBounds(map) || !swim(n) || dist[indices.CellToIndex(n)] != 0) continue;
                dist[indices.CellToIndex(n)] = dist[indices.CellToIndex(c)] + 1;
                queue.Enqueue(n);
            }
        }
        return dist;
    }

    // Sea scenes spread along the coast: farthest-point picks of open water SwimOutMin to SwimOutMax swim cells out, so each
    // shot shows its own stretch of shore, the wade through Waves' shallows and a swim out. A narrow wade is preferred.
    // The diver's shallower scene (ticket 46, round 2): round 1's first catches, 6 to 9 swim cells out, were too deep under
    // the veil to see.
    private const int ShallowSwimMin = 2, ShallowSwimMax = 4;
    // How far from a scene's shore cell natural rock spoils it: soft surf's foam piles up white against a rocky shore, which
    // round 1's snorkeler and gear shots showed beside the pawn.
    private const float RockFree = 20f;

    private static List<Spot> SeaSpots(BatchContext ctx, Map map, int count, bool shallowFirst = false)
    {
        var indices = map.cellIndices;
        bool Fish(IntVec3 c) => WavesBridge.IsSwimmableFishingWater(map, c) && WavesBridge.IsSea(c.GetTerrain(map));
        var (off, from) = ShoreDistances(map, c => Fish(c) || (c.GetTerrain(map).IsWater && c.Walkable(map)), 60);
        var swim = SwimDistances(map, Fish);
        int Off(IntVec3 c) => off[indices.CellToIndex(c)];
        int Swim(IntVec3 c) => swim[indices.CellToIndex(c)];
        // Cells from dry land to the water: the wade is what's left after the swim.
        int Wade(IntVec3 c) => Off(c) - Swim(c);
        bool Rocky(IntVec3 c) => GenRadial.RadialCellsAround(from[indices.CellToIndex(c)], RockFree, true)
            .Any(n => n.InBounds(map) && n.GetEdifice(map) is { def.building.isNaturalRock: true });
        var inner = CellRect.WholeMap(map).ContractedBy(ZoneRadius + 3);
        List<IntVec3> Candidates(int swimOut)
        {
            var reached = inner.Cells.Where(c => Fish(c) && Off(c) > 0 && Swim(c) == swimOut).ToList();
            // Away from rocky shores where any are; otherwise every reached cell.
            var clear = reached.Where(c => !Rocky(c)).ToList();
            if (clear.Count > 0) reached = clear;
            int narrowest = reached.Count > 0 ? reached.Min(Wade) : 0;
            // Wades up to 4 cells over the narrowest, so the coast still offers several scenes.
            return reached.Where(c => Wade(c) <= narrowest + 4).ToList();
        }
        var candidates = Candidates((SwimOutMin + SwimOutMax + 1) / 2);
        var anchors = new List<IntVec3>();
        // The first scene (the diver's) on the narrowest wade near the centre.
        var first = shallowFirst ? Candidates((ShallowSwimMin + ShallowSwimMax) / 2) : candidates;
        if (first.Count > 0) anchors.Add(first.OrderBy(Wade).ThenBy(c => c.DistanceToSquared(map.Center)).First());
        while (anchors.Count < count && candidates.Count > 0)
        {
            var best = candidates.OrderByDescending(c => anchors.Count == 0 ? 0 : anchors.Min(a => a.DistanceToSquared(c))).First();
            // Two zone widths apart: the gallery's five sea scenes found only three at three widths (round 2's first run).
            if (anchors.Count > 0 && anchors.Min(a => a.DistanceTo(best)) < ZoneRadius * 2) break;
            anchors.Add(best);
        }
        var scenes = anchors.Select((a, i) => (a, s: shallowFirst && i == 0
                ? MakeSpot(map, a, from, c => Fish(c) && Off(c) > 0 && Swim(c) is >= ShallowSwimMin and <= ShallowSwimMax)
                : MakeSpot(map, a, from, c => Fish(c) && Off(c) > 0 && Swim(c) is >= SwimOutMin and <= SwimOutMax)))
            .Where(p => p.s != null).ToList();
        var spots = scenes.Select(p => p.s).ToList();
        ctx.Setup($"Developer found {spots.Count} sea scene(s) along the coast, zoned {SwimOutMin} to {SwimOutMax} swim cells out" +
                  (shallowFirst ? $" ({ShallowSwimMin} to {ShallowSwimMax} for the first)" : "") + ", away from rock where possible: " +
                  string.Join("; ", scenes.Select(p => $"shore {p.s.Shore}, wade {Wade(p.a)} cells, {p.s.Water.Count} water cells, {(Rocky(p.a) ? "rock" : "no rock")} near"))); // not translated
        return spots;
    }

    // The lake scene sits a few cells out from the lake's shore, nearest the map centre; the river scene is the chest-deep
    // river water nearest the lake. Either is null when the map has no such water.
    private static (Spot lake, Spot river) FreshSpots(BatchContext ctx, Map map)
    {
        var indices = map.cellIndices;
        bool Fish(IntVec3 c) => WavesBridge.IsSwimmableFishingWater(map, c);
        var (off, from) = ShoreDistances(map, c => Fish(c) || (c.GetTerrain(map).IsWater && c.Walkable(map)), 30);
        var inner = CellRect.WholeMap(map).ContractedBy(ZoneRadius + 3);
        bool Lake(IntVec3 c) => Fish(c) && c.GetTerrain(map) == TerrainDefOf.WaterDeep;
        bool River(IntVec3 c) => Fish(c) && c.GetTerrain(map) == TerrainDefOf.WaterMovingChestDeep;
        int Off(IntVec3 c) => off[indices.CellToIndex(c)];
        // The lake is measured straight to its nearest dry ground, because the walking search from shore found no anchor on a
        // Living Waters lake (run 20261116-125028). The anchor is a deep cell two cells beyond the deep water's closest approach.
        var dry = new Dictionary<IntVec3, IntVec3>();
        foreach (var c in inner.Cells.Where(Lake))
        {
            var d = GenRadial.RadialCellsAround(c, 14f, false).FirstOrDefault(n => n.InBounds(map) && n.Standable(map) && !n.GetTerrain(map).IsWater);
            if (d.IsValid && d != default) dry[c] = d;
        }
        float DryDistance(IntVec3 c) => dry.TryGetValue(c, out var d) ? c.DistanceTo(d) : 0f;
        float closest = dry.Count > 0 ? dry.Keys.Min(DryDistance) : 0f;
        var lakeAnchor = dry.Keys.Where(c => DryDistance(c) >= 3f)
            .OrderBy(c => Math.Abs(DryDistance(c) - (closest + 2f))).ThenBy(c => c.DistanceToSquared(map.Center)).FirstOrDefault();
        Spot lake = null;
        if (lakeAnchor.IsValid && lakeAnchor != default)
        {
            var cells = GenRadial.RadialCellsAround(lakeAnchor, ZoneRadius, true).Where(c => c.InBounds(map) && !c.InNoZoneEdgeArea(map) && Lake(c) && DryDistance(c) >= 2f).ToList();
            if (cells.Count >= 6) lake = new Spot { Map = map, Shore = dry[lakeAnchor], Water = cells };
        }
        var near = lake != null ? lakeAnchor : map.Center;
        var riverAnchor = inner.Cells.Where(c => River(c) && Off(c) >= 2 && (lake == null || !lake.Water.Contains(c)))
            .OrderBy(c => c.DistanceToSquared(near)).FirstOrDefault();
        var river = riverAnchor.IsValid && riverAnchor != default ? MakeSpot(map, riverAnchor, from, c => River(c) && Off(c) >= 1) : null;
        int lakeCells = map.AllCells.Count(Lake), riverCells = map.AllCells.Count(River);
        int deep = map.AllCells.Count(c => c.GetTerrain(map) == TerrainDefOf.WaterDeep);
        int chest = map.AllCells.Count(c => c.GetTerrain(map) == TerrainDefOf.WaterMovingChestDeep);
        ctx.Setup($"Developer found {lakeCells} of {deep} deep lake cells and {riverCells} of {chest} chest-deep river cells swimmable; lake scene " +
                  (lake == null ? "none" : $"shore {lake.Shore}, {lake.Water.Count} cells") + $" (deep water {closest:0.#} cells from dry ground at closest); river scene " +
                  (river == null ? "none" : $"shore {river.Shore}, {river.Water.Count} cells")); // not translated
        return (lake, river);
    }

    // Each shot starts in morning light under a clear sky, with earlier shots' pawns, zones, buildings and outbreaks removed
    // from every map and every water's fish stock full again, so a shot never shows another's leftovers or thinned shoals.
    private static void Prepare(BatchContext ctx)
    {
        // The shot's own map: the kelp and lake maps sit on other world tiles, so their local time differs from the sea map's.
        var map = Find.CurrentMap;
        var leftovers = new[] { HatcheryDefOf.Spearfishing_Hatchery, HatcheryDefOf.Spearfishing_FryBatch, ArtificialReef.Def, ArtificialReef.Def.frameDef };
        foreach (var m in Find.Maps)
        {
            foreach (var p in m.mapPawns.FreeColonistsSpawned.ToList()) p.Destroy();
            foreach (var z in m.zoneManager.AllZones.OfType<Zone_Spearfishing>().ToList()) z.Delete();
            foreach (var t in leftovers.Where(d => d != null).SelectMany(d => m.listerThings.ThingsOfDef(d)).ToList()) t.Destroy();
            var registry = ThreatEvents.Of(m);
            registry?.End(ThreatKind.Urchins);
            registry?.End(ThreatKind.InvasivePredators);
            var floor = MapComponent_FishStock.Of(m);
            if (floor == null) continue;
            floor.EndBarren(andRecovering: true);
            for (int b = 0; b < floor.Stock.BodyCount; b++) floor.Stock.SetStockFraction(b, 1f);
        }
        int dayTick = GenLocalDate.DayTick(map);
        // Late morning to early afternoon: on the cold coast's short winter days the light was dim at 08:00 and dusk by 14:00
        // (urchin shots of runs 20261119-093152 and 20261119-094220).
        const int Morning = 10 * 2500, Afternoon = 13 * 2500, Target = 10 * 2500 + 1250;
        if (dayTick < Morning || dayTick >= Afternoon)
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + (Target - dayTick + GenDate.TicksPerDay) % GenDate.TicksPerDay);
        // At high latitudes (the cold kelp coast) 07:00 can still be dawn-dark; film those at noon instead.
        if (GenCelestial.CurCelestialSunGlow(map) < 0.8f)
        {
            const int Noon = 12 * 2500;
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + (Noon - GenLocalDate.DayTick(map) + GenDate.TicksPerDay) % GenDate.TicksPerDay);
        }
        map.weatherManager.curWeather = map.weatherManager.lastWeather = WeatherDefOf.Clear;
        map.weatherDecider.DisableRainFor(GenDate.TicksPerDay);
        ctx.Setup($"Developer cleared earlier shots' pawns and zones, set the time to {GenLocalDate.HourOfDay(map)}:00 if outside 10-13, and the weather to clear"); // not translated
    }

    private static Zone_Spearfishing Zone(BatchContext ctx, List<IntVec3> cells)
    {
        var map = ctx.Map;
        var before = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().ToList();
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(cells);
        // A selected zone or an active zone designator draws zones even with showZones off.
        Find.Selector.ClearSelection();
        Find.DesignatorManager.Deselect();
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault(z => !before.Contains(z));
        ctx.Setup($"Developer zoned {zone?.Cells.Count ?? 0} cells for spearfishing"); // not translated
        return zone;
    }

    private static Pawn Diver(BatchContext ctx, IntVec3 cell, ThingDef spearDef, params ThingDef[] gear)
    {
        var diver = Kit.Worker(ctx, cell, SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(spearDef, spearDef.MadeFromStuff ? GenStuff.DefaultStuffFor(spearDef) : null);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Good, ArtGenerationContext.Colony);
        diver.equipment.AddEquipment(spear);
        Wear(diver, gear);
        ctx.Setup($"Developer gave {diver.LabelShort} a {spearDef.defName}" + (gear.Length > 0 ? " and " + string.Join(", ", gear.Select(g => g.defName)) : "")); // not translated
        return diver;
    }

    private static void Wear(Pawn pawn, IEnumerable<ThingDef> gear)
    {
        foreach (var def in gear)
            pawn.apparel.Wear((Apparel)ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null), dropReplacedApparel: false);
    }

    private static Action HoldRestedAndWarm(params Pawn[] pawns) => () =>
    {
        foreach (var pawn in pawns)
        {
            if (pawn.needs?.rest != null) pawn.needs.rest.CurLevel = 1f;
            var chill = pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia);
            if (chill != null) pawn.health.RemoveHediff(chill);
        }
    };

    // Plays the game at TicksPerSecond of real time, rendering every frame, until `done` holds or `maxTicks` pass, then plays
    // `tail` more real seconds so the shot doesn't end on the event. Counts the ticks and seconds on the shot.
    private static IEnumerable<Wait> Film(Shot s, Func<bool> done, int maxTicks, Action everyTick, double tail = 1.5)
    {
        double start = Now();
        double maxSeconds = maxTicks / TicksPerSecond + tail + 30;
        int ticks = 0;
        double endAt = double.MaxValue;
        while (Now() < endAt && Now() - start < maxSeconds)
        {
            if (endAt == double.MaxValue && (ticks >= maxTicks || done())) endAt = Now() + tail;
            // Round 1 checked soft surf once, at Settle; this holds it for every frame of the shot (ticket 46, round 2).
            if (s.NeedsSoftSurf && !SoftSurf.Applied && s.Problem == null)
            {
                s.Mark("soft-surf-lost"); // not translated
                s.Problem = "soft surf stopped drawing during the shot"; // not translated
            }
            int behind = (int)((Now() - start) * TicksPerSecond) - ticks;
            int n = Math.Min(behind, 30);
            if (n > 0)
            {
                yield return Wait.Ticks(n, everyTick);
                ticks += n;
            }
            yield return Wait.Frames(1);
        }
        s.Ticks += ticks;
        s.FilmedSeconds += Now() - start;
    }

    private static IEnumerable<Wait> Settle(Shot s)
    {
        // Frames for the sky glow and the camera to settle before the shot counts; more under Endless Horizon, whose stand-in
        // sections past the edge build through a per-frame queue (HorizonEdge).
        yield return Wait.Frames(HorizonBridge.EdgeActive(Find.CurrentMap) ? 60 : 20);
        s.SoftSurfApplied = SoftSurf.Applied;
        s.Start = Now();
    }

    // 2. A diver wades out through the shallows, swims out to the zone, dives with the shadow below, catches fish and swims
    // home. The camera follows the diver, because the zone now sits too far out for a fixed frame to show the diver large.
    private IEnumerable<Wait> Diver(BatchContext ctx, Shot s, Spot spot)
    {
        var diver = Diver(ctx, spot.Shore, SpearfishingDefOf.Spearfishing_PoleSpear);
        var zone = Zone(ctx, spot.Water);
        if (zone == null) { s.Problem = "no zone"; yield break; } // not translated
        var map = ctx.Map;
        if (HorizonBridge.EdgeActive(map))
        {
            // The title's opening (ticket 46, round 2): wide over the coast where it crosses the map edge, so Endless Horizon's
            // land and sea show past it, then a zoom in to the diver standing drafted on the shore. Marks "opening" and
            // "opening-end".
            diver.drafter.Drafted = true;
            var wide = CoastAtEdge(map, OpeningSize, out string where, out _, avoidSand: true);
            var home = diver.DrawPos;
            home.y = 0f;
            float close = Find.CameraDriver.config.sizeRange.min;
            PromoCamera.Script(new[] { (0.0, wide, OpeningSize), (OpeningHold, wide, OpeningSize), (OpeningHold + OpeningZoom, home, close) });
            ctx.Setup($"Developer aimed the opening's wide hold at {where}, camera size {OpeningSize:0}, zooming in to {diver.LabelShort} at size {close:0.#}"); // not translated
            foreach (var w in Settle(s)) yield return w;
            var hold = HoldRestedAndWarm(diver);
            // Time for Endless Horizon's sections and the edge strips at the wide size to finish building.
            foreach (var w in Film(s, () => false, 0, hold, tail: OpeningPreRoll)) yield return w;
            PromoCamera.Roll();
            s.Mark("opening"); // not translated
            double until = Now() + OpeningHold + OpeningZoom + 0.3;
            foreach (var w in Film(s, () => Now() >= until, int.MaxValue, hold, tail: 0)) yield return w;
            s.Mark("opening-end"); // not translated
            diver.drafter.Drafted = false;
            PromoCamera.Follow(diver, close: true);
        }
        else
        {
            PromoCamera.Follow(diver, close: true);
            foreach (var w in Settle(s)) yield return w;
        }
        foreach (var w in Trip(ctx, s, diver, 12000)) yield return w;
    }

    // The opening's wide size (cells of half-height before the crop) and its timing: a hold under the title, then the zoom in.
    // At size 28 the cropped frame is about 75 by 42 cells and reaches 13 to 22 cells past the edge. At size 40 (32 cells past)
    // Endless Horizon's fog hazed the frame's far side, and fewer stretches of coast crossed the edge without beach sand.
    private const float OpeningSize = 28f;
    private const double OpeningHold = 2.5, OpeningZoom = 4.0, OpeningPreRoll = 2.0;

    // Films one dive trip, marking when the diver wades in, first dives, catches, turns home and is ashore.
    private static IEnumerable<Wait> Trip(BatchContext ctx, Shot s, Pawn diver, int maxTicks, double tail = 1.5)
    {
        var map = ctx.Map;
        bool seen = false;
        int stringer = 0;
        bool Done() => seen && diver.jobs.curDriver is not JobDriver_DiveTrip && SpearfishingUtility.IsDryLand(map, diver.Position);
        void Watch()
        {
            // Marked on the tick it happens: after the film's tail the diver may already have set off on another trip.
            if (Done()) s.Mark("ashore"); // not translated
            if (!SpearfishingUtility.IsDryLand(map, diver.Position)) s.Mark("wade"); // first wet cell; not translated
            if (diver.Swimming) s.Mark("swim"); // first tick Waves has the diver swimming; not translated
            if (diver.jobs.curDriver is not JobDriver_DiveTrip d) return;
            seen = true;
            // Ticket 33's looks on the swim out, before the first dive: the first tick drawn face up and the first face down.
            if (diver.Swimming && !d.Submerged && !s.Has("submerged")) // not translated
                s.Mark(DiveVisuals.LookOf(diver) == DiveVisuals.Look.FaceDown ? "swim-facedown" : "swim-faceup"); // not translated
            if (d.Submerged) s.Mark("submerged"); // not translated
            if (d.FishOnStringer > stringer) { stringer = d.FishOnStringer; s.Mark(stringer == 1 ? "catch" : "catch-" + stringer); } // not translated
            if (d.HeadingHome) s.Mark("home"); // not translated
        }
        foreach (var w in Film(s, Done, maxTicks, Kit.All(Watch, HoldRestedAndWarm(diver)), tail)) yield return w;
        if (!seen) s.Problem = "the diver never started a trip"; // not translated
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
    }

    // Readability ticket 01's devlog clip: one dive trip at midday with the camera close, marking when each stringer stage is
    // first drawn afloat ("afloat-<stage>") and at the hip ("hip-<stage>"), and the last hip draw before the drop ("hip-last"),
    // because catches land under the water, where the stringer is hidden. Not in the full promo (AllShots).
    private IEnumerable<Wait> Stringer(BatchContext ctx, Shot s, Spot spot)
    {
        var map = ctx.Map;
        const int Noon = 12 * 2500;
        Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + (Noon - GenLocalDate.DayTick(map) + GenDate.TicksPerDay) % GenDate.TicksPerDay);
        var diver = Diver(ctx, spot.Shore, SpearfishingDefOf.Spearfishing_PoleSpear);
        // A strong diver, so the stringer fills in a few dives.
        diver.skills.GetSkill(SkillDefOf.Melee).Level = 20;
        var zone = Zone(ctx, spot.Water);
        if (zone == null) { s.Problem = "no zone"; yield break; } // not translated
        double lastHip = 0;
        StringerDraw.DrawnHook = (p, stage, afloat, at) =>
        {
            if (p != diver) return;
            s.Mark((afloat ? "afloat-" : "hip-") + stage); // not translated
            if (!afloat) lastHip = Now();
        };
        PromoCamera.Follow(diver, close: true);
        ctx.Setup($"Developer set the time to {GenLocalDate.HourOfDay(map)}:00, {diver.LabelShort}'s Melee to 20 and the camera to size " +
                  $"{Mathf.Max(0f, Find.CameraDriver.config.sizeRange.min):0.#}"); // not translated
        foreach (var w in Settle(s)) yield return w;
        foreach (var w in Trip(ctx, s, diver, 20000, tail: 3.0)) yield return w;
        StringerDraw.DrawnHook = null;
        if (lastHip > 0) s.Marks.Add(("hip-last", lastHip)); // not translated
    }

    // 3. Fishing thins the shoals: while a diver is out, the zone's stock is drawn down in steps.
    private IEnumerable<Wait> Thinning(BatchContext ctx, Shot s, Spot spot)
    {
        var diver = Diver(ctx, spot.Shore, SpearfishingDefOf.Spearfishing_PoleSpear);
        var zone = Zone(ctx, spot.Water);
        if (zone == null) { s.Problem = "no zone"; yield break; } // not translated
        // The lowest fish-down limit, so the diver stays out while the stock is drawn down past the default half (ticket 07).
        zone.FishDownLimit = FishStockRules.MinFishDownLimit;
        ctx.Setup($"Developer lowered the zone's fish-down limit to {zone.FishDownLimit:P0}"); // not translated
        PromoCamera.Follow(diver);
        foreach (var w in Settle(s)) yield return w;
        var hold = HoldRestedAndWarm(diver);
        bool Under() => diver.jobs.curDriver is JobDriver_SeaTrip d && d.Submerged;
        foreach (var w in Film(s, Under, 6000, hold, tail: 2.5)) yield return w;
        if (!Under() && diver.jobs.curDriver is not JobDriver_SeaTrip) { s.Problem = "the diver never dived"; yield break; } // not translated
        s.Mark("full"); // not translated
        var cells = zone.Cells.ToList();
        float[] steps = { 0.7f, 0.45f, 0.25f, 0.1f };
        for (int i = 0; i < steps.Length; i++)
        {
            for (int n = 0; n < 5000 && zone.FishStockFraction > steps[i]; n++) zone.TakeCatch(cells.RandomElement(), 0.5f);
            s.Mark("stock-" + Mathf.RoundToInt(steps[i] * 100)); // rounded because 0.45f * 100 truncates to 44; not translated
            ctx.Setup($"Developer drew the zone's stock down to {zone.FishStockFraction:P0}"); // not translated
            foreach (var w in Film(s, () => false, 0, hold, tail: 2.5)) yield return w;
        }
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
    }

    // 4. Freshwater: a diver on a natural lake, then another on the river, each framed on its own shore. Marks "lake",
    // "lake-submerged", "lake-catch" and the same for "river".
    private IEnumerable<Wait> Freshwater(BatchContext ctx, Shot s, Spot lake, Spot river)
    {
        if (lake == null && river == null) { s.Problem = "the maps have no swimmable lake or river water"; yield break; } // not translated
        bool first = true, anyTrip = false;
        foreach (var (scene, spot) in new[] { ("lake", lake), ("river", river) }) // not translated
        {
            if (spot == null) continue;
            Current.Game.CurrentMap = spot.Map;
            var diver = Diver(ctx, spot.Shore, SpearfishingDefOf.Spearfishing_PoleSpear);
            if (Zone(ctx, spot.Water) == null) { diver.Destroy(); continue; }
            // Followed, not fitted: a fixed frame of the whole spot lost the diver in the reshoot.
            PromoCamera.Follow(diver);
            if (first) foreach (var w in Settle(s)) yield return w;
            else yield return Wait.Frames(5);
            first = false;
            s.Mark(scene);
            bool caught = false;
            void Watch()
            {
                if (diver.jobs.curDriver is not JobDriver_DiveTrip d) return;
                anyTrip = true;
                if (d.Submerged) s.Mark(scene + "-submerged");
                if (d.FishOnStringer > 0) { caught = true; s.Mark(scene + "-catch"); }
            }
            foreach (var w in Film(s, () => caught, 7000, Kit.All(Watch, HoldRestedAndWarm(diver)), tail: 4)) yield return w;
            diver.Destroy();
        }
        if (!anyTrip) s.Problem = "neither diver started a trip"; // not translated
    }

    // Kelp: the cold coast's brown kelp swaying in the swell, held still for a few seconds, then a diver swims out over it and
    // spears a fish. A fixed frame, so the sway reads against a steady camera.
    private IEnumerable<Wait> Kelp(BatchContext ctx, Shot s, Spot spot, CellRect frame)
    {
        PromoCamera.Fit(frame, 0f);
        foreach (var w in Settle(s)) yield return w;
        s.Mark("kelp"); // not translated
        foreach (var w in Film(s, () => false, 0, () => { }, tail: 5)) yield return w;
        if (spot == null) yield break;
        var diver = Diver(ctx, spot.Shore, SpearfishingDefOf.Spearfishing_PoleSpear);
        if (Zone(ctx, spot.Water) == null) { s.Problem = "no zone"; yield break; } // not translated
        s.Mark("diver"); // not translated
        void Watch()
        {
            if (diver.jobs.curDriver is not JobDriver_DiveTrip d) return;
            if (d.Submerged) s.Mark("submerged"); // not translated
            if (d.FishOnStringer > 0) s.Mark("catch"); // not translated
        }
        foreach (var w in Film(s, () => s.Has("catch"), 4000, Kit.All(Watch, HoldRestedAndWarm(diver)), tail: 4)) yield return w;
        if (!s.Has("submerged")) s.Problem = "the diver never dived"; // not translated
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
    }

    // Soft surf: the same coast with Waves' surf as it ships and with soft surf's veil and swell (a session override, so
    // the saved setting is untouched), for a before/after clip for Waves' author. First the bare coast, off then on; then a diver at work, soft surf
    // switched every 20 seconds so each look has the diver, the shadow and the shoal in it. Marks "off-N" and "on-N" open
    // each block.
    private const double SurfBlockSeconds = 20;
    private (Map map, IntVec3 at) stayOnSurf;

    private IEnumerable<Wait> Surf(BatchContext ctx, Shot s, Spot spot, CellRect frame)
    {
        if (!WavesBridge.SoftSurfAvailable) { s.Problem = "soft surf lookups are missing"; yield break; } // not translated
        SoftSurf.SetForSession(null);
        // Centred between the swimmable water and the beach, so the frame holds the whole surf zone.
        if (spot != null)
        {
            var anchor = spot.Water[0];
            frame = CellRect.CenteredOn(new IntVec3((anchor.x + spot.Shore.x) / 2, 0, (anchor.z + spot.Shore.z) / 2), frame.Width / 2, frame.Height / 2);
        }
        PromoCamera.Fit(frame, 0f);
        foreach (var w in Settle(s)) yield return w;
        int offs = 0, ons = 0;
        IEnumerable<Wait> Block(bool on, Action everyTick)
        {
            SoftSurf.SetForSession(on);
            s.Mark(on ? "on-" + ++ons : "off-" + ++offs); // not translated
            double until = Now() + SurfBlockSeconds;
            foreach (var w in Film(s, () => Now() >= until, int.MaxValue, everyTick, tail: 0)) yield return w;
        }
        foreach (var w in Block(false, () => { })) yield return w;
        foreach (var w in Block(true, () => { })) yield return w;
        SoftSurf.SetForSession(null);
        if (spot == null) { s.Problem = "no swimmable water in the frame"; yield break; } // not translated
        var diver = Diver(ctx, spot.Shore, SpearfishingDefOf.Spearfishing_PoleSpear);
        if (Zone(ctx, spot.Water) == null) { s.Problem = "no zone"; yield break; } // not translated
        void Watch()
        {
            if (diver.jobs.curDriver is JobDriver_DiveTrip { Submerged: true }) s.Mark("submerged"); // not translated
        }
        var tick = Kit.All(Watch, HoldRestedAndWarm(diver));
        foreach (var w in Film(s, () => s.Has("submerged"), 4000, tick, tail: 0)) yield return w; // not translated
        if (!s.Has("submerged")) { s.Problem = "the diver never dived"; yield break; } // not translated
        for (int i = 0; i < 2; i++)
        {
            foreach (var w in Block(false, tick)) yield return w;
            foreach (var w in Block(true, tick)) yield return w;
        }
        SoftSurf.SetForSession(null);
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
    }

    // ---- Soft surf before/after clip (soft surf ticket 05) ------------------------------------------------------------------
    // The cold coast with Waves' surf as it ships, then with soft surf (a session override, so the saved setting is untouched),
    // each pass the same scripted camera move: a hold at the game's widest zoom over the swells, a push in to the shore, then
    // a pan along the waterline. Waves' surf plays over a bare sea floor, so it shows Waves as it ships (the user, 2026-11-22:
    // "basically here is stock standard waves, and here is our version"); soft surf plays over the map's own reef and brown
    // kelp, seen through its translucent veil (soft surf ticket 08). Two takes in the one launch, golden hour then an earlier hour the
    // next day, because the light can only be judged from the frames afterwards. Marks "<take>-off", "<take>-on" and their
    // "-end" open and close each pass; tools/promo.py cuts the clip from them.

    // Wide enough for the furthest zoom (60 cells half-height, about 213 cells across at 16:9) to stay inside the map, and
    // big enough that the sea fills most of that frame: a coast's sea reaches in a share of the map's size (ClipCoastTile).
    private const int SurfClipMapSize = 350;
    // With Endless Horizon loaded (the promo mod set has it) the land and sea go on past the map edge, so the clip's
    // wide hold reaches out past the seaward edge and its scripted move is not kept inside the map (the user, 2026-11-22:
    // reshoot the clip with it active, showing past the edge).
    internal static bool EndlessHorizon => ModsConfig.IsActive("jongsh.endlesshorizon"); // not translated
    // The close frame's half-height in cells, and how far the pan travels along the shore.
    private const float ClipCloseSize = 13f;
    private const int ClipPanCells = 28;
    // Seconds of each pass: the wide hold, the push in, then the pan to the end. The tail and pre-roll keep the edit's
    // window clear of the switch's rebuild and the end of the move.
    private const double ClipHold = 4.0, ClipPushIn = 4.5, PassSeconds = 15.0, PassTail = 0.6, PassPreRoll = 1.2;
    // Sun glow for each take, falling through it in the afternoon. The sky is dusk-coloured at 0.6 and day-coloured at 1.
    private const float GoldenGlow = 0.8f, EarlierGlow = 0.92f;
    // Veil strength above which a cell counts as under the surf.
    private const float SurfVeil = 0.15f;
    // Brown kelp and reef cells, each, under the veil in every close frame of the pan for the soft surf half to show plenty of
    // both (ticket 05's spot had 143 to 279).
    private const int ClipLife = 80;

    private sealed class SurfClipPlan
    {
        public Vector3 Wide, PanFrom, PanTo;
        public float WideSize;
        // The map's natural reef and kelp: cleared for the Waves' surf pass, restored for the soft surf pass and afterwards.
        public Dictionary<IntVec3, FloorMark> Marks;
        public (double at, Vector3 centre, float size)[] Keys => new[]
        {
            (0.0, Wide, WideSize), (ClipHold, Wide, WideSize), (ClipHold + ClipPushIn, PanFrom, ClipCloseSize), (PassSeconds, PanTo, ClipCloseSize),
        };
    }

    // The day of the year with the most daylight at this tile's latitude: midsummer in either hemisphere.
    private static int MidsummerDay(PlanetTile tile)
    {
        float latitude = Find.WorldGrid.LongLatOf(tile).y;
        return Enumerable.Range(0, GenDate.DaysPerYear).OrderByDescending(d => GenCelestial.AverageGlow(latitude, d)).First();
    }

    // The first afternoon tick from now, on the given day of the year, when the tile's sun glow has fallen to `glow`. Under a
    // midnight sun that never happens, so it falls back to 18:00 that day.
    private static int AfternoonTick(PlanetTile tile, int day, float glow)
    {
        float longitude = Find.WorldGrid.LongLatOf(tile).x;
        int fallback = -1, now = Find.TickManager.TicksAbs;
        for (int t = now; t < now + (GenDate.DaysPerYear + 2) * GenDate.TicksPerDay; t += 125)
        {
            if (GenDate.DayOfYear(t, longitude) != day) continue;
            float hour = GenDate.HourFloat(t, longitude);
            if (hour < 13f) continue;
            if (GenCelestial.CelestialSunGlow(tile, t) <= glow) return t;
            if (hour >= 18f && fallback < 0) fallback = t;
            if (hour >= 23f && fallback >= 0) return fallback;
        }
        return fallback >= 0 ? fallback : now;
    }

    // Moves the clock forward to an absolute tick (never back).
    private static void JumpTo(BatchContext ctx, PlanetTile tile, int ticksAbs, string take)
    {
        var tm = Find.TickManager;
        if (ticksAbs > tm.TicksAbs) tm.DebugSetTicksGame(tm.TicksGame + (ticksAbs - tm.TicksAbs));
        var at = Find.WorldGrid.LongLatOf(tile);
        ctx.Setup($"Developer moved the clock to {GenDate.DateFullStringAt(tm.TicksAbs, at)} {GenDate.HourFloat(tm.TicksAbs, at.x):0.00}h for the clip's {take} take " +
                  $"(midsummer is day {MidsummerDay(tile)} at latitude {at.y:0.#}), sun glow {GenCelestial.CelestialSunGlow(tile, tm.TicksAbs):0.00}"); // not translated
    }

    // A cold coast as ColdCoastTile picks one (brown kelp, flat or small hills), preferring a bay: the plain Coast mutator
    // puts the shore 10 to 20% of the map in from its edge and a bay 20 to 30%, and on a 250-cell map the plain coast left
    // the widest zoom mostly land (run 20261121-163308). A coastal island was worse, narrow channels round a big island
    // (run 20261121-163828). Falls back to ColdCoastTile.
    private static PlanetTile ClipCoastTile(BatchContext ctx)
    {
        var step = GenStep_Reef.Settings;
        var wideSea = new Dictionary<string, float> { ["Bay"] = 3f, ["Coast"] = 1f }; // not translated
        var surface = Find.WorldGrid.Surface;
        var best = PlanetTile.Invalid;
        float bestScore = 0f;
        string why = "none with a wide sea"; // not translated
        Rand.PushState(Find.World.info.Seed ^ 0x5f05);
        try
        {
            for (int i = 0; i < surface.TilesCount; i++)
            {
                var tile = Find.WorldGrid[i];
                var mutators = tile.Mutators ?? new List<TileMutatorDef>();
                float bonus = mutators.Select(m => wideSea.TryGetValue(m.defName, out float b) ? b : 0f).DefaultIfEmpty(0f).Max();
                if (bonus <= 0f || mutators.Any(m => m.defName.Contains("Cave") || m.defName.Contains("Cavern") ||
                    m.defName is "SeaIce" or "CoastalIsland" or "Peninsula" or "Archipelago" or "CoastalAtoll")) continue; // not translated
                if (tile.hilliness is not (Hilliness.Flat or Hilliness.SmallHills) || tile.temperature < -5f || tile.temperature > step.oliveKelpFrom - 3f) continue;
                var t = surface.PlanetTileForID(i);
                if (!Find.World.CoastDirectionAt(t).IsValid || !TileFinder.IsValidTileForNewSettlement(t)) continue;
                float score = bonus + Rand.Value;
                if (score > bestScore) { bestScore = score; best = t; why = string.Join("/", mutators.Select(m => m.defName)); }
            }
        }
        finally
        {
            Rand.PopState();
        }
        ctx.Setup($"Developer picked the clip's cold coast tile {(best.Valid ? (int)best : -1)} ({why})"); // not translated
        return best.Valid ? best : ColdCoastTile();
    }

    // Every reef and kelp mark that shows on the clip map, as the map generated it, so the Waves' surf pass can clear them and
    // the soft surf pass restore them.
    private static Dictionary<IntVec3, FloorMark> FloorMarks(Map map)
    {
        var floor = MapComponent_FishStock.Of(map);
        var marks = new Dictionary<IntVec3, FloorMark>();
        foreach (var c in map.AllCells)
            if (floor.MarkAt(c) is var m && m != FloorMark.Bare) marks[c] = m;
        return marks;
    }

    // Clears (bare) or restores the clip map's natural reef and kelp, then rebuilds every section's meshes at once, so the
    // floor overlay and the kelp sway show the change from the pass's first frame rather than as each section comes into view.
    // The user, 2026-11-22: reef and kelp in the soft surf half, "just not in the first half of the "vanilla" wave showcase".
    private static void SetClipFloor(BatchContext ctx, Map map, Dictionary<IntVec3, FloorMark> marks, bool bare)
    {
        var floor = MapComponent_FishStock.Of(map);
        int changed = 0;
        foreach (var kv in marks)
        {
            var want = bare ? FloorMark.Bare : kv.Value;
            if (floor.MarkAt(kv.Key) == want) continue;
            floor.SetMark(kv.Key, want);
            changed++;
        }
        map.mapDrawer.RegenerateEverythingNow();
        ctx.Setup($"Developer {(bare ? "cleared" : "restored")} {changed} of the clip map's {marks.Count} reef and kelp cells and rebuilt its meshes" +
                  (bare ? ", so its sea floor is bare" : "")); // not translated
    }

    // Plans the camera move on the clip map. Each of the four ways a shore can face is tried: the pan runs along the shore with
    // the waterline about a third of the way up from the beach, inside the map clamp. The wide hold sits over the pan's start
    // at the widest zoom with the beach along one edge. A stretch whose wide frame is not at least half sea comes last, so the
    // hold shows the swells coming in; then one whose close frames lack ClipLife brown kelp and reef under the veil, so the
    // soft surf half shows both; then the one whose wide frame holds the most sea. The marks are the map's natural ones.
    private static SurfClipPlan PlanSurfClip(BatchContext ctx, Map map, Dictionary<IntVec3, FloorMark> marks)
    {
        float aspect = Find.Camera.aspect;
        var size = map.Size;
        float wide = Mathf.Min(Find.CameraDriver.config.sizeRange.max, size.z / 2f, size.x / (2f * aspect)) - 0.25f;
        var field = WavesBridge.SurfFieldFor(map);
        if (field == null) { ctx.Setup("Developer found no surf field on the clip map"); return null; } // not translated
        bool Sea(IntVec3 c) => c.InBounds(map) && WavesBridge.IsSea(c.GetTerrain(map));
        bool Land(IntVec3 c) => c.InBounds(map) && !c.GetTerrain(map).IsWater;
        // Prefix sums over the map, so any frame's counts cost four lookups.
        int w = size.x, h = size.z;
        var seaSum = new int[w + 1, h + 1];
        var surfSum = new int[w + 1, h + 1];
        var kelpSum = new int[w + 1, h + 1];
        var reefSum = new int[w + 1, h + 1];
        int surfCells = 0;
        for (int x = 0; x < w; x++)
            for (int z = 0; z < h; z++)
            {
                var c = new IntVec3(x, 0, z);
                int s = 0, u = 0, k = 0, r = 0;
                if (Sea(c))
                {
                    s = 1;
                    if (Math.Max(WavesBridge.VeilStrength(field, x, z, false), WavesBridge.VeilStrength(field, x, z, true)) > SurfVeil)
                    {
                        u = 1;
                        surfCells++;
                        if (marks.TryGetValue(c, out var m))
                        {
                            k = m == FloorMark.KelpBrown ? 1 : 0;
                            r = m == FloorMark.Reef ? 1 : 0;
                        }
                    }
                }
                seaSum[x + 1, z + 1] = s + seaSum[x, z + 1] + seaSum[x + 1, z] - seaSum[x, z];
                surfSum[x + 1, z + 1] = u + surfSum[x, z + 1] + surfSum[x + 1, z] - surfSum[x, z];
                kelpSum[x + 1, z + 1] = k + kelpSum[x, z + 1] + kelpSum[x + 1, z] - kelpSum[x, z];
                reefSum[x + 1, z + 1] = r + reefSum[x, z + 1] + reefSum[x + 1, z] - reefSum[x, z];
            }
        int Sum(int[,] sum, Vector3 centre, float halfX, float halfZ)
        {
            int x0 = Mathf.Clamp(Mathf.CeilToInt(centre.x - halfX), 0, w), x1 = Mathf.Clamp(Mathf.FloorToInt(centre.x + halfX), 0, w);
            int z0 = Mathf.Clamp(Mathf.CeilToInt(centre.z - halfZ), 0, h), z1 = Mathf.Clamp(Mathf.FloorToInt(centre.z + halfZ), 0, h);
            return x1 <= x0 || z1 <= z0 ? 0 : sum[x1, z1] - sum[x0, z1] - sum[x1, z0] + sum[x0, z0];
        }

        (bool wideSea, bool life, int score, string note, SurfClipPlan plan) best = (false, false, -1, null, null);
        foreach (bool alongX in new[] { true, false })
            foreach (int seaward in new[] { 1, -1 })
            {
                int sizeA = alongX ? w : h, sizeC = alongX ? h : w;
                float HalfA(float s) => alongX ? s * aspect : s;
                float HalfC(float s) => alongX ? s : s * aspect;
                Vector3 Point(float a, float c) => alongX ? new Vector3(a, 0f, c) : new Vector3(c, 0f, a);
                var step = alongX ? new IntVec3(0, 0, seaward) : new IntVec3(seaward, 0, 0);
                // Waterline cells facing this way: sea with land on the landward side.
                var waterline = Enumerable.Range(0, sizeA).Select(_ => new List<int>()).ToArray();
                foreach (var c in map.AllCells)
                    if (Sea(c) && Land(c - step)) waterline[alongX ? c.x : c.z].Add(alongX ? c.z : c.x);
                float ha = HalfA(ClipCloseSize);
                float? Waterline(float a)
                {
                    var crosses = new List<int>();
                    for (int i = Mathf.Max(0, Mathf.CeilToInt(a - ha)); i <= Mathf.Min(sizeA - 1, Mathf.FloorToInt(a + ha)); i++) crosses.AddRange(waterline[i]);
                    if (crosses.Count < ha) return null;
                    crosses.Sort();
                    return crosses[crosses.Count / 2];
                }
                float Cross(float line, float s, float k) => Mathf.Clamp(line + seaward * k * HalfC(s), HalfC(s), sizeC - HalfC(s));
                for (float a = Mathf.Ceil(ha); a + ClipPanCells <= sizeA - ha; a += 2)
                {
                    int surf = int.MaxValue, life = int.MaxValue;
                    var counts = new List<string>();
                    var centres = new Vector3[3];
                    float first = 0, last = 0;
                    for (int n = 0; n < 3; n++)
                    {
                        float at = a + n * ClipPanCells / 2f;
                        if (Waterline(at) is not { } line) { surf = -1; break; }
                        if (n == 0) first = line;
                        if (n == 2) last = line;
                        centres[n] = Point(at, Cross(line, ClipCloseSize, 0.3f));
                        int u = Sum(surfSum, centres[n], ClipCloseSize * aspect, ClipCloseSize);
                        int k = Sum(kelpSum, centres[n], ClipCloseSize * aspect, ClipCloseSize);
                        int r = Sum(reefSum, centres[n], ClipCloseSize * aspect, ClipCloseSize);
                        surf = Math.Min(surf, u);
                        life = Math.Min(life, Math.Min(k, r));
                        counts.Add($"{u} surf/{k} kelp/{r} reef");
                    }
                    // Each close frame must show the surf, not just a sliver of it.
                    if (surf < ClipCloseSize * ClipCloseSize || Math.Abs(last - first) > ClipPanCells * 0.6f) continue;
                    // Past the edge, the wide hold straddles the map edge nearest the pan along the shore, so the coast and the
                    // sea run on out of the map (a bay's open sea can be the whole map away, run 20261122-173403).
                    float wideAlong = Mathf.Clamp(a, HalfA(wide), sizeA - HalfA(wide));
                    if (EndlessHorizon) wideAlong = a < sizeA / 2f ? 0.3f * HalfA(wide) : sizeA - 0.3f * HalfA(wide);
                    var wideCentre = Point(wideAlong, Cross(first, wide, 0.55f));
                    int sea = Sum(seaSum, wideCentre, wide * aspect, wide);
                    // Counted over the part of the frame inside the map.
                    float inMap = (Mathf.Min(w, wideCentre.x + wide * aspect) - Mathf.Max(0f, wideCentre.x - wide * aspect)) *
                                  (Mathf.Min(h, wideCentre.z + wide) - Mathf.Max(0f, wideCentre.z - wide));
                    float seaShare = sea / Mathf.Max(1f, inMap);
                    bool wideSea = seaShare >= 0.5f, enoughLife = life >= ClipLife;
                    // With enough sea life the most sea wins; short of it, the most life.
                    int score = enoughLife ? sea : life;
                    if (best.plan != null && (wideSea, enoughLife, score).CompareTo((best.wideSea, best.life, best.score)) <= 0) continue;
                    best = (wideSea, enoughLife, score, $"the shore runs along {(alongX ? "x" : "z")} with the sea at {(seaward > 0 ? "+" : "-")}{(alongX ? "z" : "x")}; " +
                                            $"start/middle/end frames {string.Join(", ", counts)}; wide frame {seaShare:P0} sea", // not translated
                        new SurfClipPlan { Wide = wideCentre, WideSize = wide, PanFrom = centres[0], PanTo = centres[2], Marks = marks });
                }
            }
        if (best.plan == null)
        {
            ctx.Setup("Developer found no stretch of shore with room for the clip's pan"); // not translated
            return null;
        }
        ctx.Setup($"Developer planned the clip's camera: {surfCells} sea cells under the surf veil; {best.note}; " +
                  $"wide hold at {best.plan.Wide} size {wide:0.#}, pan {best.plan.PanFrom} to {best.plan.PanTo} at size {ClipCloseSize:0.#}"); // not translated
        return best.plan;
    }

    // Removes every pawn on the map (wild animals wander in, and a long clock jump can bring visitors), and holds the weather clear.
    private static void ClearForClip(Map map)
    {
        if (map.mapPawns.AllPawnsSpawnedCount > 0)
            foreach (var p in map.mapPawns.AllPawnsSpawned.ToList()) p.Destroy();
        if (map.weatherManager.curWeather != WeatherDefOf.Clear) map.weatherManager.curWeather = map.weatherManager.lastWeather = WeatherDefOf.Clear;
    }

    private IEnumerable<Wait> SurfClip(BatchContext ctx, Shot s, SurfClipPlan plan)
    {
        if (!WavesBridge.SoftSurfAvailable) { s.Problem = "soft surf lookups are missing"; yield break; } // not translated
        if (plan == null) { s.Problem = "no shore planned for the clip"; yield break; } // not translated
        var map = ctx.Map;
        var tile = map.Tile;
        float longitude = Find.WorldGrid.LongLatOf(tile).x;
        var tm = Find.TickManager;
        map.weatherManager.curWeather = map.weatherManager.lastWeather = WeatherDefOf.Clear;
        map.weatherDecider.DisableRainFor(GenDate.TicksPerDay * 3);
        var keys = plan.Keys;
        PromoCamera.Script(keys);
        yield return Wait.Frames(20);
        s.Start = Now();
        foreach (var (take, glow) in new[] { ("golden", GoldenGlow), ("earlier", EarlierGlow) }) // not translated
        {
            if (take != "golden") JumpTo(ctx, tile, AfternoonTick(tile, (GenDate.DayOfYear(tm.TicksAbs, longitude) + 1) % GenDate.DaysPerYear, glow), take); // not translated
            // Both passes start from the same tick, so the sun, the clouds and Waves' tick-driven motion match.
            int startTick = tm.TicksGame;
            foreach (bool on in new[] { false, true })
            {
                tm.DebugSetTicksGame(startTick);
                ClearForClip(map);
                SoftSurf.SetForSession(on);
                // Waves' surf over a bare floor, soft surf over the map's own reef and kelp.
                SetClipFloor(ctx, map, plan.Marks, bare: !on);
                PromoCamera.Script(keys);
                // A moment for soft surf's layers to rebuild before the pass counts.
                foreach (var w in Film(s, () => false, 0, () => ClearForClip(map), tail: PassPreRoll)) yield return w;
                if (SoftSurf.Applied != on) { s.Problem = $"soft surf was {(SoftSurf.Applied ? "applied" : "not applied")} in the {take} {(on ? "soft" : "Waves")} pass"; break; } // not translated
                string mark = take + (on ? "-on" : "-off"); // not translated
                float glowAtStart = GenCelestial.CurCelestialSunGlow(map), hourAtStart = GenDate.HourFloat(tm.TicksAbs, longitude);
                PromoCamera.Roll();
                s.Mark(mark);
                double until = Now() + PassSeconds + PassTail;
                foreach (var w in Film(s, () => Now() >= until, int.MaxValue, () => ClearForClip(map), tail: 0)) yield return w;
                s.Mark(mark + "-end"); // not translated
                ctx.Setup($"Developer filmed the clip's {take} {(on ? "soft surf" : "Waves' surf")} pass from {hourAtStart:0.00}h to {GenDate.HourFloat(tm.TicksAbs, longitude):0.00}h, " +
                          $"sun glow {glowAtStart:0.00} to {GenCelestial.CurCelestialSunGlow(map):0.00}"); // not translated
            }
            if (s.Problem != null) break;
        }
        if (s.Problem == null && EndlessHorizon)
            foreach (var w in ZoomedOut(ctx, s, plan, map)) yield return w;
        SoftSurf.SetForSession(null);
    }

    // The user, 2026-11-22: a fully zoomed-out still with and without Endless Horizon, and a zoomed-out video of soft surf
    // past the edge. One camera at the game's furthest zoom over the clip's wide hold, which straddles the map edge: soft
    // surf on, then Endless Horizon's own draw breaker set so the same frame shows the hard edge.
    private const double ZoomedOutSeconds = 12.0, ZoomedOutOffSeconds = 4.0;

    // The frame where the coast crosses a map edge (the user, 2026-11-22: the open-sea edge showed too little), so the
    // coast and its surf visibly run on past it. The edge sits about two thirds across the frame, as in the clip's wide hold.
    // `outward` is the unit step out across that edge.
    // With `avoidSand`, only a stretch with no beach sand on its last few rows will do (see the score): past the edge Endless
    // Horizon draws grey-blue ground where the map has sand there, which ended the sand in a stepped grey line in round 2's
    // opening and edge shots (and round 1's thinning shot).
    private static Vector3 CoastAtEdge(Map map, float size, out string where, out Vector3 outward, bool avoidSand = false)
    {
        const int SandRows = 2;
        int Step = avoidSand ? 2 : 6;
        float aspect = Find.Camera.aspect;
        int w = map.Size.x, h = map.Size.z;
        bool Water(int x, int z) => map.terrainGrid.TerrainAt(new IntVec3(x, 0, z)).IsWater;
        bool Sand(int x, int z) => map.terrainGrid.TerrainAt(new IntVec3(x, 0, z)).defName.Contains("Sand"); // not translated
        var best = (score: int.MinValue, centre: new Vector3(w / 2f, 0f, h / 2f), where: "the map centre", outward: Vector3.zero); // not translated
        // Each edge as (vertical, at the low side); along it the frame spans its half-extent on either side.
        foreach (var (vertical, low) in new[] { (true, true), (true, false), (false, true), (false, false) })
        {
            float halfAlong = vertical ? size : size * aspect, halfAcross = vertical ? size * aspect : size;
            int length = vertical ? h : w;
            for (int p = (int)halfAlong; p <= length - (int)halfAlong; p += Step)
            {
                // Water and land along the border row inside the frame: the most even split is a coast crossing the edge
                // near the frame's middle, not one running along it.
                int water = 0, land = 0, across = low ? 0 : (vertical ? w : h) - 1;
                for (int t = p - (int)halfAlong; t < p + (int)halfAlong; t++)
                    if (vertical ? Water(across, t) : Water(t, across)) water++; else land++;
                int sand = 0;
                if (avoidSand)
                    for (int r = 0; r < SandRows; r++)
                    {
                        int row = low ? r : (vertical ? w : h) - 1 - r;
                        for (int t = p - (int)(PromoCrop * halfAlong); t < p + (int)(PromoCrop * halfAlong); t++)
                            if (vertical ? Sand(row, t) : Sand(t, row)) sand++;
                    }
                int score = Math.Min(water, land);
                if (avoidSand)
                {
                    // No sand on the border at all (any beach crossing the edge showed the grey line, round 2's fifth run),
                    // then the most even split of land and sea in the part of the cropped frame inside the map, so the coast
                    // shows inside while sea runs on past the edge.
                    int frameLand = 0, frameWater = 0;
                    int deep = (int)((0.3f + PromoCrop) * halfAcross), wide = (int)(PromoCrop * halfAlong);
                    for (int d = 0; d < deep; d += 2)
                    {
                        int row = low ? d : (vertical ? w : h) - 1 - d;
                        if (row < 0 || row >= (vertical ? w : h)) continue;
                        for (int t = Math.Max(0, p - wide); t < Math.Min(length, p + wide); t += 2)
                            if (vertical ? Water(row, t) : Water(t, row)) frameWater++; else frameLand++;
                    }
                    score = sand > 0 ? -sand : Math.Min(frameLand, frameWater);
                }
                if (score <= best.score) continue;
                float inside = 0.3f * halfAcross, a = low ? inside : (vertical ? w : h) - inside;
                var c = vertical ? new Vector3(a, 0f, p) : new Vector3(p, 0f, a);
                var outwards = (vertical ? Vector3.right : Vector3.forward) * (low ? -1f : 1f);
                best = (score, c, $"the {(vertical ? (low ? "west" : "east") : (low ? "south" : "north"))} edge at {p}, {water} water and {land} land cells on the border" + (avoidSand ? $", {sand} sand cells near it" : ""), outwards); // not translated
            }
        }
        where = best.where;
        outward = best.outward;
        return best.centre;
    }

    private IEnumerable<Wait> ZoomedOut(BatchContext ctx, Shot s, SurfClipPlan plan, Map map)
    {
        var failed = AccessTools.Field("EndlessHorizon.Patch_DrawClippers:failed"); // not translated
        float size = Find.CameraDriver.config.sizeRange.max;
        ClearForClip(map);
        SoftSurf.SetForSession(true);
        SetClipFloor(ctx, map, plan.Marks, bare: false);
        var centre = CoastAtEdge(map, size, out string where, out _);
        ctx.Setup($"Developer aimed the zoomed-out camera at {where}"); // not translated
        PromoCamera.Script(new[] { (0.0, centre, size) });
        foreach (var w in Film(s, () => false, 0, () => ClearForClip(map), tail: PassPreRoll)) yield return w;
        foreach (var (mark, seconds, edgeOff) in new[] { ("zoomed-out", ZoomedOutSeconds, false), ("zoomed-out-no-horizon", ZoomedOutOffSeconds, true) }) // not translated
        {
            failed?.SetValue(null, edgeOff);
            s.Mark(mark);
            double until = Now() + seconds;
            foreach (var w in Film(s, () => Now() >= until, int.MaxValue, () => ClearForClip(map), tail: 0)) yield return w;
            s.Mark(mark + "-end"); // not translated
        }
        failed?.SetValue(null, false);
        ctx.Setup($"Developer filmed the clip's spot at camera size {size:0} with soft surf on, {ZoomedOutSeconds:0} s with Endless Horizon drawing and " +
                  $"{ZoomedOutOffSeconds:0} s with its draw breaker (Patch_DrawClippers.failed) set"); // not translated
    }

    // 5. A snorkeler floating for recreation, with no zone; the camera follows them.
    private IEnumerable<Wait> Snorkeler(BatchContext ctx, Shot s, Spot spot)
    {
        var pawn = Kit.Worker(ctx, spot.Shore, WorkTypeDefOf.Cleaning);
        pawn.workSettings.SetPriority(WorkTypeDefOf.Cleaning, 0);
        pawn.equipment.DestroyAllEquipment();
        pawn.inventory.DestroyAll();
        Wear(pawn, new[] { DiveGearDefOf.Spearfishing_GlassMask, DiveGearDefOf.Spearfishing_Snorkel, Kit.Def("Spearfishing_WoodenFins") }); // not translated
        for (int h = 0; h < 24; h++) pawn.timetable.SetAssignment(h, TimeAssignmentDefOf.Joy);
        foreach (var kind in DefDatabase<JoyKindDef>.AllDefsListForReading.Where(k => k != SpearfishingDefOf.Spearfishing_Swimming))
            pawn.needs.joy.tolerances.Notify_JoyGained(1f, kind);
        pawn.needs.joy.CurLevel = 0.4f;
        ctx.Setup($"Developer set {pawn.LabelShort}'s work off, gave them mask, snorkel and fins, set every hour to recreation and made them bored of other recreation"); // not translated
        PromoCamera.Follow(pawn);
        foreach (var w in Settle(s)) yield return w;
        int inTrip = 0;
        void Watch()
        {
            if (pawn.jobs.curDriver is not JobDriver_Snorkel d) return;
            inTrip++;
            s.Mark("snorkel"); // not translated
            if (d.Submerged) s.Mark("freedive"); // not translated
        }
        // About 25 seconds of snorkeling is plenty for the edit.
        foreach (var w in Film(s, () => inTrip > 1500, 9000, Kit.All(Watch, HoldRestedAndWarm(pawn), () => { if (pawn.needs.joy.CurLevel > 0.9f) pawn.needs.joy.CurLevel = 0.5f; }), tail: 0.5))
            yield return w;
        if (inTrip == 0) s.Problem = "the pawn never snorkeled"; // not translated
    }

    // 6. Gear: a close look at a diver in mask, snorkel and fins with a steel spear, who then walks into the water.
    private IEnumerable<Wait> Gear(BatchContext ctx, Shot s, Spot spot)
    {
        var diver = Diver(ctx, spot.Shore, DiveGearDefOf.Spearfishing_SteelPoleSpear,
            DiveGearDefOf.Spearfishing_GlassMask, DiveGearDefOf.Spearfishing_Snorkel, Kit.Def("Spearfishing_WoodenFins")); // not translated
        diver.drafter.Drafted = true;
        var zone = Zone(ctx, spot.Water);
        if (zone == null) { s.Problem = "no zone"; yield break; } // not translated
        PromoCamera.Follow(diver, close: true);
        foreach (var w in Settle(s)) yield return w;
        s.Mark("pose"); // not translated
        var hold = HoldRestedAndWarm(diver);
        foreach (var w in Film(s, () => false, 0, hold, tail: 2.5)) yield return w;
        diver.drafter.Drafted = false;
        s.Mark("go"); // not translated
        bool Under() => diver.jobs.curDriver is JobDriver_SeaTrip { Submerged: true };
        foreach (var w in Film(s, Under, 4000, hold, tail: 2.5)) yield return w;
        if (!Under() && diver.jobs.curDriver is not JobDriver_SeaTrip) s.Problem = "the diver never went out"; // not translated
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
    }

    // ---- Ticket 46, round 2: the visuals and balance sections -----------------------------------------------------------

    private const double SeafloorSeconds = 9.0, EdgeSeconds = 9.0, BalanceSeconds = 16.0;
    // UI scale 2 for the balance shot: at 1.5 the pane's text was about 20 pixels high in the cut (round 2's first run).
    private const float SeafloorDrift = 3f, EdgeSize = 16f, BalanceSize = 14f, BalanceStock = 0.72f, BalanceUIScale = 2f;

    // Plays a scripted camera move: a moment on its first keyframe for the sections to build, then the move, marking `mark`
    // when it starts.
    private static IEnumerable<Wait> Scripted(Shot s, (double at, Vector3 centre, float size)[] keys, string mark, double seconds)
    {
        PromoCamera.Script(keys);
        foreach (var w in Settle(s)) yield return w;
        foreach (var w in Film(s, () => false, 0, () => { }, tail: 1.0)) yield return w;
        PromoCamera.Roll();
        s.Mark(mark);
        double until = Now() + seconds;
        foreach (var w in Film(s, () => Now() >= until, int.MaxValue, () => { }, tail: 0)) yield return w;
    }

    // The sea floor's brown kelp and reef under soft surf's veil: the middle of the cold coast's richest stretch of brown kelp,
    // one size out from the closest zoom, with a slow drift along it so the kelp's sway and the veil's motion read against the
    // floor. (The stretch with the most reef of any kind showed mostly reef blotches in round 2's first run.)
    private IEnumerable<Wait> Seafloor(BatchContext ctx, Shot s, CellRect frame)
    {
        if (frame.Area == 0) { s.Problem = "no brown kelp framed on the cold coast"; yield break; } // not translated
        float size = Find.CameraDriver.config.sizeRange.min + 1f;
        var centre = frame.CenterVector3;
        centre.y = 0f;
        var drift = new Vector3(SeafloorDrift, 0f, 0f);
        ctx.Setup($"Developer framed the sea floor's reef and kelp {frame} at camera size {size:0.#}"); // not translated
        foreach (var w in Scripted(s, new[] { (0.0, centre - drift, size), (SeafloorSeconds, centre + drift, size) }, "seafloor", SeafloorSeconds)) // not translated
            yield return w;
    }

    // Fish shoaling round a diver on the swim out and the first dives, the camera following at the closest zoom. Marks as
    // the diver shot does.
    private IEnumerable<Wait> Shoal(BatchContext ctx, Shot s, Spot spot)
    {
        var diver = Diver(ctx, spot.Shore, SpearfishingDefOf.Spearfishing_PoleSpear, DiveGearDefOf.Spearfishing_GlassMask);
        if (Zone(ctx, spot.Water) == null) { s.Problem = "no zone"; yield break; } // not translated
        PromoCamera.Follow(diver, close: true);
        foreach (var w in Settle(s)) yield return w;
        // Thirty seconds covers the swim out and the first dives.
        foreach (var w in Trip(ctx, s, diver, 1800, tail: 0.5)) yield return w;
    }

    // Soft surf, reef and kelp carrying on past the map edge under Endless Horizon: a slow pan out across the edge where the
    // coast crosses it, ending with the frame's middle past the edge.
    private IEnumerable<Wait> Edge(BatchContext ctx, Shot s)
    {
        var map = ctx.Map;
        if (!HorizonBridge.EdgeActive(map)) { s.Problem = "Endless Horizon's edge is not active on the sea map"; yield break; } // not translated
        var from = CoastAtEdge(map, EdgeSize, out string where, out var outward, avoidSand: true);
        float halfAcross = Mathf.Abs(outward.x) > 0f ? EdgeSize * Find.Camera.aspect : EdgeSize;
        var to = from + outward * (0.6f * halfAcross);
        ctx.Setup($"Developer aimed the edge pan at {where}, size {EdgeSize:0}, from {from} to {to}"); // not translated
        foreach (var w in Scripted(s, new[] { (0.0, from, EdgeSize), (EdgeSeconds, to, EdgeSize) }, "edge", EdgeSeconds)) yield return w; // not translated
    }

    // The balance section: a part-fished spearfishing zone, selected with its overlay drawn and the inspect pane open, so the
    // fish stock, regrowth a day and fish-down limit show; a diver works it. The harness hides the UI while recording, so this
    // shot shows it, at a larger UI scale so the pane reads in the edit, which crops this shot's bottom-left (promo.py).
    private IEnumerable<Wait> Balance(BatchContext ctx, Shot s, Spot spot)
    {
        Pawn diver = null;
        Zone_Spearfishing zone = null;
        if (!SetUp(s, () =>
            {
                diver = Diver(ctx, spot.Shore, SpearfishingDefOf.Spearfishing_PoleSpear, DiveGearDefOf.Spearfishing_GlassMask);
                zone = Zone(ctx, spot.Water) ?? throw new SetupException("no zone"); // not translated
                // Part fished, so the pane shows regrowth: a full water gains nothing a day.
                for (int n = 0; n < 5000 && zone.FishStockFraction > BalanceStock; n++) zone.TakeCatch(zone.Cells.RandomElement(), 0.5f);
                ctx.Setup($"Developer drew the zone's stock down to {zone.FishStockFraction:P0} (fish-down limit {zone.FishDownLimit:P0})"); // not translated
            })) yield break;
        var hideUI = AccessTools.Field(typeof(RunRecording), "hideUI"); // not translated
        object hidden = hideUI?.GetValue(null);
        float scale = Prefs.UIScale;
        bool zones = Find.PlaySettings.showZones;
        // The bottom button bar and every tooltip stay hidden: the mouse rests wherever the window left it, and in round 2's
        // second run it sat on the Architect button, whose tooltip covered the pane.
        var quiet = new Harmony(Harness.Settings.HarmonyId + ".promo-balance"); // not translated
        try
        {
            int skipped = 0;
            foreach (var onGUI in new[] { AccessTools.Method("RimWorld.MainButtonsRoot:MainButtonsOnGUI"), AccessTools.Method("Verse.TooltipHandler:DoTooltipGUI") }) // not translated
                if (onGUI != null) { quiet.Patch(onGUI, prefix: new HarmonyMethod(typeof(PromoBatch), nameof(SkipOnGUI))); skipped++; }
            ctx.Setup($"Developer hid {skipped} of 2 UI parts (the bottom button bar, tooltips)"); // not translated
            Find.PlaySettings.showZones = true;
            hideUI?.SetValue(null, false);
            Prefs.UIScale = BalanceUIScale;
            void Selected()
            {
                if (Find.Selector.IsSelected(zone)) return;
                Find.Selector.ClearSelection();
                Find.Selector.Select(zone, playSound: false);
                Find.MainTabsRoot.SetCurrentTab(MainButtonDefOf.Inspect, playSound: false);
            }
            Selected();
            // The zone sits right of and a little above the screen's middle, clear of the pane in the cropped bottom-left.
            var centre = new Vector3((float)zone.Cells.Average(c => c.x) + 0.5f, 0f, (float)zone.Cells.Average(c => c.z) + 0.5f);
            PromoCamera.At(centre + new Vector3(0.25f * BalanceSize, 0f, 0.1f * BalanceSize), BalanceSize);
            ctx.Setup($"Developer selected the zone, showed zones and the UI at scale {BalanceUIScale} and opened the inspect pane"); // not translated
            foreach (var w in Settle(s)) yield return w;
            s.Mark("balance"); // not translated
            double until = Now() + BalanceSeconds;
            foreach (var w in Film(s, () => Now() >= until, int.MaxValue, Kit.All(Selected, HoldRestedAndWarm(diver)), tail: 0)) yield return w;
        }
        finally
        {
            quiet.UnpatchAll(quiet.Id);
            Find.Selector.ClearSelection();
            Prefs.UIScale = scale;
            if (hidden != null) hideUI.SetValue(null, hidden);
            Find.PlaySettings.showZones = zones;
            diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        }
    }

    private static bool SkipOnGUI() => false;

    // Runs a shot's set-up, turning a setup failure into the shot's problem so the shots after it still film. Set-up lives
    // outside the shots' iterators, which can't yield inside a try with a catch.
    private static bool SetUp(Shot s, Action setUp)
    {
        try
        {
            setUp();
            return true;
        }
        catch (Exception e) when (e is SetupException or InvalidOperationException or NullReferenceException or ArgumentException)
        {
            s.Problem = "set-up failed: " + e.Message; // not translated
            return false;
        }
    }

    // Clears hypothermia, as HoldRestedAndWarm does, but leaves Rest alone.
    private static Action WarmOnly(Pawn pawn) => () =>
    {
        var chill = pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia);
        if (chill != null) pawn.health.RemoveHediff(chill);
    };

    // 6a. Wetsuit: on the cold kelp coast, a diver in the thermal wetsuit (tickets 10 and gear tiers 10) poses on the beach,
    // then wades into cold water and dives over the kelp. Their other clothes come off so the suit, on the skin layer, shows.
    private IEnumerable<Wait> Wetsuit(BatchContext ctx, Shot s, Spot spot)
    {
        if (spot == null) { s.Problem = "the cold coast has no swimmable kelp to zone"; yield break; } // not translated
        Pawn diver = null;
        if (!SetUp(s, () =>
            {
                diver = Diver(ctx, spot.Shore, DiveGearDefOf.Spearfishing_SteelPoleSpear);
                diver.apparel.DestroyAll();
                Wear(diver, new[] { Kit.Def("Spearfishing_ThermalWetsuit"), DiveGearDefOf.Spearfishing_GlassMask, DiveGearDefOf.Spearfishing_Snorkel, Kit.Def("Spearfishing_WoodenFins") }); // not translated
                // Cold, but above the suited diver's limit with room for the trip's safety margin.
                float limit = WavesBridge.WaterColdLimit(diver);
                float water = Mathf.Min(8f, limit + 8f);
                TestTemperature.SetValue(null, water);
                ctx.Setup($"Developer dressed {diver.LabelShort} in only a thermal wetsuit, glass mask, snorkel and wooden fins; their water cold limit is " +
                          $"{limit:0.#} C, and Waves' test temperature (the water) is {water:0.#} C"); // not translated
                diver.drafter.Drafted = true;
                if (Zone(ctx, spot.Water) == null) throw new SetupException("no zone"); // not translated
            })) yield break;
        PromoCamera.Follow(diver, close: true);
        foreach (var w in Settle(s)) yield return w;
        s.Mark("pose"); // not translated
        var hold = HoldRestedAndWarm(diver);
        foreach (var w in Film(s, () => false, 0, hold, tail: 2.5)) yield return w;
        diver.drafter.Drafted = false;
        s.Mark("go"); // not translated
        var map = ctx.Map;
        void Watch()
        {
            if (!SpearfishingUtility.IsDryLand(map, diver.Position)) s.Mark("wade"); // not translated
            if (diver.jobs.curDriver is JobDriver_DiveTrip { Submerged: true }) s.Mark("submerged"); // not translated
        }
        foreach (var w in Film(s, () => s.Has("submerged"), 5000, Kit.All(Watch, hold), tail: 2.5)) yield return w;
        if (!s.Has("wade")) s.Problem = "the wetsuit diver never went into the water"; // not translated
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
    }

    // 6b. Buoy: a diver in the foam buoy (gear tiers 06) is exhausted at sea after a catch and floats home slowly, kept afloat
    // (ticket 08's float home). The buoy has no worn graphic; the slow swim home is what shows.
    private IEnumerable<Wait> BuoyShot(BatchContext ctx, Shot s, Spot spot)
    {
        Pawn diver = null;
        if (!SetUp(s, () =>
            {
                diver = Diver(ctx, spot.Shore, SpearfishingDefOf.Spearfishing_PoleSpear, Kit.Def("Spearfishing_FoamBuoy"), DiveGearDefOf.Spearfishing_GlassMask); // not translated
                if (Zone(ctx, spot.Water) == null) throw new SetupException("no zone"); // not translated
            })) yield break;
        PromoCamera.Follow(diver);
        foreach (var w in Settle(s)) yield return w;
        bool tired = false;
        void Watch()
        {
            if (diver.jobs.curDriver is JobDriver_DiveTrip d && d.FishOnStringer > 0) s.Mark("catch"); // not translated
            if (Buoy.FloatingHome(diver)) s.Mark("float"); // not translated
            if (s.Has("float") && diver.Spawned && SpearfishingUtility.IsDryLand(diver.Map, diver.Position)) s.Mark("ashore"); // not translated
        }
        void Hold()
        {
            if (!tired) HoldRestedAndWarm(diver)();
            else WarmOnly(diver)();
        }
        // Out to the zone and the first catch, then the developer drains Rest below Waves' knockout step, as the buoy batch does.
        foreach (var w in Film(s, () => s.Has("catch") && diver.Swimming && diver.jobs.curDriver is JobDriver_DiveTrip { Submerged: false }, 9000,
                     Kit.All(Watch, Hold), tail: 0.5)) yield return w;
        if (!s.Has("catch")) { s.Problem = "the buoy diver caught nothing"; yield break; } // not translated
        tired = true;
        diver.needs.rest.CurLevel = 0.02f;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        s.Mark("tired"); // not translated
        ctx.Setup($"Developer lowered {diver.LabelShort}'s Rest to 0.02 at sea, below Waves' knockout step"); // not translated
        foreach (var w in Film(s, () => s.Has("ashore"), 6000, Kit.All(Watch, Hold), tail: 1.5)) yield return w;
        if (!s.Has("float")) s.Problem = "the exhausted diver never floated home"; // not translated
    }

    // 7. Shark: a pole-spear diver on deep ocean meets a shark on the first deep dive (the chance forced to 100%, as the shark
    // batch does), which bites, takes the catch and sends them home.
    private IEnumerable<Wait> Shark(BatchContext ctx, Shot s, Spot spot)
    {
        if (spot == null) { s.Problem = "no swimmable deep ocean within reach"; yield break; } // not translated
        Pawn diver = null;
        if (!SetUp(s, () =>
            {
                diver = Diver(ctx, spot.Shore, SpearfishingDefOf.Spearfishing_PoleSpear, DiveGearDefOf.Spearfishing_GlassMask, Kit.Def("Spearfishing_WoodenFins")); // not translated
                if (Zone(ctx, spot.Water) == null) throw new SetupException("no zone"); // not translated
                SharkBatch.Active = true;
                SharkEncounter.ForcedChance = 1f;
                ctx.Setup("Developer forced the shark chance to 100% for this shot"); // not translated
            })) yield break;
        PromoCamera.Follow(diver);
        foreach (var w in Settle(s)) yield return w;
        int encounters = SharkEncounter.Encounters, bites = SharkEncounter.Bites;
        var map = ctx.Map;
        void Watch()
        {
            if (!SpearfishingUtility.IsDryLand(map, diver.Position)) s.Mark("wade"); // not translated
            if (diver.jobs.curDriver is JobDriver_DiveTrip { Submerged: true } && SharkEncounter.IsSharkWater(map, diver.Position)) s.Mark("deep"); // not translated
            if (SharkEncounter.Encounters > encounters) s.Mark("shark"); // not translated
            if (SharkEncounter.Bites > bites)
            {
                s.Mark("bite"); // not translated
                diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
            }
        }
        foreach (var w in Film(s, () => s.Has("bite"), 20000, Kit.All(Watch, HoldRestedAndWarm(diver)), tail: 5)) yield return w;
        SharkBatch.Active = false;
        SharkEncounter.ForcedChance = 0f;
        if (!s.Has("shark")) s.Problem = "no shark came"; // not translated
    }

    // 8a. Hatchery: a powered, fed hatchery near the shore fills a pail of fry, and a hauler carries it to the water's edge and
    // releases it (fish recovery ticket 04).
    private IEnumerable<Wait> HatcheryShot(BatchContext ctx, Shot s, Spot spot)
    {
        var map = ctx.Map;
        Thing hatchery = null;
        CompHatchery comp = null;
        Pawn hauler = null;
        if (!SetUp(s, () =>
            {
                var def = HatcheryDefOf.Spearfishing_Hatchery;
                var site = DrySite(map, spot.Shore, def.Size, 3f);
                if (!site.IsValid) throw new SetupException("no clear dry ground for the hatchery near the shore"); // not translated
                hatchery = Kit.Place(ctx, def, site, Rot4.North, null);
                comp = hatchery.TryGetComp<CompHatchery>();
                Kit.HoldPower(ctx, hatchery, true);
                var feed = hatchery.TryGetComp<CompRefuelable>();
                feed.Refuel(feed.Props.fuelCapacity);
                var start = GenRadial.RadialCellsAround(hatchery.InteractionCell, 4f, false).First(c => c.InBounds(map) && c.Standable(map) && !c.GetTerrain(map).IsWater);
                hauler = Kit.Worker(ctx, start, WorkTypeDefOf.Hauling);
                ctx.Setup($"Developer filled the hatchery with {feed.Fuel:0} feed; its water is {comp.TargetCell}"); // not translated
            })) yield break;
        PromoCamera.Follow(hauler);
        foreach (var w in Settle(s)) yield return w;
        var hold = HoldRestedAndWarm(hauler);
        s.Mark("hatchery"); // not translated
        foreach (var w in Film(s, () => false, 0, hold, tail: 1.5)) yield return w;
        // The last of the batch on the rare tick's own path: most of the 3-day cycle is skipped, as the hatchery batch does.
        comp.Progress = 0.9999f;
        comp.Advance(GenTicks.TickRareInterval);
        Thing pail = map.listerThings.ThingsOfDef(HatcheryDefOf.Spearfishing_FryBatch).FirstOrDefault();
        if (pail == null) { s.Problem = "the hatchery filled no pail"; yield break; } // not translated
        s.Mark("pail"); // not translated
        ctx.Setup($"Developer set the batch to 99.99% and ran one rare tick of filling: a fry pail at {pail.Position}"); // not translated
        void Watch()
        {
            if (hauler.carryTracker.CarriedThing == pail) s.Mark("carry"); // not translated
            if (pail.Destroyed) s.Mark("release"); // not translated
        }
        foreach (var w in Film(s, () => pail.Destroyed, 6000, Kit.All(Watch, hold), tail: 2)) yield return w;
        if (!s.Has("release")) s.Problem = "the hauler never released the fry"; // not translated
    }

    // The standable dry cell nearest `from`, at least `minDistance` away, where a building of `size` fits on clear ground.
    private static IntVec3 DrySite(Map map, IntVec3 from, IntVec2 size, float minDistance)
    {
        bool Clear(IntVec3 c) => c.InBounds(map) && !c.Fogged(map) && !c.Roofed(map) && c.Standable(map) && !c.GetTerrain(map).IsWater &&
                                 c.GetTerrain(map).affordances.Contains(TerrainAffordanceDefOf.Heavy) && !c.InNoBuildEdgeArea(map) &&
                                 !c.GetThingList(map).Any(t => t.def.category is ThingCategory.Building or ThingCategory.Item or ThingCategory.Pawn);
        foreach (var c in GenRadial.RadialCellsAround(from, 14f, true))
        {
            if (c.DistanceTo(from) < minDistance) continue;
            var rect = GenAdj.OccupiedRect(c, Rot4.North, size).ExpandedBy(1);
            if (!rect.Cells.All(Clear)) continue;
            foreach (var plant in rect.Cells.SelectMany(x => x.GetThingList(map)).OfType<Plant>().Distinct().ToList()) plant.Destroy();
            return c;
        }
        return IntVec3.Invalid;
    }

    // 8b. Artificial reef: a patch of artificial reefs on bare sea floor near the shore, god-mode built, growing through its
    // stages until the frames go and the floor is reef (fish recovery ticket 02). Most of the 15 days pass through
    // CompArtificialReef.Advance, which the long tick calls, in steps a few seconds apart. A fixed frame.
    private IEnumerable<Wait> Reef(BatchContext ctx, Shot s, Spot spot)
    {
        var map = ctx.Map;
        var reefs = new List<CompArtificialReef>();
        CellRect patch = default;
        if (!SetUp(s, () =>
            {
                var floor = MapComponent_FishStock.Of(map);
                bool Bare(IntVec3 c) => c.InBounds(map) && !c.InNoBuildEdgeArea(map) && WavesBridge.IsSwimmableFishingWater(map, c) && WavesBridge.IsSea(c.GetTerrain(map)) &&
                                        floor.MarkAt(c) == FloorMark.Bare && !c.GetThingList(map).Any();
                var centre = GenRadial.RadialCellsAround(spot.Shore, 20f, false)
                    .FirstOrDefault(c => c.DistanceTo(spot.Shore) >= 4f && CellRect.CenteredOn(c, 1).Cells.All(Bare));
                if (!centre.IsValid || centre == default) throw new SetupException("no 3x3 of bare swimmable sea floor near the shore"); // not translated
                patch = CellRect.CenteredOn(centre, 1);
                foreach (var c in patch.Cells) reefs.Add(Kit.Place(ctx, ArtificialReef.Def, c, Rot4.North, null, quiet: true).TryGetComp<CompArtificialReef>());
                ctx.Setup($"God-mode built {reefs.Count} artificial reefs on bare sea floor at {patch}, {spot.Shore.DistanceTo(centre):0} cells from the shore"); // not translated
            })) yield break;
        PromoCamera.Fit(patch.ExpandedBy(3), 0f);
        foreach (var w in Settle(s)) yield return w;
        string[] stages = { "built", "half", "nearly", "reef" }; // not translated
        float[] grown = { 0f, 0.4f, 0.75f, 1f };
        for (int i = 0; i < stages.Length; i++)
        {
            foreach (var r in reefs.Where(r => r.parent.Spawned)) r.Advance(Mathf.RoundToInt(grown[i] * r.TicksToReef) - r.TicksGrown);
            s.Mark(stages[i]);
            foreach (var w in Film(s, () => false, 0, () => { }, tail: 2.5)) yield return w;
        }
        int reefCells = patch.Cells.Count(c => MapComponent_FishStock.Of(map).MarkAt(c) == FloorMark.Reef);
        ctx.Setup($"{reefCells} of {patch.Area} cells turned to reef"); // not translated
        if (reefCells == 0) s.Problem = "no artificial reef turned to reef"; // not translated
    }

    // 9a. Urchins: an urchin barren on the cold coast's kelp (threat events ticket 02), held still a moment, then a diver on
    // Spearfishing work swims out and culls a barren cell on their own.
    private IEnumerable<Wait> Urchins(BatchContext ctx, Shot s, Spot spot)
    {
        if (spot == null) { s.Problem = "the cold coast has no swimmable kelp"; yield break; } // not translated
        var map = ctx.Map;
        var floor = MapComponent_FishStock.Of(map);
        CellRect barren = default;
        if (!SetUp(s, () =>
            {
                var start = spot.Water.Where(c => floor.IsReefOrKelp(c)).OrderBy(c => c.DistanceToSquared(spot.Anchor)).FirstOrDefault();
                if (!start.IsValid || start == default) throw new SetupException("no kelp in the scene"); // not translated
                if (ThreatEvents.Of(map).Start(ThreatKind.Urchins, start) == null) throw new SetupException("the urchin outbreak did not start"); // not translated
                var cells = floor.BarrenCells.ToList();
                barren = CellRect.FromLimits(cells.Min(c => c.x), cells.Min(c => c.z), cells.Max(c => c.x), cells.Max(c => c.z));
                ctx.Setup($"Developer started an urchin outbreak at {start}: {cells.Count} barren cells in {barren}"); // not translated
            })) yield break;
        PromoCamera.Fit(barren.ExpandedBy(4), 0f);
        foreach (var w in Settle(s)) yield return w;
        ctx.Setup($"Developer framed the barren {barren} at camera size {Find.CameraDriver.RootSize:0.#} (closest {Find.CameraDriver.config.sizeRange.min:0.#})"); // not translated
        s.Mark("barren"); // not translated
        foreach (var w in Film(s, () => false, 0, () => { }, tail: 3)) yield return w;
        Pawn diver = null;
        if (!SetUp(s, () => diver = Diver(ctx, spot.Shore, SpearfishingDefOf.Spearfishing_PoleSpear, DiveGearDefOf.Spearfishing_GlassMask))) yield break;
        PromoCamera.Follow(diver);
        yield return Wait.Frames(5);
        s.Mark("diver"); // not translated
        void Watch()
        {
            if (diver.CurJobDef == UrchinDefOf.Spearfishing_CullUrchinsJob)
            {
                s.Mark("cull-job"); // not translated
                if (diver.Position == diver.CurJob.targetA.Cell) s.Mark("culling"); // not translated
            }
            if (floor.RecoveringCellCount > 0)
            {
                s.Mark("culled"); // not translated
                diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
            }
        }
        foreach (var w in Film(s, () => s.Has("culled"), 8000, Kit.All(Watch, HoldRestedAndWarm(diver)), tail: 2)) yield return w;
        if (!s.Has("culled")) s.Problem = "the diver culled no barren cell"; // not translated
    }

    // 9b. Invasive predators: lionfish at their maximum in a sea zone (threat events ticket 03), so the diver's catches cull
    // them. Nothing on screen marks a predator; the caption names them.
    private IEnumerable<Wait> Predators(BatchContext ctx, Shot s, Spot spot)
    {
        var map = ctx.Map;
        Pawn diver = null;
        if (!SetUp(s, () =>
            {
                diver = Diver(ctx, spot.Shore, SpearfishingDefOf.Spearfishing_PoleSpear, DiveGearDefOf.Spearfishing_GlassMask);
                var zone = Zone(ctx, spot.Water) ?? throw new SetupException("no zone"); // not translated
                var cell = zone.Cells[zone.Cells.Count / 2];
                if (ThreatEvents.Of(map).Start(ThreatKind.InvasivePredators, cell) == null) throw new SetupException("the predator outbreak did not start"); // not translated
                MapComponent_FishStock.For(map).SetPredators(map.cellIndices.CellToIndex(cell), 100f, 100f);
                ctx.Setup($"Developer started an invasive predator outbreak at {cell} and set its count to 100 of 100"); // not translated
            })) yield break;
        PromoCamera.Follow(diver);
        foreach (var w in Settle(s)) yield return w;
        var model = MapComponent_FishStock.For(map);
        float count = model.PredatorCount;
        void Watch()
        {
            if (diver.jobs.curDriver is JobDriver_DiveTrip { Submerged: true }) s.Mark("submerged"); // not translated
            if (model.PredatorCount < count) s.Mark("cull"); // not translated
            if (model.PredatorCount < count - 1f) s.Mark("cull-2"); // not translated
        }
        foreach (var w in Film(s, () => s.Has("cull-2"), 9000, Kit.All(Watch, HoldRestedAndWarm(diver)), tail: 2)) yield return w;
        if (!s.Has("cull")) s.Problem = "the diver culled no predator"; // not translated
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
    }

    private static void WriteShots(string path, List<Shot> shots)
    {
        string F(double d) => d.ToString("0.000", CultureInfo.InvariantCulture);
        var sb = new StringBuilder("{\"clock\": \"QPC seconds\", \"ticksPerSecond\": ").Append(TicksPerSecond.ToString(CultureInfo.InvariantCulture)).Append(", \"shots\": [\n");
        for (int i = 0; i < shots.Count; i++)
        {
            var s = shots[i];
            sb.Append($"  {{\"name\": \"{s.Name}\", \"start\": {F(s.Start)}, \"end\": {F(s.End)}, \"ok\": {(s.Problem == null ? "true" : "false")}, ");
            sb.Append($"\"ticksPerRealSecond\": {F(s.TicksPerRealSecond)}, \"marks\": {{");
            sb.Append(string.Join(", ", s.Marks.Select(m => $"\"{m.name}\": {F(m.t)}")));
            sb.Append("}}").Append(i < shots.Count - 1 ? ",\n" : "\n");
        }
        File.WriteAllText(path, sb.Append("]}\n").ToString());
    }
}

// RealTimeDraw, which keeps the water animating while the harness steps ticks, is shared with the visuals batch (VisualsBatch.cs).

// Logs every one-shot sound the game plays, because the screen capture has no audio. The editor rebuilds the sound track
// from these clips at these times.
public static class SoundLog
{
    private static string path;

    public static void Start(string file)
    {
        path = file;
        File.WriteAllText(path, "");
    }

    public static void Stop() => path = null;

    // Positional arguments (def, clip, info), so the patch doesn't depend on the original's parameter names.
    public static void Postfix(SampleOneShot __result, SubSoundDef __0, AudioClip __1, SoundInfo __2)
    {
        SubSoundDef def = __0;
        AudioClip clip = __1;
        SoundInfo info = __2;
        if (path == null || __result == null || clip == null) return;
        string F(double d) => d.ToString("0.0000", CultureInfo.InvariantCulture);
        bool onScreen = def.onCamera || !info.Maker.Cell.IsValid || Find.CurrentMap == null || Find.CameraDriver.CurrentViewRect.ExpandedBy(2).Contains(info.Maker.Cell);
        File.AppendAllText(path, $"{{\"t\": {F(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency)}, \"clip\": \"{Escape(clip.name)}\", " +
                                 $"\"def\": \"{Escape(def.parentDef?.defName ?? "")}\", \"volume\": {F(__result.resolvedVolume)}, " +
                                 $"\"pitch\": {F(__result.resolvedPitch * info.pitchFactor)}, \"onScreen\": {(onScreen ? "true" : "false")}}}\n");
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}

// Frames the promo's shots, overriding the camera every frame: a fixed fit around an area, or a smoothed follow of a pawn.
// Never zooms in past the game's own closest zoom, because a smaller size lowers the camera below the drawn layers.
public static class PromoCamera
{
    private static Func<Vector3> target;
    private static float size;
    private static Vector3 position;
    private static bool snap;

    // The share of the frame's middle the edit keeps (1 keeps all of it): Fit sizes the frame so that share holds the rect,
    // and the map clamp keeps only that share inside the map, because the rest is cropped away.
    public static float CropShare = 1f;

    public static void Fit(CellRect rect, float margin)
    {
        float aspect = Find.Camera.aspect;
        // Capped so a spread-out natural spot still shows the divers at a readable size.
        size = Mathf.Min(Mathf.Max(rect.Height / 2f + margin, (rect.Width / 2f + margin) / aspect) / CropShare, 24f);
        var centre = new Vector3(rect.minX + rect.Width / 2f, 0f, rect.minZ + rect.Height / 2f);
        target = () => centre;
        keys = null;
        snap = true;
    }

    // A fixed frame on a point at a given size.
    public static void At(Vector3 centre, float frameSize)
    {
        size = frameSize;
        target = () => centre;
        keys = null;
        snap = true;
    }

    // Ends any scripted move, which otherwise wins over the follow (the diver's opening, ticket 46 round 2).
    public static void Follow(Pawn pawn, bool close = false)
    {
        size = close ? 0f : 12f;
        target = () => pawn.Spawned ? pawn.DrawPos : position;
        keys = null;
        snap = true;
    }

    // A scripted move (the soft surf clip): keyframes of centre and size against real seconds since Roll. Before Roll the
    // camera holds the first keyframe. Each step eases in and out; the size eases in log space, so a zoom reads evenly. Where
    // both ends of a step are inside the map clamp, every frame between is too, because the log-eased size never exceeds the
    // straight blend of the two sizes.
    private static (double at, Vector3 centre, float size)[] keys;
    private static double rolledAt = double.MaxValue;

    public static void Script((double at, Vector3 centre, float size)[] keyframes)
    {
        keys = keyframes;
        rolledAt = double.MaxValue;
        target = null;
    }

    // Starts the scripted move now. It is timed on the real clock, not the frame rate, so two passes play back identically.
    public static void Roll() => rolledAt = Clock();

    public static void Stop()
    {
        target = null;
        keys = null;
    }

    private static double Clock() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private static (Vector3 centre, float size) Keyed(double t)
    {
        int i = 0;
        while (i < keys.Length - 1 && t >= keys[i + 1].at) i++;
        var a = keys[i];
        if (i == keys.Length - 1) return (a.centre, a.size);
        var b = keys[i + 1];
        float u = Mathf.Clamp01((float)((t - a.at) / (b.at - a.at)));
        u = u * u * u * (u * (u * 6f - 15f) + 10f);
        return (Vector3.Lerp(a.centre, b.centre, u), Mathf.Exp(Mathf.Lerp(Mathf.Log(a.size), Mathf.Log(b.size), u)));
    }

    public static void Frame()
    {
        if ((target == null && keys == null) || Current.ProgramState != ProgramState.Playing || !RunnerIdentity.Owned(Current.Game) || Find.CurrentMap == null) return;
        float s;
        if (keys != null)
        {
            (position, s) = Keyed(Math.Max(0.0, Clock() - rolledAt));
            s = Mathf.Max(s, Find.CameraDriver.config.sizeRange.min);
        }
        else
        {
            var goal = target();
            goal.y = 0f;
            float k = snap ? 1f : 1f - Mathf.Exp(-Time.unscaledDeltaTime / 0.6f);
            position = Vector3.Lerp(position, goal, k);
            snap = false;
            s = Mathf.Max(size, Find.CameraDriver.config.sizeRange.min);
        }
        // Kept inside the map so a spot near the edge never shows the black past it, except under Endless Horizon, which draws
        // past the edge: a scripted move whenever it is loaded, and a fit or follow while the horizon edge is active on the map,
        // so a tripped edge falls back to the clamp (ticket 46).
        if (keys != null ? PromoBatch.EndlessHorizon : HorizonBridge.EdgeActive(Find.CurrentMap))
        {
            Find.CameraDriver.SetRootPosAndSize(position, s);
            return;
        }
        var map = Find.CurrentMap.Size;
        float halfX = s * Find.Camera.aspect * CropShare, halfZ = s * CropShare;
        var shown = position;
        shown.x = map.x > halfX * 2f ? Mathf.Clamp(shown.x, halfX, map.x - halfX) : map.x / 2f;
        shown.z = map.z > halfZ * 2f ? Mathf.Clamp(shown.z, halfZ, map.z - halfZ) : map.z / 2f;
        Find.CameraDriver.SetRootPosAndSize(shown, s);
    }
}
