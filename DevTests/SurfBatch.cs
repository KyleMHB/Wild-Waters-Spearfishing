using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorldDevTests;
using UnityEngine;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: soft surf ticket 01, spec .scratch/soft-surf stories 1-11, 19 and 22. Soft surf is on by default;
// unticked, Waves' surf is exactly as it ships and soft surf's four layers build nothing. Ticked, Waves' veil, lace and rollers
// take a blank texture and the four layers have meshes; unticked, Waves' materials get back the very textures they had and
// the layers are empty again. Both take effect at once in a running game. The debug action's session override applies or
// removes it without changing the saved setting. Ticket 02, stories 12-15: on an untested Waves version a saved "on" is not
// applied and the row shows it unticked with the version and an "untested" note; ticking it records that version and applies
// soft surf, and the next Waves version asks again; a tested version applies it with no opt-in. A diver still dives at the
// coast with soft surf on. Ticket 03, stories 17-20 and 24: an exception in a soft surf draw, or Waves replacing one of the
// materials soft surf hid, turns soft surf off for the session: Waves' six materials get their shipped textures back, one
// warning naming soft surf is logged, the player sees one message, no error follows over the next frames, the saved setting
// stays on, soft surf does not come back by itself, its layers empty, and a diver still dives. Review fix 10: a game saved
// with soft surf on and loaded again in the same session keeps it applied, untripped, with its layers built.
//
// Setup: a second player home on a coastal tile with a 150x150 map from the game's own generator (as PromoBatch's surf shot),
// made the current map and removed at the end. The case turns the setting on and off through SoftSurf.Set, the call the
// settings row makes, and always turns it off again. Waves' six surf materials are read by reflection on WaveMaterials;
// a blank texture is the 1x1 one soft surf puts in their place.
public class SurfBatch : Batch
{
    private const int GeneratedSize = 150, ZoneRadius = 5;
    private const float WarmSea = 20f;
    private static readonly string[] WavesMaterials = { "Veil", "VeilTurned", "Lace", "LaceTurned", "Roller", "RollerTurned" }; // not translated
    private static readonly Type[] Layers =
        { typeof(SectionLayer_SurfVeil), typeof(SectionLayer_SurfFoam), typeof(SectionLayer_SurfRoller), typeof(SectionLayer_Swell) };

