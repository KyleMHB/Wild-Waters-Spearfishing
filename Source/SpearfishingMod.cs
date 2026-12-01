using HarmonyLib;
using UnityEngine;
using Verse;

namespace Spearfishing;

public class SpearfishingMod : Mod
{
    public const string HarmonyId = "kylemhb.wildwaters.spearfishing";

    public static SpearfishingSettings Settings { get; private set; }

    // This mod's content, by which its own apparel is told from other mods' (DiveKit).
    public static ModContentPack Pack { get; private set; }

    public SpearfishingMod(ModContentPack content) : base(content)
    {
        Settings = GetSettings<SpearfishingSettings>();
        Pack = content;
        var harmony = new Harmony(HarmonyId);
        // Waves loads first (About.xml loadAfter), so its assembly is present when the bridge resolves its members.
        WavesBridge.Initialize();
        // Endless Horizon's API is bound and the edge registered later, at startup (HorizonStartup).
        ReefBeyondEdge.Initialize();
        ZoneSaveSplit.Initialize(harmony);
        JobSaveSplit.Initialize(harmony, content.PackageId);
        harmony.PatchAll(typeof(SpearfishingMod).Assembly);
    }

    public override string SettingsCategory() => Content.Name;

    public override void DoSettingsWindowContents(Rect inRect) => Settings.Draw(inRect);

    // Writes the nursery's steel costs into the defs once more as the settings are saved (NurserySettings.Apply).
    public override void WriteSettings()
    {
        base.WriteSettings();
        NurserySettings.Apply();
    }
}
