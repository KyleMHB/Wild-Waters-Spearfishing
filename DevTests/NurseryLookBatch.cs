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
// its camera, body, shading and colour can be judged against vanilla. This showcase checks capture, with visual approval left
// to the author.
// Candidates: every folder in <evidence root>/nursery-candidates holding Hatchery.png is swapped into the hatchery's material in
// turn and shot the same way, so new art is seen in the game without touching Textures/. Matched close crops of the hatchery
// before, during and after the swaps verify the rendered change. Every still adds a line to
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
        new PlannedCase("spearfishing.nursery-look-deployed", Levels.Evidence),
        new PlannedCase("spearfishing.nursery-look-candidates", Levels.Evidence),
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
        Texture2D comparisonTexture = null;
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
            var candidates = Directory.Exists(root)
                ? Directory.GetDirectories(root).OrderBy(folder => folder)
                    .Select(folder => Path.Combine(folder, "Hatchery.png")).Where(File.Exists).ToArray() // not translated
                : Array.Empty<string>();
            var review = ctx.Begin("spearfishing.nursery-look-candidates").Observe("folder", root); // not translated
            if (candidates.Length == 0)
            {
                review.NotApplicable("no candidate Hatchery.png files supplied"); // not translated
                yield break;
            }

            // Decode the baseline the same way as the candidates so texture import alone cannot register as a swap.
            string deployedPath = Path.Combine(hatcheryDef.modContentPack.RootDir, "Textures", hatcheryDef.graphicData.texPath + ".png"); // not translated
            comparisonTexture = Load(deployedPath);
            if (comparisonTexture == null)
            {
                review.Fail($"could not decode the deployed comparison texture at {deployedPath}"); // not translated
                yield break;
            }

            // Candidates are shown with no shadowData, as the deployed F4 has none (nor has vanilla's biofuel refinery); C2's
            // 1.8x1.8 shadow box showed through open ground as a dark square.
            var shadowField = AccessTools.Field(typeof(Graphic), "cachedShadowGraphicInt"); // not translated
            var graphics = placed.Where(p => p.thing.def == hatcheryDef).Select(p => p.thing.Graphic).Append(hatcheryDef.graphic).Distinct().ToList();
            var shadowData = hatcheryDef.graphicData.shadowData;
            var shadows = graphics.Select(g => shadowField.GetValue(g)).ToList();
            restoreShadows = () =>
            {
                hatcheryDef.graphicData.shadowData = shadowData;
                for (int i = 0; i < graphics.Count; i++) shadowField.SetValue(graphics[i], shadows[i]);
            };
            hatcheryDef.graphicData.shadowData = null;
            foreach (var graphic in graphics) shadowField.SetValue(graphic, null);

            // Graphic caches the replacement material before TryGetStaticTile, so bypass the replacement for these materials at its entry point.
            unpackedMaterials = new HashSet<Material>(materials);
            harmony.Patch(AccessTools.Method(typeof(Graphic), nameof(Graphic.TryGetTextureAtlasReplacementInfo)),
                prefix: new HarmonyMethod(typeof(NurseryLookBatch), nameof(SkipAtlas)));
            Swap(comparisonTexture);
            map.mapDrawer.RegenerateEverythingNow();
            ctx.Setup("Developer reprinted the hatcheries without their atlas replacement materials"); // not translated

            Color[] baseline = null, restored = null;
            var controls = new List<string>();
            foreach (var wait in Close("control-before-close", controls, crop => baseline = crop)) yield return wait; // not translated

            foreach (string path in candidates)
            {
                string key = Path.GetFileName(Path.GetDirectoryName(path));
                var texture = Load(path);
                if (!review.Step(texture != null, $"{key}: candidate PNG decoded")) continue; // not translated
                try
                {
                    Swap(texture);
                    var shots = new List<string>();
                    Color[] crop = null;
                    foreach (var wait in Round($"candidate-{key}", shots, pixels => crop = pixels)) yield return wait; // not translated
                    review.Step(shots.Count == Expected, $"{key}: all {Expected} stills captured"); // not translated
                    review.Step(baseline != null && crop != null && VisibleChange(baseline, crop),
                        $"{key}: candidate visibly changed the hatchery crop"); // not translated
                }
                finally
                {
                    Swap(comparisonTexture);
                    UnityEngine.Object.Destroy(texture);
                }
            }

            foreach (var wait in Close("control-after-close", controls, crop => restored = crop)) yield return wait; // not translated
            review.Step(baseline != null && restored != null && baseline.SequenceEqual(restored),
                "the restored hatchery crop matched the comparison baseline"); // not translated
            review.Conclude();
        }
        finally
        {
            Swap(deployed);
            if (comparisonTexture != null) UnityEngine.Object.Destroy(comparisonTexture);
            restoreShadows?.Invoke();
            PromoCamera.Stop();
            harmony.UnpatchAll(harmony.Id);
            unpackedMaterials = null;
            Find.PlaySettings.showZones = showZones;
            foreach (var (_, thing) in placed)
                if (!thing.Destroyed) thing.Destroy(DestroyMode.Vanish);
            placed.Clear();
            ctx.Setup("Developer put the deployed hatchery texture back, removed the buildings and restored the zone display"); // not translated
        }
    }

    private static HashSet<Material> unpackedMaterials;

    private static bool SkipAtlas(Material __0, ref Material material, ref Vector2[] uvs, ref Color32 vertexColor, ref bool __result)
    {
        if (unpackedMaterials?.Contains(__0) != true) return true;
        material = __0;
        uvs = null;
        vertexColor = new Color32(255, 255, 255, 255);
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
        if (!texture.LoadImage(File.ReadAllBytes(path)))
        {
            UnityEngine.Object.Destroy(texture);
            return null;
        }
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.Apply(true, false);
        return texture;
    }

    // ---- Shots ------------------------------------------------------------------------------------------------------------

    // The whole layout at normal zoom, then the soil row's west end (the hatchery beside the refinery and dispenser) at normal
    // zoom and at the closest zoom.
    private IEnumerable<Wait> Round(string key, List<string> taken, Action<Color[]> readCrop = null)
    {
        float normal = Screen.height / (2f * NormalPxPerCell);
        foreach (var w in Shoot($"{key}-overview", area.CenterVector3, Mathf.Max(area.Height / 2f + 1f, (area.Width / 2f + 1f) / Find.Camera.aspect), taken)) yield return w;
        var west = new Vector3(area.minX + 9f, 0f, area.minZ + RowZ + 1f + RowSpacing / 2f);
        foreach (var w in Shoot($"{key}-normal", west, normal, taken)) yield return w;
        foreach (var w in Close($"{key}-close", taken, readCrop)) yield return w;
    }

    private IEnumerable<Wait> Close(string name, List<string> taken, Action<Color[]> readCrop)
    {
        var hatchery = placed[0].thing.DrawPos;
        return Shoot(name, new Vector3(hatchery.x + 2f, 0f, hatchery.z), Find.CameraDriver.config.sizeRange.min, taken, readCrop);
    }

    private IEnumerable<Wait> Shoot(string name, Vector3 centre, float size, List<string> taken, Action<Color[]> readCrop = null)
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
        if (i == 600) yield break;
        taken.Add(name);
        if (readCrop != null) readCrop(ReadHatcheryCrop(path, cam, placed[0].thing.OccupiedRect()));
    }

    private static Color[] ReadHatcheryCrop(string path, Camera cam, CellRect rect)
    {
        // Texture pixels and camera coordinates both start at the bottom left.
        var min = cam.WorldToScreenPoint(new Vector3(rect.minX, 0f, rect.minZ));
        var max = cam.WorldToScreenPoint(new Vector3(rect.maxX + 1, 0f, rect.maxZ + 1));
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        try
        {
            if (!texture.LoadImage(File.ReadAllBytes(path))) return null;
            int left = Mathf.Clamp(Mathf.CeilToInt(min.x), 0, texture.width);
            int right = Mathf.Clamp(Mathf.FloorToInt(max.x), 0, texture.width);
            int bottom = Mathf.Clamp(Mathf.CeilToInt(min.y), 0, texture.height);
            int top = Mathf.Clamp(Mathf.FloorToInt(max.y), 0, texture.height);
            return right > left && top > bottom ? texture.GetPixels(left, bottom, right - left, top - bottom) : null;
        }
        finally { UnityEngine.Object.Destroy(texture); }
    }

    // Ignore isolated pixels and near-identical colour changes that do not show a visible swap.
    private static bool VisibleChange(Color[] baseline, Color[] candidate)
    {
        if (baseline.Length != candidate.Length) return false;
        const float ColourDelta = 8f / 255f;
        int changed = 0;
        for (int i = 0; i < baseline.Length; i++)
        {
            var delta = baseline[i] - candidate[i];
            if (Mathf.Abs(delta.r) >= ColourDelta || Mathf.Abs(delta.g) >= ColourDelta || Mathf.Abs(delta.b) >= ColourDelta)
                changed++;
        }
        return changed * 100 >= baseline.Length;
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
