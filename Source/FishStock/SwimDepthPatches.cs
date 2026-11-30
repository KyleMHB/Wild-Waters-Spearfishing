using HarmonyLib;
using Verse;

namespace Spearfishing;

// Every terrain change on a map (laying or removing terrain, foundations, temporary terrain such as ice) passes through
// this one method, so this is the one place the mod hears about them: the swim depth grid sets a flag, and soft surf's swell
// field (only while soft surf is applied, under its guard) compares the changed cell's sea against its own.
[HarmonyPatch(typeof(TerrainGrid), "DoTerrainChangedEffects")]
internal static class Patch_TerrainGrid_DoTerrainChangedEffects
{
    private static void Postfix(Map ___map, IntVec3 __0)
    {
        ___map?.GetComponent<MapComponent_FishStock>()?.Notify_TerrainChanged();
        if (!SoftSurf.Applied) return;
        SoftSurf.Guard((___map, __0), static change => SwellField.Notify_TerrainChanged(change.Item1, change.Item2),
            "its swell field threw on a terrain change"); // not translated
    }
}
