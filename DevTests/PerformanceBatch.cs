using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorldDevTests;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 14 and spec "Performance budget" (story 11, 47): on a large coastal map with several zones and
// divers, nothing in the fish stock runs per tick (regrowth is hourly), the dive renderer does no work while nobody dives, and
// the mod adds no noticeable tick or frame cost, with or without divers.
//
// Setup: like spearfishing-reefgen, a second player home on a coastal tile with a 300x300 map from the game's own generator,
// reef included, made the current map. Four zones are painted on swimmable sea 6 to 10 cells off shore, spread along the coast,
// and six divers with pole spears, wooden fins and wooden buoys start on the nearest shore. Waves' test temperature pins the
// sea at 20 C so cold is not an exit; it is cleared after.
//
// Measurement: developer-only Harmony timing on the mod's own code: every Harmony patch method it owns, its stat part, work
// and recreation givers, map component tick, the dive-trip toil lambdas and the renderer's frame hook. Calls nested inside
// another timed method count once, at the outermost. The whole game tick (TickManager.DoSingleTick) is timed separately for
// scale. Three phases: idle with zones and divers but Spearfishing work off, diving, and idle again after the trips (the sea
// is now depleted, so hourly regrowth runs). Each phase has a fast tick window for tick cost and a real-time window at 60
// ticks a second for frame cost. Tiny patch methods can be inlined by the JIT, which hides them from the timing; their call
// counts show it, and the pawn-draw check is also timed directly over many calls.
public class PerformanceBatch : Batch
{
    private const int GeneratedSize = 300, Zones = 4, ZoneRadius = 6, MinOffShore = 6, MaxOffShore = 10;
    private const int IdleTicks = 2500, AfterTicks = 5000, DivingTicks = 2500, StartLimit = 5000;
    private const double FrameSeconds = 6;
    private const float WarmSea = 20f;
    // Budgets: a tick at normal speed has 16.7 ms, and so does a frame at 60 fps; a quarter of a millisecond is 1.5% of it.
    // The idle frame budget is the same as the diving one: the pawn-draw prefix runs for every drawn pawn every frame, and
    // the timing patches add their own overhead to it. An idle frame measured about 0.03 ms with 80 pawns (run
    // 20261115-215227), over the first 0.01 ms budget. That the renderer does nothing while idle is the renderer case's check.
    private const double DivingTickBudgetMs = 0.25, IdleTickBudgetMs = 0.05, DivingFrameBudgetMs = 0.25, IdleFrameBudgetMs = 0.25;
    private static readonly int[] DiversPerZone = { 2, 2, 1, 1 };

