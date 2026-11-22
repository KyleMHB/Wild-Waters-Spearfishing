using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;

namespace Spearfishing.DevTests;

// Nursery (hatchery) look check: real in-game stills of the deployed hatchery art in a row of vanilla production buildings, so
// its camera, body, shading and colour can be judged against vanilla. Not a gameplay test and not in run-all: each case passes
// when its stills were taken.
// Candidates: every folder in <evidence root>/nursery-candidates holding Hatchery.png is swapped into the hatchery's material in
// turn and shot the same way, so new art is seen in the game without touching Textures/. Every still adds a line to
// nursery-look.jsonl in the run folder with the screen size, pixels per cell and each building's screen rectangle (top-left pixel
// origin), so captures can be cropped.
//
// Setup: the starting colonists are removed; one cleared area is painted Soil in its south half and Concrete in its north half,
// and the same row of buildings is spawned complete on each, rotatable ones facing south and the rest as placed: the hatchery, then vanilla's biofuel refinery,
// nutrient paste dispenser with a hopper, hydroponics basin, electric smelter, brewery, fermenting barrel and electric stove
// (any missing def is skipped and listed). Powered buildings are held on (Kit.HoldPower) and the hatchery filled with feed, so no
// "needs power" or "out of fuel" overlay draws. Noon, clear weather, zones hidden, map drawn at normal speed.
public sealed class NurseryLookBatch : Batch
{
    private const int Width = 46, Height = 16, Gap = 2, RowZ = 3, RowSpacing = 8;
    private const float NormalPxPerCell = 32f;

    private static readonly string[] Vanilla =
        { "BiofuelRefinery", "NutrientPasteDispenser", "Hopper", "HydroponicsBasin", "ElectricSmelter", "Brewery", "FermentingBarrel", "ElectricStove" }; // not translated

