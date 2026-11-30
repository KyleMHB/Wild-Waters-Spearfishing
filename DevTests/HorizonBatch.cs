using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: horizon-api ticket 01 (spec .scratch/horizon-api), over horizon-edge tickets 01 to 04. With Endless
// Horizon 1.0.0.4 or later active on a coastal map, once its first ring is built, Spearfishing's seven edge layers are
// registered with it (soft surf's four in Waves' shore scope and joined to the map edge, reef and kelp in no scope) and it
// has built them on its own strips only; the bridge's terrain beyond the edge is Endless Horizon's HorizonWorld.BaseTerrainAt.
// Reef and kelp lie on the strips near sea, carry patches over the edge, are the same every time they are laid out, and none
// lie beyond the edge of a map with no reef. Inside Endless Horizon's build of a new ring, a map border section's reef lookup
// keeps the ring on screen while the edge's reads the pending one. A simulated missing API type, a forced error in the edge's draw callback, an
// Endless Horizon error in a map layer's question (swell, reef) and an error in an edge soft surf layer each give one horizon
// edge warning, no errors (Endless Horizon logs none for Spearfishing), an empty edge once Endless Horizon has rebuilt, and soft
// surf on the map still applied; clearing each brings the edge back. With soft surf on, its four layers have meshes on strips
// near sea and none inland, the swell meets the map's on the border, and the map's own surf joined to the edge changes only in
// Endless Horizon's blend band and meets the strips' on the border; turned off, the edge layers hide in the same frame and are
// gone after the rebuild; turned on again, they return after the rebuild. Without Endless Horizon (the default set) nothing is
// registered or logged.
//
// Run on both sets: `run spearfishing-horizon --mods endless-horizon` for the Endless Horizon cases and the default set (in
// run-all and run fast) for the case without it; each run marks the others not applicable. Setup with Endless Horizon: a
// second player home on a coastal tile with a 150x150 map from the game's own generator (as SurfBatch), made current and shown,
// removed at the end. The independent source is Endless Horizon itself, read by reflection here only (developer tests): its
// registry of layers, its own strip grid, the strips it built Spearfishing's layers on, whether it is still rebuilding, and its
// API's terrain.
public class HorizonBatch : Batch
{
    private const int GeneratedSize = 150, StateFrames = 600, RebuildFrames = 1500;
    private const string WarningPrefix = "[Spearfishing] Horizon edge"; // not translated

    private const string Without = "spearfishing.horizon-off-without-endless-horizon";
    private const string Strips = "spearfishing.horizon-strips-built";
    private const string Terrain = "spearfishing.horizon-terrain-beyond-edge";
    private const string Missing = "spearfishing.horizon-missing-member";
    private const string DrawError = "spearfishing.horizon-draw-error";
    // Ticket 02: reef and kelp beyond the edge.
    private const string ReefStrips = "spearfishing.horizon-reef-strips-near-sea";
    private const string ReefCarry = "spearfishing.horizon-reef-carries-over";
    private const string ReefSame = "spearfishing.horizon-reef-same-every-load";
    private const string ReefShot = "spearfishing.horizon-reef-edge-screenshot";
    private const string ReefEmpty = "spearfishing.horizon-reef-empty-grid";
    private const string ReefHot = "spearfishing.horizon-reef-hot-map-no-kelp";
    private const string ReefCold = "spearfishing.horizon-reef-cold-map-kelp";
    private const string FramesFreed = "spearfishing.horizon-frame-meshes-freed-on-rebuild";
    private const string SurfOn = "spearfishing.horizon-soft-surf-edge-on";
    private const string SurfOff = "spearfishing.horizon-soft-surf-edge-off";
    private const string SurfBack = "spearfishing.horizon-soft-surf-edge-returns";
    private const string SurfTrip = "spearfishing.horizon-soft-surf-trip-empties-edge";
    private const string SurfEdgeError = "spearfishing.horizon-soft-surf-edge-error";
    private const string SwellSeam = "spearfishing.horizon-swell-across-edge";
    private const string BorderJoin = "spearfishing.horizon-soft-surf-border-join";
    // Code review fixes: an Endless Horizon error asked from a map layer trips the horizon edge only.
    private const string SwellError = "spearfishing.horizon-swell-error-keeps-soft-surf";
    private const string ReefReentry = "spearfishing.horizon-reef-error-defers-border";
    // Review fixes: map-side readers keep the ring on screen while Endless Horizon builds.
    private const string MapOnScreen = "spearfishing.horizon-map-reads-ring-on-screen";
    private static readonly string[] WithCases =
    {
        Strips, Terrain, ReefStrips, ReefCarry, ReefSame, ReefShot, ReefEmpty, MapOnScreen, Missing, DrawError, SwellError, ReefReentry, SurfOn, SwellSeam,
        BorderJoin, SurfOff, SurfBack, SurfTrip, SurfEdgeError, ReefHot, ReefCold, FramesFreed,
    };

    private static readonly Dictionary<FloorMark, Type> FloorLayers = new()
    {
        [FloorMark.Reef] = typeof(SectionLayer_Reef), [FloorMark.KelpBrown] = typeof(SectionLayer_KelpBrown), [FloorMark.KelpOlive] = typeof(SectionLayer_KelpOlive),
    };

    // Soft surf's layers that carry on beyond the edge (tickets 03 and 04).
    private static readonly Type[] SurfEdgeLayers =
        { typeof(SectionLayer_SurfVeil), typeof(SectionLayer_SurfFoam), typeof(SectionLayer_SurfRoller), typeof(SectionLayer_Swell) };
    private const float SwellShotCameraSize = 45f;
    private const string SoftSurfTripPrefix = "[Spearfishing] Soft surf turned off"; // not translated
    private const float ShotCameraSize = 30f;
    // Endless Horizon's blend of Waves' shore field into the map along the edge (Compat_Waves.OutsideShore.InnerBand), in cells.
    private const int BlendBand = 24;

