using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 17, spec "Recreation", ADR 0006 and ADR 0007.
// - A colonist in recreation time, with no spear and no spearfishing zone on the map, goes snorkeling through vanilla's
//   recreation choice, gains recreation of the swimming type, catches nothing, stays near shore and comes home.
// - A snorkeler wearing the snorkel (with the glass mask and a helmet, all worn together) gains more recreation per tick in
//   the water than one without, and has the longer session limit.
// - A tired snorkeler heads home for Rest (the shared safety exit).
// - With Waves' swimming setting off, nobody snorkels.
// - A diver's recreation still rises on a work trip, through the swimming recreation type (its tolerance rises); it doesn't
//   fall while the diver is in the water.
//
// Mechanical setup: like spearfishing-exits, a steel-walled area so the land strip is the only shore, deep sea beside it.
// The zone is painted only before the work trip. The quickstart colonists are removed. Waves' developer test temperature
// pins the sea at 20 C so cold is not an exit, and is cleared after. Each snorkeler's timetable is all recreation and the
// developer makes them bored of every other recreation type, so vanilla's random recreation choice can only pick snorkeling.
// The runner tops recreation up to full below 0.3, so readings start above that.
public class RecreationBatch : Batch
{
    private const int Width = 26, Height = 11, Land = 4;
    private const float WarmSea = 20f;
    // In-water ticks each snorkeler's gain is compared over.
    private const int CompareTicks = 1500;

