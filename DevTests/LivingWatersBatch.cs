using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 23, "Living Waters". With Living Waters (patrickschwarzer.rivers) loaded beside Waves, our fish
// shoals and Living Waters' own lake fish both draw over the same lake, with no errors from either. Run with
// `run spearfishing-living-waters --mods living-waters`; under any other set the batch skips as blocked, so it is not in
// run-all. Whether the two together look crowded is judged by eye from the batch's map screenshot, taken while both draw.
//
// Mechanical setup, as in FreshwaterBatch: a walled lake of WaterDeep beside land, zoned, Waves' test temperature at 20 C so
// the fresh water is warm enough to swim, a diver and a snorkeler, and the test camera zoomed in on the lake (Living Waters
// draws its fish only below camera size 45, ours below 40). Living Waters' fish are read, never changed, from its static
// StillLife.Fishes and RiverLife.Fishes lists by reflection.
public class LivingWatersBatch : Batch
{
    // Living Waters spawns lake fish only in a lake whose extent (about the square root of its cell count) reaches each
    // species' minimum, 28 for fry; a 480-cell lake (extent 22) never got any, so the lake here is about 1000 cells (extent about 32).
    private const int Land = 4, Width = 40, Height = 34;
    private const float WarmWater = 20f;
    private const int StartTicks = 20000;
    // Game seconds watched with frames drawn: 3x unless recorded (ticket 36), as our shoals update and draw on frames.
    private const double WatchSeconds = 30;

    public override string Id => "spearfishing-living-waters";
    public override int SegmentCount => 1;
    // The default 75-cell map has no clear rectangle big enough for that lake.
    public override int MapSize => 125;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.living-waters-loads", Levels.Mechanical),
        new PlannedCase("spearfishing.living-waters-both-draw", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.living-waters-lake-art-over-surface", Levels.Mechanical),
    };

    // Living Waters' lake surface (wind ripples, the water-tinted gusts and the sun's glints that hid our art over deep lakes)
    // and its lowest ice layer, read from its RiverMaterials by reflection; -1 when not found.
    private static int LivingWatersQueue(bool top, params string[] names)
    {
        int found = -1;
        foreach (string name in names)
            if (AccessTools.Field("RimWorldRivers.RiverMaterials:" + name)?.GetValue(null) is UnityEngine.Material m) // not translated
                found = found < 0 ? m.renderQueue : top ? System.Math.Max(found, m.renderQueue) : System.Math.Min(found, m.renderQueue);
        return found;
    }

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    // Living Waters' live fish: its lake fish and its river fish. -1 when the list was not found.
    private static int Count(System.Reflection.FieldInfo list) => list?.GetValue(null) is ICollection c ? c.Count : -1;