    public override string Id => "spearfishing-surf";
    public override int SegmentCount => 2;
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[]
    {
        new PlannedCase("spearfishing.surf-on-by-default", Levels.Mechanical),
        new PlannedCase("spearfishing.surf-on", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.surf-off-again", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.surf-session-override", Levels.Mechanical),
        new PlannedCase("spearfishing.surf-untested-not-applied", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.surf-untested-opt-in", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.surf-opt-in-one-version", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.surf-tested-version", Levels.Mechanical),
        new PlannedCase("spearfishing.surf-dive-works", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.surf-breaker-draw-error", Levels.PlayerWorkflow),
        new PlannedCase("spearfishing.surf-breaker-material-replaced", Levels.PlayerWorkflow),
        new PlannedCase(ReloadCase, Levels.PlayerWorkflow),
    };

    private const string ReloadCase = "spearfishing.surf-load-reapplies"; // not translated

    // The start of the bridge's one warning when the circuit breaker trips (WavesBridge.TripSoftSurf).
    private const string TripWarning = "[Spearfishing] Soft surf turned off"; // not translated

    private static System.Reflection.FieldInfo TestTemperature => AccessTools.Field("RimWorldWaves.Swimming:TestTemperature"); // not translated

    // Waves' surf materials and their current textures.
    private static List<(string name, Material material)> Materials() =>
        WavesMaterials.Select(n => (n, AccessTools.Field("RimWorldWaves.WaveMaterials:" + n)?.GetValue(null) as Material)).ToList(); // not translated

    private static bool Blank(Texture t) => t != null && t.width == 1 && t.height == 1;

    // How many sections of the map have a mesh in each soft surf layer.
    private static Dictionary<Type, int> Built(Map map)
    {
        var counts = Layers.ToDictionary(t => t, _ => 0);
        for (int z = 0; z < map.Size.z; z += 17)
            for (int x = 0; x < map.Size.x; x += 17)
            {
                var section = map.mapDrawer.SectionAt(new IntVec3(x, 0, z));
                foreach (var type in Layers)
                {
                    var layer = section?.GetLayer(type);
                    bool has = layer is SectionLayer_SurfFoam foam ? foam.HasMesh
                        : layer != null && layer.subMeshes.Any(s => s.finalized && s.mesh != null && s.mesh.vertexCount > 0);
                    if (has) counts[type]++;
                }
            }
        return counts;
    }

    private static string Describe(Dictionary<Type, int> built) => string.Join(", ", built.Select(kv => kv.Key.Name.Replace("SectionLayer_", "") + " " + kv.Value)); // not translated

    private static string Textures(List<(string name, Material material)> materials) =>
        string.Join(", ", materials.Select(m => m.name + " " + (m.material?.mainTexture == null ? "none" : Blank(m.material.mainTexture) ? "blank" : m.material.mainTexture.name)));

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        if (index == 1)
        {
            foreach (var w in Loaded(ctx)) yield return w;
            yield break;
        }
        var home = ctx.Map;
        var tile = CoastTile();
        if (!tile.Valid) throw new SetupException("no coastal tile for a new settlement in the seeded world"); // not translated
        var settlement = SettleUtility.AddNewHome(tile, Faction.OfPlayer);
        var map = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(GeneratedSize, 1, GeneratedSize), null);
        Current.Game.CurrentMap = map;
        CameraJumper.TryHideWorld();
        map.fogGrid.ClearAllFog();
        ctx.Setup($"Developer settled coastal tile {(int)tile} ({Find.WorldGrid[tile].PrimaryBiome.defName}), generated its {GeneratedSize}x{GeneratedSize} map, made it current and cleared its fog");
        var settings = SpearfishingMod.Settings;
        string optInAtStart = settings.softSurfOptInWavesVersion;
        // The swell is its own setting, off by default; on here so every soft surf layer is checked. Both settings go back at
        // the end of the loaded segment.
        ctx.Remember("softSurfAtStart", settings.softSurf.ToString());
        ctx.Remember("swellAtStart", settings.softSurfSwell.ToString());
        SoftSurf.SetSwell(true);
        ctx.Setup("Developer ticked Swell under Soft surf (SoftSurf.SetSwell, as the settings row does)");
        var replaced = new Replacement();
        try
        {
            // Waves builds its shore field and sets up its materials when it draws the map.
            yield return Wait.Frames(10);
            foreach (var w in Cases(ctx, map, replaced)) yield return w;
            foreach (var w in BeforeLoad(ctx, map, (int)tile, optInAtStart, replaced)) yield return w;
        }
        finally
        {
            // Waves' own material goes back in its field first, then the breaker is reset, so later batches in the session
            // start untripped.
            replaced.Undo();
            settings.simulateSoftSurfDrawError = false;
            WavesBridge.ClearSoftSurfTripForDeveloperTests();
            // The version simulation and opt-in go back first, so a simulated opt-in never reaches the settings file.
            settings.simulateWavesVersion = "";
            settings.softSurfOptInWavesVersion = optInAtStart;
            SoftSurf.SetForSession(null);
            SoftSurf.Set(false);
            TestTemperature?.SetValue(null, null);
            if (home is { Disposed: false }) Current.Game.CurrentMap = home;
            Current.Game.DeinitAndRemoveMap(map, false);
            settlement.Destroy();
            CameraJumper.TryHideWorld();
            ctx.Setup("Developer put back any replaced Waves material, reset the soft surf breaker, cleared the simulated Waves version, restored the opt-in, turned soft surf off, cleared Waves' test temperature and removed the coastal map"); // not translated
        }
    }

