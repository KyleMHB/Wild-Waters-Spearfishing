using System.Collections.Generic;
using UnityEngine;

namespace Spearfishing;

// Soft surf's textures and foam timing, drawn here in code: our own art, never a reworking of
// Waves' textures. All use Waves' surf texture layout, in which one repeat down the texture is 48 cells of distance from the
// shore, so they lay onto Waves' veil and SectionLayer_Swell's mesh with Waves' own UVs and scroll. A lower texture row is
// further out to sea (from Waves' UVs, v = -(distance + warp) / 48 scrolled by -phase, and its roller texture's crest rows);
// each crest row is read from Waves' roller texture, so the art follows Waves' own wave train.
//
// - The soft veil: a faint base, a gentle rise at each crest, and murk (sand and bubbles) trailing seaward of each crest that
//   clears over a few cells. Capped well short of opaque, with a slow patchy breakup along the shore.
// - The swell, for the open sea past the surf: each crest's shoreward face catches the sky (a narrow pale line) and its back
//   falls into shade (a softer dark band), drawn as two textures so the water between crests stays the sea's own colour.
//   A wider pair of the same two bands draws the long, low swell of deep water further out, and beyond that a smooth sine
//   of light and shade, one cycle per crest, draws the far sea.
// - The foam timing: foam is born under each breaking crest, thick right behind it, and thins away within a few cells.
internal static class SurfArt
{
    private const int Width = 128, Height = 768;
    internal const float RepeatCells = WavesBridge.SurfRepeatCells;

    // Waves' rollers and foam are about half opaque and read white only over light water, so the white water right at and
    // behind each breaking crest is strong and short; the water ahead of the next wave stays near the base.
    private const float VeilBase = 0.1f, VeilCrest = 0.45f, VeilMurk = 0.4f, VeilCap = 0.6f;
    private const float VeilCrestWidth = 0.6f, MurkRise = 0.4f, MurkClears = 1.6f;
    // Swell: the lit face sits just shoreward of the crest, the shade just seaward, in cells.
    private const float SwellFaceAt = -0.5f, SwellFaceWidth = 0.8f, SwellShadeAt = 1.3f, SwellShadeWidth = 1.5f;
    // The deep-water swell further out, longer and lower: the same two bands wider and set further from the crest.
    // SectionLayer_Swell crossfades from the narrow pair to this one with distance from the shore. The shade stays narrower
    // than the face's 2.5 times: at Waves' 8 to 11 cell crest spacing a wider shade overlaps its neighbours into a flat tint.
    private const float SwellWideFaceAt = -1.2f, SwellWideFaceWidth = 2f, SwellWideShadeAt = 2.8f, SwellWideShadeWidth = 2.6f;
    // The far-sea swell beyond the wide pair: one smooth rise and fall per crest, as a fraction of the way from a crest to the
    // next one shoreward. The light half peaks just shoreward of the crest, where the wide face sits; the dark half half a
    // cycle later, on the back of the next swell out, where the wide shade sits.
    private const float SwellSineLightAt = 0.12f;
    // Foam starts FoamStart cells behind the crest row, under the back of the roller's white band.
    // Waves' crests are 8 to 11 cells apart, so foam gone by 4.5 cells leaves clear water ahead of the next roller.
    private const float FoamStart = 0.3f, FoamRise = 0.5f, FoamThins = 1.6f, FoamGoneFrom = 2.5f, FoamGoneBy = 4.5f;

    private static Texture2D softVeil, swellFace, swellShade, swellWideFace, swellWideShade, swellSineLight, swellSineDark;
    private static float[] foamCycle;

    public static Texture2D SoftVeil(Texture2D roller) => softVeil ??= Make("SoftSurfVeil", roller, VeilAlpha); // not translated

    public static Texture2D SwellFace(Texture2D roller) => swellFace ??= Make("SoftSurfSwellFace", roller, (c, cells, u) => Swell(c, cells, u, SwellFaceAt, SwellFaceWidth)); // not translated

    public static Texture2D SwellShade(Texture2D roller) => swellShade ??= Make("SoftSurfSwellShade", roller, (c, cells, u) => Swell(c, cells, u, SwellShadeAt, SwellShadeWidth)); // not translated

    public static Texture2D SwellWideFace(Texture2D roller) => swellWideFace ??= Make("SoftSurfSwellWideFace", roller, (c, cells, u) => Swell(c, cells, u, SwellWideFaceAt, SwellWideFaceWidth)); // not translated

    public static Texture2D SwellWideShade(Texture2D roller) => swellWideShade ??= Make("SoftSurfSwellWideShade", roller, (c, cells, u) => Swell(c, cells, u, SwellWideShadeAt, SwellWideShadeWidth)); // not translated

