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

// Artificial reef look check: real in-game stills of the deployed artificial reef art in its three growth stages, in shallow and
// deep sea, between the reef and brown kelp overlays, so its look can be judged under Waves' water. Not a gameplay test and not
// in run-all: each case passes when its stills were taken.
// Candidates: every folder in <evidence root>/reef-candidates holding ArtificialReef.png, ArtificialReef_HalfWay.png and
// ArtificialReef_NearlyReef.png is swapped into the three stage materials (CompArtificialReef's own, not atlased) in turn and
// shot the same way, so new art is seen in the game without touching Textures/. Every still adds a line to reef-look.jsonl in
// the run folder with the screen size, pixels per cell and each reef's screen rectangle (top-left pixel origin).
//
// Setup: the starting colonists are removed and the east part of the map (from column BeachX) is cleared of every thing and roof
// and painted Sand, then WaterOceanShallow, then WaterOceanDeep to the map's east edge. The reef grid is cleared; in each depth a
// row of three artificial reefs stands on bare floor between a reef block on the west and a brown kelp block on the east, grown
// to built, half way and nearly reef (CompArtificialReef.Advance). Noon by setting the tick, clear weather, zones hidden, and
// the map drawn at normal speed (RealTimeDraw) so Waves' water moves as in play.
public sealed class ReefLookBatch : Batch
{
    private const int BeachX = 41, SeaX = 45, DeepX = 63, RowZ = 60;
    private static readonly int[] RowX = { 49, 75 };   // shallow and deep rows' west edge
    private const float NormalPxPerCell = 32f;
    private static readonly string[] Suffixes = { "", "_HalfWay", "_NearlyReef" }; // not translated

