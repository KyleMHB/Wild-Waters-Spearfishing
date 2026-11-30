using System;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;

namespace Spearfishing;

// Soft surf (spec .scratch/soft-surf): an opt-in restyle of Waves' sea surf. Applied, Waves' veil, lace and rollers are hidden
// (WavesBridge.SetSoftSurf) and SectionLayer_SurfVeil, _SurfFoam, _SurfRoller and _Swell draw instead, so the reef, kelp, fish,
// sharks and the dive shadow all sit under one translucent layer of water. Not applied, Waves looks exactly as it ships.
//
// This class is the one owner of whether soft surf is applied. Wanted is the single rule; Reapply brings the applied state in
// line with it, hides or restores Waves' materials once (they are global) and rebuilds the four layers on every map, which
// build no mesh while soft surf is not applied. It runs when the setting changes, when the debug action is used, and from
// every map's frame update (a cheap comparison), which covers a map being shown or finalised and a switch made at the main
// menu. Waves' material setup only runs during play, so nothing is applied outside it.
public static class SoftSurf
{
    private static readonly Type[] Layers =
        { typeof(SectionLayer_SurfVeil), typeof(SectionLayer_SurfFoam), typeof(SectionLayer_SurfRoller), typeof(SectionLayer_Swell) };

    // The debug action's choice for this session, which wins over the saved setting until the setting is changed; null
    // follows the setting.
    private static bool? sessionOverride;

    // Whether soft surf is drawn now, in place of Waves' surf.
    public static bool Applied => WavesBridge.SoftSurfApplied;

    // Whether every Waves internal soft surf needs was found at load.
    public static bool Available => WavesBridge.SoftSurfAvailable;

    // What an opt-in records for a Waves that gives no version, so ticking the row there still opts in.
    private const string NoWavesVersion = "none"; // not translated

    // The opt-in's key for the running Waves: its version, or NoWavesVersion when it gives none.
    private static string OptInKey => WavesBridge.WavesVersion ?? NoWavesVersion;

    // The version gate: the running Waves version is in the tested range (WavesBridge), or it is the one the player opted in on.
    // An empty opt-in never matches.
    public static bool VersionCleared => WavesBridge.SoftSurfVersionTested ||
        (SpearfishingMod.Settings?.softSurfOptInWavesVersion is { Length: > 0 } optIn && optIn == OptInKey);

    // Whether soft surf should be applied: the bridge feature is available, the circuit breaker has not tripped this session
    // (WavesBridge.TripSoftSurf), and either this session's override (the debug action) is on, or the setting is on and the
    // Waves version is cleared. The override skips the version gate so the developer can film on an untested Waves.
    public static bool Wanted => Available && !WavesBridge.SoftSurfTripped &&
                                 (sessionOverride ?? (VersionCleared && SpearfishingMod.Settings?.softSurf == true));

    // Whether the four layers were last rebuilt with soft surf applied, so a trip (which turns it off mid-frame) empties them
    // on the next frame update.
    private static bool layersBuilt;
    private static int checkedFrame = -1;

    // The settings row: greyed while the feature is unavailable, with the reason under it (null when there is none). On an
    // untested Waves version it shows unticked, even with the setting saved on, so that ticking it is the opt-in.
    public static bool RowEnabled => Available;

    public static bool RowChecked => SpearfishingMod.Settings?.softSurf == true && VersionCleared;

    public static string RowNote =>
        !Available ? (string)"Spearfishing_SettingSoftSurfUnavailable".Translate()
        : !VersionCleared ? (string)"Spearfishing_SettingSoftSurfUntested".Translate(WavesVersionLabel)
        : null;

    public static string RowTooltip => Available && !VersionCleared
        ? "Spearfishing_SettingSoftSurfDesc".Translate() + "\n\n" + "Spearfishing_SettingSoftSurfUntestedDesc".Translate(WavesVersionLabel)
        : (string)"Spearfishing_SettingSoftSurfDesc".Translate();

    private static string WavesVersionLabel => WavesBridge.WavesVersion ?? "?"; // not translated

    // Sets the saved setting, clears the session override and applies the change at once. The settings window and developer
    // tests set it through here. Ticking it on an untested Waves version records that version as opted in, even when the
    // setting was already saved on.
    public static void Set(bool on)
    {
        var settings = SpearfishingMod.Settings;
        if (settings == null) return;
        bool optIn = on && !VersionCleared;
        if (settings.softSurf == on && !optIn) return;
        if (optIn) settings.softSurfOptInWavesVersion = OptInKey;
        settings.softSurf = on;
        sessionOverride = null;
        Reapply();
    }