    public override string Id => "spearfishing-recreation";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.snorkeling-trip", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.snorkel-gains-more", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.tired-snorkeler-heads-home", Levels.Mechanical),
        new PlannedCase("spearfishing.swimming-off-no-snorkeling", Levels.Mechanical),
        new PlannedCase("spearfishing.work-trip-raises-recreation", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.dry-snorkel-more-dives", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.rebreather-shorter-cycles", Levels.PlayerWorkflow),
    };

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    private static bool OnDryLand(Pawn pawn) => pawn.Spawned && SpearfishingUtility.IsDryLand(pawn.Map, pawn.Position);

    private static bool InWater(Pawn pawn) => pawn.Spawned && pawn.Position.GetTerrain(pawn.Map).IsWater;

    private static float Joy(Pawn pawn) => pawn.needs.joy.CurLevel;

    private static float Tolerance(Pawn pawn) => pawn.needs.joy.tolerances[SpearfishingDefOf.Spearfishing_Swimming];

    private static float SkillXp(Pawn pawn) =>
        pawn.skills.skills.Sum(s => s.XpTotalEarned + s.xpSinceLastLevel);

    private static int FishOnMap(Map map) =>
        map.listerThings.ThingsOfDef(SpearfishingDefOf.Spearfishing_RawFish).Sum(t => t.stackCount) +
        map.mapPawns.AllPawnsSpawned.Sum(p => p.inventory?.innerContainer.TotalStackCountOfDef(SpearfishingDefOf.Spearfishing_RawFish) ?? 0);

    private static Pawn Diver(BatchContext ctx, IntVec3 cell)
    {
        var pawn = Kit.Worker(ctx, cell, SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        pawn.equipment.DestroyAllEquipment();
        var spear = (ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear);
        spear.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        pawn.equipment.AddEquipment(spear);
        pawn.inventory.DestroyAll();
        ctx.Setup($"Developer equipped {pawn.LabelShort} with a normal pole spear and emptied their inventory");
        return pawn;
    }

    // A colonist with no weapon, every hour recreation, bored of every recreation type but swimming.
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
                  $"made them bored of the {others.Count} other recreation types ({others.Count(k => pawn.needs.joy.tolerances.BoredOf(k))} now bored)");
        return pawn;
    }

    private static void Wear(BatchContext ctx, Pawn pawn, params ThingDef[] defs)
    {
        foreach (var def in defs)
        {
            var thing = (Apparel)ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
            pawn.apparel.Wear(thing, dropReplacedApparel: false);
        }
        ctx.Setup($"Developer put {string.Join(", ", defs.Select(d => d.defName))} on {pawn.LabelShort}");
    }

    // One sea trip by `pawn` of driver type T, from the tick it starts to the tick the pawn is ashore with it over.
    private sealed class Trip
    {
        public int Ticks, Dives, Rolls, Freedives, TurnTick = -1, TopUps, WaterTicks, MaxCellsOffShore = -1, SessionTicks = -1, TicksInWaterAtTurn = -1;
        public float JoyAtStart = -1f, JoyAtEnd = -1f, JoyGained, JoyAtTurn = -1f, JoyInWaterWindow;
        public int WindowTicks;
        public DiveSafety.Exit ExitOnTurn = DiveSafety.Exit.None;
        public bool Seen, OtherTrip, WasSubmerged;
        public JobDef JobDef;
        public TimeAssignmentDef AssignmentAtStart;
        public readonly List<IntVec3> Spots = new();
        private float lastJoy = -1f;
        private bool lastInWater;
        private readonly System.Func<IntVec3, int> offShore;

        public Trip(System.Func<IntVec3, int> offShore = null) => this.offShore = offShore;

        public void Watch<T>(BatchContext ctx, Pawn pawn) where T : JobDriver_SeaTrip
        {
            float joy = Joy(pawn);
            var driver = pawn.jobs.curDriver as JobDriver_SeaTrip;
            if (lastJoy >= 0f)
            {
                float step = joy - lastJoy;
                if (step > 0.1f) TopUps++;
                else if (Seen && JoyAtEnd < 0f)
                {
                    if (step > 0f) JoyGained += step;
                    // Gain over the first CompareTicks ticks in the water on this trip, the tick's step included.
                    if (lastInWater && WindowTicks < CompareTicks && driver is T)
                    {
                        JoyInWaterWindow += step;
                        WindowTicks++;
                    }
                }
            }
            lastJoy = joy;
            lastInWater = InWater(pawn);
            if (driver != null && driver is not T) OtherTrip = true;
            if (driver is T d)
            {
                if (!Seen)
                {
                    Seen = true;
                    JoyAtStart = joy;
                    JobDef = d.job.def;
                    AssignmentAtStart = pawn.timetable?.CurrentAssignment;
                }
                Ticks++;
                if (InWater(pawn)) WaterTicks++;
                if (offShore != null && d.Spot.IsValid) MaxCellsOffShore = System.Math.Max(MaxCellsOffShore, offShore(d.Spot));
                if (d is JobDriver_Snorkel s) SessionTicks = s.SessionTicks;
                if (d.Submerged && !WasSubmerged)
                {
                    if (d is JobDriver_DiveTrip) Dives++;
                    else Freedives++;
                    Spots.Add(d.Spot);
                }
                WasSubmerged = d.Submerged;
                if (d is JobDriver_DiveTrip dt) Rolls = dt.CatchRolls;
                if (TurnTick < 0 && d.HeadingHome)
                {
                    TurnTick = ctx.Now;
                    JoyAtTurn = joy;
                    ExitOnTurn = d.SafetyExit;
                    TicksInWaterAtTurn = (d as JobDriver_Snorkel)?.TicksInWater ?? -1;
                }
            }
            else if (Seen && JoyAtEnd < 0f) JoyAtEnd = joy;
        }

        // The wait ends on the tick the pawn is ashore with the trip over, before that tick's reading.
        public void Finish(Pawn pawn)
        {
            if (Seen && JoyAtEnd < 0f) JoyAtEnd = Joy(pawn);
        }

        public bool Over(Pawn pawn) => Seen && pawn.jobs.curDriver is not JobDriver_SeaTrip && OnDryLand(pawn);

        public float GainPerWaterTick => WindowTicks > 0 ? JoyInWaterWindow / WindowTicks : 0f;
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
        int shoreX = inside.minX + Land - 1;
        int OffShore(IntVec3 c) => c.x - shoreX;
        var land = inside.Cells.Where(c => c.x <= shoreX).ToList();
        var sea = inside.Cells.Where(c => c.x > shoreX).ToList();
        foreach (var c in sea) map.terrainGrid.SetTerrain(c, TerrainDefOf.WaterOceanDeep);
        Find.Selector.ClearSelection();
        var stockpile = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(stockpile);
        foreach (var c in land.Where(c => c.x == inside.minX)) stockpile.AddCell(c);
        ctx.Setup($"Developer walled {area} in steel, painted {sea.Count} cells of WaterOceanDeep beside {land.Count} land cells " +
                  $"(sea 1 to {sea.Max(OffShore)} cells off shore), no spearfishing zone yet, and made a {stockpile.Cells.Count}-cell stockpile on the land's outer column");

        var snorkelers = new List<Pawn>();
        void DraftAll()
        {
            foreach (var p in snorkelers) if (p.Spawned && !p.Drafted) p.drafter.Drafted = true;
        }
        var first = Snorkeler(ctx, new IntVec3(inside.minX + 1, 0, inside.minZ + 1));
        snorkelers.Add(first);
        if (!Kit.Require(ctx, "spearfishing.snorkeling-trip",
                (WavesBridge.SwimmingOn, "Waves swimming is on"),
                (!SpearfishingUtility.AnyZone(map), "there is no spearfishing zone"),
                (SpearfishingUtility.Spear(first) == null, "the snorkeler has no spear"),
                (first.CanReach(sea.Last(), PathEndMode.OnCell, Danger.Some), "the snorkeler can swim to the far side of the sea"),
                (!first.needs.joy.tolerances.BoredOf(SpearfishingDefOf.Spearfishing_Swimming), "the snorkeler is not bored of swimming")))
        {
            Kit.SkipRemaining(ctx, this, "the setup failed", CoverageReasons.Blocked);
            yield break;
        }

        try
        {
            TestTemperature.SetValue(null, WarmSea);
            ctx.Setup($"Developer set Waves' test temperature (the sea) to {WarmSea:0.#} C");

            // The headline workflow: low recreation in recreation time, no spear, no zone.
            {
                const string id = "spearfishing.snorkeling-trip";
                first.needs.joy.CurLevel = 0.4f;
                ctx.Setup($"Developer set {first.LabelShort}'s recreation to 0.4; swimming tolerance {Tolerance(first):0.000}");
                int fishBefore = FishOnMap(map);
                float lastXp = SkillXp(first), xpGained = 0f, toleranceBefore = Tolerance(first);
                // Rises only: a high skill's daily decay lowers experience during the trip, and that isn't a gain.
                void WatchXp()
                {
                    float xp = SkillXp(first);
                    if (xp > lastXp) xpGained += xp - lastXp;
                    lastXp = xp;
                }
                var trip = new Trip(OffShore);
                var wait = Wait.Until(() => trip.Over(first), 12000, Kit.All(Kit.KeepRested(first), () => trip.Watch<JobDriver_Snorkel>(ctx, first), WatchXp));
                wait.While(() => first.Dead || first.Downed ? $"the snorkeler was {(first.Dead ? "killed" : "downed")}" : null);
                yield return wait;
                trip.Finish(first);
                int fish = FishOnMap(map) - fishBefore;
                WatchXp();
                float toleranceRise = Tolerance(first) - toleranceBefore;
                ctx.Begin(id).Subject(first)
                    .Expect("tripTaken", true).Expect("job", SnorkelDefOf.Spearfishing_Snorkeling.defName).Expect("assignment", "Joy")
                    .Expect("tripEnded", true).Expect("joyRise", "> 0").Expect("swimmingToleranceRise", "> 0").Expect("fishCaught", 0)
                    .Expect("skillXpGained", "<= 0 (skills may decay)").Expect("freedives", "> 0").Expect("maxSpotCellsOffShore", $"<= {DiveRules.SnorkelMaxCellsFromShore}")
                    .Expect("ticksInWaterAtTurn", $"<= session {DiveRules.TicksPerHour} (+ one check)")
                    .Observe("tripTaken", trip.Seen).Observe("job", trip.JobDef?.defName ?? "none").Observe("assignment", trip.AssignmentAtStart?.defName ?? "none")
                    .Observe("tripEnded", !wait.TimedOut).Observe("ticksOnTrip", trip.Ticks).Observe("ticksInWater", trip.WaterTicks)
                    .Observe("freedives", trip.Freedives).Observe("maxSpotCellsOffShore", trip.MaxCellsOffShore)
                    .Observe("joyAtStart", trip.JoyAtStart.ToString("0.0000")).Observe("joyAtEnd", trip.JoyAtEnd.ToString("0.0000"))
                    .Observe("joyRise", (trip.JoyAtEnd - trip.JoyAtStart).ToString("0.0000")).Observe("joyAtTurn", trip.JoyAtTurn.ToString("0.0000"))
                    .Observe("swimmingToleranceRise", toleranceRise.ToString("0.0000")).Observe("fishCaught", fish).Observe("skillXpGained", xpGained)
                    .Observe("sessionTicks", trip.SessionTicks).Observe("ticksInWaterAtTurn", trip.TicksInWaterAtTurn)
                    .Observe("safetyExit", trip.ExitOnTurn.ToString()).Observe("otherTrip", trip.OtherTrip).Observe("runnerTopUps", trip.TopUps)
                    .Check(trip.Seen && !wait.TimedOut && !trip.OtherTrip && trip.JobDef == SnorkelDefOf.Spearfishing_Snorkeling &&
                           trip.AssignmentAtStart == TimeAssignmentDefOf.Joy && trip.JoyAtEnd > trip.JoyAtStart && toleranceRise > 0f &&
                           fish == 0 && xpGained <= 0f && trip.Freedives > 0 && trip.MaxCellsOffShore >= 1 &&
                           trip.MaxCellsOffShore <= DiveRules.SnorkelMaxCellsFromShore && trip.TopUps == 0,
                        "the colonist did not go snorkeling, gain recreation and come home with nothing caught");
                DraftAll();
            }

            // Two fresh snorkelers at once, one with the best snorkeling gear (the rebreather and the low-volume mask) and a helmet.
            // Ticket 39 made this the one in-game check that snorkel gear raises recreation; the wooden and dry snorkels' offsets
            // are rows of spearfishing.gear-defs.
            {
                const string id = "spearfishing.snorkel-gains-more";
                var bare = Snorkeler(ctx, new IntVec3(inside.minX + 1, 0, inside.maxZ - 1));
                var geared = Snorkeler(ctx, new IntVec3(inside.minX + 2, 0, inside.maxZ - 1));
                snorkelers.Add(bare);
                snorkelers.Add(geared);
                var helmet = Kit.Def("Apparel_SimpleHelmet");
                var gear = new[] { DiveGearDefOf.Spearfishing_LowVolumeMask, RebreatherDefOf.Spearfishing_Rebreather, helmet };
                Wear(ctx, geared, gear);
                bool allWorn = gear.All(d => geared.apparel.WornApparel.Any(a => a.def == d));
                bool pairwise = gear.All(a => gear.All(b => a == b || ApparelUtility.CanWearTogether(a, b, geared.RaceProps.body)));
                float enjoyBare = bare.GetStatValue(SnorkelDefOf.Spearfishing_SnorkelingEnjoyment), enjoyGeared = geared.GetStatValue(SnorkelDefOf.Spearfishing_SnorkelingEnjoyment);
                float sessionBare = bare.GetStatValue(SnorkelDefOf.Spearfishing_SnorkelingSession), sessionGeared = geared.GetStatValue(SnorkelDefOf.Spearfishing_SnorkelingSession);
                bare.needs.joy.CurLevel = geared.needs.joy.CurLevel = 0.35f;
                ctx.Setup($"Developer set both snorkelers' recreation to 0.35; swimming tolerance {Tolerance(bare):0.000} and {Tolerance(geared):0.000}");
                var tripBare = new Trip();
                var tripGeared = new Trip();
                var wait = Wait.Until(() => tripBare.Over(bare) && tripGeared.Over(geared), 15000,
                    Kit.All(Kit.KeepRested(bare), Kit.KeepRested(geared), () => tripBare.Watch<JobDriver_Snorkel>(ctx, bare), () => tripGeared.Watch<JobDriver_Snorkel>(ctx, geared)));
                wait.While(() => bare.Downed || geared.Downed ? "a snorkeler was downed" : null);
                yield return wait;
                tripBare.Finish(bare);
                tripGeared.Finish(geared);
                float ratio = tripBare.GainPerWaterTick > 0f ? tripGeared.GainPerWaterTick / tripBare.GainPerWaterTick : 0f;
                ctx.Begin(id).Subject(geared)
                    .Expect("allWorn", true).Expect("canWearTogether", true).Expect("enjoyment", "1 and 1.6").Expect("session", "1 and 2 h")
                    .Expect("gainPerWaterTickRatio", "about 1.6 (> 1.3)").Expect("bothTripsEnded", true)
                    .Expect("geared session ticks", 5000).Expect("bare session ticks", 2500)
                    .Observe("allWorn", allWorn).Observe("canWearTogether", pairwise)
                    .Observe("worn", string.Join(", ", geared.apparel.WornApparel.Select(a => a.def.defName)))
                    .Observe("enjoyment", $"{enjoyBare:0.00} and {enjoyGeared:0.00}").Observe("session", $"{sessionBare:0.00} and {sessionGeared:0.00} h")
                    .Observe("bare gainPerWaterTick", tripBare.GainPerWaterTick.ToString("0.000000")).Observe("geared gainPerWaterTick", tripGeared.GainPerWaterTick.ToString("0.000000"))
                    .Observe("compareWindowTicks", $"{tripBare.WindowTicks} and {tripGeared.WindowTicks}")
                    .Observe("gainPerWaterTickRatio", ratio.ToString("0.000"))
                    .Observe("bare session ticks", tripBare.SessionTicks).Observe("geared session ticks", tripGeared.SessionTicks)
                    .Observe("ticksInWaterAtTurn", $"{tripBare.TicksInWaterAtTurn} and {tripGeared.TicksInWaterAtTurn}")
                    .Observe("joyRise", $"{tripBare.JoyAtEnd - tripBare.JoyAtStart:0.0000} and {tripGeared.JoyAtEnd - tripGeared.JoyAtStart:0.0000}")
                    .Observe("exits", $"{tripBare.ExitOnTurn} and {tripGeared.ExitOnTurn}").Observe("bothTripsEnded", !wait.TimedOut)
                    .Observe("runnerTopUps", tripBare.TopUps + tripGeared.TopUps)
                    .Check(allWorn && pairwise && Kit.Near(enjoyBare, 1f, 0.001f) && Kit.Near(enjoyGeared, 1.6f, 0.001f) &&
                           tripBare.SessionTicks == 2500 && tripGeared.SessionTicks == 5000 && !wait.TimedOut &&
                           tripBare.WindowTicks >= CompareTicks && tripGeared.WindowTicks >= CompareTicks && ratio > 1.3f &&
                           tripBare.TopUps + tripGeared.TopUps == 0,
                        "the rebreather and mask did not raise recreation per tick and the session limit, or the gear could not be worn together");
                DraftAll();
            }

            // A fresh snorkeler whose Rest is lowered to just above the swim-home margin once at sea.
            Pawn tired = Snorkeler(ctx, new IntVec3(inside.minX + 2, 0, inside.minZ + 1));
            snorkelers.Add(tired);
            {
                const string id = "spearfishing.tired-snorkeler-heads-home";
                tired.needs.joy.CurLevel = 0.35f;
                var outbound = Wait.Until(() => tired.jobs.curDriver is JobDriver_Snorkel d && !d.HeadingHome && InWater(tired) && d.AtDiveSpot,
                    8000, Kit.KeepRested(tired));
                yield return outbound;
                if (outbound.TimedOut)
                    ctx.Begin(id).Subject(tired).SetupFailed("the snorkeler was not at a spot at sea within 8,000 ticks");
                else
                {
                    var shore = SpearfishingUtility.ShoreCellNear(tired);
                    float margin = DiveSafety.RestToReachShore(tired, shore);
                    float setTo = margin + 0.02f;
                    tired.needs.rest.CurLevel = setTo;
                    ctx.Setup($"{tired.LabelShort} snorkeling at {tired.Position}, {tired.Position.DistanceTo(shore):0.0} cells from shore {shore}; " +
                              $"the safety margin reads {margin:0.000} Rest; developer lowered Rest to {setTo:0.000}");
                    int lowered = ctx.Now, headedTick = -1;
                    var exit = DiveSafety.Exit.None;
                    bool downed = false;
                    float restAshore = -1f;
                    var home = Wait.Until(() => tired.jobs.curDriver is not JobDriver_SeaTrip && OnDryLand(tired), 6000, () =>
                    {
                        downed |= tired.Downed;
                        if (headedTick < 0 && tired.jobs.curDriver is JobDriver_Snorkel d && d.HeadingHome)
                        {
                            headedTick = ctx.Now;
                            exit = d.SafetyExit;
                        }
                    });
                    yield return home;
                    if (OnDryLand(tired)) restAshore = tired.needs.rest.CurLevel;
                    ctx.Begin(id).Subject(tired)
                        .Expect("headedHome", true).Expect("exit", "Tired").Expect("reachedShore", true).Expect("downed", false).Expect("restAshore", "> 0.01")
                        .Observe("margin", margin.ToString("0.000")).Observe("restSetTo", setTo.ToString("0.000"))
                        .Observe("headedHome", headedTick >= 0).Observe("exit", exit.ToString()).Observe("ticksToTurn", headedTick < 0 ? -1 : headedTick - lowered)
                        .Observe("reachedShore", !home.TimedOut).Observe("downed", downed).Observe("restAshore", restAshore.ToString("0.000"))
                        .Check(headedTick >= 0 && exit == DiveSafety.Exit.Tired && !home.TimedOut && !downed && restAshore > 0.01f,
                            "the tired snorkeler did not head home for Rest, or did not reach shore on their feet");
                }
            }

            // Waves' swimming off: nobody snorkels. Waves' setting is internal to Waves; the developer flips it the way its
            // settings window does and restores it after.
            {
                const string id = "spearfishing.swimming-off-no-snorkeling";
                tired.needs.rest.CurLevelPercentage = 1f;
                tired.needs.joy.CurLevel = 0.35f;
                var giver = DefDatabase<JoyGiverDef>.GetNamed("Spearfishing_Snorkeling").Worker;
                bool offeredWithSwimming = giver.TryGiveJob(tired) != null;
                var settings = AccessTools.PropertyGetter("RimWorldWaves.WavesMod:Settings")?.Invoke(null, null); // not translated
                var swimming = settings == null ? null : AccessTools.Field(settings.GetType(), "swimming");
                var apply = AccessTools.Method("RimWorldWaves.WavesMod:ApplyChanges");
                if (Kit.Require(ctx, id,
                        (OnDryLand(tired) && !tired.Downed, "the snorkeler is ashore on their feet"),
                        (swimming != null && apply != null, "Waves' swimming setting and ApplyChanges were found"),
                        (offeredWithSwimming, "with swimming on, the snorkeler is offered snorkeling")))
                {
                    int tripTicks = 0;
                    try
                    {
                        swimming.SetValue(settings, false);
                        apply.Invoke(null, null);
                        ctx.Setup("Developer turned Waves' swimming setting off and applied it as the settings window does");
                        bool offered = giver.TryGiveJob(tired) != null;
                        yield return Wait.Ticks(2500, Kit.All(Kit.KeepRested(tired), () =>
                        {
                            if (tired.jobs.curDriver is JobDriver_SeaTrip) tripTicks++;
                        }));
                        ctx.Begin(id).Subject(tired)
                            .Expect("bridgeReportsSwimming", false).Expect("giverOffersJob", false).Expect("ticksSnorkeling", 0)
                            .Observe("bridgeReportsSwimming", WavesBridge.SwimmingOn).Observe("giverOffersJob", offered).Observe("ticksSnorkeling", tripTicks)
                            .Observe("assignment", tired.timetable.CurrentAssignment.defName)
                            .Check(!WavesBridge.SwimmingOn && !offered && tripTicks == 0, "a colonist was offered or went snorkeling with Waves' swimming off");
                    }
                    finally
                    {
                        swimming.SetValue(settings, true);
                        apply.Invoke(null, null);
                        ctx.Setup("Developer turned Waves' swimming setting back on");
                    }
                }
                DraftAll();
            }

            // A work trip by a diver, with the snorkelers drafted ashore and out of the way.
            {
                const string id = "spearfishing.work-trip-raises-recreation";
                new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(sea);
                var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
                var worker = Diver(ctx, new IntVec3(inside.minX + 3, 0, inside.maxZ - 1));
                worker.needs.joy.CurLevel = 0.5f;
                ctx.Setup($"Developer drafted the snorkelers on land, zoned {zone?.Cells.Count ?? 0} sea cells and set {worker.LabelShort}'s " +
                          $"recreation to 0.5 (swimming tolerance {Tolerance(worker):0.000})");
                float toleranceBefore = Tolerance(worker);
                var trip = new Trip();
                var wait = Wait.Until(() => trip.Over(worker), 30000, Kit.All(Kit.KeepRested(worker), () => trip.Watch<JobDriver_Spearfish>(ctx, worker)));
                wait.While(() => worker.Dead || worker.Downed ? $"the diver was {(worker.Dead ? "killed" : "downed")}" : null);
                yield return wait;
                trip.Finish(worker);
                float toleranceRise = Tolerance(worker) - toleranceBefore;
                // Each catch roll adds WorkRecreationPerRoll, less tolerance; nothing else on a work trip adds recreation. Recreation
                // holds level while the diver is in the water, so the trip ends up even when it goes to well-stocked water far
                // out (one such trip used to end 0.0011 down).
                float perRoll = trip.Rolls > 0 ? trip.JoyGained / trip.Rolls : 0f;
                ctx.Begin(id).Subject(worker)
                    .Expect("tripEnded", true).Expect("joyRise", "> 0").Expect("joyGained", "> 0").Expect("swimmingToleranceRise", "> 0")
                    .Expect("joyGainedPerRoll", $"about {DiveRules.WorkRecreationPerRoll} (less tolerance)")
                    .Observe("tripEnded", !wait.TimedOut).Observe("job", trip.JobDef?.defName ?? "none").Observe("ticksOnTrip", trip.Ticks).Observe("dives", trip.Dives).Observe("catchRolls", trip.Rolls)
                    .Observe("joyAtStart", trip.JoyAtStart.ToString("0.0000")).Observe("joyAtEnd", trip.JoyAtEnd.ToString("0.0000"))
                    .Observe("joyRise", (trip.JoyAtEnd - trip.JoyAtStart).ToString("0.0000")).Observe("joyGained", trip.JoyGained.ToString("0.0000"))
                    .Observe("joyGainedPerRoll", perRoll.ToString("0.00000")).Observe("swimmingToleranceRise", toleranceRise.ToString("0.00000"))
                    .Observe("runnerTopUps", trip.TopUps)
                    .Check(zone != null && trip.Seen && !wait.TimedOut && trip.JobDef == SpearfishingDefOf.Spearfishing_Spearfish && trip.Rolls > 0 &&
                           trip.JoyAtEnd > trip.JoyAtStart && trip.JoyGained > 0f && toleranceRise > 0f &&
                           perRoll > DiveRules.WorkRecreationPerRoll * 0.5f && perRoll <= DiveRules.WorkRecreationPerRoll + 0.0001f &&
                           trip.TopUps == 0,
                        "the diver's recreation did not end the work trip higher than it started");
            }

            // Gear tiers ticket 04: everyone so far is drafted ashore with spearfishing off, out of the way of the dry snorkel's cases.
            foreach (var p in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                if (p.workSettings.GetPriority(SpearfishingDefOf.Spearfishing) > 0) p.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
                if (!p.Drafted) p.drafter.Drafted = true;
            }
            ctx.Setup("Developer drafted every colonist so far and set their Spearfishing priority to 0");
            foreach (var wait in DrySnorkelMoreDives(ctx, inside)) yield return wait;
            // Gear tiers ticket 09: the rebreather against the dry snorkel, in the same way.
            foreach (var wait in RebreatherShorterCycles(ctx, inside)) yield return wait;
        }
        finally
        {
            TestTemperature.SetValue(null, null);
            ctx.Setup("Developer cleared Waves' test temperature");
        }
    }

    // ---- Dry snorkel (gear tiers ticket 04) ------------------------------------------------------------------------------
    // Expected behaviour: .scratch/gear-tiers/issues/04-dry-snorkel-and-surface-rest.md and the gear tiers spec. The dry
    // snorkel raises snorkeling enjoyment to 1.5 and the session to 1.8 hours (the wooden snorkel: 1.35 and 1.6), and lowers
    // the surface rest factor to 0.75, so a spear diver rests 0.375 of each dive instead of 0.5 and makes more dives in the
    // same time. Both cases run in the warm sea of the try block above, with every earlier pawn drafted ashore.

    // One diver's dives over a window: dive starts, ticks at the spot under the water and resting at the surface, and the
    // ticks from one dive's start to the next where the diver stayed at the spot between (a whole dive and its rest).
    private sealed class DiveCycles
    {
        public int Dives, SpotTicks, UnderTicks, SurfaceTicks, TripTicks;
        // Under and surface ticks inside the counted cycles only. Spot totals also hold a trip-ending dive with no rest after it,
        // which lowers their share by however many trips a full stringer ended.
        public int CycleUnderTicks, CycleSurfaceTicks;
        public readonly List<int> Cycles = new();
        private JobDriver_DiveTrip driver;
        private int lastStart = -1, underSinceStart, surfaceSinceStart;
        private bool wasUnder, unbroken;

        public void Watch(BatchContext ctx, Pawn pawn)
        {
            var d = pawn.jobs.curDriver as JobDriver_DiveTrip;
            if (d != driver)
            {
                driver = d;
                lastStart = -1;
                wasUnder = false;
            }
            if (d == null) return;
            TripTicks++;
            bool under = d.Submerged;
            if (d.AtDiveSpot)
            {
                SpotTicks++;
                if (under) { UnderTicks++; underSinceStart++; }
                else { SurfaceTicks++; surfaceSinceStart++; }
            }
            else unbroken = false;
            if (under && !wasUnder)
            {
                Dives++;
                if (lastStart >= 0 && unbroken)
                {
                    Cycles.Add(ctx.Now - lastStart);
                    // This tick's under count belongs to the new dive.
                    CycleUnderTicks += underSinceStart - 1;
                    CycleSurfaceTicks += surfaceSinceStart;
                }
                lastStart = ctx.Now;
                underSinceStart = 1;
                surfaceSinceStart = 0;
                unbroken = true;
            }
            wasUnder = under;
        }

        public float DivesPerSpotHour => SpotTicks > 0 ? Dives * (float)DiveRules.TicksPerHour / SpotTicks : 0f;
        public float MeanCycle => Cycles.Count > 0 ? (float)Cycles.Average() : 0f;
        public float SurfacePerUnder => CycleUnderTicks > 0 ? (float)CycleSurfaceTicks / CycleUnderTicks : 0f;
        public float SpotSurfacePerUnder => UnderTicks > 0 ? (float)SurfaceTicks / UnderTicks : 0f;
    }

    // Two spear divers on work trips at once in the same zone, one in the dry snorkel, both at Melee 0 (short, equal dives),
    // with Rest held full so no dive is cut for Rest and nobody turns home tired, and the timetable all work.
    private IEnumerable<Wait> DrySnorkelMoreDives(BatchContext ctx, CellRect inside) =>
        CompareDiveCycles(ctx, inside, "spearfishing.dry-snorkel-more-dives", null, "plain", 1f, DrySnorkelDefOf.Spearfishing_DrySnorkel, "dry", 0.75f, // not translated
            "the surface rest factor reads 1 without and 0.75 in the dry snorkel",
            "the diver in the dry snorkel did not rest a quarter less after each dive, or did not make more dives in the same time at the spot",
            refill: false);

    // Gear tiers ticket 09: the same comparison, the dry snorkel against the rebreather (factors 0.75 and 0.6, shares 0.375
    // and 0.3). The zone has been fished by the dry snorkel case, so its stock is refilled first.
    private IEnumerable<Wait> RebreatherShorterCycles(BatchContext ctx, CellRect inside) =>
        CompareDiveCycles(ctx, inside, "spearfishing.rebreather-shorter-cycles", DrySnorkelDefOf.Spearfishing_DrySnorkel, "dry", 0.75f, // not translated
            RebreatherDefOf.Spearfishing_Rebreather, "rebreather", 0.6f, // not translated
            "the surface rest factor reads 0.75 in the dry snorkel and 0.6 in the rebreather",
            "the diver in the rebreather did not rest 40% less after each dive, or did not make more dives at the spot than the one in the dry snorkel",
            refill: true);

    // Two spear divers on work trips at once in the same zone, diver A in `gearA` (null: none) and diver B in `gearB`, both at
    // Melee 0 (short, equal dives), with Rest held full so no dive is cut for Rest and nobody turns home tired, and the
    // timetable all work. B's back-to-back cycles must be the shorter. `nameA` and `nameB` name the outputs.
    private IEnumerable<Wait> CompareDiveCycles(BatchContext ctx, CellRect inside, string id, ThingDef gearA, string nameA, float expectFactorA,
        ThingDef gearB, string nameB, float expectFactorB, string factorRequirement, string failure, bool refill)
    {
        const int Window = 24000, MinCycles = 3;
        const float CycleTolerance = 0.03f, ShareTolerance = 0.03f;
        string capA = char.ToUpperInvariant(nameA[0]) + nameA.Substring(1);
        var map = ctx.Map;
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        if (refill)
        {
            var grid = MapComponent_FishStock.For(map);
            grid.RefillAll();
            ctx.Setup($"Developer refilled the sea's fish stock ({grid.BodiesBelowCapacity} bodies of water still below capacity)");
        }
        var divA = Diver(ctx, new IntVec3(inside.minX + 1, 0, inside.CenterCell.z + 2));
        var divB = Diver(ctx, new IntVec3(inside.minX + 2, 0, inside.CenterCell.z + 2));
        if (gearA != null) Wear(ctx, divA, gearA);
        Wear(ctx, divB, gearB);
        var divers = new[] { divA, divB };
        foreach (var p in divers)
            for (int h = 0; h < 24; h++) p.timetable.SetAssignment(h, TimeAssignmentDefOf.Work);
        float factorA = SpearfishingUtility.SurfaceRestFactor(divA), factorB = SpearfishingUtility.SurfaceRestFactor(divB);
        ctx.Setup($"Developer set both divers' timetables to work at every hour; surface rest factor {factorA:0.00} and {factorB:0.00}; " +
                  $"Rest is held full and Melee pinned at 0 every tick for a {Window:N0}-tick window");
        if (!Kit.Require(ctx, id,
                (zone != null && zone.WorthADive, "the spearfishing zone is there and worth a dive"),
                (Kit.Near(factorA, expectFactorA, 0.001f) && Kit.Near(factorB, expectFactorB, 0.001f), factorRequirement),
                (SpearfishingUtility.Spear(divA) != null && SpearfishingUtility.Spear(divB) != null, "both divers hold a spear")))
            yield break;

        void Hold()
        {
            foreach (var p in divers)
            {
                if (p.Dead) continue;
                if (p.needs?.rest != null) p.needs.rest.CurLevelPercentage = 1f;
                var melee = p.skills.GetSkill(SkillDefOf.Melee);
                melee.Level = 0;
                melee.xpSinceLastLevel = 0f;
            }
        }
        Hold();
        var cyclesA = new DiveCycles();
        var cyclesB = new DiveCycles();
        var window = Wait.Ticks(Window, Kit.All(Hold, () => cyclesA.Watch(ctx, divA), () => cyclesB.Watch(ctx, divB)));
        window.While(() => divers.FirstOrDefault(p => p.Dead || p.Downed) is Pawn down ? $"{down.LabelShort} was {(down.Dead ? "killed" : "downed")}" : null);
        yield return window;

        int diveTicks = DiveRules.DiveTicksFor(0, divA.GetStatValue(DiveGearDefOf.Spearfishing_DiveSuccess));
        int expectA = DiveRules.DiveCycleTicks(diveTicks, factorA), expectB = DiveRules.DiveCycleTicks(diveTicks, factorB);
        float shareRatio = cyclesA.DivesPerSpotHour > 0f ? cyclesB.DivesPerSpotHour / cyclesA.DivesPerSpotHour : 0f;
        bool NearCycle(DiveCycles c, int expect) => c.Cycles.Count >= MinCycles && System.Math.Abs(c.MeanCycle - expect) <= expect * CycleTolerance;
        var report = ctx.Begin(id).Subject(divA, divB)
            .Expect("surfaceRestFactor", $"{expectFactorA:0.##} and {expectFactorB:0.##}")
            .Expect($"{nameA}CycleTicks", $"{expectA} +/- {CycleTolerance:P0} over >= {MinCycles} back-to-back dives")
            .Expect($"{nameB}CycleTicks", $"{expectB} +/- {CycleTolerance:P0} over >= {MinCycles} back-to-back dives")
            .Expect($"{nameA}SurfacePerUnder", $"{DiveRules.SurfaceShare(factorA):0.000} +/- {ShareTolerance}")
            .Expect($"{nameB}SurfacePerUnder", $"{DiveRules.SurfaceShare(factorB):0.000} +/- {ShareTolerance}")
            .Expect($"{nameB}CycleShorterThan{capA}", true)
            .Expect("divesPerHourFromCycles", $"{(float)DiveRules.TicksPerHour / expectA:0.00} and {(float)DiveRules.TicksPerHour / expectB:0.00}")
            .Observe("surfaceRestFactor", $"{factorA:0.00} and {factorB:0.00}").Observe("diveTicksAtMelee0", diveTicks)
            .Observe($"{nameA}CycleTicks", cyclesA.MeanCycle.ToString("0.0")).Observe($"{nameB}CycleTicks", cyclesB.MeanCycle.ToString("0.0"))
            .Observe($"{nameA}Cycles", string.Join(", ", cyclesA.Cycles)).Observe($"{nameB}Cycles", string.Join(", ", cyclesB.Cycles))
            .Observe($"{nameA}SurfacePerUnder", cyclesA.SurfacePerUnder.ToString("0.000")).Observe($"{nameB}SurfacePerUnder", cyclesB.SurfacePerUnder.ToString("0.000"))
            // Over all spot time, trip-ending dives included: shown only.
            .Observe("spotSurfacePerUnder", $"{cyclesA.SpotSurfacePerUnder:0.000} and {cyclesB.SpotSurfacePerUnder:0.000}")
            .Observe("divesInWindow", $"{cyclesA.Dives} and {cyclesB.Dives}")
            .Observe("ticksAtSpot", $"{cyclesA.SpotTicks} and {cyclesB.SpotTicks}").Observe("ticksOnTrip", $"{cyclesA.TripTicks} and {cyclesB.TripTicks}")
            .Observe($"{nameB}CycleShorterThan{capA}", cyclesB.MeanCycle > 0f && cyclesB.MeanCycle < cyclesA.MeanCycle)
            .Observe("divesPerHourFromCycles", $"{(cyclesA.MeanCycle > 0f ? DiveRules.TicksPerHour / cyclesA.MeanCycle : 0f):0.00} and " +
                                               $"{(cyclesB.MeanCycle > 0f ? DiveRules.TicksPerHour / cyclesB.MeanCycle : 0f):0.00}")
            // Counted dives over spot time: noisier (a dive cut by a full stringer and a dive part done at the window's end), so shown only.
            .Observe("divesPerSpotHour", $"{cyclesA.DivesPerSpotHour:0.00} and {cyclesB.DivesPerSpotHour:0.00}")
            .Observe($"{nameB}DivesPerSpotHourAbove{capA}", cyclesB.DivesPerSpotHour > cyclesA.DivesPerSpotHour)
            .Observe("divesPerSpotHourRatio", shareRatio.ToString("0.000"))
            .Observe("zoneStockFraction", zone.FishStockFraction.ToString("0.00"))
            .Evidence("A cycle is the ticks from one dive's start to the next with the diver at the spot throughout; dives that end a trip " +
                      "(full stringer) are followed by the swim home, so they never count as a cycle.");
        if (window.Problem != null) { report.SetupFailed(window.Problem); yield break; }
        report.Check(NearCycle(cyclesA, expectA) && NearCycle(cyclesB, expectB) && cyclesB.MeanCycle < cyclesA.MeanCycle &&
                     System.Math.Abs(cyclesA.SurfacePerUnder - DiveRules.SurfaceShare(factorA)) <= ShareTolerance &&
                     System.Math.Abs(cyclesB.SurfacePerUnder - DiveRules.SurfaceShare(factorB)) <= ShareTolerance,
            failure);
        foreach (var p in divers) p.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        ctx.Setup("Developer set both divers' Spearfishing priority to 0, so no new trip starts");
    }
}
