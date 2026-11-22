using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: horizon-edge ticket 01, spec .scratch/horizon-edge stories 7 and 9 to 15. With Endless Horizon active on
// a coastal map, once Endless Horizon has drawn and built its edge, the horizon edge holds stand-in strips over exactly Endless
// Horizon's own strip grid out to its ring width, answers terrain beyond the edge from Endless Horizon's field, and holds the sea shore layout beyond the edge that Endless Horizon learned.
// Endless Horizon's Building is set only while a step runs inside HorizonBridge.WithShore, and null after it, even when the
// step throws, and after Endless Horizon rebuilds the strips follow its new layout. With soft surf applied, a simulated
// untested version (which patches nothing), a simulated missing member and a forced draw error each give one horizon edge
// warning, no errors over the next frames, no strips, and soft surf still applied; clearing each brings the strips back. An
// Endless Horizon error in a map layer's question trips only the horizon edge: in the swell build soft surf stays applied and
// the swell falls back to the map, and in a border section's reef build that layer is not rebuilt while it is still building. Without Endless Horizon (the default set) no map holds strips and the horizon edge
// logs nothing. With soft surf on (tickets 03 and 04), soft surf's veil, foam, rollers and swell have meshes on strips near
// sea and none inland, and the swell's mesh corners on the map border match the map's own swell there; off, they are empty.
//
// Run on both sets: `run spearfishing-horizon --mods endless-horizon` for the Endless Horizon cases and the default set (in
// run-all and run fast) for the case without it; each run marks the others not applicable. Setup with Endless Horizon: a
// second player home on a coastal tile with a 150x150 map from the game's own generator (as SurfBatch), made current and shown,
// removed at the end. Endless Horizon's own strip grid (CompatSections.OutsideStrips), ring width setting and Building field
// are read by reflection as the independent source.
public class HorizonBatch : Batch
{
    private const int GeneratedSize = 150, WindowFrames = 60, StateFrames = 600;
    private const string WarningPrefix = "[Spearfishing] Horizon edge"; // not translated

    private const string Without = "spearfishing.horizon-off-without-endless-horizon";
    private const string Strips = "spearfishing.horizon-strips-built";
    private const string Terrain = "spearfishing.horizon-terrain-beyond-edge";
    private const string Shore = "spearfishing.horizon-shore-captured";
    private const string Building = "spearfishing.horizon-building-scoped";
    private const string Relearn = "spearfishing.horizon-rebuilds-after-relearn";
    private const string Untested = "spearfishing.horizon-untested-version";
    private const string Missing = "spearfishing.horizon-missing-member";
    private const string DrawError = "spearfishing.horizon-draw-error";
    private const string OwnBreaker = "spearfishing.horizon-own-draw-breaker";
    // Ticket 02: reef and kelp beyond the edge.
    private const string ReefStrips = "spearfishing.horizon-reef-strips-near-sea";
    private const string ReefCarry = "spearfishing.horizon-reef-carries-over";
    private const string ReefSame = "spearfishing.horizon-reef-same-every-load";
    private const string ReefShot = "spearfishing.horizon-reef-edge-screenshot";
    private const string ReefEmpty = "spearfishing.horizon-reef-empty-grid";
    private const string ReefHot = "spearfishing.horizon-reef-hot-map-no-kelp";
    private const string ReefCold = "spearfishing.horizon-reef-cold-map-kelp";
    private const string SurfOn = "spearfishing.horizon-soft-surf-edge-on";
    private const string SurfOff = "spearfishing.horizon-soft-surf-edge-off";
    private const string SurfTrip = "spearfishing.horizon-soft-surf-trip-empties-edge";
    private const string SurfEdgeError = "spearfishing.horizon-soft-surf-edge-error";
    private const string SwellSeam = "spearfishing.horizon-swell-across-edge";
    // Code review fixes: an Endless Horizon error asked from a map layer trips the horizon edge only.
    private const string SwellError = "spearfishing.horizon-swell-error-keeps-soft-surf";
    private const string ReefReentry = "spearfishing.horizon-reef-error-defers-border";
    private static readonly string[] WithCases =
    {
        Strips, Terrain, Shore, Building, ReefStrips, ReefCarry, ReefSame, ReefShot, ReefEmpty, Relearn, Untested, Missing, DrawError, OwnBreaker,
        SwellError, ReefReentry, SurfOn, SwellSeam, SurfOff, SurfTrip, SurfEdgeError, ReefHot, ReefCold,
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

    public override string Id => "spearfishing-horizon";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase(Without, Levels.Mechanical),
        new PlannedCase(Strips, Levels.Mechanical),
        new PlannedCase(Terrain, Levels.Mechanical),
        new PlannedCase(Shore, Levels.Mechanical),
        new PlannedCase(Building, Levels.Mechanical),
        new PlannedCase(ReefStrips, Levels.Mechanical),
        new PlannedCase(ReefCarry, Levels.PlayerWorkflow),
        new PlannedCase(ReefSame, Levels.Mechanical),
        new PlannedCase(ReefShot, Levels.Diagnostic),
        new PlannedCase(ReefEmpty, Levels.Mechanical),
        new PlannedCase(Relearn, Levels.Mechanical),
        new PlannedCase(Untested, Levels.PlayerWorkflow),
        new PlannedCase(Missing, Levels.Mechanical),
        new PlannedCase(DrawError, Levels.PlayerWorkflow),
        new PlannedCase(OwnBreaker, Levels.Mechanical),
        new PlannedCase(SwellError, Levels.PlayerWorkflow),
        new PlannedCase(ReefReentry, Levels.Mechanical),
        new PlannedCase(SurfOn, Levels.PlayerWorkflow),
        new PlannedCase(SwellSeam, Levels.PlayerWorkflow),
        new PlannedCase(SurfOff, Levels.PlayerWorkflow),
        new PlannedCase(SurfTrip, Levels.Mechanical),
        new PlannedCase(SurfEdgeError, Levels.PlayerWorkflow),
        new PlannedCase(ReefHot, Levels.PlayerWorkflow),
        new PlannedCase(ReefCold, Levels.PlayerWorkflow),
    };

    private static bool HorizonLoaded => ModsConfig.IsActive(HorizonBridge.PackageId);

    private static System.Reflection.FieldInfo BuildingField => AccessTools.Field("EndlessHorizon.Compat_Waves:Building"); // not translated

    // The horizon edge's warnings in the game's log, repeats included.
    private static int EdgeWarnings() => Log.Messages
        .Where(m => m.type == LogMessageType.Warning && m.text != null && m.text.StartsWith(WarningPrefix)).Sum(m => m.repeats);

    private static int EdgeLines() => Log.Messages.Count(m => m.text != null && m.text.Contains(WarningPrefix));

