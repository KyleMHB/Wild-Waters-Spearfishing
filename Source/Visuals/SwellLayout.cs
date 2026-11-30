using System;

namespace Spearfishing;

// The layout of soft surf's open-sea swell away from the shore (ticket 07): its own distance from the shore and the wave phase
// laid along it. Plain C# with no RimWorld or Unity references, so the unit tests can run it on made-up coasts; SwellField
// feeds it a map's sea and SectionLayer_Swell lays the swell textures on the result.
//
// Waves' own distance field stops counting 64 cells out, so the swell laid on it alone has no bands beyond that and bunches
// up just inside. This one has no cap: it is the exact distance to the nearest non-sea cell. Away from the shore it is
// smoothed over a window that grows with distance, so far-out swells are broad and nearly straight and bend to the coast only
// as they come in, as real swell refracts over shoaling water. Its phase is then stretched, so offshore crests are further
// apart (and, from the same texture scroll, travel faster) than at the break. Within BlendFrom cells of the shore the swell
// keeps Waves' layout, so it still rolls in on a roller's line; between BlendFrom and BlendTo it hands over to this one.
internal static class SwellLayout
{
    // Cells from the shore over which the swell's phase moves from Waves' layout to this one.
    public const float BlendFrom = 20f, BlendTo = 40f;
    // Beyond StretchFrom the phase grows ever slower with distance, to FarSlope per cell from StretchTo out: the crest spacing
    // doubles. It starts once the hand-off is done, so the hand-off is at Waves' spacing.
    public const float StretchFrom = 40f, StretchTo = 75f, FarSlope = 0.5f;
    // The smoothing window's half width in cells: about Waves' own blur near shore, growing by RadiusGrowth per cell from
    // RadiusGrowFrom out, up to MaxRadius. It never exceeds half the distance, so the window never reaches land.
    public const float NearRadius = 9f, RadiusGrowFrom = 30f, RadiusGrowth = 0.8f, MaxRadius = 40f;
    // Waves' texture layout wobbles the crests along the shore by up to a few cells. Once the crests are twice as far apart
    // that wobble would fold them, so far out only WarpKeptFar of it is kept.
    public const float WarpFadeFrom = 30f, WarpFadeTo = 60f, WarpKeptFar = 0.2f;
    // Cells from the shore over which the wide swell bands give way to the smooth far-sea shading.
    public const float FarShadeFrom = 40f, FarShadeTo = 70f;

    public sealed class Result
    {
        // Per cell, row-major (index z * width + x): distance to the nearest non-sea cell (0 on land), and the swell phase in
        // cells of Waves' texture layout, before the hand-off to Waves near the shore.
        public float[] Distance, Phase;
    }

    // The layout for a sea mask (true for sea, row-major). Null when there is no shore at all.
    public static Result Build(bool[] sea, int width, int height)
    {
        // The sea and the land carry on past the map edge as they meet it, so the smoothing near the edge sees the field
        // continue instead of stopping, and swells come in from the edge with the same spacing.
        int margin = (int)Math.Ceiling(2f * MaxRadius) + 1;
        int pw = width + 2 * margin, ph = height + 2 * margin, n = pw * ph;
        var squared = new double[n];
        bool anyLand = false;
        for (int z = 0; z < ph; z++)
            for (int x = 0; x < pw; x++)
            {
                int mx = Math.Min(Math.Max(x - margin, 0), width - 1), mz = Math.Min(Math.Max(z - margin, 0), height - 1);
                bool land = !sea[mz * width + mx];
                anyLand |= land;
                squared[z * pw + x] = land ? 0d : Far;
            }
        if (!anyLand) return null;
        SquaredDistance(squared, pw, ph);

        var distance = new float[n];
        var radius = new float[n];
        for (int i = 0; i < n; i++)
        {
            distance[i] = squared[i] <= 0d ? 0f : (float)Math.Sqrt(squared[i]) - 0.5f;
            radius[i] = Radius(distance[i]);
        }
        var smoothed = Smooth(Smooth(distance, radius, pw, ph), radius, pw, ph);

        var result = new Result { Distance = new float[width * height], Phase = new float[width * height] };
        for (int z = 0; z < height; z++)
            for (int x = 0; x < width; x++)
            {
                int at = (z + margin) * pw + x + margin;
                result.Distance[z * width + x] = distance[at];
                result.Phase[z * width + x] = Stretch(smoothed[at]);
            }
        return result;
    }

    // The smoothing window's half width at a distance from the shore.
    public static float Radius(float distance) =>
        distance <= 0f ? 0f : Math.Min(Math.Min(distance * 0.5f, MaxRadius), NearRadius + RadiusGrowth * Math.Max(distance - RadiusGrowFrom, 0f));

    // The phase at a smoothed distance: equal to it up to StretchFrom, then growing ever slower to FarSlope per cell. The slope
    // eases along a smoothstep, so the phase is the smoothstep's integral; it always increases.
    public static float Stretch(float distance)
    {
        if (distance <= StretchFrom) return distance;
        float length = StretchTo - StretchFrom, lost = 1f - FarSlope;
        if (distance >= StretchTo) return StretchTo - lost * length * 0.5f + FarSlope * (distance - StretchTo);
        float t = (distance - StretchFrom) / length;
        return distance - lost * length * (t * t * t - t * t * t * t * 0.5f);
    }

