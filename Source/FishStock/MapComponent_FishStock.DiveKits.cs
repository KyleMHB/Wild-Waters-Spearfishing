using System.Collections.Generic;
using RimWorld;
using Verse;

namespace Spearfishing;

// The pawns who changed into carried dive gear for a sea trip (DiveKit), kept until each changes back. Written only while
// there is one.
public partial class MapComponent_FishStock
{
    private List<DiveKitRecord> diveKits = new();

    private readonly Dictionary<(Pawn pawn, bool withSpear), (int until, int conditions)> kitRetries = new();

    public List<DiveKitRecord> DiveKits => diveKits;

    public DiveKitRecord AddDiveKit(Pawn pawn)
    {
        var record = new DiveKitRecord { pawn = pawn };
        diveKits.Add(record);
        return record;
    }

    public bool KitCoolingDown(Pawn pawn, bool withSpear)
    {
        var key = (pawn, withSpear);
        if (!kitRetries.TryGetValue(key, out var retry)) return false;
        if (Find.TickManager.TicksGame < retry.until && retry.conditions == KitConditions(pawn)) return true;
        kitRetries.Remove(key);
        return false;
    }

    public void CoolDownKit(Pawn pawn, bool withSpear) =>
        // Retry soon even if the inputs here stay the same, since access to the water can change independently.
        kitRetries[(pawn, withSpear)] = (Find.TickManager.TicksGame + DiveKit.CheckInterval, KitConditions(pawn));

    private static int KitConditions(Pawn pawn)
    {
        int conditions = (pawn.Position, WavesBridge.SwimLimitsOn, WavesBridge.WaterTemperature(pawn.Map),
            pawn.needs?.rest?.CurLevel, DiveSafety.Hypothermia(pawn), pawn.equipment?.Primary).GetHashCode();
        foreach (Apparel worn in pawn.apparel.WornApparel)
            conditions = Gen.HashCombineInt(conditions, worn.thingIDNumber);
        foreach (Thing held in pawn.inventory.innerContainer)
            conditions = Gen.HashCombineInt(conditions, held.thingIDNumber);
        return conditions;
    }

    private void ExposeDiveKits(bool saving)
    {
        if (!saving || diveKits.Count > 0) Scribe_Collections.Look(ref diveKits, "diveKits", LookMode.Deep);
        if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
        diveKits ??= new List<DiveKitRecord>();
        diveKits.RemoveAll(k => k?.pawn == null);
    }
}
