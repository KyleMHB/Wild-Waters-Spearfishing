using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Expected behaviour: diving genes ticket 01, spec "Load folder" and "Gene category", ADR 0019. With Biotech active,
// LoadFolders.xml loads Mods/Biotech, whose Spearfishing_Diving gene category (label "diving") sorts straight after vanilla's
// Movement in the gene list, and loads with no config errors. Runs only on the "biotech" mod set
// (`run spearfishing-genes --mods biotech`); without Biotech it skips as blocked, so it is not in run-all. The default-set
// batches run without Biotech, so they are the check that the mod still loads with no DLC.
public partial class GenesBatch : Batch
{
    public override string Id => "spearfishing-genes";
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.genes-diving-category-loads", Levels.Mechanical),
        new PlannedCase(MembraneCase, Levels.Mechanical),
        new PlannedCase(GillsId, Levels.Mechanical),
        new PlannedCase(WebbedCase, Levels.Mechanical),
        new PlannedCase(SpleenStatId, Levels.Mechanical),
        new PlannedCase(SpleenDivesId, Levels.PlayerWorkflow),
        new PlannedCase(SpleenTiredId, Levels.PlayerWorkflow),
        new PlannedCase(IconsId, Levels.Mechanical),
    };

    private const string GillsId = "spearfishing.genes-gills-shorten-surface-rest"; // not translated

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        ctx.Setup($"Waves active {ModsConfig.IsActive("patrickschwarzer.waves")}; Biotech active {ModsConfig.BiotechActive}");
        if (!Kit.Require(ctx, "spearfishing.genes-diving-category-loads",
                (ModsConfig.BiotechActive, "Biotech is active (run with --mods biotech)")))
        {
            Kit.SkipRemaining(ctx, this, "Biotech is not active", CoverageReasons.Blocked);
            yield break;
        }

        var diving = DefDatabase<GeneCategoryDef>.GetNamedSilentFail("Spearfishing_Diving"); // not translated
        var movement = DefDatabase<GeneCategoryDef>.GetNamedSilentFail("Movement"); // not translated
        // The vanilla category that sorts next below Movement, so the Diving category must sit between the two.
        var nextBelow = DefDatabase<GeneCategoryDef>.AllDefs
            .Where(d => d != diving && movement != null && d.displayPriorityInXenotype < movement.displayPriorityInXenotype)
            .OrderByDescending(d => d.displayPriorityInXenotype).FirstOrDefault();
        var configErrors = diving?.ConfigErrors().ToList() ?? new List<string>();
        bool placed = diving != null && movement != null && nextBelow != null
                      && diving.displayPriorityInXenotype < movement.displayPriorityInXenotype
                      && diving.displayPriorityInXenotype > nextBelow.displayPriorityInXenotype;
        ctx.Begin("spearfishing.genes-diving-category-loads")
            .Expect("divingCategory", "loaded").Expect("label", "diving").Expect("sortsAfterMovement", true).Expect("configErrors", 0)
            .Observe("divingCategory", diving != null ? "loaded" : "missing").Observe("label", diving?.label)
            .Observe("divingPriority", diving?.displayPriorityInXenotype ?? float.NaN)
            .Observe("movementPriority", movement?.displayPriorityInXenotype ?? float.NaN)
            .Observe("nextBelowMovement", nextBelow == null ? "none" : $"{nextBelow.defName} {nextBelow.displayPriorityInXenotype}")
            .Observe("sortsAfterMovement", placed).Observe("configErrors", configErrors.Count)
            .Check(diving != null && diving.label == "diving" && placed && configErrors.Count == 0,
                $"the Diving gene category is missing, mislabelled, misplaced or has config errors: {string.Join("; ", configErrors)}");

        MembraneRows(ctx);
        Gills(ctx, diving);
        WebbedSwimmers(ctx);

        foreach (var wait in Spleen(ctx)) yield return wait;
        foreach (var wait in Icons(ctx)) yield return wait;
    }

    // Diving genes ticket 04, spec stories 9 and 10: the gills gene lowers surface rest by 40% (the rebreather's figure), so a
    // gilled diver rests at 60% alone, and with a rebreather the two stack to the stat's floor of 25% (not 20%). The surface wait
    // a dive trip holds the diver for between dives reads that factor, so the gilled diver's is shorter. One unspawned colonist
    // is measured before the gene, with it, and with it plus a rebreather; the trip's wait comes from a dive trip driver made for
    // them (TicksBeforeTurningHome, the shortest dive plus its surface, before the trip starts), less the shortest dive.
    private static void Gills(BatchContext ctx, GeneCategoryDef diving)
    {
        var gills = DefDatabase<GeneDef>.GetNamedSilentFail("Spearfishing_Gills"); // not translated
        var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true,
            canGeneratePawnRelations: false, allowAddictions: false));
        pawn.apparel.DestroyAll();
        float bare = SpearfishingUtility.SurfaceRestFactor(pawn);
        int bareWait = TripSurfaceWait(pawn);
        if (!Kit.Require(ctx, GillsId,
                (gills != null, "the Spearfishing_Gills gene def is loaded"),
                (Kit.Near(bare, 1f, 0.001f), "the colonist's surface rest reads 100% without the gene or gear")))
        {
            pawn.Destroy();
            return;
        }
        pawn.genes.AddGene(gills, xenogene: true);
        float alone = SpearfishingUtility.SurfaceRestFactor(pawn);
        int gilledWait = TripSurfaceWait(pawn);
        pawn.apparel.Wear((Apparel)ThingMaker.MakeThing(RebreatherDefOf.Spearfishing_Rebreather), dropReplacedApparel: false, locked: true);
        float withRebreather = SpearfishingUtility.SurfaceRestFactor(pawn);
        ctx.Setup($"Developer generated colonist {pawn.LabelShort} with no apparel, gave them the gills xenogene, then a rebreather");
        var configErrors = gills.ConfigErrors().ToList();
        ctx.Begin(GillsId).Subject(pawn)
            .Expect("category", "Spearfishing_Diving").Expect("complexity", 2).Expect("metabolism", -2)
            .Expect("surfaceRestAlone", "60%").Expect("surfaceRestWithRebreather", "25% (floor)")
            .Expect("tripSurfaceWait", $"< {bareWait} (without the gene)").Expect("configErrors", 0)
            .Observe("category", gills.displayCategory?.defName).Observe("complexity", gills.biostatCpx).Observe("metabolism", gills.biostatMet)
            .Observe("surfaceRestWithout", bare.ToString("0.00")).Observe("surfaceRestAlone", alone.ToString("0.00"))
            .Observe("surfaceRestWithRebreather", withRebreather.ToString("0.00"))
            .Observe("tripSurfaceWaitWithout", bareWait).Observe("tripSurfaceWait", gilledWait).Observe("configErrors", configErrors.Count)
            .Check(gills.displayCategory == diving && gills.biostatCpx == 2 && gills.biostatMet == -2 &&
                   Kit.Near(alone, 0.60f, 0.001f) && Kit.Near(withRebreather, 0.25f, 0.001f) && gilledWait < bareWait && configErrors.Count == 0,
                $"the gills gene's category, numbers, surface rest or trip surface wait are wrong, or it has config errors: {string.Join("; ", configErrors)}");
        pawn.Destroy();
    }

    // The surface after the shortest dive that a dive trip made for this pawn holds them for, before the trip starts.
    private static int TripSurfaceWait(Pawn pawn)
    {
        var driver = (JobDriver_DiveTrip)JobMaker.MakeJob(SpearfishingDefOf.Spearfishing_Spearfish).MakeDriver(pawn);
        float success = pawn.GetStatValue(DiveGearDefOf.Spearfishing_DiveSuccess);
        return (int)driver.TicksBeforeTurningHome - DiveRules.ShortestDiveTicks(success);
    }

    // Diving genes ticket 02, spec stories 1 to 4: with the Webbed swimmers setting on, an active webbed phalanges gene raises
    // Waves' swim stamina from 100% to 150%, the stat's explanation names it, and Waves' deep-water Rest drain falls to 1/1.5
    // of the bare rate. Off, the same pawn reads 100% and the bare drain, with no restart. A pawn without the gene reads 100%.
    private const string WebbedCase = "spearfishing.genes-webbed-swim-stamina";

    private static void WebbedSwimmers(BatchContext ctx)
    {
        var stamina = DefDatabase<StatDef>.GetNamedSilentFail("Waves_SwimStamina"); // not translated
        var webbed = DefDatabase<GeneDef>.GetNamedSilentFail("WebbedPhalanges"); // not translated
        if (!Kit.Require(ctx, WebbedCase, (stamina != null, "Waves' Waves_SwimStamina stat is loaded"), (webbed != null, "Biotech's WebbedPhalanges gene is loaded")))
            return;

        var settings = SpearfishingMod.Settings;
        bool saved = settings.webbedSwimmers;
        var cell = Kit.Area(ctx, 3, 3).CenterCell;
        var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true,
            canGeneratePawnRelations: false, allowAddictions: false));
        foreach (var t in pawn.story.traits.allTraits.ToList()) pawn.story.traits.RemoveTrait(t);
        pawn.health.RemoveAllHediffs();
        pawn.apparel.DestroyAll();
        GenSpawn.Spawn(pawn, cell, ctx.Map);
        bool hadGene = pawn.genes.HasActiveGene(webbed);
        if (hadGene) pawn.genes.RemoveGene(pawn.genes.GetGene(webbed));
        ctx.Setup($"Developer spawned {pawn.LabelShort} at {cell} with traits, hediffs and apparel removed (webbed phalanges from the xenotype: {hadGene})");
        try
        {
            settings.webbedSwimmers = true;
            float plainOn = pawn.GetStatValue(stamina, cacheStaleAfterTicks: -1);
            pawn.genes.AddGene(webbed, xenogene: true);
            ctx.Setup($"Developer added the webbed phalanges xenogene to {pawn.LabelShort}");
            float on = pawn.GetStatValue(stamina, cacheStaleAfterTicks: -1);
            float drainOn = WavesBridge.DeepWaterRestDrainPerTick(pawn);
            string explanation = stamina.Worker.GetExplanationFull(StatRequest.For(pawn), stamina.toStringNumberSense, on);
            settings.webbedSwimmers = false;
            ctx.Setup("Developer turned the Webbed swimmers setting off");
            float off = pawn.GetStatValue(stamina, cacheStaleAfterTicks: -1);
            float drainOff = WavesBridge.DeepWaterRestDrainPerTick(pawn);
            const string line = "Webbed phalanges: +50%"; // not translated
            bool drainFollows = drainOff > 0f && Mathf.Abs(drainOn * 1.5f - drainOff) < drainOff * 0.001f;
            ctx.Begin(WebbedCase).Subject(pawn)
                .Expect("staminaWithoutGene", "100%").Expect("staminaOn", "150%").Expect("staminaOff", "100%")
                .Expect("explanationLine", line).Expect("drainOnTimes1.5EqualsDrainOff", true)
                .Observe("staminaWithoutGene", plainOn.ToStringPercent()).Observe("staminaOn", on.ToStringPercent())
                .Observe("staminaOff", off.ToStringPercent()).Observe("explanationLine", explanation.Contains(line) ? line : explanation)
                .Observe("drainOn", drainOn).Observe("drainOff", drainOff).Observe("drainOnTimes1.5EqualsDrainOff", drainFollows)
                .Check(Mathf.Approximately(plainOn, 1f) && Mathf.Approximately(on, 1.5f) && Mathf.Approximately(off, 1f)
                       && explanation.Contains(line) && drainFollows,
                    "webbed phalanges did not give +50% swim stamina only while the setting is on, or Waves' drain did not follow");
        }
        finally
        {
            settings.webbedSwimmers = saved;
            pawn.Destroy();
        }
    }
}