    private IEnumerable<Wait> Cases(BatchContext ctx, Map map, Replacement replaced)
    {
        // On by default: applied on the fresh map with no settings file. Unticked, Waves' surf is exactly as it ships.
        bool setting = SpearfishingMod.Settings.softSurf, appliedByDefault = SoftSurf.Applied;
        SoftSurf.Set(false);
        ctx.Setup("Developer unticked Soft surf in the running game");
        yield return Wait.Frames(5);
        var materials = Materials();
        var shipped = materials.Select(m => m.material?.mainTexture).ToList();
        var offBuilt = Built(map);
        ctx.Begin("spearfishing.surf-on-by-default")
            .Expect("setting", true).Expect("appliedByDefault", true).Expect("featureAvailable", true)
            .Expect("wavesTexturesWhenUnticked", "all shipped (none blank)").Expect("layerSectionsWhenUnticked", "0 in every layer")
            .Observe("setting", setting).Observe("appliedByDefault", appliedByDefault).Observe("featureAvailable", SoftSurf.Available)
            .Observe("wavesTexturesWhenUnticked", Textures(materials)).Observe("layerSectionsWhenUnticked", Describe(offBuilt))
            .Check(setting && appliedByDefault && SoftSurf.Available && materials.All(m => m.material != null) &&
                   shipped.All(t => t != null && !Blank(t)) && offBuilt.Values.All(n => n == 0),
                "soft surf was not on by default, or unticked, a Waves surf material was missing or blank, or a soft surf layer built a mesh");

        SoftSurf.Set(true);
        ctx.Setup("Developer ticked Soft surf (SoftSurf.Set, as the settings row does) in the running game");
        yield return Wait.Frames(5);
        materials = Materials();
        var onBuilt = Built(map);
        ctx.Begin("spearfishing.surf-on")
            .Expect("applied", true).Expect("wavesTextures", "all blank").Expect("layerSections", "> 0 in every layer")
            .Observe("applied", SoftSurf.Applied).Observe("wavesTextures", Textures(materials)).Observe("layerSections", Describe(onBuilt))
            .Check(SoftSurf.Applied && materials.All(m => Blank(m.material?.mainTexture)) && onBuilt.Values.All(n => n > 0),
                "soft surf did not apply at once: a Waves surf material kept its texture or a soft surf layer had no mesh");

        SoftSurf.Set(false);
        ctx.Setup("Developer unticked Soft surf in the running game");
        yield return Wait.Frames(5);
        materials = Materials();
        var againBuilt = Built(map);
        var restored = materials.Select((m, i) => m.material?.mainTexture == shipped[i]).ToList();
        ctx.Begin("spearfishing.surf-off-again")
            .Expect("applied", false).Expect("texturesAsShipped", $"{materials.Count} of {materials.Count}").Expect("layerSections", "0 in every layer")
            .Observe("applied", SoftSurf.Applied).Observe("texturesAsShipped", $"{restored.Count(r => r)} of {materials.Count}")
            .Observe("wavesTextures", Textures(materials)).Observe("layerSections", Describe(againBuilt))
            .Check(!SoftSurf.Applied && restored.All(r => r) && againBuilt.Values.All(n => n == 0),
                "unticking did not give Waves' materials back the textures they shipped with, or a soft surf layer kept its mesh");

        // The debug action's session override: it applies soft surf without saving the setting, and back.
        SoftSurf.SetForSession(true);
        yield return Wait.Frames(3);
        bool overrideOn = SoftSurf.Applied, settingDuringOverride = SpearfishingMod.Settings.softSurf;
        int overrideBuilt = Built(map).Values.Min();
        SoftSurf.SetForSession(null);
        yield return Wait.Frames(3);
        bool afterOverride = SoftSurf.Applied;
        ctx.Begin("spearfishing.surf-session-override")
            .Setup("Developer turned soft surf on for the session, as the debug action does, then handed it back to the setting")
            .Expect("appliedWithOverride", true).Expect("settingWithOverride", false).Expect("fewestLayerSectionsWithOverride", "> 0")
            .Expect("appliedAfterOverride", false)
            .Observe("appliedWithOverride", overrideOn).Observe("settingWithOverride", settingDuringOverride)
            .Observe("fewestLayerSectionsWithOverride", overrideBuilt).Observe("appliedAfterOverride", afterOverride)
            .Check(overrideOn && !settingDuringOverride && overrideBuilt > 0 && !afterOverride,
                "the session override did not apply soft surf, changed the saved setting, or stayed on after it was cleared");

        foreach (var w in Gate(ctx, map, shipped)) yield return w;

        SoftSurf.Set(true);
        yield return Wait.Frames(3);
        foreach (var w in Dive(ctx, map)) yield return w;

        foreach (var w in BreakerDrawError(ctx, map, shipped)) yield return w;
        foreach (var w in BreakerMaterialReplaced(ctx, map, shipped, replaced)) yield return w;
    }

