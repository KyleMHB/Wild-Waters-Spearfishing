using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: gear tiers ticket 11 (.scratch/gear-tiers/issues/11-shark-encounters.md), spec "Shark encounters" and
// stories 38 to 49, ADR 0002.
// - With the chance forced to 100%, a pole-spear diver in a deep-ocean zone meets a shark on the first dive (a forced
//   chance forces the first deep dive; in play the trip's seeded stringer count picks it, SharkEncounter.FishBeforeShark):
//   one bite (a Bite injury), the stringer emptied with nothing dropped or carried, the bite message, and the diver gets home alive.
//   The shark shadow and the bite ripple are drawn; nothing is drawn once the diver is ashore.
// - A band-speargun diver with Shooting 20 (drive-off chance 1) drives it off: no injury, the drive-off message, and the
//   catch comes ashore.
// - With the dive visuals off the bite still happens and no shark is drawn.
// - With the setting at 0 (the player's slider, no developer override) the trip rolls and no shark comes.
// - A diver in a shallow-ocean, lake or river zone, and a snorkeler in deep ocean, make no roll at all, with the chance
//   forced to 100%.
//
// Mechanical setup: one cleared area, 4 land columns on the west. Rows 0-25 of the water side are WaterOceanDeep with a
// WaterOceanShallow patch at least 12 cells from any land (Waves only lets pawns swim shallow ocean about 10 cells out). Row
// 26 is a steel wall across the water side; rows 27 and up stay land until the lake case paints them WaterDeep and the river
// case WaterMovingChestDeep. Waves' developer test temperature pins the water at 20 C, so cold is never an exit. Every other
// batch runs with the shark chance forced to 0 (ModHarness.MaintainSetup); this one sets SharkEncounter.ForcedChance itself.
// Each diver's starting clothes are taken off. The bite is vanilla damage with no armour penetration, so a shirt or parka
// could halve it into a Bruise or block it (ArmorUtility.ApplyArmor), and the bite case failed about 1 run in 6. Their health
// conditions are cleared too, so an old, frail pawn isn't downed by the bite.
// So the "loses their catch" check has a catch to lose before the forced first-dive bite, the developer puts 2 fish on the stringer
// as each watched trip swims out (by reflection: the stringer has no setter).
public class SharkBatch : Batch
{
    // Set while this batch runs, so the harness leaves the forced chance alone.
    public static bool Active;

    private const int Width = 40, Height = 36, Land = 4, OceanRows = 26;
    private const int StringerPreset = 2, TripTicks = 30000, DiveTicks = 12000;
    private const float WarmWater = 20f;

    public override string Id => "spearfishing-shark";
    // The default 75-cell map has no clear 40x36 rectangle near its centre.
    public override int MapSize => 125;
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.shark-bites-and-takes-catch", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.shark-driven-off-by-speargun", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.shark-visuals-off", Levels.Mechanical),
        new PlannedCase("spearfishing.shark-chance-zero", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.shark-never-in-shallow-ocean", Levels.Mechanical),
        new PlannedCase("spearfishing.shark-never-in-lake", Levels.Mechanical),
        new PlannedCase("spearfishing.shark-never-in-river", Levels.Mechanical),
        new PlannedCase("spearfishing.shark-never-while-snorkeling", Levels.Mechanical),
    };

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated
    private static readonly AccessTools.FieldRef<JobDriver_DiveTrip, int> Stringer = AccessTools.FieldRefAccess<JobDriver_DiveTrip, int>("stringer"); // not translated

    private static bool IsCatch(Thing t)
    {
        if (t.def == SpearfishingDefOf.Spearfishing_RawFish) return true;
        var fish = DefDatabase<ThingCategoryDef>.GetNamedSilentFail("Fish");
        return fish != null && t.def.thingCategories?.Contains(fish) == true;
    }

