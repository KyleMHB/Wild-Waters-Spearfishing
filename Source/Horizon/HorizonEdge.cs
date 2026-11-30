using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Verse;

namespace Spearfishing;

// Spearfishing's layers beyond the map edge while Endless Horizon draws it (spec .scratch/horizon-api). A thin registry over
// Endless Horizon's API: each edge layer type registers once at startup (HorizonStartup) and Endless Horizon creates,
// regenerates, draws and frees one instance of it over each of its strips beyond the edge that the layer wants (by default:
// strips near sea), on a stand-in section whose rect is the strip's. Registration closes when the first ring of any map builds,
// so every layer registers unconditionally and everything decided at runtime goes through `wanted` (false while the extension
// is off) and the layer's Visible (false on the edge while it is off, so a trip hides it at once).
//
// A ring is one build of the edge as Spearfishing saw it (its width and the reef beyond it). Endless Horizon builds a new ring in
// the background while the old one stays on screen, and Spearfishing's build step (registered here, run before its layers)
// makes the new ring as pending; inside Endless Horizon's build callbacks edge layers read the pending ring (RingFor), and
// everything else, map-side code included, the one on screen (RingOnScreen); once Endless Horizon reports the step's result on screen the pending ring becomes current (API.md "Build data in the
// background and publish it"). A map's rings go when Endless Horizon frees its edge.
public static class HorizonEdge
{
    // How far round a strip SeaNear looks for sea, in cells.
    public const int SeaMargin = 4;

    // Spearfishing's build step: the ring, with the reef beyond the edge.
    public const string RingStep = HorizonBridge.Owner + ".ring"; // not translated

    // The scope Endless Horizon enters round soft surf's layer builds, in which Waves' own shore lookups answer beyond the edge.
    public const string ShoreScope = "waves.shore"; // not translated

    // One build of the edge beyond a map.
    public sealed class Ring
    {
        public readonly int Width;
        // The reef and kelp beyond the edge (ReefBeyondEdge), laid out by the build step.
        public EdgeReefLayout Reef;

        internal Ring(int width)
        {
            Width = width;
        }
    }

    private sealed class Rings
    {
        public Ring Current, Pending;
    }

    private static readonly ConditionalWeakTable<Map, Rings> rings = new();

    // The layer types registered, for the developer tests.
    private static readonly List<Type> layerTypes = new();

    // Whether the section is a stand-in beyond the map edge: Endless Horizon's strips never hold a map cell, and a map section's
    // corner is always on the map.
    internal static bool OnEdge(Section section) => !section.botLeft.InBounds(section.map);

    // The map's ring for edge work (the edge layers' Regenerate and wanted, the build step): inside Endless Horizon's build
    // callbacks for the map (HorizonBridge.Building), the pending one from the build step that ran first; otherwise the one on
    // screen. Null while the extension is off or no ring of Spearfishing's is on screen. Map-side code uses RingOnScreen.
    public static Ring RingFor(Map map)
    {
        if (!HorizonBridge.On || map == null || !rings.TryGetValue(map, out var r)) return null;
        return HorizonBridge.Building(map) ? r.Pending ?? r.Current : HorizonBridge.EdgeActive(map) ? r.Current : null;
    }

    // The map's ring on screen, never a pending one: for map-side readers (the map's swell field, the border sections' reef),
    // which run outside Endless Horizon's build callbacks and must match what the edge shows now (API.md: everything outside
    // build callbacks answers from the ring on screen). Null while the extension is off or no ring is on screen.
    public static Ring RingOnScreen(Map map)
    {
        if (!HorizonBridge.On || map == null || !rings.TryGetValue(map, out var r)) return null;
        return HorizonBridge.EdgeActive(map) ? r.Current : null;
    }

    // ---- Registration ----

    // Registers a layer type for Endless Horizon's strips. `wants` says whether a strip gets one (null: SeaNear); it is also
    // asked for the map's own border sections when joinMapEdge. Shore layers (soft surf's) are built inside Waves' shore scope.
    // From HorizonStartup only.
    internal static void Register(Type layerType, Func<Map, CellRect, bool> wants, bool shore, bool joinMapEdge)
    {
        wants ??= static (map, rect) => SeaNear(map, rect);
        string reason = $"asking whether a strip wants {layerType.Name} threw"; // not translated
        if (HorizonBridge.RegisterLayer(layerType, shore ? new[] { ShoreScope } : null,
                (map, rect) => HorizonBridge.On && HorizonBridge.Ask((map, rect, wants), static a => a.wants(a.map, a.rect), false, reason),
                joinMapEdge))
            layerTypes.Add(layerType);
    }

    // Registers the build step, the change observer and the draw callback. From HorizonStartup only.
    internal static void RegisterCallbacks()
    {
        HorizonBridge.RegisterBuildStep(RingStep, BuildRing, new[] { "terrain.base" }); // not translated
        HorizonBridge.Observe(Changed);
        HorizonBridge.RegisterDraw("before", BeforeDraw); // not translated
    }

    // ---- The build step ----

    // Handed to Endless Horizon: never throws, and the enumerator it gives catches its own errors (GuardedSteps).
    private static IEnumerable<bool> BuildRing(Map map) => new GuardedSteps(() => RingSteps(map), "building the ring beyond the edge threw"); // not translated