    // The version gate (ticket 02). A Waves version is simulated through the developer-only simulateWavesVersion setting,
    // which the gate reads in place of Waves' About.xml modVersion; each change is picked up by the next map frame update.
    // 9.9.9 and 9.9.10 are outside any tested range; 1.3.3 is a tested one. Ends with the simulation cleared, soft surf
    // off and no opt-in.
    private static IEnumerable<Wait> Gate(BatchContext ctx, Map map, List<Texture> shipped)
    {
        const string untested = "9.9.9", nextUntested = "9.9.10", tested = "1.5.0"; // not translated
        var settings = SpearfishingMod.Settings;
        string untestedNote = "Spearfishing_SettingSoftSurfUntested".Translate(untested);
        bool AsShipped(List<(string name, Material material)> m) => m.Select((x, i) => x.material?.mainTexture == shipped[i]).All(r => r);

        // A saved "on" from before a Waves update: the setting is written directly, as loading it would, not ticked.
        settings.softSurfOptInWavesVersion = "";
        settings.simulateWavesVersion = untested;
        settings.softSurf = true;
        ctx.Setup($"Developer simulated Waves {untested} (untested) with Soft surf saved on and no opt-in");
        yield return Wait.Frames(5);
        var materials = Materials();
        var built = Built(map);
        string note = SoftSurf.RowNote, tooltip = SoftSurf.RowTooltip;
        ctx.Begin("spearfishing.surf-untested-not-applied")
            .Expect("applied", false).Expect("wavesTextures", "all as shipped").Expect("layerSections", "0 in every layer")
            .Expect("rowEnabled", true).Expect("rowChecked", false).Expect("rowNote", untestedNote).Expect("tooltipNamesVersion", true)
            .Observe("applied", SoftSurf.Applied).Observe("wavesTextures", Textures(materials)).Observe("layerSections", Describe(built))
            .Observe("rowEnabled", SoftSurf.RowEnabled).Observe("rowChecked", SoftSurf.RowChecked).Observe("rowNote", note ?? "none")
            .Observe("tooltipNamesVersion", tooltip.Contains(untested))
            .Check(!SoftSurf.Applied && AsShipped(materials) && built.Values.All(n => n == 0) && SoftSurf.RowEnabled && !SoftSurf.RowChecked &&
                   note == untestedNote && tooltip.Contains(untested),
                "soft surf applied on an untested Waves version, or the row did not show it unticked with the untested note naming the version");

        SoftSurf.Set(true);
        ctx.Setup($"Developer ticked Soft surf on the untested row (SoftSurf.Set, as the row does)");
        yield return Wait.Frames(5);
        materials = Materials();
        built = Built(map);
        ctx.Begin("spearfishing.surf-untested-opt-in")
            .Expect("optInVersion", untested).Expect("applied", true).Expect("wavesTextures", "all blank").Expect("layerSections", "> 0 in every layer")
            .Expect("rowChecked", true).Expect("rowNote", "none")
            .Observe("optInVersion", settings.softSurfOptInWavesVersion).Observe("applied", SoftSurf.Applied).Observe("wavesTextures", Textures(materials))
            .Observe("layerSections", Describe(built)).Observe("rowChecked", SoftSurf.RowChecked).Observe("rowNote", SoftSurf.RowNote ?? "none")
            .Check(settings.softSurfOptInWavesVersion == untested && SoftSurf.Applied && materials.All(m => Blank(m.material?.mainTexture)) &&
                   built.Values.All(n => n > 0) && SoftSurf.RowChecked && SoftSurf.RowNote == null,
                "ticking the untested row did not record the Waves version or did not apply soft surf at once");

        // The next Waves update: the opt-in was for the old version only.
        settings.simulateWavesVersion = nextUntested;
        ctx.Setup($"Developer simulated a further Waves update to {nextUntested}");
        yield return Wait.Frames(5);
        materials = Materials();
        ctx.Begin("spearfishing.surf-opt-in-one-version")
            .Expect("applied", false).Expect("wavesTextures", "all as shipped").Expect("settingSaved", true).Expect("rowChecked", false)
            .Expect("optInVersion", untested)
            .Observe("applied", SoftSurf.Applied).Observe("wavesTextures", Textures(materials)).Observe("settingSaved", settings.softSurf)
            .Observe("rowChecked", SoftSurf.RowChecked).Observe("optInVersion", settings.softSurfOptInWavesVersion)
            .Check(!SoftSurf.Applied && AsShipped(materials) && settings.softSurf && !SoftSurf.RowChecked && settings.softSurfOptInWavesVersion == untested,
                "an opt-in for one Waves version carried over to the next, or the update cleared the saved setting");

        // A tested version applies a saved "on" without any opt-in.
        settings.softSurfOptInWavesVersion = "";
        settings.simulateWavesVersion = tested;
        ctx.Setup($"Developer cleared the opt-in and simulated Waves {tested} (tested) with Soft surf saved on");
        yield return Wait.Frames(5);
        materials = Materials();
        bool appliedTested = SoftSurf.Applied, blankTested = materials.All(m => Blank(m.material?.mainTexture));
        string noteTested = SoftSurf.RowNote;
        string optInTested = settings.softSurfOptInWavesVersion;
        SoftSurf.Set(false);
        settings.simulateWavesVersion = "";
        yield return Wait.Frames(5);
        ctx.Begin("spearfishing.surf-tested-version")
            .Expect("applied", true).Expect("wavesTextures", "all blank").Expect("rowNote", "none").Expect("optInVersion", "")
            .Expect("appliedAfterOff", false)
            .Observe("applied", appliedTested).Observe("wavesTextures", blankTested ? "all blank" : "not all blank").Observe("rowNote", noteTested ?? "none")
            .Observe("optInVersion", optInTested).Observe("appliedAfterOff", SoftSurf.Applied)
            .Check(appliedTested && blankTested && noteTested == null && optInTested == "" && !SoftSurf.Applied,
                "a tested Waves version did not apply a saved \"on\" without an opt-in, or soft surf stayed on after it was unticked");
    }

    private static bool Fish(Map map, IntVec3 c) =>
        WavesBridge.IsSwimmableFishingWater(map, c) && WavesBridge.IsSea(c.GetTerrain(map)) && !c.InNoZoneEdgeArea(map);

