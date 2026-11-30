using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Spearfishing;

[DefOf]
public static class ReefFrameWorkDefOf
{
    public static JobDef Spearfishing_BuildReefFrame;

    static ReefFrameWorkDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(ReefFrameWorkDefOf));
}

// Divers build (fish recovery ticket 13, ADR 0025): a diver finishes the reef starter's and the artificial reef's frames
// (Spearfishing work), not a constructor. Delivering the steel stays vanilla's. Vanilla's finish-frame work giver skips these two
// defs' frames (Patch_FinishFramesSkipReefFrames), and this work giver sends a diver to a frame once its materials are in. It
// keeps the checks seeding had: Spearfishing swimming on, enough Rest, warm enough water, and a frame the diver can swim to and
// back from (DiveSafety). No spear. It scans these two defs' frames only, never the map's cells. Spearfishing work is Violent,
// so a pawn who can't do violence can't build them either.
public class WorkGiver_BuildReefFrame : WorkGiver_Scanner
{
    // Vanilla's finish-frame job uses the same factor for the construction speed stat.
    private const float SpeedFactor = 1.7f;

    public override PathEndMode PathEndMode => PathEndMode.Touch;

    public override ThingRequest PotentialWorkThingRequest => ThingRequest.ForGroup(ThingRequestGroup.BuildingFrame);

    public override Danger MaxPathDanger(Pawn pawn) => Danger.Deadly;

    public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
    {
        foreach (ThingDef def in ReefFrameDefs)
            foreach (Thing frame in pawn.Map.listerThings.ThingsOfDef(def)) yield return frame;
    }

    // The starter's and the artificial reef's frame defs: the only frames this work giver scans.
    private static IEnumerable<ThingDef> ReefFrameDefs
    {
        get
        {
            yield return ArtificialReef.StarterDef.frameDef;
            yield return ArtificialReef.Def.frameDef;
        }
    }

    public override bool ShouldSkip(Pawn pawn, bool forced = false) =>
        !FishStockManagement.On || !WavesBridge.SwimmingOn || !AnyFrame(pawn.Map) ||
        !SpearfishingUtility.RestedForATrip(pawn) || DiveSafety.TooColdToStart(pawn);

    private static bool AnyFrame(Map map)
    {
        foreach (ThingDef def in ReefFrameDefs)
            if (map.listerThings.ThingsOfDef(def).Count > 0) return true;
        return false;
    }

    public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
    {
        if (t is not Frame frame || t.Faction != pawn.Faction || !ArtificialReef.IsReefThing(frame) || !frame.IsCompleted()) return null;
        // A frame with a blocking thing waits for a constructor to clear it (vanilla's finish-frame work, see the patch below). The
        // CanConstruct check below already refuses it (vanilla's CanConstruct starts with FirstBlockingThing), but a diver must
        // never start on one, so it is stated here rather than left to that detail.
        if (GenConstruct.FirstBlockingThing(frame, pawn) != null) return null;
        // CanConstruct is vanilla's: the diver's Construction skill against the def's prerequisite, and reaching and reserving
        // the frame.
        if (!GenConstruct.CanConstruct(frame, pawn, true, forced)) return null;
        if (!DiveSafety.FitToSetOut(pawn, frame.Position, WorkTicks(pawn, frame))) return null;
        return JobMaker.MakeJob(ReefFrameWorkDefOf.Spearfishing_BuildReefFrame, frame);
    }

    // The ticks the diver spends at the frame, as vanilla's finish-frame job paces the work.
    public static int WorkTicks(Pawn pawn, Frame frame) =>
        Mathf.CeilToInt(Mathf.Max(0f, frame.WorkToBuild - frame.workDone) / Mathf.Max(0.1f, pawn.GetStatValue(StatDefOf.ConstructionSpeed) * SpeedFactor));
}

// Vanilla's finish-frame driver as it is: Construction skill for speed and XP, vanilla's failure chance. The subclass is only
// for the job's own def, so the pawn's report reads as a reef frame and nothing else mistakes it for a constructor's job.
public class JobDriver_BuildReefFrame : JobDriver_ConstructFinishFrame
{
    public override string GetReport() => "Spearfishing_BuildingReefFrame".Translate().CapitalizeFirst() + ".";
}

// The narrowest vanilla method that decides a frame's finish job: WorkGiver_ConstructFinishFrames.JobOnThing, the only place
// that makes JobDefOf.FinishFrame for a frame (HasJobOnThing, the scan and the right-click menu all call it). Skipping there
// leaves WorkGiver_ConstructDeliverResourcesToFrames, which delivers steel to frames and blueprints, alone. A frame with
// something blocking it still goes on to vanilla, whose job clears the blocker.
[HarmonyPatch(typeof(WorkGiver_ConstructFinishFrames), nameof(WorkGiver_ConstructFinishFrames.JobOnThing))]
public static class Patch_FinishFramesSkipReefFrames
{
    public static bool Prefix(Pawn pawn, Thing t, ref Job __result)
    {
        if (t is not Frame || !ArtificialReef.IsReefThing(t)) return true;
        if (GenConstruct.FirstBlockingThing(t, pawn) != null) return true;
        __result = null;
        return false;
    }
}
