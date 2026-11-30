using System;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Spearfishing;

// ---- Soft surf ------------------------------------------------------------------------------------------------------------
// A softer look for Waves' sea surf, which the player turns on in the mod settings (SoftSurf owns whether it is applied).
// Applied, Waves' own shore veil, lace foam and rollers are hidden, and four layers of ours draw instead, each laid out by
// Waves' own methods so they stay in step with its rollers: SectionLayer_SurfVeil (SurfArt's soft, capped veil, above the dive
// art), SectionLayer_SurfFoam (Waves' lace foam, shown only right behind each breaking crest), SectionLayer_SurfRoller (the
// rollers redrawn on a shoaled distance) and SectionLayer_Swell (open-sea swell). Not applied, Waves looks exactly as it ships.
//
// On 1.7 a material or mesh changed after its first draw does not draw as changed: swapping the texture of Waves' veil left it
// drawing nothing (checked in game, 2026-11-19, with solid debug strips that never showed). So soft surf never restyles
// Waves' materials; it hides them (a blank texture) and draws fresh materials of its own, set up before their first draw.
//
// Waves' API covers the shore layout (WavesApi.Shore, API version 4 since Waves 1.5.0: the distance to shore its surf is laid
// out by) but not the rest, which it reads from Waves' internals by reflection: the veil, lace and roller materials and
// SectionLayer_Waves' UV, alpha and colour methods. Calling
// Waves' own methods keeps our layers in step with its rollers without copying any of Waves' code. Its render queues come
// from the API (ADR 0020): Waves' four free queues over its veil hold the dive art, then soft surf's veil, foam and swell, all
// under Waves' rollers. Soft surf moves no Waves material's queue.
public static partial class WavesBridge
{
    private const string WavesLayerType = "RimWorldWaves.SectionLayer_Waves"; // not translated

    // The queues soft surf needs from WavesApi.OverVeilQueue up: the dive art, then soft surf's veil, foam and swell.
    private const int SoftSurfQueues = 4;

    // WavesApi.Version 4 since Waves 1.5.0 gives Shore(map), the shore layout soft surf lays its surf along.
    private const int ShoreApiVersion = 4;

    private static BridgeFeature softSurf, shoreApi;
    private static FieldInfo veilField, veilTurnedField, rollerField, rollerTurnedField, laceField, laceTurnedField;
    private static Func<Map, object> shoreFieldFor;
    private static Func<object, int, int, float> waveDistance, corner, strength, alongFirst, waveSlope, reach;
    private static Func<object, int, int, bool> covered;
    private static Func<object, int, bool> hasRow;
    private static Func<float, float, float, Vector3> shoreUv, shoreTurnedUv, laceUv, laceTurnedUv;
    private static Func<float, float, float> laceAlpha, lacePatch, veilAlpha, rollerAlpha;
    private static Func<float, float, float, Color32> waterColor;
    private static Texture2D blank;
    private static Material foam, foamTurned, rollerBoost, rollerBoostTurned, rollerBore, rollerBoreTurned;

    public static bool SoftSurfAvailable => softSurf is { Available: true } && overVeil is { Available: true };
    public static bool SoftSurfApplied { get; private set; }

    // ---- Version gate (spec .scratch/soft-surf, "Version gate") ----
    // Soft surf leans on Waves internals that can change meaning without changing name, so it applies itself only on the Waves
    // versions it was tested with, kept in this one pair (inclusive). Confirming a new Waves version is a change here.
    private const string WavesId = "patrickschwarzer.waves"; // not translated
    private const string SoftSurfTestedFrom = "1.5.0", SoftSurfTestedTo = "1.5.1"; // not translated
    private static readonly Version testedFrom = Release(Version.Parse(SoftSurfTestedFrom)), testedTo = Release(Version.Parse(SoftSurfTestedTo));
    private static string realWavesVersion;
    private static bool realWavesVersionRead;
    private static string testedFor;
    private static bool testedResult;

    // The running Waves version (its About.xml modVersion), or the developer's simulated one (simulateWavesVersion) when set;
    // null when Waves gives none.
    public static string WavesVersion
    {
        get
        {
            if (SpearfishingMod.Settings?.simulateWavesVersion is { Length: > 0 } simulated) return simulated;
            if (!realWavesVersionRead)
            {
                realWavesVersion = ModLister.GetActiveModWithIdentifier(WavesId, ignorePostfix: true)?.ModVersion;
                if (realWavesVersion is { Length: 0 }) realWavesVersion = null;
                realWavesVersionRead = true;
            }
            return realWavesVersion;
        }
    }

