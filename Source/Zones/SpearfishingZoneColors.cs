using System.Collections.Generic;
using UnityEngine;

namespace Spearfishing;

// Spearfishing zones' own overlay colours (ticket 48). Vanilla's fishing zone oranges read green over Waves' blue water, so the
// zones take faint blues and teals instead, fainter than vanilla's 0.09 so the zone blends into the water. Every colour keeps
// its blue at or above its green, because a green-leaning teal turns olive over the water as the oranges did. Like vanilla's
// palettes, a static index rotates through the list so neighbouring zones still differ. A zone saves its colour, so only zones
// made after the change take these.
public static class SpearfishingZoneColors
{
    public const float Alpha = 0.08f;

    private static readonly List<Color> colors = new()
    {
        new Color(0.40f, 0.70f, 1.00f, Alpha), // sky blue
        new Color(0.25f, 0.80f, 0.85f, Alpha), // teal
        new Color(0.55f, 0.60f, 1.00f, Alpha), // periwinkle
        new Color(0.35f, 0.85f, 0.90f, Alpha), // aqua
        new Color(0.60f, 0.80f, 1.00f, Alpha), // pale blue
    };

    private static int next;

    public static Color Next()
    {
        Color result = colors[next];
        next = (next + 1) % colors.Count;
        return result;
    }
}
