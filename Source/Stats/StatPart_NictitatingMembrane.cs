using RimWorld;
using Verse;

namespace Spearfishing;

// Dive success from the nictitating membrane gene (diving genes ticket 03, ADR 0019). The membrane counts as a glass mask
// rather than adding to one: it adds what is left of its bonus after the worn apparel's dive success offsets, so a mask helps a
// membrane diver only by what it gives beyond the membrane. Offsets from anything but apparel add on top.
//
// A patch in the Biotech load folder adds this part and names the gene, so it exists only where the gene does: the base stat
// def cannot name a gene def that is missing without Biotech. Pawns without genes (no Biotech, animals) are still guarded.
public class StatPart_NictitatingMembrane : StatPart
{
    public GeneDef gene;
    public float offset = 0.2f;

    public override void TransformValue(StatRequest req, ref float val) => val += Bonus(req);

    public override string ExplanationPart(StatRequest req)
    {
        float bonus = Bonus(req);
        return bonus > 0f ? gene.LabelCap + ": " + bonus.ToStringByStyle(ToStringStyle.PercentZero, ToStringNumberSense.Offset) : null; // the vanilla stat-line shape
    }

    private float Bonus(StatRequest req)
    {
        if (gene == null || req.Thing is not Pawn pawn || pawn.genes == null || !pawn.genes.HasActiveGene(gene)) return 0f;
        float fromApparel = 0f;
        if (pawn.apparel != null)
            foreach (var worn in pawn.apparel.WornApparel)
                fromApparel += StatWorker.StatOffsetFromGear(worn, parentStat);
        return fromApparel >= offset ? 0f : offset - fromApparel;
    }
}
