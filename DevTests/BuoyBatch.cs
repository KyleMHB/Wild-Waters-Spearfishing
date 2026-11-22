using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: tickets 08 and 37 and spec "Stringer and buoy", "Waves bridge module" (stay-afloat), story 39.
// - The wooden buoy is made with no research at a crafting spot, and wearing it raises stringer capacity in the stat panel.
// - A diver wearing it brings more fish home from one trip than the base stringer holds.
// - A buoy wearer whose Rest runs out in deep water is never knocked out: they make a slow swim home that their own needs
//   can't interrupt, with its message once; drafting still takes over, and they arrive worn out with the catch.
// - Of two exhausted pawns in deep water, the one with a buoy survives and the one without drowns.
// - Of two pawns downed in deep water for another reason (anaesthetic), the one with a buoy doesn't drown and the one without
//   does (Waves' KeepsAfloat hook, ticket 37).
// - Gear tiers ticket 06: the foam buoy takes the wooden buoy's slot, adds 6 to stringer capacity (the wooden buoy adds 4), is
//   lighter, and its wearer fills that bigger stringer in one trip and floats home when exhausted in deep water.
// - Ticket 39: both buoys' stats are rows of one case, spearfishing.buoy-defs, which names each failing row by item and stat.
// - Ticket 44: the buoy is drawn beside a pawn floating home on it (BuoyAfloat), on every frame they swim home in view, also
//   with the dive visuals setting off, and never while the buoy is worn ashore, swimming before exhaustion, or back ashore.
// - Readability ticket 01: a trip that ends at sea keeps its stringer drawn while the pawn carries that catch home: afloat on
//   the swim home, at the hip ashore, and gone once the fish are dropped.
//
// Mechanical setup: like spearfishing-exits, a steel-walled area of WaterOceanDeep beside a land strip, so the land strip is
// the only shore. The quickstart colonists are removed. Waves' developer test temperature pins the sea at 20 C, so cold is
// never an exit or a downing cause, and is always cleared again. The stringer case zones water near shore, so the Rest margin
// for the swim home stays under the harness's keep-rested floor; the floating case zones water far out, so the swim home is
// long enough to measure and interrupt.
public class BuoyBatch : Batch
{
    private const string BuoyDef = "Spearfishing_WoodenBuoy";
    private const int Width = 36, Height = 9, Land = 4, NearZoneTo = 10, FarZoneFrom = 20, PairOut = 24;
    private const float WarmSea = 20f, ExhaustedRest = 0.02f;
    // Walk urgency doubles each step's cost; the check leaves room for the steps into shallower water.
    private const float SlowRatio = 1.6f;