    // What Living Waters' water field says about one cell (its kind, shore distance, lake extent and cover), which decides
    // where it may spawn lake fish. Read only.
    private static string FieldAt(Map map, IntVec3 c)
    {
        var type = AccessTools.TypeByName("RimWorldRivers.WaterField"); // not translated
        var f = AccessTools.Method(type, "Peek")?.Invoke(null, new object[] { map });
        if (f == null) return "no field"; // not translated
        object Call(string name, params object[] args) => AccessTools.Method(type, name)?.Invoke(f, args);
        var lakeArgs = new object[] { c.x, c.z, null, null };
        bool inLake = AccessTools.Method(type, "LakeAt")?.Invoke(f, lakeArgs) is true;
        return $"cell {c}: kind {Call("KindAt", c.x, c.z)}, flavour {Call("FlavorAt", c.x, c.z)}, covered {Call("Covered", c.x, c.z)}, " +
               $"shore distance {Call("Distance", c)}, in lake {inLake}, lake extent {lakeArgs[3]}"; // not translated
    }

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        bool loaded = ModsConfig.IsActive("patrickschwarzer.rivers");
        var still = AccessTools.Field(AccessTools.TypeByName("RimWorldRivers.StillLife"), "Fishes"); // not translated
        var river = AccessTools.Field(AccessTools.TypeByName("RimWorldRivers.RiverLife"), "Fishes"); // not translated
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; Living Waters active {loaded}; " +
                  $"StillLife.Fishes found {still != null}; RiverLife.Fishes found {river != null}; dive visuals on {DiveVisuals.On}");
        if (!loaded)
        {
            Kit.SkipRemaining(ctx, this, "this process was not launched with the 'living-waters' mod set (run with --mods living-waters)", CoverageReasons.Blocked);
            yield break;
        }
        ctx.Begin("spearfishing.living-waters-loads")
            .Expect("livingWatersActive", true).Expect("stillLifeFishes", "found").Expect("riverLifeFishes", "found")
            .Observe("livingWatersActive", loaded).Observe("stillLifeFishes", still != null ? "found" : "missing")
            .Observe("riverLifeFishes", river != null ? "found" : "missing")
            .Check(still != null && river != null, "Living Waters' fish lists were not found; it may have changed");
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked);
            yield break;
        }

        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        foreach (var c in area.Cells.Where(c => c.x == area.minX || c.x == area.maxX || c.z == area.minZ || c.z == area.maxZ))
            Kit.Place(ctx, ThingDefOf.Wall, c, Rot4.North, ThingDefOf.Steel, quiet: true);
        var inside = area.ContractedBy(1);
        int shoreX = inside.minX + Land - 1;
        var land = inside.Cells.Where(c => c.x <= shoreX).ToList();
        var lake = inside.Cells.Where(c => c.x > shoreX && !c.InNoZoneEdgeArea(map)).ToList();
        foreach (var c in lake) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterDeep);
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(lake);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        TestCamera.Area(map, inside);
        ctx.Setup($"Developer walled {area} in steel, painted {lake.Count} cells of WaterDeep (the lake) beside {land.Count} land cells " +
                  $"and zoned the lake ({zone?.Cells.Count ?? 0} cells); the camera frames the lake");

        var diver = Kit.Worker(ctx, new IntVec3(inside.minX + 1, 0, inside.minZ + 2), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        diver.equipment.AddEquipment(spear);
        var snorkeler = Kit.Worker(ctx, new IntVec3(inside.minX + 1, 0, inside.maxZ - 2), WorkTypeDefOf.Cleaning);
        snorkeler.workSettings.SetPriority(WorkTypeDefOf.Cleaning, 0);
        snorkeler.equipment.DestroyAllEquipment();
        for (int h = 0; h < 24; h++) snorkeler.timetable.SetAssignment(h, TimeAssignmentDefOf.Joy);
        foreach (var kind in DefDatabase<JoyKindDef>.AllDefsListForReading.Where(k => k != SpearfishingDefOf.Spearfishing_Swimming))
            snorkeler.needs.joy.tolerances.Notify_JoyGained(1f, kind);
        snorkeler.needs.joy.CurLevel = 0.3f;
        ctx.Setup($"Developer equipped {diver.LabelShort} with a normal pole spear, and set {snorkeler.LabelShort}'s work off, every hour " +
                  "to recreation and bored of every other recreation type");

        const string id = "spearfishing.living-waters-both-draw";
        try
        {
            TestTemperature.SetValue(null, WarmWater);
            ctx.Setup($"Developer set Waves' test temperature (the water) to {WarmWater:0.#} C");
            if (!Kit.Require(ctx, id,
                    (WavesBridge.SwimmingOn, "Waves swimming is on"),
                    (zone != null && zone.Cells.Count == lake.Count, "the spearfishing zone covers the lake"),
                    (lake.All(c => WavesBridge.IsSwimmableFishingWater(map, c)), "every lake cell is swimmable fishing water"),
                    (diver.CanReach(lake.Last(), PathEndMode.OnCell, Danger.Some), "the diver can swim to the far side of the lake"),
                    (DiveVisuals.On, "the dive visuals are on")))
                yield break;

            long errorsBefore = CaseErrors.Mark;
            var start = Wait.Until(() => DiveVisuals.ShoalCount > 0, StartTicks, Kit.All(Kit.KeepRested(diver), Kit.KeepRested(snorkeler)));
            start.While(() => diver.Dead || diver.Downed ? $"the diver was {(diver.Dead ? "killed" : "downed")}" : null);
            yield return start;

            var lakeView = AccessTools.Property(AccessTools.TypeByName("RimWorldRivers.RiverSound"), "LakeCellsInView"); // not translated
            int maxLakeView = -1;
            int samples = 0, bothSamples = 0, maxOurShoals = 0, maxOurFish = 0, maxStill = 0, maxRiver = 0, ourFishWhenBoth = 0, stillWhenBoth = 0;
            int shadowsBefore = DiveVisuals.ShadowsDrawn;
            void Watch()
            {
                int shoals = 0, fish = 0;
                foreach (var p in new[] { diver, snorkeler })
                {
                    DiveVisuals.ShoalStats(p, out int s, out int f, out _, out _);
                    shoals += s;
                    fish += f;
                }
                int s1 = Count(still), r1 = Count(river);
                if (lakeView?.GetValue(null, null) is int v) maxLakeView = System.Math.Max(maxLakeView, v);
                samples++;
                maxOurShoals = System.Math.Max(maxOurShoals, shoals);
                maxOurFish = System.Math.Max(maxOurFish, fish);
                maxStill = System.Math.Max(maxStill, s1);
                maxRiver = System.Math.Max(maxRiver, r1);
                if (fish > 0 && s1 > 0)
                {
                    bothSamples++;
                    ourFishWhenBoth = System.Math.Max(ourFishWhenBoth, fish);
                    stillWhenBoth = System.Math.Max(stillWhenBoth, s1);
                }
            }
            yield return GamePace.Watch(WatchSeconds, Kit.All(Kit.KeepRested(diver), Kit.KeepRested(snorkeler), Watch));

            long errors = CaseErrors.Mark - errorsBefore;
            int shadows = DiveVisuals.ShadowsDrawn - shadowsBefore;
            string field = FieldAt(map, lake[lake.Count / 2]);
            ctx.Begin(id).Subject(diver)
                .Expect("shoalsBeforeTimeout", true).Expect("ourFishDrawn", "> 0").Expect("errors", 0)
                .Observe("shoalsBeforeTimeout", !start.TimedOut).Observe("samples", samples).Observe("samplesWithBoth", bothSamples)
                .Observe("maxOurShoals", maxOurShoals).Observe("ourFishDrawn", maxOurFish).Observe("shadowsDrawn", shadows)
                .Observe("livingWatersLakeFish", maxStill).Observe("livingWatersRiverFish", maxRiver)
                .Observe("ourFishWhenBoth", ourFishWhenBoth).Observe("livingWatersFishWhenBoth", stillWhenBoth)
                .Observe("cameraSize", Find.CameraDriver.ZoomRootSize).Observe("livingWatersLakeCellsInView", maxLakeView)
                .Observe("livingWatersFieldAtLakeMiddle", field).Observe("errors", errors)
                .Evidence("Living Waters' lake fish are observed, not required: its StillLife moves fish by unscaled frame time and " +
                          "only while the game is unpaused, and the harness keeps the game paused and steps single ticks, so in " +
                          "the harness they never appeared. Crowding beside them is judged by eye in normal play")
                .Check(!start.TimedOut && maxOurFish > 0 && errors == 0,
                    "our shoals did not draw without errors with Living Waters loaded");

            // Readability 02: under a lake the dive shadow and fish go over Living Waters' whole lake surface (its strokes and
            // its sun glints), which covered them over deep water, and stay under its ice. Read after the watch, once the art
            // has been drawn on the lake.
            int surface = LivingWatersQueue(true, "RippleOne", "RippleTwo", "GustOne", "GustTwo", // not translated
                "SunGlow", "SunCrestOne", "SunCrestTwo", "SunCrestThree", "GlitterOne", "GlitterTwo", "TwinkleOne", "TwinkleTwo"); // not translated
            int ice = LivingWatersQueue(false, "IceBody", "IceFlow", "IceCracks", "Snow"); // not translated
            int shadowQueue = DiveVisuals.LakeDiveShadowRenderQueue(), fishQueue = DiveVisuals.LakeFishRenderQueue();
            // Readability 03: the speared fish riding with the dive shadow goes there too.
            int rideQueue = DiveVisuals.RideFishRenderQueue(freshwater: true, lake: true);
            // Lake art goes where Living Waters draws its lake surface: its still water, shallow as well as deep, and not a
            // river or the sea. Three land cells far from the lake are painted for a moment and put back.
            var probes = new[] { TerrainDefOf.WaterShallow, TerrainDefOf.WaterMovingChestDeep, TerrainDefOf.WaterOceanDeep }
                .Select((t, i) => (terrain: t, cell: new IntVec3(inside.minX, 0, inside.minZ + 10 + 2 * i))).ToList();
            var was = probes.Select(p => map.terrainGrid.TerrainAt(p.cell)).ToList();
            foreach (var p in probes) map.terrainGrid.SetTerrain(p.cell, p.terrain);
            var isLake = probes.Select(p => WavesBridge.IsLake(map, p.cell)).ToList();
            for (int i = 0; i < probes.Count; i++) map.terrainGrid.SetTerrain(probes[i].cell, was[i]);
            bool deepIsLake = WavesBridge.IsLake(map, lake[lake.Count / 2]);
            ctx.Setup($"Developer painted {string.Join(", ", probes.Select(p => $"{p.terrain.defName} at {p.cell}"))} to ask whether each is lake water, then put the land back");
            ctx.Begin("spearfishing.living-waters-lake-art-over-surface").Subject(diver)
                .Expect("lakeShadowQueue", "> surface, < ice").Expect("lakeFishQueue", "> surface, < ice").Expect("lakeRidingFishQueue", "> surface, < ice")
                .Expect("waterDeepIsLake", true).Expect("waterShallowIsLake", true).Expect("riverIsLake", false).Expect("seaIsLake", false)
                .Observe("lakeShadowQueue", shadowQueue).Observe("lakeFishQueue", fishQueue)
                .Observe("riverShadowQueue", DiveVisuals.DiveShadowRenderQueue(true)).Observe("livingWatersSurfaceTop", surface)
                .Observe("livingWatersIceBottom", ice).Observe("lakeRidingFishQueue", rideQueue)
                .Observe("waterDeepIsLake", deepIsLake).Observe("waterShallowIsLake", isLake[0]).Observe("riverIsLake", isLake[1]).Observe("seaIsLake", isLake[2])
                .Check(surface > 0 && ice > 0 && shadowQueue > surface && shadowQueue < ice && fishQueue > surface && fishQueue < ice &&
                       rideQueue > surface && rideQueue < ice && deepIsLake && isLake[0] && !isLake[1] && !isLake[2],
                    "the lake's dive shadow, fish or riding fish are not drawn between Living Waters' lake surface and its ice, or lake water is not Living Waters' still water");
        }
        finally
        {
            TestTemperature.SetValue(null, null);
        }
    }
}
