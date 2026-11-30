using UnityEngine;
using Verse;

namespace Spearfishing;

// An urchin barren (threat events ticket 02) drawn over the cells it grazed, in place of their reef or kelp: the approved
// drained floor each cell keeps, with dark urchins (art/urchin-barren/APPROVAL.md, candidate B; ticket 43 tried D and went back).
// One layer per kept floor, drawn like the floor overlays (same queue, edge fade and deep strength). Barren kelp is still, so
// no sway. Inside Waves' shore veil a passing swell band wiped the barren out while kelp kept showing, so it gets the same
// faint copy over the veil as kelp (SectionLayer_Kelp).
// Culled cells waiting to regrow draw nothing, as bare sea floor.
public abstract class SectionLayer_UrchinBarren : SectionLayer_FloorOverlay
{
    // Kelp's strength through the swell, so a barren and its kelp neighbours fade alike under a band.
    private const float ThroughSwell = 0.45f;
    private static readonly System.Collections.Generic.Dictionary<Material, Material> overVeil = new();

    protected SectionLayer_UrchinBarren(Section section) : base(section)
    {
    }

    protected override void Draw()
    {
        base.Draw();
        if (!Visible || subMeshes.Count == 0) return;
        // The overlay builds at most one submesh, for its one material.
        var subMesh = subMeshes[0];
        if (!subMesh.finalized || subMesh.disabled) return;
        if (OverVeil(subMesh.material) is { } faint) Graphics.DrawMesh(subMesh.mesh, Matrix4x4.identity, faint, subMesh.renderLayer);
    }

    // The faint copy of a barren material over the veil, made once; null without the queue over the veil.
    private static Material OverVeil(Material under)
    {
        if (overVeil.TryGetValue(under, out var faint)) return faint;
        faint = WavesBridge.SeaArtRenderQueue is { } queue && queue != under.renderQueue
            ? new Material(under) { renderQueue = queue, color = new Color(1f, 1f, 1f, ThroughSwell) }
            : null;
        overVeil[under] = faint;
        return faint;
    }

    protected override bool AnyOnMap(MapComponent_FishStock floor) => floor.BarrenCellCount > 0;

    // Barrens stay on the map: the reef beyond the edge doesn't follow them.
    protected override bool ShowsBeyondEdge => false;

    protected override bool Shows(MapComponent_FishStock floor, IntVec3 cell) => floor.MarkAt(cell) == Mark && floor.IsBarren(cell);
}

public class SectionLayer_UrchinBarrenReef : SectionLayer_UrchinBarren
{
    private static Material material;

    public SectionLayer_UrchinBarrenReef(Section section) : base(section)
    {
    }

    protected override FloorMark Mark => FloorMark.Reef;
    protected override Material Material => material ??= MakeMaterial("Spearfishing/Terrain/UrchinBarrenReef");
}

public class SectionLayer_UrchinBarrenKelpBrown : SectionLayer_UrchinBarren
{
    private static Material material;

    public SectionLayer_UrchinBarrenKelpBrown(Section section) : base(section)
    {
    }

    protected override FloorMark Mark => FloorMark.KelpBrown;
    protected override Material Material => material ??= MakeMaterial("Spearfishing/Terrain/UrchinBarrenKelpBrown");
}

public class SectionLayer_UrchinBarrenKelpOlive : SectionLayer_UrchinBarren
{
    private static Material material;

    public SectionLayer_UrchinBarrenKelpOlive(Section section) : base(section)
    {
    }

    protected override FloorMark Mark => FloorMark.KelpOlive;
    protected override Material Material => material ??= MakeMaterial("Spearfishing/Terrain/UrchinBarrenKelpOlive");
}
