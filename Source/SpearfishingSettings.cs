using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace Spearfishing;

// The mod's options. Later options join as one field, one Scribe line and one row in Draw, with their text in the Keyed file.
public class SpearfishingSettings : ModSettings
{
    // Hide divers under the water and draw fish shadows and the speared-shadow burst around them (ticket 12).
    public bool diveVisuals = true;

    // Soft surf (spec .scratch/soft-surf): Waves' sea surf replaced by a softer, translucent one. On by default; the version
    // gate still keeps it off on an untested Waves until the player ticks it. Set it through SoftSurf.Set, which applies it in
    // a running game.
    public bool softSurf = true;

    // The Waves version the player last ticked Soft surf on while it was untested (the version gate in WavesBridge.Surf.cs),
    // empty when none. Only that version counts as opted in, so the next Waves update asks again.
    public string softSurfOptInWavesVersion = "";

    // Soft surf's open-sea swell (SectionLayer_Swell), drawn only while soft surf is applied and this is on. Off by default, so
    // turning soft surf on gives the veil, foam and rollers alone. Set it through SoftSurf.SetSwell, which applies it in a
    // running game.
    public bool softSurfSwell;

    // Fish stock management (ADR 0015): logistic regrowth and the regrowth line on the zone; off is flat regrowth.
    public bool fishStockManagement = true;

    // Threat events (ADR 0015, revised): each fires only while its switch and fishStockManagement are both on. Set them
    // through ThreatEvents.Set, which ends that kind's outbreaks when one goes off.
    public bool urchinEvents = true;
    public bool invasivePredatorEvents = true;

    // Gear tiers ticket 11: the chance per spearfishing trip of a shark in deep ocean, 0 for none.
    public float sharkChance = DiveRules.DefaultSharkChance;

    // Spearfishers collect missing dive gear and a spear from storage before a trip (DiveKit.FetchJob). Changing into gear
    // already carried needs no setting.
    public bool fetchDiveGear = true;

    // Fish recovery ticket 09: the reef nursery is drawn on the map while this is on, whatever tool is selected; the map's
    // overlay toggles flip it too. Set the two opacities through ReefNurseryOverlay.SetOpacity and Zone_Spearfishing.SetOpacity,
    // which apply them in a running game.
    public bool showReefNursery = true;
    public float reefNurseryOpacity = ReefNurseryOverlay.DefaultOpacity;
    public float spearfishingZoneOpacity = SpearfishingZoneColors.Alpha;

    // Fish recovery ticket 14: the reef nursery's steel costs and growth days (NurserySettings). Set the costs through
    // NurserySettings.Apply, which writes them into the defs.
    public int starterSteel = NurserySettings.DefaultStarterSteel;
    public int starterDays = NurserySettings.DefaultStarterDays;
    public int frameSteel = NurserySettings.DefaultFrameSteel;
    public int frameDays = NurserySettings.DefaultFrameDays;

    // Developer only, never drawn: names of Waves bridge features to treat as missing at load, so the failure path can be
    // tested without changing Waves (ticket 13). Only the developer test harness writes it, through its own settings file;
    // a player's settings never contain it, so it is always empty in play.
    public List<string> simulateMissingWavesFeatures = new();

    // Developer only, never drawn: a Waves version string soft surf's version gate uses in place of the running one, so the
    // untested-version path can be tested without changing Waves. Empty in play; written only while set.
    public string simulateWavesVersion = "";

    // Developer only, never drawn: makes the next soft surf draw throw once (it clears itself as it throws), so the circuit
    // breaker can be tested without breaking Waves. False in play; written only while set.
    public bool simulateSoftSurfDrawError;