    public override string Id => "spearfishing-nursery-look"; // not translated
    public override bool IsShowcase => true;
    public override int MapSize => 125;
    public override TimeSpan WallLimit => TimeSpan.FromMinutes(15);
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.nursery-look-deployed", Levels.Diagnostic),
        new PlannedCase("spearfishing.nursery-look-candidates", Levels.Diagnostic),
    };

    private string dir;
    private CellRect area;
    private readonly List<(string label, Thing thing)> placed = new();

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        dir = MapScreenshot.RunDir();
        Kit.RemoveStartingColonists(ctx);
        area = Kit.Area(ctx, Width, Height);
        foreach (var c in area.Cells)
        {
            map.roofGrid.SetRoof(c, null);
            map.terrainGrid.SetTerrain(c, c.z - area.minZ < Height / 2 ? TerrainDefOf.Soil : TerrainDefOf.Concrete);
        }
        map.fogGrid.ClearAllFog();
        var hatcheryDef = Kit.Def("Spearfishing_Hatchery"); // not translated
        var missing = new List<string>();
        foreach (var (row, floor) in new[] { (0, "soil"), (1, "concrete") }) // not translated
        {
            int x = area.minX + 2, z = area.minZ + RowZ + row * RowSpacing;
            foreach (string name in new[] { hatcheryDef.defName }.Concat(Vanilla))
            {
                var def = DefDatabase<ThingDef>.GetNamedSilentFail(name);
                if (def == null)
                {
                    if (row == 0) missing.Add(name);
                    continue;
                }
                var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
                var size = def.size;
                // A building's position is its centre cell (rounded toward the min corner for even sizes).
                var at = new IntVec3(x + (size.x - 1) / 2, 0, z + (size.z - 1) / 2);
                // A Graphic_Single draws turned by its thing's rotation, so a non-rotatable building (the hatchery) is spawned
                // as a player places it, at its defaultPlacingRot (north); facing south it drew upside down.
                GenSpawn.Spawn(thing, at, map, def.rotatable ? Rot4.South : def.defaultPlacingRot);
                if (thing.TryGetComp<CompPowerTrader>() != null) Kit.HoldPower(ctx, thing, true);
                var fuel = thing.TryGetComp<CompRefuelable>();
                if (fuel != null) fuel.Refuel(fuel.Props.fuelCapacity);
                placed.Add(($"{name}-{floor}", thing));
                x += size.x + Gap;
            }
        }
        ctx.Setup($"Developer painted {area} Soil (south half) and Concrete (north half), cleared its roofs and fog, and spawned on each " +
                  $"a row of {placed.Count / 2} buildings (rotatable ones facing south, the rest at their placing rotation):{string.Join(", ", placed.Take(placed.Count / 2).Select(p => p.thing.def.defName))}" +
                  (missing.Count > 0 ? $"; missing defs skipped: {string.Join(", ", missing)}" : "")); // not translated

        var harmony = new Harmony(Harness.Settings.HarmonyId + ".nursery-look"); // not translated
        bool showZones = Find.PlaySettings.showZones;
        // The spawned hatcheries draw through their own coloured graphic (Thing.Graphic), not always def.graphic, so every
        // distinct material in play is swapped.
        var materials = placed.Where(p => p.thing.def == hatcheryDef).Select(p => p.thing.Graphic.MatAt(p.thing.Rotation, p.thing))
            .Append(hatcheryDef.graphic.MatSingle).Distinct().ToList();
        var deployed = materials[0].mainTexture;
        void Swap(Texture texture) { foreach (var m in materials) m.mainTexture = texture; }
        Action restoreShadows = null;
        try
        {
            Find.PlaySettings.showZones = false;
            harmony.Patch(AccessTools.Method(typeof(Map), nameof(Map.MapUpdate)),
                prefix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Prefix)),
                postfix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Postfix)));
            Noon(ctx);
            yield return Wait.Frames(30);

            var taken = new List<string>();
            foreach (var w in Round("deployed", taken)) yield return w; // not translated
            const int Expected = 3;
            ctx.Begin("spearfishing.nursery-look-deployed").Expect("stills", Expected).Observe("stills", taken.Count).Observe("folder", dir)
                .Observe("texture", deployed?.name ?? "none").Observe("materials", materials.Count)
                .Check(taken.Count >= Expected && missing.Count == 0, $"only {taken.Count} of {Expected} stills taken, or vanilla defs missing: {string.Join(", ", missing)}"); // not translated

            string root = Path.Combine(TestRunner.EvidenceRoot, "nursery-candidates"); // not translated
            var rounds = new List<string>();
            // Candidates are shown with no shadowData, as the deployed F4 has none (nor has vanilla's biofuel refinery); C2's
            // 1.8x1.8 shadow box showed through open ground as a dark square.
            var shadowField = AccessTools.Field(typeof(Graphic), "cachedShadowGraphicInt"); // not translated
            var graphics = placed.Where(p => p.thing.def == hatcheryDef).Select(p => p.thing.Graphic).Append(hatcheryDef.graphic).Distinct().ToList();
            var shadowData = hatcheryDef.graphicData.shadowData;
            var shadows = graphics.Select(g => shadowField.GetValue(g)).ToList();
            if (Directory.Exists(root) && Directory.GetDirectories(root).Length > 0)
            {
                hatcheryDef.graphicData.shadowData = null;
                foreach (var g in graphics) shadowField.SetValue(g, null);
                // The map mesh prints buildings from the static texture atlas, so a swapped mainTexture never shows. For the
                // candidate rounds only, the hatchery's texture is kept out of the atlas and the map reprinted, so it draws from
                // its own material; the deployed round above is shot through the atlas, as players see it.
                Unpacked = deployed as Texture2D;
                harmony.Patch(AccessTools.FirstMethod(typeof(GlobalTextureAtlasManager), m => m.Name == nameof(GlobalTextureAtlasManager.TryGetStaticTile)),
                    prefix: new HarmonyMethod(typeof(NurseryLookBatch), nameof(SkipAtlas)));
                map.mapDrawer.RegenerateEverythingNow();
                ctx.Setup("Developer turned off the hatchery's shadow box, kept its texture out of the static texture atlas and regenerated the map mesh for the candidate rounds"); // not translated
            }
            restoreShadows = () =>
            {
                hatcheryDef.graphicData.shadowData = shadowData;
                for (int i = 0; i < graphics.Count; i++) shadowField.SetValue(graphics[i], shadows[i]);
            };
            if (Directory.Exists(root))
                foreach (string folder in Directory.GetDirectories(root).OrderBy(f => f))
                {
                    var texture = Load(Path.Combine(folder, "Hatchery.png")); // not translated
                    if (texture == null) continue;
                    Swap(texture);
                    string key = Path.GetFileName(folder);
                    var shots = new List<string>();
                    foreach (var w in Round(key, shots)) yield return w;
                    rounds.Add($"{key} ({shots.Count})");
                    Swap(deployed);
                }
            ctx.Begin("spearfishing.nursery-look-candidates").Observe("folder", root).Observe("rounds", rounds.Count == 0 ? "none" : string.Join(", ", rounds))
                .Check(rounds.All(r => !r.EndsWith("(0)")), "a candidate round took no stills"); // not translated
        }
        finally
        {
            Swap(deployed);
            restoreShadows?.Invoke();
            PromoCamera.Stop();
            harmony.UnpatchAll(harmony.Id);
            Unpacked = null;
            Find.PlaySettings.showZones = showZones;
            foreach (var (_, thing) in placed)
                if (!thing.Destroyed) thing.Destroy(DestroyMode.Vanish);
            placed.Clear();
            ctx.Setup("Developer put the deployed hatchery texture back, removed the buildings and restored the zone display"); // not translated
        }
    }

    private static Texture2D Unpacked;

    private static bool SkipAtlas(object[] __args, ref bool __result)
    {
        if (Unpacked == null || !__args.Any(a => ReferenceEquals(a, Unpacked))) return true;
        __result = false;
        return false;
    }

    private static void Noon(BatchContext ctx)
    {
        var map = ctx.Map;
        int dayTick = GenLocalDate.DayTick(map);
        const int Target = 12 * GenDate.TicksPerHour;
        Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + (Target - dayTick + GenDate.TicksPerDay) % GenDate.TicksPerDay);
        map.weatherManager.curWeather = map.weatherManager.lastWeather = WeatherDefOf.Clear;
        map.weatherDecider.DisableRainFor(GenDate.TicksPerDay);
        ctx.Setup($"Developer set the hour to {GenLocalDate.HourOfDay(map)} and the weather to clear"); // not translated
    }

    private static Texture2D Load(string path)
    {
        if (!File.Exists(path)) return null;
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = path };
        texture.LoadImage(File.ReadAllBytes(path));
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.Apply(true, false);
        return texture;
    }

    // ---- Shots ------------------------------------------------------------------------------------------------------------

    // The whole layout at normal zoom, then the soil row's west end (the hatchery beside the refinery and dispenser) at normal
    // zoom and at the closest zoom.
    private IEnumerable<Wait> Round(string key, List<string> taken)
    {
        float normal = Screen.height / (2f * NormalPxPerCell);
        foreach (var w in Shoot($"{key}-overview", area.CenterVector3, Mathf.Max(area.Height / 2f + 1f, (area.Width / 2f + 1f) / Find.Camera.aspect), taken)) yield return w;
        var west = new Vector3(area.minX + 9f, 0f, area.minZ + RowZ + 1f + RowSpacing / 2f);
        foreach (var w in Shoot($"{key}-normal", west, normal, taken)) yield return w;
        var hatchery = placed[0].thing.DrawPos;
        foreach (var w in Shoot($"{key}-close", new Vector3(hatchery.x + 2f, 0f, hatchery.z), Find.CameraDriver.config.sizeRange.min, taken)) yield return w;
    }

    private IEnumerable<Wait> Shoot(string name, Vector3 centre, float size, List<string> taken)
    {
        PromoCamera.Stop();
        Find.CameraDriver.SetRootPosAndSize(centre, Mathf.Max(size, Find.CameraDriver.config.sizeRange.min));
        yield return Wait.Frames(20);
        var cam = Find.Camera;
        float ppc = Screen.height / (2f * cam.orthographicSize);
        string F(float f) => f.ToString("0.0", CultureInfo.InvariantCulture);
        string Rect(CellRect r)
        {
            var a = cam.WorldToScreenPoint(new Vector3(r.minX, 0f, r.maxZ + 1));
            var b = cam.WorldToScreenPoint(new Vector3(r.maxX + 1, 0f, r.minZ));
            return $"[{F(a.x)}, {F(Screen.height - a.y)}, {F(b.x)}, {F(Screen.height - b.y)}]";
        }
        var line = new StringBuilder();
        line.Append($"{{\"name\": \"{name}\", \"screen\": [{Screen.width}, {Screen.height}], \"pxPerCell\": {F(ppc)}, \"buildings\": [");
        line.Append(string.Join(", ", placed.Select(p => $"{{\"label\": \"{p.label}\", \"rect\": {Rect(p.thing.OccupiedRect())}}}")));
        line.Append("]}\n");
        File.AppendAllText(Path.Combine(dir, "nursery-look.jsonl"), line.ToString()); // not translated
        string path = Path.Combine(dir, "nursery-look-" + name + ".png"); // not translated
        ScreenCapture.CaptureScreenshot(path);
        long last = -1;
        int i = 0;
        for (; i < 600 && !Written(path, ref last); i++) yield return Wait.Frames(2);
        if (i < 600) taken.Add(name);
    }

    private static bool Written(string path, ref long last)
    {
        if (!File.Exists(path)) return false;
        long len = new FileInfo(path).Length;
        bool stable = len > 0 && len == last;
        last = len;
        return stable;
    }
}
