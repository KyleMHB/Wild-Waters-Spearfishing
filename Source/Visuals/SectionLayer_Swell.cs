using RimWorld;
using UnityEngine;
using Verse;

namespace Spearfishing;

// Soft surf's open-sea swell: SurfArt's swell textures laid over the sea with Waves' own shore UVs and scroll. Near the shore
// the swell follows Waves' layout, so each swell rolls in on the line of one of Waves' rollers and becomes it at the break;
// further out it follows soft surf's own swell field (SwellField, SwellLayout), which reaches the map edge, spaces the swells
// further apart and straightens them. Each swell is two faint bands: a pale line where its shoreward face catches the sky and
// a soft shade on its back, so it reads as a shape in the water rather than a drifting haze. It fades in where Waves' veil
// fades out and covers the open sea beyond. Further out it crossfades to SurfArt's wider pair with a dimmer face, so
// deep-water swell reads long, low and subdued and steepens and tightens as it comes in, and on the far sea to a smooth sine
// of light and shade. Every blend is baked into the vertex alpha and UVs at build time. Built only while soft surf is applied.
// With Endless Horizon it is also built on the strips beyond the map edge that hold open sea (SoftSurfStep), on the same swell
// field, which covers the ring there, so its phase and direction run on across the edge.
public class SectionLayer_Swell : SectionLayer
{
    private const float FadeInFrom = 10f, FadeInTo = 20f;
    // Cells from the shore over which the narrow swell gives way to the wide one; inside WideFrom it is exactly as before.
    // The blend eases out, quick at first: the first swell behind the break sits about 15 to 20 cells out, and while it
    // stayed narrow and bright there it read as a second roller. At WideFrom the fade-in has the swell nearly invisible, so
    // the kink there does not show.
    private const float WideFrom = 12f, WideTo = 42f;
    private static readonly Color FaceTint = new(0.78f, 0.92f, 0.95f, 0.22f), ShadeTint = new(0.02f, 0.09f, 0.12f, 0.2f);
    // The wide pair's strength: the face at about a third of the narrow face's, the shade keeping most of its own.
    private static readonly Color WideFaceTint = new(0.78f, 0.92f, 0.95f, 0.075f), WideShadeTint = new(0.02f, 0.09f, 0.12f, 0.17f);
    // The far sea's sine: broad halves, so lighter than the wide pair's peaks.
    private static readonly Color SineLightTint = new(0.78f, 0.92f, 0.95f, 0.06f), SineDarkTint = new(0.02f, 0.09f, 0.12f, 0.12f);

    private static Material face, shade, wideFace, wideShade, sineLight, sineDark;
    private static int offsetFrame = -1;

    public SectionLayer_Swell(Section section) : base(section)
    {
        relevantChangeTypes = (ulong)MapMeshFlagDefOf.Terrain;
    }

    // Always visible on the map: RimWorld never builds a layer while it reports itself hidden. It builds no mesh while soft surf
    // is not applied, and SoftSurf rebuilds it on every map when that changes. Beyond the edge, see SoftSurfStep.Visible.
    // Beyond the edge it also hides at once when the swell setting goes off (SoftSurf.SwellApplied).
    public override bool Visible => base.Visible && SoftSurfStep.Visible(section) && (!SoftSurfStep.OnEdge(section) || SoftSurf.SwellApplied);

    public override void Regenerate()
    {
        ClearSubMeshes(MeshParts.All);
        if (!SoftSurf.SwellApplied) return;
        SoftSurfStep.Build(this, section, static layer => layer.Build(), "its swell layer threw while building", // not translated
            static layer => layer.ClearSubMeshes(MeshParts.All));
    }

