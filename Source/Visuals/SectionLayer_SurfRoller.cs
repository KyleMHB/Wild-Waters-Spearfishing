using RimWorld;
using UnityEngine;
using Verse;

namespace Spearfishing;

// Soft surf's rollers: Waves' rollers redrawn, while Waves' own are hidden, on soft surf's shoaled
// distance (SurfArt.ShoalLag), so they slow and bunch up near the shore. Drawn twice, so they read white over soft surf's
// clearer water as Waves' half-opaque rollers do over its solid veil band. Laid out by Waves' own roller methods in both shore
// directions, on fresh copies of Waves' roller material kept on its scroll each frame. Built only while soft surf is applied.
public class SectionLayer_SurfRoller : SectionLayer
{
    // How strongly each of the two copies draws: half-opaque rollers drawn twice at this strength end up about 75% opaque.
    private const float Boost = 1f;
    // Near the shore the copy draws alone over clear water, so it draws at twice Waves' strength to read white.
    private const float BoreBoost = 2f;
    private static int syncFrame = -1;

    public SectionLayer_SurfRoller(Section section) : base(section)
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
        SoftSurfStep.Build(this, section, static layer => layer.Build(), "its roller layer threw while building", // not translated
            static layer => layer.ClearSubMeshes(MeshParts.All));
    }

    private void Build()
    {
        if (WavesBridge.RollerBoostMaterial(false) == null) return;
        var field = WavesBridge.SurfFieldFor(Map);
        if (field == null) return;
        Build(field, false, false);
        Build(field, true, false);
        Build(field, false, true);
        Build(field, true, true);
        FinalizeMesh(MeshParts.All);
    }

    // The boost over Waves' rollers, or (bore) the white line carried on where Waves' rollers fade near the shore.
    private void Build(WavesBridge.SurfField field, bool turned, bool bore)
    {
        var rect = section.CellRect;
        int w = rect.Width + 1, h = rect.Height + 1;
        var alpha = new float[w * h];
        bool any = false;
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                int x = rect.minX + i, z = rect.minZ + j;
                // Near the shore Waves fades its rollers out before they reach the sand, so the waves seemed to vanish; the bore
                // copy carries each white line on to the waterline, where SectionLayer_SurfFoam's bore churns behind it.
                float roller = WavesBridge.RollerStrength(field, x, z, turned);
                float a = bore ? Mathf.Max(WavesBridge.BoreStrength(field, x, z, turned) - roller, 0f) : roller;
                alpha[j * w + i] = a;
                any |= a > 0f;
            }
        if (!any) return;

        var mesh = GetSubMesh(bore ? WavesBridge.RollerBoreMaterial(turned) : WavesBridge.RollerBoostMaterial(turned));
        var index = new int[w * h];
        for (int k = 0; k < index.Length; k++) index[k] = -1;
        float altitude = AltitudeLayer.TerrainScatter.AltitudeFor() + 0.005f;
        int Vertex(int i, int j)
        {
            int at = j * w + i;
            if (index[at] >= 0) return index[at];
            int x = rect.minX + i, z = rect.minZ + j;
            index[at] = mesh.verts.Count;
            mesh.verts.Add(new Vector3(x, altitude, z));
            mesh.colors.Add(new Color32(255, 255, 255, (byte)Mathf.Clamp(Mathf.RoundToInt(alpha[at] * 255f), 0, 255)));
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
        if (!SoftSurf.Applied) return;
        SoftSurfStep.Draw(this, section, static layer => layer.Draw(), "its roller layer threw while drawing"); // not translated
    }

    private void Draw()
    {
        if (syncFrame != Time.frameCount)
        {
            syncFrame = Time.frameCount;
            WavesBridge.SyncRollerBoost(Boost, BoreBoost);
        }
        base.DrawLayer();
        // The second copy of the rollers (not the bore, which already draws at double strength).
        foreach (var subMesh in subMeshes)
            if (subMesh.finalized && !subMesh.disabled && subMesh.material != WavesBridge.RollerBoreMaterial(false) && subMesh.material != WavesBridge.RollerBoreMaterial(true))
                Graphics.DrawMesh(subMesh.mesh, Matrix4x4.identity, subMesh.material, subMesh.renderLayer);
    }
}