    public override string Id => "spearfishing-reef-look"; // not translated
    public override bool IsShowcase => true;
    public override int MapSize => 125;
    public override TimeSpan WallLimit => TimeSpan.FromMinutes(15);
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.reef-look-deployed", Levels.Diagnostic),
        new PlannedCase("spearfishing.reef-look-candidates", Levels.Diagnostic),
    };

    private string dir;
    private readonly List<(string label, Thing thing)> placed = new();

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        dir = MapScreenshot.RunDir();
        Kit.RemoveStartingColonists(ctx);
        Paint(ctx);
        var harmony = new Harmony(Harness.Settings.HarmonyId + ".reef-look"); // not translated
        bool showZones = Find.PlaySettings.showZones;
        var field = typeof(CompArtificialReef).GetField("stageMaterials", BindingFlags.NonPublic | BindingFlags.Static); // not translated
        Material[] materials = null;
        Texture[] deployed = null;
        try
        {
            Find.PlaySettings.showZones = false;
            harmony.Patch(AccessTools.Method(typeof(Map), nameof(Map.MapUpdate)),
                prefix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Prefix)),
                postfix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Postfix)));
            Noon(ctx);
            // The stage materials are made on first print.
            yield return Wait.Frames(60);
            materials = field?.GetValue(null) as Material[];
            deployed = materials?.Select(m => m?.mainTexture).ToArray();

            var taken = new List<string>();
            foreach (var w in Round("deployed", taken)) yield return w; // not translated
            const int Expected = 4;
            bool haveMaterials = materials != null && materials.All(m => m != null);
            ctx.Begin("spearfishing.reef-look-deployed").Expect("stills", Expected).Observe("stills", taken.Count).Observe("folder", dir)
                .Observe("reefs", placed.Count).Observe("materials", haveMaterials)
                .Check(taken.Count >= Expected && placed.Count == 6 && haveMaterials, $"only {taken.Count} of {Expected} stills, {placed.Count} of 6 reefs, or the stage materials were not made"); // not translated

            string root = Path.Combine(TestRunner.EvidenceRoot, "reef-candidates"); // not translated
            var rounds = new List<string>();
            if (Directory.Exists(root) && haveMaterials)
                foreach (string folder in Directory.GetDirectories(root).OrderBy(f => f))
                {
                    var textures = Suffixes.Select(s => Load(Path.Combine(folder, "ArtificialReef" + s + ".png"))).ToArray(); // not translated
                    if (textures.Any(t => t == null)) continue;
                    for (int i = 0; i < materials.Length; i++) materials[i].mainTexture = textures[i];
                    string key = Path.GetFileName(folder);
                    var shots = new List<string>();
                    foreach (var w in Round(key, shots)) yield return w;
                    rounds.Add($"{key} ({shots.Count})");
                    for (int i = 0; i < materials.Length; i++) materials[i].mainTexture = deployed[i];
                }
            ctx.Begin("spearfishing.reef-look-candidates").Observe("folder", root).Observe("rounds", rounds.Count == 0 ? "none" : string.Join(", ", rounds))
                .Check(rounds.All(r => !r.EndsWith("(0)")), "a candidate round took no stills"); // not translated
        }
        finally
        {
            if (materials != null && deployed != null)
                for (int i = 0; i < materials.Length; i++)
                    if (materials[i] != null) materials[i].mainTexture = deployed[i];
            PromoCamera.Stop();
            harmony.UnpatchAll(harmony.Id);
            Find.PlaySettings.showZones = showZones;
            foreach (var (_, thing) in placed)
                if (!thing.Destroyed) thing.Destroy(DestroyMode.Vanish);
            placed.Clear();
            ctx.Setup("Developer put the deployed stage textures back, removed the reefs and restored the zone display"); // not translated
        }
    }

    // ---- Setup ------------------------------------------------------------------------------------------------------------

    private void Paint(BatchContext ctx)
    {
        var map = ctx.Map;
        var region = CellRect.FromLimits(BeachX, 0, map.Size.x - 1, map.Size.z - 1);
        var things = region.Cells.SelectMany(c => c.GetThingList(map)).Distinct().ToList();
        foreach (var t in things.Where(t => !t.Destroyed)) t.Destroy(DestroyMode.Vanish);
        foreach (var c in region)
        {
            map.roofGrid.SetRoof(c, null);
            map.terrainGrid.SetTerrain(c, c.x < SeaX ? TerrainDefOf.Sand : c.x < DeepX ? TerrainDefOf.WaterOceanShallow : TerrainDefOf.WaterOceanDeep);
        }
        map.fogGrid.ClearAllFog();
        var floor = MapComponent_FishStock.Of(map);
        foreach (var c in map.AllCells) floor.SetMark(c, FloorMark.Bare);
        foreach (int x0 in RowX)
        {
            foreach (var c in new CellRect(x0, RowZ - 2, 3, 5)) floor.SetMark(c, FloorMark.Reef);
            foreach (var c in new CellRect(x0 + 10, RowZ - 2, 3, 5)) floor.SetMark(c, FloorMark.KelpBrown);
            for (int stage = 0; stage < 3; stage++)
            {
                var reef = GenSpawn.Spawn(ThingMaker.MakeThing(ArtificialReef.Def), new IntVec3(x0 + 4 + 2 * stage, 0, RowZ), map, Rot4.North);
                var comp = reef.TryGetComp<CompArtificialReef>();
                comp.Advance(Mathf.RoundToInt(comp.TicksToReef * (stage == 0 ? 0.1f : stage == 1 ? 0.5f : 0.85f)));
                placed.Add(($"{(x0 < DeepX ? "shallow" : "deep")}-stage{stage}", reef)); // not translated
            }
        }
        ctx.Setup($"Developer removed {things.Count} things and every roof from {region}, painted columns {BeachX}-{SeaX - 1} Sand, {SeaX}-{DeepX - 1} " +
                  $"WaterOceanShallow and {DeepX}-{map.Size.x - 1} WaterOceanDeep, cleared fog and the reef grid, and in each depth (x {string.Join(", ", RowX)}) " +
                  $"marked a 3x5 reef block, three artificial reefs at stages 0, 1 and 2 on bare floor (row z {RowZ}) and a 3x5 brown kelp block"); // not translated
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

    // Each depth's row at normal zoom and at the closest zoom.
    private IEnumerable<Wait> Round(string key, List<string> taken)
    {
        float normal = Screen.height / (2f * NormalPxPerCell);
        float close = Find.CameraDriver.config.sizeRange.min;
        foreach (int x0 in RowX)
        {
            string depth = x0 < DeepX ? "shallow" : "deep"; // not translated
            var centre = new Vector3(x0 + 6.5f, 0f, RowZ + 0.5f);
            foreach (var w in Shoot($"{key}-{depth}-normal", centre, normal, taken)) yield return w;
            foreach (var w in Shoot($"{key}-{depth}-close", centre, close, taken)) yield return w;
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
        line.Append($"{{\"name\": \"{name}\", \"screen\": [{Screen.width}, {Screen.height}], \"pxPerCell\": {F(ppc)}, \"buildings\": [");
        line.Append(string.Join(", ", placed.Select(p => $"{{\"label\": \"{p.label}\", \"rect\": {Rect(p.thing.OccupiedRect())}}}")));
        line.Append("]}\n");
        File.AppendAllText(Path.Combine(dir, "reef-look.jsonl"), line.ToString()); // not translated
        string path = Path.Combine(dir, "reef-look-" + name + ".png"); // not translated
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
