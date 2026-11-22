using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: diving genes ticket 03, spec stories 5 to 8 and "Membrane", ADR 0019. The nictitating membrane counts as
// a glass mask: with it, dive success is at least 120%, and a worn mask adds only what it gives beyond that (low-volume mask:
// 135% in all, not 155%). The explanation names the membrane only while it adds something. A diver without the gene reads
// 100%, 120% and 135%, as before.
public partial class GenesBatch
{
    private const string MembraneCase = "spearfishing.genes-membrane-dive-success";

    private static void MembraneRows(BatchContext ctx)
    {
        var stat = DiveGearDefOf.Spearfishing_DiveSuccess;
        var gene = DefDatabase<GeneDef>.GetNamedSilentFail("Spearfishing_NictitatingMembrane"); // not translated
        var defs = new DefTable();
        if (gene == null)
        {
            defs.Row("Spearfishing_NictitatingMembrane", "geneDef", "loaded", "missing", false); // not translated
            defs.Report(ctx.Begin(MembraneCase), "membrane");
            return;
        }
        defs.Row(gene.defName, "displayCategory", "Spearfishing_Diving", gene.displayCategory?.defName, gene.displayCategory?.defName == "Spearfishing_Diving")
            .Row(gene.defName, "complexity", 1, gene.biostatCpx, gene.biostatCpx == 1)
            .Row(gene.defName, "metabolism", -1, gene.biostatMet, gene.biostatMet == -1)
            .Is(gene.defName, "descriptionSaysNoStackWithMask", true, gene.description.IndexOf("mask", System.StringComparison.OrdinalIgnoreCase) >= 0)
            .Row(gene.defName, "configErrors", 0, gene.ConfigErrors().Count(), !gene.ConfigErrors().Any());

        var map = ctx.Map;
        var cell = CellFinder.RandomClosewalkCellNear(map.Center, map, 8);
        var plain = Diver(map, cell, false);
        var membrane = Diver(map, cell, true);
        ctx.Setup($"Developer spawned divers {plain.LabelShort} (no membrane) and {membrane.LabelShort} (nictitating membrane added as an endogene) at {cell}, apparel removed");

        foreach (var (pawn, who, expected) in new[] { (plain, "plain", new[] { 1f, 1.2f, 1.35f }), (membrane, "membrane", new[] { 1.2f, 1.2f, 1.35f }) })
        {
            defs.Is(who, "geneActive", who == "membrane", pawn.genes?.HasActiveGene(gene) ?? false);
            var masks = new ThingDef[] { null, DiveGearDefOf.Spearfishing_GlassMask, DiveGearDefOf.Spearfishing_LowVolumeMask };
            for (int i = 0; i < masks.Length; i++)
            {
                Apparel worn = masks[i] == null ? null : (Apparel)ThingMaker.MakeThing(masks[i]);
                if (worn != null) pawn.apparel.Wear(worn, dropReplacedApparel: false, locked: true);
                string item = $"{who}.{masks[i]?.defName ?? "noMask"}";
                float value = pawn.GetStatValue(stat);
                string explanation = stat.Worker.GetExplanationFull(StatRequest.For(pawn), ToStringNumberSense.Absolute, value).Replace("\n", " | ");
                bool namesMembrane = explanation.IndexOf(gene.label, System.StringComparison.OrdinalIgnoreCase) >= 0;
                bool expectLine = who == "membrane" && masks[i] == null;
                defs.Near(item, "diveSuccess", expected[i], value)
                    .Is(item, "explanationNamesMembrane", expectLine, namesMembrane)
                    .Info(item, "explanation", explanation);
                if (expectLine)
                    defs.Is(item, "explanationLine", true, explanation.Contains($"{gene.LabelCap}: +20%"));
                if (worn != null)
                {
                    pawn.apparel.Unlock(worn);
                    pawn.apparel.Remove(worn);
                    worn.Destroy();
                }
            }
        }
        plain.Destroy();
        membrane.Destroy();
        defs.Report(ctx.Begin(MembraneCase), "membrane");

        Pawn Diver(Map m, IntVec3 at, bool withGene)
        {
            var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true,
                canGeneratePawnRelations: false, allowAddictions: false, forcedXenotype: XenotypeDefOf.Baseliner));
            pawn.apparel.DestroyAll();
            pawn.equipment?.DestroyAllEquipment();
            if (withGene) pawn.genes.AddGene(gene, xenogene: false);
            GenSpawn.Spawn(pawn, at, m);
            return pawn;
        }
    }
}
