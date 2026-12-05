using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: carried dive gear (the user, 2026-12-01; GLOSSARY "Carried dive gear", Source/Gear/DiveKit.cs).
// - A colonist handed a spearfishing trip puts on the dive gear in their inventory and equips a carried spear; the clothes and
//   weapon this displaces go into the inventory, and the gear is forced so an outfit policy can't strip it.
// - Once on dry land and off the trip they change back: own clothes and weapon on, gear in the inventory. A catch carried from
//   a trip that ended at sea is left on the ground there, and the rest of the inventory is not flagged for unloading.
// - With "Spearfishers fetch dive gear" on, a colonist on Spearfishing work with no spear and no gear collects a spear and each
//   missing piece from storage, one a job, then goes on the trip in them, whatever their outfit policy says. With it off, a
//   colonist without a spear is skipped. A worker with no available spear leaves the apparel for a worker who can fish.
// - Who changed, and what they stowed, survives save and load, so they still change back afterwards.
// - A colonist handed a snorkeling trip changes into carried dive gear too, but never touches a carried spear. If they
//   change and then find the sea too cold even in the gear, they change back and retry when the water warms.
//
// Mechanical setup: a strip of WaterOceanDeep beside land, all of it zoned, and a stockpile on the land's outer column. The
// diver's trip is ended at sea by drafting, with two fish put in the inventory through SpearfishingUtility.CarryCatch (what a
// trip that ends at sea calls), so the catch drop does not depend on a catch roll. For the reload the diver is ordered back
// into deep water, drafted, and changed in through DiveKit.ChangeIn directly. The fetch setting is restored when the segment
// ends.
public class DiveKitBatch : Batch
{
    private const int Land = 4, Width = 16, Height = 10;
    private const string ChangeIn = "spearfishing.kit-changes-in-for-trip", ChangeBack = "spearfishing.kit-changes-back-ashore",
        Fetch = "spearfishing.kit-fetched-from-storage", Snorkel = "spearfishing.kit-snorkeler-changes-without-spear",
        Reload = "spearfishing.kit-survives-reload";