    // On the map and in pawns' inventories.
    private static int CatchOnMap(Map map) =>
        map.listerThings.AllThings.Where(t => t.Spawned && IsCatch(t)).Sum(t => t.stackCount) +
        map.mapPawns.AllPawnsSpawned.Sum(p => p.inventory?.innerContainer.Where(IsCatch).Sum(t => t.stackCount) ?? 0);

    private static bool OnDryLand(Pawn pawn) => pawn.Spawned && SpearfishingUtility.IsDryLand(pawn.Map, pawn.Position);

    private static int Messages(string key, Pawn pawn)
    {
        string text = ((string)key.Translate(pawn.Named("PAWN"))).CapitalizeFirst();
        return Find.Archive.ArchivablesListForReading.Count(a => a is Message m && m.text == text);
    }

    // A Bite injury, or a part the bite took off: 8 damage destroys an 8 HP finger or toe, which leaves a missing part instead.
    private static int BiteInjuries(Pawn pawn)
    {
        var bite = DefDatabase<HediffDef>.GetNamedSilentFail("Bite");
        return pawn.health.hediffSet.hediffs.Count(h => h.def == bite || (h is Hediff_MissingPart missing && missing.lastInjury == bite));
    }

    private static Zone_Spearfishing Zone(BatchContext ctx, IEnumerable<IntVec3> cells)
    {
        foreach (var z in ctx.Map.zoneManager.AllZones.OfType<Zone_Spearfishing>().ToList()) z.Delete();
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(cells);
        return ctx.Map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
    }

    private static Pawn Diver(BatchContext ctx, IntVec3 cell, ThingDef weapon, SkillDef skill)
    {
        var pawn = Kit.Worker(ctx, cell, SpearfishingDefOf.Spearfishing, skill);
        pawn.equipment.DestroyAllEquipment();
        pawn.inventory.DestroyAll();
        pawn.apparel?.DestroyAll();
        // A generated pawn can be old and frail: with Frail and a bad back, the 8-damage bite downed one (seed 3, 2026-11-22).
        pawn.health.RemoveAllHediffs();
        var spear = (ThingWithComps)ThingMaker.MakeThing(weapon);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        pawn.equipment.AddEquipment(spear);
        pawn.skills.GetSkill(skill).Level = 20;
        ctx.Setup($"Developer equipped {pawn.LabelShort} with a normal {weapon.label}, set {skill.label} to 20, emptied their inventory, took off their clothes so no armour softens a bite, and cleared their health conditions");
        return pawn;
    }

