using RimWorld;
using UnityEngine;
using Verse;

namespace Spearfishing;

// Soft surf's veil: SurfArt's soft veil (a faint base, white water at and just behind each breaking
// crest, clearing within a few cells) laid out exactly as Waves lays out its own veil, by Waves' own UV, alpha and water-colour
// methods, in both of its shore directions, and scrolled with Waves' veil. Drawn above the dive art, so the reef, fish and the
// dive shadow sit under it. Waves' own veil is hidden while soft surf is applied. Built only while soft surf is applied.
public class SectionLayer_SurfVeil : SectionLayer
{
    private const float WhiteWater = 0.25f;

    private static Material veil, veilTurned;
    private static int offsetFrame = -1;

    public SectionLayer_SurfVeil(Section section) : base(section)
    {
        relevantChangeTypes = (ulong)MapMeshFlagDefOf.Terrain;
    }

    // Always visible on the map: RimWorld never builds a layer while it reports itself hidden. It builds no mesh while soft surf
    // is not applied, and SoftSurf rebuilds it on every map when that changes. Beyond the edge, see SoftSurfStep.Visible.
    public override bool Visible => base.Visible && SoftSurfStep.Visible(section);

    public override void Regenerate()
    {
        ClearSubMeshes(MeshParts.All);
        if (!SoftSurf.Applied) return;
        SoftSurfStep.Build(this, section, static layer => layer.Build(), "its veil layer threw while building", // not translated
            static layer => layer.ClearSubMeshes(MeshParts.All));
    }

    private void Build()
    {
        if (WavesBridge.SurfVeilRenderQueue is not { } queue) return;
        var field = WavesBridge.SurfFieldFor(Map);
        var roller = WavesBridge.RollerTexture;
        if (field == null || roller == null) return;
        veil ??= new Material(ShaderDatabase.TransparentPostLight) { mainTexture = SurfArt.SoftVeil(roller), renderQueue = queue };
        veilTurned ??= new Material(ShaderDatabase.TransparentPostLight) { mainTexture = SurfArt.SoftVeil(roller), renderQueue = queue };
        // How cold the coast is, for Waves' water colour: 0 from 18 C up, 1 at -6 C and below.
        float cold = 1f - Mathf.Clamp01((Map.TileInfo.temperature + 6f) / 24f);
        Build(field, cold, false);
        Build(field, cold, true);
        FinalizeMesh(MeshParts.All);
    }

    private void Build(WavesBridge.SurfField field, float cold, bool turned)
    {
        var rect = section.CellRect;
        int w = rect.Width + 1, h = rect.Height + 1;
        var alpha = new float[w * h];
        bool any = false;
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                float a = WavesBridge.VeilStrength(field, rect.minX + i, rect.minZ + j, turned);
                alpha[j * w + i] = a;
                any |= a > 0f;
            }
        if (!any) return;

        var mesh = GetSubMesh(turned ? veilTurned : veil);
        var index = new int[w * h];
        for (int k = 0; k < index.Length; k++) index[k] = -1;
        float altitude = AltitudeLayer.TerrainScatter.AltitudeFor() + 0.002f;
        int Vertex(int i, int j)
        {
            int at = j * w + i;
            if (index[at] >= 0) return index[at];
            int x = rect.minX + i, z = rect.minZ + j;
            index[at] = mesh.verts.Count;
            mesh.verts.Add(new Vector3(x, altitude, z));
            // White water is bubbles and stirred sand, so the veil is Waves' water colour lifted toward white: drawn in the water
            // colour alone it vanished against the water around it.
            var tint = Color32.Lerp(WavesBridge.VeilColor(field, x, z, cold), new Color32(240, 248, 245, 255), WhiteWater);
            mesh.colors.Add(new Color32(tint.r, tint.g, tint.b, (byte)Mathf.Clamp(Mathf.RoundToInt(alpha[at] * 255f), 0, 255)));
            mesh.uvs.Add(WavesBridge.SurfUv(x, z, field.ShoaledDistance(x, z), turned));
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
        if (!SoftSurf.Applied || veil == null) return;
        SoftSurfStep.Draw(this, section, static layer => layer.Draw(), "its veil layer threw while drawing"); // not translated
    }

    private void Draw()
    {
        if (offsetFrame != Time.frameCount)
        {
            offsetFrame = Time.frameCount;
            veil.mainTextureOffset = veilTurned.mainTextureOffset = WavesBridge.SurfOffset;
            veil.color = veilTurned.color = WavesBridge.VeilTint;
        }
        base.DrawLayer();
    }
}
