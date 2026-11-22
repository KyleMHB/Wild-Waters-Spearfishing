using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;

namespace Spearfishing.DevTests;

// Urchin barren look check (ticket 43): real in-game stills of the deployed barren art beside healthy reef, brown kelp and olive
// kelp, in shallow and deep sea, at normal (about 32 px per cell) and the closest zoom, for the user to judge. Not a gameplay test
// and not in run-all: each case passes when its stills were taken.
// Candidates: every folder in <evidence root>/urchin-candidates holding UrchinBarren{Reef,KelpBrown,KelpOlive}.png is swapped
// into the three barren materials in turn (as ReefBatch does for reef) and shot the same way, so new art is seen in the game
// without touching Textures/. Every still adds a line to urchin-look.jsonl in the run folder with the screen size, pixels per
// cell and the screen rectangle (top-left pixel origin) of each block and its barren, so captures can be cropped and sampled.
//
// Setup: the starting colonists are removed and the east part of the map (from column BeachX) is cleared of every thing and roof
// and painted: four columns of Sand, then WaterOceanShallow, then WaterOceanDeep from DeepX to the map's east edge, so the sea is
// open ocean (far more than Waves' 900-cell calm-pocket size) and the deep blocks lie beyond the shore veil's band. The reef grid
// is cleared map-wide; three bands (reef, brown kelp, olive kelp) each hold a shallow block near the beach and a deep block far
// out, and the middle of each block is grazed barren with MapComponent_FishStock.Graze, so healthy cover borders it on three
// sides. Noon by setting the tick (no ticking, so the hourly urchin advance never runs), clear weather, zones hidden, and the
// map drawn at normal speed (RealTimeDraw) so Waves' water and the kelp sway move as in play.
public sealed class UrchinLookBatch : Batch
{
    private const int BeachX = 41, SeaX = 45, DeepX = 63;
    private const int ShallowBlockX = 47, DeepBlockX = 76, BlockWidth = 16, BarrenOffset = 5, BarrenWidth = 6;
    private const int BandHeight = 10, BandGap = 2, FirstBandZ = 48, BarrenRowOffset = 2, BarrenHeight = 6;
    private const float NormalPxPerCell = 32f;

    private static readonly (string name, FloorMark mark)[] Floors =
        { ("reef", FloorMark.Reef), ("kelp-brown", FloorMark.KelpBrown), ("kelp-olive", FloorMark.KelpOlive) };

    private static readonly (string name, int blockX)[] Depths = { ("shallow", ShallowBlockX), ("deep", DeepBlockX) };

