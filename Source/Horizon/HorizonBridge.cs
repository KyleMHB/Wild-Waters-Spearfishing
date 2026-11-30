using System;
using System.Collections.Generic;
using System.Reflection;
using Verse;

namespace Spearfishing;

// The Endless Horizon bridge (spec .scratch/horizon-api, ADR 0024). Endless Horizon (jongsh.endlesshorizon, 1.7 only) draws the
// landscape beyond the map edge, and from 1.0.0.4 has a public API, v1 and frozen (API.md in jongshh/Endless-Horizon). Every
// reference to it lives here: its EndlessHorizon.Api types are found by name once at load and each member used is bound into a
// delegate (never a compile-time reference to EndlessHorizon.dll; no API member is overloaded, so binding by name is safe).
// Nothing in Endless Horizon or the edge draw is patched. Its questions carry no Endless Horizon type.
//
// The protections (ADR 0018's pattern, one feature): without the API (Endless Horizon older than 1.0.0.4) or with a member
// missing, the extension stays off with one warning; any error in an edge build, draw or callback turns it off for the session
// (TripHorizon), back to the hard edge. Endless Horizon's own error handling (a red error, that registration off) must never
// fire for Spearfishing, so every callback handed to it catches first. Without Endless Horizon nothing here is looked up,
// registered or logged.
public static class HorizonBridge
{
    public const string PackageId = "jongsh.endlesshorizon"; // not translated

    // Spearfishing's owner name in Endless Horizon's API: every ID it registers starts with it.
    public const string Owner = "kylemhb.wildwaters.spearfishing"; // not translated

    // The API version every member used here first shipped in.
    private const int ApiVersion = 1;

    private const string LogPrefix = "[Spearfishing] Horizon edge"; // not translated

    // Whether Endless Horizon is active, its API is there and every member the extension needs was bound.
    public static bool Available { get; private set; }

    // Whether the circuit breaker has tripped this session.
    public static bool Tripped { get; private set; }

    // Why registering with Endless Horizon failed at startup, or null; registration can't be retried in a session.
    private static string registrationFailed;

    // HorizonInfo
    private static Func<int> version;
    private static Func<string, bool> has;
    private static Func<Map, bool> isActive, isBuilt, isBuilding;
    private static Func<Map, int> ringWidth;
    private static Func<string, Action<Map, string, CellRect>, IDisposable> observe;
    private static Action<Map, string, CellRect> requestRefresh;
    // HorizonSpace
    private static Func<Map, CellRect> bounds;
    // HorizonWorld
    private static Func<Map, IntVec3, TerrainDef> baseTerrainAt;
    private static Func<Map, string, CellRect, TerrainDef[], bool> copyTerrain;
    // HorizonExtensions
    private static Func<string, Type, string[], Func<Map, CellRect, bool>, bool, bool, bool> registerLayer;
    private static Func<string, string, Func<Map, IEnumerable<bool>>, string[], bool> registerBuildStep;
    private static Func<string, string, Action<Map, CellRect>, bool> registerDraw;

    // Endless Horizon's entry in the active mod list, or null when it is not active.
    private static ModMetaData HorizonMod => ModLister.GetActiveModWithIdentifier(PackageId, ignorePostfix: true);

    // The running Endless Horizon release, for messages only: the API is checked by its version and Has, never by this.
    public static string Version => HorizonMod?.ModVersion;

    // From HorizonStartup, once every mod's constructor has run (so Endless Horizon has set up its own Waves scope) and before
    // any map is drawn. True when the API was bound.
    internal static bool Initialize()
    {
        if (HorizonMod == null) return false;
        Resolve();
        return Available;
    }

    private static void Resolve()
    {
        string missing;
        try
        {
            missing = ResolveMembers();
        }
        catch (Exception e)
        {
            missing = e.GetType().Name + ": " + e.Message;
        }
        Available = missing == null && registrationFailed == null;
        if (missing == null) return;
        // A warning, not an error: the edge stays as Endless Horizon draws it. Not translated (developer text).
        Log.Warning($"{LogPrefix}: turned off because {missing}; soft surf, reef and kelp stop at the map edge. " + // not translated
                    $"It needs Endless Horizon 1.0.0.4 or later (running {Version ?? "(no version)"}); please update Endless Horizon, or report it to Spearfishing if it is up to date."); // not translated
    }

    // A type or member the developer simulated as missing (simulateMissingHorizonMember) reads as not found.
    private static bool Simulated(string name) => SpearfishingMod.Settings?.simulateMissingHorizonMember is { Length: > 0 } simulated && simulated == name;