    // Developer only, never drawn (horizon-api ticket 01): the name of one Endless Horizon API type or member its bridge treats
    // as missing on its next lookup (HorizonBridge.ResolveAgainForDeveloperTests), and a one-shot error in the next edge draw.
    // Empty or false in play; written only while set.
    public string simulateMissingHorizonMember = "";
    public bool simulateHorizonDrawError;

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Values.Look(ref diveVisuals, "diveVisuals", true);
        Scribe_Values.Look(ref softSurf, "softSurf", true);
        Scribe_Values.Look(ref softSurfOptInWavesVersion, "softSurfOptInWavesVersion", "");
        softSurfOptInWavesVersion ??= "";
        Scribe_Values.Look(ref softSurfSwell, "softSurfSwell", false);
        Scribe_Values.Look(ref fishStockManagement, "fishStockManagement", true);
        Scribe_Values.Look(ref urchinEvents, "urchinEvents", true);
        Scribe_Values.Look(ref invasivePredatorEvents, "invasivePredatorEvents", true);
        Scribe_Values.Look(ref sharkChance, "sharkChance", DiveRules.DefaultSharkChance);
        Scribe_Values.Look(ref fetchDiveGear, "fetchDiveGear", true);
        Scribe_Values.Look(ref showReefNursery, "showReefNursery", true);
        Scribe_Values.Look(ref reefNurseryOpacity, "reefNurseryOpacity", ReefNurseryOverlay.DefaultOpacity);
        Scribe_Values.Look(ref spearfishingZoneOpacity, "spearfishingZoneOpacity", SpearfishingZoneColors.Alpha);
        Scribe_Values.Look(ref starterSteel, "starterSteel", NurserySettings.DefaultStarterSteel);
        Scribe_Values.Look(ref starterDays, "starterDays", NurserySettings.DefaultStarterDays);
        Scribe_Values.Look(ref frameSteel, "frameSteel", NurserySettings.DefaultFrameSteel);
        Scribe_Values.Look(ref frameDays, "frameDays", NurserySettings.DefaultFrameDays);
        starterSteel = Mathf.Clamp(starterSteel, NurserySettings.MinSteel, NurserySettings.MaxSteel);
        frameSteel = Mathf.Clamp(frameSteel, NurserySettings.MinSteel, NurserySettings.MaxSteel);
        starterDays = Mathf.Clamp(starterDays, NurserySettings.MinDays, NurserySettings.MaxDays);
        frameDays = Mathf.Clamp(frameDays, NurserySettings.MinDays, NurserySettings.MaxDays);
        // Written only while non-empty, so a player's settings file never gains the entry.
        if (Scribe.mode != LoadSaveMode.Saving || simulateMissingWavesFeatures.Count > 0)
            Scribe_Collections.Look(ref simulateMissingWavesFeatures, "simulateMissingWavesFeatures", LookMode.Value);
        simulateMissingWavesFeatures ??= new List<string>();
        if (Scribe.mode != LoadSaveMode.Saving || !string.IsNullOrEmpty(simulateWavesVersion))
            Scribe_Values.Look(ref simulateWavesVersion, "simulateWavesVersion", "");
        simulateWavesVersion ??= "";
        if (Scribe.mode != LoadSaveMode.Saving || simulateSoftSurfDrawError)
            Scribe_Values.Look(ref simulateSoftSurfDrawError, "simulateSoftSurfDrawError", false);
        if (Scribe.mode != LoadSaveMode.Saving || !string.IsNullOrEmpty(simulateMissingHorizonMember))
            Scribe_Values.Look(ref simulateMissingHorizonMember, "simulateMissingHorizonMember", "");
        simulateMissingHorizonMember ??= "";
        if (Scribe.mode != LoadSaveMode.Saving || simulateHorizonDrawError)
            Scribe_Values.Look(ref simulateHorizonDrawError, "simulateHorizonDrawError", false);
    }

    public void Draw(Rect inRect)
    {
        var list = new Listing_Standard();
        list.Begin(inRect);
        list.CheckboxLabeled("Spearfishing_SettingDiveVisuals".Translate(), ref diveVisuals, "Spearfishing_SettingDiveVisualsDesc".Translate());
        SoftSurfRow(list);
        bool management = fishStockManagement;
        list.CheckboxLabeled("Spearfishing_SettingFishStockManagement".Translate(), ref management, "Spearfishing_SettingFishStockManagementDesc".Translate());
        // Switched in a game, the recovery features react at once (ManagementGate).
        ManagementGate.Set(management);
        // The event switches sit under it, greyed while it is off, since an event never fires without it.
        list.Indent();
        EventSwitch(list, ThreatKind.Urchins, urchinEvents, "Spearfishing_SettingUrchinEvents", "Spearfishing_SettingUrchinEventsDesc");
        EventSwitch(list, ThreatKind.InvasivePredators, invasivePredatorEvents, "Spearfishing_SettingInvasivePredatorEvents",
            "Spearfishing_SettingInvasivePredatorEventsDesc");
        list.Outdent();
        list.Gap();
        list.Label("Spearfishing_SettingSharkChance".Translate(sharkChance.ToStringPercent("0.#")), tooltip: "Spearfishing_SettingSharkChanceDesc".Translate());
        // Steps of half a percent, so the 1% default is easy to find again.
        sharkChance = Mathf.Round(list.Slider(sharkChance, 0f, DiveRules.MaxSharkChance) * 200f) / 200f;
        list.Gap();
        list.CheckboxLabeled("Spearfishing_SettingFetchDiveGear".Translate(), ref fetchDiveGear, "Spearfishing_SettingFetchDiveGearDesc".Translate());
        list.Gap();
        Zone_Spearfishing.SetOpacity(OpacitySlider(list, spearfishingZoneOpacity, "Spearfishing_SettingZoneOpacity", "Spearfishing_SettingZoneOpacityDesc"));
        NurserySection(list);
        list.End();
    }

    private readonly string[] numberBuffers = new string[4];

    // The reef nursery's section: its overlay (ticket 09) and its four numbers as number fields. The costs reach the defs when
    // one changes (NurserySettings.Apply) and when the settings are written; the growth times are read live by each starter and
    // frame.
    private void NurserySection(Listing_Standard list)
    {
        list.Gap();
        Text.Font = GameFont.Medium;
        list.Label("Spearfishing_SettingNurseryHeading".Translate());
        Text.Font = GameFont.Small;
        list.CheckboxLabeled("Spearfishing_SettingShowReefNursery".Translate(), ref showReefNursery, "Spearfishing_SettingShowReefNurseryDesc".Translate());
        ReefNurseryOverlay.SetOpacity(OpacitySlider(list, reefNurseryOpacity, "Spearfishing_SettingReefNurseryOpacity", "Spearfishing_SettingReefNurseryOpacityDesc"));
        int steelBefore = starterSteel * 1000 + frameSteel;
        NumberRow(list, 0, "Spearfishing_SettingStarterSteel", ref starterSteel, NurserySettings.MinSteel, NurserySettings.MaxSteel, NurserySettings.DefaultStarterSteel);
        NumberRow(list, 1, "Spearfishing_SettingStarterDays", ref starterDays, NurserySettings.MinDays, NurserySettings.MaxDays, NurserySettings.DefaultStarterDays);
        NumberRow(list, 2, "Spearfishing_SettingFrameSteel", ref frameSteel, NurserySettings.MinSteel, NurserySettings.MaxSteel, NurserySettings.DefaultFrameSteel);
        NumberRow(list, 3, "Spearfishing_SettingFrameDays", ref frameDays, NurserySettings.MinDays, NurserySettings.MaxDays, NurserySettings.DefaultFrameDays);
        if (starterSteel * 1000 + frameSteel != steelBefore) NurserySettings.Apply();
    }

    // Each label shows its range and default from NurserySettings, so the numbers live in one place.
    private void NumberRow(Listing_Standard list, int index, string key, ref int value, int min, int max, int defaultValue) =>
        list.TextFieldNumericLabeled(key.Translate(min, max, defaultValue), ref value, ref numberBuffers[index], min, max);

    public const float MinOverlayOpacity = 0.05f, MaxOverlayOpacity = 0.8f;

    // Steps of 1%: each opacity makes one cached material per colour (SolidColorMaterials), so a drag can't make hundreds.
    private static float OpacitySlider(Listing_Standard list, float value, string labelKey, string tooltipKey)
    {
        list.Label(labelKey.Translate(value.ToStringPercent("0")), tooltip: tooltipKey.Translate());
        return Mathf.Round(list.Slider(value, MinOverlayOpacity, MaxOverlayOpacity) * 100f) / 100f;
    }

    // Greyed, with its reason under it, while soft surf's Waves internals are missing (SoftSurf.RowEnabled, RowNote). A greyed
    // row keeps the saved value, so a later Waves that has them again turns it back on. On an untested Waves version it shows
    // unticked, with the version under it, and ticking it opts in for that version (SoftSurf.Set). It only calls Set when the
    // player clicks, so drawing an untested row never clears a saved "on".
    private void SoftSurfRow(Listing_Standard list)
    {
        Rect row = list.GetRect(Text.LineHeight);
        if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
        TooltipHandler.TipRegion(row, SoftSurf.RowTooltip);
        bool shown = SoftSurf.RowChecked, value = shown;
        Widgets.CheckboxLabeled(row, "Spearfishing_SettingSoftSurf".Translate(), ref value, disabled: !SoftSurf.RowEnabled);
        list.Gap(list.verticalSpacing);
        if (SoftSurf.RowNote is { } note)
        {
            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            list.Label(note);
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
        }
        if (value != shown) SoftSurf.Set(value);
        // The swell sits under it, shown only while soft surf is ticked.
        if (!SoftSurf.RowChecked) return;
        list.Indent();
        bool swell = softSurfSwell;
        list.CheckboxLabeled("Spearfishing_SettingSoftSurfSwell".Translate(), ref swell, "Spearfishing_SettingSoftSurfSwellDesc".Translate());
        list.Outdent();
        if (swell != softSurfSwell) SoftSurf.SetSwell(swell);
    }

    // Listing_Standard's checkbox has no disabled state, so the row is drawn with Widgets directly.
    private void EventSwitch(Listing_Standard list, ThreatKind kind, bool value, string labelKey, string tooltipKey)
    {
        Rect row = list.GetRect(Text.LineHeight);
        if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
        TooltipHandler.TipRegion(row, tooltipKey.Translate());
        Widgets.CheckboxLabeled(row, labelKey.Translate(), ref value, disabled: !fishStockManagement);
        list.Gap(list.verticalSpacing);
        // Switched off in a game, that kind's outbreaks end at once (ThreatEvents).
        ThreatEvents.Set(kind, value);
    }
}