    public override string Id => "spearfishing-buoy";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.buoy-craftable", Levels.Mechanical),
        new PlannedCase("spearfishing.buoy-defs", Levels.Mechanical),
        new PlannedCase("spearfishing.buoy-stringer-holds-more", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.floating-diver-swims-home", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.buoy-wearer-survives-exhaustion", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.downed-buoy-wearer-does-not-drown", Levels.Mechanical),
        new PlannedCase("spearfishing.foam-buoy-stringer-holds-more", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.foam-buoy-wearer-floats-home", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.buoy-drawn-while-floating-home", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.stringer-drawn-floating-home", Levels.Mechanical),
    };

    // Waves' drowning time for a helpless pawn in deep water (WavesApi.DrownTicks, a game hour).
    private const int DrownTicks = 2500;

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private static void SetSea(BatchContext ctx, float? temperature)
    {
        TestTemperature.SetValue(null, temperature);
        ctx.Setup(temperature == null ? "Developer cleared Waves' test temperature" : $"Developer set Waves' test temperature (the sea) to {temperature:0.#} C");
    }

    private static int FishIn(Pawn pawn) =>
        pawn.inventory.innerContainer.Where(t => t.def == SpearfishingDefOf.Spearfishing_RawFish).Sum(t => t.stackCount);

    private static bool InDeepWater(Pawn pawn) => pawn.Spawned && pawn.Position.GetTerrain(pawn.Map) == TerrainDefOf.WaterOceanDeep;

    private static bool OnDryLand(Pawn pawn) => pawn.Spawned && SpearfishingUtility.IsDryLand(pawn.Map, pawn.Position);

    private static bool AtSea(Pawn pawn, int minFish) =>
        pawn.jobs.curDriver is JobDriver_DiveTrip d && !d.HeadingHome && d.FishOnStringer >= minFish && InDeepWater(pawn) &&
        d.Zone != null && d.Zone.ContainsCell(pawn.Position);

    private static Apparel WearBuoy(Pawn pawn)
    {
        var buoy = (Apparel)ThingMaker.MakeThing(Kit.Def(BuoyDef));
        pawn.apparel.Wear(buoy, dropReplacedApparel: false, locked: true);
        return buoy;
    }

    private static Zone_Spearfishing Zone(BatchContext ctx, IEnumerable<IntVec3> cells)
    {
        foreach (var z in ctx.Map.zoneManager.AllZones.OfType<Zone_Spearfishing>().ToList()) z.Delete();
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(cells);
        return ctx.Map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
    }

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; Odyssey active {ModsConfig.OdysseyActive}; " +
                  $"stay-afloat bridge feature on {WavesBridge.StayAfloatOn}");
        var buoyDef = Kit.Def(BuoyDef);
        Craftable(ctx, buoyDef);
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked);
            yield break;
        }

        Kit.RemoveStartingColonists(ctx);
        var area = Kit.Area(ctx, Width, Height);
        int walls = 0;
        foreach (var c in area.Cells.Where(c => c.x == area.minX || c.x == area.maxX || c.z == area.minZ || c.z == area.maxZ))
        {
            Kit.Place(ctx, ThingDefOf.Wall, c, Rot4.North, ThingDefOf.Steel, quiet: true);
            walls++;
        }
        var inside = area.ContractedBy(1);
        var land = inside.Cells.Where(c => c.x - inside.minX < Land).ToList();
        var sea = inside.Cells.Where(c => c.x - inside.minX >= Land).ToList();
        foreach (var c in sea) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        var stockpile = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(stockpile);
        foreach (var c in land.Where(c => c.x == inside.minX)) stockpile.AddCell(c);
        ctx.Setup($"Developer walled {area} with {walls} steel walls, painted {sea.Count} cells of WaterOceanDeep beside {land.Count} land cells " +
                  $"and made a {stockpile.Cells.Count}-cell stockpile on the land's outer column");

        var diver = Kit.Worker(ctx, new IntVec3(inside.minX + 2, 0, inside.CenterCell.z), SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        diver.equipment.AddEquipment(spear);
        diver.inventory.DestroyAll();
        diver.skills.GetSkill(SkillDefOf.Melee).Level = 20;
        ctx.Setup($"Developer equipped {diver.LabelShort} with a normal pole spear, set Melee to 20 and emptied their inventory");

        Stats(ctx, buoyDef, diver);

        try
        {
            SetSea(ctx, WarmSea);
            foreach (var wait in StringerHoldsMore(ctx, diver, sea, inside)) yield return wait;
            foreach (var wait in FloatingDiver(ctx, diver, sea, inside)) yield return wait;
            foreach (var wait in ExhaustedPair(ctx, inside)) yield return wait;
            foreach (var wait in DownedPair(ctx, inside)) yield return wait;
            foreach (var wait in FoamBuoy(ctx, diver, sea, inside)) yield return wait;
            if (ctx.Selected("spearfishing.buoy-drawn-while-floating-home"))
                foreach (var wait in DrawnWhileFloating(ctx, diver, inside)) yield return wait;
        }
        finally
        {
            SetSea(ctx, null);
        }
    }

    private static void Craftable(BatchContext ctx, ThingDef buoy)
    {
        var recipes = DefDatabase<RecipeDef>.AllDefsListForReading.Where(r => r.ProducedThingDef == buoy).ToList();
        var recipe = recipes.FirstOrDefault();
        bool noResearch = recipe != null && recipe.researchPrerequisite == null && (recipe.researchPrerequisites == null || recipe.researchPrerequisites.Count == 0);
        bool atCraftingSpot = recipe?.recipeUsers?.Contains(Kit.Def("CraftingSpot")) == true;
        ctx.Begin("spearfishing.buoy-craftable")
            .Expect("recipes", 1).Expect("researchNeeded", false).Expect("craftingSpot", true).Expect("availableNow", true).Expect("isApparel", true)
            .Observe("recipes", recipes.Count).Observe("researchNeeded", !noResearch).Observe("craftingSpot", atCraftingSpot)
            .Observe("availableNow", recipe?.AvailableNow ?? false).Observe("isApparel", buoy.IsApparel)
            .Observe("users", recipe == null ? "none" : string.Join(", ", recipe.AllRecipeUsers.Select(u => u.defName)))
            .Observe("ingredients", recipe == null ? "none" : string.Join(", ", recipe.ingredients.Select(i => i.Summary)))
            .Check(recipes.Count == 1 && noResearch && atCraftingSpot && recipe.AvailableNow && buoy.IsApparel,
                "the wooden buoy needs research, has no recipe, cannot be made at a crafting spot or is not apparel");
    }

    // Both buoys on the diver in turn, ending in the wooden buoy for the cases after: stringer capacity 4 bare, raised by the
    // buoy's offset in the stat panel with the explanation naming it, clothing kept and nothing else displaced. The foam buoy
    // adds 6 (the wooden 4), is lighter, keeps its wearer afloat, takes the wooden buoy's slot and is an industrial tailoring
    // recipe gated by Spearfishing and Biofuel refining.
    private static void Stats(BatchContext ctx, ThingDef buoyDef, Pawn pawn)
    {
        var stat = SpearfishingDefOf.Spearfishing_StringerCapacity;
        var defs = new DefTable();
        float bare = pawn.GetStatValue(stat);
        int apparelBefore = pawn.apparel.WornApparelCount;
        var foamDef = Kit.Def(FoamBuoyDef);
        var foam = WearBuoy(pawn, foamDef);
        FoamRows(defs, pawn, foamDef, buoyDef, bare);
        pawn.apparel.Unlock(foam);
        pawn.apparel.Remove(foam);
        foam.Destroy();
        WearBuoy(pawn);
        ctx.Setup($"Developer put a foam buoy on {pawn.LabelShort}, took it off and put a wooden buoy on them");
        string item = buoyDef.defName;
        float worn = pawn.GetStatValue(stat);
        float offset = buoyDef.equippedStatOffsets.GetStatOffsetFromList(stat);
        bool shown = stat.Worker.ShouldShowFor(StatRequest.For(pawn));
        string explanation = stat.Worker.GetExplanationFull(StatRequest.For(pawn), ToStringNumberSense.Absolute, worn);
        var conflicts = DefDatabase<ThingDef>.AllDefsListForReading
            .Where(d => d.IsApparel && d != buoyDef && !d.HasModExtension<BuoyExtension>() && !ApparelUtility.CanWearTogether(buoyDef, d, BodyDefOf.Human))
            .Select(d => d.defName).ToList();
        defs.Near("stringer", "capacityWithout", 4f, bare)
            .Row(item, "offsetOnBuoy", "> 0", offset, offset > 0f)
            .Near(item, "capacityWith", 4f + offset, worn)
            .Is(item, "shownInStatPanel", true, shown)
            .Is(item, "explanationNamesBuoy", true, explanation.IndexOf(buoyDef.label, System.StringComparison.OrdinalIgnoreCase) >= 0)
            .Row(item, "clothingKept", apparelBefore, pawn.apparel.WornApparelCount - 1, pawn.apparel.WornApparelCount == apparelBefore + 1)
            .Row(item, "apparelConflictingWithBuoy", 0, conflicts.Count == 0 ? "0" : string.Join(", ", conflicts), conflicts.Count == 0)
            .Info(item, "explanation", explanation.Replace("\n", " | "));
        defs.Report(ctx.Begin("spearfishing.buoy-defs").Subject(pawn), "buoy");
    }

    // The foam buoy's run reuses this case with its own id, the wooden buoy's capacity as the bar and a longer wait.
    private IEnumerable<Wait> StringerHoldsMore(BatchContext ctx, Pawn diver, List<IntVec3> sea, CellRect inside,
        string id = "spearfishing.buoy-stringer-holds-more", int moreThan = 4, int timeout = 30000)
    {
        var map = ctx.Map;
        var zone = Zone(ctx, sea.Where(c => c.x - inside.minX < NearZoneTo));
        int capacity = SpearfishingUtility.StringerCapacity(diver);
        ctx.Setup($"Developer zoned {zone?.Cells.Count ?? 0} sea cells next to the shore (x {zone?.Cells.Min(c => c.x)}..{zone?.Cells.Max(c => c.x)}); " +
                  $"{diver.LabelShort}'s stringer capacity reads {capacity}");
        if (!Kit.Require(ctx, id, (zone != null && zone.WorthADive, "the zone is worth a dive"), (capacity > moreThan, $"the buoy raised stringer capacity above {moreThan}")))
            yield break;
        int fishBefore = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);
        // Fish already ashore from earlier cases (the foam buoy's run follows the wooden buoy's) are not this trip's.
        int ashoreBefore = map.listerThings.ThingsOfDef(SpearfishingDefOf.Spearfishing_RawFish)
            .Where(t => t.Spawned && SpearfishingUtility.IsDryLand(map, t.Position)).Sum(t => t.stackCount);
        int maxStringer = 0;
        bool tripSeen = false;
        var trip = Wait.Until(() => tripSeen && diver.jobs.curDriver is not JobDriver_DiveTrip, timeout, Kit.All(Kit.KeepRested(diver), () =>
        {
            if (diver.jobs.curDriver is not JobDriver_DiveTrip d) return;
            tripSeen = true;
            if (d.FishOnStringer > maxStringer) maxStringer = d.FishOnStringer;
        }));
        trip.While(() => diver.Dead || diver.Downed ? $"the diver was {(diver.Dead ? "killed" : "downed")}" : null);
        yield return trip;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        int fishAshore = map.listerThings.ThingsOfDef(SpearfishingDefOf.Spearfishing_RawFish)
            .Where(t => t.Spawned && SpearfishingUtility.IsDryLand(map, t.Position)).Sum(t => t.stackCount) - ashoreBefore;
        int caught =Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish) - fishBefore;
        ctx.Begin(id).Subject(diver)
            .Expect("tripEnded", true).Expect("maxOnStringer", capacity).Expect("fishAshore", $"> {moreThan}, = {capacity}")
            .Observe("tripEnded", !trip.TimedOut).Observe("maxOnStringer", maxStringer).Observe("fishAshore", fishAshore).Observe("caught", caught)
            .Observe("stringerCapacity", capacity).Observe("zoneStock", zone.FishStock).Observe("zoneCapacity", zone.FishCapacity).Observe("ticks", ctx.Now)
            .Check(!trip.TimedOut && maxStringer == capacity && fishAshore == capacity && caught == capacity && capacity > moreThan,
                "the buoy wearer did not fill the bigger stringer and bring all of it ashore in one trip");
    }

    private IEnumerable<Wait> FloatingDiver(BatchContext ctx, Pawn diver, List<IntVec3> sea, CellRect inside)
    {
        const string id = "spearfishing.floating-diver-swims-home";
        var map = ctx.Map;
        var zone = Zone(ctx, sea.Where(c => c.x - inside.minX >= FarZoneFrom));
        diver.needs.rest.CurLevelPercentage = 1f;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
        ctx.Setup($"Developer zoned {zone?.Cells.Count ?? 0} sea cells from {FarZoneFrom} cells out, set {diver.LabelShort}'s Spearfishing priority back to 1 and Rest to full");
        var outbound = Wait.Until(() => AtSea(diver, 1), 12000, Kit.KeepRested(diver));
        yield return outbound;
        if (outbound.TimedOut)
        {
            ctx.Begin(id).Subject(diver).SetupFailed("the diver had no fish on the stringer at sea within 12,000 ticks");
            yield break;
        }
        int fishBefore = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);
        int messagesBefore = FloatHomeMessages(diver);
        diver.needs.rest.CurLevel = ExhaustedRest;
        ctx.Setup($"{diver.LabelShort} diving at {diver.Position} with {((JobDriver_DiveTrip)diver.jobs.curDriver).FishOnStringer} fish on the stringer; " +
                  $"developer lowered Rest to {ExhaustedRest} (below Waves' knockout step), so the safety margin has failed");

        // Until the swim home starts.
        int lowered = ctx.Now, lastStringer = 0, floatStarts = 0;
        bool downed = false, knockedOut = false, hidden = false, wasFloating = false;
        void Watch()
        {
            downed |= diver.Downed;
            knockedOut |= diver.health.hediffSet.HasHediff(HediffDefOf.Anesthetic);
            bool floating = Buoy.FloatingHome(diver);
            if (floating) hidden |= DiveVisuals.Hides(diver);
            if (floating && !wasFloating) floatStarts++;
            wasFloating = floating;
        }
        var floats = Wait.Until(() => Buoy.FloatingHome(diver), 600, Kit.All(Watch, () =>
        {
            if (diver.jobs.curDriver is JobDriver_DiveTrip d) lastStringer = d.FishOnStringer;
        }));
        yield return floats;
        if (floats.TimedOut)
        {
            ctx.Begin(id).Subject(diver).Expect("floatingHome", true).Observe("floatingHome", false).Observe("downed", downed).Observe("knockedOut", knockedOut)
                .Observe("rest", diver.needs.rest.CurLevel.ToString("0.000")).Observe("job", diver.CurJobDef?.defName ?? "none")
                .Check(false, "the exhausted diver with a buoy did not start floating home within 600 ticks");
            yield break;
        }
        int floatStart = ctx.Now;
        int carried = FishIn(diver);
        float normalTicksPerCell = DiveSafety.TicksPerSwimCell(diver);
        // Readability ticket 01 (user, 2026-11-21): the trip ended at sea and its catch went into the inventory, so the stringer
        // keeps drawing on the float home, drafted or not, and ashore until the fish are dropped. Counted per map frame from here.
        var carry = new StringerWatch(diver, map, lastStringer);
        carry.Start();

        // Measure the pace for a stretch, then try the involuntary-sleep job vanilla starts for a pawn at zero Rest.
        int cellsMoved = 0, ticksFloating = 0, ticksOffJob = 0;
        IntVec3 last = diver.Position;
        void Pace()
        {
            if (!Buoy.FloatingHome(diver)) { ticksOffJob++; return; }
            ticksFloating++;
            if (diver.Position != last) { cellsMoved++; last = diver.Position; }
        }
        yield return Wait.Ticks(600, Kit.All(Watch, Pace));
        float ticksPerCell = cellsMoved > 0 ? ticksFloating / (float)cellsMoved : -1f;
        var sleep = JobMaker.MakeJob(JobDefOf.LayDown, diver.Position);
        sleep.startInvoluntarySleep = true;
        diver.jobs.StartJob(sleep, JobCondition.InterruptForced, tag: JobTag.SatisfyingNeeds);
        bool keptSwimmingPastSleep = Buoy.FloatingHome(diver);
        ctx.Setup($"Developer started vanilla's involuntary-sleep job on {diver.LabelShort} at {diver.Position}, as Need_Rest does at zero Rest");
        yield return Wait.Ticks(120, Kit.All(Watch, Pace));

        // Drafting takes over; undrafting at sea sends them home again.
        int startsBeforeDraft = floatStarts, messagesBeforeDraft = FloatHomeMessages(diver) - messagesBefore;
        diver.drafter.Drafted = true;
        bool draftEnded = !Buoy.FloatingHome(diver);
        ctx.Setup($"Developer drafted {diver.LabelShort} at {diver.Position}, {(InDeepWater(diver) ? "in deep water" : "not in deep water")}");
        bool downedDrafted = false;
        yield return Wait.Ticks(180, () => downedDrafted |= diver.Downed);
        bool stillAtSea = InDeepWater(diver);
        diver.drafter.Drafted = false;
        int undrafted = ctx.Now;
        ctx.Setup($"Developer undrafted {diver.LabelShort} at {diver.Position}");
        var resumed = Wait.Until(() => Buoy.FloatingHome(diver), 300, Watch);
        yield return resumed;
        int resumedAfter = ctx.Now;

        int ticksOffJobAfterResume = 0;
        var home = Wait.Until(() => !Buoy.FloatingHome(diver) && OnDryLand(diver), 8000, Kit.All(Watch, () =>
        {
            if (!Buoy.FloatingHome(diver) && !OnDryLand(diver)) ticksOffJobAfterResume++;
        }));
        home.While(() => diver.Dead ? "the diver died" : null);
        yield return home;
        int fishAfter = Kit.CountOnMap(map, SpearfishingDefOf.Spearfishing_RawFish);
        int heldOrAshore = FishIn(diver) + map.listerThings.ThingsOfDef(SpearfishingDefOf.Spearfishing_RawFish)
            .Where(t => t.Spawned && SpearfishingUtility.IsDryLand(map, t.Position)).Sum(t => t.stackCount);
        float restAshore = diver.needs.rest.CurLevel;

        ctx.Begin(id).Subject(diver)
            .Expect("floatingHome", true).Expect("downed", false).Expect("knockedOut", false).Expect("hiddenWhileFloating", false)
            .Expect("catchCarried", lastStringer).Expect("ticksPerCellVsNormal", $">= {SlowRatio:0.0}x")
            .Expect("keptSwimmingPastInvoluntarySleep", true).Expect("ticksOffSwimHome", 0)
            .Expect("floatHomeStartsBeforeDraft", 1).Expect("floatHomeMessagesBeforeDraft", 1)
            .Expect("draftEndsSwim", true).Expect("downedWhileDrafted", false).Expect("resumedAfterUndraft", true)
            .Expect("reachedShore", true).Expect("ticksOffSwimHomeAfterResume", 0).Expect("catchAshore", fishBefore + lastStringer)
            .Expect("restAshore", "< 0.05 (worn out)")
            .Observe("ticksToFloat", floatStart - lowered).Observe("floatingHome", true).Observe("downed", downed).Observe("knockedOut", knockedOut)
            .Observe("hiddenWhileFloating", hidden).Observe("lastOnStringer", lastStringer).Observe("catchCarried", carried)
            .Observe("normalTicksPerCell", normalTicksPerCell.ToString("0.0")).Observe("floatTicksPerCell", ticksPerCell.ToString("0.0"))
            .Observe("cellsMeasured", cellsMoved).Observe("ticksPerCellVsNormal", (ticksPerCell / normalTicksPerCell).ToString("0.00"))
            .Observe("keptSwimmingPastInvoluntarySleep", keptSwimmingPastSleep).Observe("ticksOffSwimHome", ticksOffJob)
            .Observe("floatHomeStartsBeforeDraft", startsBeforeDraft).Observe("floatHomeMessagesBeforeDraft", messagesBeforeDraft)
            .Observe("draftEndsSwim", draftEnded).Observe("downedWhileDrafted", downedDrafted).Observe("stillAtSeaWhenUndrafted", stillAtSea)
            .Observe("resumedAfterUndraft", !resumed.TimedOut).Observe("resumeTicks", resumedAfter - undrafted)
            .Observe("reachedShore", !home.TimedOut).Observe("ticksOffSwimHomeAfterResume", ticksOffJobAfterResume)
            .Observe("ticksFloatToShore", ctx.Now - floatStart).Observe("catchAshore", fishAfter).Observe("heldOrOnDryLand", heldOrAshore)
            .Observe("restAshore", restAshore.ToString("0.000")).Observe("job", diver.CurJobDef?.defName ?? "none")
            .Check(!downed && !knockedOut && !hidden && lastStringer >= 1 && carried == lastStringer && ticksPerCell >= SlowRatio * normalTicksPerCell &&
                   keptSwimmingPastSleep && ticksOffJob == 0 && startsBeforeDraft == 1 && messagesBeforeDraft == 1 && draftEnded && !downedDrafted && stillAtSea && !resumed.TimedOut &&
                   !home.TimedOut && ticksOffJobAfterResume == 0 && fishAfter == fishBefore + lastStringer && heldOrAshore == fishAfter &&
                   restAshore < 0.05f,
                "the exhausted diver with a buoy was knocked out, was not slow, was interrupted, did not start home with one message, ignored drafting, or lost the catch");
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        foreach (var wait in StringerHome(ctx, diver, carry)) yield return wait;
    }

    // Counts, per map frame, whether the stringer was drawn on the pawn and how: after the trip that caught the fish has ended.
    private sealed class StringerWatch
    {
        private readonly Pawn pawn;
        private readonly Map map;
        private readonly int tripCatch;
        private int drawnFrame = -1;
        public string Phase = "floatingHome"; // not translated
        public readonly Dictionary<string, int> Frames = new(), Drawn = new(), Afloat = new();
        public int StageWrong, DrawnHidden;
        public readonly SortedSet<string> Stages = new();

        public StringerWatch(Pawn pawn, Map map, int tripCatch)
        {
            this.pawn = pawn;
            this.map = map;
            this.tripCatch = tripCatch;
        }

        public void Start()
        {
            StringerDraw.DrawnHook = (p, stage, floating, _) =>
            {
                if (p != pawn) return;
                drawnFrame = Time.frameCount;
                int fish = System.Math.Min(tripCatch, FishIn(pawn)), cap = SpearfishingUtility.StringerCapacity(pawn);
                int expected = fish <= 0 ? 0 : System.Math.Min(3, (int)System.Math.Ceiling(fish * 3.0 / cap));
                if (stage != expected) StageWrong++;
                if (DiveVisuals.Hides(pawn)) DrawnHidden++;
                if (floating) Afloat[Phase] = Get(Afloat, Phase) + 1;
                Stages.Add($"{fish}/{cap} stage {stage}{(floating ? " afloat" : "")}"); // not translated
            };
            DiveVisuals.FrameHook = m =>
            {
                if (m != map || Find.CurrentMap != map || !pawn.Spawned || pawn.jobs.curDriver is JobDriver_DiveTrip) return;
                Frames[Phase] = Get(Frames, Phase) + 1;
                if (drawnFrame == Time.frameCount) Drawn[Phase] = Get(Drawn, Phase) + 1;
            };
        }

        public static void Stop()
        {
            StringerDraw.DrawnHook = null;
            DiveVisuals.FrameHook = null;
        }
    }

    private const string StringerAshore = "ashoreCarrying", StringerDropped = "dropped"; // not translated

    // The float home was watched by FloatingDiver. Ashore with the fish still in the inventory the stringer hangs at the hip;
    // the developer then drops the fish as the gear tab does, and nothing more is drawn.
    private IEnumerable<Wait> StringerHome(BatchContext ctx, Pawn diver, StringerWatch carry)
    {
        const string id = "spearfishing.stringer-drawn-floating-home";
        const int AshoreFrames = 30, DroppedFrames = 30;
        int fishHeld = FishIn(diver);
        if (!diver.Spawned)
        {
            StringerWatch.Stop();
            ctx.Begin(id).Subject(diver).SetupFailed("the diver was not on the map after the float home");
            yield break;
        }
        try
        {
            carry.Phase = StringerAshore;
            yield return Wait.Frames(AshoreFrames);
            foreach (var t in diver.inventory.innerContainer.Where(t => t.def == SpearfishingDefOf.Spearfishing_RawFish).ToList())
                diver.inventory.innerContainer.TryDrop(t, diver.Position, diver.Map, ThingPlaceMode.Near, out _);
            ctx.Setup($"Developer dropped {diver.LabelShort}'s {fishHeld} carried fish at {diver.Position}, as the gear tab's drop does");
            carry.Phase = StringerDropped;
            yield return Wait.Frames(DroppedFrames);
        }
        finally
        {
            StringerWatch.Stop();
        }
        string Ratio(string phase) => $"{Get(carry.Drawn, phase)}/{Get(carry.Frames, phase)}"; // not translated
        const string Floating = "floatingHome"; // not translated
        int floatFrames = Get(carry.Frames, Floating), floatDrawn = Get(carry.Drawn, Floating);
        int ashoreFrames = Get(carry.Frames, StringerAshore), ashoreDrawn = Get(carry.Drawn, StringerAshore);
        int droppedFrames = Get(carry.Frames, StringerDropped), droppedDrawn = Get(carry.Drawn, StringerDropped);
        ctx.Begin(id).Subject(diver)
            .Expect("fishHeldAshore", ">= 1").Expect("floatingHomeDrawnFrames", "n/n, n > 0").Expect("floatingHomeAfloatLayer", "> 0")
            .Expect("ashoreCarryingDrawnFrames", $"n/n, n > 0").Expect("ashoreAfloatLayer", 0).Expect("droppedDrawnFrames", "0/n, n > 0")
            .Expect("stageMismatches", 0).Expect("drawsWhileHidden", 0)
            .Observe("fishHeldAshore", fishHeld).Observe("floatingHomeDrawnFrames", Ratio(Floating)).Observe("floatingHomeAfloatLayer", Get(carry.Afloat, Floating))
            .Observe("ashoreCarryingDrawnFrames", Ratio(StringerAshore)).Observe("ashoreAfloatLayer", Get(carry.Afloat, StringerAshore))
            .Observe("droppedDrawnFrames", Ratio(StringerDropped)).Observe("stageMismatches", carry.StageWrong).Observe("drawsWhileHidden", carry.DrawnHidden)
            .Observe("fishCapacityStage", string.Join(", ", carry.Stages))
            .Evidence("Frames are the map frames after the dive trip ended (FloatingHome onward, drafted stretch included), counted at the end of each frame.")
            .Check(fishHeld >= 1 && floatFrames > 0 && floatDrawn == floatFrames && Get(carry.Afloat, Floating) > 0 &&
                   ashoreFrames > 0 && ashoreDrawn == ashoreFrames && Get(carry.Afloat, StringerAshore) == 0 &&
                   droppedFrames > 0 && droppedDrawn == 0 && carry.StageWrong == 0 && carry.DrawnHidden == 0,
                "the stringer was not drawn on every frame of the swim home with the trip's catch or ashore before the drop, was drawn after the drop, or showed the wrong stage");
    }

    private IEnumerable<Wait> ExhaustedPair(BatchContext ctx, CellRect inside)
    {
        const string id = "spearfishing.buoy-wearer-survives-exhaustion";
        var map = ctx.Map;
        foreach (var z in map.zoneManager.AllZones.OfType<Zone_Spearfishing>().ToList()) z.Delete();
        var withBuoy = Kit.Worker(ctx, new IntVec3(inside.minX + 1, 0, inside.minZ + 1), SpearfishingDefOf.Spearfishing);
        var without = Kit.Worker(ctx, new IntVec3(inside.minX + 1, 0, inside.maxZ - 1), SpearfishingDefOf.Spearfishing);
        foreach (var p in new[] { withBuoy, without })
        {
            p.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
            p.equipment.DestroyAllEquipment();
        }
        WearBuoy(withBuoy);
        var cellWith = new IntVec3(inside.minX + PairOut, 0, inside.minZ + 1);
        var cellWithout = new IntVec3(inside.minX + PairOut, 0, inside.maxZ - 1);
        foreach (var (p, c) in new[] { (withBuoy, cellWith), (without, cellWithout) })
        {
            p.pather.StopDead();
            p.Position = c;
            p.Notify_Teleported();
            p.needs.rest.CurLevel = ExhaustedRest;
        }
        ctx.Setup($"Developer removed the zone, put a wooden buoy on {withBuoy.LabelShort} and none on {without.LabelShort}, turned off their work, " +
                  $"moved them into deep water {PairOut - Land} cells from shore at {cellWith} and {cellWithout}, and set both to Rest {ExhaustedRest}");
        if (!Kit.Require(ctx, id, (InDeepWater(withBuoy) && InDeepWater(without), "both pawns are in deep water")))
            yield break;

        bool buoyDowned = false, buoyKnockedOut = false, buoyFloated = false, withoutDowned = false;
        int withoutDownedTick = -1, start = ctx.Now, buoyAshoreTick = -1;
        var outcome = Wait.Until(() => without.Dead && OnDryLand(withBuoy) && !Buoy.FloatingHome(withBuoy), 7000, () =>
        {
            buoyDowned |= withBuoy.Downed;
            buoyKnockedOut |= withBuoy.health.hediffSet.HasHediff(HediffDefOf.Anesthetic);
            buoyFloated |= Buoy.FloatingHome(withBuoy);
            if (!without.Dead && without.Downed && withoutDownedTick < 0) withoutDownedTick = ctx.Now;
            withoutDowned |= without.Downed;
            if (buoyAshoreTick < 0 && OnDryLand(withBuoy)) buoyAshoreTick = ctx.Now;
        });
        yield return outcome;
        ctx.Begin(id).Subject(withBuoy)
            .Expect("withBuoyAlive", true).Expect("withBuoyDowned", false).Expect("withBuoyKnockedOut", false).Expect("withBuoyFloatedHome", true)
            .Expect("withBuoyReachedShore", true).Expect("withoutBuoyDowned", true).Expect("withoutBuoyDrowned", true)
            .Observe("withBuoyAlive", !withBuoy.Dead).Observe("withBuoyDowned", buoyDowned).Observe("withBuoyKnockedOut", buoyKnockedOut)
            .Observe("withBuoyFloatedHome", buoyFloated).Observe("withBuoyReachedShore", buoyAshoreTick >= 0)
            .Observe("withBuoyTicksToShore", buoyAshoreTick < 0 ? -1 : buoyAshoreTick - start).Observe("withBuoyRest", withBuoy.needs.rest.CurLevel.ToString("0.000"))
            .Observe("withoutBuoyDowned", withoutDowned).Observe("withoutBuoyTicksToDowned", withoutDownedTick < 0 ? -1 : withoutDownedTick - start)
            .Observe("withoutBuoyDrowned", without.Dead).Observe("ticks", ctx.Now - start)
            .Observe("withoutBuoyCell", without.Corpse?.PositionHeld.ToString() ?? without.PositionHeld.ToString())
            .Check(!withBuoy.Dead && !buoyDowned && !buoyKnockedOut && buoyFloated && buoyAshoreTick >= 0 && withoutDowned && without.Dead,
                "the buoy wearer was knocked out or did not get home, or the pawn without a buoy did not drown");
    }

    // The float-home messages about this pawn in the message archive, which keeps every message posted. Messages.Message takes
    // a string, so the TaggedString reaches it through its implicit conversion (tags stripped) and is then capitalized.
    private static int FloatHomeMessages(Pawn pawn)
    {
        string text = ((string)"Spearfishing_FloatingHome".Translate(pawn.Named("PAWN"))).CapitalizeFirst();
        return Find.Archive.ArchivablesListForReading.Count(a => a is Message m && m.text == text);
    }

    // Waves' KeepsAfloat hook also keeps a downed buoy wearer from drowning. Both pawns are kept rested, so exhaustion plays no
    // part, and kept downed by anaesthetic, renewed whenever it wears off. The case waits for the pawn without a buoy to drown,
    // and the buoy wearer must by then have spent at least Waves' drowning time downed in deep water, so being carried ashore
    // early can't pass it.
    private IEnumerable<Wait> DownedPair(BatchContext ctx, CellRect inside)
    {
        const string id = "spearfishing.downed-buoy-wearer-does-not-drown";
        var withBuoy = Kit.Worker(ctx, new IntVec3(inside.minX + 1, 0, inside.minZ + 2), SpearfishingDefOf.Spearfishing);
        var without = Kit.Worker(ctx, new IntVec3(inside.minX + 1, 0, inside.maxZ - 2), SpearfishingDefOf.Spearfishing);
        foreach (var p in new[] { withBuoy, without })
        {
            p.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
            p.equipment.DestroyAllEquipment();
        }
        WearBuoy(withBuoy);
        var cellWith = new IntVec3(inside.minX + PairOut, 0, inside.minZ + 2);
        var cellWithout = new IntVec3(inside.minX + PairOut, 0, inside.maxZ - 2);
        int anaesthetised = 0;
        void KeepDown()
        {
            foreach (var p in new[] { withBuoy, without })
                if (!p.Dead && !p.Downed && HealthUtility.TryAnesthetize(p)) anaesthetised++;
        }
        foreach (var (p, c) in new[] { (withBuoy, cellWith), (without, cellWithout) })
        {
            p.pather.StopDead();
            p.Position = c;
            p.Notify_Teleported();
        }
        KeepDown();
        ctx.Setup($"Developer put a wooden buoy on {withBuoy.LabelShort} and none on {without.LabelShort}, turned off their work, moved them into " +
                  $"deep water at {cellWith} and {cellWithout}, and anaesthetised both, renewing it whenever it wore off; both kept rested");
        if (!Kit.Require(ctx, id, (InDeepWater(withBuoy) && InDeepWater(without), "both pawns are in deep water"),
                (withBuoy.Downed && without.Downed, "both pawns are downed")))
            yield break;

        int start = ctx.Now, buoyDownedDeepTicks = 0, withoutDiedTick = -1;
        var outcome = Wait.Until(() => without.Dead, DrownTicks * 2, Kit.All(Kit.KeepRested(withBuoy), Kit.KeepRested(without), KeepDown, () =>
        {
            if (withBuoy.Downed && InDeepWater(withBuoy)) buoyDownedDeepTicks++;
            if (without.Dead && withoutDiedTick < 0) withoutDiedTick = ctx.Now - start;
        }));
        yield return outcome;
        ctx.Begin(id).Subject(withBuoy)
            .Expect("withoutBuoyDrowned", true).Expect("withBuoyAlive", true).Expect("withBuoyTicksDownedInDeepWater", $">= {DrownTicks}")
            .Observe("withoutBuoyDrowned", without.Dead).Observe("withoutBuoyTicksToDeath", withoutDiedTick)
            .Observe("withBuoyAlive", !withBuoy.Dead).Observe("withBuoyTicksDownedInDeepWater", buoyDownedDeepTicks)
            .Observe("withBuoyDownedAtEnd", withBuoy.Downed).Observe("withBuoyCell", withBuoy.PositionHeld.ToString())
            .Observe("withBuoyTerrain", withBuoy.PositionHeld.GetTerrain(ctx.Map).defName).Observe("anaesthetics", anaesthetised)
            .Observe("ticks", ctx.Now - start)
            .Check(without.Dead && !withBuoy.Dead && buoyDownedDeepTicks >= DrownTicks,
                "the pawn without a buoy did not drown, or the downed buoy wearer drowned or left deep water too soon to tell");
    }

    // Gear tiers ticket 06. The diver who wore the wooden buoy swaps it for a foam buoy: its stats, then a trip in the near
    // zone (the wooden buoy's stringer case fished it first, so the stock is recorded), then a fresh pawn wearing one is left
    // exhausted in deep water and must float home.
    private const string FoamBuoyDef = "Spearfishing_FoamBuoy";

    private static Apparel WearBuoy(Pawn pawn, ThingDef def)
    {
        var buoy = (Apparel)ThingMaker.MakeThing(def);
        pawn.apparel.Wear(buoy, dropReplacedApparel: false, locked: true);
        return buoy;
    }

    private IEnumerable<Wait> FoamBuoy(BatchContext ctx, Pawn diver, List<IntVec3> sea, CellRect inside)
    {
        var foamDef = Kit.Def(FoamBuoyDef);
        var stat = SpearfishingDefOf.Spearfishing_StringerCapacity;
        float withWooden = diver.GetStatValue(stat);
        foreach (var worn in diver.apparel.WornApparel.Where(a => a.def.HasModExtension<BuoyExtension>()).ToList())
        {
            diver.apparel.Unlock(worn);
            diver.apparel.Remove(worn);
            worn.Destroy();
        }
        WearBuoy(diver, foamDef);
        ctx.Setup($"Developer took the wooden buoy off {diver.LabelShort}, destroyed it and put a foam buoy on them");

        diver.needs.rest.CurLevelPercentage = 1f;
        diver.inventory.DestroyAll();
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 1);
        ctx.Setup($"Developer set {diver.LabelShort}'s Rest to full, emptied their inventory (the float-home catch) and set Spearfishing priority back to 1");
        foreach (var wait in StringerHoldsMore(ctx, diver, sea, inside, "spearfishing.foam-buoy-stringer-holds-more", (int)withWooden, 40000))
            yield return wait;
        foreach (var wait in FoamFloatsHome(ctx, foamDef, inside)) yield return wait;
    }

    private static void FoamRows(DefTable defs, Pawn pawn, ThingDef foam, ThingDef wooden, float bare)
    {
        var stat = SpearfishingDefOf.Spearfishing_StringerCapacity;
        string item = foam.defName;
        float worn = pawn.GetStatValue(stat);
        float offset = foam.equippedStatOffsets.GetStatOffsetFromList(stat), woodenOffset = wooden.equippedStatOffsets.GetStatOffsetFromList(stat);
        float massFoam = foam.GetStatValueAbstract(StatDefOf.Mass), massWooden = wooden.GetStatValueAbstract(StatDefOf.Mass);
        string explanation = stat.Worker.GetExplanationFull(StatRequest.For(pawn), ToStringNumberSense.Absolute, worn);
        defs.Near(item, "offsetOnBuoy", 6f, offset)
            .Near(item, "capacityWith", 10f, worn)
            .Near(wooden.defName, "offsetOnBuoy", 4f, woodenOffset)
            .Row(item, "massBelowWooden", true, $"{massFoam:0.##} against {massWooden:0.##}", massFoam < massWooden)
            .Is(item, "keptAfloatMarker", true, Buoy.KeepsAfloat(pawn))
            .Is(item, "wornWithWoodenBuoy", false, ApparelUtility.CanWearTogether(foam, wooden, BodyDefOf.Human))
            .Is(item, "explanationNamesBuoy", true, explanation.IndexOf(foam.label, System.StringComparison.OrdinalIgnoreCase) >= 0)
            .Info(item, "explanation", explanation.Replace("\n", " | "));
    }

    // One pawn in a foam buoy, exhausted in deep water on the centre row (the pair cases used the rows next to the walls).
    private IEnumerable<Wait> FoamFloatsHome(BatchContext ctx, ThingDef foam, CellRect inside)
    {
        const string id = "spearfishing.foam-buoy-wearer-floats-home";
        foreach (var z in ctx.Map.zoneManager.AllZones.OfType<Zone_Spearfishing>().ToList()) z.Delete();
        var pawn = Kit.Worker(ctx, new IntVec3(inside.minX + 1, 0, inside.CenterCell.z), SpearfishingDefOf.Spearfishing);
        pawn.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        pawn.equipment.DestroyAllEquipment();
        WearBuoy(pawn, foam);
        var cell = new IntVec3(inside.minX + PairOut, 0, inside.CenterCell.z);
        pawn.pather.StopDead();
        pawn.Position = cell;
        pawn.Notify_Teleported();
        pawn.needs.rest.CurLevel = ExhaustedRest;
        ctx.Setup($"Developer removed the zone, put a foam buoy on {pawn.LabelShort}, turned off their work, moved them into deep water " +
                  $"{PairOut - Land} cells from shore at {cell} and set Rest to {ExhaustedRest}");
        if (!Kit.Require(ctx, id, (InDeepWater(pawn), "the pawn is in deep water")))
            yield break;

        bool downed = false, knockedOut = false, floated = false;
        int start = ctx.Now, floatTick = -1, ashoreTick = -1;
        var outcome = Wait.Until(() => floated && OnDryLand(pawn) && !Buoy.FloatingHome(pawn), 7000, () =>
        {
            downed |= pawn.Downed;
            knockedOut |= pawn.health.hediffSet.HasHediff(HediffDefOf.Anesthetic);
            if (Buoy.FloatingHome(pawn) && floatTick < 0) floatTick = ctx.Now;
            floated |= Buoy.FloatingHome(pawn);
            if (floated && ashoreTick < 0 && OnDryLand(pawn)) ashoreTick = ctx.Now;
        });
        outcome.While(() => pawn.Dead ? "the pawn died" : null);
        yield return outcome;
        // The wait ends on the tick its condition holds, before that tick's watcher runs, so a pawn that steps ashore and stops
        // floating home in the same tick is recorded here.
        if (floated && ashoreTick < 0 && OnDryLand(pawn)) ashoreTick = ctx.Now;
        ctx.Begin(id).Subject(pawn)
            .Expect("alive", true).Expect("downed", false).Expect("knockedOut", false).Expect("floatedHome", true).Expect("reachedShore", true)
            .Observe("alive", !pawn.Dead).Observe("downed", downed).Observe("knockedOut", knockedOut).Observe("floatedHome", floated)
            .Observe("ticksToFloat", floatTick < 0 ? -1 : floatTick - start).Observe("reachedShore", ashoreTick >= 0)
            .Observe("ticksToShore", ashoreTick < 0 ? -1 : ashoreTick - start).Observe("rest", pawn.needs.rest.CurLevel.ToString("0.000"))
            .Observe("cell", pawn.PositionHeld.ToString()).Observe("job", pawn.CurJobDef?.defName ?? "none")
            .Check(!pawn.Dead && !downed && !knockedOut && floated && ashoreTick >= 0,
                "the exhausted foam buoy wearer was knocked out, drowned or did not float home to dry land");
    }

    // Ticket 44: one pawn per buoy, each in turn: worn ashore, then drafted in deep water with full Rest (swimming, not floating
    // home), then exhausted and undrafted, so they float home, then back ashore. Frames are counted at the end of each map
    // frame (DiveVisuals.FrameHook, which runs after BuoyAfloat's draws) while the pawn is in the camera's view; the camera
    // follows the pawn. For the first stretch of the float the dive visuals setting is off: the buoy still shows.
    private IEnumerable<Wait> DrawnWhileFloating(BatchContext ctx, Pawn diver, CellRect inside)
    {
        const string id = "spearfishing.buoy-drawn-while-floating-home";
        const int Out = 14, LandFrames = 30, BeforeFrames = 60, SettingOffFrames = 60, MaxFloatFrames = 400, AshoreFrames = 30;
        // The layer is centred on the swimmer's head (the float's place beside it is in the 2-cell texture), moved only by the bob and
        // drift, a few hundredths of a cell.
        const float MostOffHead = 0.1f, SwimHeadSink = 0.5f;
        var map = ctx.Map;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        if (diver.jobs.curDriver is JobDriver_SeaTrip) diver.jobs.EndCurrentJob(JobCondition.InterruptForced);
        foreach (var z in map.zoneManager.AllZones.OfType<Zone_Spearfishing>().ToList()) z.Delete();
        ctx.Setup($"Developer set {diver.LabelShort}'s Spearfishing priority to 0 and removed the zone");

        var rows = new List<string>();
        bool allOk = true;
        Pawn current = null;
        string phase = null;
        var frames = new Dictionary<string, int>();
        var drawn = new Dictionary<string, int>();
        int drawnFrame = -1, offHead = 0;
        float farthest = 0f;
        BuoyAfloat.DrawnHook = (pawn, at) =>
        {
            if (pawn != current) return;
            drawnFrame = Time.frameCount;
            Vector3 head = pawn.DrawPos + pawn.Drawer.renderer.BaseHeadOffsetAt(pawn.Rotation) - new Vector3(0f, 0f, SwimHeadSink);
            float toHead = new Vector2(at.x - head.x, at.z - head.z).magnitude;
            farthest = Mathf.Max(farthest, toHead);
            if (toHead > MostOffHead) offHead++;
        };
        DiveVisuals.FrameHook = m =>
        {
            if (current == null || phase == null || m != map || Find.CurrentMap != map || !current.Spawned) return;
            if (!Find.CameraDriver.CurrentViewRect.Contains(current.Position)) return;
            if (phase == Floating && !(Buoy.FloatingHome(current) && WavesBridge.IsSwimming(current))) return;
            frames[phase] = Get(frames, phase) + 1;
            if (drawnFrame == Time.frameCount) drawn[phase] = Get(drawn, phase) + 1;
        };
        IEnumerable<Wait> Frames(int count, int ticksPerFrame)
        {
            for (int f = 0; f < count; f++)
            {
                Find.CameraDriver.JumpToCurrentMapLoc(current.DrawPos);
                if (ticksPerFrame > 0) yield return Wait.Ticks(ticksPerFrame);
                yield return Wait.Frames(1);
            }
        }
        try
        {
            foreach (var def in new[] { Kit.Def(BuoyDef), Kit.Def(FoamBuoyDef) })
            {
                frames.Clear();
                drawn.Clear();
                offHead = 0;
                farthest = 0f;
                var pawn = Kit.Worker(ctx, new IntVec3(inside.minX + 1, 0, inside.CenterCell.z), SpearfishingDefOf.Spearfishing);
                pawn.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
                pawn.equipment.DestroyAllEquipment();
                WearBuoy(pawn, def);
                current = pawn;
                ctx.Setup($"Developer put a {def.label} on {pawn.LabelShort} ashore at {pawn.Position} and turned off their work");
                phase = Ashore;
                foreach (var w in Frames(LandFrames, 1)) yield return w;

                var cell = new IntVec3(inside.minX + Out, 0, inside.CenterCell.z);
                pawn.drafter.Drafted = true;
                pawn.pather.StopDead();
                pawn.Position = cell;
                pawn.Notify_Teleported();
                pawn.needs.rest.CurLevelPercentage = 1f;
                ctx.Setup($"Developer drafted {pawn.LabelShort} and moved them into deep water at {cell} with full Rest");
                phase = null;
                yield return Wait.Until(() => WavesBridge.IsSwimming(pawn), 120);
                phase = SwimmingBefore;
                foreach (var w in Frames(BeforeFrames, 2)) yield return w;

                pawn.needs.rest.CurLevel = ExhaustedRest;
                pawn.drafter.Drafted = false;
                SpearfishingMod.Settings.diveVisuals = false;
                ctx.Setup($"Developer set {pawn.LabelShort}'s Rest to {ExhaustedRest}, undrafted them and turned the dive visuals setting off");
                phase = null;
                var floats = Wait.Until(() => Buoy.FloatingHome(pawn), 300);
                yield return floats;
                phase = Floating;
                foreach (var w in Frames(SettingOffFrames, 4)) yield return w;
                int offFrames = Get(frames, Floating), offDrawn = Get(drawn, Floating);
                SpearfishingMod.Settings.diveVisuals = true;
                ctx.Setup("Developer turned the dive visuals setting back on");
                for (int f = 0; f < MaxFloatFrames && Buoy.FloatingHome(pawn); f++)
                    foreach (var w in Frames(1, 4)) yield return w;
                phase = null;
                var home = Wait.Until(() => !Buoy.FloatingHome(pawn) && OnDryLand(pawn), 6000);
                yield return home;
                phase = AshoreAfter;
                foreach (var w in Frames(AshoreFrames, 1)) yield return w;
                phase = null;

                bool ok = !floats.TimedOut && !home.TimedOut && Get(frames, Ashore) > 0 && Get(drawn, Ashore) == 0 &&
                          Get(frames, SwimmingBefore) > 0 && Get(drawn, SwimmingBefore) == 0 &&
                          offFrames > 0 && offDrawn == offFrames && Get(frames, Floating) > offFrames && Get(drawn, Floating) == Get(frames, Floating) &&
                          Get(frames, AshoreAfter) > 0 && Get(drawn, AshoreAfter) == 0 && offHead == 0;
                allOk &= ok;
                rows.Add($"{def.defName}: ashore {Get(drawn, Ashore)}/{Get(frames, Ashore)}, swimming before {Get(drawn, SwimmingBefore)}/{Get(frames, SwimmingBefore)}, " +
                         $"floating {Get(drawn, Floating)}/{Get(frames, Floating)} (setting off {offDrawn}/{offFrames}), back ashore {Get(drawn, AshoreAfter)}/{Get(frames, AshoreAfter)}, " +
                         $"farthest layer centre from the head {farthest:0.000}, draws off the head {offHead}, " +
                         $"floated {!floats.TimedOut}, back ashore {!home.TimedOut}"); // not translated
                pawn.Destroy();
                current = null;
            }
        }
        finally
        {
            BuoyAfloat.DrawnHook = null;
            DiveVisuals.FrameHook = null;
            SpearfishingMod.Settings.diveVisuals = true;
        }
        var scope = ctx.Begin(id)
            .Expect("perBuoy", "drawn frames / frames in view: ashore 0/n, swimming before 0/n, floating n/n (setting off n/n), back ashore 0/n; " +
                               $"the layer centred within {MostOffHead:0.0} cells of the head"); // not translated
        for (int i = 0; i < rows.Count; i++) scope.Observe("buoy" + i, rows[i]);
        scope.Evidence("Frames are counted at the end of each map frame while the pawn is in the camera's view; floating frames are those " +
                       "where the pawn floats home and Waves has them swimming. The camera follows the pawn.")
            .Check(allOk && rows.Count == 2,
                "the buoy was not drawn on every frame of the float home, was drawn before or after it, or was not centred on the head");
    }

    private const string Ashore = "ashore", SwimmingBefore = "swimmingBefore", Floating = "floating", AshoreAfter = "ashoreAfter"; // not translated

    private static int Get(Dictionary<string, int> counts, string key) => counts.TryGetValue(key, out int n) ? n : 0;
}
