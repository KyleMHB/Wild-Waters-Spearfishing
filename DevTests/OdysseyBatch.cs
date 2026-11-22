using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 06, spec "Catch output" and ADR 0003: with Odyssey active the catch brought ashore is one of
// Odyssey's fish species for the water (never our raw fish), and the Spearfishing work type is the one the mod defines
// without Odyssey. Fish-balance ticket 05, spec "Odyssey sharing" and ADR 0013: the two populations are shared by fraction,
// so each catch lowers Odyssey's population for the water body by the same share of its maximum that it took from our body;
// a line catch (Odyssey's own Notify_Fished, which its fishing jobs call) lowers the fraction a dive reads, and below the
// stop the zone is not worth a dive; and a lake where Odyssey placed no fish species doesn't block dives. Runs only on the "odyssey" mod set (`run spearfishing-odyssey --mods odyssey`); the
// without-Odyssey catch is spearfishing-trip on the default set. Ticket 24: after the sea cases the strip is repainted
// WaterDeep, and a lake catch must be one of that freshwater body's species, from the biome's freshwater fish lists.
//
// Mechanical setup, as in TripBatch: a strip of WaterOceanDeep painted beside land and zoned, the quickstart colonists
// removed, the diver kept rested. Odyssey makes a water body for painted water one cell at a time and rolls its species when
// the body is a single cell, which never has fish, so the developer re-initialises the painted body once it is whole (as
// Odyssey does for map water at generation). The strip is wide enough (over 200 cells) that Odyssey always gives it fish.
public class OdysseyBatch : Batch
{
    private const int Land = 4, Width = 26, Height = 12;
    private const int TripTicks = 30000;