    public override string Id => "spearfishing-performance";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.perf-fish-stock-not-per-tick", Levels.Mechanical),
        new PlannedCase("spearfishing.perf-renderer-idle", Levels.Mechanical),
        new PlannedCase("spearfishing.perf-tick-and-frame-cost", Levels.Mechanical),
    };

    private static FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    // ---- Timing ---------------------------------------------------------------------------------------------------------
    private sealed class Entry
    {
        public string Name;
        public bool Frame;
        public long Calls, Elapsed;
    }

    private static readonly Dictionary<MethodBase, Entry> entries = new();
    private static readonly Dictionary<MethodBase, string> stockMethods = new();
    [ThreadStatic] private static int depth;
    private static long gameTicks, gameElapsed;
    private static readonly HashSet<int> stockWorkTicks = new();
    private static readonly Dictionary<string, int> stockCalls = new();

    private static void Begin(out long __state)
    {
        depth++;
        __state = Stopwatch.GetTimestamp();
    }

    private static void End(long __state, MethodBase __originalMethod)
    {
        long elapsed = Stopwatch.GetTimestamp() - __state;
        if (--depth != 0 || !entries.TryGetValue(__originalMethod, out var e)) return;
        Interlocked.Increment(ref e.Calls);
        Interlocked.Add(ref e.Elapsed, elapsed);
    }

    // A timed method that throws skips its postfix; nothing of the mod's is on the stack when a tick starts.
    private static void TickBegin(out long __state)
    {
        depth = 0;
        __state = Stopwatch.GetTimestamp();
    }

    private static void TickEnd(long __state)
    {
        gameElapsed += Stopwatch.GetTimestamp() - __state;
        gameTicks++;
    }

    // Main thread only: the fish stock is never touched from the draw workers.
    private static void StockCall(MethodBase __originalMethod)
    {
        if (Current.Game == null || !stockMethods.TryGetValue(__originalMethod, out var name)) return;
        stockWorkTicks.Add(Find.TickManager.TicksGame);
        stockCalls[name] = stockCalls.TryGetValue(name, out int n) ? n + 1 : 1;
    }

    private static void Instrument(Harmony harmony, BatchContext ctx)
    {
        entries.Clear();
        stockMethods.Clear();
        var timed = new List<(MethodBase method, bool frame)>();
        var owned = Harmony.GetAllPatchedMethods().ToList()
            .SelectMany(m => Harmony.GetPatchInfo(m) is { } info ? info.Prefixes.Concat(info.Postfixes).Concat(info.Finalizers) : Enumerable.Empty<Patch>())
            .Where(p => p.owner == SpearfishingMod.HarmonyId).Select(p => p.PatchMethod).Distinct().ToList();
        foreach (var m in owned) timed.Add((m, m.DeclaringType?.Namespace == "Spearfishing" && m.DeclaringType.Name.StartsWith("Patch_", StringComparison.Ordinal))); // not translated
        void Add(Type type, string name, bool frame = false)
        {
            var m = AccessTools.Method(type, name);
            if (m != null) timed.Add((m, frame));
        }
        Add(typeof(WavesBridge), "KnockOutUnlessAfloat");
        Add(typeof(MapComponent_FishStock), nameof(MapComponent_FishStock.MapComponentTick));
        Add(typeof(StatPart_SwimSpeed), nameof(StatPart_SwimSpeed.TransformValue));
        Add(typeof(WorkGiver_Spearfish), nameof(WorkGiver_Spearfish.ShouldSkip));
        Add(typeof(WorkGiver_Spearfish), nameof(WorkGiver_Spearfish.NonScanJob));
        Add(typeof(JoyGiver_Snorkel), nameof(JoyGiver_Snorkel.TryGiveJob));
        Add(typeof(JobDriver_Spearfish), "HoldRecreationInWater");
        Add(typeof(DiveVisuals), "MapUpdate", frame: true);
        // Soft surf's four layers draw every frame while it is applied (the soft-surf mod set) and return at once while not.
        foreach (var layer in new[] { typeof(SectionLayer_SurfVeil), typeof(SectionLayer_SurfFoam), typeof(SectionLayer_SurfRoller), typeof(SectionLayer_Swell) })
            Add(layer, nameof(SectionLayer.DrawLayer), frame: true);
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var type in new[] { typeof(JobDriver_SeaTrip), typeof(JobDriver_DiveTrip), typeof(JobDriver_Spearfish), typeof(JobDriver_Snorkel) })
            foreach (var t in new[] { type }.Concat(type.GetNestedTypes(BindingFlags.NonPublic)))
                foreach (var m in t.GetMethods(all).Where(m => m.Name.Contains(">b__") && !m.ContainsGenericParameters))
                    timed.Add((m, false));

        var begin = new HarmonyMethod(typeof(PerformanceBatch), nameof(Begin));
        var end = new HarmonyMethod(typeof(PerformanceBatch), nameof(End));
        int failed = 0;
        foreach (var (method, frame) in timed.GroupBy(t => t.method).Select(g => g.First()))
        {
            entries[method] = new Entry { Name = $"{method.DeclaringType?.Name}.{method.Name}", Frame = frame };
            try { harmony.Patch(method, prefix: begin, postfix: end); }
            catch (Exception) { entries.Remove(method); failed++; }
        }
        harmony.Patch(AccessTools.Method(typeof(TickManager), nameof(TickManager.DoSingleTick)),
            prefix: new HarmonyMethod(typeof(PerformanceBatch), nameof(TickBegin)), postfix: new HarmonyMethod(typeof(PerformanceBatch), nameof(TickEnd)));
        var stock = new HarmonyMethod(typeof(PerformanceBatch), nameof(StockCall));
        // The fish stock model's work (ADR 0013): the hourly regrowth, catches, finding the bodies of water, and a zone's
        // spot pick. Reading a body's stock is a field read and is not counted.
        foreach (var (type, name) in new[] { (typeof(FishStockModel), nameof(FishStockModel.RegrowOneHour)), (typeof(FishStockModel), nameof(FishStockModel.TakeCatch)),
                     (typeof(FishStockModel), "Build"), (typeof(ZoneFishStock), nameof(ZoneFishStock.PickDiveSpot)) })
        {
            var m = AccessTools.Method(type, name);
            stockMethods[m] = name;
            harmony.Patch(m, prefix: stock);
        }
        if (HorizonBridge.On) InstrumentOneOffs(harmony, ctx);
        ctx.Setup($"Developer timed {entries.Count} of the mod's methods ({owned.Count} owned Harmony patch methods; {entries.Values.Count(e => e.Frame)} on the frame path; " +
                  $"{failed} could not be timed), the whole game tick, and counted calls to {stockMethods.Count} fish stock model methods");
    }

    // ---- Endless Horizon one-off builds (horizon-edge ticket 05, horizon-api ticket 01) -----------------------------------
    // Under --mods endless-horizon-soft-surf: the edge work still Spearfishing's own, each of which runs whole in one frame (one
    // slice of the ring build step, one edge layer's Regenerate on one strip, the swell field over the map and ring), timed per
    // call for their longest single call. Endless Horizon runs the step and the layers within its own frame budget, but stops
    // only between calls. Setup lines only, no planned case: the seam tier never runs this batch with Endless Horizon.
    private sealed class OneOff
    {
        public string Name;
        public long Calls, Max, Total;
    }

    private static readonly Dictionary<MethodBase, OneOff> oneOffs = new();
    // Layer builds by layer type, on an edge strip (one Regenerate) or over the map (one MapDrawer.RegenerateLayerNow).
    private static readonly Dictionary<string, OneOff> byLayer = new();
    private static MethodBase regenerateLayerMethod;
    private static readonly HashSet<MethodBase> layerRegenerates = new();

    private static void OneOffBegin(out long __state) => __state = Stopwatch.GetTimestamp();

    private static void Count(OneOff o, long elapsed)
    {
        o.Calls++;
        o.Total += elapsed;
        o.Max = Math.Max(o.Max, elapsed);
    }

    private static readonly FieldInfo layerSection = AccessTools.Field(typeof(SectionLayer), "section"); // not translated

    private static void OneOffEnd(long __state, MethodBase __originalMethod, object __instance, object[] __args)
    {
        long elapsed = Stopwatch.GetTimestamp() - __state;
        string layer;
        if (layerRegenerates.Contains(__originalMethod))
        {
            // Only edge strips' builds: map sections' are counted by RegenerateLayerNow over the whole map.
            if (__instance is not SectionLayer l || layerSection.GetValue(l) is not Section s || s.botLeft.InBounds(s.map)) return;
            layer = "edge " + l.GetType().Name; // not translated
        }
        else
        {
            if (!oneOffs.TryGetValue(__originalMethod, out var o)) return;
            Count(o, elapsed);
            if (__originalMethod != regenerateLayerMethod || __args.Length < 1 || __args[0] is not Type mapLayer) return;
            layer = "map " + mapLayer.Name; // not translated
        }
        if (!byLayer.TryGetValue(layer, out var by)) byLayer[layer] = by = new OneOff { Name = layer };
        Count(by, elapsed);
    }

    private static void InstrumentOneOffs(Harmony harmony, BatchContext ctx)
    {
        oneOffs.Clear();
        layerRegenerates.Clear();
        var begin = new HarmonyMethod(typeof(PerformanceBatch), nameof(OneOffBegin));
        var end = new HarmonyMethod(typeof(PerformanceBatch), nameof(OneOffEnd));
        // The ring build step's slices: each MoveNext of ReefBeyondEdge.Lay is one slice Endless Horizon runs in a frame.
        var lay = AccessTools.Method(typeof(ReefBeyondEdge), "Lay"); // not translated
        var laySlice = lay == null ? null : AccessTools.EnumeratorMoveNext(lay);
        var timed = new List<(MethodBase method, string name)>
        {
            (laySlice, "ring build step slice (ReefBeyondEdge.Lay)"), // not translated
            (AccessTools.Method(typeof(SwellField), "Build"), "SwellField.Build"), // not translated
            (AccessTools.Method(typeof(SwellField), "RegenerateIfStale"), "SwellField.RegenerateIfStale"), // not translated
            (AccessTools.Method(typeof(MapDrawer), nameof(MapDrawer.RegenerateLayerNow)), "MapDrawer.RegenerateLayerNow"), // not translated
        };
        foreach (var (m, name) in timed)
        {
            if (m == null) continue;
            oneOffs[m] = new OneOff { Name = name };
            if (m.DeclaringType == typeof(MapDrawer)) regenerateLayerMethod = m;
            harmony.Patch(m, prefix: begin, postfix: end);
        }
        // Each edge layer's own Regenerate (the floor overlays share one).
        foreach (var type in new[] { typeof(SectionLayer_SurfVeil), typeof(SectionLayer_SurfFoam), typeof(SectionLayer_SurfRoller), typeof(SectionLayer_Swell), typeof(SectionLayer_FloorOverlay) })
            if (AccessTools.DeclaredMethod(type, nameof(SectionLayer.Regenerate)) is { } regenerate && layerRegenerates.Add(regenerate))
                harmony.Patch(regenerate, prefix: begin, postfix: end);
        ctx.Setup($"Developer timed the horizon edge's one-off builds per call: {string.Join(", ", oneOffs.Values.Select(o => o.Name))}, and each edge layer's Regenerate on a strip");
    }

    private static void ResetOneOffs()
    {
        foreach (var o in oneOffs.Values) o.Calls = o.Max = o.Total = 0;
        byLayer.Clear();
    }

    private static string Describe(IEnumerable<OneOff> list) => string.Join("; ", list.Where(o => o.Calls > 0)
        .Select(o => $"{o.Name} {o.Calls} calls, longest {Ms(o.Max):0.00} ms, total {Ms(o.Total):0.00} ms"));

    private static string OneOffSummary() => Describe(oneOffs.Values) + "; by layer (edge = one strip's Regenerate, map = MapDrawer.RegenerateLayerNow over every section): " + Describe(byLayer.Values.OrderByDescending(o => o.Max));

    // The longest and median frame over the next frames, from the frame clock.
    private sealed class FrameSpan
    {
        public int Frames;
        public double MaxMs, MedianMs, TriggerMs;
    }

    // The trigger runs inside the first timed frame, and is also timed on its own.
    private static IEnumerable<Wait> MeasureFrames(int frames, FrameSpan span, Action trigger = null)
    {
        var times = new List<double>();
        for (int i = 0; i < frames; i++)
        {
            long start = Stopwatch.GetTimestamp();
            if (i == 0 && trigger != null)
            {
                trigger();
                span.TriggerMs = Ms(Stopwatch.GetTimestamp() - start);
            }
            yield return Wait.Frames(1);
            times.Add(Ms(Stopwatch.GetTimestamp() - start));
        }
        times.Sort();
        span.Frames = times.Count;
        span.MaxMs = times.Count > 0 ? times[times.Count - 1] : 0;
        span.MedianMs = times.Count > 0 ? times[times.Count / 2] : 0;
    }

    // A frame over this counts as a hitch: two frames at 60 fps. Chosen before the first run.
    private const double HitchFrameMs = 33.4;
    private const int HitchFrames = 90;

    private static IEnumerable<Wait> HorizonHitches(BatchContext ctx, Map map)
    {
        // The camera on the west edge, so strips are in view and drawn.
        CameraJumper.TryHideWorld();
        Find.CameraDriver.SetRootPosAndSize(new Vector3(0.5f, 0f, map.Size.z / 2f), 30f);
        yield return Wait.Frames(30);
        string Line(string name, FrameSpan s) => $"{name}: trigger {s.TriggerMs:0.00} ms in the first frame; {s.Frames} frames, longest {s.MaxMs:0.0} ms, median {s.MedianMs:0.0} ms, " +
                                                 $"hitch (> {HitchFrameMs:0.#} ms) {s.MaxMs > HitchFrameMs}; one-offs: {OneOffSummary()}";

        ResetOneOffs();
        var baseline = new FrameSpan();
        foreach (var w in MeasureFrames(HitchFrames, baseline)) yield return w;
        ctx.Setup("Horizon edge baseline, camera on the west edge, nothing rebuilt; " + Line("baseline", baseline));

        // A whole rebuild of Spearfishing's edge, as a new ring or a soft surf change gives: the ring build step (the reef laid
        // out again) and every edge layer on every strip, run by Endless Horizon over the frames after its debounce.
        ResetOneOffs();
        var reef = new FrameSpan();
        int shown = HorizonEdge.RingsShownForDeveloperTests;
        foreach (var w in MeasureFrames(RebuildFrames, reef, () => HorizonBridge.RequestRefreshForDeveloperTests(map))) yield return w;
        ctx.Setup($"Developer asked Endless Horizon to rebuild Spearfishing's edge; ring shown in the window {HorizonEdge.RingsShownForDeveloperTests > shown}; " + Line("edge rebuild", reef));

        // Ticket 04's swell field rebuild in one frame: soft surf off, then on (which also rebuilds the edge).
        var swell = new FrameSpan();
        try
        {
            shown = HorizonEdge.RingsShownForDeveloperTests;
            SoftSurf.SetForSession(false);
            for (int i = 0; i < 1500 && (HorizonEdge.RingsShownForDeveloperTests <= shown || HorizonBatch.EdgeBusy(map)); i++) yield return Wait.Frames(1);
            yield return Wait.Frames(10);
            ResetOneOffs();
            shown = HorizonEdge.RingsShownForDeveloperTests;
            foreach (var w in MeasureFrames(RebuildFrames, swell, () => SoftSurf.SetForSession(true))) yield return w;
        }
        finally
        {
            // Back to the saved setting (on in this set).
            SoftSurf.SetForSession(null);
        }
        ctx.Setup($"Developer turned soft surf off, then on again (applied {SoftSurf.Applied}); ring shown in the window {HorizonEdge.RingsShownForDeveloperTests > shown}; " + Line("soft surf on", swell));
    }

    // Frames for a rebuild of the edge: Endless Horizon's half-second debounce and its build over the frames after.
    private const int RebuildFrames = 360;

    private sealed class Window
    {
        public string Name;
        public int Ticks, Frames, FramesWorked, StockWorkTicks, Recoveries, Hours, ActiveDiversMax, DiversOnTripTicks, Dives;
        public double GameMsPerTick, ModTickMs, ModFrameMs, RealSeconds;
        public string TopTick, StockCallSummary;

        public double ModMsPerTick => Ticks > 0 ? ModTickMs / Ticks : 0;
        public double ModMsPerFrame => Frames > 0 ? ModFrameMs / Frames : 0;
    }

    private sealed class Snapshot
    {
        public long[] Calls, Elapsed;
        public long GameTicks, GameElapsed;
        public int Tick, Frame, FramesWorked;
        public long Clock;

        public static Snapshot Take() => new()
        {
            Calls = entries.Values.Select(e => Interlocked.Read(ref e.Calls)).ToArray(),
            Elapsed = entries.Values.Select(e => Interlocked.Read(ref e.Elapsed)).ToArray(),
            GameTicks = gameTicks, GameElapsed = gameElapsed, Tick = Find.TickManager.TicksGame, Frame = Time.frameCount,
            FramesWorked = DiveVisuals.FramesWorked, Clock = Stopwatch.GetTimestamp(),
        };
    }

    private static double Ms(long stopwatchTicks) => stopwatchTicks * 1000.0 / Stopwatch.Frequency;

    private static void Fill(Window w, Snapshot a, Snapshot b, bool tickWindow)
    {
        var list = entries.Values.ToList();
        double tickMs = 0, frameMs = 0;
        var perMethod = new List<(string name, double ms, long calls)>();
        for (int i = 0; i < list.Count; i++)
        {
            double ms = Ms(b.Elapsed[i] - a.Elapsed[i]);
            long calls = b.Calls[i] - a.Calls[i];
            if (list[i].Frame) frameMs += ms;
            else tickMs += ms;
            if (calls > 0 && !list[i].Frame) perMethod.Add((list[i].Name, ms, calls));
        }
        if (tickWindow)
        {
            w.Ticks = b.Tick - a.Tick;
            w.ModTickMs = tickMs;
            long ticks = b.GameTicks - a.GameTicks;
            w.GameMsPerTick = ticks > 0 ? Ms(b.GameElapsed - a.GameElapsed) / ticks : 0;
            w.TopTick = string.Join("; ", perMethod.OrderByDescending(p => p.ms).Take(6)
                .Select(p => $"{p.name} {p.ms.ToString("0.00", CultureInfo.InvariantCulture)} ms/{p.calls}"));
        }
        else
        {
            w.Frames = b.Frame - a.Frame;
            w.ModFrameMs = frameMs;
            w.FramesWorked = b.FramesWorked - a.FramesWorked;
            w.RealSeconds = Ms(b.Clock - a.Clock) / 1000.0;
        }
    }

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; Odyssey active {ModsConfig.OdysseyActive}; dive visuals {DiveVisuals.On}; " +
                  $"soft surf setting {SpearfishingMod.Settings.softSurf}");
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked);
            yield break;
        }

        PlanetTile tile;
        Rand.PushState(Find.World.info.Seed);
        try
        {
            tile = TileFinder.RandomSettlementTileFor(Faction.OfPlayer, true, t => Find.World.CoastDirectionAt(t).IsValid &&
                Find.WorldGrid[t].PrimaryBiome == BiomeDefOf.TemperateForest);
            if (!tile.Valid) tile = TileFinder.RandomSettlementTileFor(Faction.OfPlayer, true, t => Find.World.CoastDirectionAt(t).IsValid);
        }
        finally
        {
            Rand.PopState();
        }
        if (!tile.Valid) throw new SetupException("no coastal tile for a new settlement in the seeded world");
        SettleUtility.AddNewHome(tile, Faction.OfPlayer);
        var map = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(GeneratedSize, 1, GeneratedSize), null);
        Current.Game.CurrentMap = map;
        int reef = MapComponent_FishStock.Of(map).ReefCellCount, kelp = MapComponent_FishStock.Of(map).KelpCellCount;
        ctx.Setup($"Settled a second player home on coastal tile {(int)tile} ({Find.WorldGrid[tile].PrimaryBiome.defName}) and generated its " +
                  $"{map.Size.x}x{map.Size.z} map ({reef} reef and {kelp} kelp cells), now the current map; {Find.Maps.Count} maps in play");
        // Waves builds its shore field when the map is drawn; shallow sea is swimmable only after that.
        yield return Wait.Frames(10);
        if (HorizonBridge.On)
        {
            // Endless Horizon builds its first ring over the frames after its first draw of the map, and soft surf applies once
            // Waves' materials are set up.
            int waited = 0;
            for (; waited < 1200 && (HorizonEdge.RingOnScreen(map) == null || HorizonBatch.EdgeBusy(map) || SpearfishingMod.Settings.softSurf != SoftSurf.Applied); waited++) yield return Wait.Frames(1);
            ctx.Setup($"Horizon edge active {HorizonBridge.EdgeActive(map)} after {waited} frames: ring {HorizonBridge.RingWidth(map)}, " +
                      $"{HorizonBatch.EdgeLayers(map).Count} edge layers built, Endless Horizon still busy {HorizonBatch.EdgeBusy(map)}");
        }

        ctx.Setup($"Soft surf applied {SoftSurf.Applied}");

        // Swim distance off shore, by 4-way steps through swimmable sea from dry standable land, and the shore cell it came from.
        var indices = map.cellIndices;
        var offShore = new int[indices.NumGridCells];
        var from = new IntVec3[indices.NumGridCells];
        var queue = new Queue<IntVec3>();
        bool Swim(IntVec3 c) => c.InBounds(map) && WavesBridge.IsSwimmableSea(map, c);
        // Waves keeps shallow water by the beach wadeable, not swimmable, so the distance runs through either.
        bool Wet(IntVec3 c) => c.InBounds(map) && (Swim(c) || (c.GetTerrain(map).IsWater && c.Walkable(map)));
        foreach (var c in map.AllCells)
        {
            if (!c.Standable(map) || c.GetTerrain(map).IsWater || c.Fogged(map)) continue;
            foreach (var d in GenAdj.CardinalDirections)
            {
                var n = c + d;
                if (!Wet(n) || offShore[indices.CellToIndex(n)] != 0) continue;
                offShore[indices.CellToIndex(n)] = 1;
                from[indices.CellToIndex(n)] = c;
                queue.Enqueue(n);
            }
        }
        while (queue.Count > 0)
        {
            var c = queue.Dequeue();
            int next = offShore[indices.CellToIndex(c)] + 1;
            if (next > MaxOffShore + ZoneRadius) continue;
            foreach (var d in GenAdj.CardinalDirections)
            {
                var n = c + d;
                if (!Wet(n) || offShore[indices.CellToIndex(n)] != 0) continue;
                offShore[indices.CellToIndex(n)] = next;
                from[indices.CellToIndex(n)] = from[indices.CellToIndex(c)];
                queue.Enqueue(n);
            }
        }
        // Zone centres spread along the coast: farthest-point picks, seeded by the cell nearest the map centre.
        // Vanilla refuses zones on the map's edge cells, so centres keep a zone's radius and a margin from it.
        var inner = CellRect.WholeMap(map).ContractedBy(ZoneRadius + 3);
        var candidates = inner.Cells.Where(c => Swim(c) && offShore[indices.CellToIndex(c)] is >= MinOffShore and <= MaxOffShore).ToList();
        var anchors = new List<IntVec3>();
        if (candidates.Count > 0) anchors.Add(candidates.OrderBy(c => c.DistanceToSquared(map.Center)).First());
        while (anchors.Count < Zones && candidates.Count > 0)
        {
            var best = candidates.OrderByDescending(c => anchors.Min(a => a.DistanceToSquared(c))).First();
            if (anchors.Min(a => a.DistanceTo(best)) < ZoneRadius * 3) break;
            anchors.Add(best);
        }
        var zones = new List<Zone_Spearfishing>();
        foreach (var anchor in anchors)
        {
            var cells = GenRadial.RadialCellsAround(anchor, ZoneRadius, true).Where(c => Swim(c) && offShore[indices.CellToIndex(c)] >= 2).ToList();
            Find.Selector.ClearSelection();
            new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(cells);
            if (map.zoneManager.ZoneAt(anchor) is Zone_Spearfishing z && !zones.Contains(z)) zones.Add(z);
        }
        int zonedReef = zones.Sum(z => z.Cells.Count(MapComponent_FishStock.Of(map).IsReefOrKelp));
        ctx.Setup($"Developer painted {zones.Count} spearfishing zones of radius {ZoneRadius} centred {MinOffShore}-{MaxOffShore} cells off shore at " +
                  $"{string.Join(", ", anchors)}: {string.Join(", ", zones.Select(z => z.Cells.Count))} cells, {zonedReef} of them reef or kelp");

        var divers = new List<Pawn>();
        var shoreSpot = new Dictionary<Pawn, IntVec3>();
        var fins = Kit.Def("Spearfishing_WoodenFins");
        var buoy = Kit.Def("Spearfishing_WoodenBuoy");
        for (int i = 0; i < anchors.Count && i < DiversPerZone.Length; i++)
        {
            var shore = from[indices.CellToIndex(anchors[i])];
            var spots = GenRadial.RadialCellsAround(shore, 3, true).Where(c => c.InBounds(map) && c.Standable(map) && !c.GetTerrain(map).IsWater && c.GetFirstPawn(map) == null).ToList();
            for (int k = 0; k < DiversPerZone[i] && k < spots.Count; k++)
            {
                var pawn = Kit.Worker(ctx, spots[k], SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
                pawn.equipment.DestroyAllEquipment();
                var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
                spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
                pawn.equipment.AddEquipment(spear);
                pawn.apparel.Wear((Apparel)ThingMaker.MakeThing(fins), dropReplacedApparel: false, locked: true);
                pawn.apparel.Wear((Apparel)ThingMaker.MakeThing(buoy), dropReplacedApparel: false, locked: true);
                pawn.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
                divers.Add(pawn);
                shoreSpot[pawn] = spots[k];
            }
        }
        ctx.Setup($"Developer equipped {divers.Count} divers with normal pole spears, wooden fins and wooden buoys on the shore nearest each zone, " +
                  "Spearfishing work off for the first idle phase");
        // The camera frames the first zone and its divers' shore, not every zone: the zones spread along the whole coast, and
        // framing all of them needs a camera size past the game's zoom limit, which lifts the camera above its far clip plane
        // and leaves the map black (only GUI labels draw).
        int frame = ZoneRadius + MaxOffShore + 4;
        var view = CellRect.CenteredOn(anchors[0], frame).ClipInsideMap(map);
        TestCamera.Area(map, view);
        ctx.Setup($"Camera frames {view} around the first zone (the game's largest camera size is {Find.CameraDriver.config.sizeRange.max:0})");

        if (!Kit.Require(ctx, "spearfishing.perf-fish-stock-not-per-tick",
                (zones.Count >= 3, "at least three zones on the coast"),
                // Under --mods soft-surf the frame cost must be measured with soft surf drawing, not gated off.
                (!SpearfishingMod.Settings.softSurf || SoftSurf.Applied, "soft surf applied while saved on"),
                (divers.Count >= 4, "at least four divers"),
                (zones.All(z => z.WorthADive), "every zone is worth a dive"),
                (divers.All(p => zones.Any(z => p.CanReach(z.Cells[0], PathEndMode.OnCell, Danger.Some))), "every diver can swim to a zone")))
        {
            Kit.SkipRemaining(ctx, this, "the coastal setup failed", CoverageReasons.Blocked);
            yield break;
        }

        var harmony = new Harmony(Harness.Settings.HarmonyId + ".performance");
        var windows = new List<Window>();
        try
        {
            TestTemperature.SetValue(null, WarmSea);
            ctx.Setup($"Developer set Waves' test temperature (the sea) to {WarmSea:0.#} C");
            Instrument(harmony, ctx);
            Action keepRested = Kit.All(divers.Select(Kit.KeepRested).ToArray());

            // One phase: a fast tick window for tick cost, then real time at 60 ticks a second for frame cost.
            IEnumerable<Wait> Phase(string name, int ticks, Action everyTick = null)
            {
                var w = new Window { Name = name };
                stockWorkTicks.Clear();
                stockCalls.Clear();
                int hourBefore = Find.TickManager.TicksGame / GenDate.TicksPerHour;
                var a = Snapshot.Take();
                yield return Wait.Ticks(ticks, Kit.All(keepRested, everyTick, () => w.ActiveDiversMax = Math.Max(w.ActiveDiversMax, DiveVisuals.ActiveDivers)));
                var b = Snapshot.Take();
                Fill(w, a, b, tickWindow: true);
                w.StockWorkTicks = stockWorkTicks.Count;
                w.Recoveries = stockCalls.TryGetValue(nameof(FishStockModel.RegrowOneHour), out int r) ? r : 0;
                w.Hours = Find.TickManager.TicksGame / GenDate.TicksPerHour - hourBefore;
                w.StockCallSummary = string.Join(" ", stockCalls.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}"));
                var c = Snapshot.Take();
                yield return Wait.Seconds(FrameSeconds, simulate: true);
                var d = Snapshot.Take();
                Fill(w, c, d, tickWindow: false);
                windows.Add(w);
                ctx.Setup($"Phase {name}: {w.Ticks} ticks at {w.GameMsPerTick:0.000} ms a tick (mod {w.ModMsPerTick:0.0000}); {w.Frames} frames in {w.RealSeconds:0.0} s " +
                          $"(mod {w.ModMsPerFrame:0.0000} ms a frame, renderer worked {w.FramesWorked}); fish stock work on {w.StockWorkTicks} ticks over {w.Hours} hour boundaries " +
                          $"({w.StockCallSummary}); top: {w.TopTick}");
            }

            foreach (var wait in Phase("idle", IdleTicks)) yield return wait;

            // Idle divers wander, some far along the coast, and a wander walk is not interrupted when work turns on, so the
            // diving window would start with divers still walking. Each starts again from its own shore spot.
            foreach (var p in divers)
            {
                p.jobs.StopAll();
                p.Position = shoreSpot[p];
                p.Notify_Teleported();
                p.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
            }
            ctx.Setup($"Developer ended the idle jobs of all {divers.Count} divers, put each back on its shore spot and turned Spearfishing work on");
            int OnTrip() => divers.Count(p => p.jobs.curDriver is JobDriver_DiveTrip);
            var started = Wait.Until(() => OnTrip() >= divers.Count - 1, StartLimit, keepRested);
            yield return started;
            ctx.Setup($"{OnTrip()} of {divers.Count} divers on trips after the start window (timed out {started.TimedOut})");
            var submerged = new Dictionary<Pawn, bool>();
            int tripTicks = 0, dives = 0;
            void CountDives()
            {
                foreach (var p in divers)
                {
                    var driver = p.jobs.curDriver as JobDriver_DiveTrip;
                    if (driver != null) tripTicks++;
                    bool now = driver != null && driver.Submerged;
                    if (now && !submerged.GetValueOrDefault(p)) dives++;
                    submerged[p] = now;
                }
            }
            foreach (var wait in Phase("diving", DivingTicks, CountDives)) yield return wait;
            windows.Last().Dives = dives;
            windows.Last().DiversOnTripTicks = tripTicks;

            foreach (var p in divers)
            {
                p.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
                if (p.jobs.curDriver is JobDriver_DiveTrip) p.jobs.EndCurrentJob(JobCondition.InterruptForced);
            }
            int fished = MapComponent_FishStock.For(map).BodiesBelowCapacity;
            ctx.Setup($"Developer turned Spearfishing work off and ended any trip still running; {fished} bodies of water are below capacity");
            // The renderer drops ended trips on its next frame.
            yield return Wait.Frames(5);
            foreach (var wait in Phase("idle-after", AfterTicks)) yield return wait;
            if (HorizonBridge.On && HorizonBridge.EdgeActive(map))
                foreach (var wait in HorizonHitches(ctx, map)) yield return wait;
            else if (HorizonBridge.Available)
                ctx.Setup($"Horizon edge not active (on {HorizonBridge.On}), so its builds were not measured");
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            TestTemperature.SetValue(null, null);
            ctx.Setup("Developer removed the timing patches and cleared Waves' test temperature");
        }

        var idle = windows.First(w => w.Name == "idle");
        var diving = windows.First(w => w.Name == "diving");
        var after = windows.First(w => w.Name == "idle-after");
        string F(double v, string format = "0.0000") => v.ToString(format, CultureInfo.InvariantCulture);

        // Allowed fish stock work while nobody dives: the hourly regrowth on each hour boundary, with room for the bodies of
        // water being found again after a terrain change.
        int Allowed(Window w) => (w.Hours + 1) * (zones.Count + 1);
        ctx.Begin("spearfishing.perf-fish-stock-not-per-tick")
            .Expect("idleStockWorkTicks", $"<= (hours + 1) x (zones + 1)").Expect("afterStockWorkTicks", "<= (hours + 1) x (zones + 1)")
            .Expect("afterRecoveries", "1 per hour boundary").Expect("bodiesBelowCapacityAfterDiving", "> 0")
            .Observe("idleTicks", idle.Ticks).Observe("idleHours", idle.Hours).Observe("idleStockWorkTicks", idle.StockWorkTicks).Observe("idleStockCalls", idle.StockCallSummary)
            .Observe("afterTicks", after.Ticks).Observe("afterHours", after.Hours).Observe("afterStockWorkTicks", after.StockWorkTicks)
            .Observe("afterRecoveries", after.Recoveries).Observe("afterStockCalls", after.StockCallSummary)
            .Observe("divingStockWorkTicks", diving.StockWorkTicks).Observe("divingStockCalls", diving.StockCallSummary)
            .Observe("bodiesBelowCapacityAfterDiving", MapComponent_FishStock.For(map).BodiesBelowCapacity)
            .Check(idle.StockWorkTicks <= Allowed(idle) && after.StockWorkTicks <= Allowed(after) && after.Hours >= 1 &&
                   after.Recoveries >= 1 && after.Recoveries <= after.Hours + 1 && MapComponent_FishStock.For(map).BodiesBelowCapacity > 0,
                "the fish stock did work on more ticks than its hourly recovery explains");

        ctx.Begin("spearfishing.perf-renderer-idle")
            .Expect("idleFramesWorked", 0).Expect("afterFramesWorked", 0).Expect("idleActiveDivers", 0).Expect("afterActiveDivers", 0)
            .Expect("divingFramesWorked", "> 0")
            .Observe("idleFrames", idle.Frames).Observe("idleFramesWorked", idle.FramesWorked).Observe("idleActiveDivers", idle.ActiveDiversMax)
            .Observe("afterFrames", after.Frames).Observe("afterFramesWorked", after.FramesWorked).Observe("afterActiveDivers", after.ActiveDiversMax)
            .Observe("divingFrames", diving.Frames).Observe("divingFramesWorked", diving.FramesWorked).Observe("divingActiveDivers", diving.ActiveDiversMax)
            .Check(idle.Frames >= 30 && after.Frames >= 30 && idle.FramesWorked == 0 && after.FramesWorked == 0 && idle.ActiveDiversMax == 0 &&
                   after.ActiveDiversMax == 0 && diving.FramesWorked > 0,
                "the dive renderer did work while nobody was diving, or none while divers dived");

        // The pawn-draw check runs for every drawn pawn every frame, often inlined into its patch, so it is also timed directly.
        var mapPawns = map.mapPawns.AllPawnsSpawned.ToList();
        const int reps = 2000;
        var clock = Stopwatch.StartNew();
        int hidden = 0;
        for (int r = 0; r < reps; r++)
            foreach (var p in mapPawns)
                if (DiveVisuals.Hides(p)) hidden++;
        clock.Stop();
        double hidesNs = mapPawns.Count > 0 ? clock.Elapsed.TotalMilliseconds * 1e6 / (reps * mapPawns.Count) : 0;

        double divingAvg = diving.Ticks > 0 ? diving.DiversOnTripTicks / (double)diving.Ticks : 0;
        // Enough divers at sea is a precondition of the measurement, not mod behaviour: how many set out depends on the coast.
        var cost = ctx.Begin("spearfishing.perf-tick-and-frame-cost");
        if (divingAvg < 2 || diving.Dives == 0)
        {
            cost.Observe("averageDiversOnTrip", F(divingAvg, "0.00")).Observe("dives", diving.Dives)
                .SetupFailed("too few divers were at sea during the diving window to measure their cost");
            yield break;
        }
        cost
            .Expect("divingModMsPerTick", "< " + DivingTickBudgetMs.ToString(CultureInfo.InvariantCulture))
            .Expect("idleModMsPerTick", "< " + IdleTickBudgetMs.ToString(CultureInfo.InvariantCulture))
            .Expect("afterModMsPerTick", "< " + IdleTickBudgetMs.ToString(CultureInfo.InvariantCulture))
            .Expect("divingModMsPerFrame", "< " + DivingFrameBudgetMs.ToString(CultureInfo.InvariantCulture))
            .Expect("idleModMsPerFrame", "< " + IdleFrameBudgetMs.ToString(CultureInfo.InvariantCulture))
            .Expect("averageDiversOnTrip", ">= 2").Expect("dives", "> 0")
            .Observe("maps", Find.Maps.Count).Observe("coastalMap", $"{map.Size.x}x{map.Size.z}").Observe("zones", zones.Count)
            .Observe("divers", divers.Count).Observe("averageDiversOnTrip", F(divingAvg, "0.00")).Observe("dives", diving.Dives)
            .Observe("idleGameMsPerTick", F(idle.GameMsPerTick, "0.000")).Observe("divingGameMsPerTick", F(diving.GameMsPerTick, "0.000"))
            .Observe("afterGameMsPerTick", F(after.GameMsPerTick, "0.000"))
            .Observe("idleModMsPerTick", F(idle.ModMsPerTick)).Observe("divingModMsPerTick", F(diving.ModMsPerTick)).Observe("afterModMsPerTick", F(after.ModMsPerTick))
            .Observe("idleModMsPerFrame", F(idle.ModMsPerFrame)).Observe("divingModMsPerFrame", F(diving.ModMsPerFrame)).Observe("afterModMsPerFrame", F(after.ModMsPerFrame))
            .Observe("idleFrameSecondsPerFrame", F(idle.Frames > 0 ? idle.RealSeconds / idle.Frames * 1000 : 0, "0.0") + " ms")
            .Observe("divingFrameSecondsPerFrame", F(diving.Frames > 0 ? diving.RealSeconds / diving.Frames * 1000 : 0, "0.0") + " ms")
            .Observe("drawCheckNsPerPawn", F(hidesNs, "0.0")).Observe("drawCheckPawns", mapPawns.Count).Observe("drawCheckHiddenNow", hidden)
            .Observe("idleTopTick", idle.TopTick).Observe("divingTopTick", diving.TopTick).Observe("afterTopTick", after.TopTick)
            .Observe("timedMethodsCalledWhileDiving", entries.Values.Count(e => e.Calls > 0) + " of " + entries.Count)
            .Evidence("Mod times are the outermost timed calls into the mod's own code, including the timing patches' own overhead, so they are upper bounds.")
            .Check(diving.ModMsPerTick < DivingTickBudgetMs && idle.ModMsPerTick < IdleTickBudgetMs &&
                   after.ModMsPerTick < IdleTickBudgetMs && diving.ModMsPerFrame < DivingFrameBudgetMs && idle.ModMsPerFrame < IdleFrameBudgetMs &&
                   after.ModMsPerFrame < IdleFrameBudgetMs,
                "the mod's tick or frame cost went over budget");
    }
}