    public static Texture2D SwellSineLight(Texture2D roller) => swellSineLight ??= Make("SoftSurfSwellSineLight", roller, (c, cells, u) => SwellSine(c, cells, u, 1f)); // not translated

    public static Texture2D SwellSineDark(Texture2D roller) => swellSineDark ??= Make("SoftSurfSwellSineDark", roller, (c, cells, u) => SwellSine(c, cells, u, -1f)); // not translated

    // How strongly foam shows at each point of the wave cycle, as FoamCycleSteps samples down one texture repeat (index 0 is
    // the first texture row).
    public const int FoamCycleSteps = Height;

    public static float[] FoamCycle(Texture2D roller)
    {
        if (foamCycle != null) return foamCycle;
        var crests = Crests(roller);
        foamCycle = new float[FoamCycleSteps];
        for (int y = 0; y < FoamCycleSteps; y++)
        {
            float cells = (y + 0.5f) / FoamCycleSteps * RepeatCells, foam = 0f;
            foreach (var (at, size) in crests)
            {
                // Cells behind (seaward of) the crest: water the wave has already broken over. A lower row is further out to sea.
                // Checked in game on 1.7, 2026-11-19, with a test band 0.5 to 2 cells behind each crest: it hugged the back of
                // every roller.
                float behind = Mathf.Repeat(at - cells, RepeatCells);
                float born = Mathf.SmoothStep(0f, 1f, (behind - FoamStart) / FoamRise);
                float gone = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(FoamGoneFrom, FoamGoneBy, behind));
                foam = Mathf.Max(foam, Mathf.Sqrt(size) * born * Mathf.Exp(-behind / FoamThins) * gone);
            }
            foamCycle[y] = Mathf.Clamp01(foam * 1.4f);
        }
        return foamCycle;
    }

    // The foam bore near the shore: where Waves' rollers fade out, each crest's white line goes on as a band of churned foam,
    // from just ahead of the crest row to a couple of cells behind it. Indexed as FoamCycle is.
    private const float BoreLead = 0.4f, BoreHolds = 0.6f, BoreThins = 2f;
    private static float[] boreCycle;

    public static float[] BoreCycle(Texture2D roller)
    {
        if (boreCycle != null) return boreCycle;
        var crests = Crests(roller);
        boreCycle = new float[FoamCycleSteps];
        for (int y = 0; y < FoamCycleSteps; y++)
        {
            float cells = (y + 0.5f) / FoamCycleSteps * RepeatCells, bore = 0f;
            foreach (var (at, size) in crests)
            {
                float behind = Wrap(at - cells);
                float lead = Mathf.SmoothStep(0f, 1f, (behind + BoreLead) / BoreLead);
                float tail = 1f - Mathf.SmoothStep(0f, 1f, (behind - BoreHolds) / BoreThins);
                bore = Mathf.Max(bore, Mathf.Sqrt(size) * lead * tail);
            }
            boreCycle[y] = Mathf.Clamp01(bore * 1.4f);
        }
        return boreCycle;
    }

    // Shoaling: over the last ShoalCells cells before the shore soft surf lays its surf out on a stretched distance, so the
    // waves slow and bunch up as the water shallows, to 1 / (1 + ShoalSlowing) of their speed at the waterline. The lag is
    // how many cells the stretched distance falls behind Waves' own at a point `distance` cells from the shore; it and its
    // rate of change are zero from ShoalCells out, so the open sea matches Waves exactly.
    private const float ShoalCells = 10f, ShoalSlowing = 1.5f;

    public static float ShoalLag(float distance)
    {
        float inside = Mathf.Max(ShoalCells - distance, 0f);
        return ShoalSlowing * inside * inside / (2f * ShoalCells);
    }

    private delegate float AlphaAt(List<(float cells, float size)> crests, float cells, float u);

    private static Texture2D Make(string name, Texture2D roller, AlphaAt alphaAt)
    {
        var crests = Crests(roller);
        var texture = new Texture2D(Width, Height, TextureFormat.RGBA32, true) { name = name, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear };
        var pixels = new Color32[Width * Height];
        for (int y = 0; y < Height; y++)
        {
            float cells = (y + 0.5f) / Height * RepeatCells;
            for (int x = 0; x < Width; x++)
                pixels[y * Width + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(alphaAt(crests, cells, (x + 0.5f) / Width)) * 255f));
        }
        texture.SetPixels32(pixels);
        texture.Apply(true, true);
        return texture;
    }

    private static float VeilAlpha(List<(float cells, float size)> crests, float cells, float u)
    {
        float crest = 0f, murk = 0f;
        foreach (var (at, size) in crests)
        {
            float seaward = Wrap(at - cells);
            // Only under and behind the crest: a band ahead of it read as a glow round the roller.
            if (seaward > -VeilCrestWidth) crest += size * Gauss(Mathf.Max(seaward, 0f), VeilCrestWidth);
            if (seaward > 0f) murk += size * Mathf.SmoothStep(0f, 1f, seaward / MurkRise) * Mathf.Exp(-seaward / MurkClears);
        }
        float alpha = VeilBase + VeilCrest * crest + VeilMurk * Mathf.Min(murk, 1f) * Patches(u, cells);
        return Mathf.Min(alpha, VeilCap);
    }

    // One band of the swell centred `at` cells seaward of each crest.
    private static float Swell(List<(float cells, float size)> crests, float cells, float u, float at, float width)
    {
        float band = 0f;
        foreach (var (crest, size) in crests) band += Mathf.Lerp(0.6f, 1f, size) * Gauss(Wrap(crest - cells) - at, width);
        return Mathf.Min(band, 1f) * Mathf.Lerp(0.8f, 1f, Patches(u, cells * 0.5f));
    }

    // One half of the far-sea swell's sine: the positive half (sign 1) is the light, the negative half (sign -1) the dark, so
    // drawn together they are one smooth wave of light and shade per crest, however unevenly Waves spaces its crests. Larger
    // texture rows are further shoreward, as in Swell.
    private static float SwellSine(List<(float cells, float size)> crests, float cells, float u, float sign)
    {
        if (crests.Count == 0) return 0f;
        // The crest just seaward of this row (at or below it, wrapping round the texture) and the next one shoreward.
        int seaward = crests.Count - 1;
        for (int i = 0; i < crests.Count; i++)
            if (crests[i].cells <= cells) seaward = i;
        var (from, fromSize) = crests[seaward];
        var (to, toSize) = crests[(seaward + 1) % crests.Count];
        float span = Mathf.Repeat(to - from, RepeatCells);
        if (span <= 0f) span = RepeatCells;
        float s = Mathf.Repeat(cells - from, RepeatCells) / span;
        float wave = sign * Mathf.Cos(2f * Mathf.PI * (s - SwellSineLightAt));
        return Mathf.Max(wave, 0f) * Mathf.Lerp(0.6f, 1f, Mathf.Lerp(fromSize, toSize, s)) * Mathf.Lerp(0.8f, 1f, Patches(u, cells * 0.5f));
    }

    // A soft breakup along the shore from 0.55 to 1, tiling in both directions (whole periods only).
    private static float Patches(float u, float cells)
    {
        float v = cells / RepeatCells;
        float n = Mathf.Sin(2f * Mathf.PI * (3f * u + 2f * v)) * 0.5f + Mathf.Sin(2f * Mathf.PI * (7f * u - 5f * v) + 1.3f) * 0.3f
                  + Mathf.Sin(2f * Mathf.PI * (13f * u + 11f * v) + 2.1f) * 0.2f;
        return Mathf.Lerp(0.55f, 1f, n * 0.5f + 0.5f);
    }

    private static float Gauss(float delta, float width) => Mathf.Exp(-delta * delta / (2f * width * width));

    private static float Wrap(float cells) => Mathf.Repeat(cells + RepeatCells / 2f, RepeatCells) - RepeatCells / 2f;

    // Waves' crest rows, in cells along the texture, with each crest's size (0 to 1) from how strongly its row is drawn.
    private static List<(float cells, float size)> Crests(Texture2D roller)
    {
        var crests = new List<(float, float)>();
        if (roller == null || !roller.isReadable) return crests;
        var pixels = roller.GetPixels32();
        int w = roller.width, h = roller.height;
        var rows = new float[h];
        for (int y = 0; y < h; y++)
        {
            float sum = 0f;
            for (int x = 0; x < w; x++) sum += pixels[y * w + x].a;
            rows[y] = sum / w;
        }
        float max = 0f;
        foreach (float r in rows) max = Mathf.Max(max, r);
        if (max <= 0f) return crests;
        // A crest is the peak of a run of rows above a quarter of the strongest row.
        int start = -1;
        for (int y = 0; y <= h; y++)
        {
            bool on = y < h && rows[y] > max * 0.25f;
            if (on && start < 0) start = y;
            if (!on && start >= 0)
            {
                int peak = start;
                for (int i = start; i < y; i++) if (rows[i] > rows[peak]) peak = i;
                crests.Add(((peak + 0.5f) / h * RepeatCells, rows[peak] / max));
                start = -1;
            }
        }
        return crests;
    }
}
