# Restoration is a painted reef nursery, not cell designations

Amends fish recovery ticket 03: "Restore sea floor" no longer places a vanilla cell designation (`Spearfishing_RestoreSeaFloor`) on each cell.

Habitat restoration is marked with a **reef nursery**: one painted area of bare sea floor per map. It is drawn as a tinted overlay, the way vanilla draws the home area, while its tools are selected. Divers restore nursery cells beside reef or kelp, and restored floor spreads only into nursery cells. The rules from ticket 03 (Plants work, neighbour's kind, one spread per 15 days, never from natural or artificial reef) are unchanged. Only where the marked cells come from changes.

The nursery is a per-cell grid in `MapComponent_FishStock`, like the reef grid (ADR 0008). It is drawn with vanilla's `CellBoolDrawer`. It is not a vanilla `Area` in the `AreaManager` and not a `Zone`.

We chose this because the marks behave like a persistent area, not an order. A marked cell with no reef or kelp beside it can wait for months. Spreading is limited to marked cells, so a player paints the nursery once and leaves it. Per-cell designation icons turn a large nursery into a field of icons over the water. A designation also has nowhere to show progress. Vanilla makes the same split for sowing: one-off orders are designations, and lasting growing ground is a painted zone.

## Consequences

- One overlay replaces per-cell icons. The designation mark texture (`Textures/Designations/Spearfishing_RestoreSeaFloor.png`, ticket 06) is no longer drawn. The order icon stays for the tools.
- Painting and erasing are two tools, "Expand reef nursery" and "Clear reef nursery", like vanilla's home area tools. Painting keeps the order's rules: bare sea floor of fishing ocean only, after Spearfishing research, with fish stock management on.
- The nursery overlaps spearfishing zones and every other zone or area, so players can restore where they fish.
- Progress shows in the cell's mouseover readout: the nursery's restored and waiting cell counts and the time to its next spread. There is no inspect panel, because the overlay can't be selected.
- Turning fish stock management off clears the nursery, as it cleared the designations (ADR 0015, revised). Restored floor and its spread timers stay, as before.
- Removing the mod stays safe without a save split. The nursery is saved with the component, which a save without the mod already drops whole. The missing-designation error ticket 03 accepted goes away for saves with no old marks.
- Saves with old marks convert them: on load, each `Spearfishing_RestoreSeaFloor` designation becomes a nursery cell and is removed. The designation def stays in `Defs` so these saves load without errors, but nothing places it any more.

## Considered Options

- **Keep cell designations.** Nothing to build, but the icon clutter remains, there is nowhere to show progress, and a painted area keeps working like an order.
- **A custom `Zone`.** Selectable, with an inspect panel. But vanilla's zone grid holds one zone per cell, so a nursery couldn't sit under a spearfishing zone, which is where players will want it. It would also need ADR 0009's save split.
- **A vanilla `Area` subclass in `AreaManager`.** This gets vanilla's area drawing and tools. But `AreaManager.ExposeData` loads its list with `LookMode.Deep`, so without the mod the missing class loads as null. `UpdateAllAreasLinks` (on load) and `AreaManagerUpdate` (every frame) then dereference it. That needs an ADR 0009-style split on `AreaManager.ExposeData`, which is a Harmony patch our own grid doesn't need. Checked against RimWorld 1.7.5014's decompiled `AreaManager` and `Area`, 2026-11-23.

## Amendment, 2026-11-23: draw-only patches are allowed

The rule against patching is about save data: the nursery never goes into `AreaManager`, `ZoneManager` or the designation manager, so removing the mod stays error-free. After the author's playtest of ticket 08, where a painted nursery couldn't be seen again without selecting a tool, ticket 09 adds two Harmony patches that touch nothing saved: a postfix that adds a "show reef nursery" button to vanilla's map overlay toggles, and a patch that adds the nursery's progress to vanilla's bottom-left mouseover readout. The readout patch is a transpiler, because the readout's line offset is a local: it inserts one call before the method's last `GUI.color = Color.white`, and if the method no longer matches it logs one warning and leaves it unchanged. The toggle and the overlay's opacity are mod settings, not save data. The nursery is now drawn by default, with restored cells shaded fainter than waiting ones. The cursor readout beside the nursery tools is gone, since the bottom-left readout shows the same lines whether or not a tool is selected.

Amended by ADR 0023: labour-only restoration is merged into the artificial reef, and the nursery is painted by kind.
