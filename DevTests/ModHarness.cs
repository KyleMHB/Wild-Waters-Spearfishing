using System;
using System.Collections.Generic;
using System.Linq;
using RimWorldDevTests;
using Verse;

namespace Spearfishing.DevTests;

public sealed class ModHarness : HarnessSettings
{
    public override string DisplayName => "Spearfishing";
    public override string ArgPrefix => "spear";
    public override string PackageId => "kylemhb.wildwaters.spearfishing";
    public override Type ProductionType => typeof(SpearfishingMod);
    public override string IdentityPrefix => "SpearTest-";
    public override string EvidenceFolder => "SpearfishingTests";
    public override string ColonyName => "Spearfishing Test Colony";
    public override string[] RuntimeFolders => new[] { "About", "1.6", "1.7", "Defs", "Patches", "Languages", "Textures", "Mods" };
    public override string[] RuntimeFiles => new[] { "LoadFolders.xml" };
    // Every batch ends with a screenshot of its map (MapScreenshot).
    public override IEnumerable<Batch> CreateBatches() => Batches().Select(b => (Batch)new MapScreenshot(b));

    private static IEnumerable<Batch> Batches() => new Batch[] { new ZoneBatch(), new ReefBatch(), new FinsBatch(), new TripBatch(), new CatchRateBatch(), new ReefGenBatch(), new OdysseyBatch(), new ExitsBatch(), new WideZoneBatch(), new VisualsBatch(), new VisualsSlowBatch(), new GearBatch(), new BuoyBatch(), new WetsuitBatch(), new DiveKitBatch(), new HygieneBatch(), new RecreationBatch(), new FreshwaterBatch(), new PerformanceBatch(), new SaveRemovalBatch(), new SoundsBatch(), new SharkBatch(), new RestorationBatch(), new HatcheryBatch(), new ArtificialReefBatch(), new ThreatsBatch(), new PredatorsBatch(), new SurfBatch(),
        // Each runs only under its own mod set (--mods), whose settings simulate missing Waves targets, so none is in run-all.
        new WavesNoSeaBatch(), new WavesNoSwimmingSettingBatch(), new WavesNoHooksBatch(), new WavesNoApiBatch(), new WavesNoSurfBatch(), new WavesOldLivingWatersBatch(),
        // Needs Living Waters loaded (--mods living-waters).
        new LivingWatersBatch(),
        // Horizon-edge ticket 01: its Endless Horizon cases run with --mods endless-horizon, its case without it in run-all.
        new HorizonBatch(),
        // Needs Biotech loaded (--mods biotech).
        new GenesBatch(),
        // Ticket 31's promo director: not in run-all; filmed by tools/spear_test.py promo.
        new PromoBatch(), new PromoBatch("shoals", PromoBatch.ShoalShots), new PromoBatch("kelp"), new PromoBatch("surf"),
        new PromoBatch(PromoBatch.SurfClipShot),
        // Readability ticket 01's stringer clip for the devlog: not in run-all or the full promo.
        new PromoBatch("stringer"),
        // The gear tiers look check (stills and a shark clip for the user's approval): not in run-all.
        new GearLookBatch(), new GearLookBatch(speargunsOnly: true),
        // Ticket 43's urchin barren look check (stills of the deployed art and any candidates): not in run-all.
        new UrchinLookBatch(),
        // Ticket 42's predator fish stills over sea, lake and river: not in run-all.
        new PredatorLookBatch(),
        // Ticket 44's stills of the buoy beside a pawn floating home: not in run-all.
        new BuoyLookBatch(),
        // The nursery (hatchery) art beside vanilla production buildings, deployed and candidates: not in run-all.
        new NurseryLookBatch(),
        // The artificial reef's stages under the water, deployed and candidates: not in run-all.
        new ReefLookBatch(),
        // Ticket 48's stills of two zones over ocean in vanilla's fishing colours and the mod's blues: not in run-all.
        new ZoneLookBatch(),
        // Readability ticket 02's before and after stills of the depth fade over a deep lake, a river and the deep sea: not in run-all.
        new DepthFadeLookBatch(),
        // Readability ticket 03's catch look options, filmed with --record: not in run-all.
        new CatchLookBatch(),
        // Readability ticket 01's stills of the stringer at each stage, on land and afloat: not in run-all.
        new StringerLookBatch() }.Concat(PromoBatch.AllShots.Select(s => new PromoBatch(s)));
    // Frames the promo's shots (PromoCamera does nothing unless a promo shot has set a target).
    public override void OnFrame() => PromoCamera.Frame();
    // Pawn facing under the paused runner is the shared harness's job (Runner.UpdateRotations after each tick, ticket 33).
    public override void MaintainSetup(BatchContext context)
    {
        // Gear tiers ticket 11: no batch but the shark batch meets a shark, so a bite never empties another case's stringer.
        // The rolls are seeded, so at 0 they leave the game's random sequence where it was.
        if (!SharkBatch.Active) SharkEncounter.ForcedChance = 0f;
    }

    public override IEnumerable<string> RunAll => new[] { "spearfishing-zone", "spearfishing-reef", "spearfishing-fins", "spearfishing-trip", "spearfishing-catch-rate", "spearfishing-reefgen", "spearfishing-exits", "spearfishing-wide-zone", "spearfishing-visuals", "spearfishing-visuals-slow", "spearfishing-gear", "spearfishing-buoy", "spearfishing-wetsuit", "spearfishing-dive-kit", "spearfishing-hygiene", "spearfishing-recreation", "spearfishing-freshwater", "spearfishing-performance", "spearfishing-save-removal", "spearfishing-sounds", "spearfishing-shark", "spearfishing-restoration", "spearfishing-hatchery", "spearfishing-artificial-reef", "spearfishing-threats", "spearfishing-predators", "spearfishing-surf", "spearfishing-horizon" };
}
