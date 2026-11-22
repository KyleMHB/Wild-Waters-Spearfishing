using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 24 and ADR 0010: deep lakes (WaterDeep) and deep rivers (WaterMovingChestDeep) are fishing water.
// - A snorkeler with no zone on the map finds a lake, snorkels there and gains recreation.
// - A diver fishes a lake zone and a river zone and brings the catch ashore; without Odyssey the catch is our raw fish.
// - Freshwater holds bare-floor stock only: 1.5 per WaterDeep cell, 1 per WaterMovingChestDeep cell, no reef.
// - Fins add their swim speed in lake and river water, not on land.
//
// Mechanical setup: a steel-walled area, so the land strip is the only shore. The water side is split by a wall row: the
// lower part is painted WaterDeep at the start, the upper part stays land until the river phase paints it
// WaterMovingChestDeep, so the snorkeler and the lake trip can only use the lake. The lake zone is removed before the river
// trip. The quickstart colonists are removed. Waves' developer test temperature pins the water at 20 C so cold is not an exit
// (cleared after), and the diver's Rest is held full with hypothermia cleared, as in spearfishing-trip.
public class FreshwaterBatch : Batch
{
    private const int Width = 22, Height = 13, Land = 4, WaterRows = 5;
    private const int TripTicks = 30000, SnorkelTicks = 12000;
    private const float WarmWater = 20f;

