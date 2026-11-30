using System;
using Verse;

namespace Spearfishing;

// Runs one soft surf layer's build or draw step, on a map section or on a strip beyond the map edge (spec .scratch/horizon-api,
// "Soft surf beyond the edge"). The same layer classes are built on both: Endless Horizon builds one instance of each over its
// strips beyond the edge (HorizonEdge) inside Waves' shore scope, in which Waves' own ShoreField methods answer beyond the edge,
// so the layers need no new layout maths and keep their materials, queues and scroll. With joinMapEdge it also rebuilds the
// map's own border sections inside that scope, so both sides meet.
//
// Which breaker owns an error: on the map, soft surf's (SoftSurf.Guard, WavesBridge.TripSoftSurf); beyond the edge, the horizon
// edge's (HorizonBridge.Guard, TripHorizon), which only hides the edge layers and asks Endless Horizon to rebuild without them,
// so it is safe to trip from inside Endless Horizon's build or draw. An edge error turns off only the extension, and soft surf
// on the map stays applied. The soft surf forced error (simulateSoftSurfDrawError) is asked only on the map, so an edge layer
// never takes it; the edge has its own one-shot for developer tests.
public static class SoftSurfStep
{
    // The soft surf layers built beyond the edge too: all four. The swell reads its own field, which covers the ring (SwellField).
    internal static readonly Type[] EdgeLayers =
        { typeof(SectionLayer_SurfVeil), typeof(SectionLayer_SurfFoam), typeof(SectionLayer_SurfRoller), typeof(SectionLayer_Swell) };

    // Registers the four with Endless Horizon, in Waves' shore scope, when Endless Horizon offers it (its Waves integration is
    // on). From HorizonStartup only.
    internal static void RegisterEdgeLayers()
    {
        if (!HorizonBridge.Has(HorizonEdge.ShoreScope))
        {
            // Not translated (developer text).
            Log.Warning("[Spearfishing] Horizon edge: Endless Horizon offers no Waves shore scope (waves.shore), so soft surf stops at the map edge; reef and kelp still carry on past it."); // not translated
            return;
        }
        foreach (var type in EdgeLayers)
            // Only while soft surf is applied, and the swell only while its own setting is on too. The swell lies only on open sea, so a strip gets one only with sea under it; the
            // surf, near sea.
            HorizonEdge.Register(type, type == typeof(SectionLayer_Swell)
                    ? static (map, rect) => SoftSurf.SwellApplied && HorizonEdge.SeaNear(map, rect, 0)
                    : static (map, rect) => SoftSurf.Applied && HorizonEdge.SeaNear(map, rect),
                shore: true, joinMapEdge: true);
    }

    // Whether the section is a stand-in beyond the map edge.
    internal static bool OnEdge(Section section) => HorizonEdge.OnEdge(section);

    // A soft surf layer's Visible: on the map as RimWorld decides (it never builds a hidden layer, and the layers build no mesh
    // while soft surf is off); beyond the edge only while the extension is on and soft surf applied, so turning either off hides
    // the edge at once.
    internal static bool Visible(Section section) => !OnEdge(section) || (HorizonBridge.On && SoftSurf.Applied);

    // A build step: on the map inside soft surf's guard, beyond the edge inside the horizon edge's (onFail drops a half-built
    // mesh in both).
    internal static void Build<T>(T layer, Section section, Action<T> step, string reason, Action<T> onFail) where T : SectionLayer
    {
        if (!OnEdge(section))
        {
            SoftSurf.Guard(layer, step, reason, onFail);
            return;
        }
        HorizonBridge.Guard(layer, step, "a soft surf layer threw while building beyond the edge", onFail); // not translated
    }

    // A draw step: on the map inside soft surf's guard, after soft surf's forced error; beyond the edge inside the horizon
    // edge's, after the edge's.
    internal static void Draw<T>(T layer, Section section, Action<T> step, string reason) where T : SectionLayer
    {
        // A struct owner and a static lambda, so a per-frame draw allocates nothing.
        if (!OnEdge(section))
        {
            SoftSurf.Guard((layer, step), static s =>
            {
                SoftSurf.ThrowIfSimulated();
                s.step(s.layer);
            }, reason);
            return;
        }
        HorizonBridge.Guard((layer, step), static s =>
        {
            ThrowIfSimulatedOnEdge();
            s.step(s.layer);
        }, "a soft surf layer threw while drawing beyond the edge"); // not translated
    }

    // ---- Developer tests only ----

    // A one-shot forced error in the next soft surf layer drawn beyond the edge, to check it trips the horizon breaker and not
    // soft surf's.
    public static bool SimulateEdgeDrawErrorForDeveloperTests;

    private static void ThrowIfSimulatedOnEdge()
    {
        if (!SimulateEdgeDrawErrorForDeveloperTests) return;
        SimulateEdgeDrawErrorForDeveloperTests = false;
        throw new InvalidOperationException("simulated soft surf edge draw error (developer test)"); // not translated
    }
}