    private static void Retire(BatchContext ctx, Pawn pawn)
    {
        pawn.workSettings?.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        if (pawn.jobs?.curDriver is JobDriver_SeaTrip) pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
        if (pawn.Spawned) pawn.DeSpawn();
        Find.WorldPawns.PassToWorld(pawn);
        ctx.Setup($"Developer passed {pawn.LabelShort} to world pawns");
    }

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; Odyssey active {ModsConfig.OdysseyActive}");
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked);
            yield break;
        }
        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        int Col(IntVec3 c) => c.x - area.minX;
        int Row(IntVec3 c) => c.z - area.minZ;
        var ocean = area.Cells.Where(c => Col(c) >= Land && Row(c) < OceanRows).ToList();
        var shallow = ocean.Where(c => Col(c) is >= 18 and < 26 && Row(c) is >= 10 and <= 15).ToList();
        var deepZone = ocean.Where(c => Col(c) is >= Land and < Land + 8 && Row(c) is >= 8 and <= 17).ToList();
        var fresh = area.Cells.Where(c => Col(c) >= Land && Row(c) > OceanRows && !c.InNoZoneEdgeArea(map)).ToList();
        foreach (var c in ocean) map.terrainGrid.SetTerrain(c, shallow.Contains(c) ? TerrainDefOf.WaterOceanShallow : TerrainDefOf.WaterOceanDeep);
        foreach (var c in area.Cells.Where(c => Col(c) >= Land && Row(c) == OceanRows))
            Kit.Place(ctx, ThingDefOf.Wall, c, Rot4.North, ThingDefOf.Steel, quiet: true);
        ctx.Setup($"Developer painted {ocean.Count} ocean cells in {area} ({shallow.Count} WaterOceanShallow 14 or more cells from land, the rest " +
                  $"WaterOceanDeep) beside {Land} land columns, and walled row {OceanRows} off from {fresh.Count} land cells kept for the lake and river");
        // Waves builds its shore field, which decides where shallow ocean is swimmable, when it draws the map.
        yield return Wait.Frames(30);
        var landCells = area.Cells.Where(c => Col(c) < Land).ToList();
        IntVec3 Start(int row) => landCells.First(c => Col(c) == 1 && Row(c) == row);

        Active = true;
        float settingBefore = SpearfishingMod.Settings.sharkChance;
        bool visualsBefore = SpearfishingMod.Settings.diveVisuals;
        try
        {
            TestTemperature.SetValue(null, WarmWater);
            SharkEncounter.ForcedChance = 1f;
            ctx.Setup($"Developer set Waves' test temperature to {WarmWater:0.#} C and forced the shark chance to 100%");

            foreach (var w in Bite(ctx, Zone(ctx, deepZone), Start(12))) yield return w;
            foreach (var w in DriveOff(ctx, Zone(ctx, deepZone), Start(13))) yield return w;
            foreach (var w in VisualsOff(ctx, Zone(ctx, deepZone), Start(14))) yield return w;
            foreach (var w in ChanceZero(ctx, Zone(ctx, deepZone), Start(12))) yield return w;
            SharkEncounter.ForcedChance = 1f;
            ctx.Setup("Developer forced the shark chance back to 100%");

            foreach (var w in NoShark(ctx, "spearfishing.shark-never-in-shallow-ocean", Zone(ctx, shallow), shallow.Count, Start(12), TerrainDefOf.WaterOceanShallow)) yield return w;
            foreach (var w in Snorkeling(ctx, Start(5))) yield return w;

            foreach (var c in fresh) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterDeep);
            ctx.Setup($"Developer painted {fresh.Count} cells of WaterDeep (a lake) past the wall row");
            foreach (var w in NoShark(ctx, "spearfishing.shark-never-in-lake", Zone(ctx, fresh), fresh.Count, Start(OceanRows + 4), TerrainDefOf.WaterDeep)) yield return w;
            foreach (var c in fresh) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterMovingChestDeep);
            ctx.Setup($"Developer repainted those {fresh.Count} cells as WaterMovingChestDeep (a river)");
            foreach (var w in NoShark(ctx, "spearfishing.shark-never-in-river", Zone(ctx, fresh), fresh.Count, Start(OceanRows + 4), TerrainDefOf.WaterMovingChestDeep)) yield return w;
        }
        finally
        {
            Active = false;
            SharkEncounter.ForcedChance = 0f;
            SpearfishingMod.Settings.sharkChance = settingBefore;
            SpearfishingMod.Settings.diveVisuals = visualsBefore;
            TestTemperature.SetValue(null, null);
        }
    }

    // Puts StringerPreset fish on the stringer the first tick the trip is seen at sea before its first dive, then reports the
    // trip each tick.
    private sealed class TripWatch
    {
        public JobDriver_DiveTrip Driver;
        public bool Preset, Seen;
        public int Dives, LastStringer;
        private bool wasUnder;

        public void Tick(Pawn pawn)
        {
            if (pawn.jobs?.curDriver is not JobDriver_DiveTrip d)
            {
                wasUnder = false;
                return;
            }
            Seen = true;
            Driver = d;
            if (!Preset && !d.Submerged && d.FishOnStringer == 0)
            {
                Stringer(d) = StringerPreset;
                Preset = true;
            }
            if (d.Submerged && !wasUnder) Dives++;
            wasUnder = d.Submerged;
            LastStringer = d.FishOnStringer;
        }
    }

    private IEnumerable<Wait> Bite(BatchContext ctx, Zone_Spearfishing zone, IntVec3 start)
    {
        const string id = "spearfishing.shark-bites-and-takes-catch";
        var map = ctx.Map;
        var diver = Diver(ctx, start, SpearfishingDefOf.Spearfishing_PoleSpear, SkillDefOf.Melee);
        if (!Kit.Require(ctx, id, (zone != null && zone.WorthADive, "the deep-ocean zone is worth a dive"), (WavesBridge.SwimmingOn, "Waves swimming is on")))
        {
            Retire(ctx, diver);
            yield break;
        }
        int encounters0 = SharkEncounter.Encounters, bites0 = SharkEncounter.Bites, rolls0 = SharkEncounter.Rolls;
        int shown0 = DiveVisuals.SharkEncountersShown, drawn0 = DiveVisuals.SharkShadowsDrawn, ripples0 = DiveVisuals.SharkBiteRipplesDrawn;
        int catch0 = CatchOnMap(map), messages0 = Messages("Spearfishing_SharkBite", diver), injuries0 = BiteInjuries(diver);
        var watch = new TripWatch();
        int stringerBeforeBite = -1, stringerAfterBite = -1;
        bool headingHomeAfterBite = false, downed = false;
        int apparelAtBite = -1;
        string jobAfterBite = "none";
        void Watch()
        {
            watch.Tick(diver);
            downed |= diver.Downed;
            if (SharkEncounter.Bites == bites0)
            {
                stringerBeforeBite = watch.LastStringer;
                return;
            }
            if (stringerAfterBite >= 0) return;
            stringerAfterBite = watch.Driver?.FishOnStringer ?? -1;
            apparelAtBite = diver.apparel?.WornApparelCount ?? 0;
            headingHomeAfterBite = watch.Driver != null && diver.jobs.curDriver == watch.Driver && watch.Driver.HeadingHome;
            // The bite's damage can let vanilla swap the trip for tending or bed rest; either way the diver must get home.
            jobAfterBite = diver.CurJobDef?.defName ?? "none";
            // No second trip after this one.
            diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        }
        ctx.Setup($"Developer holds {diver.LabelShort}'s Rest full until the shark comes, and puts {StringerPreset} fish on the stringer as the trip swims out");
        var comes = Wait.Until(() => SharkEncounter.Encounters > encounters0, TripTicks, Kit.All(Kit.KeepRested(diver), Watch));
        yield return comes;
        if (comes.TimedOut)
        {
            ctx.Begin(id).Subject(diver).SetupFailed($"no shark came within {TripTicks} ticks (trip seen {watch.Seen}, dives {watch.Dives}, rolls {SharkEncounter.Rolls - rolls0})");
            Retire(ctx, diver);
            yield break;
        }
        Find.CameraDriver.JumpToCurrentMapLoc(diver.Position);
        ctx.Setup($"A shark came for {diver.LabelShort} at {diver.Position} ({diver.Position.GetTerrain(map).defName}); developer centred the camera on them " +
                  "and watched at game pace, under the trip's normal Rest rules");
        yield return GamePace.Watch(6, Watch);
        var home = Wait.Until(() => diver.jobs.curDriver is not JobDriver_DiveTrip && OnDryLand(diver), 8000, Watch);
        home.While(() => diver.Dead ? "the diver died" : null);
        yield return home;
        int drawnAshore = DiveVisuals.SharkShadowsDrawn;
        yield return Wait.Frames(30);
        int drawnAfterAshore = DiveVisuals.SharkShadowsDrawn - drawnAshore;

        int caught = CatchOnMap(map) - catch0;
        ctx.Begin(id).Subject(diver)
            .Expect("encounters", 1).Expect("bites", 1).Expect("stringerBeforeBite", $">= {StringerPreset}").Expect("stringerAfterBite", 0)
            .Expect("catchAshoreOrCarried", 0).Expect("biteInjuries", 1).Expect("biteMessages", 1).Expect("apparelAtBite", 0)
            .Expect("reachedShore", true).Expect("downed", false).Expect("sharksShown", 1).Expect("sharkShadowDraws", "> 0")
            .Expect("biteRippleDraws", "> 0").Expect("sharkDrawsAshore", 0)
            .Observe("encounters", SharkEncounter.Encounters - encounters0).Observe("bites", SharkEncounter.Bites - bites0)
            .Observe("stringerBeforeBite", stringerBeforeBite).Observe("stringerAfterBite", stringerAfterBite)
            .Observe("headingHomeAfterBite", headingHomeAfterBite).Observe("jobAfterBite", jobAfterBite).Observe("catchAshoreOrCarried", caught)
            .Observe("biteInjuries", BiteInjuries(diver) - injuries0).Observe("biteMessages", Messages("Spearfishing_SharkBite", diver) - messages0)
            .Observe("apparelAtBite", apparelAtBite)
            .Observe("reachedShore", !home.TimedOut).Observe("downed", downed).Observe("dives", watch.Dives)
            .Observe("sharksShown", DiveVisuals.SharkEncountersShown - shown0).Observe("sharkShadowDraws", DiveVisuals.SharkShadowsDrawn - drawn0)
            .Observe("biteRippleDraws", DiveVisuals.SharkBiteRipplesDrawn - ripples0).Observe("sharkDrawsAshore", drawnAfterAshore)
            .Observe("health", string.Join(", ", diver.health.hediffSet.hediffs.Select(h => h.LabelCap + (h.Part != null ? " (" + h.Part.Label + ")" : ""))))
            .Check(SharkEncounter.Encounters - encounters0 == 1 && SharkEncounter.Bites - bites0 == 1 && stringerBeforeBite >= StringerPreset &&
                   stringerAfterBite == 0 && caught == 0 && BiteInjuries(diver) - injuries0 == 1 && apparelAtBite == 0 &&
                   Messages("Spearfishing_SharkBite", diver) - messages0 == 1 && !home.TimedOut && !downed &&
                   DiveVisuals.SharkEncountersShown - shown0 == 1 && DiveVisuals.SharkShadowsDrawn > drawn0 &&
                   DiveVisuals.SharkBiteRipplesDrawn > ripples0 && drawnAfterAshore == 0,
                "the shark did not bite once, take the whole catch and send the diver home with its message and shadow");
        Retire(ctx, diver);
    }

    private IEnumerable<Wait> DriveOff(BatchContext ctx, Zone_Spearfishing zone, IntVec3 start)
    {
        const string id = "spearfishing.shark-driven-off-by-speargun";
        var map = ctx.Map;
        var diver = Diver(ctx, start, Kit.Def("Spearfishing_BandSpeargun"), SkillDefOf.Shooting);
        var gun = SpearfishingUtility.Spear(diver);
        float chance = gun == null ? 0f : DiveRules.DriveOffChance(diver.skills.GetSkill(SkillDefOf.Shooting).Level, gun.GetStatValue(SpearfishingDefOf.Spearfishing_DivePower));
        if (!Kit.Require(ctx, id, (zone != null && zone.WorthADive, "the deep-ocean zone is worth a dive"), (gun != null && gun.def.IsRangedWeapon, "the diver holds a speargun"),
                (chance >= 1f, "the drive-off chance at Shooting 20 is 1")))
        {
            Retire(ctx, diver);
            yield break;
        }
        int encounters0 = SharkEncounter.Encounters, bites0 = SharkEncounter.Bites, off0 = SharkEncounter.DrivenOff;
        int catch0 = CatchOnMap(map), messages0 = Messages("Spearfishing_SharkDrivenOff", diver), injuries0 = BiteInjuries(diver);
        var watch = new TripWatch();
        int stringerAtDriveOff = -1, divesAtDriveOff = -1;
        bool homeAfterDriveOff = false;
        void Watch()
        {
            watch.Tick(diver);
            if (SharkEncounter.DrivenOff == off0 || stringerAtDriveOff >= 0) return;
            stringerAtDriveOff = watch.LastStringer;
            divesAtDriveOff = watch.Dives;
            homeAfterDriveOff = watch.Driver?.HeadingHome ?? false;
            diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        }
        ctx.Setup($"Developer holds {diver.LabelShort}'s Rest full and puts {StringerPreset} fish on the stringer as the trip swims out");
        var trip = Wait.Until(() => watch.Seen && diver.jobs.curDriver is not JobDriver_DiveTrip, TripTicks, Kit.All(Kit.KeepRested(diver), Watch));
        trip.While(() => diver.Dead || diver.Downed ? "the diver was downed" : null);
        yield return trip;
        int caught = CatchOnMap(map) - catch0;
        ctx.Begin(id).Subject(diver)
            .Expect("encounters", 1).Expect("drivenOff", 1).Expect("bites", 0).Expect("biteInjuries", 0).Expect("driveOffMessages", 1)
            .Expect("tripEnded", true).Expect("catchAshoreOrCarried", $">= stringer at the drive-off ({stringerAtDriveOff})")
            .Observe("driveOffChance", chance.ToString("0.00")).Observe("encounters", SharkEncounter.Encounters - encounters0)
            .Observe("drivenOff", SharkEncounter.DrivenOff - off0).Observe("bites", SharkEncounter.Bites - bites0)
            .Observe("biteInjuries", BiteInjuries(diver) - injuries0).Observe("driveOffMessages", Messages("Spearfishing_SharkDrivenOff", diver) - messages0)
            .Observe("stringerAtDriveOff", stringerAtDriveOff).Observe("headingHomeAtDriveOff", homeAfterDriveOff)
            .Observe("divesAtDriveOff", divesAtDriveOff).Observe("divesInAll", watch.Dives)
            .Observe("tripEnded", !trip.TimedOut).Observe("catchAshoreOrCarried", caught)
            .Check(SharkEncounter.Encounters - encounters0 == 1 && SharkEncounter.DrivenOff - off0 == 1 && SharkEncounter.Bites == bites0 &&
                   BiteInjuries(diver) == injuries0 && Messages("Spearfishing_SharkDrivenOff", diver) - messages0 == 1 && !trip.TimedOut &&
                   stringerAtDriveOff >= StringerPreset && caught >= stringerAtDriveOff,
                "the speargun diver with Shooting 20 did not drive the shark off and bring the catch home unhurt");
        Retire(ctx, diver);
    }

    private IEnumerable<Wait> VisualsOff(BatchContext ctx, Zone_Spearfishing zone, IntVec3 start)
    {
        const string id = "spearfishing.shark-visuals-off";
        var diver = Diver(ctx, start, SpearfishingDefOf.Spearfishing_PoleSpear, SkillDefOf.Melee);
        SpearfishingMod.Settings.diveVisuals = false;
        ctx.Setup("Developer turned the dive visuals setting off");
        int bites0 = SharkEncounter.Bites, shown0 = DiveVisuals.SharkEncountersShown, drawn0 = DiveVisuals.SharkShadowsDrawn;
        var bite = Wait.Until(() => SharkEncounter.Bites > bites0, TripTicks, Kit.KeepRested(diver));
        yield return bite;
        Find.CameraDriver.JumpToCurrentMapLoc(diver.Position);
        yield return GamePace.Watch(4, Kit.KeepRested(diver));
        SpearfishingMod.Settings.diveVisuals = true;
        ctx.Setup("Developer turned the dive visuals setting back on");
        ctx.Begin(id).Subject(diver)
            .Expect("bites", 1).Expect("sharksShown", 0).Expect("sharkShadowDraws", 0)
            .Observe("bites", SharkEncounter.Bites - bites0).Observe("sharksShown", DiveVisuals.SharkEncountersShown - shown0)
            .Observe("sharkShadowDraws", DiveVisuals.SharkShadowsDrawn - drawn0)
            .Check(!bite.TimedOut && SharkEncounter.Bites - bites0 == 1 && DiveVisuals.SharkEncountersShown == shown0 && DiveVisuals.SharkShadowsDrawn == drawn0,
                "with the dive visuals off the shark did not bite, or a shark was drawn");
        Retire(ctx, diver);
    }

    // The player's own setting at 0, with no developer override: the roll is made and no shark comes.
    private IEnumerable<Wait> ChanceZero(BatchContext ctx, Zone_Spearfishing zone, IntVec3 start)
    {
        const string id = "spearfishing.shark-chance-zero";
        SharkEncounter.ForcedChance = null;
        SpearfishingMod.Settings.sharkChance = 0f;
        ctx.Setup("Developer cleared the forced shark chance and set the shark chance setting to 0");
        var diver = Diver(ctx, start, SpearfishingDefOf.Spearfishing_PoleSpear, SkillDefOf.Melee);
        int rolls0 = SharkEncounter.Rolls, encounters0 = SharkEncounter.Encounters;
        var watch = new TripWatch();
        var rolled = Wait.Until(() => SharkEncounter.Rolls > rolls0, TripTicks, Kit.All(Kit.KeepRested(diver), () => watch.Tick(diver)));
        yield return rolled;
        // Past the time a strike would have landed.
        yield return Wait.Ticks(DiveRules.SharkStrikeTicks + 60, Kit.All(Kit.KeepRested(diver), () => watch.Tick(diver)));
        ctx.Begin(id).Subject(diver)
            .Expect("rolls", 1).Expect("encounters", 0).Expect("chance", "0")
            .Observe("rolls", SharkEncounter.Rolls - rolls0).Observe("encounters", SharkEncounter.Encounters - encounters0)
            .Observe("chance", SharkEncounter.Chance).Observe("dives", watch.Dives)
            .Check(!rolled.TimedOut && SharkEncounter.Rolls - rolls0 == 1 && SharkEncounter.Encounters == encounters0 && SharkEncounter.Chance == 0f,
                "with the shark chance at 0 a shark came, or the trip made no roll");
        Retire(ctx, diver);
    }

    // A diver who makes a whole dive in this zone makes no shark roll at all.
    private IEnumerable<Wait> NoShark(BatchContext ctx, string id, Zone_Spearfishing zone, int cells, IntVec3 start, TerrainDef water)
    {
        var map = ctx.Map;
        ctx.Setup($"Developer zoned {zone?.Cells.Count ?? 0} of {cells} {water.defName} cells");
        var diver = Diver(ctx, start, SpearfishingDefOf.Spearfishing_PoleSpear, SkillDefOf.Melee);
        if (!Kit.Require(ctx, id, (zone != null && zone.Cells.Count == cells && zone.WorthADive, $"the {water.defName} zone covers every cell and is worth a dive")))
        {
            Retire(ctx, diver);
            yield break;
        }
        int rolls0 = SharkEncounter.Rolls, encounters0 = SharkEncounter.Encounters;
        var watch = new TripWatch();
        var terrainUnder = new HashSet<string>();
        int fullDives = 0, ticksUnder = 0;
        bool wasUnder = false, rolled = false;
        void Watch()
        {
            watch.Tick(diver);
            bool under = watch.Driver != null && diver.jobs.curDriver == watch.Driver && watch.Driver.Submerged;
            if (under)
            {
                ticksUnder++;
                terrainUnder.Add(diver.Position.GetTerrain(map).defName);
            }
            if (!under && wasUnder && ticksUnder > DiveRules.SharkStrikeTicks) fullDives++;
            if (!under) ticksUnder = 0;
            wasUnder = under;
            rolled |= watch.Driver?.SharkRolled ?? false;
        }
        var dive = Wait.Until(() => fullDives >= 1, DiveTicks, Kit.All(Kit.KeepRested(diver), Watch));
        dive.While(() => diver.Dead || diver.Downed ? "the diver was downed" : null);
        yield return dive;
        ctx.Begin(id).Subject(diver)
            .Expect("wholeDives", ">= 1").Expect("terrainUnder", water.defName).Expect("rolls", 0).Expect("encounters", 0).Expect("tripRolled", false)
            .Observe("wholeDives", fullDives).Observe("terrainUnder", string.Join(", ", terrainUnder)).Observe("forcedChance", SharkEncounter.Chance)
            .Observe("rolls", SharkEncounter.Rolls - rolls0).Observe("encounters", SharkEncounter.Encounters - encounters0).Observe("tripRolled", rolled)
            .Check(fullDives >= 1 && terrainUnder.Count == 1 && terrainUnder.Contains(water.defName) && SharkEncounter.Rolls == rolls0 &&
                   SharkEncounter.Encounters == encounters0 && !rolled,
                $"a diver in {water.defName} made a shark roll, or made no whole dive there");
        Retire(ctx, diver);
    }

    private IEnumerable<Wait> Snorkeling(BatchContext ctx, IntVec3 start)
    {
        const string id = "spearfishing.shark-never-while-snorkeling";
        var map = ctx.Map;
        foreach (var z in map.zoneManager.AllZones.OfType<Zone_Spearfishing>().ToList()) z.Delete();
        var pawn = Kit.Worker(ctx, start, WorkTypeDefOf.Cleaning);
        pawn.workSettings.SetPriority(WorkTypeDefOf.Cleaning, 0);
        pawn.equipment.DestroyAllEquipment();
        pawn.inventory.DestroyAll();
        for (int h = 0; h < 24; h++) pawn.timetable.SetAssignment(h, TimeAssignmentDefOf.Joy);
        var others = DefDatabase<JoyKindDef>.AllDefsListForReading.Where(k => k != SpearfishingDefOf.Spearfishing_Swimming).ToList();
        foreach (var kind in others) pawn.needs.joy.tolerances.Notify_JoyGained(1f, kind);
        pawn.needs.joy.CurLevel = 0.4f;
        ctx.Setup($"Developer removed every spearfishing zone, set {pawn.LabelShort}'s work off, removed their weapon and inventory, set every hour " +
                  $"to recreation and made them bored of the {others.Count} other recreation types");
        int rolls0 = SharkEncounter.Rolls, encounters0 = SharkEncounter.Encounters, freedives = 0, deepFreedives = 0;
        bool wasUnder = false, seen = false;
        void Watch()
        {
            if (pawn.jobs.curDriver is not JobDriver_Snorkel d)
            {
                wasUnder = false;
                return;
            }
            seen = true;
            if (d.Submerged && !wasUnder)
            {
                freedives++;
                if (SharkEncounter.IsSharkWater(map, pawn.Position)) deepFreedives++;
            }
            wasUnder = d.Submerged;
        }
        var wait = Wait.Until(() => deepFreedives >= 1 && !wasUnder, DiveTicks, Kit.All(Kit.KeepRested(pawn), Watch));
        yield return wait;
        ctx.Begin(id).Subject(pawn)
            .Expect("snorkeled", true).Expect("freedivesInDeepOcean", ">= 1").Expect("rolls", 0).Expect("encounters", 0)
            .Observe("snorkeled", seen).Observe("freedives", freedives).Observe("freedivesInDeepOcean", deepFreedives).Observe("forcedChance", SharkEncounter.Chance)
            .Observe("rolls", SharkEncounter.Rolls - rolls0).Observe("encounters", SharkEncounter.Encounters - encounters0)
            .Check(seen && deepFreedives >= 1 && SharkEncounter.Rolls == rolls0 && SharkEncounter.Encounters == encounters0,
                "a snorkeler freediving in deep ocean made a shark roll, or never freedived there");
        Retire(ctx, pawn);
    }
}