    public override string Id => "spearfishing-freshwater";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.snorkeling-in-lake", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.lake-zone-trip", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.river-zone-trip", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.fins-in-freshwater", Levels.Mechanical),
    };

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private static float Tolerance(Pawn pawn) => pawn.needs.joy.tolerances[SpearfishingDefOf.Spearfishing_Swimming];

    // Our raw fish, or Odyssey's fish when it is active, on the map and in pawns' inventories.
    private static bool IsCatch(Thing t)
    {
        if (t.def == SpearfishingDefOf.Spearfishing_RawFish) return true;
        var fish = DefDatabase<ThingCategoryDef>.GetNamedSilentFail("Fish");
        return fish != null && t.def.thingCategories?.Contains(fish) == true;
    }

    private static int CatchOnMap(Map map) =>
        map.listerThings.AllThings.Where(t => t.Spawned && IsCatch(t)).Sum(t => t.stackCount) +
        map.mapPawns.AllPawnsSpawned.Sum(p => p.inventory?.innerContainer.Where(IsCatch).Sum(t => t.stackCount) ?? 0);

    private static Pawn Snorkeler(BatchContext ctx, IntVec3 cell)
    {
        var pawn = Kit.Worker(ctx, cell, WorkTypeDefOf.Cleaning);
        pawn.workSettings.SetPriority(WorkTypeDefOf.Cleaning, 0);
        pawn.equipment.DestroyAllEquipment();
        pawn.inventory.DestroyAll();
        for (int h = 0; h < 24; h++) pawn.timetable.SetAssignment(h, TimeAssignmentDefOf.Joy);
        var others = DefDatabase<JoyKindDef>.AllDefsListForReading.Where(k => k != SpearfishingDefOf.Spearfishing_Swimming).ToList();
        foreach (var kind in others) pawn.needs.joy.tolerances.Notify_JoyGained(1f, kind);
        ctx.Setup($"Developer set {pawn.LabelShort}'s work off, removed their weapon and inventory, set every hour to recreation and " +
                  $"made them bored of the {others.Count} other recreation types");
        return pawn;
    }

    // What the fins' swim-speed stat part says for a finned pawn standing on `cell`: null where it doesn't apply.
    private sealed class FinsReading
    {
        public string Terrain, Explanation;
        public float MoveSpeed;
    }

    private static FinsReading FinsAt(BatchContext ctx, Pawn pawn, IntVec3 cell)
    {
        if (pawn.Spawned) pawn.DeSpawn();
        GenSpawn.Spawn(pawn, cell, ctx.Map);
        var part = StatDefOf.MoveSpeed.parts.OfType<StatPart_SwimSpeed>().FirstOrDefault();
        return new FinsReading
        {
            Terrain = cell.GetTerrain(ctx.Map).defName,
            Explanation = part?.ExplanationPart(StatRequest.For(pawn)),
            MoveSpeed = pawn.GetStatValue(StatDefOf.MoveSpeed),
        };
    }

    // One work trip: from the diver's first tick on a dive trip until it ends with more catch on the map than before.
    private sealed class TripResult
    {
        public bool Seen, TimedOut;
        public int Ticks, Dives, CaughtAshore, Caught, RawCaught, TicksUnderOffZone;
        public readonly HashSet<string> TerrainUnder = new();
        public string Species = "";
    }

    private static IEnumerable<Wait> FishTrip(BatchContext ctx, Pawn diver, Zone_Spearfishing zone, TripResult r)
    {
        var map = ctx.Map;
        int before = CatchOnMap(map), rawBefore = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);
        var defsBefore = map.listerThings.AllThings.Where(t => t.Spawned && IsCatch(t)).GroupBy(t => t.def).ToDictionary(g => g.Key, g => g.Sum(t => t.stackCount));
        bool wasUnder = false;
        void Watch()
        {
            if (diver.jobs.curDriver is not JobDriver_DiveTrip driver)
            {
                wasUnder = false;
                return;
            }
            r.Seen = true;
            r.Ticks++;
            if (driver.Submerged)
            {
                if (!wasUnder) r.Dives++;
                r.TerrainUnder.Add(diver.Position.GetTerrain(map).defName);
                if (map.zoneManager.ZoneAt(diver.Position) != zone) r.TicksUnderOffZone++;
            }
            wasUnder = driver.Submerged;
        }
        void HoldRestedAndWarm()
        {
            if (diver.needs?.rest != null) diver.needs.rest.CurLevel = 1f;
            var chill = diver.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia);
            if (chill != null) diver.health.RemoveHediff(chill);
        }
        var wait = Wait.Until(() => r.Seen && diver.jobs.curDriver is not JobDriver_DiveTrip && CatchOnMap(map) > before,
            TripTicks, Kit.All(Watch, HoldRestedAndWarm));
        wait.While(() => diver.Dead || diver.Downed ? $"the diver was {(diver.Dead ? "killed" : "downed")}" : null);
        yield return wait;
        r.TimedOut = wait.TimedOut;

        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        bool cutShort = diver.jobs.curDriver is JobDriver_DiveTrip;
        if (cutShort) diver.jobs.EndCurrentJob(JobCondition.InterruptForced);
        ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority to 0 after the trip" + (cutShort ? " and ended a second trip that had just started" : ""));

        var catchNow = map.listerThings.AllThings.Where(t => t.Spawned && IsCatch(t)).ToList();
        r.Caught = CatchOnMap(map) - before;
        r.CaughtAshore = catchNow.Where(t => !t.Position.GetTerrain(map).IsWater).Sum(t => t.stackCount) - defsBefore.Values.Sum();
        r.RawCaught = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish) - rawBefore;
        r.Species = string.Join(", ", catchNow.GroupBy(t => t.def)
            .Select(g => (g.Key, n: g.Sum(t => t.stackCount) - (defsBefore.TryGetValue(g.Key, out int b) ? b : 0)))
            .Where(x => x.n > 0).Select(x => x.n + " " + x.Key.defName));
    }

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; Odyssey active {ModsConfig.OdysseyActive}; " +
                  $"outdoor temperature {map.mapTemperature.OutdoorTemp:0.#} C");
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
        int shoreX = inside.minX + Land - 1, dividerZ = inside.minZ + WaterRows;
        var land = inside.Cells.Where(c => c.x <= shoreX).ToList();
        // Water stays out of vanilla's no-zone band along the map edge, which zoning refuses and Kit.Area can reach.
        var lake = inside.Cells.Where(c => c.x > shoreX && c.z < dividerZ && !c.InNoZoneEdgeArea(map)).ToList();
        var river = inside.Cells.Where(c => c.x > shoreX && c.z > dividerZ && !c.InNoZoneEdgeArea(map)).ToList();
        foreach (var c in inside.Cells.Where(c => c.x > shoreX && c.z == dividerZ))
            Kit.Place(ctx, ThingDefOf.Wall, c, Rot4.North, ThingDefOf.Steel, quiet: true);
        foreach (var c in lake) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterDeep);
        Find.Selector.ClearSelection();
        var stockpile = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(stockpile);
        foreach (var c in land.Where(c => c.x == inside.minX)) stockpile.AddCell(c);
        ctx.Setup($"Developer walled {area} in steel, painted {lake.Count} cells of WaterDeep (the lake) beside {land.Count} land cells, " +
                  $"walled off {river.Count} land cells above it for the river phase, and made a {stockpile.Cells.Count}-cell stockpile on the land's outer column");

        var fins = Kit.Def("Spearfishing_WoodenFins");
        var finned = Kit.Worker(ctx, land.First(c => c.x == inside.minX + 1 && c.z == inside.maxZ), WorkTypeDefOf.Cleaning);
        finned.apparel.Wear((Apparel)ThingMaker.MakeThing(fins), dropReplacedApparel: false);
        ctx.Setup($"Developer put {fins.defName} on {finned.LabelShort}");
        var finsOnLand = FinsAt(ctx, finned, land.First(c => c.x == inside.minX + 1 && c.z == inside.maxZ));
        var finsInLake = FinsAt(ctx, finned, lake.First(c => c.x == shoreX + 2));
        finned.DeSpawn();
        ctx.Setup($"Developer stood {finned.LabelShort} on land and on the lake to read the swim-speed stat part, then took them off the map");

        try
        {
            TestTemperature.SetValue(null, WarmWater);
            ctx.Setup($"Developer set Waves' test temperature (the water) to {WarmWater:0.#} C");

            // Snorkeling in the lake, before any zone exists.
            {
                const string id = "spearfishing.snorkeling-in-lake";
                var snorkeler = Snorkeler(ctx, new IntVec3(inside.minX + 1, 0, inside.minZ + 1));
                if (!Kit.Require(ctx, id,
                        (WavesBridge.SwimmingOn, "Waves swimming is on"),
                        (!SpearfishingUtility.AnyZone(map), "there is no spearfishing zone"),
                        (lake.All(c => WavesBridge.IsSwimmableFishingWater(map, c)), "every lake cell is swimmable fishing water"),
                        (snorkeler.CanReach(lake.Last(), PathEndMode.OnCell, Danger.Some), "the snorkeler can swim to the far side of the lake"),
                        (!snorkeler.needs.joy.tolerances.BoredOf(SpearfishingDefOf.Spearfishing_Swimming), "the snorkeler is not bored of swimming")))
                {
                    Kit.SkipRemaining(ctx, this, "the lake setup failed", CoverageReasons.Blocked);
                    yield break;
                }
                snorkeler.needs.joy.CurLevel = 0.4f;
                float joyBefore = snorkeler.needs.joy.CurLevel, toleranceBefore = Tolerance(snorkeler);
                int fishBefore = CatchOnMap(map), freedives = 0;
                bool seen = false, wasUnder = false;
                var spotTerrain = new HashSet<string>();
                void Watch()
                {
                    if (snorkeler.jobs.curDriver is not JobDriver_Snorkel d) return;
                    seen = true;
                    if (d.Spot.IsValid) spotTerrain.Add(d.Spot.GetTerrain(map).defName);
                    if (d.Submerged && !wasUnder) freedives++;
                    wasUnder = d.Submerged;
                }
                bool Over() => seen && snorkeler.jobs.curDriver is not JobDriver_SeaTrip && SpearfishingUtility.IsDryLand(map, snorkeler.Position);
                var wait = Wait.Until(Over, SnorkelTicks, Kit.All(Kit.KeepRested(snorkeler), Watch));
                wait.While(() => snorkeler.Dead || snorkeler.Downed ? $"the snorkeler was {(snorkeler.Dead ? "killed" : "downed")}" : null);
                yield return wait;
                float joyRise = snorkeler.needs.joy.CurLevel - joyBefore, toleranceRise = Tolerance(snorkeler) - toleranceBefore;
                int fish = CatchOnMap(map) - fishBefore;
                ctx.Begin(id).Subject(snorkeler)
                    .Expect("tripTaken", true).Expect("tripEnded", true).Expect("spotTerrain", "WaterDeep").Expect("joyRise", "> 0")
                    .Expect("swimmingToleranceRise", "> 0").Expect("fishCaught", 0)
                    .Observe("tripTaken", seen).Observe("tripEnded", !wait.TimedOut).Observe("spotTerrain", string.Join(", ", spotTerrain))
                    .Observe("freedives", freedives).Observe("joyRise", joyRise.ToString("0.0000"))
                    .Observe("swimmingToleranceRise", toleranceRise.ToString("0.0000")).Observe("fishCaught", fish)
                    .Check(seen && !wait.TimedOut && spotTerrain.Count > 0 && spotTerrain.All(t => t == TerrainDefOf.WaterDeep.defName) &&
                           joyRise > 0f && toleranceRise > 0f && fish == 0,
                        "the snorkeler did not snorkel in the lake, gain recreation and come home with nothing caught");
                snorkeler.drafter.Drafted = true;
                ctx.Setup($"Developer drafted {snorkeler.LabelShort} so they stay out of the trips");
            }

            var diver = Kit.Worker(ctx, new IntVec3(inside.minX + 2, 0, inside.minZ + 2), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
            diver.equipment.DestroyAllEquipment();
            var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
            spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
            diver.equipment.AddEquipment(spear);
            ctx.Setup($"Developer equipped {diver.LabelShort} with a normal pole spear; their Rest is held full and hypothermia cleared during each trip");

            // The lake trip.
            Zone_Spearfishing lakeZone;
            {
                const string id = "spearfishing.lake-zone-trip";
                Find.Selector.ClearSelection();
                new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(lake);
                lakeZone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
                ctx.Setup($"Developer painted a spearfishing zone over the lake: {lakeZone?.Cells.Count ?? 0} cells");
                float capacity = lakeZone?.FishCapacity ?? 0f, stock = lakeZone?.FishStock ?? 0f;
                if (!Kit.Require(ctx, id,
                        (lakeZone != null && lakeZone.Cells.Count == lake.Count, "the zone covers the lake"),
                        (diver.CanReach(lake.Last(), PathEndMode.OnCell, Danger.Some), "the diver can swim to the far side of the lake"),
                        (SpearfishingUtility.Spear(diver) != null, "the diver holds a spear")))
                {
                    Kit.SkipRemaining(ctx, this, "the lake trip's setup failed", CoverageReasons.Blocked);
                    yield break;
                }
                var r = new TripResult();
                foreach (var w in FishTrip(ctx, diver, lakeZone, r)) yield return w;
                // One fish per cell of the walled lake, its own body of water (ADR 0013).
                float expectedCapacity = FishStockRules.Capacity(lake.Count);
                ctx.Begin(id).Subject(diver)
                    .Expect("tripEnded", true).Expect("catchAshore", ">= 1").Expect("capacity", expectedCapacity).Expect("startStock", expectedCapacity)
                    .Expect("terrainUnder", "WaterDeep").Expect("ticksUnderOffZone", 0)
                    .Expect("rawFishCaught", ModsConfig.OdysseyActive ? "0 (Odyssey species)" : "= catch")
                    .Observe("tripEnded", !r.TimedOut).Observe("ticksOnTrip", r.Ticks).Observe("dives", r.Dives).Observe("catchAshore", r.CaughtAshore)
                    .Observe("caught", r.Caught).Observe("species", r.Species).Observe("rawFishCaught", r.RawCaught)
                    .Observe("capacity", capacity).Observe("startStock", stock).Observe("stockAfter", lakeZone.FishStock)
                    .Observe("terrainUnder", string.Join(", ", r.TerrainUnder)).Observe("ticksUnderOffZone", r.TicksUnderOffZone)
                    .Check(r.Seen && !r.TimedOut && r.CaughtAshore >= 1 && r.CaughtAshore == r.Caught &&
                           (ModsConfig.OdysseyActive ? r.RawCaught == 0 : r.RawCaught == r.Caught) &&
                           Kit.Near(capacity, expectedCapacity, 0.01f) && Kit.Near(stock, expectedCapacity, 0.01f) &&
                           r.Dives >= 1 && r.TerrainUnder.All(t => t == TerrainDefOf.WaterDeep.defName) && r.TicksUnderOffZone == 0,
                        "the diver did not fish the lake zone and bring the catch ashore, or the lake's capacity is not one fish per cell");
            }

            // The river trip: the lake zone goes, the walled-off land above the divider becomes chest-deep river.
            {
                const string id = "spearfishing.river-zone-trip";
                lakeZone.Delete();
                foreach (var c in river) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterMovingChestDeep);
                Find.Selector.ClearSelection();
                new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(river);
                var riverZone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
                diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
                ctx.Setup($"Developer removed the lake zone, painted {river.Count} cells of WaterMovingChestDeep above the divider, zoned them " +
                          $"({riverZone?.Cells.Count ?? 0} cells) and set {diver.LabelShort}'s Spearfishing priority back to 1");
                float capacity = riverZone?.FishCapacity ?? 0f, stock = riverZone?.FishStock ?? 0f;
                if (!Kit.Require(ctx, id,
                        (riverZone != null && riverZone.Cells.Count == river.Count, "the zone covers the river"),
                        (SpearfishingUtility.IsDryLand(map, diver.Position), "the diver is ashore"),
                        (diver.CanReach(river.Last(), PathEndMode.OnCell, Danger.Some), "the diver can swim to the far side of the river")))
                {
                    Kit.SkipRemaining(ctx, this, "the river trip's setup failed", CoverageReasons.Blocked);
                    yield break;
                }
                var r = new TripResult();
                foreach (var w in FishTrip(ctx, diver, riverZone, r)) yield return w;
                // One fish per cell of the walled river, its own body of water apart from the lake (ADR 0013).
                float expectedCapacity = FishStockRules.Capacity(river.Count);
                ctx.Begin(id).Subject(diver)
                    .Expect("tripEnded", true).Expect("catchAshore", ">= 1").Expect("capacity", expectedCapacity).Expect("startStock", expectedCapacity)
                    .Expect("terrainUnder", "WaterMovingChestDeep").Expect("ticksUnderOffZone", 0)
                    .Expect("rawFishCaught", ModsConfig.OdysseyActive ? "0 (Odyssey species)" : "= catch")
                    .Observe("tripEnded", !r.TimedOut).Observe("ticksOnTrip", r.Ticks).Observe("dives", r.Dives).Observe("catchAshore", r.CaughtAshore)
                    .Observe("caught", r.Caught).Observe("species", r.Species).Observe("rawFishCaught", r.RawCaught)
                    .Observe("capacity", capacity).Observe("startStock", stock).Observe("stockAfter", riverZone.FishStock)
                    .Observe("terrainUnder", string.Join(", ", r.TerrainUnder)).Observe("ticksUnderOffZone", r.TicksUnderOffZone)
                    .Evidence("Rivers have no current of ours: the dive moves as in still water and any path cost is Waves' and vanilla's.")
                    .Check(r.Seen && !r.TimedOut && r.CaughtAshore >= 1 && r.CaughtAshore == r.Caught &&
                           (ModsConfig.OdysseyActive ? r.RawCaught == 0 : r.RawCaught == r.Caught) &&
                           Kit.Near(capacity, expectedCapacity, 0.01f) && Kit.Near(stock, expectedCapacity, 0.01f) &&
                           r.Dives >= 1 && r.TerrainUnder.All(t => t == TerrainDefOf.WaterMovingChestDeep.defName) && r.TicksUnderOffZone == 0,
                        "the diver did not fish the river zone and bring the catch ashore, or the river's full capacity is not one fish per cell");
            }

            {
                var finsInRiver = FinsAt(ctx, finned, river.First(c => c.x == shoreX + 2));
                finned.DeSpawn();
                ctx.Setup($"Developer stood {finned.LabelShort} on the river to read the swim-speed stat part, then took them off the map");
                float swimSpeed = finned.GetStatValue(SwimStatDefOf.Spearfishing_SwimSpeed);
                ctx.Begin("spearfishing.fins-in-freshwater").Subject(finned)
                    .Expect("swimSpeed", "> 1").Expect("appliesOnLand", false).Expect("appliesInLake", true).Expect("appliesInRiver", true)
                    .Observe("swimSpeed", swimSpeed.ToString("0.000"))
                    .Observe("appliesOnLand", finsOnLand.Explanation != null).Observe("landTerrain", finsOnLand.Terrain)
                    .Observe("appliesInLake", finsInLake.Explanation != null).Observe("lakeTerrain", finsInLake.Terrain).Observe("lakeLine", finsInLake.Explanation ?? "none")
                    .Observe("appliesInRiver", finsInRiver.Explanation != null).Observe("riverTerrain", finsInRiver.Terrain).Observe("riverLine", finsInRiver.Explanation ?? "none")
                    .Observe("moveSpeedLand", finsOnLand.MoveSpeed.ToString("0.000")).Observe("moveSpeedLake", finsInLake.MoveSpeed.ToString("0.000"))
                    .Observe("moveSpeedRiver", finsInRiver.MoveSpeed.ToString("0.000"))
                    .Check(swimSpeed > 1f && finsOnLand.Explanation == null && finsInLake.Explanation != null && finsInRiver.Explanation != null,
                        "the fins' swim speed did not apply in lake and river water, or applied on land");
                finned.Destroy();
            }
        }
        finally
        {
            TestTemperature.SetValue(null, null);
            ctx.Setup("Developer cleared Waves' test temperature");
        }
    }
}