    private static IEnumerable<bool> RingSteps(Map map)
    {
        // A pending ring left from a build Endless Horizon aborted after this step finished (paused, replaced by a new ring) is
        // never promoted. Every build that builds Spearfishing's layers runs this step first, so dropping it here means no edge
        // layer reads an abandoned ring. Not on Observe's `built`: a new ring announces `built` before the step IDs.
        if (rings.TryGetValue(map, out var r)) r.Pending = null;
        if (!HorizonBridge.On) yield break;
        var ring = new Ring(HorizonBridge.RingWidth(map));
        foreach (bool more in ReefBeyondEdge.Lay(map, ring)) yield return more;
        // Only a finished ring becomes pending.
        rings.GetValue(map, static _ => new Rings()).Pending = ring;
        RingStepFinishedForDeveloperTests?.Invoke(map);
    }

    // Wraps a sliced build so an exception in any slice (or in disposing it) trips the breaker and ends it, instead of reaching
    // Endless Horizon. A try with a catch can't hold a yield, hence the enumerator by hand.
    private sealed class GuardedSteps : IEnumerable<bool>, IEnumerator<bool>
    {
        private readonly Func<IEnumerable<bool>> make;
        private readonly string reason;
        private IEnumerator<bool> inner;

        public GuardedSteps(Func<IEnumerable<bool>> make, string reason)
        {
            this.make = make;
            this.reason = reason;
        }

        public bool Current { get; private set; }

        object System.Collections.IEnumerator.Current => Current;

        public bool MoveNext()
        {
            try
            {
                inner ??= make().GetEnumerator();
                if (!inner.MoveNext()) return false;
                Current = inner.Current;
                return true;
            }
            catch (Exception e)
            {
                HorizonBridge.TripHorizon(reason, e);
                return false;
            }
        }

        public void Dispose()
        {
            try
            {
                inner?.Dispose();
            }
            catch (Exception e)
            {
                HorizonBridge.TripHorizon(reason, e);
            }
            inner = null;
        }

        public void Reset() => throw new NotSupportedException();

        public IEnumerator<bool> GetEnumerator() => this;

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => this;
    }

    // ---- Changes ----

    // Raised for a map when its edge changed under the map's own layers: a new ring on screen, the edge freed, or the extension
    // turned off, so map layers that read the edge at the border can rebuild. Raised from the next edge draw's `before` stage,
    // never during the change: a trip can come from inside a map layer's own build (a border section's reef), and raising it
    // there would rebuild that layer while its build is still running.
    public static event Action<Map> EdgeChanged;

    // Maps whose EdgeChanged waits for the next edge draw.
    private static readonly List<Map> changed = new();

    private static void NotifyChanged(Map map)
    {
        if (!changed.Contains(map)) changed.Add(map);
    }

    // The breaker tripped: every map's border sections rebuild on the next edge draw.
    internal static void Notify_Tripped()
    {
        if (Find.Maps == null) return;
        foreach (var map in Find.Maps) NotifyChanged(map);
    }

    // Endless Horizon's change notifications, after each change is on screen.
    private static void Changed(Map map, string id, CellRect area) => HorizonBridge.Guard((map, id), static c =>
    {
        if (c.map == null) return;
        if (c.id == RingStep)
        {
            // The ring the build step made is on screen now.
            if (!rings.TryGetValue(c.map, out var r) || r.Pending == null) return;
            r.Current = r.Pending;
            r.Pending = null;
            RingsShownForDeveloperTests++;
            NotifyChanged(c.map);
        }
        else if (c.id == "disposed") // not translated
        {
            rings.Remove(c.map);
            NotifyChanged(c.map);
        }
    }, "following an Endless Horizon change threw"); // not translated

    // Endless Horizon's `before` draw stage for a map: raises the waiting EdgeChanged. Runs while the extension is off too, so a
    // trip's border rebuild still happens.
    private static void BeforeDraw(Map map, CellRect view) => HorizonBridge.Guard(map, static _ =>
    {
        RaiseChanged();
        if (HorizonBridge.On) HorizonBridge.ThrowIfSimulated();
    }, "drawing the edge threw"); // not translated

    // Raises the waiting EdgeChanged for every map still in the game. From a copy, as a handler that trips the extension adds
    // its map back for the frame after.
    private static void RaiseChanged()
    {
        if (changed.Count == 0) return;
        var maps = changed.ToArray();
        changed.Clear();
        var current = Find.Maps;
        foreach (var map in maps)
            if (current != null && current.Contains(map)) EdgeChanged?.Invoke(map);
    }

    // ---- Shared tests ----

    // Whether any ocean lies within `margin` cells of a rect, on the map or beyond the edge: the shared near-sea test for strips
    // (and the map's own border sections, which Endless Horizon also asks about).
    public static bool SeaNear(Map map, CellRect rect, int margin = SeaMargin)
    {
        var area = rect.ExpandedBy(margin);
        var terrain = new TerrainDef[area.Area];
        if (!HorizonBridge.CopyTerrain(map, area, terrain)) return false;
        foreach (var def in terrain)
            if (HorizonBridge.IsOcean(def)) return true;
        return false;
    }

    // ---- Developer tests only ----

    // The layer types registered with Endless Horizon.
    public static IReadOnlyList<Type> LayerTypesForDeveloperTests => layerTypes;

    // How many of Spearfishing's rings went on screen this session, on any map: a case waits for it to go up after a refresh.
    public static int RingsShownForDeveloperTests { get; private set; }

    // Called at the end of the build step, with the new ring just made pending and still inside Endless Horizon's build callback,
    // so a case can ask map-side readers what they see while Endless Horizon is building.
    public static Action<Map> RingStepFinishedForDeveloperTests;
}