    private static Type ApiType(string name) => Simulated(name) ? null : GenTypes.GetTypeInAnyAssembly("EndlessHorizon.Api." + name); // not translated

    // A public static method bound into a delegate of type T, or null when it is missing or its signature differs.
    private static T Bind<T>(Type type, string name) where T : Delegate
    {
        if (Simulated(name)) return null;
        var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static);
        return method == null ? null : (T)Delegate.CreateDelegate(typeof(T), method, throwOnBindFailure: false);
    }

    // Null when everything is bound, else what is missing. The delegates are set only when all are found, so a failed lookup
    // (a developer test's re-resolve) keeps any earlier ones for freeing the edge.
    private static string ResolveMembers()
    {
        var info = ApiType("HorizonInfo"); // not translated
        var space = ApiType("HorizonSpace"); // not translated
        var world = ApiType("HorizonWorld"); // not translated
        var extensions = ApiType("HorizonExtensions"); // not translated
        if (info == null || space == null || world == null || extensions == null) return "Endless Horizon's public API was not found"; // not translated

        var versionGetter = Simulated("Version") ? null : info.GetProperty("Version", BindingFlags.Public | BindingFlags.Static)?.GetGetMethod(); // not translated
        var v = versionGetter == null ? null : (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), versionGetter, throwOnBindFailure: false);
        if (v == null) return "HorizonInfo.Version was not found"; // not translated
        if (v() < ApiVersion) return $"Endless Horizon's API is version {v()}, older than {ApiVersion}"; // not translated

        var bound = (
            has: Bind<Func<string, bool>>(info, "Has"), // not translated
            isActive: Bind<Func<Map, bool>>(info, "IsActive"), // not translated
            isBuilt: Bind<Func<Map, bool>>(info, "IsBuilt"), // not translated
            isBuilding: Bind<Func<Map, bool>>(info, "IsBuilding"), // not translated
            ringWidth: Bind<Func<Map, int>>(info, "RingWidth"), // not translated
            observe: Bind<Func<string, Action<Map, string, CellRect>, IDisposable>>(info, "Observe"), // not translated
            requestRefresh: Bind<Action<Map, string, CellRect>>(info, "RequestRefresh"), // not translated
            bounds: Bind<Func<Map, CellRect>>(space, "Bounds"), // not translated
            baseTerrainAt: Bind<Func<Map, IntVec3, TerrainDef>>(world, "BaseTerrainAt"), // not translated
            copyTerrain: Bind<Func<Map, string, CellRect, TerrainDef[], bool>>(world, "CopyTerrain"), // not translated
            registerLayer: Bind<Func<string, Type, string[], Func<Map, CellRect, bool>, bool, bool, bool>>(extensions, "RegisterLayer"), // not translated
            registerBuildStep: Bind<Func<string, string, Func<Map, IEnumerable<bool>>, string[], bool>>(extensions, "RegisterBuildStep"), // not translated
            registerDraw: Bind<Func<string, string, Action<Map, CellRect>, bool>>(extensions, "RegisterDraw")); // not translated
        var names = new (Delegate d, string name)[]
        {
            (bound.has, "HorizonInfo.Has"), (bound.isActive, "HorizonInfo.IsActive"), (bound.isBuilt, "HorizonInfo.IsBuilt"), // not translated
            (bound.isBuilding, "HorizonInfo.IsBuilding"), (bound.ringWidth, "HorizonInfo.RingWidth"), (bound.observe, "HorizonInfo.Observe"), // not translated
            (bound.requestRefresh, "HorizonInfo.RequestRefresh"), (bound.bounds, "HorizonSpace.Bounds"), // not translated
            (bound.baseTerrainAt, "HorizonWorld.BaseTerrainAt"), (bound.copyTerrain, "HorizonWorld.CopyTerrain"), // not translated
            (bound.registerLayer, "HorizonExtensions.RegisterLayer"), (bound.registerBuildStep, "HorizonExtensions.RegisterBuildStep"), // not translated
            (bound.registerDraw, "HorizonExtensions.RegisterDraw"), // not translated
        };
        foreach (var (d, name) in names)
            if (d == null) return name + " was not found"; // not translated

        version = v;
        (has, isActive, isBuilt, isBuilding, ringWidth, observe, requestRefresh, bounds, baseTerrainAt, copyTerrain, registerLayer, registerBuildStep, registerDraw) = bound;
        return null;
    }

    // ---- Registration (startup only: Endless Horizon closes it when the first ring of any map builds) ----

    // Whether Endless Horizon offers a channel, scope or draw stage now.
    internal static bool Has(string id) => Available && has(id);

    internal static bool RegisterLayer(Type layerType, string[] scopes, Func<Map, CellRect, bool> wanted, bool joinMapEdge) =>
        Registered(registerLayer(Owner, layerType, scopes, wanted, joinMapEdge, true), "layer " + layerType.Name); // not translated

    internal static bool RegisterBuildStep(string id, Func<Map, IEnumerable<bool>> build, string[] dependsOn) =>
        Registered(registerBuildStep(Owner, id, build, dependsOn), "build step " + id); // not translated

    internal static bool RegisterDraw(string stage, Action<Map, CellRect> draw) => Registered(registerDraw(Owner, stage, draw), "draw stage " + stage); // not translated

    internal static bool Observe(Action<Map, string, CellRect> changed) => Registered(observe(Owner, changed) != null, "change observer"); // not translated

    // A refused registration turns the extension off for the session with one warning: what is registered stays, but every
    // callback answers nothing while it is off.
    private static bool Registered(bool ok, string what)
    {
        if (ok || registrationFailed != null) return ok;
        registrationFailed = what;
        Available = false;
        Log.Warning($"{LogPrefix}: turned off because Endless Horizon refused Spearfishing's {what}; soft surf, reef and kelp stop at the map edge. Please report it to Spearfishing."); // not translated
        return false;
    }

    // ---- Questions ----

    // Whether the extension may run at all this session.
    public static bool On => Available && !Tripped;

    // Whether Endless Horizon draws a finished edge beyond this map now (not before its first ring exists).
    public static bool EdgeActive(Map map) => On && map != null && isActive(map) && isBuilt(map);

    // HorizonInfo.IsBuilding: whether code is running inside one of Endless Horizon's build callbacks for this map (a build
    // step's slice or dispose, or a strip layer's wanted or Regenerate), where its answers come from the ring being built. In
    // Endless Horizon 1.0.0.4 it is a scope flag, false between slices, in other frames of a background build, and while it
    // regenerates the map's joined border sections. Its API.md words it more broadly ("building a ring that is not on screen
    // yet"), so map-side code never relies on that narrowness and reads HorizonEdge.RingOnScreen instead.
    public static bool Building(Map map) => On && map != null && isBuilding(map);

    // Whether Endless Horizon answers for the cells beyond this map now: inside a build callback, or once a ring is on screen.
    private static bool Answers(Map map) => On && map != null && (isBuilding(map) || (isActive(map) && isBuilt(map)));

    // Endless Horizon's draw distance beyond each side, in cells (the ring being built, inside a build); 0 while it doesn't
    // answer.
    public static int RingWidth(Map map) => Answers(map) ? ringWidth(map) : 0;

    // The base terrain at a cell: the map's own inside it, Endless Horizon's beyond the edge (null where it has none, or while
    // it doesn't answer).
    public static TerrainDef TerrainAt(Map map, IntVec3 cell)
    {
        if (cell.InBounds(map)) return map.terrainGrid.BaseTerrainAt(cell);
        return Answers(map) ? baseTerrainAt(map, cell) : null;
    }

    // The base terrain over an area in row order (index (z - minZ) * width + (x - minX)), the map's own inside it and Endless
    // Horizon's beyond, null past its ring. False, with nothing written, while it doesn't answer.
    internal static bool CopyTerrain(Map map, CellRect area, TerrainDef[] destination) =>
        Answers(map) && copyTerrain(map, "terrain.base", area, destination); // not translated

    // Whether a terrain is ocean, shallow or deep: the one ocean test for the edge (strips near sea, the reef beyond it).
    internal static bool IsOcean(TerrainDef def) => def == RimWorld.TerrainDefOf.WaterOceanShallow || def == RimWorld.TerrainDefOf.WaterOceanDeep;

    // Asks Endless Horizon to rebuild Spearfishing's edge layers and build step on this map (debounced by Endless Horizon; a
    // whole-map request waits about half a second). Its land is not rebuilt.
    internal static void RequestRefresh(Map map)
    {
        if (!Available || map == null || !isActive(map)) return;
        requestRefresh(map, Owner, bounds(map));
    }

    // RequestRefresh for every map.
    internal static void RequestRefreshAll()
    {
        if (!Available || Find.Maps == null) return;
        foreach (var map in Find.Maps) RequestRefresh(map);
    }

    // ---- Circuit breaker ----

    // Runs one edge step; an exception turns the extension off for the session instead of reaching Endless Horizon or the game.
    // onFail drops anything the step left half built.
    internal static void Guard<T>(T owner, Action<T> step, string reason, Action<T> onFail = null)
    {
        try
        {
            step(owner);
        }
        catch (Exception e)
        {
            try
            {
                onFail?.Invoke(owner);
            }
            catch (Exception)
            {
                // The trip below hides the edge layers at once and Endless Horizon frees them on its rebuild anyway.
            }
            TripHorizon(reason, e);
        }
    }

    // A question answered inside an edge callback: an exception trips the breaker and gives `fallback`.
    internal static TResult Ask<TArg, TResult>(TArg arg, Func<TArg, TResult> ask, TResult fallback, string reason)
    {
        try
        {
            return ask(arg);
        }
        catch (Exception e)
        {
            TripHorizon(reason, e);
            return fallback;
        }
    }

    // A map layer's question about the edge (a border section's reef, the swell field), asked outside the edge's own callbacks:
    // an error turns the extension off for the session (TripHorizon) and gives `fallback`, so it never reaches the caller's guard
    // (soft surf's, round the swell) and the layer carries on with today's hard edge.
    internal static TResult AskFromMap<TArg, TResult>(TArg arg, Func<TArg, TResult> ask, TResult fallback, string reason) => Ask(arg, ask, fallback, reason);

    // Turns the extension off for the session: every edge layer reports itself hidden and Endless Horizon is asked to rebuild
    // without them (freeing them), the map's border sections rebuild on the next edge draw, and one warning names Spearfishing.
    // No player message: the edge only falls back to today's look. Later trips are ignored.
    public static void TripHorizon(string reason, Exception exception = null)
    {
        if (Tripped) return;
        Tripped = true;
        string cleanup = null;
        try
        {
            HorizonEdge.Notify_Tripped();
            RequestRefreshAll();
        }
        catch (Exception e)
        {
            cleanup = e.GetType().Name + ": " + e.Message;
        }
        // A warning, not an error: the game carries on with the hard edge. Not translated (developer text).
        Log.Warning($"{LogPrefix} turned off for this session because {reason}; soft surf, reef and kelp stop at the map edge." + // not translated
                    (cleanup == null ? "" : " Cleaning up also failed: " + cleanup + ".") + // not translated
                    " This is Spearfishing's horizon edge, not Endless Horizon; please report it to Spearfishing." + // not translated
                    (exception == null ? "" : "\n" + exception));
    }

    // The developer-only forced error (SpearfishingSettings.simulateHorizonDrawError): the next edge draw clears it and throws.
    internal static void ThrowIfSimulated()
    {
        if (SpearfishingMod.Settings is not { simulateHorizonDrawError: true } settings) return;
        settings.simulateHorizonDrawError = false;
        throw new InvalidOperationException("simulated horizon edge draw error (developer test)"); // not translated
    }

    // ---- Developer tests only ----

    // Un-trips the breaker and asks Endless Horizon to rebuild, so a later case in the same session runs the extension again.
    public static void ClearTripForDeveloperTests()
    {
        if (!Tripped) return;
        Tripped = false;
        RequestRefreshAll();
    }

    // Looks the API up again, reading simulateMissingHorizonMember, as a load would, and asks Endless Horizon to rebuild so the
    // edge follows. Registration is not redone: Endless Horizon closed it when the first ring built, and what was registered at
    // startup answers nothing while the extension is off.
    public static void ResolveAgainForDeveloperTests()
    {
        if (HorizonMod == null) return;
        Resolve();
        // With the lookup failed, the earlier delegates (kept) still reach Endless Horizon.
        if (version != null && Find.Maps != null)
            foreach (var map in Find.Maps)
                if (isActive(map)) requestRefresh(map, Owner, bounds(map));
    }

    // Asks Endless Horizon to rebuild Spearfishing's edge layers and build step on the map, as a soft surf change does.
    public static void RequestRefreshForDeveloperTests(Map map) => RequestRefresh(map);

    // A one-shot forced error in the next map layer's question about the edge, by name ("swell" or "reef"), to check it trips
    // the horizon breaker and not soft surf's. Armed just before the build that asks, so per-frame questions don't take it.
    public static string SimulateMapLookupErrorForDeveloperTests;

    internal static void ThrowIfMapLookupSimulated(string what)
    {
        if (SimulateMapLookupErrorForDeveloperTests != what) return;
        SimulateMapLookupErrorForDeveloperTests = null;
        throw new InvalidOperationException($"simulated horizon edge {what} lookup error (developer test)"); // not translated
    }
}
