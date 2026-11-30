# Require Waves API 2 for the over-veil queues and the swimmer check

Amended by ADR 0026: soft surf's `ShoreField` read, named below, now uses `WavesApi.Shore(map)` (API version 4), required of soft surf alone.

Amends ADR 0011 and ADR 0018. Decided with the author on 2026-11-22, after Waves' author answered our list of requests.

Waves 1.3.3 and Living Waters 1.4.2 bring API version 2. Each keeps four render queues free right above its veil (`WavesApi.OverVeilQueue` and `LivingWatersApi.OverVeilQueue`, with `OverVeilQueueCount` beside each). Nothing of theirs draws there, and their surf still draws over them. `WavesApi.DrawsSwimmer(pawn)` says whether Waves draws a pawn swimming right now.

These replace three of ADR 0011's internals: `WaveMaterials.VeilTurned` and the shift of Waves' surf materials up a queue, `RiverMaterials.Veil` and the shift of Living Waters' water materials, and the `Patch_Pawn_Swimming` type check. Spearfishing no longer changes the render queue of any Waves or Living Waters material.

- **Waves:** Spearfishing requires Waves 1.3.3 or later. The "Waves API" feature checks `Version >= 2`, and its one warning names Waves 1.3.3. There is no fallback for older versions: Spearfishing isn't published yet.
- **Living Waters** stays optional. On a version older than 1.4.2 the feature for art over its veil turns off with one warning naming 1.4.2, and the art stays at its `UnderwaterQueue`, under the veil.
- **Soft surf** fits the four free queues: the dive art takes the first, then soft surf's veil, foam and swell. It stops moving Waves' surf materials and only blanks their textures (ADR 0018). It still reads `ShoreField` and `SectionLayer_Waves`' layout methods, behind its version gate and circuit breaker: Waves' author is holding off on a public shore layout and asked to be told of a specific case that needs it.
- **Release gate:** the author counts Waves' author's reply as clearing ADR 0018's gate on shipping soft surf.
- **Lake surface (found in ticket 50):** API 2's free queues sit under Living Waters' lake surface (ripples, gusts, sun glints), and its ice follows the surface at once, so lake art keeps reading the surface materials in `RiverMaterials` and moving Living Waters' layers above them up by one. That shift is the one exception to the sentence above, kept so the lake look approved on 2026-11-21 does not change. A free queue above the lake surface in Living Waters' API would replace it. On 2026-11-23 the user chose to keep the shift for now and ask Living Waters' author for that queue.

## Considered Options

- Use API 2 when present and keep today's reflection for older versions: two paths to keep and test for a mod that isn't published.
- Keep shifting Waves' surf materials while soft surf is on, for a fifth queue: soft surf's spare gap queue holds nothing, so four are enough.