    private void Build()
    {
        if (WavesBridge.SwellRenderQueue is not { } queue) return;
        var field = WavesBridge.SurfFieldFor(Map);
        var roller = WavesBridge.RollerTexture;
        if (field == null || roller == null) return;
        var swell = SwellField.For(Map, SoftSurfStep.OnEdge(section));
        shade ??= Make(SurfArt.SwellShade(roller), ShadeTint, queue);
        wideShade ??= Make(SurfArt.SwellWideShade(roller), WideShadeTint, queue);
        sineDark ??= Make(SurfArt.SwellSineDark(roller), SineDarkTint, queue);
        face ??= Make(SurfArt.SwellFace(roller), FaceTint, queue);
        wideFace ??= Make(SurfArt.SwellWideFace(roller), WideFaceTint, queue);
        sineLight ??= Make(SurfArt.SwellSineLight(roller), SineLightTint, queue);

        var rect = section.CellRect;
        int w = rect.Width + 1, h = rect.Height + 1;
        var narrow = new float[w * h];
        var wide = new float[w * h];
        var sine = new float[w * h];
        var uvs = new Vector3[w * h];
        bool anyNarrow = false, anyWide = false, anySine = false;
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                int x = rect.minX + i, z = rect.minZ + j, at = j * w + i;
                if (field.Strength(x, z) < 1f) continue;
                float distance = field.Distance(x, z);
                float a = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(FadeInFrom, FadeInTo, distance));
                float t = 1f - Mathf.Pow(1f - Mathf.InverseLerp(WideFrom, WideTo, distance), 2f);
                // Soft surf's own distance has no cap, so the far shading and the phase hand-off key on it; inside BlendFrom
                // both are Waves' layout exactly.
                float own = swell?.Distance(x, z) ?? 0f, far = swell == null ? 0f : SwellLayout.FarShade(own);
                narrow[at] = a * (1f - t);
                wide[at] = a * t * (1f - far);
                sine[at] = a * t * far;
                anyNarrow |= narrow[at] > 0f;
                anyWide |= wide[at] > 0f;
                anySine |= sine[at] > 0f;
                uvs[at] = Uv(field, swell, x, z, own);
            }
        if (!anyNarrow && !anyWide && !anySine) return;
        // Shades first, so the faces draw over them.
        if (anyNarrow) Build(field, rect, narrow, uvs, GetSubMesh(shade));
        if (anyWide) Build(field, rect, wide, uvs, GetSubMesh(wideShade));
        if (anySine) Build(field, rect, sine, uvs, GetSubMesh(sineDark));
        if (anyNarrow) Build(field, rect, narrow, uvs, GetSubMesh(face));
        if (anyWide) Build(field, rect, wide, uvs, GetSubMesh(wideFace));
        if (anySine) Build(field, rect, sine, uvs, GetSubMesh(sineLight));
        FinalizeMesh(MeshParts.All);
    }

    // The swell texture's UV at a mesh corner: Waves' shoaled layout near the shore, soft surf's own swell field beyond
    // SwellLayout.BlendTo. Waves' layout adds a wobble along the shore (WavesBridge.SurfWobble); far out, where the crests are
    // twice as far apart, most of it is taken out again so they run straight and never fold.
    private static Vector3 Uv(WavesBridge.SurfField field, SwellField swell, int x, int z, float own)
    {
        float near = field.ShoaledDistance(x, z);
        if (swell == null || own <= SwellLayout.BlendFrom) return WavesBridge.SurfUv(x, z, near);
        float wobble = own > SwellLayout.WarpFadeFrom ? WavesBridge.SurfWobble(x, z) : 0f;
        return WavesBridge.SurfUv(x, z, SwellLayout.OffshorePhase(near, swell.Phase(x, z), own, wobble));
    }

    private static Material Make(Texture2D texture, Color tint, int queue) =>
        new(ShaderDatabase.TransparentPostLight) { mainTexture = texture, color = tint, renderQueue = queue };

    private static void Build(WavesBridge.SurfField field, CellRect rect, float[] alpha, Vector3[] uvs, LayerSubMesh mesh)
    {
        int w = rect.Width + 1, h = rect.Height + 1;
        var index = new int[w * h];
        for (int k = 0; k < index.Length; k++) index[k] = -1;
        float altitude = AltitudeLayer.TerrainScatter.AltitudeFor() + 0.004f;
        int Vertex(int i, int j)
        {
            int at = j * w + i;
            if (index[at] >= 0) return index[at];
            int x = rect.minX + i, z = rect.minZ + j;
            index[at] = mesh.verts.Count;
            mesh.verts.Add(new Vector3(x, altitude, z));
            mesh.colors.Add(new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha[at] * 255f)));
            mesh.uvs.Add(uvs[at]);
            return index[at];
        }
        for (int j = 0; j < h - 1; j++)
            for (int i = 0; i < w - 1; i++)
            {
                int at = j * w + i;
                if (alpha[at] <= 0f && alpha[at + 1] <= 0f && alpha[at + w] <= 0f && alpha[at + w + 1] <= 0f) continue;
                int x = rect.minX + i, z = rect.minZ + j;
                if (field.Covered(x, z) || !field.HasRow(z)) continue;
                int a = Vertex(i, j), b = Vertex(i, j + 1), c = Vertex(i + 1, j + 1), d = Vertex(i + 1, j);
                mesh.tris.Add(a); mesh.tris.Add(b); mesh.tris.Add(c);
                mesh.tris.Add(a); mesh.tris.Add(c); mesh.tris.Add(d);
            }
    }

    public override void DrawLayer()
    {
        if (!SoftSurf.SwellApplied || face == null) return;
        SoftSurfStep.Draw(this, section, static layer => layer.Draw(), "its swell layer threw while drawing"); // not translated
    }

    private void Draw()
    {
        if (offsetFrame != Time.frameCount)
        {
            offsetFrame = Time.frameCount;
            var offset = WavesBridge.SurfOffset;
            face.mainTextureOffset = offset;
            shade.mainTextureOffset = offset;
            wideFace.mainTextureOffset = offset;
            wideShade.mainTextureOffset = offset;
            sineLight.mainTextureOffset = offset;
            sineDark.mainTextureOffset = offset;
        }
        base.DrawLayer();
    }
}
