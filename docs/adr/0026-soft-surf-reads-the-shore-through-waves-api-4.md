# Soft surf reads the shore through Waves API 4

Amends ADR 0018 and ADR 0020. Decided with the author on 2026-11-26, from `.scratch/waves-shore-api/findings.md`.

Waves 1.5.0 adds API version 4: `WavesApi.Shore(map)` returns a read-only `ShoreLayout`, the shore as Waves lays its waves along it (`WaveDistance`, `Corner`, `Strength`, `AlongFirstDirection`, `WaveSlope`, `Reach`, `Covered`, `HasRow` and more). Waves' author added it to answer ADR 0020's request for a public shore layout. Soft surf now reads these through it instead of the private `ShoreField`.

- **Binding.** `WavesBridge.Surf.cs` binds `Shore` and the layout's members by name into delegates, as the rest of the bridge does, under a "Waves shore layout" `BridgeFeature` that soft surf requires. No compile-time reference to `RimWorldWaves.dll`.
- **Version.** Only soft surf needs API version 4. Every other feature keeps working on Waves 1.3.3 with API 2, so the mod's minimum is unchanged. On an older Waves soft surf is off with one developer warning that names Waves 1.5.0.
- **What stays private.** The six surf materials, `SectionLayer_Waves`' UV, alpha and colour methods, `CheckSurfUvScale`, the version gate and the circuit breaker are as ADR 0018 describes. The API lists none of them, so ADR 0018's condition for dropping them is not met. The tested range is now 1.5.0 to 1.5.1 (1.5.1 checked 2026-11-30): the API says its values follow how Waves looks, so the gate stays exact.
- **Beyond the map edge.** Spearfishing does not call `AddShoreBeyondMap`. That is Endless Horizon's job, which knows the terrain past the edge. `Shore(map)` reads whatever it answers, and the `waves.shore` scope on soft surf's edge layers stays as it is.
- **Not done.** The layout's `Version` and `LocalVersion` rebuild signals, and reading `IsSea` and `Distance` for the swell field, are separate changes.
