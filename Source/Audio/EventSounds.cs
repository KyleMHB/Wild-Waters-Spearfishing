using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.Sound;

namespace Spearfishing;

// The event and work sounds (ticket 45), all retuned Core clips in Defs/SoundDefs/Sounds_Spearfishing.xml.
[DefOf]
public static class EventSoundDefOf
{
    public static SoundDef Spearfishing_SharkThrash;
    public static SoundDef Spearfishing_CullUrchins;
    public static SoundDef Spearfishing_FryRelease;
    public static SoundDef Spearfishing_ReefSettle;

    static EventSoundDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(EventSoundDefOf));
}

// What the shark, the urchin cull, the fry release and the artificial reef sound like (ticket 45). Unlike the swim sounds
// they are event and work sounds, so they play whatever the dive visuals setting says. Like the swim sounds they play only
// on the map being looked at and only in view, and every play runs inside its own Rand state so the gameplay random stream
// never moves (ADR 0002). Nothing is saved.
public static class EventSounds
{
    // Ticks between two cracks while a diver culls urchins: six over the seven-second cull.
    public const int CullInterval = 80;

    private static readonly System.Random rng = new(45);

    // Read-only diagnostics for the developer tests: each counts the decision to play, made just before the sound starts.
    public static int SharkPlayed { get; private set; }
    public static int CullPlayed { get; private set; }
    public static int FryPlayed { get; private set; }
    public static int ReefPlayed { get; private set; }

    // The shark's strike, as it bites or is driven off.
    internal static void Shark(Pawn pawn)
    {
        if (!Audible(pawn.Map, pawn.Position)) return;
        SharkPlayed++;
        Play(EventSoundDefOf.Spearfishing_SharkThrash, pawn.Map, pawn.Position);
    }

    // One crack of the cull, every CullInterval ticks of the work toil.
    internal static void Cull(Pawn pawn)
    {
        if (!Audible(pawn.Map, pawn.Position)) return;
        CullPlayed++;
        Play(EventSoundDefOf.Spearfishing_CullUrchins, pawn.Map, pawn.Position);
    }

    // A pail's fry go into the water, where the pail is.
    internal static void FryRelease(Map map, IntVec3 cell)
    {
        if (!Audible(map, cell)) return;
        FryPlayed++;
        Play(EventSoundDefOf.Spearfishing_FryRelease, map, cell);
    }

    // An artificial reef sinks into place, grows a stage or becomes reef.
    internal static void ReefSettle(Map map, IntVec3 cell)
    {
        if (!Audible(map, cell)) return;
        ReefPlayed++;
        Play(EventSoundDefOf.Spearfishing_ReefSettle, map, cell);
    }

    private static bool Audible(Map map, IntVec3 cell) =>
        map != null && map == Find.CurrentMap && WorldRendererUtility.DrawingMap && Find.CameraDriver.CurrentViewRect.ExpandedBy(3).Contains(cell);

    // PlayOneShot rolls the clip, volume and pitch with Verse.Rand: run it on its own seed (ADR 0002).
    private static void Play(SoundDef def, Map map, IntVec3 cell)
    {
        Rand.PushState(rng.Next());
        try
        {
            def.PlayOneShot(new TargetInfo(cell, map));
        }
        finally
        {
            Rand.PopState();
        }
    }
}
