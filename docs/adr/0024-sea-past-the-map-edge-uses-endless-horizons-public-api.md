# Sea past the map edge uses Endless Horizon's public API

Supersedes ADR 0021. Decided with the author on 2026-11-23.

Endless Horizon 1.0.0.4 ships a public API, version 1, frozen: later versions only add. Its author asked us to move onto it, because 1.0.0.4 breaks ADR 0021's internals. What players see is unchanged: soft surf (all four layers, while applied), reef and kelp carry on past the map edge under Endless Horizon's fog, and any error falls back to the hard edge with one warning.

- **Binds by name, never compiles against it.** `HorizonBridge` resolves `EndlessHorizon.Api.*` once into delegates, as the Waves bridge does (ADR 0011, 0020). The checks are `HorizonInfo.Version >= 1` and `HorizonInfo.Has("waves.shore")`, never a release number. Endless Horizon older than 1.0.0.4 has no API types: the extension stays off with one warning naming 1.0.0.4.
- **Patches nothing in another mod again.** The `Learn` postfix, the held shore layouts, `WithShore`, the `DrawClippers` and `Map.Dispose` patches, `HorizonVersion` and its tested range, `EdgeStripLayout`, the stand-in sections and the `simulateHorizonVersion` setting are gone, with no fallback path. Endless Horizon creates, regenerates, draws and frees registered layers itself, over its own strips.
- **Layers register once, at startup.** Registration closes when the first ring of any map builds, so all edge layers register unconditionally and everything decided later goes through `wanted` and `Visible`. Soft surf's four layers use the `waves.shore` scope and join the map's border sections (`joinMapEdge`), so surf meets the strips with no seam. Reef and kelp use no scope.
- **Reef beyond the edge follows the ring being built.** A build step lays out `EdgeReefLayout` into a pending ring, and the floor layers read pending while Endless Horizon is building and current otherwise. The layout rules are ADR 0021's, unchanged.
- **Keeps the all-off breaker** (ADR 0018's pattern). Endless Horizon logs a red error and turns off only the registration that threw, which would leave half of our edge drawn. So every callback we hand it catches its own exceptions, calls `TripHorizon` and returns normally, and a trip makes `wanted` and `Visible` false and asks Endless Horizon to refresh so it frees our layers. Soft surf on a strip still routes to this breaker, never `SoftSurf.Guard`, and map layers that read the edge still ask through `AskFromMap`. `EdgeChanged` is raised from a `before` draw-stage callback, never during the change.
- **Frames are disabled sub-meshes.** Endless Horizon frees a layer by destroying its sub-meshes and never calls `Dispose`. Soft surf's foam frames and kelp's sway frames are therefore sub-meshes marked disabled, so that free destroys them, and neither layer is `IDisposable`.

Endless Horizon's source is MIT licensed. Reading it is fine, but we copy none of it.

## Considered Options

- Keep the internals beside the API for older versions: Workshop players update automatically, so it keeps fragile code alive for little gain, and ADR 0021 said to keep no second path.
- Let Endless Horizon's own failure handling stand (it turns off only the failing registration): a half-drawn edge, with surf but no reef or the reverse.
- Keep the frames as separate meshes freed by `Dispose`: they leak on every ring rebuild, since Endless Horizon never calls it.