    // The swell's phase at a point `distance` cells from the shore: Waves' layout (near) inside BlendFrom, this one (far)
    // beyond BlendTo, a smooth blend between.
    public static float Blend(float near, float far, float distance) => near + (far - near) * SmoothStep(BlendFrom, BlendTo, distance);

    // The phase the swell mesh lays on beyond BlendFrom: the blend, less the part of Waves' crest wobble (in cells) taken out.
    public static float OffshorePhase(float near, float far, float distance, float wobble) =>
        Blend(near, far, distance) - WarpRemoved(distance) * wobble;

    // How much of Waves' crest wobble to take out at a distance from the shore.
    public static float WarpRemoved(float distance) => (1f - WarpKeptFar) * SmoothStep(WarpFadeFrom, WarpFadeTo, distance);

    // How far the swell's shading has moved from the wide bands to the smooth far-sea shading.
    public static float FarShade(float distance) => SmoothStep(FarShadeFrom, FarShadeTo, distance);

    // A field's value at a mesh corner (x, z) of a width x height grid (row-major): the mean of the four cells round it, as
    // Waves samples its own field. A cell past the grid reads the nearest cell of the grid, so corners at and past its edge
    // carry the edge on (the strips beyond the map edge reach past the field's grid by up to a strip's width).
    public static float Corner(float[] values, int width, int height, int x, int z)
    {
        int x0 = Math.Min(Math.Max(x - 1, 0), width - 1), x1 = Math.Min(Math.Max(x, 0), width - 1);
        int z0 = Math.Min(Math.Max(z - 1, 0), height - 1), z1 = Math.Min(Math.Max(z, 0), height - 1);
        return (values[z0 * width + x0] + values[z0 * width + x1] + values[z1 * width + x0] + values[z1 * width + x1]) * 0.25f;
    }

    public static float SmoothStep(float from, float to, float value)
    {
        float t = Math.Min(Math.Max((value - from) / (to - from), 0f), 1f);
        return t * t * (3f - 2f * t);
    }

    private const double Far = 1e20;

    // Exact squared Euclidean distance to the nearest zero cell, by the lower envelope of parabolas along each column and then
    // each row (Felzenszwalb and Huttenlocher, "Distance Transforms of Sampled Functions", 2012).
    private static void SquaredDistance(double[] grid, int width, int height)
    {
        int longest = Math.Max(width, height);
        var f = new double[longest];
        var d = new double[longest];
        var v = new int[longest];
        var bounds = new double[longest + 1];
        for (int x = 0; x < width; x++)
        {
            for (int z = 0; z < height; z++) f[z] = grid[z * width + x];
            Envelope(f, height, d, v, bounds);
            for (int z = 0; z < height; z++) grid[z * width + x] = d[z];
        }
        for (int z = 0; z < height; z++)
        {
            Array.Copy(grid, z * width, f, 0, width);
            Envelope(f, width, d, v, bounds);
            Array.Copy(d, 0, grid, z * width, width);
        }
    }

    private static void Envelope(double[] f, int n, double[] d, int[] v, double[] bounds)
    {
        int k = 0;
        v[0] = 0;
        bounds[0] = double.NegativeInfinity;
        bounds[1] = double.PositiveInfinity;
        for (int q = 1; q < n; q++)
        {
            double s;
            while (true)
            {
                int p = v[k];
                s = (f[q] + (double)q * q - (f[p] + (double)p * p)) / (2d * (q - p));
                if (s > bounds[k]) break;
                k--;
            }
            k++;
            v[k] = q;
            bounds[k] = s;
            bounds[k + 1] = double.PositiveInfinity;
        }
        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (bounds[k + 1] < q) k++;
            double delta = q - v[k];
            d[q] = delta * delta + f[v[k]];
        }
    }

    // The mean of each cell's square window of half width radius[cell], from a summed-area table. A fractional radius blends
    // the two whole windows round it, so the mean changes smoothly as the radius grows. Windows are cut at the grid's edge.
    private static float[] Smooth(float[] values, float[] radius, int width, int height)
    {
        int stride = width + 1;
        var sum = new double[stride * (height + 1)];
        for (int z = 0; z < height; z++)
        {
            double row = 0d;
            for (int x = 0; x < width; x++)
            {
                row += values[z * width + x];
                sum[(z + 1) * stride + x + 1] = sum[z * stride + x + 1] + row;
            }
        }
        double Mean(int x, int z, int r)
        {
            int x0 = Math.Max(x - r, 0), z0 = Math.Max(z - r, 0), x1 = Math.Min(x + r, width - 1) + 1, z1 = Math.Min(z + r, height - 1) + 1;
            double total = sum[z1 * stride + x1] - sum[z0 * stride + x1] - sum[z1 * stride + x0] + sum[z0 * stride + x0];
            return total / ((x1 - x0) * (z1 - z0));
        }
        var smoothed = new float[values.Length];
        for (int z = 0; z < height; z++)
            for (int x = 0; x < width; x++)
            {
                int at = z * width + x;
                float r = radius[at];
                if (r <= 0f)
                {
                    smoothed[at] = values[at];
                    continue;
                }
                int whole = (int)r;
                double frac = r - whole;
                double inner = whole == 0 ? values[at] : Mean(x, z, whole);
                smoothed[at] = (float)(frac <= 0d ? inner : inner + (Mean(x, z, whole + 1) - inner) * frac);
            }
        return smoothed;
    }
}