    // Whether the running Waves version is in the tested range. A missing or unreadable version is untested. Asked once per
    // map per frame, so the answer is kept until the version string changes.
    public static bool SoftSurfVersionTested
    {
        get
        {
            string version = WavesVersion;
            if (version != testedFor || testedFor == null)
            {
                testedFor = version;
                testedResult = Version.TryParse(version ?? "", out var v) && Release(v) is var release && release >= testedFrom && release <= testedTo;
            }
            return testedResult;
        }
    }

    // A version's major, minor and build only, a missing build as 0: System.Version ranks "1.3.1.0" above "1.3.1" and "1.3"
    // below "1.3.0", but all name the same Waves release.
    private static Version Release(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    private static void InitializeSurf()
    {
        // Needs the queues over Waves' veil: without them its veil, foam and swell have nowhere to draw under Waves' rollers.
        // Only soft surf needs API version 4; every other bridge feature stays on version 2. On an older Waves soft surf is off
        // with this one warning.
        shoreApi = BridgeFeature.Resolve("Waves shore layout", ResolveShore, // not translated
            advice: "Soft surf needs RimWorld: Waves 1.5.0 or later.", requires: overVeil); // not translated
        softSurf = BridgeFeature.Resolve("soft surf", ResolveSurf, requires: shoreApi); // not translated
    }

    // WavesApi.Shore(Map) and the layout's members, bound by name once into delegates (no compile-time reference to Waves).
    private static string ResolveShore()
    {
        string old = CheckVersion(wavesApi, ShoreApiVersion);
        if (old != null) return old;
        var shore = AccessTools.DeclaredMethod(wavesApi, "Shore", new[] { typeof(Map) }); // not translated
        if (shore is not { IsStatic: true }) return "WavesApi.Shore(Map) was not found"; // not translated
        var layout = shore.ReturnType;
        var map = Expression.Parameter(typeof(Map));
        shoreFieldFor = Expression.Lambda<Func<Map, object>>(Expression.Convert(Expression.Call(shore, map), typeof(object)), map).Compile();

        waveDistance = Instance<float>(layout, "WaveDistance"); // not translated
        corner = Instance<float>(layout, "Corner"); // not translated
        strength = Instance<float>(layout, "Strength"); // not translated
        alongFirst = Instance<float>(layout, "AlongFirstDirection"); // not translated
        waveSlope = Instance<float>(layout, "WaveSlope"); // not translated
        reach = Instance<float>(layout, "Reach"); // not translated
        covered = Instance<bool>(layout, "Covered"); // not translated
        var row = AccessTools.Method(layout, "HasRow", new[] { typeof(int) }); // not translated
        if (waveDistance == null || corner == null || strength == null || alongFirst == null || waveSlope == null || reach == null ||
            covered == null || row?.ReturnType != typeof(bool))
            return "a ShoreLayout member was not found"; // not translated
        var self = Expression.Parameter(typeof(object));
        var z = Expression.Parameter(typeof(int));
        hasRow = Expression.Lambda<Func<object, int, bool>>(Expression.Call(Expression.Convert(self, layout), row, z), self, z).Compile();
        return null;
    }

    private static string ResolveSurf()
    {
        int queues = overVeilQueueCount();
        if (queues < SoftSurfQueues) return $"Waves keeps {queues} render queues free over its veil, not the {SoftSurfQueues} soft surf needs"; // not translated
        var materials = AccessTools.TypeByName(WaveMaterialsType);
        var layer = AccessTools.TypeByName(WavesLayerType);
        if (materials == null || layer == null) return "a Waves surf type was not found"; // not translated
        veilField = AccessTools.Field(materials, "Veil"); // not translated
        veilTurnedField = AccessTools.Field(materials, "VeilTurned"); // not translated
        rollerField = AccessTools.Field(materials, "Roller"); // not translated
        rollerTurnedField = AccessTools.Field(materials, "RollerTurned"); // not translated
        laceField = AccessTools.Field(materials, "Lace"); // not translated
        laceTurnedField = AccessTools.Field(materials, "LaceTurned"); // not translated
        if (veilField?.FieldType != typeof(Material) || veilTurnedField?.FieldType != typeof(Material) || rollerField?.FieldType != typeof(Material) ||
            rollerTurnedField?.FieldType != typeof(Material) || laceField?.FieldType != typeof(Material) || laceTurnedField?.FieldType != typeof(Material))
            return "a WaveMaterials surf material was not found"; // not translated

        shoreUv = Static<Func<float, float, float, Vector3>>(layer, "ShoreUv", typeof(float), typeof(float), typeof(float)); // not translated
        shoreTurnedUv = Static<Func<float, float, float, Vector3>>(layer, "ShoreTurnedUv", typeof(float), typeof(float), typeof(float)); // not translated
        laceUv = Static<Func<float, float, float, Vector3>>(layer, "LaceUv", typeof(float), typeof(float), typeof(float)); // not translated
        laceTurnedUv = Static<Func<float, float, float, Vector3>>(layer, "LaceTurnedUv", typeof(float), typeof(float), typeof(float)); // not translated
        laceAlpha = Static<Func<float, float, float>>(layer, "LaceAlpha", typeof(float), typeof(float)); // not translated
        lacePatch = Static<Func<float, float, float>>(layer, "PatchLace", typeof(float), typeof(float)); // not translated
        veilAlpha = Static<Func<float, float, float>>(layer, "VeilAlpha", typeof(float), typeof(float)); // not translated
        rollerAlpha = Static<Func<float, float, float>>(layer, "RollerAlpha", typeof(float), typeof(float)); // not translated
        waterColor = Static<Func<float, float, float, Color32>>(layer, "WaterColor", typeof(float), typeof(float), typeof(float)); // not translated
        if (shoreUv == null || shoreTurnedUv == null || laceUv == null || laceTurnedUv == null || laceAlpha == null || lacePatch == null ||
            veilAlpha == null || rollerAlpha == null || waterColor == null)
            return "a SectionLayer_Waves UV, alpha or colour method was not found"; // not translated

        return null;
    }

    // A static method of Waves as a delegate; null when missing or of another signature.
    private static T Static<T>(Type type, string name, params Type[] args) where T : Delegate
    {
        var method = AccessTools.Method(type, name, args);
        return method is { IsStatic: true } ? Delegate.CreateDelegate(typeof(T), method, throwOnBindFailure: false) as T : null;
    }

    // An instance method (int x, int z) of Waves' ShoreLayout as a delegate over the field passed as object.
    private static Func<object, int, int, T> Instance<T>(Type type, string name)
    {
        var method = AccessTools.Method(type, name, new[] { typeof(int), typeof(int) });
        if (method == null || method.ReturnType != typeof(T)) return null;
        var self = Expression.Parameter(typeof(object));
        var x = Expression.Parameter(typeof(int));
        var z = Expression.Parameter(typeof(int));
        return Expression.Lambda<Func<object, int, int, T>>(Expression.Call(Expression.Convert(self, type), method, x, z), self, x, z).Compile();
    }

    // Waves' roller texture, which soft surf art reads to put its veil, foam and swell on Waves' own crest rows. Only
    // during play.
    public static Texture2D RollerTexture => !SoftSurfAvailable ? null
        : (SoftSurfApplied ? shipped[RollerAt] : (rollerField.GetValue(null) as Material)?.mainTexture) as Texture2D;

    // The scroll Waves gives its veil and rollers this frame, which soft surf's veil, swell and foam timing follow.
    public static Vector2 SurfOffset => SoftSurfAvailable && veilField.GetValue(null) is Material veil ? veil.mainTextureOffset : Vector2.zero;

    // Render queues, in Waves' free queues over its veil: soft surf veil over the dive art, then the foam, then the swell, all
    // under Waves' rollers.
    public static int? SurfVeilRenderQueue => SoftSurfAvailable && SeaArtRenderQueue is { } art ? art + 1 : null;

    private static int? FoamRenderQueue => SoftSurfAvailable && SeaArtRenderQueue is { } art ? art + 2 : null;

    public static int? SwellRenderQueue => SoftSurfAvailable && SeaArtRenderQueue is { } art ? art + 3 : null;

    // Waves' shore layout of one map, read through Waves' own code; null without soft surf lookups.
    public static SurfField SurfFieldFor(Map map) => SoftSurfAvailable ? new SurfField(shoreFieldFor(map)) : null;

    public static Vector3 SurfUv(float x, float z, float waveDistance, bool turned = false) => (turned ? shoreTurnedUv : shoreUv)(x, z, waveDistance);

    // Waves' surf texture layout: one repeat down the texture is SurfRepeatCells cells of distance from the shore, and its
    // UV's v is linear in the distance, v = -(distance + wobble) / SurfRepeatCells, where the wobble bends the crests along
    // the shore by a few cells. Soft surf's art (SurfArt) is drawn to this layout. SetSoftSurf checks the scale before
    // applying (CheckSurfUvScale); the version gate covers the rest.
    public const float SurfRepeatCells = 48f;

    // Waves' crest wobble at a corner, in cells of distance: the UV at distance 0 gives it.
    public static float SurfWobble(float x, float z) => -SurfRepeatCells * shoreUv(x, z, 0f).y;

    // Null when Waves' shore UV still advances one texture repeat over SurfRepeatCells cells, linearly (sampled at half and
    // one repeat); otherwise why not.
    private static string CheckSurfUvScale()
    {
        float zero = shoreUv(0f, 0f, 0f).y, half = shoreUv(0f, 0f, SurfRepeatCells / 2f).y, whole = shoreUv(0f, 0f, SurfRepeatCells).y;
        if (Mathf.Abs(whole - zero + 1f) < 1e-3f && Mathf.Abs(half - zero + 0.5f) < 1e-3f) return null;
        return $"Waves' surf UV no longer repeats linearly every {SurfRepeatCells} cells " + // not translated
               $"(v moved {zero - half} over half a repeat and {zero - whole} over one, not 0.5 and 1)"; // not translated
    }

    // Waves' veil layout at a corner: its strength (Waves' distance fade and clarity, times its shore-direction blend and
    // reach) and its water colour for a map of the given coldness (0 to 1).
    public static float VeilStrength(SurfField field, int x, int z, bool turned)
    {
        float along = alongFirst(field.Field, x, z);
        return veilAlpha(field.Distance(x, z), field.Strength(x, z)) * (turned ? 1f - along : along) * reach(field.Field, x, z);
    }

    public static Color32 VeilColor(SurfField field, int x, int z, float cold) => waterColor(field.Distance(x, z), field.Strength(x, z), cold);

    // The veil's tint this frame (Waves sets it each frame).
    public static Color VeilTint => SoftSurfAvailable && veilField.GetValue(null) is Material veil ? veil.color : Color.white;

    // Soft surf's copy of Waves' lace foam material (or its turned twin), over soft surf veil and under the rollers. It
    // keeps Waves' foam texture while Waves' own lace is hidden. Null without soft surf lookups.
    public static Material FoamMaterial(bool turned)
    {
        if (FoamRenderQueue is not { } queue) return null;
        if (foam == null)
        {
            var lace = (Material)laceField.GetValue(null);
            var texture = SoftSurfApplied ? shipped[LaceAt] : lace.mainTexture;
            foam = new Material(lace) { mainTexture = texture, renderQueue = queue };
            foamTurned = new Material(lace) { mainTexture = texture, renderQueue = queue };
        }
        return turned ? foamTurned : foam;
    }

    // Copies this frame's scroll and strength from Waves' lace onto soft surf's foam.
    public static void SyncFoam()
    {
        if (foam == null || laceField.GetValue(null) is not Material lace || laceTurnedField.GetValue(null) is not Material turned) return;
        foam.mainTextureOffset = lace.mainTextureOffset;
        foam.color = lace.color;
        foamTurned.mainTextureOffset = turned.mainTextureOffset;
        foamTurned.color = turned.color;
    }

    // Waves' lace layout: the UV of a corner, and its strength before the wave cycle (Waves' own distance fade, shore-direction
    // blend, reach, patchiness and slope).
    public static Vector3 FoamUv(float x, float z, float waveDistance, bool turned) => (turned ? laceTurnedUv : laceUv)(x, z, waveDistance);

    public static float FoamStrength(SurfField field, int x, int z, bool turned)
    {
        float along = alongFirst(field.Field, x, z);
        return laceAlpha(field.Distance(x, z), field.Strength(x, z)) * (turned ? 1f - along : along) * reach(field.Field, x, z)
               * lacePatch(x, z) * waveSlope(field.Field, x, z);
    }

    // ---- Roller boost ----------------------------------------------------------------------------------------------------
    // Waves' rollers are about half opaque and read white only over its solid veil band. Over soft surf's clearer water they
    // went grey, so SectionLayer_SurfRoller draws a second copy of them: Waves' roller texture on fresh copies of its material,
    // laid out by Waves' own roller methods and kept on Waves' scroll and strength each frame.
    public static Material RollerBoostMaterial(bool turned)
    {
        if (!SoftSurfAvailable || SeaArtRenderQueue == null) return null;
        rollerBoost ??= RollerCopy(false);
        rollerBoostTurned ??= RollerCopy(true);
        return turned ? rollerBoostTurned : rollerBoost;
    }

    // A further copy of Waves' roller material for soft surf's white lines near the shore, where Waves' own rollers have
    // faded and the copy draws alone.
    public static Material RollerBoreMaterial(bool turned)
    {
        if (RollerBoostMaterial(turned) == null) return null;
        rollerBore ??= RollerCopy(false);
        rollerBoreTurned ??= RollerCopy(true);
        return turned ? rollerBoreTurned : rollerBore;
    }

    // A fresh copy of Waves' roller material with its shipped texture, even while soft surf hides Waves' own.
    private static Material RollerCopy(bool turned)
    {
        var copy = new Material((Material)(turned ? rollerTurnedField : rollerField).GetValue(null));
        if (SoftSurfApplied) copy.mainTexture = shipped[turned ? RollerTurnedAt : RollerAt];
        return copy;
    }

    public static void SyncRollerBoost(float strength, float boreStrength)
    {
        if (rollerBoost == null) return;
        var roller = (Material)rollerField.GetValue(null);
        var turned = (Material)rollerTurnedField.GetValue(null);
        Sync(rollerBoost, roller, strength);
        Sync(rollerBoostTurned, turned, strength);
        if (rollerBore == null) return;
        Sync(rollerBore, roller, boreStrength);
        Sync(rollerBoreTurned, turned, boreStrength);
        void Sync(Material copy, Material from, float times)
        {
            copy.mainTextureOffset = from.mainTextureOffset;
            var c = from.color;
            copy.color = new Color(c.r, c.g, c.b, Mathf.Min(c.a * times, 1f));
        }
    }

    // Where soft surf's foam bore runs: from where Waves' rollers start to fade (4 cells out) up to just past the
    // waterline, as strong as Waves' surf is on that coast (its roller strength out of reach of the shore fades), in Waves'
    // shore-direction blend and reach.
    public static float BoreStrength(SurfField field, int x, int z, bool turned)
    {
        float along = alongFirst(field.Field, x, z), distance = field.Distance(x, z);
        float surf = rollerAlpha(5f, field.Strength(x, z));
        return surf * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.6f, 0.4f, distance))
                    * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2f, 4f, distance)))
                    * (turned ? 1f - along : along) * reach(field.Field, x, z);
    }

    // Waves' roller strength at a corner: its distance fade, shore-direction blend, reach and slope.
    public static float RollerStrength(SurfField field, int x, int z, bool turned)
    {
        float along = alongFirst(field.Field, x, z);
        return rollerAlpha(field.Distance(x, z), field.Strength(x, z)) * (turned ? 1f - along : along) * reach(field.Field, x, z)
               * waveSlope(field.Field, x, z);
    }

    // The six Waves materials soft surf hides (the very instances, which Waves' built meshes draw with) and the textures they
    // shipped with, in the order veil, turned veil, lace, turned lace, roller, turned roller. Set while soft surf is applied.
    private const int LaceAt = 2, RollerAt = 4, RollerTurnedAt = 5;
    private static readonly Material[] hidden = new Material[6];
    private static readonly Texture[] shipped = new Texture[6];
    private static FieldInfo[] hiddenFields;

    // Turns soft surf on or off: hides Waves' own veil pair, lace and rollers (a blank texture), or gives them back their
    // textures.
    public static void SetSoftSurf(bool on)
    {
        if (!SoftSurfAvailable || on == SoftSurfApplied || SeaArtRenderQueue == null || (on && SoftSurfTripped)) return;
        if (!on)
        {
            RestoreWavesSurf();
            SoftSurfApplied = false;
            return;
        }
        // Before anything is hidden: soft surf's art and swell assume Waves' UV layout, which would draw wrong without
        // throwing if it changed.
        if (CheckSurfUvScale() is { } changed)
        {
            TripSoftSurf(changed);
            return;
        }
        hiddenFields ??= new[] { veilField, veilTurnedField, laceField, laceTurnedField, rollerField, rollerTurnedField };
        for (int i = 0; i < hidden.Length; i++)
        {
            hidden[i] = (Material)hiddenFields[i].GetValue(null);
            shipped[i] = hidden[i].mainTexture;
        }
        FoamMaterial(false);
        // The copies take the shipped texture before Waves' rollers are blanked.
        RollerBoreMaterial(false);
        blank ??= Blank();
        // The rollers too: SectionLayer_SurfRoller draws them instead, on the shoaled distance.
        foreach (var material in hidden) material.mainTexture = blank;
        SoftSurfApplied = true;
    }

    // Gives each material soft surf hid its shipped texture back, if it still has the blank one (a texture Waves set since is
    // left alone). The recorded instances are restored, not whatever Waves' fields hold now, because Waves' built meshes draw
    // with those.
    private static void RestoreWavesSurf()
    {
        if (blank == null) return;
        for (int i = 0; i < hidden.Length; i++)
        {
            if (hidden[i] == null) continue;
            if (hidden[i].mainTexture == blank) hidden[i].mainTexture = shipped[i];
            hidden[i] = null;
        }
    }

    // ---- Circuit breaker (spec .scratch/soft-surf, "Circuit breaker" and "Rebuild detection") ----
    // Soft surf reads Waves internals whose meaning can change without their names changing. If one of its layers or per-frame
    // syncs throws, or Waves replaces or restores a material soft surf hid, soft surf turns itself off for the session and
    // Waves is exactly as it ships. The saved setting is left on, so the next launch tries again.

    // Whether the breaker has tripped this session. SoftSurf never applies soft surf again while it has.
    public static bool SoftSurfTripped { get; private set; }

    private const string TripLogPrefix = "[Spearfishing] Soft surf turned off"; // not translated

    // Turns soft surf off for the session: Waves' shipped textures back, one warning, one message to the player. Later trips
    // are ignored, so a layer that throws every frame logs once.
    public static void TripSoftSurf(string reason, Exception exception = null)
    {
        if (SoftSurfTripped) return;
        SoftSurfTripped = true;
        string restoreFailed = null;
        try
        {
            RestoreWavesSurf();
        }
        catch (Exception e)
        {
            restoreFailed = e.GetType().Name + ": " + e.Message;
        }
        SoftSurfApplied = false;
        // A warning, not an error: the game carries on with Waves' own surf. Not translated (developer text).
        Log.Warning($"{TripLogPrefix} for this session because {reason}; Waves' own surf is shown." + // not translated
                    (restoreFailed == null ? "" : " Restoring Waves' textures also failed: " + restoreFailed + ".") + // not translated
                    " This is Spearfishing's Soft surf, not Waves; please report it to Spearfishing." + // not translated
                    (exception == null ? "" : "\n" + exception));
        Messages.Message("Spearfishing_SoftSurfTripped".Translate(), MessageTypeDefOf.CautionInput, historical: true);
    }

    // Rebuild detection, once per frame while soft surf is applied: each Waves material soft surf hid must still be the one in
    // Waves' field and still have the blank texture. Otherwise Waves has rebuilt or reset it and both surfs would draw.
    public static void CheckSoftSurfIntact()
    {
        if (!SoftSurfApplied) return;
        for (int i = 0; i < hidden.Length; i++)
        {
            if (!ReferenceEquals(hiddenFields[i].GetValue(null), hidden[i]))
            {
                TripSoftSurf($"Waves replaced its {hiddenFields[i].Name} material"); // not translated
                return;
            }
            if (hidden[i].mainTexture != blank)
            {
                TripSoftSurf($"Waves reset its {hiddenFields[i].Name} material's texture"); // not translated
                return;
            }
        }
    }

    // Developer tests only: un-trips the breaker, so a later case or batch in the same session can apply soft surf again.
    public static void ClearSoftSurfTripForDeveloperTests() => SoftSurfTripped = false;

    private static Texture2D Blank()
    {
        var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        texture.SetPixel(0, 0, Color.clear);
        texture.Apply();
        return texture;
    }

    // Waves' ShoreLayout for one map, with no Waves type in its signature.
    public sealed class SurfField
    {
        private readonly object field;

        internal SurfField(object field) => this.field = field;

        internal object Field => field;

        public float WaveDistance(int x, int z) => waveDistance(field, x, z);
        // Waves' wave distance with soft surf's shoaling (SurfArt.ShoalLag): laid out by it, the waves slow and bunch up
        // over the last cells before the shore.
        public float ShoaledDistance(int x, int z) => WaveDistance(x, z) - SurfArt.ShoalLag(Distance(x, z));
        public float Distance(int x, int z) => corner(field, x, z);
        public float Strength(int x, int z) => strength(field, x, z);
        public bool Covered(int x, int z) => covered(field, x, z);
        public bool HasRow(int z) => hasRow(field, z);
    }
}
