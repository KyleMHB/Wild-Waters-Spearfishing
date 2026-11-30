# The reef nursery grows from a starter

Supersedes ADR 0023 and amends ADR 0022. The reef nursery is the only way a player makes new reef or kelp. It grows from one expensive **starter** that the player places inside it. The frames around the starter are placed by the nursery and built by divers, ring by ring.

- **Starter:** a building the player places inside the reef nursery, for 150 steel, after Spearfishing and Smithing. While it is a blueprint or a frame, a button switches it between reef and kelp. Kelp is offered only where map generation would place it (`GenStep_Reef.KelpFor`) and takes that map's colour. Once it is built the kind is fixed. A built starter turns its cell into its kind after 15 days.
- **Rings:** a nursery cell grown from a starter, or from a frame, is **grown floor**. On its hourly tick, the nursery places a frame blueprint on each bare painted cell next to grown floor (orthogonally). The frame takes that neighbour's kind. A built frame turns its cell into its kind 7 days after it is built, so the nursery grows outward one ring at a time. Nothing needs tending after a frame is built.
- **Frames:** 20 steel each. The player can't place them by hand: the artificial reef leaves the Architect menu, and only the nursery places it.
- **Divers build:** a diver builds starters and frames (Spearfishing work), not a constructor. Delivering the steel stays vanilla, done by constructors. Amended 2026-11-23: building either needs Construction 12 (`constructionSkillPrerequisite`), decided by the author. Vanilla applies the same requirement to delivery, so the steel also needs a Construction 12 constructor; the author kept that.
- **Settings:** the starter's cost and growth time, and the frame's cost and growth time, are mod settings, defaulting to 150 steel, 15 days, 20 steel and 7 days.
- **One source:** growth comes only from a starter. Natural reef and kelp next to the nursery never grow into it, and grown floor never spreads on its own. The nursery's free spread is gone.
- **Two starters:** each grows until it meets the other's grown floor. A cell next to both kinds takes whichever kind places its blueprint first. Nothing forbids two starters in one painted area.
- **Painting:** the nursery is painted with one tool and no kind, plus the clear tool. The starter decides the kind.

We chose this after the author reviewed ADR 0023's design (2026-11-23). Hand-placed frames, seeding, per-cell kinds and a free spread were four ideas to learn for one result. One starter in one painted area, growing ring by ring, gives the player a single thing to plan: where to put the starter. The starter's cost buys the start of a reef where none exists, and the rings spend steel gradually as divers build them.

## Consequences

- Seeding goes. `WorkGiver_RestoreSeaFloor`, `JobDriver_RestoreSeaFloor` and their defs are removed. There are no saves with ADR 0023's frames or a nursery (the author, 2026-11-23), so no defName is kept for loading.
- `RestorationSpread` and the spread timer go. The restored-cell set stays as grown floor, because it decides where the nursery places frames and how ticket 09's overlay shades cells.
- The nursery grid goes back to a bool per cell. The per-cell frame kind plan in `MapComponent_FishStock` stays: the nursery sets it from the neighbour when it places a frame, and the starter carries its kind the same way.
- The kind switch on frames goes. It stays on the starter's blueprint and frame only.
- Vanilla constructors skip these two buildings' construction, and a Spearfishing work giver builds them under the dive safety checks. That is a Harmony patch on vanilla's construction work givers, limited to these defs.
- The starter reuses the artificial reef's art until the author picks its own.
- Turning fish stock management off cancels starters and frames as it does today (`ManagementOnly`) and clears the nursery. Grown floor stays.
- Removing the mod stays as ADR 0009 describes: the starter and frame are vanilla classes with this mod's defs.

## Considered Options

- **ADR 0023 as built:** hand-placed frames of a chosen kind, seeding by divers and a nursery painted by kind that places frames next to same-kind floor. It worked, but it had four ideas where one does.
- **The nursery seeds itself:** it places one frame where it has nothing to grow from. That needs a rule for where the first cell goes, and it gives up the player's choice of the centre.
- **Free rings:** the starter's steel pays for everything and the rings cost nothing. The author kept a frame cost so a large nursery is still an investment.
- **Natural reef as a source:** a nursery painted next to natural reef grows from it for free. The author kept one source to keep it simple.