    // Whether the open-sea swell is drawn: soft surf is applied and its swell setting is on.
    public static bool SwellApplied => Applied && SpearfishingMod.Settings?.softSurfSwell == true;

    // Sets the swell setting and rebuilds the swell layer on every map (and beyond the edge) at once.
    public static void SetSwell(bool on)
    {
        var settings = SpearfishingMod.Settings;
        if (settings == null || settings.softSurfSwell == on) return;
        settings.softSurfSwell = on;
        if (Current.ProgramState != ProgramState.Playing || Find.Maps == null || !Applied) return;
        Guard(0, static _ =>
        {
            if (!SwellApplied) SwellField.Clear();
            foreach (var map in Find.Maps)
            {
                map.mapDrawer.RegenerateLayerNow(typeof(SectionLayer_Swell));
                HorizonBridge.RequestRefresh(map);
            }
        }, "switching its swell threw"); // not translated
    }

    // Applies or removes soft surf for this session only, leaving the saved setting alone; null goes back to the setting. The
    // debug action and the promo film use it.
    public static void SetForSession(bool? on)
    {
        sessionOverride = on;
        Reapply();
    }

    public static void Reapply()
    {
        if (Current.ProgramState != ProgramState.Playing || Find.Maps == null) return;
        Guard(0, static _ =>
        {
            bool want = Wanted;
            if (want == Applied) return;
            WavesBridge.SetSoftSurf(want);
            // Not applied when Waves' materials are not set up yet; the next frame update tries again.
            if (Applied != want) return;
            Rebuild();
        }, "applying or removing it threw"); // not translated
    }

    // The circuit breaker's guard round every soft surf step (each layer's build and draw, and the frame update): an exception
    // turns soft surf off for the session (WavesBridge.TripSoftSurf) instead of reaching the game. onFail drops anything the
    // step left half built. The step takes its owner as an argument, so a lambda that captures nothing allocates nothing in
    // a per-frame draw.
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
                // The trip below restores Waves' surf and empties the layers on the next frame update anyway.
            }
            WavesBridge.TripSoftSurf(reason, e);
        }
    }

    // Rebuilds the four layers on every map; each builds a mesh only while soft surf is applied. Beyond the map edge (with
    // Endless Horizon) the layers hide or show at once by their Visible, and Endless Horizon is asked to rebuild them, which it
    // does within a few seconds (debounced), with or without them.
    private static void Rebuild()
    {
        layersBuilt = Applied;
        if (!Applied) SwellField.Clear();
        foreach (var map in Find.Maps)
        {
            foreach (var layer in Layers)
                map.mapDrawer.RegenerateLayerNow(layer);
            HorizonBridge.RequestRefresh(map);
        }
    }

    // Called once per map per frame (Map.MapUpdate postfix). Also the circuit breaker's frame hook: once per frame while
    // applied it checks Waves has not rebuilt the materials soft surf hid (and rebuilds the swell after a sea or land change,
    // SwellField), and after a trip it empties the layers once.
    internal static void MapUpdate(Map map) => Guard(map, static _ =>
    {
        if (Wanted != Applied) Reapply();
        else if (!Applied && layersBuilt) Rebuild();
        if (Applied && checkedFrame != Time.frameCount)
        {
            checkedFrame = Time.frameCount;
            WavesBridge.CheckSoftSurfIntact();
            if (SwellApplied) SwellField.RegenerateIfStale();
        }
    }, "its frame update threw"); // not translated

    // The developer-only forced error (SpearfishingSettings.simulateSoftSurfDrawError): the next soft surf draw clears it and
    // throws once. Every layer's DrawLayer asks this inside its guard.
    internal static void ThrowIfSimulated()
    {
        if (SpearfishingMod.Settings is not { simulateSoftSurfDrawError: true } settings) return;
        settings.simulateSoftSurfDrawError = false;
        throw new InvalidOperationException("simulated soft surf draw error (developer test)"); // not translated
    }

    [DebugAction("Spearfishing", "Toggle soft surf (this session)", allowedGameStates = AllowedGameStates.PlayingOnMap)] // not translated
    private static void Toggle()
    {
        SetForSession(!Applied);
        Messages.Message("Soft surf " + (Applied ? "on" : "off") + " for this session", MessageTypeDefOf.NeutralEvent, false); // not translated
    }
}