    public override string Id => "spearfishing-odyssey";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.odyssey-catch-is-odyssey-fish", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.odyssey-population-falls", Levels.Mechanical),
        new PlannedCase("spearfishing.odyssey-line-catch-lowers-dive-stock", Levels.Mechanical),
        new PlannedCase("spearfishing.odyssey-lake-catch-is-freshwater-fish", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.work-type-same-with-odyssey", Levels.Mechanical),
        new PlannedCase("spearfishing.odyssey-no-fish-lake-does-not-block-dives", Levels.Mechanical),
        new PlannedCase("spearfishing.odyssey-keeps-pace-with-regrowth", Levels.Mechanical),
        new PlannedCase("spearfishing.odyssey-fry-release-raises-population", Levels.Mechanical),
        new PlannedCase(PredatorKeepPaceId, Levels.Mechanical),
    };

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; Odyssey active {ModsConfig.OdysseyActive}; " +
                  $"biome {map.Biome.defName}; outdoor temperature {map.mapTemperature.OutdoorTemp:0.#} C");

        WorkTypeCase(ctx);

        if (!Kit.Require(ctx, "spearfishing.odyssey-catch-is-odyssey-fish",
                (ModsConfig.OdysseyActive, "Odyssey is active (run with --mods odyssey)"),
                (map.Biome.fishTypes?.saltwater_Common?.Any() == true, "the map's biome has Odyssey saltwater fish")))
        {
            Kit.SkipRemaining(ctx, this, "Odyssey or its saltwater fish are missing", CoverageReasons.Blocked);
            yield break;
        }

        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        var land = area.Cells.Where(c => c.x - area.minX < Land).ToList();
        var sea = area.Cells.Where(c => c.x - area.minX >= Land).ToList();
        foreach (var c in sea) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        ctx.Setup($"Developer painted {sea.Count} cells of WaterOceanDeep in {area} beside {land.Count} land cells");

        var body = map.waterBodyTracker.WaterBodyAt(sea[0]);
        body?.Initialize();
        var species = body == null ? new List<ThingDef>() : body.CommonFishIncludingExtras.Concat(body.UncommonFish).Distinct().ToList();
        ctx.Setup($"Developer re-initialised the painted water body ({body?.Size ?? 0} cells, {body?.waterBodyType}): " +
                  $"species {string.Join(", ", species.Select(d => d.defName))}; population {body?.Population ?? 0f:0.##} of {body?.MaxPopulation ?? 0f:0.##}");

        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(sea);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        ctx.Setup($"Developer painted a spearfishing zone over the sea strip: {zone?.Cells.Count ?? 0} cells");

        var diver = Kit.Worker(ctx, land.First(c => c.x == area.minX + 2 && c.z == area.minZ + 2), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        diver.equipment.AddEquipment(spear);
        ctx.Setup($"Developer equipped {diver.LabelShort} with a normal pole spear");

        var fishCategory = DefDatabase<ThingCategoryDef>.GetNamedSilentFail("Fish");
        bool IsOdysseyFish(Thing t) => fishCategory != null && t.def.thingCategories?.Contains(fishCategory) == true;
        int OdysseyFishOnMap() => map.listerThings.AllThings.Where(t => t.Spawned && IsOdysseyFish(t)).Sum(t => t.stackCount);
        int fishBefore = OdysseyFishOnMap();
        int rawBefore = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);
        float stockBefore = zone?.FishStock ?? 0f, capacity = zone?.FishCapacity ?? 0f;
        int stockBeforeTick = ctx.Now;
        float populationBefore = body?.Population ?? 0f;
        if (!Kit.Require(ctx, "spearfishing.odyssey-catch-is-odyssey-fish",
                (body != null && body.waterBodyType == WaterBodyType.Saltwater && sea.All(c => map.waterBodyTracker.WaterBodyAt(c) == body),
                    "the whole sea strip is one saltwater body"),
                (body != null && body.CommonFish.Any(), "the water body has Odyssey common fish"),
                (fishCategory != null, "Odyssey's Fish item category exists"),
                (zone != null && zone.Cells.Count == sea.Count, "the spearfishing zone covers the sea strip"),
                (capacity > 0f && stockBefore >= capacity - 0.01f, "the zone starts at full stock"),
                (populationBefore >= body?.MaxPopulation - 0.01f, "Odyssey's population starts full"),
                (diver.CanReach(sea.Last(), Verse.AI.PathEndMode.OnCell, Danger.Some), "the diver can swim to the far side of the zone"),
                (WavesBridge.SwimmingOn, "Waves swimming is on")))
        {
            Kit.SkipRemaining(ctx, this, "the trip's setup failed", CoverageReasons.Blocked);
            yield break;
        }

        int caughtOnStringer = 0;
        bool tripSeen = false;
        void Watch()
        {
            if (diver.jobs.curDriver is not JobDriver_DiveTrip driver) return;
            tripSeen = true;
            if (driver.FishOnStringer > caughtOnStringer) caughtOnStringer = driver.FishOnStringer;
        }
        var trip = Wait.Until(() => tripSeen && diver.jobs.curDriver is not JobDriver_DiveTrip && OdysseyFishOnMap() > fishBefore,
            TripTicks, Kit.All(Kit.KeepRested(diver), Watch));
        trip.While(() => diver.Dead || diver.Downed ? $"the diver was {(diver.Dead ? "killed" : "downed")}" : null);
        yield return trip;

        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        bool cutShort = diver.jobs.curDriver is JobDriver_DiveTrip;
        if (cutShort) diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority to 0 after the first trip" + (cutShort ? " and ended a second trip that had just started" : ""));

        var caught = map.listerThings.AllThings.Where(t => t.Spawned && IsOdysseyFish(t)).ToList();
        int fishCaught = caught.Sum(t => t.stackCount) - fishBefore;
        int fishAshore = caught.Where(t => !t.Position.GetTerrain(map).IsWater).Sum(t => t.stackCount);
        int rawCaught = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish) - rawBefore;
        var caughtSpecies = caught.Select(t => t.def).Distinct().ToList();
        bool allFromThisWater = caughtSpecies.All(species.Contains);
        bool anyForbidden = caught.Any(t => t.IsForbidden(Faction.OfPlayer));

        ctx.Begin("spearfishing.odyssey-catch-is-odyssey-fish").Subject(diver)
            .Expect("tripEnded", true).Expect("odysseyFishAshore", ">= 1").Expect("rawFishCaught", 0)
            .Expect("speciesFromThisWater", true).Expect("forbidden", false)
            .Observe("tripEnded", !trip.TimedOut).Observe("odysseyFishAshore", fishAshore).Observe("odysseyFishCaught", fishCaught)
            .Observe("rawFishCaught", rawCaught).Observe("species", string.Join(", ", caught.GroupBy(t => t.def.defName).Select(g => g.Sum(t => t.stackCount) + " " + g.Key)))
            .Observe("waterSpecies", string.Join(", ", species.Select(d => d.defName)))
            .Observe("speciesFromThisWater", allFromThisWater).Observe("forbidden", anyForbidden).Observe("maxOnStringer", caughtOnStringer)
            .Check(!trip.TimedOut && fishAshore >= 1 && fishAshore == fishCaught && rawCaught == 0 && allFromThisWater && !anyForbidden,
                "the catch brought ashore was not Odyssey fish of this water");

        float populationAfter = body.Population, stockAfter = zone.FishStock, maxPopulation = body.MaxPopulation;
        float stockDrop = stockBefore - stockAfter;
        // As shares: each catch takes 1 / capacity of our body and the same share of Odyssey's maximum (ADR 0013). Both
        // regrow a share of their maximum each hour, ours on the hour and Odyssey's on its own hourly tick, so each drop falls
        // short of the catch by up to its regrowth, and the two can differ by the larger of the two regrowths.
        int hours = (ctx.Now - stockBeforeTick) / 2500 + 1;
        float caughtShare = fishCaught / capacity;
        float stockShareDrop = stockDrop / capacity, populationShareDrop = (populationBefore - populationAfter) / maxPopulation;
        float odysseyPerDay = map.gameConditionManager.FishPopulationOffsetFactorPerDay(map, out _);
        float ourRegrowth = FishStockRules.FlatRegrowthShare / FishStockRules.HoursPerDay * hours;
        float odysseyRegrowth = Mathf.Max(0f, odysseyPerDay) / 24f * hours;
        float shareGap = Mathf.Abs(populationShareDrop - stockShareDrop), gapAllowed = Mathf.Max(ourRegrowth, odysseyRegrowth) + 0.001f;
        ctx.Begin("spearfishing.odyssey-population-falls")
            .Expect("populationShareDrop", $"{caughtShare:0.0000} ({fishCaught} of {capacity:0} fish) less at most {odysseyRegrowth:0.0000} of Odyssey's hourly regrowth")
            .Expect("zoneStockShareDrop", $"{caughtShare:0.0000} less at most {ourRegrowth:0.0000} of hourly regrowth")
            .Expect("shareGap", $"<= {gapAllowed:0.0000}")
            .Observe("populationBefore", populationBefore).Observe("populationAfter", populationAfter).Observe("maxPopulation", maxPopulation)
            .Observe("populationShareDrop", populationShareDrop).Observe("odysseyRegrowthPerDay", odysseyPerDay)
            .Observe("stockBefore", stockBefore).Observe("stockAfter", stockAfter).Observe("capacity", capacity)
            .Observe("zoneStockShareDrop", stockShareDrop).Observe("fishCaught", fishCaught).Observe("hours", hours).Observe("shareGap", shareGap)
            .Check(fishCaught > 0 && populationShareDrop > 0f && populationShareDrop <= caughtShare + 0.001f &&
                   populationShareDrop >= caughtShare - odysseyRegrowth - 0.001f &&
                   (stockDrop > 0f || ourRegrowth >= caughtShare) && stockShareDrop <= caughtShare + 0.001f &&
                   stockShareDrop >= caughtShare - ourRegrowth - 0.001f && shareGap <= gapAllowed,
                "Odyssey's population and our zone stock did not both fall by the catch's share of their maximum");

        LineCatchCase(ctx, sea, zone, body);

        foreach (var w in LakeCase(ctx, sea, zone, diver, IsOdysseyFish)) yield return w;

        NoFishLakeCase(ctx);

        foreach (var w in KeepPaceCase(ctx, sea, zone)) yield return w;

        foreach (var w in PredatorKeepPaceCase(ctx, sea, zone)) yield return w;

        FryReleaseCase(ctx, sea);
    }

    // Fish recovery ticket 04 (ADR 0015): a hatchery's fry released into our water raise Odyssey's population for that water
    // by the same share of its maximum. Runs on the lake strip: both start at half, and one pail of 30 fry is released through
    // the release job's own call.
    private static void FryReleaseCase(BatchContext ctx, List<IntVec3> water)
    {
        const string id = "spearfishing.odyssey-fry-release-raises-population";
        var map = ctx.Map;
        IntVec3 cell = water[water.Count / 2];
        var body = map.waterBodyTracker.WaterBodyAt(cell);
        var fishStock = MapComponent_FishStock.Of(map);
        int ours = fishStock.BodyAt(cell);
        if (!Kit.Require(ctx, id,
                (body != null && (body.CommonFish.Any() || body.UncommonFish.Any()) && body.MaxPopulation > 0f, "the strip is an Odyssey water body with fish species"),
                (ours >= 0, "the strip is our fishing water")))
            return;
        float max = body.MaxPopulation, capacity = fishStock.Stock.Capacity(ours);
        float populationBefore = body.Population, oursBefore = fishStock.Stock.StockFraction(ours);
        fishStock.Stock.SetStockFraction(ours, 0.5f);
        body.Population = 0.5f * max;
        var pail = (FryBatch)ThingMaker.MakeThing(HatcheryDefOf.Spearfishing_FryBatch);
        pail.Init(30, null, cell);
        GenSpawn.Spawn(pail, water[0] + IntVec3.West, map);
        ctx.Setup($"Developer set our stock ({capacity} capacity) and Odyssey's population ({max:0.##} maximum) to half and spawned a pail of 30 fry for {cell}");
        float added = FryRelease.Release(pail);
        float ourRise = fishStock.Stock.StockFraction(ours) - 0.5f, odysseyRise = body.Population / max - 0.5f;
        float share = added / capacity;
        fishStock.Stock.SetStockFraction(ours, oursBefore);
        body.Population = populationBefore;
        ctx.Begin(id)
            .Expect("added", 30).Expect("ourFractionRise", $"{share:0.0000}").Expect("odysseyFractionRise", $"{share:0.0000}").Expect("pailUsed", true)
            .Observe("added", added).Observe("ourFractionRise", ourRise).Observe("odysseyFractionRise", odysseyRise).Observe("pailUsed", pail.Destroyed)
            .Check(Kit.Near(added, 30f, 0.01f) && Kit.Near(ourRise, share, 0.0005f) && Kit.Near(odysseyRise, share, 0.0005f) && pail.Destroyed,
                "a fry release did not raise Odyssey's population by the share it added to ours");
    }

    // A line catch, through the same Notify_Fished call Odyssey's fishing jobs make, lowers Odyssey's population; a dive then
    // reads the lower of our fraction and Odyssey's, and below the zone's active stop (ticket 07: its fish-down limit with
    // fish stock management on, the fixed quarter with it off) the zone is not worth a dive. Our own stock is untouched: the
    // populations are shared only when a dive reads them.
    private static void LineCatchCase(BatchContext ctx, List<IntVec3> sea, Zone_Spearfishing zone, WaterBody body)
    {
        var map = ctx.Map;
        IntVec3 cell = sea[sea.Count / 2];
        float stop = zone.StopFraction, above = stop + 0.1f, below = stop - 0.1f;
        float max = body.MaxPopulation, populationBefore = body.Population, ours = zone.FishStockFraction;
        map.waterBodyTracker.Notify_Fished(cell, body.Population - above * max);
        float diveAbove = OdysseyFish.DiveStockFraction(map, cell), populationAbove = body.Population / max;
        bool worthAbove = zone.WorthADive;
        map.waterBodyTracker.Notify_Fished(cell, body.Population - below * max);
        float diveBelow = OdysseyFish.DiveStockFraction(map, cell), populationBelow = body.Population / max;
        bool worthBelow = zone.WorthADive;
        float oursAfter = zone.FishStockFraction;
        body.Population = populationBefore;
        ctx.Setup($"Developer line-fished the sea body through Odyssey's Notify_Fished down to {above:P0} then {below:P0} of {max:0.##} " +
                  $"(the zone stops at {stop:P0}), then set its population back to {populationBefore:0.##}");
        bool oursUnchanged = Mathf.Abs(oursAfter - ours) < 0.0001f;
        ctx.Begin("spearfishing.odyssey-line-catch-lowers-dive-stock")
            .Expect("diveFractionAboveStop", $"min({ours:0.000}, {above:0.000})").Expect("worthADiveAboveStop", true)
            .Expect("diveFractionBelowStop", $"min({ours:0.000}, {below:0.000})").Expect("worthADiveBelowStop", false).Expect("ourFractionUnchanged", true)
            .Observe("stop", stop).Observe("ourFraction", ours).Observe("populationFractionAboveStop", populationAbove).Observe("diveFractionAboveStop", diveAbove)
            .Observe("worthADiveAboveStop", worthAbove).Observe("populationFractionBelowStop", populationBelow).Observe("diveFractionBelowStop", diveBelow)
            .Observe("worthADiveBelowStop", worthBelow).Observe("ourFractionAfter", oursAfter).Observe("ourFractionUnchanged", oursUnchanged)
            .Check(ours > above && Mathf.Abs(diveAbove - Mathf.Min(ours, above)) < 0.001f && worthAbove &&
                   Mathf.Abs(diveBelow - Mathf.Min(ours, below)) < 0.001f && !worthBelow && oursUnchanged,
                "a line catch did not lower the stock divers read, or the zone did not stop at its active stop");
    }

    // A small lake painted one cell at a time and never re-initialised: Odyssey rolls its species while the body is a single
    // cell, which never has fish, so the lake has none. With its population also emptied, it must not block a dive: the dive
    // reads our own fraction and the zone is worth a dive.
    private void NoFishLakeCase(BatchContext ctx)
    {
        const string id = "spearfishing.odyssey-no-fish-lake-does-not-block-dives";
        var map = ctx.Map;
        var area = Kit.Area(ctx, 8, 8);
        var lakeRect = area.ContractedBy(2);
        var lake = lakeRect.Cells.ToList();
        foreach (var c in lake) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterDeep);
        var body = map.waterBodyTracker.WaterBodyAt(lake[0]);
        if (body != null) body.Population = 0f;
        Find.Selector.ClearSelection();
        var zonesBefore = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().ToList();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(lake);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault(z => !zonesBefore.Contains(z));
        ctx.Setup($"Developer painted {lake.Count} cells of WaterDeep in {lakeRect} one at a time inside a land border, set Odyssey's " +
                  $"population of the new body to 0 ({body?.Size ?? 0} cells, {body?.waterBodyType}) and zoned it: {zone?.Cells.Count ?? 0} cells");
        if (!Kit.Require(ctx, id,
                (body != null && lake.All(c => map.waterBodyTracker.WaterBodyAt(c) == body), "the lake is one Odyssey water body"),
                (body != null && !body.CommonFish.Any() && !body.UncommonFish.Any(), "Odyssey placed no fish species in the lake"),
                (zone != null && zone.Cells.Count == lake.Count, "the spearfishing zone covers the lake"),
                (zone != null && zone.FishCapacity > 0f, "the lake is our fishing water")))
        {
            zone?.Delete();
            return;
        }
        IntVec3 cell = lake[lake.Count / 2];
        float ours = zone.FishStockFraction, population = OdysseyFish.PopulationFraction(map, cell), dive = OdysseyFish.DiveStockFraction(map, cell);
        bool worth = zone.WorthADive;
        ctx.Begin(id)
            .Expect("odysseyPopulationFraction", "1 (ignored)").Expect("diveFraction", $"our own {ours:0.000}").Expect("worthADive", true)
            .Observe("odysseyPopulation", body.Population).Observe("odysseyMaxPopulation", body.MaxPopulation)
            .Observe("odysseyPopulationFraction", population).Observe("ourFraction", ours).Observe("diveFraction", dive).Observe("worthADive", worth)
            .Check(population == 1f && ours > 0f && Mathf.Abs(dive - ours) < 0.0001f && worth,
                "a lake where Odyssey placed no fish blocked dives");
        zone.Delete();
        ctx.Setup("Developer deleted the lake's spearfishing zone");
    }

    // Ticket 24: the same strip repainted as a deep lake (WaterDeep) under the same zone. Odyssey makes it a freshwater body,
    // which the developer re-initialises as above, and the catch must be that body's freshwater species. The stock is not
    // required full: the repainted water keeps the fished-down fraction of the body it was (ADR 0013).
    private IEnumerable<Wait> LakeCase(BatchContext ctx, List<IntVec3> water, Zone_Spearfishing zone, Pawn diver, System.Func<Thing, bool> isOdysseyFish)
    {
        const string id = "spearfishing.odyssey-lake-catch-is-freshwater-fish";
        var map = ctx.Map;
        foreach (var c in water) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterDeep);
        var body = map.waterBodyTracker.WaterBodyAt(water[0]);
        body?.Initialize();
        var species = body == null ? new List<ThingDef>() : body.CommonFishIncludingExtras.Concat(body.UncommonFish).Distinct().ToList();
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
        ctx.Setup($"Developer repainted the {water.Count} sea cells as WaterDeep under the same zone, re-initialised the new water body " +
                  $"({body?.Size ?? 0} cells, {body?.waterBodyType}): species {string.Join(", ", species.Select(d => d.defName))}; " +
                  $"and set {diver.LabelShort}'s Spearfishing priority back to 1");
        if (!Kit.Require(ctx, id,
                (body != null && body.waterBodyType == WaterBodyType.Freshwater && water.All(c => map.waterBodyTracker.WaterBodyAt(c) == body),
                    "the whole strip is one freshwater body"),
                (body != null && body.CommonFish.Any(), "the lake has Odyssey common fish"),
                (map.Biome.fishTypes?.freshwater_Common?.Any() == true, "the map's biome has Odyssey freshwater fish"),
                (zone != null && zone.Cells.Count == water.Count && zone.FishStock >= 1f, "the zone still covers the strip and holds fish"),
                (SpearfishingUtility.IsDryLand(map, diver.Position), "the diver is ashore")))
        {
            Kit.SkipRemaining(ctx, this, "the lake's setup failed", CoverageReasons.Blocked);
            yield break;
        }

        Dictionary<ThingDef, int> FishByDef() => map.listerThings.AllThings.Where(t => t.Spawned && isOdysseyFish(t))
            .GroupBy(t => t.def).ToDictionary(g => g.Key, g => g.Sum(t => t.stackCount));
        var before = FishByDef();
        int fishBefore = before.Values.Sum(), rawBefore = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);
        bool tripSeen = false;
        var trip = Wait.Until(() => tripSeen && diver.jobs.curDriver is not JobDriver_DiveTrip && FishByDef().Values.Sum() > fishBefore,
            TripTicks, Kit.All(Kit.KeepRested(diver), () => tripSeen |= diver.jobs.curDriver is JobDriver_DiveTrip));
        trip.While(() => diver.Dead || diver.Downed ? $"the diver was {(diver.Dead ? "killed" : "downed")}" : null);
        yield return trip;

        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        bool cutShort = diver.jobs.curDriver is JobDriver_DiveTrip;
        if (cutShort) diver.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority to 0 after the lake trip" + (cutShort ? " and ended a second trip that had just started" : ""));

        var after = FishByDef();
        var newSpecies = after.Where(kv => kv.Value > (before.TryGetValue(kv.Key, out int b) ? b : 0)).Select(kv => kv.Key).ToList();
        int fishCaught = after.Values.Sum() - fishBefore;
        int rawCaught = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish) - rawBefore;
        var newStacks = map.listerThings.AllThings.Where(t => t.Spawned && newSpecies.Contains(t.def)).ToList();
        bool allFromLake = newSpecies.Count > 0 && newSpecies.All(species.Contains);
        bool allFreshwater = newSpecies.All(d => map.Biome.fishTypes?.freshwater_Common?.Any(f => f.fishDef == d) == true ||
                                                 map.Biome.fishTypes?.freshwater_Uncommon?.Any(f => f.fishDef == d) == true);
        bool ashore = newStacks.All(t => !t.Position.GetTerrain(map).IsWater);
        bool anyForbidden = newStacks.Any(t => t.IsForbidden(Faction.OfPlayer));
        ctx.Begin(id).Subject(diver)
            .Expect("tripEnded", true).Expect("fishCaught", ">= 1").Expect("rawFishCaught", 0).Expect("speciesFromThisLake", true)
            .Expect("speciesInBiomeFreshwaterList", true).Expect("ashore", true).Expect("forbidden", false)
            .Observe("tripEnded", !trip.TimedOut).Observe("fishCaught", fishCaught).Observe("rawFishCaught", rawCaught)
            .Observe("newSpecies", string.Join(", ", newSpecies.Select(d => d.defName))).Observe("lakeSpecies", string.Join(", ", species.Select(d => d.defName)))
            .Observe("speciesFromThisLake", allFromLake).Observe("speciesInBiomeFreshwaterList", allFreshwater)
            .Observe("ashore", ashore).Observe("forbidden", anyForbidden)
            .Check(!trip.TimedOut && fishCaught >= 1 && rawCaught == 0 && allFromLake && allFreshwater && ashore && !anyForbidden,
                "the lake catch brought ashore was not this lake's Odyssey freshwater fish");
    }

    // Fish-balance ticket 08 (ADR 0015): with management on, Odyssey's population keeps pace with our hourly regrowth. Logistic
    // regrowth peaks at Odyssey's flat 2.5% a day at half full, so at the base numbers Odyssey keeps up on its own; a gill rot
    // whose factor the developer sets to a small positive rate makes Odyssey regrow slower than ours at half full. Then, from
    // both at half for some hours: with management on Odyssey's fraction follows ours (never past it by more than its own
    // hour's regrowth) and the dive reads about our fraction; with management off Odyssey gets only its own slow regrowth and
    // the dive reads its lower fraction. Runs on the lake strip after the lake cases (one freshwater body with species).
    private static IEnumerable<Wait> KeepPaceCase(BatchContext ctx, List<IntVec3> water, Zone_Spearfishing zone)
    {
        const string id = "spearfishing.odyssey-keeps-pace-with-regrowth";
        const int Hours = 8;
        const float SlowRotFactor = 0.005f;
        var map = ctx.Map;
        IntVec3 cell = water[water.Count / 2];
        var body = map.waterBodyTracker.WaterBodyAt(cell);
        var fishStock = MapComponent_FishStock.Of(map);
        int ours = fishStock.BodyAt(cell);
        var rotDef = DefDatabase<GameConditionDef>.GetNamedSilentFail("GillRot");
        if (!Kit.Require(ctx, id,
                (body != null && (body.CommonFish.Any() || body.UncommonFish.Any()) && body.MaxPopulation > 0f, "the strip is an Odyssey water body with fish species"),
                (ours >= 0 && zone != null, "the strip is our fishing water under the zone"),
                (SpearfishingMod.Settings != null, "the mod settings are loaded"),
                (rotDef != null, "Odyssey's GillRot condition exists")))
            yield break;

        float max = body.MaxPopulation, populationBefore = body.Population, oursBefore = fishStock.Stock.StockFraction(ours);
        bool settingBefore = SpearfishingMod.Settings.fishStockManagement;
        var rot = (GameCondition_GillRot)GameConditionMaker.MakeCondition(rotDef, GenDate.TicksPerDay * 2);
        map.gameConditionManager.RegisterCondition(rot);
        rot.fishPopulationOffsetFactorPerDay = SlowRotFactor;
        float odysseyHourly = OdysseyFish.OdysseyRegrowthShareThisHour(map);
        float ourHourly = FishStockRules.FlatRegrowthShare / FishStockRules.HoursPerDay;
        ctx.Setup($"Developer started a gill rot and set its fish population factor to {SlowRotFactor} a day, so Odyssey regrows " +
                  $"{odysseyHourly:0.00000} of its maximum an hour against our {ourHourly:0.00000} at half full");
        if (!Kit.Require(ctx, id, (odysseyHourly < ourHourly - 0.0005f, "the gill rot applies on this map and slows Odyssey's regrowth below ours")))
        {
            rot.End();
            yield break;
        }

        float OdysseyFraction() => body.Population / max;
        float OurFraction() => fishStock.Stock.StockFraction(ours);
        void BothAtHalf()
        {
            fishStock.Stock.SetStockFraction(ours, 0.5f);
            body.Population = 0.5f * max;
        }

        SpearfishingMod.Settings.fishStockManagement = true;
        BothAtHalf();
        ctx.Setup($"Developer turned fish stock management on and set our stock and Odyssey's population to half, then waited {Hours} hours");
        float aboveOurs = float.MinValue;
        yield return Wait.Ticks(Hours * GenDate.TicksPerHour, () => aboveOurs = Mathf.Max(aboveOurs, OdysseyFraction() - OurFraction()));
        float onOurs = OurFraction(), onOdyssey = OdysseyFraction(), onDive = OdysseyFish.DiveStockFraction(map, cell);
        float onOwnOnly = 0.5f + Hours * Mathf.Max(0f, odysseyHourly);

        SpearfishingMod.Settings.fishStockManagement = false;
        BothAtHalf();
        ctx.Setup($"Developer turned fish stock management off, set both back to half and waited {Hours} hours");
        yield return Wait.Ticks(Hours * GenDate.TicksPerHour);
        float offOurs = OurFraction(), offOdyssey = OdysseyFraction(), offDive = OdysseyFish.DiveStockFraction(map, cell);

        rot.End();
        SpearfishingMod.Settings.fishStockManagement = settingBefore;
        fishStock.Stock.SetStockFraction(ours, oursBefore);
        body.Population = populationBefore;
        ctx.Setup($"Developer ended the gill rot, set fish stock management back to {settingBefore} and restored our stock and Odyssey's population");

        // Our tick and Odyssey's fall at different points in the hour, so each side can be up to one hour's regrowth ahead.
        float slack = ourHourly + 0.0005f;
        bool onTracks = Mathf.Abs(onOurs - onOdyssey) <= slack && onOdyssey > onOwnOnly + 2f * ourHourly;
        bool neverPast = aboveOurs <= Mathf.Max(0f, odysseyHourly) + 0.0001f;
        bool onDiveOurs = Mathf.Abs(onDive - Mathf.Min(onOurs, onOdyssey)) < 0.0001f && onDive >= onOurs - slack;
        bool offLags = offOdyssey < offOurs - 2f * ourHourly && Mathf.Abs(offOdyssey - (0.5f + Hours * Mathf.Max(0f, odysseyHourly))) <= Mathf.Max(0f, odysseyHourly) + 0.0005f;
        bool offDiveOdyssey = Mathf.Abs(offDive - offOdyssey) < 0.0001f;
        ctx.Begin(id)
            .Expect("managementOn.odysseyFraction", $"our fraction within {slack:0.0000}, above its own regrowth alone ({onOwnOnly:0.0000})")
            .Expect("managementOn.odysseyMostAboveOurs", $"<= {Mathf.Max(0f, odysseyHourly):0.00000} (its own hour's regrowth)")
            .Expect("managementOn.diveFraction", $"about our fraction")
            .Expect("managementOff.odysseyFraction", $"its own regrowth alone, below ours")
            .Expect("managementOff.diveFraction", "Odyssey's fraction")
            .Observe("odysseyHourlyShare", odysseyHourly).Observe("ourHourlyShareAtHalf", ourHourly).Observe("hours", Hours)
            .Observe("managementOn.ourFraction", onOurs).Observe("managementOn.odysseyFraction", onOdyssey)
            .Observe("managementOn.odysseyMostAboveOurs", aboveOurs).Observe("managementOn.diveFraction", onDive)
            .Observe("managementOff.ourFraction", offOurs).Observe("managementOff.odysseyFraction", offOdyssey).Observe("managementOff.diveFraction", offDive)
            .Check(onTracks && neverPast && onDiveOurs && offLags && offDiveOdyssey,
                "Odyssey's population did not keep pace with our regrowth with management on, or did with it off");
    }

    // Threat events ticket 03 (spec story 25): invasive predators' regrowth cut reaches Odyssey through the keep-pace rule, and
    // Odyssey's line fishing does not cull them. On the lake strip with a slow gill rot as in KeepPaceCase, both at half and the
    // count at its maximum (a 50% cut): over some hours our fraction gains half of its uncut regrowth and Odyssey's follows it.
    // A line catch then leaves the count alone.
    private const string PredatorKeepPaceId = "spearfishing.odyssey-keeps-pace-with-predator-cut";

    private static IEnumerable<Wait> PredatorKeepPaceCase(BatchContext ctx, List<IntVec3> water, Zone_Spearfishing zone)
    {
        const int Hours = 8;
        const float SlowRotFactor = 0.005f;
        var map = ctx.Map;
        IntVec3 cell = water[water.Count / 2];
        var body = map.waterBodyTracker.WaterBodyAt(cell);
        var fishStock = MapComponent_FishStock.Of(map);
        var model = fishStock.Stock;
        int ours = fishStock.BodyAt(cell);
        var rotDef = DefDatabase<GameConditionDef>.GetNamedSilentFail("GillRot");
        if (!Kit.Require(ctx, PredatorKeepPaceId,
                (body != null && body.MaxPopulation > 0f, "the strip is an Odyssey water body with fish"),
                (ours >= 0 && zone != null, "the strip is our fishing water under the zone"),
                (SpearfishingMod.Settings != null, "the mod settings are loaded"),
                (rotDef != null, "Odyssey's GillRot condition exists")))
            yield break;

        float max = body.MaxPopulation, populationBefore = body.Population, oursBefore = model.StockFraction(ours);
        bool managementBefore = SpearfishingMod.Settings.fishStockManagement, predatorsBefore = SpearfishingMod.Settings.invasivePredatorEvents;
        ManagementGate.Set(true);
        ThreatEvents.Set(ThreatKind.InvasivePredators, true);
        var rot = (GameCondition_GillRot)GameConditionMaker.MakeCondition(rotDef, GenDate.TicksPerDay * 2);
        map.gameConditionManager.RegisterCondition(rot);
        rot.fishPopulationOffsetFactorPerDay = SlowRotFactor;
        model.SetStockFraction(ours, 0.5f);
        body.Population = 0.5f * max;
        float uncutHourly = model.RegrowthPerDay(ours, FishStockManagement.Rule) / model.Capacity(ours) / FishStockRules.HoursPerDay;
        bool started = ThreatEvents.Of(map).Start(ThreatKind.InvasivePredators, cell) != null;
        float predatorMax = model.PredatorMaximum;
        model.SetPredators(map.cellIndices.CellToIndex(cell), predatorMax, predatorMax);
        float cutHourly = model.RegrowthPerDay(ours, FishStockManagement.Rule) / model.Capacity(ours) / FishStockRules.HoursPerDay;
        float odysseyHourly = OdysseyFish.OdysseyRegrowthShareThisHour(map);
        ctx.Setup($"Developer turned management and predator events on, started a gill rot at {SlowRotFactor} a day (Odyssey regrows {odysseyHourly:0.00000} " +
                  $"of its maximum an hour), set both to half, started predators in the strip (started {started}) at {predatorMax} of {predatorMax}, and waited {Hours} hours");
        yield return Wait.Ticks(Hours * GenDate.TicksPerHour);
        float ourGain = model.StockFraction(ours) - 0.5f, odysseyGain = body.Population / max - 0.5f;

        // A line catch through Odyssey's own call leaves the count alone.
        float countBeforeLine = model.PredatorCount;
        map.waterBodyTracker.Notify_Fished(cell, 1f);
        float countAfterLine = model.PredatorCount;

        ThreatEvents.Of(map).End(ThreatKind.InvasivePredators);
        rot.End();
        ManagementGate.Set(managementBefore);
        ThreatEvents.Set(ThreatKind.InvasivePredators, predatorsBefore);
        model.SetStockFraction(ours, oursBefore);
        body.Population = populationBefore;
        ctx.Setup("Developer ended the outbreak and the gill rot, restored both switches, our stock and Odyssey's population");

        // Each side can be up to one hour's regrowth ahead of the other, as in KeepPaceCase.
        float slack = cutHourly + Mathf.Max(0f, odysseyHourly) + 0.0005f;
        ctx.Begin(PredatorKeepPaceId)
            .Expect("cutHourly", $"half of {uncutHourly:0.00000}").Expect("ourGain", $"about {Hours} x {cutHourly:0.00000}")
            .Expect("odysseyGain", $"our gain within {slack:0.0000}, below the uncut {Hours * uncutHourly:0.0000}").Expect("lineCatchCull", "count unchanged")
            .Observe("started", started).Observe("uncutHourly", uncutHourly).Observe("cutHourly", cutHourly).Observe("odysseyOwnHourly", odysseyHourly)
            .Observe("ourGain", ourGain).Observe("odysseyGain", odysseyGain).Observe("lineCatchCull", $"{countBeforeLine} -> {countAfterLine}")
            .Check(started && Mathf.Abs(cutHourly - 0.5f * uncutHourly) < 0.000001f && Mathf.Abs(ourGain - Hours * cutHourly) <= slack &&
                   Mathf.Abs(odysseyGain - ourGain) <= slack && odysseyGain < Hours * uncutHourly - slack && countAfterLine == countBeforeLine,
                "the predators' regrowth cut did not reach Odyssey's population through the keep-pace rule, or a line catch culled predators");
    }

    // The work type is plain XML that no patch touches, so with Odyssey it must read exactly as it does without: its own
    // defName, Melee and Shooting (not Odyssey's Animals), our spearfishing giver among only our own givers (fish recovery added
    // restoring sea floor), none of Odyssey's, and separate from Odyssey's Fishing work.
    private static void WorkTypeCase(BatchContext ctx)
    {
        var work = SpearfishingDefOf.Spearfishing;
        var skills = work.relevantSkills.Select(s => s.defName).ToList();
        var givers = work.workGiversByPriority.Select(g => g.defName).ToList();
        var odysseyFishing = DefDatabase<WorkTypeDef>.GetNamedSilentFail("Fishing");
        bool hasSpearfish = givers.Contains("Spearfishing_Spearfish");
        var foreign = givers.Where(g => !g.StartsWith("Spearfishing_")).ToList();
        var odysseyGivers = work.workGiversByPriority.Where(g => g.modContentPack?.PackageId == "ludeon.rimworld.odyssey").Select(g => g.defName).ToList();
        ctx.Begin("spearfishing.work-type-same-with-odyssey")
            .Expect("skills", "Melee, Shooting").Expect("hasSpearfishGiver", true).Expect("giversNotOurs", "none").Expect("odysseyGivers", "none").Expect("naturalPriority", 940)
            .Expect("separateFromOdysseyFishing", true)
            .Observe("odysseyActive", ModsConfig.OdysseyActive).Observe("skills", string.Join(", ", skills))
            .Observe("givers", string.Join(", ", givers)).Observe("hasSpearfishGiver", hasSpearfish)
            .Observe("giversNotOurs", foreign.Count == 0 ? "none" : string.Join(", ", foreign))
            .Observe("odysseyGivers", odysseyGivers.Count == 0 ? "none" : string.Join(", ", odysseyGivers)).Observe("naturalPriority", work.naturalPriority)
            .Observe("odysseyFishingWorkType", odysseyFishing?.defName ?? "none")
            .Observe("separateFromOdysseyFishing", odysseyFishing != work)
            .Check(skills.SequenceEqual(new[] { "Melee", "Shooting" }) && hasSpearfish && foreign.Count == 0 && odysseyGivers.Count == 0 &&
                   work.naturalPriority == 940 && odysseyFishing != work,
                "the Spearfishing work type differs with Odyssey active");
    }
}