    private static IntVec3 Shore(Map map, IntVec3 c) => GenRadial.RadialCellsAround(c, 20f, false)
        .FirstOrDefault(n => n.InBounds(map) && n.Standable(map) && !n.GetTerrain(map).IsWater && !n.Fogged(map));

    // The swimmable sea cell nearest the map's centre with dry land within 20 cells; default when there is none.
    private static IntVec3 CoastAnchor(Map map) => map.AllCells.Where(c => Fish(map, c)).OrderBy(c => c.DistanceToSquared(map.Center))
        .FirstOrDefault(c => Shore(map, c) is { IsValid: true } s && s != default);

    // With soft surf on, a diver at the coast sets out and dives.
    private static IEnumerable<Wait> Dive(BatchContext ctx, Map map)
    {
        const string id = "spearfishing.surf-dive-works";
        var anchor = CoastAnchor(map);
        if (!Kit.Require(ctx, id, (anchor.IsValid && anchor != default, "swimmable sea within 20 cells of dry land")))
            yield break;
        var dive = new DiveResult();
        foreach (var w in DiveAt(ctx, map, anchor, dive)) yield return w;
        ctx.Begin(id).Subject(dive.Diver)
            .Expect("softSurfApplied", true).Expect("dived", true)
            .Observe("softSurfApplied", SoftSurf.Applied).Observe("zoneCells", dive.ZoneCells).Observe("dived", dive.Dived)
            .Observe("job", dive.Job)
            .Check(SoftSurf.Applied && dive.Dived, "a diver did not dive at the coast with soft surf on");
    }

    private sealed class DiveResult
    {
        public Pawn Diver;
        public int ZoneCells;
        public bool Dived;
        public string Job = "none"; // not translated
    }

