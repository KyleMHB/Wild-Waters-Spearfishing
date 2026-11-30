# Soft surf reads Waves internals, behind a version gate and a circuit breaker

Amended by ADR 0020: soft surf draws in Waves' free queues over its veil (API 2) and no longer shifts Waves' surf materials; the version range is now 1.3.3 to 1.3.4, and the release gate is cleared.

Amended by ADR 0026: the `ShoreField` read below now goes through the public `WavesApi.Shore(map)` (API version 4, Waves 1.5.0), and the tested range is 1.5.0 to 1.5.1. The materials, `SectionLayer_Waves` methods, gate and breaker stand.

Amends ADR 0011: soft surf is a further internal with no API equivalent, beside the queue above Waves' shore veil, Living Waters' veil and the `Pawn.Swimming` check. Decided in the soft surf spec (`.scratch/soft-surf/spec.md`), 2026-11-21.

Soft surf is a setting, on by default since 2026-11-30 (it was opt-in before), that hides Waves' own sea surf and draws a softer one in its place (GLOSSARY: "Soft surf"). Waves' public API has nothing for restyling its surf, so soft surf alone among bridge features depends on Waves internals well beyond ADR 0011's list. All of them live in `Source/Waves/WavesBridge.Surf.cs` under the "soft surf" `BridgeFeature`:

- The six surf materials in `WaveMaterials`: `Veil`, `VeilTurned`, `Lace`, `LaceTurned`, `Roller` and `RollerTurned`. Soft surf gives these exact instances a blank texture while applied and puts their shipped textures back when it is removed.
- `ShoreField`, the distance-to-shore layout Waves' surf follows: `For(Map)`, `WaveDistance`, `Corner`, `Strength`, `AlongFirstDirection`, `WaveSlope`, `Reach`, `Covered` and `HasRow`.
- `SectionLayer_Waves`' static layout methods: `ShoreUv`, `ShoreTurnedUv`, `LaceUv`, `LaceTurnedUv`, `LaceAlpha`, `PatchLace`, `VeilAlpha`, `RollerAlpha` and `WaterColor`.

Soft surf also assumes two things about Waves' layout that no member lookup can see: one repeat of its surf texture is 48 cells of distance from the shore (`WavesBridge.SurfRepeatCells`, which soft surf's art is drawn to), and `ShoreUv`'s v is linear in the distance, so the UV at distance 0 gives the crest wobble (`WavesBridge.SurfWobble`). The version gate covers both, and before applying, `SetSoftSurf` checks that `ShoreUv` moves v by exactly half and one repeat over 24 and 48 cells; otherwise it trips the circuit breaker.

Calling Waves' own layout methods keeps soft surf's layers in step with Waves' rollers without copying Waves' code, and soft surf reads Waves' textures at runtime instead of shipping copies. Nothing in Waves' files changes and Harmony patches nothing in Waves, so with the setting off, or Spearfishing removed, Waves looks exactly as it ships.

This is acceptable because soft surf is optional and only changes the look: no gameplay reads it, and the worst a broken internal can do is show Waves' own surf. Three fallbacks make sure it does that and nothing worse:

- **Missing internals.** Any member missing or of another type turns the feature off at load with one bridge warning, and the setting row is greyed with a reason.
- **Version gate.** Soft surf applies itself only on the Waves versions it was tested with (`SoftSurfTestedFrom` to `SoftSurfTestedTo`, now 1.3.1 to 1.3.4). This covers a member that keeps its name and signature but changes what it does. On another version a saved "on" is not applied. The row names the version and says it is untested, and ticking it opts in for that Waves version only.
- **Circuit breaker.** An exception in any soft surf layer or per-frame sync, or a hidden material that Waves has replaced or given a texture again (checked once a frame), turns soft surf off for the session through `WavesBridge.TripSoftSurf`. That restores Waves' textures, logs one warning that names Spearfishing, and shows the player one message. The saved setting stays on, so the next launch tries again.

## Consequences

- Confirming a new Waves version is a one-line change to `SoftSurfTestedTo`, after the `spearfishing-surf` batch passes on it.
- Bug reports about soft surf name Spearfishing (the trip warning and the setting's own text), so Waves' author is not sent reports about art they did not make.
- The render-queue shift above Waves' veil (ADR 0011's first internal) applies whether or not soft surf is on, since the dive art relies on it.
- Soft surf costs nothing while off: its four section layers build no mesh unless it is applied.
- If Waves' author adds a public surf hook (for example a way to hide or restyle the veil, lace and rollers, and read the shore layout), soft surf moves onto it and drops these internals, the version gate and the rebuild check, as ADR 0011 did for swimming.
- Release is gated on Waves' author not objecting to Spearfishing shipping a restyle of Waves' surf. If they object, the setting stays developer-only.

## Considered Options

- Keep it a developer debug action only (the `waves-surf-showcase` branch): no risk to players, but players can't use it.
- Patch Waves' surf layer with Harmony: harder to undo cleanly, breaks the bridge's no-patches rule, and a broken patch would break Waves' own surf instead of falling back to it.
- Copy Waves' surf layout into Spearfishing: no dependency on internals, but copies code that has no stated licence, and drifts out of step with Waves' rollers.
- Rely on missing-member checks alone: misses a Waves update that keeps names and signatures but changes what they do, such as rebuilt materials drawing both surfs at once.
