using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Spearfishing;

// How the reef nursery shows on the map without a tool (fish recovery ticket 09, ADR 0022's amendment): drawn by default, a
// button among vanilla's map overlay toggles to hide it, its opacity from the mod settings, and its progress in vanilla's
// bottom-left mouseover readout. The two patches below only add a button and lines: nothing they touch is saved.
[StaticConstructorOnStartup]
public static class ReefNurseryOverlay
{
    // What the overlay looked like before the setting (ticket 08).
    public const float DefaultOpacity = 0.4f;

    // The expand tool's icon, as the ticket asks until the author wants new art.
    private static readonly Texture2D ToggleIcon = ContentFinder<Texture2D>.Get("UI/Designators/Spearfishing_RestoreSeaFloor");

    public static float Opacity => SpearfishingMod.Settings.reefNurseryOpacity;

    // Drawn on the map with no tool selected.
    public static bool ShownByDefault => SpearfishingMod.Settings.showReefNursery;

    // Where the nursery tools and the toggle show: fish stock management on, and the Spearfishing research done or god mode.
    public static bool Available =>
        FishStockManagement.On && (DiveGearDefOf.Spearfishing_Spearfishing.IsFinished || DebugSettings.godMode);

    // Every map's nursery reads the setting each frame it is drawn and remakes its material when it changed.
    public static void SetOpacity(float value) =>
        SpearfishingMod.Settings.reefNurseryOpacity = Mathf.Clamp(value, SpearfishingSettings.MinOverlayOpacity, SpearfishingSettings.MaxOverlayOpacity);

    // The nursery's readout over one cell, one line each, top first; empty off the nursery.
    public static List<string> ReadoutLines(Map map, IntVec3 cell)
    {
        var lines = new List<string>();
        string text = Designator_ReefNursery.ReadoutAt(map, cell);
        if (text != null) lines.AddRange(text.Split('\n'));
        return lines;
    }

    internal static void DoToggle(WidgetRow row)
    {
        if (Find.CurrentMap == null || !Available) return;
        bool shown = ShownByDefault;
        row.ToggleableIcon(ref shown, ToggleIcon, "Spearfishing_ShowReefNurseryToggle".Translate(), SoundDefOf.Mouseover_ButtonToggle);
        if (shown == ShownByDefault) return;
        SpearfishingMod.Settings.showReefNursery = shown;
        // A mod setting, so it is written now rather than when the settings window next closes.
        SpearfishingMod.Settings.Write();
    }

    // Called from MouseoverReadoutOnGUI with its line offset: the nursery's lines join the stack, which grows upward, so the
    // last line goes in first.
    public static void DrawReadout(ref float offset)
    {
        Map map = Find.CurrentMap;
        List<string> lines = ReadoutLines(map, UI.MouseCell());
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            Widgets.Label(new Rect(ReadoutLeft, UI.screenHeight - ReadoutBottom - offset, 999f, 999f), lines[i]);
            offset += ReadoutLineHeight;
        }
    }

    // MouseoverReadout's BotLeft and YInterval (RimWorld 1.7.5014).
    private const float ReadoutLeft = 15f, ReadoutBottom = 65f, ReadoutLineHeight = 19f;
}

// Adds the "show reef nursery" button to the map view's overlay toggles (bottom right), after vanilla's own.
[HarmonyPatch(typeof(PlaySettings), nameof(PlaySettings.DoPlaySettingsGlobalControls))]
public static class ReefNurseryTogglePatch
{
    public static void Postfix(WidgetRow row, bool worldView)
    {
        if (!worldView) ReefNurseryOverlay.DoToggle(row);
    }
}

// Adds the nursery's lines to vanilla's bottom-left mouseover readout. Its line offset is a local, so a postfix can't place
// them: this calls ReefNurseryOverlay.DrawReadout with that local before the method's last GUI.color = Color.white. If the
// method no longer looks as expected, it logs one warning and leaves the method as it is.
[HarmonyPatch(typeof(MouseoverReadout), nameof(MouseoverReadout.MouseoverReadoutOnGUI))]
public static class ReefNurseryReadoutPatch
{
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = new List<CodeInstruction>(instructions);
        MethodInfo getWhite = AccessTools.PropertyGetter(typeof(Color), nameof(Color.white));
        MethodInfo setColor = AccessTools.PropertySetter(typeof(GUI), nameof(GUI.color));
        // The offset: the local each line adds 19 to (ldc.r4 19, add, stloc).
        int offset = -1;
        for (int i = 0; i + 2 < code.Count; i++)
            if (code[i].opcode == OpCodes.Ldc_R4 && code[i].operand is float step && step == 19f && code[i + 1].opcode == OpCodes.Add && code[i + 2].IsStloc())
                offset = code[i + 2].LocalIndex();
        // The last GUI.color = Color.white, at the end of the method.
        int insertAt = -1;
        for (int i = code.Count - 2; i >= 0; i--)
            if (code[i].Calls(getWhite) && code[i + 1].Calls(setColor))
            {
                insertAt = i;
                break;
            }
        if (offset < 0 || insertAt < 0)
        {
            Log.Warning("[Spearfishing] MouseoverReadout.MouseoverReadoutOnGUI has changed; the reef nursery's progress is left out of the mouseover readout."); // not translated
            return code;
        }
        var call = new List<CodeInstruction>
        {
            CodeInstruction.LoadLocal(offset, useAddress: true),
            new(OpCodes.Call, AccessTools.Method(typeof(ReefNurseryOverlay), nameof(ReefNurseryOverlay.DrawReadout))),
        };
        // Branches that jumped to GUI.color = Color.white now land on the call first.
        call[0].labels.AddRange(code[insertAt].labels);
        code[insertAt].labels.Clear();
        code.InsertRange(insertAt, call);
        Applied = true;
        return code;
    }

    // True once the readout carries the nursery's lines; for the developer tests.
    public static bool Applied { get; private set; }
}
