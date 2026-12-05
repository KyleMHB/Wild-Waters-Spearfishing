using RimWorld;
using Verse;
using Verse.AI;

namespace Spearfishing;

// Offers a spearfishing trip to a pawn who meets the entry conditions every trip shares (SpearfishingUtility.CanStartTrip),
// to the nearest zone whose stock is worth a dive and that has a spot the pawn can reach.
public class WorkGiver_Spearfish : WorkGiver_Scanner
{
    public override bool ShouldSkip(Pawn pawn, bool forced = false) => SpearfishingUtility.SkipTrips(pawn);

    // Dive gear first (DiveKit): with a trip worth gearing up for, the pawn collects a missing piece from storage, one a job,
    // then changes into what they carry, and only then is the trip judged, with the gear on. A pawn who changed for a trip
    // they can't make changes straight back.
    public override Job NonScanJob(Pawn pawn)
    {
        bool changed = false;
        if (DiveKit.WorthGearingUp(pawn))
        {
            if (DiveKit.FetchOn && DiveKit.FetchJob(pawn) is { } fetch) return fetch;
            if (DiveKit.WaitingToRetry(pawn, withSpear: true)) return null;
            changed = DiveKit.ChangeIn(pawn, withSpear: true);
        }
        IntVec3 spot = SpearfishingUtility.FirstSpot(pawn, out bool outOfReach);
        if (spot.IsValid) return JobMaker.MakeJob(SpearfishingDefOf.Spearfishing_Spearfish, spot);
        if (changed) DiveKit.GiveUp(pawn, withSpear: true);
        // Otherwise a diver with a zone and nothing else to do would stand idle with no word why (ticket 28).
        if (outOfReach) JobFailReason.Is("Spearfishing_ZoneTooFarToDive".Translate());
        return null;
    }
}