    // Zones the sea round the anchor, puts a pole-spear diver on the nearest shore, waits up to 6000 ticks for them to
    // submerge and then takes them off spearfishing work.
    private static IEnumerable<Wait> DiveAt(BatchContext ctx, Map map, IntVec3 anchor, DiveResult result)
    {
        var shore = Shore(map, anchor);
        var cells = GenRadial.RadialCellsAround(anchor, ZoneRadius, true).Where(c => c.InBounds(map) && Fish(map, c)).ToList();
        Find.Selector.ClearSelection();
        new Designator_ZoneAdd_Spearfishing().DesignateMultiCell(cells);
        var zone = map.zoneManager.AllZones.OfType<Zone_Spearfishing>().FirstOrDefault();
        TestTemperature?.SetValue(null, WarmSea);
        var diver = Kit.Worker(ctx, shore, SpearfishingDefOf.Spearfishing, SkillDefOf.Melee);
        diver.equipment.DestroyAllEquipment();
        diver.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(SpearfishingDefOf.Spearfishing_PoleSpear));
        ctx.Setup($"Developer zoned {zone?.Cells.Count ?? 0} sea cells round {anchor}, set Waves' test temperature to {WarmSea:0} C and put {diver.LabelShort} with a pole spear on the shore at {shore}");
        bool submerged = false;
        var dive = Wait.Until(() => submerged, 6000, Kit.All(Kit.KeepRested(diver), () => submerged |= diver.jobs.curDriver is JobDriver_DiveTrip { Submerged: true }));
        dive.While(() => diver.Dead || diver.Downed ? "the diver was downed" : null); // not translated
        yield return dive;
        result.Diver = diver;
        result.ZoneCells = zone?.Cells.Count ?? 0;
        result.Dived = submerged;
        result.Job = diver.CurJobDef?.defName ?? "none"; // not translated
        diver.workSettings.SetPriority(SpearfishingDefOf.Spearfishing, 0);
    }

    // ---- Circuit breaker (ticket 03) ----------------------------------------------------------------------------------------

    // A Waves surf material this batch swapped for a copy, put back by Undo (the segment's finally).
    private sealed class Replacement
    {
        public System.Reflection.FieldInfo Field;
        public Material Original, Copy;

        public void Undo()
        {
            if (Field == null) return;
            Field.SetValue(null, Original);
            UnityEngine.Object.Destroy(Copy);
            Field = null;
        }
    }

    // The breaker's warnings in the game's log, repeats included (Verse folds a repeated line into one entry).
    private static int TripWarnings() => Log.Messages
        .Where(m => m.type == LogMessageType.Warning && m.text != null && m.text.StartsWith(TripWarning)).Sum(m => m.repeats);

    private static string LastTripWarning() =>
        Log.Messages.LastOrDefault(m => m.type == LogMessageType.Warning && m.text != null && m.text.StartsWith(TripWarning))?.text;

    // The player's messages with the breaker's text, read from the message history (the archive), since an on-screen message
    // fades within seconds and a dive outlasts it.
    private static int TripMessages()
    {
        string text = "Spearfishing_SoftSurfTripped".Translate();
        return Find.Archive.ArchivablesListForReading.OfType<Message>().Count(m => m.text == text);
    }

    // What the log and the message history held when a trip window opened.
    private sealed class TripMarks
    {
        public long Errors = CaseErrors.Mark, Warnings = CaseErrors.WarningMark;
        public int TripWarnings = SurfBatch.TripWarnings(), TripMessages = SurfBatch.TripMessages();
        // The errors and warnings logged since the marks, frozen when the frames after a trip end, so later work in the case
        // (a dive) is not counted against the breaker; null reads them when the case is observed.
        public long? ErrorsAfterTrip, WarningsAfterTrip;

        public void Freeze()
        {
            ErrorsAfterTrip = CaseErrors.Mark - Errors;
            WarningsAfterTrip = CaseErrors.WarningMark - Warnings;
        }
    }

    // Points the camera at the coast, so the soft surf layers draw, and clears the on-screen messages, so a message the
    // breaker sends is never held back as a repeat of an earlier one.
    private static IEnumerable<Wait> FaceTheSurf(Map map, IntVec3 anchor)
    {
        Find.CameraDriver.JumpToCurrentMapLoc(anchor);
        Messages.Clear();
        yield return Wait.Frames(5);
    }

    // The checks both breaker cases share, read after the trip and the frames that follow it.
    private static CaseScope ObserveTrip(BatchContext ctx, string id, Map map, List<Texture> shipped, TripMarks marks, out bool held)
    {
        var materials = Materials();
        var built = Built(map);
        int asShipped = materials.Select((m, i) => m.material?.mainTexture == shipped[i]).Count(r => r);
        long errors = marks.ErrorsAfterTrip ?? CaseErrors.Mark - marks.Errors, warnings = marks.WarningsAfterTrip ?? CaseErrors.WarningMark - marks.Warnings;
        int tripWarnings = TripWarnings() - marks.TripWarnings, messages = TripMessages() - marks.TripMessages;
        bool setting = SpearfishingMod.Settings.softSurf;
        held = !SoftSurf.Applied && asShipped == materials.Count && built.Values.All(n => n == 0) && tripWarnings == 1 && warnings == 1 &&
               messages == 1 && errors == 0 && setting;
        var c = ctx.Begin(id)
            .Expect("applied", false).Expect("texturesAsShipped", $"{materials.Count} of {materials.Count}").Expect("layerSections", "0 in every layer")
            .Expect("breakerWarnings", 1).Expect("warningsInWindow", 1).Expect("playerMessages", 1).Expect("errorsInWindow", 0)
            .Expect("settingSaved", true)
            .Observe("applied", SoftSurf.Applied).Observe("texturesAsShipped", $"{asShipped} of {materials.Count}")
            .Observe("wavesTextures", Textures(materials)).Observe("layerSections", Describe(built))
            .Observe("breakerWarnings", tripWarnings).Observe("warningsInWindow", warnings).Observe("playerMessages", messages)
            .Observe("errorsInWindow", errors).Observe("settingSaved", setting);
        if (LastTripWarning() is { } line) c.Evidence(line.Split('\n')[0].Trim());
        return c;
    }

    // A soft surf layer throws while drawing (the developer-only simulateSoftSurfDrawError flag, which the next soft surf draw
    // clears and throws on). The breaker trips once; 60 more frames pass with the setting still saved on (the error and warning
    // window), then a diver dives.
    private static IEnumerable<Wait> BreakerDrawError(BatchContext ctx, Map map, List<Texture> shipped)
    {
        const string id = "spearfishing.surf-breaker-draw-error";
        var settings = SpearfishingMod.Settings;
        var anchor = CoastAnchor(map);
        bool appliedBefore = SoftSurf.Applied;
        foreach (var w in FaceTheSurf(map, anchor)) yield return w;
        var marks = new TripMarks();
        settings.simulateSoftSurfDrawError = true;
        ctx.Setup($"Developer pointed the camera at the coast at {anchor}, cleared the on-screen messages and set simulateSoftSurfDrawError, so the next soft surf draw throws once");
        for (int i = 0; i < 120 && settings.simulateSoftSurfDrawError; i++) yield return Wait.Frames(1);
        bool threw = !settings.simulateSoftSurfDrawError;
        settings.simulateSoftSurfDrawError = false;
        if (!Kit.Require(ctx, id, (anchor.IsValid && anchor != default, "swimmable sea within 20 cells of dry land"),
                (appliedBefore, "soft surf was applied before the forced error"), (threw, "a soft surf layer drew within 120 frames")))
            yield break;
        yield return Wait.Frames(60);
        // The error and warning window is the trip and the 60 frames after it; the breaker's own warning and message are
        // counted after the dive too, so a repeat during the dive still shows.
        marks.Freeze();
        var dive = new DiveResult();
        foreach (var w in DiveAt(ctx, map, anchor, dive)) yield return w;
        var c = ObserveTrip(ctx, id, map, shipped, marks, out bool held);
        c.Subject(dive.Diver).Expect("appliedAfterDive", false).Expect("dived", true)
            .Observe("appliedAfterDive", SoftSurf.Applied).Observe("dived", dive.Dived).Observe("job", dive.Job)
            .Check(held && !SoftSurf.Applied && dive.Dived,
                "a soft surf draw error did not turn soft surf off cleanly: Waves' textures not restored, layers left built, not exactly one warning and one message, an error logged afterwards, soft surf back on, or a diver could not dive");
    }

    // Waves rebuilds one of the materials soft surf hid: the batch swaps Waves' Veil for a copy carrying Waves' shipped
    // texture, as a Waves rebuild would. The breaker notices on the next frame and trips, so both surfs never draw at once;
    // after 60 more frames a diver dives.
    private static IEnumerable<Wait> BreakerMaterialReplaced(BatchContext ctx, Map map, List<Texture> shipped, Replacement replaced)
    {
        const string id = "spearfishing.surf-breaker-material-replaced";
        WavesBridge.ClearSoftSurfTripForDeveloperTests();
        SoftSurf.Set(true);
        ctx.Setup("Developer reset the soft surf breaker (developer-only call) and ticked Soft surf again");
        var anchor = CoastAnchor(map);
        foreach (var w in FaceTheSurf(map, anchor)) yield return w;
        var field = AccessTools.Field("RimWorldWaves.WaveMaterials:Veil"); // not translated
        var original = field?.GetValue(null) as Material;
        int veil = Array.IndexOf(WavesMaterials, "Veil"); // not translated
        if (!Kit.Require(ctx, id, (SoftSurf.Applied, "soft surf applied again after the reset"), (original != null, "Waves' WaveMaterials.Veil is readable"),
                (original != null && Blank(original.mainTexture), "Waves' veil is hidden by soft surf")))
            yield break;
        var marks = new TripMarks();
        replaced.Field = field;
        replaced.Original = original;
        replaced.Copy = new Material(original) { mainTexture = shipped[veil] };
        field.SetValue(null, replaced.Copy);
        ctx.Setup("Developer replaced Waves' WaveMaterials.Veil with a copy carrying its shipped texture, as a Waves rebuild would");
        yield return Wait.Frames(60);
        // The original veil is the one Waves' built meshes draw with: it must have its own texture back.
        bool originalRestored = original.mainTexture == shipped[veil];
        // As in the draw-error case, the error and warning window is the trip and the 60 frames after it, then a diver dives.
        marks.Freeze();
        var dive = new DiveResult();
        foreach (var w in DiveAt(ctx, map, anchor, dive)) yield return w;
        var c = ObserveTrip(ctx, id, map, shipped, marks, out bool held);
        c.Subject(dive.Diver).Expect("replacedVeilOriginalRestored", true).Expect("appliedAfterDive", false).Expect("dived", true)
            .Observe("replacedVeilOriginalRestored", originalRestored).Observe("appliedAfterDive", SoftSurf.Applied)
            .Observe("dived", dive.Dived).Observe("job", dive.Job)
            .Check(held && originalRestored && !SoftSurf.Applied && dive.Dived,
                "Waves replacing a hidden surf material did not turn soft surf off cleanly: textures not restored, layers left built, not exactly one warning and one message, an error logged afterwards, soft surf back on, or a diver could not dive");
        replaced.Undo();
    }

    // ---- Loading a game with soft surf on (review fix 10) ---------------------------------------------------------------------

    // Soft surf's applied state, the materials it hid and its built-layers flag are static, so they outlive the game. Before
    // the runner saves and loads, soft surf is put back to a clean "on" (untripped, applied, layers built) with the coastal
    // map current; the loaded game must keep it applied without tripping.
    private static List<Material> materialsBeforeLoad;
    private static int tripWarningsBeforeLoad;

    private static IEnumerable<Wait> BeforeLoad(BatchContext ctx, Map map, int tile, string optInAtStart, Replacement replaced)
    {
        replaced.Undo();
        var settings = SpearfishingMod.Settings;
        settings.simulateSoftSurfDrawError = false;
        settings.simulateWavesVersion = "";
        WavesBridge.ClearSoftSurfTripForDeveloperTests();
        SoftSurf.SetForSession(null);
        SoftSurf.Set(true);
        foreach (var w in FaceTheSurf(map, CoastAnchor(map))) yield return w;
        var materials = Materials();
        if (!Kit.Require(ctx, ReloadCase, (SoftSurf.Applied, "soft surf applied before the save"),
                (materials.All(m => Blank(m.material?.mainTexture)), "Waves' six surf materials hidden before the save"),
                (Built(map).Values.All(n => n > 0), "every soft surf layer built before the save")))
            yield break;
        materialsBeforeLoad = materials.Select(m => m.material).ToList();
        tripWarningsBeforeLoad = TripWarnings();
        ctx.Remember("coastTile", tile.ToString(System.Globalization.CultureInfo.InvariantCulture));
        ctx.Remember("optInAtStart", optInAtStart ?? "");
        ctx.Setup("Developer reset the breaker, ticked Soft surf with the coastal map current, then the runner saved and loaded the game"); // not translated
        yield return Wait.Reload();
    }

    private static IEnumerable<Wait> Loaded(BatchContext ctx)
    {
        // A failed setup before the save leaves nothing to check; Kit.Require has recorded it.
        string tileText = ctx.Recall("coastTile");
        if (tileText == null) yield break;
        int tile = int.Parse(tileText, System.Globalization.CultureInfo.InvariantCulture);
        var map = Find.Maps.FirstOrDefault(m => (int)m.Tile == tile);
        long errorsAtLoad = CaseErrors.Mark;
        try
        {
            if (!Kit.Require(ctx, ReloadCase, (map != null, "the coastal map came back with the loaded game")))
                yield break;
            Current.Game.CurrentMap = map;
            foreach (var w in FaceTheSurf(map, CoastAnchor(map))) yield return w;
            yield return Wait.Frames(30);
            var materials = Materials();
            var built = Built(map);
            int same = materials.Select((m, i) => ReferenceEquals(m.material, materialsBeforeLoad?[i])).Count(r => r);
            int tripWarnings = TripWarnings() - tripWarningsBeforeLoad;
            long errors = CaseErrors.Mark - errorsAtLoad;
            ctx.Begin(ReloadCase)
                .Expect("setting", true).Expect("applied", true).Expect("tripped", false).Expect("wavesTextures", "all blank")
                .Expect("layerSections", "> 0 in every layer").Expect("breakerWarnings", 0).Expect("errorsAfterLoad", 0)
                .Observe("setting", SpearfishingMod.Settings.softSurf).Observe("applied", SoftSurf.Applied).Observe("tripped", WavesBridge.SoftSurfTripped)
                .Observe("wavesTextures", Textures(materials)).Observe("layerSections", Describe(built))
                .Observe("sameMaterialInstancesAsBeforeLoad", $"{same} of {materials.Count}")
                .Observe("breakerWarnings", tripWarnings).Observe("errorsAfterLoad", errors)
                .Check(SpearfishingMod.Settings.softSurf && SoftSurf.Applied && !WavesBridge.SoftSurfTripped &&
                       materials.All(m => Blank(m.material?.mainTexture)) && built.Values.All(n => n > 0) && tripWarnings == 0 && errors == 0,
                    "loading a game with soft surf on did not keep it applied cleanly: it tripped, Waves' surf came back, or its layers were not built");
        }
        finally
        {
            WavesBridge.ClearSoftSurfTripForDeveloperTests();
            SpearfishingMod.Settings.softSurfOptInWavesVersion = ctx.Recall("optInAtStart") ?? "";
            SoftSurf.SetForSession(null);
            SoftSurf.Set(ctx.Recall("softSurfAtStart") != bool.FalseString);
            SoftSurf.SetSwell(ctx.Recall("swellAtStart") == bool.TrueString);
            TestTemperature?.SetValue(null, null);
            materialsBeforeLoad = null;
            if (map != null)
            {
                var other = Find.Maps.FirstOrDefault(m => m != map);
                if (other != null) Current.Game.CurrentMap = other;
                var settlement = map.Parent as Settlement;
                Current.Game.DeinitAndRemoveMap(map, false);
                settlement?.Destroy();
                CameraJumper.TryHideWorld();
            }
            ctx.Setup("Developer put Soft surf and Swell back as they were, restored the opt-in, cleared Waves' test temperature and removed the loaded coastal map"); // not translated
        }
    }

    // A temperate coastal tile, as PromoBatch's surf shot picks one, seeded by the world.
    private static PlanetTile CoastTile()
    {
        Rand.PushState(Find.World.info.Seed);
        try
        {
            var tile = TileFinder.RandomSettlementTileFor(Faction.OfPlayer, true, t => Find.World.CoastDirectionAt(t).IsValid &&
                Find.WorldGrid[t].PrimaryBiome == BiomeDefOf.TemperateForest);
            return tile.Valid ? tile : TileFinder.RandomSettlementTileFor(Faction.OfPlayer, true, t => Find.World.CoastDirectionAt(t).IsValid);
        }
        finally
        {
            Rand.PopState();
        }
    }
}