    private static string LastEdgeWarning() =>
        Log.Messages.LastOrDefault(m => m.type == LogMessageType.Warning && m.text != null && m.text.StartsWith(WarningPrefix))?.text;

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
        try
        {
            // Endless Horizon builds its state on the map's first draw; its coast search can swap in a new one seconds later.
            for (int i = 0; i < StateFrames && !(HorizonBridge.EdgeActive(map) && HorizonEdge.StripsForDeveloperTests(map) != null); i++) yield return Wait.Frames(1);
            yield return Wait.Seconds(3);
            foreach (var w in Drained(map)) yield return w;
            foreach (var w in Cases(ctx, map)) yield return w;
            foreach (var w in ClimateMap(ctx, map, hot: true)) yield return w;
            foreach (var w in ClimateMap(ctx, map, hot: false)) yield return w;
        }
        finally
        {
            settings.simulateHorizonVersion = "";
            settings.simulateHorizonDrawError = false;
            AccessTools.Field("EndlessHorizon.Patch_DrawClippers:failed")?.SetValue(null, false); // not translated
            SoftSurfStep.SimulateEdgeDrawErrorForDeveloperTests = false;
            HorizonBridge.SimulateMapLookupErrorForDeveloperTests = null;
            WavesBridge.ClearSoftSurfTripForDeveloperTests();
            SoftSurf.SetForSession(null);
            // Always looked up again, so a case stopped part way never leaves the session unpatched or a member missing.
            settings.simulateMissingHorizonMember = "";
            HorizonBridge.ResolveAgainForDeveloperTests();
            HorizonBridge.ClearTripForDeveloperTests();
            if (home is { Disposed: false }) Current.Game.CurrentMap = home;
            Current.Game.DeinitAndRemoveMap(map, false);
            settlement.Destroy();
            CameraJumper.TryHideWorld();
            ctx.Setup("Developer cleared the simulated Endless Horizon version, member and draw errors, reset the horizon and soft surf breakers, handed soft surf back to its setting and removed the coastal map"); // not translated
        }
    }

    private static IEnumerable<Wait> WithoutHorizon(BatchContext ctx)
    {
        var map = ctx.Map;
        int linesBefore = EdgeLines();
        yield return Wait.Frames(WindowFrames);
        int lines = EdgeLines();
        ctx.Begin(Without)
            .Expect("available", false).Expect("edgeActive", false).Expect("mapsWithStrips", 0).Expect("horizonEdgeLogLines", 0)
            .Observe("available", HorizonBridge.Available).Observe("edgeActive", HorizonBridge.EdgeActive(map))
            .Observe("mapsWithStrips", HorizonEdge.MapsWithStripsForDeveloperTests).Observe("horizonEdgeLogLines", lines)
            .Observe("horizonEdgeLogLinesBeforeWindow", linesBefore)
            .Check(!HorizonBridge.Available && !HorizonBridge.EdgeActive(map) && HorizonEdge.MapsWithStripsForDeveloperTests == 0 && lines == 0,
                "without Endless Horizon the horizon edge turned on, built strips or logged");
    }

    private static string Key(CellRect r) => $"{r.minX},{r.minZ},{r.maxX},{r.maxZ}";

    private IEnumerable<Wait> Cases(BatchContext ctx, Map map)
    {
        // ---- Strips ----
        var strips = HorizonEdge.StripsForDeveloperTests(map);
        int settingRing = Traverse.CreateWithType("EndlessHorizon.EndlessHorizonMod").Field("Settings").Field("ringWidth").GetValue<int>(); // not translated
        int ring = HorizonBridge.RingWidth(map);
        var theirs = (AccessTools.Method("EndlessHorizon.CompatSections:OutsideStrips")?.Invoke(null, new object[] { map, ring }) as List<CellRect>) ?? new List<CellRect>(); // not translated
        var ours = strips?.Select(s => s.Rect).ToList() ?? new List<CellRect>();
        var oursKeys = new HashSet<string>(ours.Select(Key));
        var theirKeys = new HashSet<string>(theirs.Select(Key));
        int standInsKept = strips?.Count(s => s.Section != null && s.Section.CellRect == s.Rect && s.Section.map == map) ?? 0;
        ctx.Begin(Strips)
            .Expect("edgeActive", true).Expect("ringWidth", settingRing).Expect("strips", $"{theirs.Count} (Endless Horizon's grid)")
            .Expect("sameRects", true).Expect("standInsWithStripRect", ours.Count).Expect("softSurfLayersRegistered", true)
            .Expect("floorLayersRegistered", true)
            .Observe("edgeActive", HorizonBridge.EdgeActive(map)).Observe("ringWidth", ring).Observe("strips", ours.Count)
            .Observe("sameRects", oursKeys.SetEquals(theirKeys)).Observe("standInsWithStripRect", standInsKept)
            .Observe("softSurfLayersRegistered", SurfEdgeLayers.All(HorizonEdge.LayerTypesForDeveloperTests.Contains))
            .Observe("floorLayersRegistered", FloorLayers.Values.All(HorizonEdge.LayerTypesForDeveloperTests.Contains))
            .Observe("layerTypes", string.Join(", ", HorizonEdge.LayerTypesForDeveloperTests.Select(t => t.Name)))
            .Observe("firstStrips", string.Join(" ", ours.Take(4).Select(Key)))
            .Check(HorizonBridge.EdgeActive(map) && ring == settingRing && ours.Count > 0 && ours.Count == theirs.Count && oursKeys.SetEquals(theirKeys) &&
                   standInsKept == ours.Count && SurfEdgeLayers.All(HorizonEdge.LayerTypesForDeveloperTests.Contains) && FloorLayers.Values.All(HorizonEdge.LayerTypesForDeveloperTests.Contains),
                "the edge strips are missing, differ from Endless Horizon's own grid, or a stand-in section lost its rect");

        // ---- Terrain: the map's own inside it, Endless Horizon's field beyond (read here by our own reflection), none past R ----
        var state = AccessTools.Method("EndlessHorizon.HorizonRegistry:Peek")?.Invoke(null, new object[] { map }); // not translated
        var horizonField = state == null ? null : Traverse.Create(state).Field("Field").GetValue(); // not translated
        var at = horizonField == null ? null : AccessTools.Method(horizonField.GetType(), "At", new[] { typeof(IntVec3) }); // not translated
        TerrainDef Theirs(IntVec3 c) => at?.Invoke(horizonField, new object[] { c }) as TerrainDef;
        var mapCell = new IntVec3(map.Size.x / 2, 0, map.Size.z / 2);
        var beyond = new[] { new IntVec3(-1, 0, 5), new IntVec3(map.Size.x + 3, 0, map.Size.z / 2), new IntVec3(20, 0, -ring + 1),
            new IntVec3(map.Size.x / 2, 0, map.Size.z + ring - 1), new IntVec3(-ring, 0, -ring) };
        var past = new IntVec3(map.Size.x + ring + 2, 0, 0);
        bool insideMatches = HorizonBridge.TerrainAt(map, mapCell) == map.terrainGrid.BaseTerrainAt(mapCell);
        int beyondMatching = beyond.Count(c => HorizonBridge.TerrainAt(map, c) is { } t && t == Theirs(c));
        bool anySea = beyond.Any(c => HorizonBridge.TerrainAt(map, c)?.IsWater == true);
        ctx.Begin(Terrain)
            .Expect("insideIsMapBaseTerrain", true).Expect("beyondMatchingHorizonField", $"{beyond.Length} of {beyond.Length} (non-null)")
            .Expect("pastRingWidth", "null")
            .Observe("insideIsMapBaseTerrain", insideMatches).Observe("beyondMatchingHorizonField", $"{beyondMatching} of {beyond.Length} (non-null)")
            .Observe("beyondTerrain", string.Join(", ", beyond.Select(c => $"{c.x},{c.z} {HorizonBridge.TerrainAt(map, c)?.defName ?? "null"}")))
            .Observe("anyWaterBeyond", anySea).Observe("pastRingWidth", HorizonBridge.TerrainAt(map, past)?.defName ?? "null")
            .Check(insideMatches && beyondMatching == beyond.Length && HorizonBridge.TerrainAt(map, past) == null,
                "TerrainAt did not give the map's own terrain inside it, Endless Horizon's beyond the edge, or null past the ring");

        // ---- Shore ----
        var shore = HorizonBridge.HeldShoreForDeveloperTests(map);
        var shoreMap = shore == null ? null : Traverse.Create(shore).Field("Map").GetValue<Map>(); // not translated
        ctx.Begin(Shore)
            .Expect("hasShore", true).Expect("layoutType", "EndlessHorizon.Compat_Waves+OutsideShore").Expect("layoutMapIsThisMap", true)
            .Observe("hasShore", HorizonBridge.HasShoreForDeveloperTests(map)).Observe("layoutType", shore?.GetType().FullName ?? "none")
            .Observe("layoutMapIsThisMap", shoreMap == map)
            .Check(HorizonBridge.HasShoreForDeveloperTests(map) && shore?.GetType().FullName == "EndlessHorizon.Compat_Waves+OutsideShore" && shoreMap == map,
                "no shore layout beyond the edge was captured for the coastal map");

        // ---- Building ----
        var field = BuildingField;
        object afterBuilds = field?.GetValue(null), inside = null, insideThrowing = null;
        bool ran = HorizonBridge.WithShore(map, () => inside = field.GetValue(null));
        bool threw = false;
        try
        {
            HorizonBridge.WithShore(map, () =>
            {
                insideThrowing = field.GetValue(null);
                throw new InvalidOperationException("developer test step"); // not translated
            });
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }
        object afterThrow = field?.GetValue(null);
        ctx.Begin(Building)
            .Expect("buildingAfterEdgeBuilds", "null").Expect("stepRan", true).Expect("buildingInStep", "the held layout")
            .Expect("buildingAfterStep", "null").Expect("buildingInThrowingStep", "the held layout").Expect("buildingAfterThrow", "null")
            .Observe("buildingAfterEdgeBuilds", afterBuilds == null ? "null" : "set").Observe("stepRan", ran)
            .Observe("buildingInStep", inside == null ? "null" : ReferenceEquals(inside, shore) ? "the held layout" : "another")
            .Observe("buildingAfterStep", field?.GetValue(null) == null ? "null" : "set")
            .Observe("buildingInThrowingStep", insideThrowing == null ? "null" : ReferenceEquals(insideThrowing, shore) ? "the held layout" : "another")
            .Observe("buildingAfterThrow", afterThrow == null ? "null" : "set").Observe("stepExceptionReachedCaller", threw)
            .Check(field != null && afterBuilds == null && ran && ReferenceEquals(inside, shore) && field.GetValue(null) == null &&
                   ReferenceEquals(insideThrowing, shore) && afterThrow == null && threw,
                "Building was left set after a build, or WithShore did not set the held layout for its step only");

        foreach (var w in ReefCases(ctx, map)) yield return w;

        // ---- Relearn: Endless Horizon rebuilds its Waves strips after RegenerateEverythingNow, 0.5 to 2.5 s later. Ours are
        // rebuilt in place: the soft surf layers that follow the shore layout, not the reef (only a new state changes it) ----
        var firstStrip = HorizonEdge.StripsForDeveloperTests(map)?.FirstOrDefault();
        var stateBefore = HorizonStateOf(map);
        int surfBuilds = HorizonEdge.BuildsForDeveloperTests(typeof(SectionLayer_SurfVeil));
        int reefBuilds = FloorLayers.Values.Sum(HorizonEdge.BuildsForDeveloperTests);
        map.mapDrawer.RegenerateEverythingNow();
        ctx.Setup("Developer regenerated the map's drawing (MapDrawer.RegenerateEverythingNow), which makes Endless Horizon rebuild its edge layers and learn a fresh shore layout");
        for (int i = 0; i < 600 && ReferenceEquals(HorizonBridge.HeldShoreForDeveloperTests(map), shore); i++) yield return Wait.Frames(1);
        yield return Wait.Frames(3);
        foreach (var w in Drained(map)) yield return w;
        var newShore = HorizonBridge.HeldShoreForDeveloperTests(map);
        var keptFirst = HorizonEdge.StripsForDeveloperTests(map)?.FirstOrDefault();
        bool stateChanged = !ReferenceEquals(stateBefore, HorizonStateOf(map));
        int surfRebuilt = HorizonEdge.BuildsForDeveloperTests(typeof(SectionLayer_SurfVeil)) - surfBuilds;
        int reefRebuilt = FloorLayers.Values.Sum(HorizonEdge.BuildsForDeveloperTests) - reefBuilds;
        ctx.Begin(Relearn)
            .Expect("newLayoutHeld", true).Expect("stripsKept", true).Expect("veilLayersRebuilt", "> 0")
            .Expect("reefLayersRebuilt", "0 (unless Endless Horizon swapped in a new state)").Expect("buildingAfter", "null")
            .Observe("newLayoutHeld", newShore != null && !ReferenceEquals(newShore, shore))
            .Observe("stripsKept", keptFirst != null && ReferenceEquals(keptFirst, firstStrip))
            .Observe("veilLayersRebuilt", surfRebuilt).Observe("reefLayersRebuilt", reefRebuilt).Observe("stateChanged", stateChanged)
            .Observe("buildingAfter", field?.GetValue(null) == null ? "null" : "set")
            .Check(newShore != null && !ReferenceEquals(newShore, shore) && keptFirst != null && (stateChanged || ReferenceEquals(keptFirst, firstStrip)) &&
                   surfRebuilt > 0 && (stateChanged || reefRebuilt == 0) && field?.GetValue(null) == null,
                "after Endless Horizon learned a new shore layout the edge's shore layers were not rebuilt, the reef was, or the strips were remade");

        // ---- Protections, each with soft surf applied, which must stay applied (spec story 11) ----
        var settings = SpearfishingMod.Settings;
        SoftSurf.SetForSession(true);
        ctx.Setup("Developer turned soft surf on for the session, so each failure below also checks soft surf on the map stays applied");
        foreach (var w in AfterEdgeRebuild(map)) yield return w;
        // An untested version patches nothing: the patches are taken off and the members looked up again, as a load on that
        // version would, then looked up again on the tested version, which patches once more.
        foreach (var w in Failure(ctx, map, Untested, "Developer simulated Endless Horizon 1.0.0.4 (untested), took Spearfishing's horizon edge patches off and looked Endless Horizon's members up again, as a load on that version would",
                     () =>
                     {
                         settings.simulateHorizonVersion = "1.0.0.4"; // not translated
                         HorizonBridge.UnpatchForDeveloperTests();
                         HorizonBridge.ResolveAgainForDeveloperTests();
                     },
                     () =>
                     {
                         settings.simulateHorizonVersion = "";
                         HorizonBridge.ResolveAgainForDeveloperTests();
                     },
                     extra: () => ("spearfishingPatches", "none", OurPatches(), OurPatches() == "none"))) yield return w;
        foreach (var w in Failure(ctx, map, Missing, "Developer simulated Compat_Waves.Building as missing and looked Endless Horizon's members up again",
                     () =>
                     {
                         settings.simulateMissingHorizonMember = "Building"; // not translated
                         HorizonBridge.ResolveAgainForDeveloperTests();
                     },
                     () =>
                     {
                         settings.simulateMissingHorizonMember = "";
                         HorizonBridge.ResolveAgainForDeveloperTests();
                     })) yield return w;
        foreach (var w in Failure(ctx, map, DrawError, "Developer set simulateHorizonDrawError, so the next edge draw throws once",
                     () => settings.simulateHorizonDrawError = true,
                     () =>
                     {
                         settings.simulateHorizonDrawError = false;
                         HorizonBridge.ClearTripForDeveloperTests();
                     })) yield return w;
        // Endless Horizon's own draw breaker: it logs its own error and draws vanilla's clippers, so Spearfishing only stops.
        var failed = AccessTools.Field("EndlessHorizon.Patch_DrawClippers:failed"); // not translated
        foreach (var w in Failure(ctx, map, OwnBreaker, "Developer set Endless Horizon's own draw breaker (Patch_DrawClippers.failed), as an Endless Horizon draw error does",
                     () => failed.SetValue(null, true), () => failed.SetValue(null, false), expectedWarnings: 0)) yield return w;

        foreach (var w in SwellErrorCase(ctx, map)) yield return w;
        foreach (var w in ReefReentryCase(ctx, map)) yield return w;

        foreach (var w in SoftSurfCases(ctx, map)) yield return w;
    }

    // Spearfishing's own patches on Endless Horizon's Learn and the vanilla edge draw, from Harmony's own record.
    private static string OurPatches()
    {
        var methods = new[]
        {
            AccessTools.Method("EndlessHorizon.Compat_Waves+WavesWatch:Learn"), // not translated
            AccessTools.Method(typeof(MapEdgeClipDrawer), nameof(MapEdgeClipDrawer.DrawClippers), new[] { typeof(Map) }),
        };
        var ours = methods.Where(m => m != null && Harmony.GetPatchInfo(m) is { } info && info.Owners.Contains(SpearfishingMod.HarmonyId))
            .Select(m => m.Name).ToList();
        return ours.Count == 0 ? "none" : string.Join(", ", ours);
    }

    private static int LogCount(string contains, LogMessageType type) =>
        Log.Messages.Where(m => m.type == type && m.text != null && m.text.Contains(contains)).Sum(m => m.repeats);

    private static int MapSectionsWith(Map map, Type type)
    {
        int n = 0;
        for (int z = 0; z < map.Size.z; z += EdgeStripLayout.ChunkSize)
            for (int x = 0; x < map.Size.x; x += EdgeStripLayout.ChunkSize)
                if (HasMesh(map.mapDrawer.SectionAt(new IntVec3(x, 0, z))?.GetLayer(type))) n++;
        return n;
    }

    // An Endless Horizon error while a map section builds the swell (inside soft surf's guard) must trip the horizon edge,
    // not soft surf: the swell falls back to a map-only field and soft surf on the map stays applied (story 11).
    private IEnumerable<Wait> SwellErrorCase(BatchContext ctx, Map map)
    {
        foreach (var w in Drained(map)) yield return w;
        int ring = HorizonBridge.RingWidth(map), ringBefore = SwellField.RingForDeveloperTests(map);
        long errors = CaseErrors.Mark;
        int horizonWarnings = EdgeWarnings(), surfWarnings = SoftSurfTripWarnings();
        bool appliedBefore = SoftSurf.Applied;
        SwellField.ForgetForDeveloperTests(map);
        HorizonBridge.SimulateMapLookupErrorForDeveloperTests = "swell"; // not translated
        map.mapDrawer.RegenerateLayerNow(typeof(SectionLayer_Swell));
        ctx.Setup("Developer marked the map's swell field stale, armed a one-shot Endless Horizon error in the swell's next question about the edge, and rebuilt the map's swell sections (as a sea or land change does)");
        yield return Wait.Frames(WindowFrames);
        bool consumed = HorizonBridge.SimulateMapLookupErrorForDeveloperTests == null;
        HorizonBridge.SimulateMapLookupErrorForDeveloperTests = null;
        bool tripped = HorizonBridge.Tripped, applied = SoftSurf.Applied, surfTripped = WavesBridge.SoftSurfTripped;
        int edgeWarnings = EdgeWarnings() - horizonWarnings, surfTrips = SoftSurfTripWarnings() - surfWarnings;
        int fieldRing = SwellField.RingForDeveloperTests(map), swellSections = MapSectionsWith(map, typeof(SectionLayer_Swell));
        long errorsInWindow = CaseErrors.Mark - errors;
        if (surfTripped)
        {
            WavesBridge.ClearSoftSurfTripForDeveloperTests();
            SoftSurf.SetForSession(true);
        }
        HorizonBridge.ClearTripForDeveloperTests();
        for (int i = 0; i < 120 && HorizonEdge.StripsForDeveloperTests(map) == null; i++) yield return Wait.Frames(1);
        foreach (var w in AfterEdgeRebuild(map)) yield return w;
        int ringAfter = SwellField.RingForDeveloperTests(map);
        ctx.Begin(SwellError)
            .Expect("softSurfAppliedBefore", true).Expect("ringBefore", ring).Expect("errorThrown", true).Expect("horizonTripped", true)
            .Expect("horizonEdgeWarnings", 1).Expect("softSurfApplied", true).Expect("softSurfTripped", false).Expect("softSurfTripWarnings", 0)
            .Expect("fieldRing", "0 (map only)").Expect("mapSwellSections", "> 0").Expect("errorsInWindow", 0).Expect("fieldRingAfterClearing", ring)
            .Observe("softSurfAppliedBefore", appliedBefore).Observe("ringBefore", ringBefore).Observe("errorThrown", consumed)
            .Observe("horizonTripped", tripped).Observe("horizonEdgeWarnings", edgeWarnings).Observe("softSurfApplied", applied)
            .Observe("softSurfTripped", surfTripped).Observe("softSurfTripWarnings", surfTrips).Observe("fieldRing", fieldRing)
            .Observe("mapSwellSections", swellSections).Observe("errorsInWindow", errorsInWindow).Observe("fieldRingAfterClearing", ringAfter)
            .Check(appliedBefore && ringBefore == ring && consumed && tripped && edgeWarnings == 1 && applied && !surfTripped && surfTrips == 0 &&
                   fieldRing == 0 && swellSections > 0 && errorsInWindow == 0 && ringAfter == ring,
                "an Endless Horizon error in the map's swell build tripped soft surf, left the edge on, or the swell did not fall back to the map or come back");
    }

    // An Endless Horizon error while a map border section builds its reef overlay trips the horizon edge; freeing the strips
    // must not rebuild that same layer while its build is still running (it would finalize its mesh twice), only later.
    private IEnumerable<Wait> ReefReentryCase(BatchContext ctx, Map map)
    {
        foreach (var w in Drained(map)) yield return w;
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
        yield return Wait.Frames(WindowFrames);
        bool tripped = HorizonBridge.Tripped;
        int edgeWarnings = EdgeWarnings() - horizonWarnings, mapsWithStrips = HorizonEdge.MapsWithStripsForDeveloperTests;
        long errorsInWindow = CaseErrors.Mark - errors;
        HorizonBridge.ClearTripForDeveloperTests();
        for (int i = 0; i < 120 && HorizonEdge.StripsForDeveloperTests(map) == null; i++) yield return Wait.Frames(1);
        foreach (var w in Drained(map)) yield return w;
        bool back = HorizonEdge.StripsForDeveloperTests(map) is { Count: > 0 };
        ctx.Begin(ReefReentry)
            .Expect("errorThrown", true).Expect("horizonTripped", true).Expect("horizonEdgeWarnings", 1).Expect("mapsWithStrips", 0)
            .Expect("finalizedTwiceWarnings", 0).Expect("verticesAfterTrip", $"{vertsClean} (a clean rebuild's)").Expect("errorsInWindow", 0)
            .Expect("stripsBackAfterClearing", true)
            .Observe("errorThrown", consumed).Observe("horizonTripped", tripped).Observe("horizonEdgeWarnings", edgeWarnings)
            .Observe("mapsWithStrips", mapsWithStrips).Observe("finalizedTwiceWarnings", twice).Observe("verticesAfterTrip", vertsAfterTrip)
            .Observe("errorsInWindow", errorsInWindow).Observe("stripsBackAfterClearing", back)
            .Check(consumed && tripped && edgeWarnings == 1 && mapsWithStrips == 0 && twice == 0 && vertsAfterTrip == vertsClean && errorsInWindow == 0 && back,
                "a reef lookup error in a border section's build rebuilt that layer while it was still building, left the edge on, or the edge did not come back");
    }

    private static object HorizonStateOf(Map map) => AccessTools.Method("EndlessHorizon.HorizonRegistry:Peek")?.Invoke(null, new object[] { map }); // not translated

    // Waits until every queued edge layer build has run (they run under a per-frame budget).
    private static IEnumerable<Wait> Drained(Map map)
    {
        yield return Wait.Frames(1);
        for (int i = 0; i < 1200 && HorizonEdge.PendingForDeveloperTests(map) > 0; i++) yield return Wait.Frames(1);
    }

    // ---- Reef and kelp beyond the edge (ticket 02) ----

    private static bool HasFloorMesh(HorizonEdge.Strip strip, Type type) =>
        strip.Section.GetLayer(type) is { } layer && layer.subMeshes.Any(s => s.finalized && s.mesh != null && s.mesh.vertexCount > 0);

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
        var strips = HorizonEdge.StripsForDeveloperTests(map) ?? (IReadOnlyList<HorizonEdge.Strip>)Array.Empty<HorizonEdge.Strip>();

        // ---- Strips near sea get reef and kelp layers, inland ones none ----
        var nearSea = strips.Where(s => NearSea(map, s.Rect)).ToList();
        int inlandWithFloor = strips.Count(s => !NearSea(map, s.Rect) && FloorLayers.Values.Any(t => s.Section.GetLayer(t) != null));
        int nearWithoutFloor = nearSea.Count(s => FloorLayers.Values.Any(t => s.Section.GetLayer(t) == null));
        var meshes = FloorLayers.ToDictionary(kv => kv.Key, kv => strips.Count(s => HasFloorMesh(s, kv.Value)));
        var totals = layout == null ? (0, 0, 0) : CountBeyond(map, layout);
        ctx.Begin(ReefStrips)
            .Expect("layout", "present").Expect("mapMarks", "> 0").Expect("stripsWithReefMesh", "> 0").Expect("inlandStripsWithFloorLayers", 0)
            .Expect("nearSeaStripsMissingAFloorLayer", 0)
            .Observe("layout", layout == null ? "none" : "present").Observe("mapMarks", floor.ReefCellCount + floor.KelpCellCount)
            .Observe("mapReef", floor.ReefCellCount).Observe("mapKelp", floor.KelpCellCount)
            .Observe("beyondReef", totals.Item1).Observe("beyondKelp", totals.Item2)
            .Observe("strips", strips.Count).Observe("stripsNearSea", nearSea.Count)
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
                    var strip = strips.FirstOrDefault(s => s.Rect.Contains(b));
                    if (strip == null || !HasFloorMesh(strip, FloorLayers[mark])) notDrawn++;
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
        ReefBeyondEdge.ForgetForDeveloperTests(map);
        HorizonEdge.RebuildAllForDeveloperTests(map);
        ctx.Setup($"Developer cleared all {saved.Count} reef and kelp marks from the map's reef grid and rebuilt the edge, as a map from a save made before the mod");
        foreach (var w in Drained(map)) yield return w;
        var empty = ReefBeyondEdge.For(map);
        var emptyTotals = empty == null ? (-1, -1, 0) : CountBeyond(map, empty);
        int emptyMeshes = (HorizonEdge.StripsForDeveloperTests(map) ?? strips).Sum(s => FloorLayers.Values.Count(t => HasFloorMesh(s, t)));
        foreach (var (c, m) in saved) floor.SetMark(c, m);
        ReefBeyondEdge.ForgetForDeveloperTests(map);
        HorizonEdge.RebuildAllForDeveloperTests(map);
        ctx.Setup("Developer put the marks back and rebuilt the edge");
        foreach (var w in Drained(map)) yield return w;
        ctx.Begin(ReefEmpty)
            .Expect("layoutAny", false).Expect("marksBeyond", 0).Expect("floorMeshesOnStrips", 0).Expect("marksRestored", saved.Count)
            .Observe("layoutAny", empty?.Any.ToString() ?? "no layout").Observe("marksBeyond", emptyTotals.Item1 + emptyTotals.Item2)
            .Observe("floorMeshesOnStrips", emptyMeshes).Observe("marksRestored", floor.ReefCellCount + floor.KelpCellCount)
            .Check(empty is { Any: false } && emptyTotals.Item1 + emptyTotals.Item2 == 0 && emptyMeshes == 0 && floor.ReefCellCount + floor.KelpCellCount == saved.Count,
                "with an empty reef grid the edge still laid out or drew reef or kelp");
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
            for (int i = 0; i < StateFrames && !(HorizonBridge.EdgeActive(map) && HorizonEdge.StripsForDeveloperTests(map) != null); i++) yield return Wait.Frames(1);
            yield return Wait.Seconds(3);
            foreach (var w in Drained(map)) yield return w;
            var floor = MapComponent_FishStock.Of(map);
            var layout = ReefBeyondEdge.For(map);
            var totals = layout == null ? (-1, -1, 0) : CountBeyond(map, layout);
            var strips = HorizonEdge.StripsForDeveloperTests(map) ?? (IReadOnlyList<HorizonEdge.Strip>)Array.Empty<HorizonEdge.Strip>();
            int kelpMeshes = strips.Count(s => HasFloorMesh(s, typeof(SectionLayer_KelpBrown)) || HasFloorMesh(s, typeof(SectionLayer_KelpOlive)));
            var c = ctx.Begin(id)
                .Expect("mapKelp", hot ? "0" : "> 0").Expect("layout", "present").Expect("kelpBeyond", hot ? "0" : "> 0")
                .Expect("stripsWithKelpMesh", hot ? "0" : "> 0")
                .Observe("temperature", Find.WorldGrid[tile].temperature).Observe("mapReef", floor.ReefCellCount).Observe("mapKelp", floor.KelpCellCount)
                .Observe("layout", layout == null ? "none" : "present").Observe("reefBeyond", totals.Item1).Observe("kelpBeyond", totals.Item2)
                .Observe("stripsWithKelpMesh", kelpMeshes);
            if (hot) c.Check(floor.KelpCellCount == 0 && layout != null && totals.Item2 == 0 && kelpMeshes == 0, "a hot map got kelp beyond the edge");
            else c.Check(floor.KelpCellCount > 0 && layout != null && totals.Item2 > 0 && kelpMeshes > 0, "a cold map got no kelp beyond the edge, or the strips drew none");
        }
        finally
        {
            if (coastal is { Disposed: false }) Current.Game.CurrentMap = coastal;
            Current.Game.DeinitAndRemoveMap(map, false);
            settlement.Destroy();
            CameraJumper.TryHideWorld();
            ctx.Setup($"Developer removed the coastal map {climate}"); // not translated
        }
    }

    // ---- Soft surf beyond the edge (ticket 03) ----

    private static bool HasMesh(SectionLayer layer) => layer is SectionLayer_SurfFoam foam ? foam.HasMesh
        : layer != null && layer.subMeshes.Any(s => s.finalized && s.mesh != null && s.mesh.vertexCount > 0);

    private static bool IsOcean(TerrainDef t) => t == TerrainDefOf.WaterOceanDeep || t == TerrainDefOf.WaterOceanShallow;

    // Whether ocean lies within 4 cells of the strip (Endless Horizon's own "sea near" test for its Waves strips).
    private static bool NearSea(Map map, CellRect rect) => rect.ExpandedBy(4).Cells.Any(c => IsOcean(HorizonBridge.TerrainAt(map, c)));

    // Per soft surf layer type: how many edge strips have a mesh in it.
    private static Dictionary<Type, int> EdgeBuilt(Map map)
    {
        var counts = SurfEdgeLayers.ToDictionary(t => t, _ => 0);
        foreach (var strip in HorizonEdge.StripsForDeveloperTests(map) ?? (IReadOnlyList<HorizonEdge.Strip>)Array.Empty<HorizonEdge.Strip>())
            foreach (var type in SurfEdgeLayers)
                if (HasMesh(strip.Section.GetLayer(type))) counts[type]++;
        return counts;
    }

    // Per soft surf layer type: how many map sections have a mesh in it.
    private static Dictionary<Type, int> MapBuilt(Map map)
    {
        var counts = SurfEdgeLayers.ToDictionary(t => t, _ => 0);
        for (int z = 0; z < map.Size.z; z += 17)
            for (int x = 0; x < map.Size.x; x += 17)
            {
                var section = map.mapDrawer.SectionAt(new IntVec3(x, 0, z));
                foreach (var type in SurfEdgeLayers)
                    if (HasMesh(section?.GetLayer(type))) counts[type]++;
            }
        return counts;
    }

    private static string Describe(Dictionary<Type, int> built) => string.Join(", ", built.Select(kv => kv.Key.Name.Replace("SectionLayer_", "") + " " + kv.Value)); // not translated

    private static int SoftSurfTripWarnings() => Log.Messages
        .Where(m => m.type == LogMessageType.Warning && m.text != null && m.text.StartsWith(SoftSurfTripPrefix)).Sum(m => m.repeats);

    // Waits until the edge strips were rebuilt after a soft surf change (they rebuild on the next edge draw) and a few frames on.
    private static IEnumerable<Wait> AfterEdgeRebuild(Map map)
    {
        // Rebuilds run in place under the edge's per-frame budget (ticket 02), so wait for the queue to empty.
        foreach (var w in Drained(map)) yield return w;
        yield return Wait.Frames(10);
    }

    private static IEnumerable<Wait> Shot(string name, List<string> into)
    {
        string path = System.IO.Path.Combine(MapScreenshot.RunDir(), name + ".png");
        UnityEngine.ScreenCapture.CaptureScreenshot(path);
        for (int i = 0; i < 300 && !(System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 0); i++) yield return Wait.Frames(1);
        into.Add(path);
    }

    private IEnumerable<Wait> SoftSurfCases(BatchContext ctx, Map map)
    {
        var field = BuildingField;
        if (!Kit.Require(ctx, SurfOn, (SoftSurf.Available, "soft surf's Waves internals were found"), (HorizonBridge.EdgeActive(map), "the edge is active again")))
        {
            foreach (var id in new[] { SwellSeam, SurfOff, SurfTrip, SurfEdgeError }) ctx.Begin(id).SetupFailed("soft surf or the edge is unavailable"); // not translated
            yield break;
        }

        // ---- On: veil, foam and rollers on the strips near sea, none inland ----
        long errors = CaseErrors.Mark;
        SoftSurf.SetForSession(true);
        ctx.Setup("Developer turned soft surf on for the session (as the debug action does)");
        foreach (var w in AfterEdgeRebuild(map)) yield return w;
        var strips = HorizonEdge.StripsForDeveloperTests(map) ?? (IReadOnlyList<HorizonEdge.Strip>)Array.Empty<HorizonEdge.Strip>();
        var withSurf = strips.Where(s => SurfEdgeLayers.Any(t => HasMesh(s.Section.GetLayer(t)))).ToList();
        int nearSea = strips.Count(s => NearSea(map, s.Rect));
        int inlandWithSurf = withSurf.Count(s => !NearSea(map, s.Rect));
        var onBuilt = EdgeBuilt(map);
        object building = field?.GetValue(null);

        // The camera on the border cell nearest the strip with the most veil, so the map's soft surf and the edge's are both in view.
        var focusStrip = withSurf.OrderByDescending(s => s.Section.GetLayer(typeof(SectionLayer_SurfVeil)).subMeshes.Sum(m => m.mesh?.vertexCount ?? 0)).FirstOrDefault();
        var shots = new List<string>();
        UnityEngine.Vector3 focus = default;
        if (focusStrip != null)
        {
            var c = focusStrip.Rect.CenterCell;
            focus = new IntVec3(Math.Max(0, Math.Min(map.Size.x - 1, c.x)), 0, Math.Max(0, Math.Min(map.Size.z - 1, c.z))).ToVector3Shifted();
            Find.CameraDriver.SetRootPosAndSize(focus, ShotCameraSize);
            yield return Wait.Frames(30);
            foreach (var w in Shot("horizon-edge-soft-surf-on", shots)) yield return w;
        }
        var on = ctx.Begin(SurfOn)
            .Expect("applied", true).Expect("stripsWithSurf", "> 0").Expect("eachLayerOnSomeStrip", true).Expect("inlandStripsWithSurf", 0)
            .Expect("buildingAfter", "null").Expect("errors", 0)
            .Observe("applied", SoftSurf.Applied).Observe("strips", strips.Count).Observe("stripsNearSea", nearSea)
            .Observe("stripsWithSurf", withSurf.Count).Observe("edgeLayerStrips", Describe(onBuilt)).Observe("eachLayerOnSomeStrip", onBuilt.Values.All(n => n > 0))
            .Observe("inlandStripsWithSurf", inlandWithSurf).Observe("buildingAfter", building == null ? "null" : "set")
            .Observe("errors", CaseErrors.Mark - errors).Observe("camera", focus.ToString());
        foreach (var s in shots) on.Evidence("screenshot " + s);
        on.Check(SoftSurf.Applied && withSurf.Count > 0 && onBuilt.Values.All(n => n > 0) && inlandWithSurf == 0 && building == null && CaseErrors.Mark == errors && shots.Count == 1,
            "with soft surf on the edge strips near sea have no veil, foam, roller or swell mesh, a strip inland has one, Building was left set, or an error was logged");

        // ---- The swell across the edge (ticket 04) ----
        var swellShots = new List<string>();
        var swellFocus = default(UnityEngine.Vector3);
        foreach (var w in SwellAcrossEdge(ctx, map, swellShots, f => swellFocus = f)) yield return w;

        // ---- Off: every edge soft surf layer empty, at once ----
        errors = CaseErrors.Mark;
        SoftSurf.SetForSession(false);
        ctx.Setup("Developer turned soft surf off for the session");
        foreach (var w in AfterEdgeRebuild(map)) yield return w;
        var offBuilt = EdgeBuilt(map);
        if (swellShots.Count == 1)
        {
            Find.CameraDriver.SetRootPosAndSize(swellFocus, SwellShotCameraSize);
            yield return Wait.Frames(30);
            foreach (var w in Shot("horizon-edge-swell-off", swellShots)) yield return w;
        }
        if (focusStrip != null)
        {
            Find.CameraDriver.SetRootPosAndSize(focus, ShotCameraSize);
            yield return Wait.Frames(30);
            foreach (var w in Shot("horizon-edge-soft-surf-off", shots)) yield return w;
        }
        var off = ctx.Begin(SurfOff)
            .Expect("applied", false).Expect("edgeLayerStrips", "all 0").Expect("stripsKept", true).Expect("buildingAfter", "null").Expect("errors", 0)
            .Observe("applied", SoftSurf.Applied).Observe("edgeLayerStrips", Describe(offBuilt))
            .Observe("stripsKept", HorizonEdge.StripsForDeveloperTests(map) is { Count: > 0 }).Observe("buildingAfter", field?.GetValue(null) == null ? "null" : "set")
            .Observe("errors", CaseErrors.Mark - errors);
        foreach (var s in shots.Skip(1).Concat(swellShots.Skip(1))) off.Evidence("screenshot " + s);
        off.Check(!SoftSurf.Applied && offBuilt.Values.All(n => n == 0) && HorizonEdge.StripsForDeveloperTests(map) is { Count: > 0 } && field?.GetValue(null) == null &&
                  CaseErrors.Mark == errors && shots.Count == 2,
            "with soft surf off an edge strip kept a soft surf mesh, the strips went, Building was left set, or an error was logged");

        // ---- A soft surf trip empties the edge too, and leaves the horizon edge on ----
        SoftSurf.SetForSession(true);
        foreach (var w in AfterEdgeRebuild(map)) yield return w;
        var beforeTrip = EdgeBuilt(map);
        int horizonWarnings = EdgeWarnings();
        WavesBridge.TripSoftSurf("developer test trip"); // not translated
        ctx.Setup("Developer turned soft surf on again, then tripped soft surf's circuit breaker (WavesBridge.TripSoftSurf, as a soft surf error does)");
        foreach (var w in AfterEdgeRebuild(map)) yield return w;
        var afterTrip = EdgeBuilt(map);
        ctx.Begin(SurfTrip)
            .Expect("edgeLayerStripsBefore", "each > 0").Expect("applied", false).Expect("edgeLayerStripsAfter", "all 0")
            .Expect("horizonTripped", false).Expect("horizonEdgeWarnings", 0)
            .Observe("edgeLayerStripsBefore", Describe(beforeTrip)).Observe("applied", SoftSurf.Applied).Observe("edgeLayerStripsAfter", Describe(afterTrip))
            .Observe("horizonTripped", HorizonBridge.Tripped).Observe("horizonEdgeWarnings", EdgeWarnings() - horizonWarnings)
            .Check(beforeTrip.Values.All(n => n > 0) && !SoftSurf.Applied && afterTrip.Values.All(n => n == 0) && !HorizonBridge.Tripped && EdgeWarnings() == horizonWarnings,
                "a soft surf trip left soft surf meshes on the edge strips or turned the horizon edge off");

        // ---- An error in an edge soft surf layer trips the horizon edge only: soft surf on the map stays applied ----
        WavesBridge.ClearSoftSurfTripForDeveloperTests();
        SoftSurf.SetForSession(true);
        foreach (var w in AfterEdgeRebuild(map)) yield return w;
        if (focusStrip != null) Find.CameraDriver.SetRootPosAndSize(focus, ShotCameraSize);
        yield return Wait.Frames(5);
        errors = CaseErrors.Mark;
        horizonWarnings = EdgeWarnings();
        int surfWarnings = SoftSurfTripWarnings();
        SoftSurfStep.SimulateEdgeDrawErrorForDeveloperTests = true;
        ctx.Setup("Developer reset the soft surf breaker, turned soft surf on again with the camera on the edge, and set the edge soft surf one-shot error, so the next soft surf layer drawn beyond the edge throws");
        yield return Wait.Frames(WindowFrames);
        bool consumed = !SoftSurfStep.SimulateEdgeDrawErrorForDeveloperTests;
        int edgeWarnings = EdgeWarnings() - horizonWarnings, surfTrips = SoftSurfTripWarnings() - surfWarnings;
        long errorsInWindow = CaseErrors.Mark - errors;
        bool tripped = HorizonBridge.Tripped, applied = SoftSurf.Applied, surfTripped = WavesBridge.SoftSurfTripped;
        int mapsWithStrips = HorizonEdge.MapsWithStripsForDeveloperTests;
        var mapBuilt = MapBuilt(map);
        object buildingInWindow = field?.GetValue(null);
        string line = LastEdgeWarning();
        SoftSurfStep.SimulateEdgeDrawErrorForDeveloperTests = false;
        HorizonBridge.ClearTripForDeveloperTests();
        for (int i = 0; i < 60 && HorizonEdge.StripsForDeveloperTests(map) == null; i++) yield return Wait.Frames(1);
        foreach (var w in Drained(map)) yield return w;
        yield return Wait.Frames(5);
        var backBuilt = EdgeBuilt(map);
        var err = ctx.Begin(SurfEdgeError)
            .Expect("errorThrown", true).Expect("horizonTripped", true).Expect("horizonEdgeWarnings", 1).Expect("mapsWithStrips", 0)
            .Expect("softSurfApplied", true).Expect("softSurfTripped", false).Expect("softSurfTripWarnings", 0).Expect("mapSoftSurfSections", "each > 0")
            .Expect("buildingInWindow", "null").Expect("errorsInWindow", 0).Expect("edgeSurfBackAfterClearing", "each > 0")
            .Observe("errorThrown", consumed).Observe("horizonTripped", tripped).Observe("horizonEdgeWarnings", edgeWarnings).Observe("mapsWithStrips", mapsWithStrips)
            .Observe("softSurfApplied", applied).Observe("softSurfTripped", surfTripped).Observe("softSurfTripWarnings", surfTrips)
            .Observe("mapSoftSurfSections", Describe(mapBuilt)).Observe("buildingInWindow", buildingInWindow == null ? "null" : "set")
            .Observe("errorsInWindow", errorsInWindow).Observe("edgeSurfBackAfterClearing", Describe(backBuilt));
        if (line != null) err.Evidence(line.Split('\n')[0].Trim());
        err.Check(consumed && tripped && edgeWarnings == 1 && mapsWithStrips == 0 && applied && !surfTripped && surfTrips == 0 && mapBuilt.Values.All(n => n > 0) &&
                  buildingInWindow == null && errorsInWindow == 0 && backBuilt.Values.All(n => n > 0),
            "an error in an edge soft surf layer did not trip the horizon edge alone (soft surf on the map tripped or went), logged an error, or the edge did not come back");
    }

    // The swell's mesh corners on the map border, per material: (x, z) to the UV and alpha there.
    private static void BorderCorners(Map map, SectionLayer layer, Dictionary<(UnityEngine.Material, int, int), (UnityEngine.Vector2 uv, byte alpha)> into)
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
                bool border = ((x == 0 || x == map.Size.x) && z >= 0 && z <= map.Size.z) || ((z == 0 || z == map.Size.z) && x >= 0 && x <= map.Size.x);
                if (border) into[(sub.material, x, z)] = (uvs[k], colors[k].a);
            }
        }
    }

    // Ticket 04: with soft surf on, the swell is built on open-sea strips beyond the edge from the same swell field as the map,
    // which covers Endless Horizon's ring. The independent check is the meshes themselves: every swell mesh corner on the map
    // border, built once by the map's section and once by the strip beyond it, must have the same UV (the swell's phase and
    // direction) and alpha on both sides. The field's phase must also step on across the border as it does either side.
    private IEnumerable<Wait> SwellAcrossEdge(BatchContext ctx, Map map, List<string> shots, Action<UnityEngine.Vector3> focusAt)
    {
        long errors = CaseErrors.Mark;
        var strips = HorizonEdge.StripsForDeveloperTests(map) ?? (IReadOnlyList<HorizonEdge.Strip>)Array.Empty<HorizonEdge.Strip>();
        var swellStrips = strips.Where(s => HasMesh(s.Section.GetLayer(typeof(SectionLayer_Swell)))).ToList();
        int inlandWithSwell = swellStrips.Count(s => !NearSea(map, s.Rect));

        var edgeCorners = new Dictionary<(UnityEngine.Material, int, int), (UnityEngine.Vector2 uv, byte alpha)>();
        foreach (var s in swellStrips) BorderCorners(map, s.Section.GetLayer(typeof(SectionLayer_Swell)), edgeCorners);
        var mapCorners = new Dictionary<(UnityEngine.Material, int, int), (UnityEngine.Vector2 uv, byte alpha)>();
        for (int z = 0; z < map.Size.z; z += 17)
            for (int x = 0; x < map.Size.x; x += 17)
                BorderCorners(map, map.mapDrawer.SectionAt(new IntVec3(x, 0, z))?.GetLayer(typeof(SectionLayer_Swell)), mapCorners);
        int shared = 0;
        float maxUv = 0f;
        int maxAlpha = 0;
        float maxPhaseJump = 0f;
        var cornersChecked = new HashSet<(int, int)>();
        foreach (var kv in edgeCorners)
        {
            if (!mapCorners.TryGetValue(kv.Key, out var mine)) continue;
            shared++;
            maxUv = Math.Max(maxUv, Math.Max(Math.Abs(kv.Value.uv.x - mine.uv.x), Math.Abs(kv.Value.uv.y - mine.uv.y)));
            maxAlpha = Math.Max(maxAlpha, Math.Abs(kv.Value.alpha - mine.alpha));
            var (_, x, z) = kv.Key;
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
        var focusStrip = swellStrips.OrderByDescending(s => s.Section.GetLayer(typeof(SectionLayer_Swell)).subMeshes.Sum(m => m.mesh?.vertexCount ?? 0)).FirstOrDefault();
        UnityEngine.Vector3 focus = default;
        if (focusStrip != null)
        {
            var c = focusStrip.Rect.CenterCell;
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

    // One simulated failure, run with soft surf applied: after `fail`, WindowFrames frames pass; the edge must be off with no
    // strips, one horizon edge warning (or expectedWarnings) and no errors, and soft surf on the map still applied with no trip.
    // Then `undo`, and the strips must come back. `extra` adds one observation read in the window.
    private static IEnumerable<Wait> Failure(BatchContext ctx, Map map, string id, string setup, Action fail, Action undo, int expectedWarnings = 1,
        Func<(string name, string expected, string observed, bool ok)> extra = null)
    {
        long errors = CaseErrors.Mark;
        int warnings = EdgeWarnings(), surfWarnings = SoftSurfTripWarnings();
        bool appliedBefore = SoftSurf.Applied;
        fail();
        ctx.Setup(setup);
        yield return Wait.Frames(WindowFrames);
        long errorsInWindow = CaseErrors.Mark - errors;
        int edgeWarnings = EdgeWarnings() - warnings, surfTrips = SoftSurfTripWarnings() - surfWarnings;
        bool active = HorizonBridge.EdgeActive(map), applied = SoftSurf.Applied;
        int mapsWithStrips = HorizonEdge.MapsWithStripsForDeveloperTests;
        object building = BuildingField?.GetValue(null);
        string line = LastEdgeWarning();
        var more = extra?.Invoke();
        undo();
        for (int i = 0; i < 60 && HorizonEdge.StripsForDeveloperTests(map) == null; i++) yield return Wait.Frames(1);
        bool back = HorizonBridge.EdgeActive(map) && HorizonEdge.StripsForDeveloperTests(map) is { Count: > 0 };
        var c = ctx.Begin(id)
            .Expect("softSurfAppliedBefore", true).Expect("edgeActive", false).Expect("mapsWithStrips", 0).Expect("horizonEdgeWarnings", expectedWarnings)
            .Expect("errorsInWindow", 0).Expect("buildingInWindow", "null").Expect("softSurfApplied", true).Expect("softSurfTripWarnings", 0)
            .Expect("stripsBackAfterClearing", true)
            .Observe("softSurfAppliedBefore", appliedBefore).Observe("edgeActive", active).Observe("mapsWithStrips", mapsWithStrips)
            .Observe("horizonEdgeWarnings", edgeWarnings).Observe("errorsInWindow", errorsInWindow).Observe("buildingInWindow", building == null ? "null" : "set")
            .Observe("softSurfApplied", applied).Observe("softSurfTripWarnings", surfTrips).Observe("stripsBackAfterClearing", back);
        if (more is { } m) c.Expect(m.name, m.expected).Observe(m.name, m.observed);
        if (line != null && edgeWarnings > 0) c.Evidence(line.Split('\n')[0].Trim());
        c.Check(appliedBefore && !active && mapsWithStrips == 0 && edgeWarnings == expectedWarnings && errorsInWindow == 0 && building == null &&
                applied && surfTrips == 0 && back && (more?.ok ?? true),
            "the simulated failure left the edge on or its strips built, logged other than the expected warnings, logged an error, turned soft surf off, or the edge did not come back");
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
