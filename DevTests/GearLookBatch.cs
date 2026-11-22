using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Spearfishing.DevTests;

// Gear tiers look check: real in-game stills of the gear-tier items, and one clip of a shark encounter, for the user to approve
// or reject the look. Not a gameplay test and not in run-all: each case passes when its stills were taken. Run it recorded
// (--record) in one launch: the stills come from ScreenCapture (at 1x and 2x supersampling), the clip from build.mp4.
// Every still adds a line to gear-look.jsonl in the run folder with each subject's label and screen position (top-left pixel
// origin) and the pixels per cell, so captures can be cropped to their subjects without guessing.
//
// Setup: one cleared area, the west columns painted Sand and the east WaterOceanDeep. Waves' test temperature holds the water at
// 20 C; rest is held full and hypothermia cleared; midday and clear weather. Scenes run one after another and each removes its
// pawns and items: items on the sand beside the first-release item they upgrade; wetsuits on the five body types facing south,
// east and north; mask and snorkel or rebreather combinations on vanilla heads with hair; spearguns held by drafted pawns
// (south, east, aiming); a diver in the water with each head combination and a speargun (swimming out, face down at the
// surface, swimming home); and a shark encounter over deep ocean filmed at game pace, with its times in shark-marks.json.
public sealed class GearLookBatch : Batch
{
    private const int Width = 40, Height = 30, Land = 16;
    private const float WarmWater = 20f;
    private const int TripTicks = 15000;

    // "spearfishing-gear-look" takes everything; "spearfishing-gear-look-spearguns" retakes only the spearguns held on land.
    private readonly bool speargunsOnly;

    public GearLookBatch(bool speargunsOnly = false) => this.speargunsOnly = speargunsOnly;

    public override string Id => speargunsOnly ? "spearfishing-gear-look-spearguns" : "spearfishing-gear-look"; // not translated
    public override bool IsShowcase => true;
    public override int MapSize => 125;
    public override TimeSpan WallLimit => TimeSpan.FromMinutes(40);
    public override int SegmentCount => 1;
    public override IReadOnlyList<PlannedCase> Plan => speargunsOnly ? AllCases.Where(c => c.Id == "spearfishing.gear-look-spearguns-land").ToList() : AllCases; // not translated

    private static readonly PlannedCase[] AllCases =
    {
        new PlannedCase("spearfishing.gear-look-ground", Levels.Diagnostic),
        new PlannedCase("spearfishing.gear-look-wetsuits", Levels.Diagnostic),
        new PlannedCase("spearfishing.gear-look-heads", Levels.Diagnostic),
        new PlannedCase("spearfishing.gear-look-spearguns-land", Levels.Diagnostic),
        new PlannedCase("spearfishing.gear-look-water-dry-snorkel", Levels.Diagnostic),
        new PlannedCase("spearfishing.gear-look-water-rebreather", Levels.Diagnostic),
        new PlannedCase("spearfishing.gear-look-shark", Levels.Diagnostic),
    };

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated
    private static readonly AccessTools.FieldRef<JobDriver_DiveTrip, int> Stringer = AccessTools.FieldRefAccess<JobDriver_DiveTrip, int>("stringer"); // not translated

    private static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    private static ThingDef D(string name) => Kit.Def("Spearfishing_" + name); // not translated

