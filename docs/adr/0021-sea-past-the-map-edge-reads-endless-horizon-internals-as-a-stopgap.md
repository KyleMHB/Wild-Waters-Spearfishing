# Soft surf, reef and kelp past the map edge read Endless Horizon internals, as a stopgap

Amends ADR 0018. Decided with the author on 2026-11-22.

Superseded by ADR 0024: Endless Horizon 1.0.0.4 shipped the public API this record waited for, and the bridge uses it. The patch, the internals and the version gate below are gone.

Endless Horizon (`jongsh.endlesshorizon`, RimWorld 1.7) draws the landscape beyond the map edge, including Waves' own sea layer, using Waves' own materials. Soft surf blanks those materials, so with soft surf on, the sea beyond the edge has no surf, and soft surf's own layers stop at the border. Reef and kelp stop there too, soft surf on or off. While Endless Horizon is active, Spearfishing continues past the edge:

- **Soft surf**, while it is applied: all four layers (veil, foam, rollers and swell), out to Endless Horizon's draw distance, under its fog.
- **Reef and kelp**, soft surf on or off. Their generator's noise seed isn't saved, so beyond the edge they are laid out again by the same rules (distance to land, rising thresholds, kelp by temperature) with new noise seeded from the map, so they are the same every load. Just past the edge, cells copy the nearest edge cell's reef or kelp, so patches that cross the edge carry on. The reef beyond the edge is built once per map load and doesn't follow barrens or restoration. A map with no reef (one from a save made before the mod) gets none beyond the edge either.

Endless Horizon has no public API. Its shore layout beyond the edge only exists while it builds its own edge layers, and nothing keeps it afterwards. Reef and kelp also need its terrain beyond the edge, which is only on its internal state. So Spearfishing:

- **Patches Endless Horizon once:** one Harmony postfix on the internal method that receives that shore layout, which only reads and keeps it. This is the first patch Spearfishing makes in another mod. Harmony still patches nothing in Waves.
- **Reads its terrain beyond the edge by reflection.**
- **Is a stopgap.** Spearfishing asks Endless Horizon's author for a public hook, and tells Waves' author this is a case for the public shore layout they asked to hear about (ADR 0020). When one ships, soft surf moves onto it and drops these internals, the patch and their version gate, with no second path kept for older versions.
- **Uses soft surf's protections:** missing members turn only the edge extension off with one warning, it applies only on the Endless Horizon versions it was tested with, and an error turns only the extension off for the session.
- **Falls back to today's hard edge.** When the extension is off, soft surf, reef and kelp on the map are unchanged and stop at the border. There is no fade.

## Considered Options

- Rebuild the shore layout beyond the edge from Endless Horizon's public terrain lookup, with no patch: copies its coast maths, which has no stated licence and drifts out of step with what it draws.
- Fade soft surf out near the edge instead: no dependency, but the coast beyond the edge still has no surf.
- Reef beyond the edge that only continues patches touching it and then fades, or mirrors the map's last cells: the first leaves bare floor past the edge, the second looks reflected on long coasts.
- Reef beyond the edge that follows barrens and restoration: needs rebuilds for every change, for scenery fading into fog.
- Keep the internals as a permanent fallback beside the hook: Workshop players update automatically, so it keeps fragile code alive for little gain.