    public override string Id => "spearfishing-horizon";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase(Without, Levels.Mechanical),
        new PlannedCase(Strips, Levels.Mechanical),
        new PlannedCase(Terrain, Levels.Mechanical),
        new PlannedCase(ReefStrips, Levels.Mechanical),
        new PlannedCase(ReefCarry, Levels.PlayerWorkflow),
        new PlannedCase(ReefSame, Levels.Mechanical),
        new PlannedCase(ReefShot, Levels.Diagnostic),
        new PlannedCase(ReefEmpty, Levels.Mechanical),
        new PlannedCase(MapOnScreen, Levels.Mechanical),
        new PlannedCase(Missing, Levels.Mechanical),
        new PlannedCase(DrawError, Levels.PlayerWorkflow),
        new PlannedCase(SwellError, Levels.PlayerWorkflow),
        new PlannedCase(ReefReentry, Levels.Mechanical),
        new PlannedCase(SurfOn, Levels.PlayerWorkflow),
        new PlannedCase(SwellSeam, Levels.PlayerWorkflow),
        new PlannedCase(BorderJoin, Levels.PlayerWorkflow),
        new PlannedCase(SurfOff, Levels.PlayerWorkflow),
        new PlannedCase(SurfBack, Levels.PlayerWorkflow),
        new PlannedCase(SurfTrip, Levels.Mechanical),
        new PlannedCase(SurfEdgeError, Levels.PlayerWorkflow),
        new PlannedCase(ReefHot, Levels.PlayerWorkflow),
        new PlannedCase(ReefCold, Levels.PlayerWorkflow),
        new PlannedCase(FramesFreed, Levels.Mechanical),
    };

    private static bool HorizonLoaded => ModsConfig.IsActive(HorizonBridge.PackageId);

    // ---- Endless Horizon read by reflection (developer tests only: the independent source) ----

    private static object RingOf(Map map) => AccessTools.Method("EndlessHorizon.ExtensionMaps:RingOf")?.Invoke(null, new object[] { map }); // not translated

    private static readonly System.Reflection.FieldInfo LayerSection = AccessTools.Field(typeof(SectionLayer), "section"); // not translated

    // The strips Endless Horizon built Spearfishing's layers on and shows now (its ring's record for our owner).
    internal static List<(CellRect rect, SectionLayer layer)> EdgeLayers(Map map)
    {
        var list = new List<(CellRect, SectionLayer)>();
        if (RingOf(map) is not { } ring || Traverse.Create(ring).Property("Owners").GetValue() is not IEnumerable owners) return list; // not translated
        foreach (var work in owners)
        {
            if (Traverse.Create(work).Field("Owner").GetValue<string>() != HorizonBridge.Owner) continue; // not translated
            if (Traverse.Create(work).Field("Shown").GetValue() is not IEnumerable shown) continue; // not translated
            foreach (var strip in shown)
                list.Add((Traverse.Create(strip).Field("Rect").GetValue<CellRect>(), Traverse.Create(strip).Field("Layer").GetValue<SectionLayer>())); // not translated
        }
        return list;
    }

    // Whether Endless Horizon is still building, publishing or redrawing anything of the map's ring.
    internal static bool EdgeBusy(Map map) => RingOf(map) is { } ring && Traverse.Create(ring).Method("Busy").GetValue<string>() != null; // not translated

    // Endless Horizon's own strip grid for the map.
    private static List<CellRect> StripGrid(Map map)
    {
        if (RingOf(map) is not { } ring) return new List<CellRect>();
        var domain = Traverse.Create(ring).Field("domain").GetValue(); // not translated
        return domain == null ? new List<CellRect>() : Traverse.Create(domain).Method("StripRects", Section.Size).GetValue<List<CellRect>>() ?? new List<CellRect>(); // not translated
    }

    // Endless Horizon's registry entries for Spearfishing's layers: type, scopes, joinMapEdge, callDrawLayer.
    private static List<(Type type, string scopes, bool join, bool callDraw)> Registered()
    {
        var list = new List<(Type, string, bool, bool)>();
        if (AccessTools.Field("EndlessHorizon.ExtensionRegistry:Layers")?.GetValue(null) is not IEnumerable layers) return list; // not translated
        foreach (var l in layers)
        {
            var t = Traverse.Create(l);
            if (t.Field("Owner").GetValue<string>() != HorizonBridge.Owner) continue; // not translated
            list.Add((t.Field("Type").GetValue<Type>(), string.Join(",", t.Field("Scopes").GetValue<string[]>() ?? Array.Empty<string>()), // not translated
                t.Field("JoinMapEdge").GetValue<bool>(), t.Field("CallDrawLayer").GetValue<bool>())); // not translated
        }
        return list;
    }

    private static TerrainDef TheirTerrain(Map map, IntVec3 c) =>
        AccessTools.Method("EndlessHorizon.Api.HorizonWorld:BaseTerrainAt")?.Invoke(null, new object[] { map, c }) as TerrainDef; // not translated

    // Waits until Endless Horizon has nothing of the map's ring in hand for a few frames running.
    private static IEnumerable<Wait> Settled(Map map)
    {
        int quiet = 0;
        for (int i = 0; i < RebuildFrames && quiet < 5; i++)
        {
            quiet = EdgeBusy(map) ? 0 : quiet + 1;
            yield return Wait.Frames(1);
        }
        // Endless Horizon frees a retired layer two frames after the new one shows.
        yield return Wait.Frames(3);
    }

    // Waits until another of Spearfishing's rings went on screen after `shownBefore`, then until Endless Horizon has settled.
    private static IEnumerable<Wait> Refreshed(Map map, int shownBefore)
    {
        for (int i = 0; i < RebuildFrames && HorizonEdge.RingsShownForDeveloperTests <= shownBefore; i++) yield return Wait.Frames(1);
        foreach (var w in Settled(map)) yield return w;
    }

    // Waits until the edge holds none of Spearfishing's layers (after a trip or with the API gone), or holds some again.
    private static IEnumerable<Wait> UntilEdge(Map map, bool empty)
    {
        for (int i = 0; i < RebuildFrames && (EdgeLayers(map).Count == 0) != empty; i++) yield return Wait.Frames(1);
        foreach (var w in Settled(map)) yield return w;
    }

    // ---- Logs ----

    // The horizon edge's warnings in the game's log, repeats included.
    private static int EdgeWarnings() => Log.Messages
        .Where(m => m.type == LogMessageType.Warning && m.text != null && m.text.StartsWith(WarningPrefix)).Sum(m => m.repeats);

    private static int EdgeLines() => Log.Messages.Count(m => m.text != null && m.text.Contains(WarningPrefix));

    private static string LastEdgeWarning() =>
        Log.Messages.LastOrDefault(m => m.type == LogMessageType.Warning && m.text != null && m.text.StartsWith(WarningPrefix))?.text;

    private static int LogCount(string contains, LogMessageType type) =>
        Log.Messages.Where(m => m.type == type && m.text != null && m.text.Contains(contains)).Sum(m => m.repeats);

    private static int SoftSurfTripWarnings() => Log.Messages
        .Where(m => m.type == LogMessageType.Warning && m.text != null && m.text.StartsWith(SoftSurfTripPrefix)).Sum(m => m.repeats);

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        ctx.Setup($"Endless Horizon loaded {HorizonLoaded} (version {HorizonBridge.Version ?? "none"}); horizon edge available {HorizonBridge.Available}");
        if (!HorizonLoaded)
        {
            foreach (var id in WithCases) ctx.Begin(id).NotApplicable("Endless Horizon is not loaded (run with --mods endless-horizon)");
            foreach (var w in WithoutHorizon(ctx)) yield return w;
            yield break;
        }
        ctx.Begin(Without).NotApplicable("Endless Horizon is loaded (run on the default set)");

        var home = ctx.Map;
        var tile = CoastTile();
        if (!tile.Valid) throw new SetupException("no coastal tile for a new settlement in the seeded world"); // not translated
        var settlement = SettleUtility.AddNewHome(tile, Faction.OfPlayer);
        var map = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(GeneratedSize, 1, GeneratedSize), null);
        Current.Game.CurrentMap = map;
        CameraJumper.TryHideWorld();
        map.fogGrid.ClearAllFog();
        Find.CameraDriver.JumpToCurrentMapLoc(new IntVec3(2, 0, 2));
        ctx.Setup($"Developer settled coastal tile {(int)tile} ({Find.WorldGrid[tile].PrimaryBiome.defName}), generated its {GeneratedSize}x{GeneratedSize} map, made it current, cleared its fog and pointed the camera at its corner");
        var settings = SpearfishingMod.Settings;
        // The swell is its own setting, off by default; on here so the edge cases see every soft surf layer. Put back at the end.
        bool swellAtStart = settings.softSurfSwell;
        SoftSurf.SetSwell(true);
        ctx.Setup("Developer ticked Swell under Soft surf (SoftSurf.SetSwell, as the settings row does)");
        try
        {
            // Endless Horizon builds its first ring over the frames after the map is first drawn; its coast search can rebuild it
            // seconds later.
            for (int i = 0; i < StateFrames && HorizonEdge.RingOnScreen(map) == null; i++) yield return Wait.Frames(1);
            yield return Wait.Seconds(3);
            foreach (var w in Settled(map)) yield return w;
            foreach (var w in Cases(ctx, map)) yield return w;
            foreach (var w in ClimateMap(ctx, map, hot: true)) yield return w;
            foreach (var w in ClimateMap(ctx, map, hot: false)) yield return w;
        }
        finally
        {
            settings.simulateHorizonDrawError = false;
            SoftSurfStep.SimulateEdgeDrawErrorForDeveloperTests = false;
            HorizonBridge.SimulateMapLookupErrorForDeveloperTests = null;
            WavesBridge.ClearSoftSurfTripForDeveloperTests();
            SoftSurf.SetForSession(null);
            SoftSurf.SetSwell(swellAtStart);
            // Always looked up again, so a case stopped part way never leaves the API missing.
            settings.simulateMissingHorizonMember = "";
            HorizonBridge.ResolveAgainForDeveloperTests();
            HorizonBridge.ClearTripForDeveloperTests();
            if (home is { Disposed: false }) Current.Game.CurrentMap = home;
            Current.Game.DeinitAndRemoveMap(map, false);
            settlement.Destroy();
            CameraJumper.TryHideWorld();
            ctx.Setup("Developer cleared the simulated missing API type and draw errors, reset the horizon and soft surf breakers, handed soft surf back to its setting, put Swell back and removed the coastal map"); // not translated
        }
    }

    private static IEnumerable<Wait> WithoutHorizon(BatchContext ctx)
    {
        var map = ctx.Map;
        int linesBefore = EdgeLines();
        yield return Wait.Frames(60);
        int lines = EdgeLines();
        int registered = HorizonEdge.LayerTypesForDeveloperTests.Count;
        ctx.Begin(Without)
            .Expect("available", false).Expect("edgeActive", false).Expect("layersRegistered", 0).Expect("horizonEdgeLogLines", 0)
            .Observe("available", HorizonBridge.Available).Observe("edgeActive", HorizonBridge.EdgeActive(map))
            .Observe("layersRegistered", registered).Observe("horizonEdgeLogLines", lines)
            .Observe("horizonEdgeLogLinesBeforeWindow", linesBefore)
            .Check(!HorizonBridge.Available && !HorizonBridge.EdgeActive(map) && registered == 0 && lines == 0,
                "without Endless Horizon the horizon edge turned on, registered layers or logged");
    }

    private static string Key(CellRect r) => $"{r.minX},{r.minZ},{r.maxX},{r.maxZ}";

    private IEnumerable<Wait> Cases(BatchContext ctx, Map map)
    {
        // ---- Our layers on Endless Horizon's strips ----
        var registered = Registered();
        var expected = FloorLayers.Values.Concat(SurfEdgeLayers).ToList();
        bool allRegistered = expected.All(t => registered.Any(r => r.type == t)) && registered.Count == expected.Count;
        bool scopesRight = registered.All(r => SurfEdgeLayers.Contains(r.type) ? r.scopes == HorizonEdge.ShoreScope && r.join : r.scopes == "" && !r.join);
        bool callDraw = registered.All(r => r.callDraw);
        var shown = EdgeLayers(map);
        var grid = new HashSet<string>(StripGrid(map).Select(Key));
        int offGrid = shown.Count(s => !grid.Contains(Key(s.rect)));
        int sectionMismatch = shown.Count(s => LayerSection.GetValue(s.layer) is not Section sec || sec.CellRect != s.rect || sec.map != map);
        int ring = HorizonBridge.RingWidth(map);
        ctx.Begin(Strips)
            .Expect("edgeActive", true).Expect("ringWidth", "> 0").Expect("registered", "the 7 edge layer types").Expect("scopesAndJoin", true)
            .Expect("callDrawLayer", true).Expect("layersShown", "> 0").Expect("layersOffEndlessHorizonsGrid", 0).Expect("standInsWithStripRect", "all")
            .Observe("edgeActive", HorizonBridge.EdgeActive(map)).Observe("ringWidth", ring)
            .Observe("registered", string.Join(", ", registered.Select(r => $"{r.type.Name} [{r.scopes}] join {r.join}")))
            .Observe("scopesAndJoin", scopesRight).Observe("callDrawLayer", callDraw).Observe("stripGrid", grid.Count)
            .Observe("layersShown", shown.Count).Observe("stripsWithLayers", shown.Select(s => Key(s.rect)).Distinct().Count())
            .Observe("layersOffEndlessHorizonsGrid", offGrid).Observe("standInsWithStripRect", sectionMismatch == 0 ? "all" : $"{sectionMismatch} differ")
            .Check(HorizonBridge.EdgeActive(map) && ring > 0 && allRegistered && scopesRight && callDraw && shown.Count > 0 && offGrid == 0 && sectionMismatch == 0,
                "the edge layers are not all registered as the spec says, none were built, or one lies off Endless Horizon's strips");

        // ---- Terrain: the map's own inside it, Endless Horizon's HorizonWorld beyond, none past the ring ----
        var mapCell = new IntVec3(map.Size.x / 2, 0, map.Size.z / 2);
        var beyond = new[] { new IntVec3(-1, 0, 5), new IntVec3(map.Size.x + 3, 0, map.Size.z / 2), new IntVec3(20, 0, -ring + 1),
            new IntVec3(map.Size.x / 2, 0, map.Size.z + ring - 1), new IntVec3(-ring, 0, -ring) };
        var past = new IntVec3(map.Size.x + ring + 2, 0, 0);
        bool insideMatches = HorizonBridge.TerrainAt(map, mapCell) == map.terrainGrid.BaseTerrainAt(mapCell);
        int beyondMatching = beyond.Count(c => HorizonBridge.TerrainAt(map, c) is { } t && t == TheirTerrain(map, c));
        // The near-sea test reads terrain in bulk (CopyTerrain): it must agree with one cell at a time on Endless Horizon's grid.
        var gridRects = StripGrid(map);
        int nearSeaDiffering = gridRects.Count(r => HorizonEdge.SeaNear(map, r) != NearSea(map, r));
        ctx.Begin(Terrain)
            .Expect("insideIsMapBaseTerrain", true).Expect("beyondMatchingHorizonWorld", $"{beyond.Length} of {beyond.Length} (non-null)")
            .Expect("pastRingWidth", "null").Expect("stripsWhereBulkSeaNearDiffers", 0)
            .Observe("insideIsMapBaseTerrain", insideMatches).Observe("beyondMatchingHorizonWorld", $"{beyondMatching} of {beyond.Length} (non-null)")
            .Observe("beyondTerrain", string.Join(", ", beyond.Select(c => $"{c.x},{c.z} {HorizonBridge.TerrainAt(map, c)?.defName ?? "null"}")))
            .Observe("pastRingWidth", HorizonBridge.TerrainAt(map, past)?.defName ?? "null")
            .Observe("stripsChecked", gridRects.Count).Observe("stripsWhereBulkSeaNearDiffers", nearSeaDiffering)
            .Check(insideMatches && beyondMatching == beyond.Length && HorizonBridge.TerrainAt(map, past) == null && gridRects.Count > 0 && nearSeaDiffering == 0,
                "TerrainAt did not give the map's own terrain inside it, Endless Horizon's beyond the edge, or null past the ring");

        foreach (var w in ReefCases(ctx, map)) yield return w;
        foreach (var w in MapReadsOnScreenCase(ctx, map)) yield return w;

        // ---- Protections, each with soft surf applied, which must stay applied (spec story 11) ----
        var settings = SpearfishingMod.Settings;
        int shownBefore = HorizonEdge.RingsShownForDeveloperTests;
        bool wasApplied = SoftSurf.Applied;
        SoftSurf.SetForSession(true);
        ctx.Setup("Developer turned soft surf on for the session, so each failure below also checks soft surf on the map stays applied");
        if (!wasApplied) foreach (var w in Refreshed(map, shownBefore)) yield return w;
        foreach (var w in Failure(ctx, map, Missing, "Developer simulated Endless Horizon's HorizonInfo API type as missing and looked the API up again, as a load on an Endless Horizon without it would (registration stays from startup)",
                     () =>
                     {
                         settings.simulateMissingHorizonMember = "HorizonInfo"; // not translated
                         HorizonBridge.ResolveAgainForDeveloperTests();
                     },
                     () =>
                     {
                         settings.simulateMissingHorizonMember = "";
                         HorizonBridge.ResolveAgainForDeveloperTests();
                     },
                     extra: () => ("available", "False", HorizonBridge.Available.ToString(), !HorizonBridge.Available))) yield return w;
        foreach (var w in Failure(ctx, map, DrawError, "Developer set simulateHorizonDrawError, so the edge's next draw callback (Endless Horizon's before stage) throws once",
                     () => settings.simulateHorizonDrawError = true,
                     () =>
                     {
                         settings.simulateHorizonDrawError = false;
                         HorizonBridge.ClearTripForDeveloperTests();
                     },
                     extra: () => ("errorThrown", "True", (!settings.simulateHorizonDrawError).ToString(), !settings.simulateHorizonDrawError))) yield return w;

        foreach (var w in SwellErrorCase(ctx, map)) yield return w;
        foreach (var w in ReefReentryCase(ctx, map)) yield return w;

        foreach (var w in SoftSurfCases(ctx, map)) yield return w;
    }

    private static int MapSectionsWith(Map map, Type type)
    {
        int n = 0;
        for (int z = 0; z < map.Size.z; z += Section.Size)
            for (int x = 0; x < map.Size.x; x += Section.Size)
                if (HasMesh(map.mapDrawer.SectionAt(new IntVec3(x, 0, z))?.GetLayer(type))) n++;
        return n;
    }

    // An Endless Horizon error while a map section builds the swell (inside soft surf's guard) must trip the horizon edge,
    // not soft surf: the swell falls back to a map-only field and soft surf on the map stays applied (story 11).
    private IEnumerable<Wait> SwellErrorCase(BatchContext ctx, Map map)
    {
        foreach (var w in Settled(map)) yield return w;
        int ring = HorizonBridge.RingWidth(map), ringBefore = SwellField.RingForDeveloperTests(map);
        long errors = CaseErrors.Mark;
        int horizonWarnings = EdgeWarnings(), surfWarnings = SoftSurfTripWarnings();
        bool appliedBefore = SoftSurf.Applied;
        SwellField.ForgetForDeveloperTests(map);
        HorizonBridge.SimulateMapLookupErrorForDeveloperTests = "swell"; // not translated
        map.mapDrawer.RegenerateLayerNow(typeof(SectionLayer_Swell));
        ctx.Setup("Developer marked the map's swell field stale, armed a one-shot Endless Horizon error in the swell's next question about the edge, and rebuilt the map's swell sections (as a sea or land change does)");
        foreach (var w in UntilEdge(map, empty: true)) yield return w;
        bool consumed = HorizonBridge.SimulateMapLookupErrorForDeveloperTests == null;
        HorizonBridge.SimulateMapLookupErrorForDeveloperTests = null;
        bool tripped = HorizonBridge.Tripped, applied = SoftSurf.Applied, surfTripped = WavesBridge.SoftSurfTripped;
        int edgeWarnings = EdgeWarnings() - horizonWarnings, surfTrips = SoftSurfTripWarnings() - surfWarnings;
        int fieldRing = SwellField.RingForDeveloperTests(map), swellSections = MapSectionsWith(map, typeof(SectionLayer_Swell));
        int edgeLayers = EdgeLayers(map).Count;
        long errorsInWindow = CaseErrors.Mark - errors;
        if (surfTripped)
        {
            WavesBridge.ClearSoftSurfTripForDeveloperTests();
            SoftSurf.SetForSession(true);
        }
        int shownBefore = HorizonEdge.RingsShownForDeveloperTests;
        HorizonBridge.ClearTripForDeveloperTests();
        foreach (var w in Refreshed(map, shownBefore)) yield return w;
        // Soft surf's frame update rebuilds the map's field for the ring now on screen.
        yield return Wait.Frames(10);
        int ringAfter = SwellField.RingForDeveloperTests(map);
        ctx.Begin(SwellError)
            .Expect("softSurfAppliedBefore", true).Expect("ringBefore", ring).Expect("errorThrown", true).Expect("horizonTripped", true)
            .Expect("horizonEdgeWarnings", 1).Expect("softSurfApplied", true).Expect("softSurfTripped", false).Expect("softSurfTripWarnings", 0)
            .Expect("fieldRing", "0 (map only)").Expect("mapSwellSections", "> 0").Expect("edgeLayersAfterRebuild", 0).Expect("errorsInWindow", 0)
            .Expect("fieldRingAfterClearing", ring)
            .Observe("softSurfAppliedBefore", appliedBefore).Observe("ringBefore", ringBefore).Observe("errorThrown", consumed)
            .Observe("horizonTripped", tripped).Observe("horizonEdgeWarnings", edgeWarnings).Observe("softSurfApplied", applied)
            .Observe("softSurfTripped", surfTripped).Observe("softSurfTripWarnings", surfTrips).Observe("fieldRing", fieldRing)
            .Observe("mapSwellSections", swellSections).Observe("edgeLayersAfterRebuild", edgeLayers).Observe("errorsInWindow", errorsInWindow)
            .Observe("fieldRingAfterClearing", ringAfter)
            .Check(appliedBefore && ringBefore == ring && consumed && tripped && edgeWarnings == 1 && applied && !surfTripped && surfTrips == 0 &&
                   fieldRing == 0 && swellSections > 0 && edgeLayers == 0 && errorsInWindow == 0 && ringAfter == ring,
                "an Endless Horizon error in the map's swell build tripped soft surf, left the edge on, or the swell did not fall back to the map or come back");
    }

    // An Endless Horizon error while a map border section builds its reef overlay trips the horizon edge; the trip must not
    // rebuild that same layer while its build is still running (it would finalize its mesh twice), only later.
    private IEnumerable<Wait> ReefReentryCase(BatchContext ctx, Map map)
    {
        foreach (var w in Settled(map)) yield return w;
        SectionLayer layer = null;
        var at = IntVec3.Invalid;
        foreach (var (cell, _) in BorderCells(map))
        {
            var section = map.mapDrawer.SectionAt(cell);
            layer = FloorLayers.Values.Select(t => section?.GetLayer(t)).FirstOrDefault(l => l != null && HasMesh(l));
            if (layer == null) continue;
            at = section.botLeft;
            break;
        }
        if (layer == null)
        {
            ctx.Begin(ReefReentry).SetupFailed("no map border section has a reef or kelp mesh"); // not translated
            yield break;
        }
        const string Twice = "Finalizing mesh which is already finalized"; // not translated
        long errors = CaseErrors.Mark;
        int horizonWarnings = EdgeWarnings(), twiceBefore = LogCount(Twice, LogMessageType.Warning);
        HorizonBridge.SimulateMapLookupErrorForDeveloperTests = "reef"; // not translated
        layer.Regenerate();
        bool consumed = HorizonBridge.SimulateMapLookupErrorForDeveloperTests == null;
        HorizonBridge.SimulateMapLookupErrorForDeveloperTests = null;
        int vertsAfterTrip = layer.subMeshes.Sum(s => s.finalized && s.mesh != null ? s.mesh.vertexCount : 0);
        int twice = LogCount(Twice, LogMessageType.Warning) - twiceBefore;
        layer.Regenerate();
        int vertsClean = layer.subMeshes.Sum(s => s.finalized && s.mesh != null ? s.mesh.vertexCount : 0);
        ctx.Setup($"Developer armed a one-shot Endless Horizon error in the next reef question and rebuilt the {layer.GetType().Name} layer of the map border section at {at} (as RimWorld rebuilds a section), then rebuilt it once more with the edge off");
        foreach (var w in UntilEdge(map, empty: true)) yield return w;
        bool tripped = HorizonBridge.Tripped;
        int edgeWarnings = EdgeWarnings() - horizonWarnings, edgeLayers = EdgeLayers(map).Count;
        long errorsInWindow = CaseErrors.Mark - errors;
        HorizonBridge.ClearTripForDeveloperTests();
        foreach (var w in UntilEdge(map, empty: false)) yield return w;
        bool back = EdgeLayers(map).Count > 0;
        ctx.Begin(ReefReentry)
            .Expect("errorThrown", true).Expect("horizonTripped", true).Expect("horizonEdgeWarnings", 1).Expect("edgeLayersAfterRebuild", 0)
            .Expect("finalizedTwiceWarnings", 0).Expect("verticesAfterTrip", $"{vertsClean} (a clean rebuild's)").Expect("errorsInWindow", 0)
            .Expect("edgeBackAfterClearing", true)
            .Observe("errorThrown", consumed).Observe("horizonTripped", tripped).Observe("horizonEdgeWarnings", edgeWarnings)
            .Observe("edgeLayersAfterRebuild", edgeLayers).Observe("finalizedTwiceWarnings", twice).Observe("verticesAfterTrip", vertsAfterTrip)
            .Observe("errorsInWindow", errorsInWindow).Observe("edgeBackAfterClearing", back)
            .Check(consumed && tripped && edgeWarnings == 1 && edgeLayers == 0 && twice == 0 && vertsAfterTrip == vertsClean && errorsInWindow == 0 && back,
                "a reef lookup error in a border section's build rebuilt that layer while it was still building, left the edge on, or the edge did not come back");
    }

    // ---- Reef and kelp beyond the edge (ticket 02) ----

    private static bool HasFloorMesh(SectionLayer layer) => layer != null && layer.subMeshes.Any(s => s.finalized && s.mesh != null && s.mesh.vertexCount > 0);

    // The map's border cells with the direction out of the map from each (corners twice).
    private static IEnumerable<(IntVec3 cell, IntVec3 dir)> BorderCells(Map map)
    {
        int w = map.Size.x, h = map.Size.z;
        for (int z = 0; z < h; z++)
        {
            yield return (new IntVec3(0, 0, z), IntVec3.West);
            yield return (new IntVec3(w - 1, 0, z), IntVec3.East);
        }
        for (int x = 0; x < w; x++)
        {
            yield return (new IntVec3(x, 0, 0), IntVec3.South);
            yield return (new IntVec3(x, 0, h - 1), IntVec3.North);
        }
    }

    // Marks beyond the edge, over the whole ring: reef, kelp, and the cells where two layouts differ.
    private static (int reef, int kelp, int differ) CountBeyond(Map map, EdgeReefLayout a, EdgeReefLayout b = null)
    {
        int reef = 0, kelp = 0, differ = 0, r = a.Ring;
        for (int z = -r; z < map.Size.z + r; z++)
            for (int x = -r; x < map.Size.x + r; x++)
            {
                if (x >= 0 && z >= 0 && x < map.Size.x && z < map.Size.z) continue;
                var m = a.MarkAt(x, z);
                if (m == FloorMark.Reef) reef++;
                else if (m.IsKelp()) kelp++;
                if (b != null && b.MarkAt(x, z) != m) differ++;
            }
        return (reef, kelp, differ);
    }

    private IEnumerable<Wait> ReefCases(BatchContext ctx, Map map)
    {
        var floor = MapComponent_FishStock.Of(map);
        var layout = ReefBeyondEdge.For(map);
        var grid = StripGrid(map);
        var shown = EdgeLayers(map);
        bool HasLayer(CellRect r, Type t) => shown.Any(s => s.rect == r && s.layer.GetType() == t);
        SectionLayer LayerAt(CellRect r, Type t) => shown.FirstOrDefault(s => s.rect == r && s.layer.GetType() == t).layer;

        // ---- Strips near sea get reef and kelp layers, inland ones none ----
        var nearSea = grid.Where(r => NearSea(map, r)).ToList();
        int inlandWithFloor = grid.Count(r => !NearSea(map, r) && FloorLayers.Values.Any(t => HasLayer(r, t)));
        int nearWithoutFloor = nearSea.Count(r => FloorLayers.Values.Any(t => !HasLayer(r, t)));
        var meshes = FloorLayers.ToDictionary(kv => kv.Key, kv => grid.Count(r => HasFloorMesh(LayerAt(r, kv.Value))));
        var totals = layout == null ? (0, 0, 0) : CountBeyond(map, layout);
        ctx.Begin(ReefStrips)
            .Expect("layout", "present").Expect("mapMarks", "> 0").Expect("stripsWithReefMesh", "> 0").Expect("inlandStripsWithFloorLayers", 0)
            .Expect("nearSeaStripsMissingAFloorLayer", 0)
            .Observe("layout", layout == null ? "none" : "present").Observe("mapMarks", floor.ReefCellCount + floor.KelpCellCount)
            .Observe("mapReef", floor.ReefCellCount).Observe("mapKelp", floor.KelpCellCount)
            .Observe("beyondReef", totals.Item1).Observe("beyondKelp", totals.Item2)
            .Observe("strips", grid.Count).Observe("stripsNearSea", nearSea.Count)
            .Observe("stripsWithReefMesh", meshes[FloorMark.Reef]).Observe("stripsWithBrownKelpMesh", meshes[FloorMark.KelpBrown])
            .Observe("stripsWithOliveKelpMesh", meshes[FloorMark.KelpOlive])
            .Observe("inlandStripsWithFloorLayers", inlandWithFloor).Observe("nearSeaStripsMissingAFloorLayer", nearWithoutFloor)
            .Check(layout != null && floor.ReefCellCount + floor.KelpCellCount > 0 && meshes[FloorMark.Reef] > 0 && inlandWithFloor == 0 && nearWithoutFloor == 0,
                "the strips near sea have no reef mesh, or a strip inland has a floor layer");

        // ---- A patch touching the edge carries on into the band, and the strip there draws it ----
        int patchCells = 0, bandCells = 0, mismatched = 0, notDrawn = 0;
        IntVec3? focus = null;
        string example = null;
        foreach (var (cell, dir) in BorderCells(map))
        {
            var mark = floor.GeneratedMarkAt(cell);
            if (mark == FloorMark.Bare) continue;
            patchCells++;
            for (int k = 1; k <= ReefBeyondEdge.CarryOverBand; k++)
            {
                var b = cell + dir * k;
                if (!IsOcean(HorizonBridge.TerrainAt(map, b))) continue;
                bandCells++;
                var got = layout?.MarkAt(b.x, b.z) ?? FloorMark.Bare;
                if (got != mark)
                {
                    mismatched++;
                    example ??= $"{b.x},{b.z} {got} for edge {cell.x},{cell.z} {mark}";
                }
                if (k == 1)
                {
                    var rect = grid.FirstOrDefault(r => r.Contains(b));
                    if (!HasFloorMesh(LayerAt(rect, FloorLayers[mark]))) notDrawn++;
                    else focus ??= cell;
                }
            }
        }
        ctx.Begin(ReefCarry)
            .Expect("edgeCellsWithReefOrKelp", "> 0").Expect("bandCellsChecked", "> 0").Expect("bandCellsNotCopied", 0).Expect("firstBandCellsNotDrawn", 0)
            .Observe("edgeCellsWithReefOrKelp", patchCells).Observe("bandCellsChecked", bandCells).Observe("bandCellsNotCopied", mismatched)
            .Observe("firstMismatch", example ?? "none").Observe("firstBandCellsNotDrawn", notDrawn)
            .Check(patchCells > 0 && bandCells > 0 && mismatched == 0 && notDrawn == 0,
                "a reef or kelp patch on the map edge did not carry on into the carry-over band, or the strip there did not draw it");

        // ---- The same marks every time they are laid out ----
        var again = ReefBeyondEdge.GenerateForDeveloperTests(map);
        var compared = layout == null || again == null ? (0, 0, -1) : CountBeyond(map, layout, again);
        ctx.Begin(ReefSame)
            .Expect("marksBeyond", "> 0").Expect("cellsDiffering", 0)
            .Observe("marksBeyond", compared.Item1 + compared.Item2).Observe("cellsDiffering", compared.Item3)
            .Check(compared.Item1 + compared.Item2 > 0 && compared.Item3 == 0, "laying the reef beyond the edge out again gave other marks");

        // ---- One screenshot at the edge for the look check ----
        var shots = new List<string>();
        if (focus is { } f)
        {
            Find.CameraDriver.SetRootPosAndSize(f.ToVector3Shifted(), 24f);
            yield return Wait.Frames(30);
            foreach (var w in Shot("horizon-edge-reef", shots)) yield return w;
        }
        var shot = ctx.Begin(ReefShot).Expect("screenshot", "written").Observe("screenshot", shots.Count == 1 ? "written" : "none")
            .Observe("camera", focus?.ToString() ?? "no carried patch");
        foreach (var s in shots) shot.Evidence("screenshot " + s);
        shot.Check(shots.Count == 1, "no screenshot of a carried patch at the edge");

        // ---- A map whose reef grid holds no marks gets nothing beyond the edge ----
        var saved = map.AllCells.Select(c => (c, floor.GeneratedMarkAt(c))).Where(p => p.Item2 != FloorMark.Bare).ToList();
        foreach (var (c, _) in saved) floor.SetMark(c, FloorMark.Bare);
        int shownBefore = HorizonEdge.RingsShownForDeveloperTests;
        HorizonBridge.RequestRefreshForDeveloperTests(map);
        ctx.Setup($"Developer cleared all {saved.Count} reef and kelp marks from the map's reef grid and asked Endless Horizon to rebuild the edge, as for a map from a save made before the mod");
        foreach (var w in Refreshed(map, shownBefore)) yield return w;
        var empty = ReefBeyondEdge.For(map);
        var emptyTotals = empty == null ? (-1, -1, 0) : CountBeyond(map, empty);
        int emptyMeshes = EdgeLayers(map).Count(s => FloorLayers.Values.Contains(s.layer.GetType()) && HasFloorMesh(s.layer));
        foreach (var (c, m) in saved) floor.SetMark(c, m);
        shownBefore = HorizonEdge.RingsShownForDeveloperTests;
        HorizonBridge.RequestRefreshForDeveloperTests(map);
        ctx.Setup("Developer put the marks back and asked Endless Horizon to rebuild the edge");
        foreach (var w in Refreshed(map, shownBefore)) yield return w;
        ctx.Begin(ReefEmpty)
            .Expect("layoutAny", false).Expect("marksBeyond", 0).Expect("floorMeshesOnStrips", 0).Expect("marksRestored", saved.Count)
            .Observe("layoutAny", empty?.Any.ToString() ?? "no layout").Observe("marksBeyond", emptyTotals.Item1 + emptyTotals.Item2)
            .Observe("floorMeshesOnStrips", emptyMeshes).Observe("marksRestored", floor.ReefCellCount + floor.KelpCellCount)
            .Check(empty is { Any: false } && emptyTotals.Item1 + emptyTotals.Item2 == 0 && emptyMeshes == 0 && floor.ReefCellCount + floor.KelpCellCount == saved.Count,
                "with an empty reef grid the edge still laid out or drew reef or kelp");
    }

    // While Endless Horizon builds a new ring, a map border section's reef lookup must keep the ring on screen, while the edge's
    // own lookup reads the pending one. Endless Horizon reports IsBuilding only inside its build callbacks, so the case asks
    // both lookups from the end of Spearfishing's build step, just after it made the new ring pending.
    private IEnumerable<Wait> MapReadsOnScreenCase(BatchContext ctx, Map map)
    {
        foreach (var w in Settled(map)) yield return w;
        var onScreen = ReefBeyondEdge.For(map);
        if (onScreen == null)
        {
            ctx.Begin(MapOnScreen).SetupFailed("no reef layout on screen to compare with"); // not translated
            yield break;
        }
        bool asked = false, building = false;
        EdgeReefLayout mapSide = null, edgeSide = null;
        HorizonEdge.RingStepFinishedForDeveloperTests = m =>
        {
            if (m != map || asked) return;
            asked = true;
            building = HorizonBridge.Building(m);
            mapSide = ReefBeyondEdge.ForMapSectionForDeveloperTests(m);
            edgeSide = ReefBeyondEdge.For(m);
        };
        try
        {
            int shownBefore = HorizonEdge.RingsShownForDeveloperTests;
            HorizonBridge.RequestRefreshForDeveloperTests(map);
            ctx.Setup("Developer asked Endless Horizon to rebuild the edge, and at the end of Spearfishing's build step (inside Endless Horizon's build callback, with the new ring pending) asked the map border sections' reef lookup and the edge's");
            foreach (var w in Refreshed(map, shownBefore)) yield return w;
        }
        finally
        {
            HorizonEdge.RingStepFinishedForDeveloperTests = null;
        }
        var after = ReefBeyondEdge.For(map);
        ctx.Begin(MapOnScreen)
            .Expect("askedInsideBuildStep", true).Expect("endlessHorizonBuilding", true).Expect("mapSideIsRingOnScreen", true)
            .Expect("edgeSideIsPendingRing", true).Expect("pendingRingOnScreenAfter", true)
            .Observe("askedInsideBuildStep", asked).Observe("endlessHorizonBuilding", building)
            .Observe("mapSideIsRingOnScreen", ReferenceEquals(mapSide, onScreen))
            .Observe("edgeSideIsPendingRing", edgeSide != null && !ReferenceEquals(edgeSide, onScreen))
            .Observe("pendingRingOnScreenAfter", edgeSide != null && ReferenceEquals(after, edgeSide))
            .Check(asked && building && ReferenceEquals(mapSide, onScreen) && edgeSide != null && !ReferenceEquals(edgeSide, onScreen) && ReferenceEquals(after, edgeSide),
                "a map-side reef lookup during Endless Horizon's build read the pending ring, or the edge's did not");
    }

    // ---- A hot coastal map: no kelp beyond the edge, as on the map. A cold one: kelp beyond the edge, drawn on the strips (the
    // temperate test map happened to be too warm for kelp) ----
    private IEnumerable<Wait> ClimateMap(BatchContext ctx, Map coastal, bool hot)
    {
        var gen = GenStep_Reef.Settings;
        string id = hot ? ReefHot : ReefCold;
        string climate = hot ? $"at {gen.noKelpFrom + 2f} C or more" : $"under {gen.oliveKelpFrom - 2f} C"; // not translated
        PlanetTile tile;
        Rand.PushState(Find.World.info.Seed + (hot ? 1 : 2));
        try
        {
            tile = TileFinder.RandomSettlementTileFor(Faction.OfPlayer, true, t => Find.World.CoastDirectionAt(t).IsValid &&
                (hot ? Find.WorldGrid[t].temperature >= gen.noKelpFrom + 2f : Find.WorldGrid[t].temperature < gen.oliveKelpFrom - 2f));
        }
        finally
        {
            Rand.PopState();
        }
        if (!tile.Valid)
        {
            ctx.Begin(id).NotApplicable($"no coastal tile {climate} for a new settlement in the seeded world");
            if (!hot) ctx.Begin(FramesFreed).NotApplicable("no cold coastal tile");
            yield break;
        }
        var settlement = SettleUtility.AddNewHome(tile, Faction.OfPlayer);
        var map = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(GeneratedSize, 1, GeneratedSize), null);
        Current.Game.CurrentMap = map;
        CameraJumper.TryHideWorld();
        map.fogGrid.ClearAllFog();
        Find.CameraDriver.JumpToCurrentMapLoc(new IntVec3(2, 0, 2));
        ctx.Setup($"Developer settled a coastal tile {climate}, {(int)tile} ({Find.WorldGrid[tile].PrimaryBiome.defName}, {Find.WorldGrid[tile].temperature:0.0} C), generated its {GeneratedSize}x{GeneratedSize} map and made it current");
        try
        {
            for (int i = 0; i < StateFrames && HorizonEdge.RingOnScreen(map) == null; i++) yield return Wait.Frames(1);
            yield return Wait.Seconds(3);
            foreach (var w in Settled(map)) yield return w;
            var floor = MapComponent_FishStock.Of(map);
            var layout = ReefBeyondEdge.For(map);
            var totals = layout == null ? (-1, -1, 0) : CountBeyond(map, layout);
            int kelpMeshes = EdgeLayers(map).Count(s => s.layer is SectionLayer_Kelp && HasFloorMesh(s.layer));
            // On the cold coast, a look check with soft surf on: surf, reef and kelp crossing the edge into Endless Horizon's fog,
            // at the border cell with the most kelp carried over.
            var shots = new List<string>();
            if (!hot && layout != null && SoftSurf.Available)
            {
                var spot = BorderCells(map).Where(b => floor.GeneratedMarkAt(b.cell).IsKelp())
                    .OrderByDescending(b => Enumerable.Range(1, ReefBeyondEdge.CarryOverBand).Count(k => layout.MarkAt((b.cell + b.dir * k).x, (b.cell + b.dir * k).z).IsKelp()))
                    .Select(b => (IntVec3?)b.cell).FirstOrDefault();
                int shown = HorizonEdge.RingsShownForDeveloperTests;
                bool wasApplied = SoftSurf.Applied;
                SoftSurf.SetForSession(true);
                ctx.Setup("Developer turned soft surf on for the session on the cold coast, for a look at the edge");
                if (!wasApplied) foreach (var w in Refreshed(map, shown)) yield return w;
                if (spot is { } s)
                {
                    Find.CameraDriver.SetRootPosAndSize(s.ToVector3Shifted(), ShotCameraSize);
                    yield return Wait.Frames(30);
                    foreach (var w in Shot("horizon-edge-cold-soft-surf-kelp", shots)) yield return w;
                }
            }
            if (!hot && (layout == null || !SoftSurf.Applied)) ctx.Begin(FramesFreed).NotApplicable("needs soft surf on and a reef layout beyond the edge");
            else if (!hot) foreach (var w in FramesFreedCase(ctx, map)) yield return w;
            var c = ctx.Begin(id)
                .Expect("mapKelp", hot ? "0" : "> 0").Expect("layout", "present").Expect("kelpBeyond", hot ? "0" : "> 0")
                .Expect("stripsWithKelpMesh", hot ? "0" : "> 0")
                .Observe("temperature", Find.WorldGrid[tile].temperature).Observe("mapReef", floor.ReefCellCount).Observe("mapKelp", floor.KelpCellCount)
                .Observe("layout", layout == null ? "none" : "present").Observe("reefBeyond", totals.Item1).Observe("kelpBeyond", totals.Item2)
                .Observe("stripsWithKelpMesh", kelpMeshes);
            foreach (var s in shots) c.Evidence("screenshot " + s);
            if (hot) c.Check(floor.KelpCellCount == 0 && layout != null && totals.Item2 == 0 && kelpMeshes == 0, "a hot map got kelp beyond the edge");
            else c.Check(floor.KelpCellCount > 0 && layout != null && totals.Item2 > 0 && kelpMeshes > 0, "a cold map got no kelp beyond the edge, or the strips drew none");
        }
        finally
        {
            SoftSurf.SetForSession(null);
            if (coastal is { Disposed: false }) Current.Game.CurrentMap = coastal;
            Current.Game.DeinitAndRemoveMap(map, false);
            settlement.Destroy();
            CameraJumper.TryHideWorld();
            ctx.Setup($"Developer removed the coastal map {climate}"); // not translated
        }
    }

    // The frame meshes (foam and kelp) held as sub-meshes by the layers still in use, on every map, and how many of them are not disabled.
    // Endless Horizon and RimWorld free a retired layer by its sub-meshes only, never by Dispose.
    private static (int held, int notDisabled) HeldFrameMeshes()
    {
        int held = 0, notDisabled = 0;
        void Count(SectionLayer layer)
        {
            if (layer == null) return;
            foreach (var sub in layer.subMeshes)
                if (sub.mesh != null && FrameNames.Contains(sub.mesh.name)) { held++; if (!sub.disabled) notDisabled++; }
        }
        foreach (var m in Find.Maps)
        {
            for (int z = 0; z < m.Size.z; z += Section.Size)
                for (int x = 0; x < m.Size.x; x += Section.Size)
                {
                    var section = m.mapDrawer.SectionAt(new IntVec3(x, 0, z));
                    foreach (var t in FrameLayers) Count(section?.GetLayer(t));
                }
            foreach (var (_, layer) in EdgeLayers(m)) if (FrameLayers.Contains(layer.GetType())) Count(layer);
        }
        return (held, notDisabled);
    }

    private static readonly string[] FrameNames = { "SoftSurfFoam", "KelpSway" }; // not translated
    private static readonly Type[] FrameLayers = { typeof(SectionLayer_SurfFoam), typeof(SectionLayer_KelpBrown), typeof(SectionLayer_KelpOlive) };

    private IEnumerable<Wait> FramesFreedCase(BatchContext ctx, Map map)
    {
        const int Rebuilds = 3;
        for (int i = 0; i < Rebuilds; i++)
        {
            int shown = HorizonEdge.RingsShownForDeveloperTests;
            HorizonBridge.RequestRefreshForDeveloperTests(map);
            foreach (var w in Refreshed(map, shown)) yield return w;
        }
        yield return Wait.Frames(5);
        ctx.Setup($"Developer asked Endless Horizon to rebuild the edge {Rebuilds} times, waiting for each ring to show and settle");
        // Independent of the layers: every live Mesh the two kinds of layer ever make is named, so count them in the engine.
        int live = UnityEngine.Resources.FindObjectsOfTypeAll<UnityEngine.Mesh>().Count(m => m != null && FrameNames.Contains(m.name));
        var (held, notDisabled) = HeldFrameMeshes();
        ctx.Begin(FramesFreed)
            .Expect("heldBySubMeshes", "> 0").Expect("liveMeshes", "= heldBySubMeshes").Expect("heldNotDisabled", 0)
            .Observe("heldBySubMeshes", held).Observe("liveMeshes", live).Observe("heldNotDisabled", notDisabled)
            .Check(held > 0 && live == held && notDisabled == 0,
                "frame meshes of retired layers were left alive after Endless Horizon rebuilt the ring, or a frame sub-mesh is not disabled");
    }

    // ---- Soft surf beyond the edge (ticket 03) ----

    private static bool HasMesh(SectionLayer layer) => layer is SectionLayer_SurfFoam foam ? foam.HasMesh
        : layer != null && layer.subMeshes.Any(s => s.finalized && s.mesh != null && s.mesh.vertexCount > 0);

    private static bool IsOcean(TerrainDef t) => t == TerrainDefOf.WaterOceanDeep || t == TerrainDefOf.WaterOceanShallow;

    // Whether ocean lies within `margin` cells of the strip, one cell at a time from Endless Horizon's HorizonWorld.
    private static bool NearSea(Map map, CellRect rect, int margin = HorizonEdge.SeaMargin) =>
        rect.ExpandedBy(margin).Cells.Any(c => IsOcean(c.InBounds(map) ? map.terrainGrid.BaseTerrainAt(c) : TheirTerrain(map, c)));

    // Per soft surf layer type: how many edge strips have a mesh in it (visible or not).
    private static Dictionary<Type, int> EdgeBuilt(Map map)
    {
        var counts = SurfEdgeLayers.ToDictionary(t => t, _ => 0);
        foreach (var (_, layer) in EdgeLayers(map))
            if (counts.ContainsKey(layer.GetType()) && HasMesh(layer)) counts[layer.GetType()]++;
        return counts;
    }

    // The soft surf layers on the edge with a mesh, and how many of them report themselves visible.
    private static (int withMesh, int visible) EdgeSurfVisible(Map map)
    {
        var surf = EdgeLayers(map).Where(s => SurfEdgeLayers.Contains(s.layer.GetType()) && HasMesh(s.layer)).ToList();
        return (surf.Count, surf.Count(s => s.layer.Visible));
    }

    // Per soft surf layer type: how many map sections have a mesh in it.
    private static Dictionary<Type, int> MapBuilt(Map map)
    {
        var counts = SurfEdgeLayers.ToDictionary(t => t, _ => 0);
        for (int z = 0; z < map.Size.z; z += Section.Size)
            for (int x = 0; x < map.Size.x; x += Section.Size)
            {
                var section = map.mapDrawer.SectionAt(new IntVec3(x, 0, z));
                foreach (var type in SurfEdgeLayers)
                    if (HasMesh(section?.GetLayer(type))) counts[type]++;
            }
        return counts;
    }

    private static string Describe(Dictionary<Type, int> built) => string.Join(", ", built.Select(kv => kv.Key.Name.Replace("SectionLayer_", "") + " " + kv.Value)); // not translated

    private static IEnumerable<Wait> Shot(string name, List<string> into)
    {
        string path = System.IO.Path.Combine(MapScreenshot.RunDir(), name + ".png");
        UnityEngine.ScreenCapture.CaptureScreenshot(path);
        for (int i = 0; i < 300 && !(System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 0); i++) yield return Wait.Frames(1);
        into.Add(path);
    }

    private IEnumerable<Wait> SoftSurfCases(BatchContext ctx, Map map)
    {
        if (!Kit.Require(ctx, SurfOn, (SoftSurf.Available, "soft surf's Waves internals were found"), (HorizonBridge.EdgeActive(map), "the edge is active again")))
        {
            foreach (var id in new[] { SwellSeam, BorderJoin, SurfOff, SurfBack, SurfTrip, SurfEdgeError }) ctx.Begin(id).SetupFailed("soft surf or the edge is unavailable"); // not translated
            yield break;
        }

        // ---- On: veil, foam, rollers and swell on the strips near sea, none inland ----
        long errors = CaseErrors.Mark;
        int shownBefore = HorizonEdge.RingsShownForDeveloperTests;
        bool wasApplied = SoftSurf.Applied;
        SoftSurf.SetForSession(true);
        ctx.Setup("Developer turned soft surf on for the session (as the debug action does)");
        if (!wasApplied) foreach (var w in Refreshed(map, shownBefore)) yield return w;
        foreach (var w in Settled(map)) yield return w;
        var shown = EdgeLayers(map);
        var stripRects = shown.Select(s => s.rect).Distinct().ToList();
        var withSurf = stripRects.Where(r => shown.Any(s => s.rect == r && SurfEdgeLayers.Contains(s.layer.GetType()) && HasMesh(s.layer))).ToList();
        int nearSea = StripGrid(map).Count(r => NearSea(map, r));
        int inlandWithSurf = withSurf.Count(r => !NearSea(map, r));
        var onBuilt = EdgeBuilt(map);

        // The camera on the border cell nearest the strip with the most veil, so the map's soft surf and the edge's are both in view.
        var focusRect = shown.Where(s => s.layer is SectionLayer_SurfVeil).OrderByDescending(s => s.layer.subMeshes.Sum(m => m.mesh?.vertexCount ?? 0))
            .Select(s => (CellRect?)s.rect).FirstOrDefault();
        var shots = new List<string>();
        UnityEngine.Vector3 focus = default;
        if (focusRect is { } fr)
        {
            var c = fr.CenterCell;
            focus = new IntVec3(Math.Max(0, Math.Min(map.Size.x - 1, c.x)), 0, Math.Max(0, Math.Min(map.Size.z - 1, c.z))).ToVector3Shifted();
            Find.CameraDriver.SetRootPosAndSize(focus, ShotCameraSize);
            yield return Wait.Frames(30);
            foreach (var w in Shot("horizon-edge-soft-surf-on", shots)) yield return w;
        }
        var on = ctx.Begin(SurfOn)
            .Expect("applied", true).Expect("stripsWithSurf", "> 0").Expect("eachLayerOnSomeStrip", true).Expect("inlandStripsWithSurf", 0).Expect("errors", 0)
            .Observe("applied", SoftSurf.Applied).Observe("stripsWithLayers", stripRects.Count).Observe("stripsNearSea", nearSea)
            .Observe("stripsWithSurf", withSurf.Count).Observe("edgeLayerStrips", Describe(onBuilt)).Observe("eachLayerOnSomeStrip", onBuilt.Values.All(n => n > 0))
            .Observe("inlandStripsWithSurf", inlandWithSurf).Observe("errors", CaseErrors.Mark - errors).Observe("camera", focus.ToString());
        foreach (var s in shots) on.Evidence("screenshot " + s);
        on.Check(SoftSurf.Applied && withSurf.Count > 0 && onBuilt.Values.All(n => n > 0) && inlandWithSurf == 0 && CaseErrors.Mark == errors && shots.Count == 1,
            "with soft surf on the edge strips near sea have no veil, foam, roller or swell mesh, a strip inland has one, or an error was logged");

        // ---- The swell across the edge (ticket 04) ----
        var swellShots = new List<string>();
        var swellFocus = default(UnityEngine.Vector3);
        foreach (var w in SwellAcrossEdge(ctx, map, swellShots, f => swellFocus = f)) yield return w;

        // ---- The map's own surf joined to the edge ----
        foreach (var w in BorderJoinCase(ctx, map)) yield return w;

        // ---- Off: every edge soft surf layer hidden in the same frame, and gone once Endless Horizon has rebuilt ----
        errors = CaseErrors.Mark;
        var before = EdgeSurfVisible(map);
        shownBefore = HorizonEdge.RingsShownForDeveloperTests;
        SoftSurf.SetForSession(false);
        var atOnce = EdgeSurfVisible(map);
        ctx.Setup("Developer turned soft surf off for the session");
        foreach (var w in Refreshed(map, shownBefore)) yield return w;
        var offBuilt = EdgeBuilt(map);
        int floorKept = EdgeLayers(map).Count(s => FloorLayers.Values.Contains(s.layer.GetType()));
        if (swellShots.Count == 1)
        {
            Find.CameraDriver.SetRootPosAndSize(swellFocus, SwellShotCameraSize);
            yield return Wait.Frames(30);
            foreach (var w in Shot("horizon-edge-swell-off", swellShots)) yield return w;
        }
        if (focusRect != null)
        {
            Find.CameraDriver.SetRootPosAndSize(focus, ShotCameraSize);
            yield return Wait.Frames(30);
            foreach (var w in Shot("horizon-edge-soft-surf-off", shots)) yield return w;
        }
        var off = ctx.Begin(SurfOff)
            .Expect("applied", false).Expect("visibleBefore", "> 0").Expect("visibleInTheSameFrame", 0).Expect("edgeLayerStripsAfterRebuild", "all 0")
            .Expect("reefAndKelpKept", "> 0").Expect("errors", 0)
            .Observe("applied", SoftSurf.Applied).Observe("visibleBefore", $"{before.visible} of {before.withMesh}")
            .Observe("visibleInTheSameFrame", $"{atOnce.visible} of {atOnce.withMesh}").Observe("edgeLayerStripsAfterRebuild", Describe(offBuilt))
            .Observe("reefAndKelpKept", floorKept).Observe("errors", CaseErrors.Mark - errors);
        foreach (var s in shots.Skip(1).Concat(swellShots.Skip(1))) off.Evidence("screenshot " + s);
        off.Check(!SoftSurf.Applied && before.visible > 0 && atOnce.withMesh > 0 && atOnce.visible == 0 && offBuilt.Values.All(n => n == 0) && floorKept > 0 &&
                  CaseErrors.Mark == errors && shots.Count == 2,
            "with soft surf off an edge soft surf layer stayed visible that frame or kept a mesh after the rebuild, the reef went, or an error was logged");

        // ---- On again: they return once Endless Horizon has rebuilt ----
        errors = CaseErrors.Mark;
        shownBefore = HorizonEdge.RingsShownForDeveloperTests;
        SoftSurf.SetForSession(true);
        var onAtOnce = EdgeSurfVisible(map);
        ctx.Setup("Developer turned soft surf on again for the session");
        foreach (var w in Refreshed(map, shownBefore)) yield return w;
        var backBuilt = EdgeBuilt(map);
        var backVisible = EdgeSurfVisible(map);
        ctx.Begin(SurfBack)
            .Expect("applied", true).Expect("edgeSurfInTheSameFrame", 0).Expect("edgeLayerStripsAfterRebuild", "each > 0").Expect("allVisible", true).Expect("errors", 0)
            .Observe("applied", SoftSurf.Applied).Observe("edgeSurfInTheSameFrame", onAtOnce.withMesh).Observe("edgeLayerStripsAfterRebuild", Describe(backBuilt))
            .Observe("allVisible", $"{backVisible.visible} of {backVisible.withMesh}").Observe("errors", CaseErrors.Mark - errors)
            .Check(SoftSurf.Applied && onAtOnce.withMesh == 0 && backBuilt.Values.All(n => n > 0) && backVisible.withMesh > 0 && backVisible.visible == backVisible.withMesh &&
                   CaseErrors.Mark == errors,
                "turning soft surf on again did not bring its edge layers back after Endless Horizon's rebuild, or an error was logged");

        // ---- A soft surf trip empties the edge too, and leaves the horizon edge on ----
        var beforeTrip = EdgeBuilt(map);
        int horizonWarnings = EdgeWarnings();
        shownBefore = HorizonEdge.RingsShownForDeveloperTests;
        WavesBridge.TripSoftSurf("developer test trip"); // not translated
        var tripAtOnce = EdgeSurfVisible(map);
        ctx.Setup("Developer tripped soft surf's circuit breaker (WavesBridge.TripSoftSurf, as a soft surf error does)");
        foreach (var w in Refreshed(map, shownBefore)) yield return w;
        var afterTrip = EdgeBuilt(map);
        ctx.Begin(SurfTrip)
            .Expect("edgeLayerStripsBefore", "each > 0").Expect("applied", false).Expect("visibleInTheSameFrame", 0).Expect("edgeLayerStripsAfter", "all 0")
            .Expect("horizonTripped", false).Expect("horizonEdgeWarnings", 0)
            .Observe("edgeLayerStripsBefore", Describe(beforeTrip)).Observe("applied", SoftSurf.Applied)
            .Observe("visibleInTheSameFrame", $"{tripAtOnce.visible} of {tripAtOnce.withMesh}").Observe("edgeLayerStripsAfter", Describe(afterTrip))
            .Observe("horizonTripped", HorizonBridge.Tripped).Observe("horizonEdgeWarnings", EdgeWarnings() - horizonWarnings)
            .Check(beforeTrip.Values.All(n => n > 0) && !SoftSurf.Applied && tripAtOnce.visible == 0 && afterTrip.Values.All(n => n == 0) && !HorizonBridge.Tripped &&
                   EdgeWarnings() == horizonWarnings,
                "a soft surf trip left soft surf meshes on the edge strips or turned the horizon edge off");

        // ---- An error in an edge soft surf layer trips the horizon edge only: soft surf on the map stays applied ----
        WavesBridge.ClearSoftSurfTripForDeveloperTests();
        shownBefore = HorizonEdge.RingsShownForDeveloperTests;
        SoftSurf.SetForSession(true);
        foreach (var w in Refreshed(map, shownBefore)) yield return w;
        if (focusRect != null) Find.CameraDriver.SetRootPosAndSize(focus, ShotCameraSize);
        yield return Wait.Frames(5);
        errors = CaseErrors.Mark;
        horizonWarnings = EdgeWarnings();
        int surfWarnings = SoftSurfTripWarnings();
        SoftSurfStep.SimulateEdgeDrawErrorForDeveloperTests = true;
        ctx.Setup("Developer reset the soft surf breaker, turned soft surf on again with the camera on the edge, and set the edge soft surf one-shot error, so the next soft surf layer drawn beyond the edge throws");
        for (int i = 0; i < 60 && SoftSurfStep.SimulateEdgeDrawErrorForDeveloperTests; i++) yield return Wait.Frames(1);
        bool consumed = !SoftSurfStep.SimulateEdgeDrawErrorForDeveloperTests;
        var visibleAfterTrip = EdgeSurfVisible(map);
        foreach (var w in UntilEdge(map, empty: true)) yield return w;
        int edgeWarnings = EdgeWarnings() - horizonWarnings, surfTrips = SoftSurfTripWarnings() - surfWarnings;
        long errorsInWindow = CaseErrors.Mark - errors;
        bool tripped = HorizonBridge.Tripped, applied = SoftSurf.Applied, surfTripped = WavesBridge.SoftSurfTripped;
        int edgeLayers = EdgeLayers(map).Count;
        var mapBuilt = MapBuilt(map);
        string line = LastEdgeWarning();
        SoftSurfStep.SimulateEdgeDrawErrorForDeveloperTests = false;
        HorizonBridge.ClearTripForDeveloperTests();
        foreach (var w in UntilEdge(map, empty: false)) yield return w;
        var backAfterClearing = EdgeBuilt(map);
        var err = ctx.Begin(SurfEdgeError)
            .Expect("errorThrown", true).Expect("horizonTripped", true).Expect("horizonEdgeWarnings", 1).Expect("visibleAfterTrip", 0)
            .Expect("edgeLayersAfterRebuild", 0).Expect("softSurfApplied", true).Expect("softSurfTripped", false).Expect("softSurfTripWarnings", 0)
            .Expect("mapSoftSurfSections", "each > 0").Expect("errorsInWindow", 0).Expect("edgeSurfBackAfterClearing", "each > 0")
            .Observe("errorThrown", consumed).Observe("horizonTripped", tripped).Observe("horizonEdgeWarnings", edgeWarnings)
            .Observe("visibleAfterTrip", $"{visibleAfterTrip.visible} of {visibleAfterTrip.withMesh}").Observe("edgeLayersAfterRebuild", edgeLayers)
            .Observe("softSurfApplied", applied).Observe("softSurfTripped", surfTripped).Observe("softSurfTripWarnings", surfTrips)
            .Observe("mapSoftSurfSections", Describe(mapBuilt)).Observe("errorsInWindow", errorsInWindow).Observe("edgeSurfBackAfterClearing", Describe(backAfterClearing));
        if (line != null) err.Evidence(line.Split('\n')[0].Trim());
        err.Check(consumed && tripped && edgeWarnings == 1 && visibleAfterTrip.visible == 0 && edgeLayers == 0 && applied && !surfTripped && surfTrips == 0 &&
                  mapBuilt.Values.All(n => n > 0) && errorsInWindow == 0 && backAfterClearing.Values.All(n => n > 0),
            "an error in an edge soft surf layer did not trip the horizon edge alone (soft surf on the map tripped or went), logged an error, or the edge did not come back");
    }

    // A layer's mesh corners in a set of cells, per material: (x, z) to the UV and alpha there.
    private static void Corners(SectionLayer layer, Func<int, int, bool> keep, Dictionary<(UnityEngine.Material, int, int), (UnityEngine.Vector2 uv, byte alpha)> into)
    {
        if (layer == null) return;
        var uvs = new List<UnityEngine.Vector2>();
        foreach (var sub in layer.subMeshes)
        {
            if (!sub.finalized || sub.mesh == null || sub.mesh.vertexCount == 0) continue;
            var verts = sub.mesh.vertices;
            var colors = sub.mesh.colors32;
            sub.mesh.GetUVs(0, uvs);
            for (int k = 0; k < verts.Length; k++)
            {
                int x = UnityEngine.Mathf.RoundToInt(verts[k].x), z = UnityEngine.Mathf.RoundToInt(verts[k].z);
                if (keep(x, z)) into[(sub.material, x, z)] = (uvs[k], colors[k].a);
            }
        }
    }

    private static bool OnBorder(Map map, int x, int z) =>
        ((x == 0 || x == map.Size.x) && z >= 0 && z <= map.Size.z) || ((z == 0 || z == map.Size.z) && x >= 0 && x <= map.Size.x);

    // The differences between two sets of corners shared by both: count, largest UV and alpha difference.
    private static (int shared, float maxUv, int maxAlpha) Compare(Dictionary<(UnityEngine.Material, int, int), (UnityEngine.Vector2 uv, byte alpha)> a,
        Dictionary<(UnityEngine.Material, int, int), (UnityEngine.Vector2 uv, byte alpha)> b)
    {
        int shared = 0, maxAlpha = 0;
        float maxUv = 0f;
        foreach (var kv in a)
        {
            if (!b.TryGetValue(kv.Key, out var other)) continue;
            shared++;
            maxUv = Math.Max(maxUv, Math.Max(Math.Abs(kv.Value.uv.x - other.uv.x), Math.Abs(kv.Value.uv.y - other.uv.y)));
            maxAlpha = Math.Max(maxAlpha, Math.Abs(kv.Value.alpha - other.alpha));
        }
        return (shared, maxUv, maxAlpha);
    }

    // Ticket 04: with soft surf on, the swell is built on open-sea strips beyond the edge from the same swell field as the map,
    // which covers Endless Horizon's ring. The independent check is the meshes themselves: every swell mesh corner on the map
    // border, built once by the map's section and once by the strip beyond it, must have the same UV (the swell's phase and
    // direction) and alpha on both sides. The field's phase must also step on across the border as it does either side.
    private IEnumerable<Wait> SwellAcrossEdge(BatchContext ctx, Map map, List<string> shots, Action<UnityEngine.Vector3> focusAt)
    {
        long errors = CaseErrors.Mark;
        var swellStrips = EdgeLayers(map).Where(s => s.layer is SectionLayer_Swell && HasMesh(s.layer)).ToList();
        int inlandWithSwell = swellStrips.Count(s => !NearSea(map, s.rect));

        var edgeCorners = new Dictionary<(UnityEngine.Material, int, int), (UnityEngine.Vector2 uv, byte alpha)>();
        foreach (var s in swellStrips) Corners(s.layer, (x, z) => OnBorder(map, x, z), edgeCorners);
        var mapCorners = new Dictionary<(UnityEngine.Material, int, int), (UnityEngine.Vector2 uv, byte alpha)>();
        for (int z = 0; z < map.Size.z; z += Section.Size)
            for (int x = 0; x < map.Size.x; x += Section.Size)
                Corners(map.mapDrawer.SectionAt(new IntVec3(x, 0, z))?.GetLayer(typeof(SectionLayer_Swell)), (cx, cz) => OnBorder(map, cx, cz), mapCorners);
        var (shared, maxUv, maxAlpha) = Compare(edgeCorners, mapCorners);
        float maxPhaseJump = 0f;
        var cornersChecked = new HashSet<(int, int)>();
        foreach (var key in edgeCorners.Keys.Where(mapCorners.ContainsKey))
        {
            var (_, x, z) = key;
            if (!cornersChecked.Add((x, z))) continue;
            // The field's phase step out across the border against the step in to it.
            int nx = x == 0 ? -1 : x == map.Size.x ? 1 : 0, nz = nx != 0 ? 0 : z == 0 ? -1 : 1;
            if (SwellField.CornerForDeveloperTests(map, x - nx, z - nz) is { } inner && SwellField.CornerForDeveloperTests(map, x, z) is { } at &&
                SwellField.CornerForDeveloperTests(map, x + nx, z + nz) is { } outer)
                maxPhaseJump = Math.Max(maxPhaseJump, Math.Abs((outer.phase - at.phase) - (at.phase - inner.phase)));
        }
        int ring = HorizonBridge.RingWidth(map), fieldRing = SwellField.RingForDeveloperTests(map);
        bool current = SwellField.CurrentForDeveloperTests(map);

        // The camera on the border cell nearest the strip with the most swell, wide enough to show the swell's bands crossing.
        var focusStrip = swellStrips.OrderByDescending(s => s.layer.subMeshes.Sum(m => m.mesh?.vertexCount ?? 0)).Select(s => (CellRect?)s.rect).FirstOrDefault();
        UnityEngine.Vector3 focus = default;
        if (focusStrip is { } fs)
        {
            var c = fs.CenterCell;
            focus = new IntVec3(Math.Max(0, Math.Min(map.Size.x - 1, c.x)), 0, Math.Max(0, Math.Min(map.Size.z - 1, c.z))).ToVector3Shifted();
            focusAt(focus);
            Find.CameraDriver.SetRootPosAndSize(focus, SwellShotCameraSize);
            yield return Wait.Frames(30);
            foreach (var w in Shot("horizon-edge-swell-on", shots)) yield return w;
        }
        var swell = ctx.Begin(SwellSeam)
            .Expect("swellStrips", "> 0").Expect("inlandStripsWithSwell", 0).Expect("fieldRing", ring).Expect("fieldForCurrentEdge", true)
            .Expect("sharedBorderCorners", "> 0").Expect("maxUvDifference", "< 0.01").Expect("maxAlphaDifference", "<= 2")
            .Expect("maxPhaseStepChangeAcrossBorder", "< 0.5").Expect("errors", 0)
            .Observe("swellStrips", swellStrips.Count).Observe("inlandStripsWithSwell", inlandWithSwell).Observe("fieldRing", fieldRing)
            .Observe("fieldForCurrentEdge", current).Observe("sharedBorderCorners", shared).Observe("edgeBorderCorners", edgeCorners.Count)
            .Observe("maxUvDifference", maxUv).Observe("maxAlphaDifference", maxAlpha).Observe("maxPhaseStepChangeAcrossBorder", maxPhaseJump)
            .Observe("errors", CaseErrors.Mark - errors).Observe("camera", focus.ToString());
        foreach (var s in shots) swell.Evidence("screenshot " + s);
        swell.Check(swellStrips.Count > 0 && inlandWithSwell == 0 && fieldRing == ring && current && shared > 0 && maxUv < 0.01f && maxAlpha <= 2 &&
                    maxPhaseJump < 0.5f && CaseErrors.Mark == errors && shots.Count == 1,
            "the swell beyond the edge is missing, lies inland, reads a field without the ring, or differs from the map's swell on the border");
    }

    // The spec's joinMapEdge check: soft surf's layers register joined to the map edge, so Endless Horizon rebuilds the map's own
    // border sections inside Waves' shore scope, where Waves blends its shore field into the outside's over its band along the
    // edge. The veil and rollers of each map border section near sea are rebuilt once with the scope (as Endless Horizon does)
    // and once without it (Endless Horizon's join switched off for the call), and compared: they may differ only inside the
    // blend band, never deeper into the map; and with the scope, their corners on the border must meet the strips' beyond it.
    private IEnumerable<Wait> BorderJoinCase(BatchContext ctx, Map map)
    {
        long errors = CaseErrors.Mark;
        var regenerating = AccessTools.Field("EndlessHorizon.EdgeJoin:Regenerating"); // not translated
        var types = new[] { typeof(SectionLayer_SurfVeil), typeof(SectionLayer_SurfRoller) };
        var joined = new Dictionary<(UnityEngine.Material, int, int), (UnityEngine.Vector2 uv, byte alpha)>();
        var alone = new Dictionary<(UnityEngine.Material, int, int), (UnityEngine.Vector2 uv, byte alpha)>();
        var joinedBorder = new Dictionary<(UnityEngine.Material, int, int), (UnityEngine.Vector2 uv, byte alpha)>();
        int sections = 0;
        var done = new HashSet<Section>();
        foreach (var (cell, _) in BorderCells(map))
        {
            var section = map.mapDrawer.SectionAt(cell);
            if (section == null || !done.Add(section)) continue;
            foreach (var type in types)
            {
                var layer = section.GetLayer(type);
                if (!HasMesh(layer)) continue;
                sections++;
                layer.Regenerate();
                Corners(layer, (_, _) => true, joined);
                Corners(layer, (x, z) => OnBorder(map, x, z), joinedBorder);
                regenerating?.SetValue(null, true);
                try
                {
                    layer.Regenerate();
                }
                finally
                {
                    regenerating?.SetValue(null, false);
                }
                Corners(layer, (_, _) => true, alone);
                layer.Regenerate();
            }
        }
        // How far into the map each differing corner lies.
        int differing = 0, deepest = -1;
        foreach (var kv in joined)
        {
            if (!alone.TryGetValue(kv.Key, out var other)) continue;
            bool differs = Math.Max(Math.Abs(kv.Value.uv.x - other.uv.x), Math.Abs(kv.Value.uv.y - other.uv.y)) >= 0.01f || Math.Abs(kv.Value.alpha - other.alpha) > 2;
            if (!differs) continue;
            differing++;
            var (_, x, z) = kv.Key;
            deepest = Math.Max(deepest, Math.Min(Math.Min(x, map.Size.x - x), Math.Min(z, map.Size.z - z)));
        }
        var edgeBorder = new Dictionary<(UnityEngine.Material, int, int), (UnityEngine.Vector2 uv, byte alpha)>();
        foreach (var (_, layer) in EdgeLayers(map).Where(s => types.Contains(s.layer.GetType())))
            Corners(layer, (x, z) => OnBorder(map, x, z), edgeBorder);
        var seam = Compare(edgeBorder, joinedBorder);
        var aloneBorder = alone.Where(kv => OnBorder(map, kv.Key.Item2, kv.Key.Item3)).ToDictionary(kv => kv.Key, kv => kv.Value);
        var seamAlone = Compare(edgeBorder, aloneBorder);
        ctx.Begin(BorderJoin)
            .Expect("borderLayersCompared", "> 0").Expect("deepestDifferenceCells", $"< {BlendBand} (Endless Horizon's blend band)")
            .Expect("sharedBorderCornersWithStrips", "> 0").Expect("maxUvDifferenceOnBorder", "< 0.01").Expect("maxAlphaDifferenceOnBorder", "<= 2").Expect("errors", 0)
            .Observe("borderLayersCompared", sections).Observe("cornersCompared", joined.Count).Observe("cornersDiffering", differing)
            .Observe("deepestDifferenceCells", deepest).Observe("sharedBorderCornersWithStrips", seam.shared)
            .Observe("maxUvDifferenceOnBorder", seam.maxUv).Observe("maxAlphaDifferenceOnBorder", seam.maxAlpha)
            .Observe("withoutJoinMaxUvDifferenceOnBorder", seamAlone.maxUv).Observe("withoutJoinMaxAlphaDifferenceOnBorder", seamAlone.maxAlpha)
            .Observe("errors", CaseErrors.Mark - errors)
            .Check(sections > 0 && deepest < BlendBand && seam.shared > 0 && seam.maxUv < 0.01f && seam.maxAlpha <= 2 && CaseErrors.Mark == errors,
                "joining soft surf to the map edge changed the map's own surf deeper than Endless Horizon's blend band, or the map's surf does not meet the strips' on the border");
        yield return Wait.Frames(1);
    }

    // One simulated failure, run with soft surf applied: after `fail`, the edge must be empty once Endless Horizon has rebuilt,
    // with one horizon edge warning and no errors (Endless Horizon logs none for Spearfishing), and soft surf on the map still
    // applied with no trip. Then `undo`, and the edge must come back. `extra` adds one observation read before the undo.
    private static IEnumerable<Wait> Failure(BatchContext ctx, Map map, string id, string setup, Action fail, Action undo,
        Func<(string name, string expected, string observed, bool ok)> extra = null)
    {
        long errors = CaseErrors.Mark;
        int warnings = EdgeWarnings(), surfWarnings = SoftSurfTripWarnings();
        bool appliedBefore = SoftSurf.Applied;
        int before = EdgeLayers(map).Count;
        fail();
        ctx.Setup(setup);
        foreach (var w in UntilEdge(map, empty: true)) yield return w;
        long errorsInWindow = CaseErrors.Mark - errors;
        int edgeWarnings = EdgeWarnings() - warnings, surfTrips = SoftSurfTripWarnings() - surfWarnings;
        bool on = HorizonBridge.On, applied = SoftSurf.Applied;
        int edgeLayers = EdgeLayers(map).Count;
        string line = LastEdgeWarning();
        var more = extra?.Invoke();
        undo();
        foreach (var w in UntilEdge(map, empty: false)) yield return w;
        int back = EdgeLayers(map).Count;
        var c = ctx.Begin(id)
            .Expect("softSurfAppliedBefore", true).Expect("edgeLayersBefore", "> 0").Expect("extensionOn", false).Expect("edgeLayersAfterRebuild", 0)
            .Expect("horizonEdgeWarnings", 1).Expect("errorsInWindow", 0).Expect("softSurfApplied", true).Expect("softSurfTripWarnings", 0)
            .Expect("edgeBackAfterClearing", "> 0")
            .Observe("softSurfAppliedBefore", appliedBefore).Observe("edgeLayersBefore", before).Observe("extensionOn", on)
            .Observe("edgeLayersAfterRebuild", edgeLayers).Observe("horizonEdgeWarnings", edgeWarnings).Observe("errorsInWindow", errorsInWindow)
            .Observe("softSurfApplied", applied).Observe("softSurfTripWarnings", surfTrips).Observe("edgeBackAfterClearing", back);
        if (more is { } m) c.Expect(m.name, m.expected).Observe(m.name, m.observed);
        if (line != null && edgeWarnings > 0) c.Evidence(line.Split('\n')[0].Trim());
        c.Check(appliedBefore && before > 0 && !on && edgeLayers == 0 && edgeWarnings == 1 && errorsInWindow == 0 && applied && surfTrips == 0 && back > 0 &&
                (more?.ok ?? true),
            "the simulated failure left the edge on or its layers built, logged other than one warning, logged an error, turned soft surf off, or the edge did not come back");
    }

    // A temperate coastal tile, as SurfBatch picks one, seeded by the world.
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
}
