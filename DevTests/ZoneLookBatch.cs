using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;

namespace Spearfishing.DevTests;

// Ticket 48: stills of two neighbouring spearfishing zones over ocean, first in vanilla's fishing zone colours (before) and
// then in the mod's own blues (after), for the user's approval. Not a gameplay test and not in run-all: the case passes when
// both stills were taken, and it records each zone's colour so the evidence shows which build the game loaded.
//
// Setup: one cleared area, the west columns Sand, then WaterOceanShallow in the south half and WaterOceanDeep in the north,
// so each zone spans both. Midday, clear, zones shown, camera size 12 (a closer camera hides the overlay's extent).
public sealed class ZoneLookBatch : Batch
{
    private const int Width = 40, Height = 22, Land = 4, ZoneFrom = 8, ZoneWidth = 12, ZoneMargin = 3;
    private const float CameraSize = 12f;

    public override string Id => "spearfishing-zone-look"; // not translated
    public override bool IsShowcase => true;
    public override int MapSize => 100;
    public override TimeSpan WallLimit => TimeSpan.FromMinutes(5);
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.zone-look-overlay", Levels.Diagnostic),
    };

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        Kit.RemoveStartingColonists(ctx);
        string dir = MapScreenshot.RunDir();
        var area = Kit.Area(ctx, Width, Height);
        foreach (var c in area.Cells)
            map.terrainGrid.SetTerrain(c, c.x - area.minX < Land ? TerrainDefOf.Sand
                : c.z - area.minZ < Height / 2 ? TerrainDefOf.WaterOceanShallow : TerrainDefOf.WaterOceanDeep);
        ctx.Setup($"Developer painted {area}: Sand in the west {Land} columns, WaterOceanShallow in the south half and WaterOceanDeep in the north"); // not translated
        var west = new CellRect(area.minX + ZoneFrom, area.minZ + ZoneMargin, ZoneWidth, Height - 2 * ZoneMargin);
        var east = new CellRect(west.maxX + 1, west.minZ, ZoneWidth, west.Height);
        bool showZones = Find.PlaySettings.showZones;
        var zones = new List<Zone_Spearfishing>();
        var taken = new List<string>();
        var colours = new List<string>();
        try
        {
            Find.PlaySettings.showZones = true;
            Find.Selector.ClearSelection();
            Daylight(map);
            PromoCamera.Stop();
            Find.CameraDriver.SetRootPosAndSize(new Vector3((west.minX + east.maxX + 1) / 2f, 0f, west.CenterVector3.z), CameraSize);
            ctx.Setup($"Developer set midday and clear weather, showed zones and set the camera to size {CameraSize:0} over zones {west} and {east}"); // not translated

            foreach (bool vanilla in new[] { true, false })
            {
                foreach (var zone in zones) zone.Delete(playSound: false);
                zones.Clear();
                foreach (var rect in new[] { west, east })
                {
                    var zone = new Zone_Spearfishing(map.zoneManager);
                    // The material is built on first draw, so a colour set before any frame is the one drawn.
                    if (vanilla) zone.color = ZoneColorUtility.NextFishingZoneColor();
                    map.zoneManager.RegisterZone(zone);
                    foreach (var c in rect) zone.AddCell(c);
                    zones.Add(zone);
                }
                string name = vanilla ? "before-vanilla" : "after-blue"; // not translated
                colours.Add(name + ": " + string.Join(" / ", zones.Select(z => Rgba(z.color))));
                yield return Wait.Frames(30);
                string path = Path.Combine(dir, "zone-look-" + name + ".png"); // not translated
                ScreenCapture.CaptureScreenshot(path);
                long last = -1;
                int i = 0;
                for (; i < 600 && !Written(path, ref last); i++) yield return Wait.Frames(2);
                if (i < 600) taken.Add(name);
            }
            ctx.Begin("spearfishing.zone-look-overlay").Expect("stills", 2).Observe("stills", taken.Count)
                .Observe("names", string.Join(", ", taken)).Observe("colours", string.Join("; ", colours))
                .Check(taken.Count == 2, $"only {taken.Count} of 2 stills taken"); // not translated
        }
        finally
        {
            foreach (var zone in zones) zone.Delete(playSound: false);
            Find.PlaySettings.showZones = showZones;
            ctx.Setup("Developer deleted the scene's zones and put the zone overlay setting back"); // not translated
        }
    }

    private static string Rgba(Color c) => string.Format(CultureInfo.InvariantCulture, "({0:0.00}, {1:0.00}, {2:0.00}, {3:0.00})", c.r, c.g, c.b, c.a); // not translated

    private static void Daylight(Map map)
    {
        int dayTick = GenLocalDate.DayTick(map);
        const int Target = 11 * 2500;
        if (dayTick < 9 * 2500 || dayTick >= 15 * 2500)
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + (Target - dayTick + GenDate.TicksPerDay) % GenDate.TicksPerDay);
        map.weatherManager.curWeather = map.weatherManager.lastWeather = WeatherDefOf.Clear;
        map.weatherDecider.DisableRainFor(GenDate.TicksPerDay);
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
