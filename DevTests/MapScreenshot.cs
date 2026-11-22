using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RimWorldDevTests;
using UnityEngine;
using Verse;

namespace Spearfishing.DevTests;

// Ends a batch with one screenshot of its test map, so a run shows at a glance that the map was drawn (after a test window
// left open on a black-looking map was mistaken for a broken game). Wraps the batch rather than editing each one.
//
// Ticket 39: only in the seam tier. A run-all takes it for every batch, and a batch outside run-all (the compat batches under
// their own --mods, the promo and look batches) always does; a run-all batch run on its own in the ticket tier skips it,
// about half a second a batch. The runner calls Prepare before it reads the plan, and the session is reused between
// requests, so the flag is set either way on every request.
public sealed class MapScreenshot : Batch
{
    private readonly Batch inner;
    private bool capture = true;

    public MapScreenshot(Batch inner) => this.inner = inner;

    private string CaseId => inner.Id + ".map-screenshot"; // not translated

    public override string Id => inner.Id;
    public override int MapSize => inner.MapSize;
    public override bool Diagnostic => inner.Diagnostic;
    public override TimeSpan WallLimit => inner.WallLimit;
    public override bool IsShowcase => inner.IsShowcase;
    public override string Prepare(RunRequest request)
    {
        capture = request.Batch == TestRunner.RunAll || !Harness.Settings.RunAll.Contains(inner.Id);
        return inner.Prepare(request);
    }
    public override void Archive(RunRequest request, string dir) => inner.Archive(request, dir);
    public override IReadOnlyList<PlannedCase> Plan => capture ? inner.Plan.Append(new PlannedCase(CaseId, Levels.Diagnostic)).ToList() : inner.Plan;
    public override int SegmentCount => inner.SegmentCount + (capture ? 1 : 0);

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx) =>
        index < inner.SegmentCount ? inner.Segment(index, ctx) : Capture(ctx);

    private IEnumerable<Wait> Capture(BatchContext ctx)
    {
        var shot = ctx.Begin(CaseId);
        Map map = ctx.Map;
        if (map == null)
        {
            shot.SetupFailed("no current map"); // not translated
            yield break;
        }
        IntVec3 focus = Focus(map);
        Find.CameraDriver.JumpToCurrentMapLoc(focus);
        yield return Wait.Frames(30);
        string path = Path.Combine(RunDir(), inner.Id + ".png");
        ScreenCapture.CaptureScreenshot(path);
        // The PNG is encoded and written a variable number of frames later; a fixed 10 frames sometimes checked too early.
        for (int i = 0; i < 300 && !Written(path); i++) yield return Wait.Frames(1);
        ctx.Setup($"Screenshot {path}, centred on {focus}"); // not translated
        shot.Check(Written(path), "not written: " + path); // not translated
    }

    private static bool Written(string path) => File.Exists(path) && new FileInfo(path).Length > 0;

    // A pawn in the water if there is one, else any colonist, else the water nearest the map centre, else the centre.
    private static IntVec3 Focus(Map map)
    {
        var pawns = map.mapPawns.AllPawnsSpawned.Where(p => p.RaceProps.Humanlike).ToList();
        Pawn swimmer = pawns.FirstOrDefault(p => p.Position.GetTerrain(map).IsWater);
        if (swimmer != null) return swimmer.Position;
        if (pawns.Count > 0) return pawns[0].Position;
        IntVec3 centre = map.Center;
        // GenRadial logs "Not enough squares" at its full pattern radius (79.8), so stay a cell inside it.
        foreach (IntVec3 c in GenRadial.RadialCellsAround(centre, Mathf.Min(GenRadial.MaxRadialPatternRadius - 1f, map.Size.x / 2f), true))
            if (c.InBounds(map) && c.GetTerrain(map).IsWater) return c;
        return centre;
    }

    // The active run's evidence folder (the runner writes it to active.txt), or the evidence root.
    internal static string RunDir()
    {
        string pointer = Path.Combine(TestRunner.EvidenceRoot, "active.txt");
        string dir = File.Exists(pointer) ? File.ReadAllText(pointer).Trim() : null;
        return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? dir : TestRunner.EvidenceRoot;
    }
}