    public override string Id => "spearfishing-urchin-look"; // not translated
    public override bool IsShowcase => true;
    public override int MapSize => 125;
    public override TimeSpan WallLimit => TimeSpan.FromMinutes(15);
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.urchin-look-deployed", Levels.Diagnostic),
        new PlannedCase("spearfishing.urchin-look-candidates", Levels.Diagnostic),
    };

    private string dir;

    private static CellRect Block(int band, int blockX) => new(blockX, FirstBandZ + band * (BandHeight + BandGap), BlockWidth, BandHeight);

    private static CellRect Barren(int band, int blockX) =>
        new(blockX + BarrenOffset, FirstBandZ + band * (BandHeight + BandGap) + BarrenRowOffset, BarrenWidth, BarrenHeight);

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        dir = MapScreenshot.RunDir();
        Kit.RemoveStartingColonists(ctx);
        Paint(ctx);
        var floor = MapComponent_FishStock.Of(map);
        var harmony = new Harmony(Harness.Settings.HarmonyId + ".urchin-look"); // not translated
        bool showZones = Find.PlaySettings.showZones;
        var materials = Materials();
        var deployed = materials.Select(m => m.material?.mainTexture).ToArray();
        try
        {
            Find.PlaySettings.showZones = false;
            harmony.Patch(AccessTools.Method(typeof(Map), nameof(Map.MapUpdate)),
                prefix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Prefix)),
                postfix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Postfix)));
            Noon(ctx);
            // Waves builds its shore field when it draws the map, and the barren materials exist once their layers draw.
            yield return Wait.Frames(60);
            materials = Materials();
            deployed = materials.Select(m => m.material?.mainTexture).ToArray();

            var taken = new List<string>();
            foreach (var w in Round("deployed", taken, overview: true)) yield return w; // not translated
            int expected = 2 * 2 + Floors.Length * Depths.Length + 1;
            ctx.Begin("spearfishing.urchin-look-deployed").Expect("stills", expected).Observe("stills", taken.Count)
                .Observe("barrenCells", floor.BarrenCellCount).Observe("folder", dir)
                .Observe("materials", string.Join(", ", materials.Select(m => $"{m.floor} {(m.material == null ? "missing" : m.material.mainTexture?.name ?? "no texture")}")))
                .Check(taken.Count >= expected && materials.All(m => m.material != null), $"only {taken.Count} of {expected} stills taken, or a barren material was not found"); // not translated

            string root = Path.Combine(TestRunner.EvidenceRoot, "urchin-candidates"); // not translated
            var rounds = new List<string>();
            int candidateStills = 0;
            if (Directory.Exists(root) && materials.All(m => m.material != null))
                foreach (string folder in Directory.GetDirectories(root).OrderBy(f => f))
                {
                    var textures = materials.Select(m => Load(Path.Combine(folder, "UrchinBarren" + m.floor + ".png"))).ToArray(); // not translated
                    if (textures.Any(t => t == null)) continue;
                    for (int i = 0; i < materials.Length; i++) materials[i].material.mainTexture = textures[i];
                    string key = Path.GetFileName(folder);
                    var shots = new List<string>();
                    foreach (var w in Round(key, shots, overview: false)) yield return w;
                    candidateStills += shots.Count;
                    rounds.Add($"{key} ({shots.Count})");
                    for (int i = 0; i < materials.Length; i++) materials[i].material.mainTexture = deployed[i];
                }
            ctx.Begin("spearfishing.urchin-look-candidates").Observe("folder", root).Observe("rounds", rounds.Count == 0 ? "none" : string.Join(", ", rounds))
                .Check(rounds.All(r => !r.EndsWith("(0)")), "a candidate round took no stills"); // not translated
        }
        finally
        {
            for (int i = 0; i < materials.Length; i++)
                if (materials[i].material != null && deployed[i] != null) materials[i].material.mainTexture = deployed[i];
            PromoCamera.Stop();
            harmony.UnpatchAll(harmony.Id);
            Find.PlaySettings.showZones = showZones;
            floor.EndBarren(andRecovering: true);
            ctx.Setup("Developer put the deployed barren textures back, ended the barren and restored the zone display"); // not translated
        }
    }

    // ---- Setup ------------------------------------------------------------------------------------------------------------

    private static void Paint(BatchContext ctx)
    {
        var map = ctx.Map;
        var region = CellRect.FromLimits(BeachX, 0, map.Size.x - 1, map.Size.z - 1);
        var things = region.Cells.SelectMany(c => c.GetThingList(map)).Distinct().ToList();
        foreach (var t in things.Where(t => !t.Destroyed)) t.Destroy(DestroyMode.Vanish);
        foreach (var c in region)
        {
            map.roofGrid.SetRoof(c, null);
            var terrain = c.x < SeaX ? TerrainDefOf.Sand : c.x < DeepX ? TerrainDefOf.WaterOceanShallow : TerrainDefOf.WaterOceanDeep;
            map.terrainGrid.SetTerrain(c, terrain);
        }
        map.fogGrid.ClearAllFog();
        var floor = MapComponent_FishStock.Of(map);
        foreach (var c in map.AllCells) floor.SetMark(c, FloorMark.Bare);
        int grazed = 0;
        for (int band = 0; band < Floors.Length; band++)
            foreach (var (_, blockX) in Depths)
            {
                foreach (var c in Block(band, blockX)) floor.SetMark(c, Floors[band].mark);
                foreach (var c in Barren(band, blockX))
                    if (floor.Graze(c)) grazed++;
            }
        ctx.Setup($"Developer removed {things.Count} things and every roof from {region}, painted columns {BeachX}-{SeaX - 1} Sand, {SeaX}-{DeepX - 1} " +
                  $"WaterOceanShallow and {DeepX}-{map.Size.x - 1} WaterOceanDeep, cleared fog and the reef grid, marked {BlockWidth}x{BandHeight} blocks of " +
                  $"{string.Join(", ", Floors.Select(f => f.name))} at x {ShallowBlockX} and {DeepBlockX} (rows from {FirstBandZ}, every {BandHeight + BandGap}), " +
                  $"and grazed a {BarrenWidth}x{BarrenHeight} barren in each: {grazed} cells"); // not translated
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

    private static (string floor, Material material)[] Materials() => new[]
    {
        ("Reef", Field(typeof(SectionLayer_UrchinBarrenReef))), ("KelpBrown", Field(typeof(SectionLayer_UrchinBarrenKelpBrown))), // not translated
        ("KelpOlive", Field(typeof(SectionLayer_UrchinBarrenKelpOlive))), // not translated
    };

    private static Material Field(Type layer) =>
        layer.GetField("material", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as Material; // not translated

    private static Texture2D Load(string path)
    {
        if (!File.Exists(path)) return null;
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = path };
        texture.LoadImage(File.ReadAllBytes(path));
        texture.wrapMode = TextureWrapMode.Repeat;
        texture.Apply(true, false);
        return texture;
    }

    // ---- Shots ------------------------------------------------------------------------------------------------------------

    // One look at the current textures: both depths at normal zoom twice (the shore veil moves between), then each block's
    // barren edge at the closest zoom; for the deployed art also the whole layout.
    private IEnumerable<Wait> Round(string key, List<string> taken, bool overview)
    {
        float normal = Screen.height / (2f * NormalPxPerCell);
        int top = FirstBandZ + Floors.Length * (BandHeight + BandGap) - BandGap;
        float midZ = (FirstBandZ + top) / 2f;
        if (overview)
        {
            var all = CellRect.FromLimits(SeaX - 2, FirstBandZ - 2, DeepBlockX + BlockWidth + 2, top + 2);
            foreach (var w in Shoot($"{key}-overview", all.CenterVector3, Mathf.Max(all.Height / 2f, all.Width / 2f / Find.Camera.aspect), taken)) yield return w;
        }
        foreach (string phase in new[] { "a", "b" })
        {
            foreach (var (depth, blockX) in Depths)
                foreach (var w in Shoot($"{key}-normal-{depth}-{phase}", new Vector3(blockX + BlockWidth / 2f, 0f, midZ), normal, taken)) yield return w;
            if (phase == "a") yield return Wait.Frames(150);
        }
        float close = Find.CameraDriver.config.sizeRange.min;
        for (int band = 0; band < Floors.Length; band++)
            foreach (var (depth, blockX) in Depths)
            {
                var barren = Barren(band, blockX);
                var at = new Vector3(barren.minX, 0f, barren.minZ + barren.Height / 2f);
                foreach (var w in Shoot($"{key}-close-{Floors[band].name}-{depth}", at, close, taken)) yield return w;
            }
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
        line.Append($"{{\"name\": \"{name}\", \"screen\": [{Screen.width}, {Screen.height}], \"pxPerCell\": {F(ppc)}, \"blocks\": [");
        var parts = new List<string>();
        for (int band = 0; band < Floors.Length; band++)
            foreach (var (depth, blockX) in Depths)
                parts.Add($"{{\"floor\": \"{Floors[band].name}\", \"depth\": \"{depth}\", \"block\": {Rect(Block(band, blockX))}, \"barren\": {Rect(Barren(band, blockX))}}}");
        line.Append(string.Join(", ", parts)).Append("]}\n");
        File.AppendAllText(Path.Combine(dir, "urchin-look.jsonl"), line.ToString()); // not translated
        string path = Path.Combine(dir, "urchin-look-" + name + ".png"); // not translated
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
