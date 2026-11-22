using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldDevTests;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: ticket 07 and spec "Swimming speed", "Stats" and "Gear, first release". Wooden fins are craftable with no
// research, combine with ordinary clothing, raise swim speed and Waves' swimming stamina (Waves_SwimStamina, ticket 37; both shown
// in the stat panel), and a swimmer wearing them crosses the same deep water faster and loses less Rest than without them. The
// bridge's Rest drain for a finned swimmer is Waves' drain divided by that stamina.
//
// Mechanical setup: the harness has no coastal quickstart, so the developer paints one walled lane of WaterOceanDeep (which
// Waves counts as swim water without its shore field) with a land pad at each end. The walls leave no land detour. One swimmer
// crosses twice, first without fins and then with them, so nothing about the pawn differs between the crossings. Two different
// generated pawns once differed by 5% in land Move Speed (run 20261115-181638), most likely the glow grid reading differently
// at their two start cells. Before each crossing the swimmer is put back on the start pad and fully rested, and the race waits
// for full sun with time left for both crossings. The glow grid that StatPart_Glow reads may still read dark at the pad (in
// runs 20261115-183453 and -183507 Move Speed carried the 0.8 dark factor in full sun); that is fine, because both crossings
// share it, and land Move Speed and Rest fall rate are guarded equal across them. The glow factor can still differ between
// the two mid-lane reads of Move Speed in the sea (run 20261116-015541: 4.60 both times, the bare read at full light and the
// finned one at the 0.8 dark factor), so the ratio compares Move Speed with StatPart_Glow's factor divided out. Hypothermia is removed every tick so cold
// water slows neither crossing (the slower one would be penalised twice).
//
// Gear tiers tickets 02 and 08: plastic fins (swim speed and stamina +0.4) and long carbon fins (swim speed +0.6, stamina +0.5)
// on the same layer, never worn with another pair. Ticket 39 made the three pairs' stats rows of one case, spearfishing.fins-defs,
// and kept one crossing for the mechanism, with the best tier: the second crossing is in the long carbon fins.
public class FinsBatch : Batch
{
    private const string FinsDef = "Spearfishing_WoodenFins";
    private const string PlasticFinsDef = "Spearfishing_PlasticFins";
    private const string CarbonFinsDef = "Spearfishing_LongCarbonFins";
    private const int Width = 32, Height = 3, PadWidth = 3;
    // Each crossing takes about 2,600 ticks (about an hour); each starts between 07:00 and 14:00 so none reaches dusk.
    private const float EarliestHour = 7f, LatestHour = 14f, FullGlow = 0.5f;

