using System.Collections.Generic;
using Verse;

namespace Spearfishing;

// The pawns who changed into carried dive gear for a sea trip (DiveKit), kept until each changes back. Written only while
// there is one.
public partial class MapComponent_FishStock
{
    private List<DiveKitRecord> diveKits = new();

    // Unsaved: the tick until which a pawn does not try changing in again (DiveKit.GiveUp).
    private readonly Dictionary<Pawn, int> kitRetryAt = new();

    public List<DiveKitRecord> DiveKits => diveKits;

    public DiveKitRecord AddDiveKit(Pawn pawn)
    {
        var record = new DiveKitRecord { pawn = pawn };
        diveKits.Add(record);
        return record;
    }

    public bool KitCoolingDown(Pawn pawn) => kitRetryAt.TryGetValue(pawn, out int until) && Find.TickManager.TicksGame < until;

    public void CoolDownKit(Pawn pawn, int ticks) => kitRetryAt[pawn] = Find.TickManager.TicksGame + ticks;

    private void ExposeDiveKits(bool saving)
    {
        if (!saving || diveKits.Count > 0) Scribe_Collections.Look(ref diveKits, "diveKits", LookMode.Deep);
        if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
        diveKits ??= new List<DiveKitRecord>();
        diveKits.RemoveAll(k => k?.pawn == null);
    }
}
