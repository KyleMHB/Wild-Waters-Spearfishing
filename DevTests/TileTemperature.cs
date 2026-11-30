using HarmonyLib;
using RimWorld.Planet;
using Verse;

namespace Spearfishing.DevTests;

// The average yearly temperature of a map's world tile, which GenStep_Reef.KelpFor reads to pick the kelp colour or none. A test
// sets it to see a cold, mild or warm map and puts it back at the end of its case.
internal static class TileTemperature
{
    public static float Get(Map map) => Find.WorldGrid[map.Tile].temperature;

    public static void Set(Map map, float value)
    {
        object tile = Find.WorldGrid[map.Tile];
        var field = AccessTools.Field(tile.GetType(), "temperature");
        if (field != null) field.SetValue(tile, value);
        else AccessTools.Property(tile.GetType(), "temperature")?.SetValue(tile, value);
    }
}