    public override string Id => "spearfishing-fins";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.fins-craftable", Levels.Mechanical),
        new PlannedCase("spearfishing.fins-defs", Levels.Mechanical),
        new PlannedCase("spearfishing.fins-crossing", Levels.Mechanical),
    };

    private sealed class Crossing
    {
        public int StartTick, ArrivedTick = -1, DeepTicks, HypothermiaRemoved;
        public float LandMoveSpeed, RestFall, Glow, Hour;
        public float RestAtStart, RestAtArrival = -1f, RestEnterWater = -1f, RestLeaveWater = -1f;
        public float WaterMoveSpeed = -1f, WaterGlowFactor = 1f, SwimSpeed;
        public string WaterExplanation;
        public UntilWait Wait;
    }

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; Odyssey active {ModsConfig.OdysseyActive}; Biotech active {ModsConfig.BiotechActive}");
        var fins = Kit.Def(FinsDef);

        Craftable(ctx, fins);

        var area = Kit.Area(ctx, Width, Height);
        var sea = TerrainDefOf.WaterOceanDeep;
        // Row 1 is the lane; rows 0 and 2 and both end columns are wall.
        int waterFrom = area.minX + 1 + PadWidth, waterTo = area.maxX - 1 - PadWidth;
        foreach (var c in area.Cells.Where(c => c.z == area.minZ + 1 && c.x >= waterFrom && c.x <= waterTo))
            map.terrainGrid.SetTerrain(c, sea);
        int walls = 0;
        foreach (var c in area.Cells.Where(c => c.z != area.minZ + 1 || c.x == area.minX || c.x == area.maxX))
        {
            Kit.Place(ctx, ThingDefOf.Wall, c, Rot4.North, ThingDefOf.Steel, quiet: true);
            walls++;
        }
        ctx.Setup($"Developer painted a lane of {sea.defName} from x={waterFrom} to x={waterTo} ({waterTo - waterFrom + 1} cells) in {area}, " +
                  $"with {PadWidth}-cell land pads at each end; god-mode placed {walls} steel walls around the lane");

        var start = new IntVec3(area.minX + 1, 0, area.minZ + 1);
        var dest = new IntVec3(area.maxX - 1, 0, start.z);
        var pawn = Spawn(ctx, start);

        // Stats without fins, then with each pair in turn on the same pawn: one table-driven case (ticket 39).
        var speed = SwimSpeedStat;
        var endurance = StaminaStat;
        float bareSpeed = pawn.GetStatValue(speed), bareEndurance = pawn.GetStatValue(endurance);
        float bareDrain = WavesBridge.DeepWaterRestDrainPerTick(pawn);
        bool shownBare = speed.Worker.ShouldShowFor(StatRequest.For(pawn));
        int apparelBefore = pawn.apparel.WornApparelCount;
        var defs = new DefTable();
        Apparel carbonThing = null;
        // Expected offsets from the gear tiers spec; the wooden fins' are read from their def and must be positive.
        foreach (var (def, speedOffset, staminaOffset) in new (ThingDef, float?, float?)[] { (fins, null, null), (Kit.Def(PlasticFinsDef), 0.4f, 0.4f), (Kit.Def(CarbonFinsDef), 0.6f, 0.5f) })
        {
            var thing = (Apparel)ThingMaker.MakeThing(def);
            pawn.apparel.Wear(thing, dropReplacedApparel: false, locked: true);
            FinRows(defs, def, speedOffset, staminaOffset, pawn, bareSpeed, bareEndurance, bareDrain, shownBare, apparelBefore);
            pawn.apparel.Unlock(thing);
            pawn.apparel.Remove(thing);
            if (def.defName == CarbonFinsDef) carbonThing = thing;
            else thing.Destroy();
        }
        defs.Report(ctx.Begin("spearfishing.fins-defs").Subject(pawn), "fins");
        ctx.Setup($"Developer put each pair of fins on {pawn.LabelShort} in turn for the stat readings, then took them off for the first crossing");

        // Crossing 1: without fins.
        var bare = new Crossing();
        var day = Daylight(map);
        yield return day;
        if (day.TimedOut)
        {
            ctx.Begin("spearfishing.fins-crossing").Subject(pawn).SetupFailed("no full daylight between 07:00 and 14:00 within a day");
            yield break;
        }
        Prepare(ctx, pawn, start, dest, bare, "without fins");
        bare.Wait = Cross(ctx, pawn, dest, sea, (waterFrom + waterTo) / 2, bare);
        yield return bare.Wait.While(() => Problem(pawn, dest));
        if (bare.Wait.TimedOut || bare.Wait.Problem != null)
        {
            string why = bare.Wait.TimedOut ? "the swimmer did not reach the far pad without fins" : "first crossing: " + bare.Wait.Problem;
            ctx.Begin("spearfishing.fins-crossing").Subject(pawn).SetupFailed(why);
            yield break;
        }

        // Crossing 2: the same pawn in the best fins, the long carbon fins. Ticket 39 keeps one crossing for the mechanism; the
        // wooden and plastic fins are checked by their stat and Rest drain rows.
        pawn.apparel.Wear(carbonThing, dropReplacedApparel: false, locked: true);
        ctx.Setup($"Developer put {carbonThing.LabelCap} on {pawn.LabelShort}");
        var finned = new Crossing();
        yield return Daylight(map);
        Prepare(ctx, pawn, start, dest, finned, "in long carbon fins");
        finned.Wait = Cross(ctx, pawn, dest, sea, (waterFrom + waterTo) / 2, finned);
        yield return finned.Wait.While(() => Problem(pawn, dest));
        Report(ctx, pawn, bare, finned);
    }

    private static StatDef SwimSpeedStat => SwimStatDefOf.Spearfishing_SwimSpeed;
    private static StatDef StaminaStat => DefDatabase<StatDef>.GetNamed("Waves_SwimStamina"); // not translated

    // Waves' own Rest drain per tick in deep water at normal stamina, read from its public API; -1 if not found.
    private static float WavesRestDrainPerTick() =>
        HarmonyLib.AccessTools.PropertyGetter("RimWorldWaves.WavesApi:RestDrainPerTick")?.Invoke(null, null) is float f ? f : -1f; // not translated

    // Full sun, early enough that both crossings end before dusk; waits through the night if needed. The sun is read from the
    // clock (GenCelestial), because the glow grid StatPart_Glow reads can lag during fast tick waits and never satisfy the wait.
    private static UntilWait Daylight(Map map) => Wait.Until(() =>
    {
        float hour = GenLocalDate.HourFloat(map);
        return hour >= EarliestHour && hour <= LatestHour && GenCelestial.CurCelestialSunGlow(map) >= FullGlow;
    }, 60000);

    private static void Prepare(BatchContext ctx, Pawn pawn, IntVec3 start, IntVec3 dest, Crossing c, string role)
    {
        if (pawn.Position != start)
        {
            pawn.pather.StopDead();
            pawn.Position = start;
            pawn.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
        }
        pawn.drafter.Drafted = true;
        pawn.needs.rest.CurLevel = pawn.needs.rest.MaxLevel;
        var h = pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia);
        if (h != null) pawn.health.RemoveHediff(h);
        var map = pawn.Map;
        c.Hour = GenLocalDate.HourFloat(map);
        c.Glow = map.glowGrid.GroundGlowAt(start);
        c.LandMoveSpeed = pawn.GetStatValue(StatDefOf.MoveSpeed);
        c.RestFall = pawn.GetStatValue(StatDefOf.RestFallRateFactor);
        c.SwimSpeed = pawn.GetStatValue(SwimSpeedStat);
        c.RestAtStart = pawn.needs.rest.CurLevel;
        c.StartTick = ctx.Now;
        ctx.Setup($"Developer put {pawn.LabelShort} on the start pad {start}, fully rested and drafted, for the crossing {role} at {c.Hour:0.0}h " +
                  $"(glow {c.Glow:0.00}, land Move Speed {c.LandMoveSpeed:0.000} c/s), and ordered a jog to the far pad");
        var job = JobMaker.MakeJob(JobDefOf.Goto, dest);
        job.locomotionUrgency = LocomotionUrgency.Jog;
        pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
    }

    private static UntilWait Cross(BatchContext ctx, Pawn pawn, IntVec3 dest, TerrainDef sea, int midX, Crossing c)
    {
        var wait = Wait.Until(() => c.ArrivedTick >= 0, 4000, () =>
        {
            var h = pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia);
            if (h != null) { pawn.health.RemoveHediff(h); c.HypothermiaRemoved++; }
        });
        wait.AfterTick += () =>
        {
            if (c.ArrivedTick >= 0) return;
            float rest = pawn.needs.rest.CurLevel;
            if (pawn.Position.GetTerrain(pawn.Map) == sea)
            {
                c.DeepTicks++;
                if (c.RestEnterWater < 0f) c.RestEnterWater = rest;
                if (pawn.Position.x == midX && c.WaterMoveSpeed < 0f)
                {
                    float glow = 1f;
                    foreach (var part in StatDefOf.MoveSpeed.parts.OfType<StatPart_Glow>()) part.TransformValue(StatRequest.For(pawn), ref glow);
                    c.WaterGlowFactor = glow;
                    c.WaterMoveSpeed = glow > 0f ? pawn.GetStatValue(StatDefOf.MoveSpeed) / glow : -1f;
                    c.WaterExplanation = StatDefOf.MoveSpeed.parts.OfType<StatPart_SwimSpeed>().FirstOrDefault()?.ExplanationPart(StatRequest.For(pawn));
                }
            }
            else if (c.RestEnterWater >= 0f && c.RestLeaveWater < 0f) c.RestLeaveWater = rest;
            if (pawn.Position == dest)
            {
                c.ArrivedTick = ctx.Now;
                c.RestAtArrival = rest;
            }
        };
        return wait;
    }

    private static string Problem(Pawn pawn, IntVec3 dest) =>
        pawn.Dead || pawn.Downed ? $"{pawn.LabelShort} is down" :
        !pawn.Drafted ? $"{pawn.LabelShort} was undrafted" :
        pawn.Position.z != dest.z ? $"{pawn.LabelShort} left the lane" : null;

    private static void Report(BatchContext ctx, Pawn pawn, Crossing bare, Crossing finned)
    {
        int ticksBare = bare.ArrivedTick - bare.StartTick, ticksFinned = finned.ArrivedTick - finned.StartTick;
        float lostBare = bare.RestAtStart - bare.RestAtArrival, lostFinned = finned.RestAtStart - finned.RestAtArrival;
        float rateBare = WaterRate(bare), rateFinned = WaterRate(finned);
        float speedRatio = bare.WaterMoveSpeed > 0f ? finned.WaterMoveSpeed / bare.WaterMoveSpeed : -1f;
        float expectedRatio = finned.SwimSpeed / bare.SwimSpeed;
        var check = ctx.Begin("spearfishing.fins-crossing").Subject(pawn)
            .Setup($"Same swimmer both times; hypothermia removed {bare.HypothermiaRemoved} and {finned.HypothermiaRemoved} times; " +
                   $"crossings started at {bare.Hour:0.0}h (glow {bare.Glow:0.00}) and {finned.Hour:0.0}h (glow {finned.Glow:0.00})")
            .Expect("landMoveSpeedEqual", true)
            .Expect("finnedArrivesFirst", true).Expect("finnedLosesLessRest", true).Expect("finnedLosesLessRestPerTickInWater", true)
            .Expect("waterMoveSpeedRatio", expectedRatio.ToString("0.000"))
            .Observe("landMoveSpeedWithoutFins", bare.LandMoveSpeed.ToString("0.000")).Observe("landMoveSpeedWithFins", finned.LandMoveSpeed.ToString("0.000"))
            .Observe("landMoveSpeedEqual", Kit.Near(bare.LandMoveSpeed, finned.LandMoveSpeed, 0.001f))
            .Observe("ticksWithoutFins", ticksBare).Observe("ticksWithFins", ticksFinned)
            .Observe("restLostWithoutFins", lostBare.ToString("0.0000")).Observe("restLostWithFins", lostFinned.ToString("0.0000"))
            .Observe("deepWaterTicksWithoutFins", bare.DeepTicks).Observe("deepWaterTicksWithFins", finned.DeepTicks)
            .Observe("restLostPerDeepTickWithoutFins", rateBare.ToString("0.000000")).Observe("restLostPerDeepTickWithFins", rateFinned.ToString("0.000000"))
            .Observe("waterMoveSpeedWithoutFins", bare.WaterMoveSpeed.ToString("0.000")).Observe("waterMoveSpeedWithFins", finned.WaterMoveSpeed.ToString("0.000"))
            .Observe("waterGlowFactorWithoutFins", bare.WaterGlowFactor.ToString("0.00")).Observe("waterGlowFactorWithFins", finned.WaterGlowFactor.ToString("0.00"))
            .Observe("waterMoveSpeedRatio", speedRatio.ToString("0.000"))
            .Observe("moveSpeedExplanationInWaterWithFins", finned.WaterExplanation ?? "none")
            .Observe("finnedArrivesFirst", ticksFinned < ticksBare).Observe("finnedLosesLessRest", lostFinned < lostBare)
            .Observe("finnedLosesLessRestPerTickInWater", rateFinned < rateBare);
        // Land Move Speed and Rest fall rate must match across the crossings, or the comparison measures something else.
        if (!Kit.Near(bare.LandMoveSpeed, finned.LandMoveSpeed, 0.001f) || !Kit.Near(bare.RestFall, finned.RestFall, 0.001f))
        {
            check.SetupFailed($"land Move Speed {bare.LandMoveSpeed:0.000}/{finned.LandMoveSpeed:0.000} c/s or Rest fall rate {bare.RestFall:0.000}/{finned.RestFall:0.000} differed between the crossings");
            return;
        }
        check.Check(!finned.Wait.TimedOut && ticksFinned < ticksBare && lostFinned < lostBare && rateFinned < rateBare &&
                    Kit.Near(speedRatio, expectedRatio, 0.005f) && finned.WaterExplanation != null,
            finned.Wait.TimedOut ? "the swimmer did not reach the far pad with fins" :
            "with fins the swimmer was not faster, did not lose less Rest, or Move Speed in the sea did not follow swim speed");
    }

    private static float WaterRate(Crossing c) =>
        c.DeepTicks > 0 && c.RestLeaveWater >= 0f ? (c.RestEnterWater - c.RestLeaveWater) / c.DeepTicks : -1f;

    private static void Craftable(BatchContext ctx, ThingDef fins)
    {
        var recipes = DefDatabase<RecipeDef>.AllDefsListForReading.Where(r => r.ProducedThingDef == fins).ToList();
        var recipe = recipes.FirstOrDefault();
        bool noResearch = recipe != null && recipe.researchPrerequisite == null && (recipe.researchPrerequisites == null || recipe.researchPrerequisites.Count == 0);
        bool atCraftingSpot = recipe?.recipeUsers?.Contains(Kit.Def("CraftingSpot")) == true;
        ctx.Begin("spearfishing.fins-craftable")
            .Expect("recipes", 1).Expect("researchNeeded", false).Expect("craftingSpot", true).Expect("availableNow", true)
            .Observe("recipes", recipes.Count).Observe("researchNeeded", !noResearch).Observe("craftingSpot", atCraftingSpot)
            .Observe("availableNow", recipe?.AvailableNow ?? false)
            .Observe("users", recipe == null ? "none" : string.Join(", ", recipe.AllRecipeUsers.Select(u => u.defName)))
            .Observe("ingredients", recipe == null ? "none" : string.Join(", ", recipe.ingredients.Select(i => i.Summary)))
            .Check(recipes.Count == 1 && noResearch && atCraftingSpot && recipe.AvailableNow,
                "wooden fins need research, have no recipe or cannot be made at a crafting spot");
    }

    // One pair of fins, worn by the swimmer: swim speed and Waves' swim stamina shown and raised by the def's offsets, the
    // bridge's Rest drain divided by that stamina, ordinary clothing kept, and never worn with another pair.
    private static void FinRows(DefTable defs, ThingDef fins, float? expectSpeed, float? expectStamina, Pawn pawn, float bareSpeed, float bareEndurance,
        float bareDrain, bool shownBare, int apparelBefore)
    {
        string item = fins.defName;
        var speed = SwimSpeedStat;
        var endurance = StaminaStat;
        // Waves hides its stamina at 100%, so only the finned reading has to show.
        bool shown = shownBare && speed.Worker.ShouldShowFor(StatRequest.For(pawn)) && endurance.Worker.ShouldShowFor(StatRequest.For(pawn));
        float wavesDrain = WavesRestDrainPerTick(), finDrain = WavesBridge.DeepWaterRestDrainPerTick(pawn);
        float speedOffset = fins.equippedStatOffsets.GetStatOffsetFromList(speed);
        float staminaOffset = fins.equippedStatOffsets.GetStatOffsetFromList(endurance);
        // Every other apparel def a human can wear: none may conflict with the fins, except other fins (gear tiers), which must.
        var finsLayer = fins.apparel.layers.FirstOrDefault();
        var otherFins = DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.IsApparel && d != fins && d.apparel.layers.Contains(finsLayer)).ToList();
        var conflicts = DefDatabase<ThingDef>.AllDefsListForReading
            .Where(d => d.IsApparel && d != fins && !otherFins.Contains(d) && !ApparelUtility.CanWearTogether(fins, d, BodyDefOf.Human))
            .Select(d => d.defName).ToList();
        var finsWornTogether = otherFins.Where(d => ApparelUtility.CanWearTogether(fins, d, BodyDefOf.Human)).Select(d => d.defName).ToList();
        float finSpeed = pawn.GetStatValue(speed), finEndurance = pawn.GetStatValue(endurance);
        if (expectSpeed is float s) defs.Near(item, "swimSpeedOffset", s, speedOffset);
        else defs.Row(item, "swimSpeedOffset", "> 0", speedOffset, speedOffset > 0f);
        if (expectStamina is float e) defs.Near(item, "swimStaminaOffset", e, staminaOffset);
        else defs.Row(item, "swimStaminaOffset", "> 0", staminaOffset, staminaOffset > 0f);
        defs.Is(item, "shownInStatPanel", true, shown)
            .Near(item, "swimSpeedWithout", 1f, bareSpeed).Near(item, "swimStaminaWithout", 1f, bareEndurance)
            .Near(item, "swimSpeedWith", 1f + speedOffset, finSpeed).Near(item, "swimStaminaWith", 1f + staminaOffset, finEndurance)
            .Row(item, "bridgeDrainWithout", "Waves' drain " + wavesDrain.ToString("0.00000000"), bareDrain.ToString("0.00000000"),
                wavesDrain > 0f && Kit.Near(bareDrain, wavesDrain, 1e-9f))
            .Row(item, "bridgeDrainWith", $"Waves' drain / {finEndurance:0.00}", finDrain.ToString("0.00000000"),
                wavesDrain > 0f && Kit.Near(finDrain, wavesDrain / finEndurance, 1e-9f))
            .Row(item, "clothingKeptWhenFinsWorn", apparelBefore, pawn.apparel.WornApparelCount - 1, pawn.apparel.WornApparelCount == apparelBefore + 1)
            .Row(item, "apparelConflictingWithFins", 0, conflicts.Count == 0 ? "0" : string.Join(", ", conflicts), conflicts.Count == 0)
            .Row(item, "otherFinsWearableTogether", 0, finsWornTogether.Count == 0 ? "0" : string.Join(", ", finsWornTogether), finsWornTogether.Count == 0)
            .Info(item, "otherFins", otherFins.Count == 0 ? "none" : string.Join(", ", otherFins.Select(d => d.defName)))
            .Info(item, "swimSpeedExplanation", speed.Worker.GetExplanationFull(StatRequest.For(pawn), ToStringNumberSense.Absolute, finSpeed).Replace("\n", " | "));
    }

    private static Pawn Spawn(BatchContext ctx, IntVec3 cell)
    {
        var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true,
            canGeneratePawnRelations: false, allowAddictions: false));
        foreach (var t in pawn.story.traits.allTraits.ToList()) pawn.story.traits.RemoveTrait(t);
        pawn.health.RemoveAllHediffs();
        pawn.apparel.DestroyAll();
        pawn.equipment?.DestroyAllEquipment();
        pawn.inventory?.DestroyAll();
        GenSpawn.Spawn(pawn, cell, ctx.Map);
        foreach (var name in new[] { "Apparel_Pants", "Apparel_BasicShirt" })
            pawn.apparel.Wear((Apparel)ThingMaker.MakeThing(Kit.Def(name), ThingDefOf.Cloth), dropReplacedApparel: false, locked: true);
        pawn.drafter.Drafted = true;
        ctx.Setup($"Developer spawned swimmer {pawn.LabelShort} at {cell}: traits and hediffs removed, cloth pants and shirt, drafted");
        return pawn;
    }
}