    public override string Id => "spearfishing-dive-kit";
    public override int SegmentCount => 2;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase(ChangeIn, Levels.PlayerWorkflow),
        new PlannedCase(ChangeBack, Levels.PlayerWorkflow),
        new PlannedCase(Fetch, Levels.PlayerWorkflow),
        new PlannedCase(Snorkel, Levels.Mechanical),
        new PlannedCase(Reload, Levels.Mechanical),
    };

    private static ThingWithComps Make(string def)
    {
        var d = Kit.Def(def);
        var thing = (ThingWithComps)ThingMaker.MakeThing(d, d.MadeFromStuff ? GenStuff.DefaultStuffFor(d) : null);
        thing.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        return thing;
    }

    private static bool Wears(Pawn pawn, Thing thing) => thing is Apparel a && pawn.apparel.WornApparel.Contains(a);
    private static bool Carries(Pawn pawn, Thing thing) => pawn.inventory.innerContainer.Contains(thing);
    private static bool OnTrip(Pawn pawn) => pawn.jobs.curDriver is JobDriver_Spearfish;
    private static string Worn(Pawn pawn) => string.Join(", ", pawn.apparel.WornApparel.Select(a => a.def.defName));
    private static string Carried(Pawn pawn) => string.Join(", ", pawn.inventory.innerContainer.Select(t => $"{t.def.defName} x{t.stackCount}"));

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        if (index == 1)
        {
            foreach (var wait in Reloaded(ctx)) yield return wait;
            yield break;
        }

        var map = ctx.Map;
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        var land = area.Cells.Where(c => c.x - area.minX < Land).ToList();
        var sea = area.Cells.Where(c => c.x - area.minX >= Land).ToList();
        foreach (var c in sea) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(sea);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        var stockpile = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(stockpile);
        var shelf = land.Where(c => c.x == area.minX).ToList();
        foreach (var c in shelf) stockpile.AddCell(c);
        ctx.Setup($"Developer painted {sea.Count} cells of WaterOceanDeep in {area} beside {land.Count} land cells, zoned the sea " +
                  $"({zone?.Cells.Count ?? 0} cells) and made a {stockpile.Cells.Count}-cell stockpile on the land's outer column");

        bool fetchWas = SpearfishingMod.Settings.fetchDiveGear;
        try
        {
            SpearfishingMod.Settings.fetchDiveGear = false;
            ctx.Setup("Developer turned 'Spearfishers fetch dive gear' off");

            var diver = Kit.Worker(ctx, land.First(c => c.x == area.minX + 2 && c.z == area.minZ + 2), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
            diver.apparel.DestroyAll();
            diver.equipment.DestroyAllEquipment();
            diver.inventory.DestroyAll();
            Apparel shirt = (Apparel)Make("Apparel_BasicShirt"), pants = (Apparel)Make("Apparel_Pants");
            diver.apparel.Wear(shirt, dropReplacedApparel: false);
            diver.apparel.Wear(pants, dropReplacedApparel: false);
            diver.outfits.forcedHandler.SetForced(shirt, true);
            var knife = Make("MeleeWeapon_Knife");
            diver.equipment.AddEquipment(knife);
            Apparel wetsuit = (Apparel)Make("Spearfishing_BasicWetsuit"), fins = (Apparel)Make("Spearfishing_WoodenFins"), mask = (Apparel)Make("Spearfishing_GlassMask");
            var spear = Make("Spearfishing_PoleSpear");
            foreach (var thing in new Thing[] { wetsuit, fins, mask, spear }) diver.inventory.innerContainer.TryAdd(thing);
            ctx.Setup($"Developer dressed {diver.LabelShort} in a shirt and pants with a knife in hand, and put a basic wetsuit, wooden fins, a glass mask " +
                      "and a pole spear in their inventory");

            var giver = (WorkGiver_Spearfish)DefDatabase<WorkGiverDef>.GetNamed("Spearfishing_Spearfish").Worker;
            if (!Kit.Require(ctx, ChangeIn,
                    (zone != null && zone.WorthADive, "the zone is worth a dive"),
                    (WavesBridge.SwimmingOn, "Waves swimming is on"),
                    (SpearfishingUtility.Spear(diver) == null && DiveKit.PackedSpear(diver) == spear, "the diver's only spear is in the inventory"),
                    (Wears(diver, shirt) && Wears(diver, pants) && Carries(diver, wetsuit) && Carries(diver, fins) && Carries(diver, mask),
                        "the diver wears the shirt and pants and carries the dive gear"),
                    (!giver.ShouldSkip(diver), "the work giver does not skip a diver whose spear is in the inventory")))
            {
                Kit.SkipRemaining(ctx, this, "the setup failed", CoverageReasons.Blocked);
                yield break;
            }

            var keepDiver = Kit.KeepRested(diver);
            var started = Wait.Until(() => OnTrip(diver), 2500, keepDiver);
            yield return started;
            var c1 = ctx.Begin(ChangeIn).Subject(diver);
            c1.Note($"worn: {Worn(diver)}; carried: {Carried(diver)}; in hand: {diver.equipment.Primary?.def.defName ?? "nothing"}");
            c1.Step(!started.TimedOut, "the diver set out on a spearfishing trip");
            c1.Step(Wears(diver, wetsuit) && Wears(diver, fins) && Wears(diver, mask), "the wetsuit, fins and mask from the inventory are worn");
            c1.Step(SpearfishingUtility.Spear(diver) == spear, "the pole spear from the inventory is in hand");
            c1.Step(Carries(diver, shirt) && Carries(diver, pants), "the shirt and pants the wetsuit displaced are in the inventory");
            c1.Step(Carries(diver, knife), "the knife is in the inventory");
            c1.Step(diver.outfits.forcedHandler.IsForced(wetsuit) && diver.outfits.forcedHandler.IsForced(fins), "the dive gear is marked forced");
            c1.Step(DiveKit.RecordOf(diver) is { } r && r.stowed.Count == 3 && r.worn.Count == 3 && r.spear == spear, "the change is recorded: three things stowed, three put on, and the spear");
            c1.Conclude();
            if (started.TimedOut)
            {
                Kit.SkipRemaining(ctx, this, "the diver never set out", CoverageReasons.Blocked);
                yield break;
            }

            // Ended at sea by drafting, with a catch in the inventory as a trip that ends at sea leaves it.
            var inWater = Wait.Until(() => OnTrip(diver) && diver.Position.GetTerrain(map).IsWater, 3000, keepDiver);
            yield return inWater;
            IntVec3 water = diver.Position;
            diver.drafter.Drafted = true;
            SpearfishingUtility.CarryCatch(diver, 2, water);
            int fishHeld = StringerDraw.HeldOf(diver, SpearfishingDefOf.Spearfishing_RawFish);
            bool unloadAtSea = diver.inventory.UnloadEverything, stillInGear = Wears(diver, wetsuit) && DiveKit.RecordOf(diver) != null;
            int fishOnGroundBefore = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);
            IntVec3 ashore = land.First(c => c.x == area.minX + 2 && c.z == area.minZ + 6);
            diver.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, ashore), JobTag.Misc);
            ctx.Setup($"Developer drafted {diver.LabelShort} in the water at {water}, put a 2-fish catch in their inventory as a trip ending at sea does, and ordered them to {ashore}");
            var back = Wait.Until(() => DiveKit.RecordOf(diver) == null, 3000, keepDiver);
            yield return back;
            int fishOnGround = map.listerThings.ThingsOfDef(SpearfishingDefOf.Spearfishing_RawFish).Where(t => !t.IsForbidden(Faction.OfPlayer)).Sum(t => t.stackCount);
            var c2 = ctx.Begin(ChangeBack).Subject(diver);
            c2.Note($"worn: {Worn(diver)}; carried: {Carried(diver)}; in hand: {diver.equipment.Primary?.def.defName ?? "nothing"}; at {diver.Position}");
            c2.Note($"fish in the inventory at sea: {fishHeld}; unforbidden fish on the ground before: {fishOnGroundBefore}, after: {fishOnGround}");
            c2.Step(!inWater.TimedOut && stillInGear, "drafted in the water, the diver keeps the dive gear on");
            c2.Step(fishHeld >= 2 && !unloadAtSea, "the catch is in the inventory, and the inventory is not flagged for unloading");
            c2.Step(!back.TimedOut && SpearfishingUtility.IsDryLand(map, diver.Position), "on dry land the diver changed back");
            c2.Step(Wears(diver, shirt) && Wears(diver, pants), "the shirt and pants are worn again");
            c2.Step(diver.outfits.forcedHandler.IsForced(shirt) && !diver.outfits.forcedHandler.IsForced(pants), "only the manually forced shirt is marked forced again");
            c2.Step(diver.equipment.Primary == knife, "the knife is back in hand");
            c2.Step(Carries(diver, wetsuit) && Carries(diver, fins) && Carries(diver, mask) && Carries(diver, spear), "the wetsuit, fins, mask and spear are back in the inventory");
            c2.Step(StringerDraw.HeldOf(diver, SpearfishingDefOf.Spearfishing_RawFish) == 0 && fishOnGround >= fishHeld, "the catch was left on the ground, unforbidden");
            c2.Step(!diver.inventory.UnloadEverything, "the inventory is still not flagged for unloading");
            c2.Conclude();

            // For the reload: back into deep water, still drafted, and changed in where dry land can't change them back.
            IntVec3 deep = sea.First(c => c.x == area.minX + Land + 2 && c.z == area.minZ + 6);
            diver.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, deep), JobTag.Misc);
            var wading = Wait.Until(() => diver.Position == deep, 3000, keepDiver);
            yield return wading;
            bool changedAtSea = DiveKit.ChangeIn(diver, withSpear: true);
            ctx.Setup($"Developer ordered {diver.LabelShort}, still drafted, to deep water at {deep} (arrived: {!wading.TimedOut}) and changed them into their carried gear there: {changedAtSea}");

            IntVec3 spare = land.First(c => c.x == area.minX + 2 && c.z == area.maxZ - 1);
            foreach (var wait in Fetched(ctx, giver, shelf, spare, keepDiver)) yield return wait;
            foreach (var wait in Snorkeled(ctx, spare, keepDiver)) yield return wait;

            var record = DiveKit.RecordOf(diver);
            ctx.Remember("diver", diver.ThingID);
            ctx.Remember("changedAtSea", (changedAtSea && record != null && Wears(diver, wetsuit) && diver.Position == deep).ToString());
            ctx.Remember("stowed", (record?.stowed.Count ?? -1).ToString());
            ctx.Remember("ashore", $"{ashore.x},{ashore.z}");
        }
        finally
        {
            SpearfishingMod.Settings.fetchDiveGear = fetchWas;
        }
        yield return Wait.Reload();
    }

    // A second colonist with nothing: no spear, no gear, and an outfit policy that allows no apparel at all.
    private IEnumerable<Wait> Fetched(BatchContext ctx, WorkGiver_Spearfish giver, List<IntVec3> shelf, IntVec3 at, System.Action keepDiver)
    {
        var map = ctx.Map;
        var stored = new[] { "Spearfishing_PoleSpear", "Spearfishing_BasicWetsuit", "Spearfishing_WoodenFins", "Spearfishing_GlassMask" }.Select(Make).ToList();
        for (int i = 0; i < stored.Count; i++)
        {
            GenSpawn.Spawn(stored[i], shelf[i], map);
            stored[i].SetForbidden(false, warnOnFail: false);
        }
        var fetcher = Kit.Worker(ctx, at, SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        fetcher.apparel.DestroyAll();
        fetcher.equipment.DestroyAllEquipment();
        fetcher.inventory.DestroyAll();
        var nothing = Current.Game.outfitDatabase.MakeNewOutfit();
        nothing.filter.SetDisallowAll();
        fetcher.outfits.CurrentApparelPolicy = nothing;
        ctx.Setup($"Developer stored a pole spear, basic wetsuit, wooden fins and glass mask in the stockpile (in storage: {stored.Count(t => t.IsInAnyStorage())} of 4) and " +
                  $"spawned {fetcher.LabelShort} with no apparel, weapon or inventory and an outfit policy that allows no apparel");

        bool skippedWhileOff = giver.ShouldSkip(fetcher);
        SpearfishingMod.Settings.fetchDiveGear = true;
        ctx.Setup("Developer turned 'Spearfishers fetch dive gear' on");
        bool offeredWhileOn = !giver.ShouldSkip(fetcher);
        // Check the contested stockpile before the ordinary fetch loop claims its contents.
        stored[0].SetForbidden(true, warnOnFail: false);
        Job withoutSpear = giver.NonScanJob(fetcher);
        var armed = Kit.Worker(ctx, at, SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        armed.apparel.DestroyAll();
        armed.equipment.DestroyAllEquipment();
        armed.inventory.DestroyAll();
        armed.equipment.AddEquipment(Make("Spearfishing_PoleSpear"));
        Job withSpear = giver.NonScanJob(armed);
        armed.Destroy();
        stored[0].SetForbidden(false, warnOnFail: false);
        var takes = new HashSet<int>();
        var keep = Kit.All(keepDiver, Kit.KeepRested(fetcher), () =>
        {
            if (fetcher.CurJobDef == JobDefOf.TakeCountToInventory) takes.Add(fetcher.CurJob.loadID);
        });
        var trip = Wait.Until(() => OnTrip(fetcher), 6000, keep);
        yield return trip;
        var c = ctx.Begin(Fetch).Subject(fetcher);
        c.Note($"worn: {Worn(fetcher)}; carried: {Carried(fetcher)}; in hand: {fetcher.equipment.Primary?.def.defName ?? "nothing"}; fetch jobs seen: {takes.Count}");
        c.Step(stored.Count == 4, "four pieces were stored");
        c.Step(skippedWhileOff, "with the setting off, a colonist without a spear is skipped");
        c.Step(offeredWhileOn, "with the setting on, they are not skipped");
        c.Step(withoutSpear == null && withSpear?.def == JobDefOf.TakeCountToInventory && withSpear.targetA.Thing == stored[1],
            "the unarmed worker leaves the stored wetsuit for the worker who already has a spear");
        c.Step(takes.Count == 4, "they carried the four pieces to their inventory, one a job");
        c.Step(!trip.TimedOut, "they set out on a spearfishing trip");
        c.Step(SpearfishingUtility.Spear(fetcher) == stored[0], "the stored spear is in hand");
        c.Step(stored.Skip(1).All(t => Wears(fetcher, t)), "the stored wetsuit, fins and mask are worn, though the outfit policy allows none");
        c.Step(stored.All(t => !t.Spawned), "nothing is left in the stockpile");
        c.Conclude();
        // Off the map, so the reload segment has only the diver to follow.
        fetcher.Destroy();
    }

    // A third colonist with no work, handed a snorkeling trip by the recreation giver itself. Waves' developer test temperature
    // then pins the sea below what even the wetsuit allows; it is always cleared again.
    private IEnumerable<Wait> Snorkeled(BatchContext ctx, IntVec3 at, System.Action keepDiver)
    {
        var map = ctx.Map;
        var pawn = Kit.Worker(ctx, at, SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        pawn.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        // Recreation time and a low need, or the snorkeler turns for home as the trip starts.
        for (int h = 0; h < 24; h++) pawn.timetable.SetAssignment(h, TimeAssignmentDefOf.Joy);
        pawn.needs.joy.CurLevel = 0.3f;
        pawn.apparel.DestroyAll();
        pawn.equipment.DestroyAllEquipment();
        pawn.inventory.DestroyAll();
        Apparel shirt = (Apparel)Make("Apparel_BasicShirt"), pants = (Apparel)Make("Apparel_Pants");
        pawn.apparel.Wear(shirt, dropReplacedApparel: false);
        pawn.apparel.Wear(pants, dropReplacedApparel: false);
        var knife = Make("MeleeWeapon_Knife");
        pawn.equipment.AddEquipment(knife);
        Apparel wetsuit = (Apparel)Make("Spearfishing_BasicWetsuit"), snorkel = (Apparel)Make("Spearfishing_Snorkel"), mask = (Apparel)Make("Spearfishing_GlassMask");
        var spear = Make("Spearfishing_PoleSpear");
        foreach (var thing in new Thing[] { wetsuit, snorkel, mask, spear }) pawn.inventory.innerContainer.TryAdd(thing);
        ctx.Setup($"Developer turned {pawn.LabelShort}'s Spearfishing work off, dressed them in a shirt and pants with a knife in hand, and put a basic wetsuit, " +
                  "snorkel, glass mask and pole spear in their inventory");
        bool Geared() => Wears(pawn, wetsuit) && Wears(pawn, snorkel) && Wears(pawn, mask);
        bool Plain() => Wears(pawn, shirt) && Wears(pawn, pants) && Carries(pawn, wetsuit) && Carries(pawn, snorkel) && Carries(pawn, mask);
        string State() => $"worn: {Worn(pawn)}; carried: {Carried(pawn)}; in hand: {pawn.equipment.Primary?.def.defName ?? "nothing"}";

        var giver = DefDatabase<JoyGiverDef>.GetNamed("Spearfishing_Snorkeling").Worker;
        var c = ctx.Begin(Snorkel).Subject(pawn);
        Job job = giver.TryGiveJob(pawn);
        c.Note("offered a snorkeling trip: " + State());
        if (!c.Step(job != null && job.def == SnorkelDefOf.Spearfishing_Snorkeling, "the recreation giver offers a snorkeling trip"))
        {
            c.Conclude();
            pawn.Destroy();
            yield break;
        }
        c.Step(Geared(), "the wetsuit, snorkel and mask from the inventory are worn");
        c.Step(Carries(pawn, shirt) && Carries(pawn, pants), "the shirt and pants are in the inventory");
        c.Step(pawn.equipment.Primary == knife && Carries(pawn, spear), "the knife stays in hand and the spear in the inventory");
        pawn.jobs.StartJob(job, JobCondition.InterruptForced);
        var keep = Kit.All(keepDiver, Kit.KeepRested(pawn));
        var swimming = Wait.Until(() => pawn.jobs.curDriver is JobDriver_Snorkel && pawn.Position.GetTerrain(map).IsWater, 3000, keep);
        yield return swimming;
        c.Step(!swimming.TimedOut && Geared(), "in the water on the trip, the gear is still worn");
        pawn.drafter.Drafted = true;
        pawn.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, at), JobTag.Misc);
        ctx.Setup($"Developer drafted {pawn.LabelShort} in the water and ordered them back to {at}");
        var back = Wait.Until(() => DiveKit.RecordOf(pawn) == null && pawn.Position == at, 3000, keep);
        yield return back;
        c.Note("back ashore: " + State());
        c.Step(!back.TimedOut && Plain() && pawn.equipment.Primary == knife && Carries(pawn, spear), "ashore the shirt and pants are worn again, the gear is carried and the knife is still in hand");

        var testTemperature = AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated
        if (c.Step(testTemperature != null, "Waves' developer test temperature was found"))
        {
            try
            {
                // Below the cold limit less the basic wetsuit's insulation and the safety margin.
                float insulation = wetsuit.def.equippedStatOffsets.GetStatOffsetFromList(DefDatabase<StatDef>.GetNamed("Waves_WaterInsulation")); // not translated
                float cold = WavesBridge.WaterColdLimit(pawn) - insulation - DiveRules.WaterColdMargin - 5f;
                testTemperature.SetValue(null, (float?)cold);
                ctx.Setup($"Developer set Waves' test temperature (the sea) to {cold:0.#} C, too cold even in the wetsuit");
                Job inCold = giver.TryGiveJob(pawn);
                c.Note("offered a trip in a sea too cold: " + State());
                c.Step(inCold == null, "no trip is offered in a sea too cold even for the wetsuit");
                c.Step(Plain() && DiveKit.RecordOf(pawn) == null, "the colonist is back in their own clothes at once");
                c.Step(DiveKit.WaitingToRetry(pawn, withSpear: false) && giver.TryGiveJob(pawn) == null && Plain(),
                    "the same cold snorkeling attempt waits without changing again");
                c.Step(!DiveKit.WaitingToRetry(pawn, withSpear: true), "a failed snorkeling attempt does not delay spearfishing");
                testTemperature.SetValue(null, null);
                ctx.Setup("Developer cleared Waves' test temperature");
                Job soonAfter = giver.TryGiveJob(pawn);
                c.Note("offered a trip again straight after, in a warm sea: " + State());
                c.Step(soonAfter != null && Geared(), "straight after, a trip in a warm sea is offered with the packed gear on");
            }
            finally
            {
                testTemperature.SetValue(null, null);
            }
        }
        c.Conclude();
        pawn.Destroy();
    }

    private IEnumerable<Wait> Reloaded(BatchContext ctx)
    {
        var map = ctx.Map;
        var diver = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.ThingID == ctx.Recall("diver"));
        var record = diver == null ? null : DiveKit.RecordOf(diver);
        string[] xz = (ctx.Recall("ashore") ?? "0,0").Split(',');
        var ashore = new IntVec3(int.Parse(xz[0]), 0, int.Parse(xz[1]));
        if (!Kit.Require(ctx, Reload,
                (ctx.Recall("changedAtSea") == bool.TrueString, "before the save the diver stood changed in deep water"),
                (diver != null, "the diver is on the map after the reload")))
            yield break;

        var c = ctx.Begin(Reload).Subject(diver);
        c.Note($"worn: {Worn(diver)}; carried: {Carried(diver)}; in hand: {diver.equipment.Primary?.def.defName ?? "nothing"}; drafted: {diver.Drafted}");
        bool loaded = c.Step(record != null, "the change is still recorded after the reload");
        c.Step(loaded && record.stowed.Count.ToString() == ctx.Recall("stowed") && record.stowed.All(t => Carries(diver, t)), "everything stowed is still in the inventory");
        c.Step(loaded && record.worn.Count > 0 && record.worn.All(t => Wears(diver, t)) && SpearfishingUtility.Spear(diver) == record.spear, "the dive gear is still worn and the spear in hand");
        var stowed = record?.stowed.ToList() ?? new List<Thing>();
        diver.drafter.Drafted = true;
        diver.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, ashore), JobTag.Misc);
        ctx.Setup($"Developer ordered {diver.LabelShort}, drafted, to dry land at {ashore}");
        var back = Wait.Until(() => DiveKit.RecordOf(diver) == null, 3000, Kit.KeepRested(diver));
        yield return back;
        c.Note($"then worn: {Worn(diver)}; carried: {Carried(diver)}; in hand: {diver.equipment.Primary?.def.defName ?? "nothing"}; at {diver.Position}");
        c.Step(!back.TimedOut && SpearfishingUtility.IsDryLand(map, diver.Position), "on dry land the diver changed back");
        c.Step(stowed.Count > 0 && stowed.All(t => Wears(diver, t) || diver.equipment.Primary == t), "the stowed clothes are worn and the stowed weapon in hand");
        c.Step(stowed.OfType<Apparel>().Any(a => a.def.defName == "Apparel_BasicShirt" && diver.outfits.forcedHandler.IsForced(a)),
            "the manually forced shirt is forced again after saving and reloading during the swap");
        c.Step(diver.apparel.WornApparel.All(a => !DiveKit.IsDiveGear(a.def)) && SpearfishingUtility.Spear(diver) == null, "no dive gear is worn and no spear is in hand");
        c.Conclude();
    }
}
