using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using UnityEngine;
using Verse;

namespace Spearfishing.DevTests;

// Expected behaviour: diving genes ticket 06, part 2. The nictitating membrane, gills and enlarged spleen each show the mod's
// own icon from Textures/UI/Icons/Genes, no longer vanilla's webbed phalanges. A screenshot of the xenotype editor with the
// three selected beside vanilla's webbed phalanges is saved for the author. Vanilla opens the editor only in
// starting-pawn setup, but it reads that setup's request only on accept, so it opens on a colony map and is closed unaccepted.
public partial class GenesBatch
{
    private const string IconsId = "spearfishing.genes-icons"; // not translated

    private static readonly (string gene, string icon)[] IconRows =
    {
        ("Spearfishing_NictitatingMembrane", "UI/Icons/Genes/Spearfishing_NictitatingMembrane"), // not translated
        ("Spearfishing_Gills", "UI/Icons/Genes/Spearfishing_Gills"), // not translated
        ("Spearfishing_EnlargedSpleen", "UI/Icons/Genes/Spearfishing_EnlargedSpleen"), // not translated
    };

    private static IEnumerable<Wait> Icons(BatchContext ctx)
    {
        var rows = IconRows.Select(r => (r.icon, def: DefDatabase<GeneDef>.GetNamedSilentFail(r.gene),
            tex: ContentFinder<Texture2D>.Get(r.icon, reportFailure: false))).ToList();
        var webbed = DefDatabase<GeneDef>.GetNamedSilentFail("WebbedPhalanges"); // not translated
        if (!Kit.Require(ctx, IconsId, (rows.All(r => r.def != null), "the three diving gene defs are loaded"),
                (rows.All(r => r.tex != null), "the three gene icon textures loaded"), (webbed != null, "Biotech's WebbedPhalanges gene is loaded")))
            yield break;

        var dialog = new Dialog_CreateXenotype(0, null);
        var selected = (List<GeneDef>)AccessTools.Field(typeof(Dialog_CreateXenotype), "selectedGenes").GetValue(dialog);
        selected.AddRange(rows.Select(r => r.def));
        selected.Add(webbed);
        AccessTools.Method(typeof(Dialog_CreateXenotype), "OnGenesChanged").Invoke(dialog, null);
        Find.Selector.ClearSelection();
        Find.WindowStack.Add(dialog);
        yield return Wait.Frames(30);
        string shot = ReefBatch.Capture(MapScreenshot.RunDir(), "gene-icons-xenotype-editor");
        for (int i = 0; i < 300 && !IconShotWritten(shot); i++) yield return Wait.Frames(1);
        dialog.Close(doCloseSound: false);
        yield return Wait.Frames(2);

        ctx.Setup($"Developer opened the xenotype editor with the three diving genes and webbed phalanges selected; screenshot: {shot}"); // not translated
        var builder = ctx.Begin(IconsId);
        foreach (var r in rows)
            builder.Expect(r.def.defName, r.icon).Observe(r.def.defName, r.def.Icon == r.tex ? r.icon : r.def.Icon?.name ?? "missing");
        builder.Observe("screenshotWritten", IconShotWritten(shot))
            .Check(rows.All(r => r.def.Icon == r.tex && r.def.Icon != webbed.Icon) && rows.Select(r => r.tex).Distinct().Count() == 3 && IconShotWritten(shot),
                "a diving gene does not show its own icon, still shows webbed phalanges, or the screenshot was not written");
    }

    private static bool IconShotWritten(string path) => File.Exists(path) && new FileInfo(path).Length > 0;
}