    private string dir;
    private CellRect area;
    private readonly List<Thing> scene = new();

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        var map = ctx.Map;
        if (TestTemperature == null)
        {
            Kit.SkipRemaining(ctx, this, "Waves' Swimming.TestTemperature was not found", CoverageReasons.Blocked); // not translated
            yield break;
        }
        Kit.RemoveStartingColonists(ctx);
        dir = MapScreenshot.RunDir();
        area = Kit.Area(ctx, Width, Height);
        foreach (var c in area.Cells)
            map.terrainGrid.SetTerrain(c, c.x - area.minX < Land ? TerrainDefOf.Sand : TerrainDefOf.WaterOceanDeep);
        ctx.Setup($"Developer painted {area} Sand in the west {Land} columns and WaterOceanDeep in the rest"); // not translated
        var harmony = new Harmony(Harness.Settings.HarmonyId + ".gear-look"); // not translated
        bool showZones = Find.PlaySettings.showZones;
        try
        {
            Find.PlaySettings.showZones = false;
            TestTemperature.SetValue(null, WarmWater);
            harmony.Patch(AccessTools.Method(typeof(Map), nameof(Map.MapUpdate)),
                prefix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Prefix)),
                postfix: new HarmonyMethod(typeof(RealTimeDraw), nameof(RealTimeDraw.Postfix)));
            Daylight(ctx);
            ctx.Setup($"Developer set Waves' test temperature to {WarmWater:0.#} C and drew the map at normal speed"); // not translated
            // Waves builds its shore field when the map is drawn.
            yield return Wait.Frames(30);
            if (RunRecording.Enabled)
            {
                RunRecording.Ready();
                yield return Wait.Recorder();
            }
            if (speargunsOnly)
            {
                foreach (var w in SpeargunsOnLand(ctx)) yield return w;
                yield break;
            }
            foreach (var w in Ground(ctx)) yield return w;
            foreach (var w in Wetsuits(ctx)) yield return w;
            foreach (var w in Heads(ctx)) yield return w;
            foreach (var w in SpeargunsOnLand(ctx)) yield return w;
            foreach (var w in Water(ctx, "spearfishing.gear-look-water-dry-snorkel", "water-dry-snorkel", D("BandSpeargun"), // not translated
                         D("LowVolumeMask"), D("DrySnorkel"), D("NeopreneWetsuit"), D("PlasticFins"), D("FoamBuoy"))) yield return w;
            foreach (var w in Water(ctx, "spearfishing.gear-look-water-rebreather", "water-rebreather", D("PneumaticSpeargun"), // not translated
                         D("LowVolumeMask"), D("Rebreather"), D("ThermalWetsuit"), D("LongCarbonFins"))) yield return w;
            foreach (var w in Shark(ctx)) yield return w;
        }
        finally
        {
            Clear();
            SharkBatch.Active = false;
            SharkEncounter.ForcedChance = 0f;
            DiveVisuals.FrameHook = null;
            DiveVisuals.SwimSpearDrawnHook = null;
            PromoCamera.Stop();
            harmony.UnpatchAll(harmony.Id);
            TestTemperature.SetValue(null, null);
            Find.PlaySettings.showZones = showZones;
            ctx.Setup("Developer cleared the scene, the shark chance, hooks and Waves' test temperature"); // not translated
        }
    }

    private static void Daylight(BatchContext ctx)
    {
        var map = ctx.Map;
        int dayTick = GenLocalDate.DayTick(map);
        const int Target = 11 * 2500;
        if (dayTick < 9 * 2500 || dayTick >= 15 * 2500)
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + (Target - dayTick + GenDate.TicksPerDay) % GenDate.TicksPerDay);
        map.weatherManager.curWeather = map.weatherManager.lastWeather = WeatherDefOf.Clear;
        map.weatherDecider.DisableRainFor(GenDate.TicksPerDay);
        ctx.Setup($"Developer set the hour to {GenLocalDate.HourOfDay(map)} (11:00 if outside 09-15) and the weather to clear"); // not translated
    }

    private void Clear()
    {
        foreach (var t in scene.Where(t => !t.Destroyed)) t.Destroy();
        scene.Clear();
        foreach (var z in Find.CurrentMap?.zoneManager.AllZones.OfType<Zone_Spearfishing>().ToList() ?? new List<Zone_Spearfishing>()) z.Delete();
    }

    private IntVec3 Cell(int col, int row) => new(area.minX + col, 0, area.minZ + row);

    // ---- Captures ---------------------------------------------------------------------------------------------------------

    private static bool Written(string path, ref long last)
    {
        if (!File.Exists(path)) return false;
        long len = new FileInfo(path).Length;
        bool stable = len > 0 && len == last;
        last = len;
        return stable;
    }

    // Takes one still at 1x and at 2x supersampling and logs each subject's screen position. Done only between ticks, so the
    // pose holds while the frames draw.
    private IEnumerable<Wait> Shoot(string name, IEnumerable<(string label, Vector3 pos)> subjects, List<string> taken, string note = "")
    {
        yield return Wait.Frames(8);
        var cam = Find.Camera;
        float ppc = Screen.height / (2f * cam.orthographicSize);
        var line = new StringBuilder();
        string F(float f) => f.ToString("0.0", CultureInfo.InvariantCulture);
        line.Append($"{{\"name\": \"{name}\", \"screen\": [{Screen.width}, {Screen.height}], \"pxPerCell\": {F(ppc)}, \"tick\": {Find.TickManager.TicksGame}, \"note\": \"{note}\", \"subjects\": [");
        line.Append(string.Join(", ", subjects.Select(s =>
        {
            var p = cam.WorldToScreenPoint(s.pos);
            return $"{{\"label\": \"{s.label}\", \"x\": {F(p.x)}, \"y\": {F(Screen.height - p.y)}}}";
        })));
        line.Append("]}\n");
        File.AppendAllText(Path.Combine(dir, "gear-look.jsonl"), line.ToString());
        bool ok = true;
        foreach (int super in new[] { 1, 2 })
        {
            string path = Path.Combine(dir, name + (super > 1 ? "@2x" : "") + ".png");
            ScreenCapture.CaptureScreenshot(path, super);
            long last = -1;
            int i = 0;
            for (; i < 600 && !Written(path, ref last); i++) yield return Wait.Frames(2);
            ok &= i < 600;
        }
        if (ok) taken.Add(name);
    }

    private static void Finish(BatchContext ctx, string id, List<string> taken, int expected, string extra = null)
    {
        var scope = ctx.Begin(id).Expect("stills", expected).Observe("stills", taken.Count).Observe("names", string.Join(", ", taken));
        if (extra != null) scope.Observe("notes", extra);
        scope.Check(taken.Count >= expected, $"only {taken.Count} of {expected} stills taken"); // not translated
    }

    private static Vector3 Centre(IEnumerable<Thing> things)
    {
        var list = things.ToList();
        return new Vector3(list.Average(t => t.DrawPos.x), 0f, list.Average(t => t.DrawPos.z));
    }

    private static void Frame(IEnumerable<Thing> things)
    {
        var c = Centre(things);
        PromoCamera.Fit(new CellRect((int)c.x, (int)c.z, 1, 1), 0f);
    }

    // ---- Scenes -----------------------------------------------------------------------------------------------------------

    private static Thing Make(ThingDef def)
    {
        var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
        thing.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        return thing;
    }

    // 1. Each tier row on sand, first-release item first.
    private IEnumerable<Wait> Ground(BatchContext ctx)
    {
        var map = ctx.Map;
        var rows = new[]
        {
            new[] { "WoodenFins", "PlasticFins", "LongCarbonFins" },
            new[] { "GlassMask", "LowVolumeMask" },
            new[] { "Snorkel", "DrySnorkel", "Rebreather" },
            new[] { "BasicWetsuit", "NeopreneWetsuit", "ThermalWetsuit" },
            new[] { "WoodenBuoy", "FoamBuoy" },
            new[] { "SteelPoleSpear", "BandSpeargun", "PneumaticSpeargun" },
        };
        var placed = new List<(string, Thing)>();
        for (int r = 0; r < rows.Length; r++)
            for (int i = 0; i < rows[r].Length; i++)
            {
                var thing = GenSpawn.Spawn(Make(D(rows[r][i])), Cell(4 + 3 * i, 23 - 3 * r), map);
                scene.Add(thing);
                placed.Add((rows[r][i], thing));
            }
        ctx.Setup($"Developer dropped {placed.Count} items on the sand in tier rows: {string.Join("; ", rows.Select(r => string.Join(", ", r)))}"); // not translated
        Frame(placed.Select(p => p.Item2));
        var taken = new List<string>();
        foreach (var w in Shoot("ground", placed.Select(p => (p.Item1, p.Item2.DrawPos)), taken)) yield return w;
        Finish(ctx, "spearfishing.gear-look-ground", taken, 1);
        Clear();
    }

    private static HairDef Hair(Gender gender, int pick)
    {
        var all = DefDatabase<HairDef>.AllDefsListForReading.Where(h => h != HairDefOf.Bald && !h.defName.Contains("Bald") &&
            (h.styleGender == StyleGender.Any || (gender == Gender.Female ? h.styleGender is StyleGender.Female or StyleGender.FemaleUsually
                : h.styleGender is StyleGender.Male or StyleGender.MaleUsually))).OrderBy(h => h.defName).ToList();
        return all[pick % all.Count];
    }

    // A colonist with a vanilla head and hair, stripped of generated apparel and equipment.
    private Pawn Person(BatchContext ctx, IntVec3 cell, Gender gender, BodyTypeDef body, int hair, bool beard = false)
    {
        var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true,
            canGeneratePawnRelations: false, mustBeCapableOfViolence: true, allowAddictions: false, fixedGender: gender));
        Dress(pawn, body, hair, beard);
        GenSpawn.Spawn(pawn, cell, ctx.Map);
        pawn.Drawer.renderer.SetAllGraphicsDirty();
        scene.Add(pawn);
        return pawn;
    }

    private static void Dress(Pawn pawn, BodyTypeDef body, int hair, bool beard)
    {
        pawn.apparel.DestroyAll();
        pawn.equipment.DestroyAllEquipment();
        pawn.inventory.DestroyAll();
        if (body != null) pawn.story.bodyType = body;
        pawn.story.hairDef = Hair(pawn.gender, hair);
        if (pawn.style != null)
            pawn.style.beardDef = beard ? DefDatabase<BeardDef>.AllDefsListForReading.Where(b => b != BeardDefOf.NoBeard).OrderBy(b => b.defName).First() : BeardDefOf.NoBeard;
    }

    private static void Wear(Pawn pawn, params ThingDef[] gear)
    {
        foreach (var def in gear) pawn.apparel.Wear((Apparel)Make(def), dropReplacedApparel: false);
    }

    private static string Worn(Pawn pawn) => string.Join("+", pawn.apparel.WornApparel.Select(a => a.def.defName.Replace("Spearfishing_", ""))); // not translated

    private static readonly Rot4[] Facings = { Rot4.South, Rot4.East, Rot4.North };

    private IEnumerable<Wait> Facing(string name, List<(string label, Pawn pawn)> pawns, List<string> taken)
    {
        Frame(pawns.Select(p => (Thing)p.pawn));
        foreach (var rot in Facings)
        {
            foreach (var (_, p) in pawns) p.Rotation = rot;
            string facing = rot.ToStringHuman().ToLowerInvariant();
            foreach (var w in Shoot($"{name}-{facing}", pawns.Select(p => (p.label, p.pawn.DrawPos)), taken,
                         "rotations " + string.Join("/", pawns.Select(p => p.pawn.Rotation.ToStringHuman()).Distinct()))) yield return w;
        }
    }

    // 2a. The three wetsuit tiers on the five body types, no other apparel.
    private IEnumerable<Wait> Wetsuits(BatchContext ctx)
    {
        var bodies = new[] { (Gender.Male, BodyTypeDefOf.Male), (Gender.Female, BodyTypeDefOf.Female), (Gender.Male, BodyTypeDefOf.Thin),
            (Gender.Male, BodyTypeDefOf.Hulk), (Gender.Female, BodyTypeDefOf.Fat) };
        var suits = new[] { "BasicWetsuit", "NeopreneWetsuit", "ThermalWetsuit" };
        var pawns = new List<(string, Pawn)>();
        for (int s = 0; s < suits.Length; s++)
            for (int b = 0; b < bodies.Length; b++)
            {
                var p = Person(ctx, Cell(2 + 3 * b, 22 - 4 * s), bodies[b].Item1, bodies[b].Item2, b);
                Wear(p, D(suits[s]));
                pawns.Add(($"{suits[s]}|{bodies[b].Item2.defName}", p));
            }
        ctx.Setup($"Developer spawned {pawns.Count} colonists (basic, neoprene and thermal wetsuit rows on Male, Female, Thin, Hulk, Fat), nothing else worn"); // not translated
        var taken = new List<string>();
        foreach (var w in Facing("wetsuits", pawns, taken)) yield return w;
        Finish(ctx, "spearfishing.gear-look-wetsuits", taken, 3);
        Clear();
    }

    // 2b. Head combinations on three heads each (a woman, a bearded man, a clean-shaven man), in a shirt and trousers.
    private IEnumerable<Wait> Heads(BatchContext ctx)
    {
        var combos = new[]
        {
            ("GlassMask+Snorkel", new[] { "GlassMask", "Snorkel" }),
            ("LowVolumeMask+DrySnorkel", new[] { "LowVolumeMask", "DrySnorkel" }),
            ("LowVolumeMask+Rebreather", new[] { "LowVolumeMask", "Rebreather" }),
            ("GlassMask+Rebreather", new[] { "GlassMask", "Rebreather" }),
        };
        var heads = new[] { ("woman", Gender.Female, false), ("bearded man", Gender.Male, true), ("man", Gender.Male, false) };
        var pawns = new List<(string, Pawn)>();
        var problems = new List<string>();
        for (int c = 0; c < combos.Length; c++)
            for (int h = 0; h < heads.Length; h++)
            {
                var p = Person(ctx, Cell(3 + 4 * h, 23 - 4 * c), heads[h].Item2, null, 3 + 2 * h + c, heads[h].Item3);
                Wear(p, Kit.Def("Apparel_BasicShirt"), Kit.Def("Apparel_Pants")); // not translated
                Wear(p, combos[c].Item2.Select(D).ToArray());
                foreach (var g in combos[c].Item2)
                    if (!p.apparel.WornApparel.Any(a => a.def == D(g))) problems.Add($"{combos[c].Item1} on the {heads[h].Item1}: {g} not worn ({Worn(p)})"); // not translated
                pawns.Add(($"{combos[c].Item1}|{heads[h].Item1}", p));
            }
        ctx.Setup($"Developer spawned {pawns.Count} colonists in shirt and trousers with the head combinations " + string.Join(", ", combos.Select(c => c.Item1)) +
                  (problems.Count > 0 ? "; NOT WORN: " + string.Join("; ", problems) : "")); // not translated
        var taken = new List<string>();
        foreach (var w in Facing("heads", pawns, taken)) yield return w;
        Finish(ctx, "spearfishing.gear-look-heads", taken, 3, problems.Count > 0 ? string.Join("; ", problems) : null);
        Clear();
    }

    // 4a. Each dive weapon held by a drafted pawn: south and east, then the spearguns aiming at a wall.
    private IEnumerable<Wait> SpeargunsOnLand(BatchContext ctx)
    {
        var map = ctx.Map;
        var guns = new[] { "SteelPoleSpear", "BandSpeargun", "PneumaticSpeargun" };
        var pawns = new List<(string, Pawn)>();
        for (int i = 0; i < guns.Length; i++)
        {
            var p = Person(ctx, Cell(3, 22 - 6 * i), Gender.Male, BodyTypeDefOf.Male, 5 + i);
            Wear(p, Kit.Def("Apparel_BasicShirt"), Kit.Def("Apparel_Pants")); // not translated
            p.equipment.AddEquipment((ThingWithComps)Make(D(guns[i])));
            p.drafter.Drafted = true;
            pawns.Add((guns[i], p));
        }
        ctx.Setup("Developer spawned three drafted colonists holding the steel-tipped pole spear, the band speargun and the pneumatic speargun"); // not translated
        // A few ticks let the drafted job start and the carried weapon be drawn; without them the first run drew no weapon.
        yield return Wait.Ticks(10);
        var taken = new List<string>();
        Frame(pawns.Select(p => (Thing)p.Item2));
        foreach (var rot in new[] { Rot4.South, Rot4.East })
        {
            // A drafted pawn turned only between ticks was still drawn facing south (two runs), so east is taken while each
            // pawn walks east, a few ticks into an ordered move.
            if (rot == Rot4.East)
            {
                foreach (var (_, p) in pawns) p.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, p.Position + new IntVec3(5, 0, 0)));
                yield return Wait.Until(() => pawns.All(x => x.Item2.pather.Moving && x.Item2.Rotation == Rot4.East &&
                    x.Item2.Position != x.Item2.pather.Destination.Cell), 120);
            }
            else foreach (var (_, p) in pawns) p.Rotation = rot;
            foreach (var w in Shoot("spearguns-" + rot.ToStringHuman().ToLowerInvariant(), pawns.Select(p => (p.Item1, p.Item2.DrawPos)), taken,
                         "rotations " + string.Join("/", pawns.Select(p => p.Item2.Rotation.ToStringHuman()).Distinct()) +
                         ", job " + string.Join("/", pawns.Select(p => p.Item2.CurJobDef?.defName ?? "none").Distinct()))) yield return w; // not translated
        }
        var notes = new List<string>();
        foreach (var (gun, p) in pawns.Where(x => x.Item1 != "SteelPoleSpear"))
        {
            var wall = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), p.Position + new IntVec3(4, 0, 2), map);
            scene.Add(wall);
            p.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.AttackStatic, wall));
            var aim = Wait.Until(() => p.stances.curStance is Stance_Warmup, 600);
            yield return aim;
            notes.Add($"{gun} warmup {(aim.TimedOut ? "NOT reached" : "reached")} facing {p.Rotation.ToStringHuman()}"); // not translated
            PromoCamera.Fit(new CellRect(p.Position.x + 2, p.Position.z + 1, 1, 1), 0f);
            foreach (var w in Shoot("aiming-" + gun, new[] { (gun, p.DrawPos) }, taken, aim.TimedOut ? "no warmup" : "warmup")) yield return w; // not translated
            p.jobs.EndCurrentJob(JobCondition.InterruptForced);
            p.drafter.Drafted = false;
        }
        ctx.Setup("Aim: " + string.Join("; ", notes)); // not translated
        Finish(ctx, "spearfishing.gear-look-spearguns-land", taken, 4, string.Join("; ", notes));
        Clear();
    }

    private static Action HoldRestedAndWarm(Pawn pawn) => () =>
    {
        if (pawn.needs?.rest != null) pawn.needs.rest.CurLevel = 1f;
        var chill = pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia);
        if (chill != null) pawn.health.RemoveHediff(chill);
    };

    private Pawn Diver(BatchContext ctx, IntVec3 cell, SkillDef skill, ThingDef weapon, ThingDef[] gear, int hair)
    {
        var diver = Kit.Worker(ctx, cell, SpearfishingDefOf.Spearfishing, skill);
        Dress(diver, null, hair, false);
        diver.equipment.AddEquipment((ThingWithComps)Make(weapon));
        Wear(diver, gear);
        diver.Drawer.renderer.SetAllGraphicsDirty();
        scene.Add(diver);
        ctx.Setup($"Developer dressed {diver.LabelShort} in {Worn(diver)} with a {weapon.defName}"); // not translated
        return diver;
    }

    private Zone_Spearfishing Zone(BatchContext ctx, int fromCol, int toCol)
    {
        var cells = area.Cells.Where(c => c.x - area.minX >= fromCol && c.x - area.minX <= toCol && Math.Abs(c.z - area.minZ - Height / 2) <= 4).ToList();
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(cells);
        Find.Selector.ClearSelection();
        Find.DesignatorManager.Deselect();
        return ctx.Map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
    }

    // 3 and 4b. One diver's trip: stills swimming out (face up and face down), face down at the surface after a dive (and a
    // look-up if one comes), then a full stringer turns them home and swimming home is taken. Each still is taken between
    // ticks, so the look holds.
    private IEnumerable<Wait> Water(BatchContext ctx, string id, string name, ThingDef weapon, params ThingDef[] gear)
    {
        var map = ctx.Map;
        var diver = Diver(ctx, Cell(Land - 3, Height / 2), SkillDefOf.Shooting, weapon, gear, name.Length);
        var zone = Zone(ctx, Land + 6, Land + 11);
        var taken = new List<string>();
        if (zone == null)
        {
            Finish(ctx, id, taken, 5, "no zone");
            Clear();
            yield break;
        }
        int spearFrame = -1;
        DiveVisuals.SwimSpearDrawnHook = (p, _, _) => { if (p == diver) spearFrame = Time.frameCount; };
        var hold = HoldRestedAndWarm(diver);
        int dives = 0, surfacedAt = -1, homeAt = -1;
        bool wasUnder = false, sentHome = false;
        var want = new HashSet<string> { "swim-out-faceup", "swim-out-facedown", "surface-facedown", "swim-home-faceup", "swim-home-facedown" };
        var notes = new List<string>();
        int start = Find.TickManager.TicksGame;
        PromoCamera.Follow(diver, close: true);
        while (Find.TickManager.TicksGame - start < TripTicks)
        {
            yield return Wait.Ticks(3, hold);
            yield return Wait.Frames(1);
            var d = diver.jobs.curDriver as JobDriver_DiveTrip;
            if (d != null)
            {
                if (d.Submerged && !wasUnder) dives++;
                if (!d.Submerged && wasUnder) surfacedAt = Find.TickManager.TicksGame;
                wasUnder = d.Submerged;
            }
            if (sentHome && homeAt < 0 && d is { HeadingHome: true }) homeAt = Find.TickManager.TicksGame;
            if (sentHome && (d == null || SpearfishingUtility.IsDryLand(map, diver.Position)) && homeAt >= 0) break;
            if (d == null || d.Submerged || !diver.Swimming) continue;
            var look = DiveVisuals.LookOf(diver);
            string face = look == DiveVisuals.Look.FaceDown ? "facedown" : "faceup";
            string shot = null;
            if (d.HeadingHome) shot = "swim-home-" + face;
            else if (dives == 0 && !d.AtDiveSpot) shot = "swim-out-" + face;
            else if (dives > 0 && d.AtDiveSpot && Find.TickManager.TicksGame - surfacedAt > 30) shot = look == DiveVisuals.Look.FaceDown ? "surface-facedown" : "surface-lookup";
            if (shot != null && !taken.Contains($"{name}-{shot}"))
            {
                PromoCamera.Follow(diver, close: true);
                foreach (var w in Shoot($"{name}-{shot}", new[] { (name, diver.DrawPos) }, taken)) yield return w;
                notes.Add($"{shot}: swim spear drawn {(spearFrame >= Time.frameCount - 3 ? "yes" : "NO")}, heading {DiveVisuals.FaceDownHeadingOf(diver):0}"); // not translated
            }
            // Home once face down at the surface was taken and a look-up was seen or 1500 ticks passed.
            if (!sentHome && taken.Contains($"{name}-surface-facedown") &&
                (taken.Contains($"{name}-surface-lookup") || Find.TickManager.TicksGame - surfacedAt > 1500))
            {
                Stringer(d) = SpearfishingUtility.StringerCapacity(diver);
                sentHome = true;
                ctx.Setup($"Developer filled {diver.LabelShort}'s stringer ({d.FishOnStringer}) to send them home"); // not translated
            }
            if (want.All(s => taken.Contains($"{name}-{s}"))) break;
        }
        DiveVisuals.SwimSpearDrawnHook = null;
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        ctx.Setup($"{name}: {dives} dive(s); " + string.Join("; ", notes)); // not translated
        Finish(ctx, id, want.Where(s => taken.Contains($"{name}-{s}")).ToList(), want.Count, string.Join("; ", notes));
        Clear();
    }

    // 5. A forced shark encounter over deep ocean, filmed at game pace when recorded: fast until the diver swims, then at 1x
    // until the bite ripple has been drawn and the shark gone for a few seconds. Writes the QPC times to shark-marks.json.
    private IEnumerable<Wait> Shark(BatchContext ctx)
    {
        var map = ctx.Map;
        Daylight(ctx);
        var diver = Diver(ctx, Cell(Land - 3, Height / 2), SkillDefOf.Melee, DiveGearDefOf.Spearfishing_SteelPoleSpear,
            new[] { D("LowVolumeMask"), D("DrySnorkel"), D("NeopreneWetsuit"), D("PlasticFins") }, 7);
        var zone = Zone(ctx, Land + 9, Land + 14);
        var marks = new List<(string name, double t)>();
        void Mark(string n) { if (marks.All(m => m.name != n)) marks.Add((n, Now())); }
        var taken = new List<string>();
        if (zone == null)
        {
            Finish(ctx, "spearfishing.gear-look-shark", taken, 1, "no zone");
            yield break;
        }
        SharkBatch.Active = true;
        SharkEncounter.ForcedChance = 1f;
        ctx.Setup("Developer forced the shark chance to 100%"); // not translated
        int shadows0 = DiveVisuals.SharkShadowsDrawn, ripples0 = DiveVisuals.SharkBiteRipplesDrawn, bites0 = SharkEncounter.Bites, drivenOff0 = SharkEncounter.DrivenOff;
        int lastShadows = shadows0;
        double lastShadowAt = 0;
        DiveVisuals.FrameHook = m =>
        {
            if (DiveVisuals.SharkShadowsDrawn != lastShadows) { lastShadows = DiveVisuals.SharkShadowsDrawn; lastShadowAt = Now(); Mark("shark-first"); }
            if (DiveVisuals.SharkBiteRipplesDrawn != ripples0) Mark("ripple");
        };
        var hold = HoldRestedAndWarm(diver);
        PromoCamera.Follow(diver, close: true);
        var swim = Wait.Until(() => diver.Swimming, 4000, hold);
        yield return swim;
        Mark("clip-start");
        double started = Now();
        while (Now() - started < 90)
        {
            yield return GamePace.Watch(0.25, () =>
            {
                hold();
                if (SharkEncounter.Bites != bites0) Mark("bite");
                if (SharkEncounter.DrivenOff != drivenOff0) Mark("driven-off");
            });
            if (lastShadowAt > 0 && Now() - lastShadowAt > 4 && marks.Any(m => m.name == "ripple")) break;
            if (diver.jobs.curDriver is not JobDriver_DiveTrip && marks.Any(m => m.name == "shark-first") && Now() - lastShadowAt > 4) break;
        }
        Mark("shark-last");
        marks.RemoveAll(m => m.name == "shark-last");
        marks.Add(("shark-last", lastShadowAt));
        Mark("clip-end");
        DiveVisuals.FrameHook = null;
        SharkEncounter.ForcedChance = 0f;
        SharkBatch.Active = false;
        string F(double d) => d.ToString("0.000", CultureInfo.InvariantCulture);
        File.WriteAllText(Path.Combine(dir, "shark-marks.json"), "{\"clock\": \"QPC seconds\", \"recording\": " + (GamePace.Recording ? "true" : "false") +
            ", \"marks\": {" + string.Join(", ", marks.Select(m => $"\"{m.name}\": {F(m.t)}")) + "}}\n");
        if (marks.Any(m => m.name == "ripple")) taken.Add("clip");
        Finish(ctx, "spearfishing.gear-look-shark", taken, 1, $"shadows {DiveVisuals.SharkShadowsDrawn - shadows0}, ripples {DiveVisuals.SharkBiteRipplesDrawn - ripples0}, " +
            $"bites {SharkEncounter.Bites - bites0}, marks {string.Join(", ", marks.Select(m => m.name))}"); // not translated
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
        Clear();
    }
}
