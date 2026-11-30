# Restoration merges into the artificial reef

Superseded by ADR 0025.

Amends ADR 0022 and fish recovery tickets 02 and 03. Labour-only restoration is gone. Every new reef or kelp cell a player makes starts as an **artificial reef**: a steel frame that a constructor builds and that grows into its cell's floor.

- **Kind:** each frame grows into a chosen kind, reef or kelp. Reef is offered on every map. Kelp is offered only where map generation would place it: average yearly temperature under 22°C, brown under 15°C and olive from 15 to 22°C (`GenStep_Reef.KelpFor`). It always takes that map's colour. A hand-placed frame defaults to reef, and a button on its blueprint, frame or building switches the kind, for a whole selection at once.
- **Growth:** a frame turns into its kind after 15 days, with no neighbour needed, so a map with no reef or kelp can always start some.
- **Seeding:** a built frame next to floor of its own kind (orthogonally) can be **seeded**. A diver ties on cuttings from that neighbour (Spearfishing work, Plants), and a seeded frame turns after 7 days of growth in total, or at once if it has already grown that long. This is the diver's job that restoration used to be.
- **Cost:** 40 steel per frame, as before, after the Spearfishing and Smithing research.
- **Reef nursery:** the nursery is painted with a kind (reef or kelp), cell by cell. On its own, it places frame blueprints of the painted kind only on cells next to floor of that kind, so it grows outward and spends steel gradually. Frames anywhere else are placed by hand.
- **Spreading:** a frame that finishes inside the nursery joins restored floor, and restored floor spreads for free, about every 15 days, only into bare nursery cells painted its own kind. A frame finishing outside the nursery never spreads, as the artificial reef never did.

We chose this after the author's playtest of ticket 08. A diver turning sea floor into reef with no materials and nothing on the map read as building without frames, and the author expected restoration to need a steel frame. Giving restoration its own frame with the reef's art, cost and growth time would have left two buildings that look and act almost the same. One frame, with a painted area that places it and a neighbour that speeds it, keeps one thing to learn. The kind is chosen where the player plans, on the map, and the climate rule means a cold map with no kelp yet can still grow some.

## Consequences

- `WorkGiver_RestoreSeaFloor` and its job become the seeding job: they target a built, unseeded frame with a same-kind neighbour, not a bare cell. Nothing turns a cell into reef or kelp without a frame any more, except the free spread.
- The frame's kind is planned per cell in `MapComponent_FishStock`, not on the blueprint, frame or building, so it carries from blueprint to frame to building and to the finished floor without patching vanilla's construction. The building keeps its seeded flag and growth in its comp.
- "Natural reef and artificial reef never spread" no longer holds for frames inside the nursery. Natural reef and kelp, and frames outside the nursery, still never spread.
- The nursery grid stores a kind per cell instead of a bool. There are no saves with a nursery yet (the author, 2026-11-23), so no conversion is needed. Saves with ticket 03's old designations still convert, to reef.
- The artificial reef's art serves every frame. Kelp frames reuse it unchanged.
- Removing the mod stays as ADR 0009 and ticket 02 describe: blueprints, frames and buildings are vanilla classes with this mod's def, and the per-cell plan and the nursery leave with the component.

## Considered Options

- **Keep labour-only restoration and the artificial reef side by side.** No work, but restoration reads as building without frames, which the author found wrong in play.
- **A separate nursery frame** with its own cost and art. With the author's answers (two jobs, 15 days, the reef's art) it was the artificial reef again under another name.
- **Steel per restored cell with no object.** Cheap to build, but leaves nothing on the map to show the work.
- **Kelp only next to existing kelp.** A cold map with no kelp, such as a small coast or an older save, could then never get any.
- **Auto blueprints on every nursery cell.** Simple, but one large paint could ask for thousands of steel at once.
