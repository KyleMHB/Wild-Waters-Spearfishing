# Hatchery and fry batch: approval record

**Status:** approved 2026-11-18; the hatchery was redrawn on 2026-11-20 (F4, see [Redraw](#redraw-2026-11-20-f4-replaces-c2)) and replaced on 2026-11-23 by the author's own animated tank (see [Animated tank](#animated-tank-2026-11-23-the-authors-tank-replaces-f4)), the fry pail stands. The refined hatchery C2 and fry pail A2 went into the game as `Textures/Things/Spearfishing/Building/Hatchery.png` and `Textures/Things/Spearfishing/Item/FryBatch.png`. The other candidates stay here for history.

## Pieces

- **Hatchery:** the building sprite, fixed colour, no mask. Exported at 128 px per cell, so a 2x2 is 256x256 and a 3x2 is 384x256. Only the south view is drawn, as `Graphic_Single` with `rotatable` false. If the chosen footprint needs rotation, the north and east views are derived from the picked design afterwards. The feed lid is small and neutral, so the art works for a hopper-fed building or one with its own storage; part 2 decides which.
- **Fry batch:** the carried item sprite, 128x128, `Graphic_Single`, drawSize 1, fixed colour, no mask.

## Candidates

| Key | Piece | Name | Footprint | Exported texture | Master |
| --- | --- | --- | --- | --- | --- |
| A | Hatchery | Four round tanks: one round tank per cell on a steel frame, piped to a small pump with a power light in the middle | 2x2 | `HatcheryA.png` | `HatcheryA_master.png` |
| B | Hatchery | Raceway rack: three long troughs under a header pipe, with a pump, power light and feed lid along the top | 3x2 | `HatcheryB.png` | `HatcheryB_master.png` |
| C | Hatchery | Pond tank: one large round tank with an aerator bridge to a central feeder, and a pump box in one corner | 2x2 | `HatcheryC.png` | `HatcheryC_master.png` |
| A | Fry batch | Fry pail: a steel pail of water with two fry and a wire handle | 1x1 | `FryBatchA.png` | `FryBatchA_master512.png` |
| B | Fry batch | Fry bag: a knotted clear bag, two thirds water, with two fry | 1x1 | `FryBatchB.png` | `FryBatchB_master512.png` |
| C | Fry batch | Fry tub: a low orange carry tub, open on top, with water, fry and a hand slot at each end | 1x1 | `FryBatchC.png` | `FryBatchC_master512.png` |

The candidates' files stay for history. C is superseded by C2 and A by A2 (see [Refined](#refined)); hatcheries A and B and fry batches B and C were not picked.

Measured on the exports, in vanilla terms (64 px per cell): the hatchery outline is 2.5 px (A and C) and 2.0 px (B), inside vanilla's 2–3 px for buildings. Saturation p90 is 0.60 for all three hatcheries and 0.60–0.65 for the fry batches.

## Contact sheet

`work/contact-sheets/hatchery-candidates.png` in the main checkout (ignored). It shows:

- the hatcheries at 128 px per cell on concrete;
- the hatcheries at normal zoom on soil, beside a vanilla pawn dump from `work/vanilla-ref` (sheet only, for scale);
- the fry batches at 1.5x and at game size, beside the approved raw fish and foam buoy;
- each hatchery with each fry batch beside it.

No vanilla building is on the sheet, because no extracted copy of Ludeon's art source was at hand. That comparison is pending: downloading the art source needs the author's permission.

## Source

`hatchery_art.py` in this folder draws everything procedurally with Pillow 12.3, NumPy and SciPy. No reference images, vanilla, Waves, DLC or third-party art went into the masters or exports. Its method follows the approved buoys' `buoy_art.py`: a few broad shapes, upper-left light, and a black exterior contour with black material lines. It keeps its own helpers, sized to any canvas.

- Run `python -I art/hatchery/hatchery_art.py art/hatchery E:/Coding/Rimworld/Spearfishing/work/contact-sheets/hatchery-candidates.png`. It never writes to `Textures/`.
- Building export: a uniform 1/4 Lanczos reduction of the whole footprint canvas.
- Item export: the buoys' `export(fill=100)`. It crops to the alpha bounds, scales uniformly with Lanczos so the longer side is 100 px, and centres the result on a transparent 128x128 canvas.

## Pick

2026-11-18: the author picked hatchery C and fry pail A, in their words: "hatchery c pail A but I'd like to refine them".

Asked three follow-up questions (1: hatchery C's look; 2: a darker steel frame with a small orange accent, and a larger feeder and pump/power box; 3: pail A a little smaller, tiny fry, a lighter water surface, same steel and handle), the author answered: "1 smaller fry, but mostly tha the corner light makes the big circle off centre, 2 yes, 3 yes". The extra rearing trays suggested in question 1 were not asked for and were not added.

## Refined

| Key | Refines | Change | Exported texture | Master |
| --- | --- | --- | --- | --- |
| C2 | Hatchery C | The tank is centred on the plate. The single corner pump box is replaced by two mirrored, larger pump/power boxes at 3 and 9 o'clock on the aerator bridge's ends, each with a power light, so nothing pulls the eye to a corner. Darker steel frame. Larger central feeder with an orange collar in the foam buoy's orange (203, 111, 63), the one accent. Six smaller fry. | `HatcheryC2.png` (256x256, 2x2) | `HatcheryC2_master.png` |
| A2 | Fry batch A | Same steel pail and wire handle. Lighter water surface, so it reads as water seen from above. Five tiny fry instead of two fish. Exported at fill 86 instead of 100, so its bounds are 78x86 px of 128, no taller than the raw fish stack (112x88 at the same scale). | `FryBatchA2.png` (128x128) | `FryBatchA2_master512.png` |

Measured on the exports, in vanilla terms (64 px per cell): C2's outline is 2.5 px, as C's was, inside vanilla's 2–3 px for buildings; A2's is 2.0 px. Saturation p90 is 0.60 for C2 and 0.41 for A2 (C and A were both 0.60).

Before/after sheet: `work/contact-sheets/hatchery-refined.png` in the main checkout (ignored). It shows C beside C2 and A beside A2 at 128 px per cell, and all four at game size on soil and concrete beside a vanilla pawn dump (scale only), the approved raw fish and the foam buoy, with a 2x nearest-neighbour enlargement of the game-size strip.

Run `python -I art/hatchery/hatchery_art.py art/hatchery - E:/Coding/Rimworld/Spearfishing/work/contact-sheets/hatchery-refined.png` to rebuild every candidate and the refined pair (the old candidates come out byte-identical) and the before/after sheet; `-` skips the candidates' sheet.

Hashes (SHA-256) at this version:

- `HatcheryC2.png`: `cfe057efa8fedb44d24023774c58825845c223e585bcebb915d25b1a2c776da4`
- `FryBatchA2.png`: `710cac395e9d00f7b26fed7f5e4d44839ad02481add6f018a353234e2bb5fa77`

## Approval

- **Approved:** 2026-11-18, by the author through the orchestrator: hatchery C2 and fry pail A2.
- **Author's words:** "Approve both".
- **In the game:** `HatcheryC2.png` copied unchanged to `Textures/Things/Spearfishing/Building/Hatchery.png` (Graphic_Single, drawSize 2x2, not rotatable), and `FryBatchA2.png` to `Textures/Things/Spearfishing/Item/FryBatch.png` (Graphic_Single, drawSize 1).
- **Hashes (SHA-256) of the approved version:**
  - `HatcheryC2.png` and `Hatchery.png`: `cfe057efa8fedb44d24023774c58825845c223e585bcebb915d25b1a2c776da4`
  - `FryBatchA2.png` and `FryBatch.png`: `710cac395e9d00f7b26fed7f5e4d44839ad02481add6f018a353234e2bb5fa77`
  - `HatcheryC2_master.png`: `929b4680263c4455e2562a619a800d2446886cc376a453b28eaa9df5d26cf17c`
  - `FryBatchA2_master512.png`: `62dc904f352d7e96d9ba0f97bbf4d9d50c33bba08f15f81c055c21bdc10c9baa`
  - `hatchery_art.py`: `89de1444b1a69f0e6f2b48a71bd462e3f7cd6f9aa93e7bad434bf8c338523c28`

# Redraw (2026-11-20): F4 replaces C2

**Status:** approved 2026-11-20. `HatcheryF4.png` is in the game as `Textures/Things/Spearfishing/Building/Hatchery.png`. C2 and the 2026-11-20 candidates stay here for history. The fry pail (A2) is unchanged.

## Why

The author found C2 did not sit with vanilla sprites. Every measurable check in the workspace art guide passed (strict outline 2.5 px at 64 px per cell, saturation p90 0.60), so the misfit was the design. The author's reasons, picked from a list: it reads as an app icon (a symmetric rounded plate filling about 88% of the footprint), it has no height (pure overhead, where vanilla production buildings show their body and a front face), it is too clean and vector-like, and the water is too bright. Anchor: vanilla only ("None of them" when asked which of the mod's pieces set the house style). New designs, not a restyle of C2.

## Vanilla reference

In-game stills from the `spearfishing-nursery-look` dev-test batch (`DevTests/NurseryLookBatch.cs`, not in run-all): the hatchery beside vanilla's biofuel refinery, nutrient paste dispenser and hopper, hydroponics basin, electric smelter, brewery, fermenting barrel and electric stove, on soil and concrete, at game zoom and the closest zoom. Candidates in `<evidence root>/nursery-candidates/<key>/Hatchery.png` are swapped into the hatchery's material in the same scene. No vanilla pixels went into the art.

The biofuel refinery is the closest role: free-standing light-grey cylinders seen three-quarter, with copper pipe and open ground between the parts, and no `shadowData`. So the redraw has a three-quarter camera with tops and south front faces, light warm steel, muted deep water (saturation about 0.37), copper pipe, one small green power light, a soft low-frequency value variation (about 4%), and no base plate.

## Candidates

`nursery_art.py` draws them all procedurally (Pillow, NumPy, SciPy), reusing `hatchery_art.py`'s canvas, contour and export helpers. Exports are a uniform 1/4 Lanczos reduction of the 1024x1024 master, 256x256 for the 2x2 at 128 px per cell.

| Key | Name | Change | Outline (px at 64/cell) | Saturation p90 |
| --- | --- | --- | --- | --- |
| D | Twin tanks | Two open-top tanks, piped to a pump and feeder cabinet in front | 2.0 | 0.41 |
| E | Raceway | A two-run trough with a feed bin and a fan-pump housing in front | 2.0 | 0.38 |
| F | Pond tank with cabinet | One large open-top tank with a tall pump and feeder cabinet, pipe over the rim | 2.5 | 0.38 |
| F2 | F refined | Pipe enters low on the tank's body with a flange; the band curves with the cylinder | 2.5 | 0.38 |
| F3 | F2 refined | Water centred on the top, so the steel rim shows all the way round | 2.5 | 0.38 |
| F4 | F3 refined | Cabinet's foot level with the tank's lowest point; pipe raised to meet the body higher up | 2.5 | 0.38 |

The author's words, in order:

- Pick: "F but refine it, the tube should go in the bottom and the stripe should curve on the cylinder in the middle should follow the curve of the tank aka be mirrored vertically" (F2).
- On F2, with the rim marked: "The rim should go all the way around a bit better" (F3).
- On F3, with the cabinet's foot and the pipe marked: "make the bottom of the square piece aligned to the bottom of the cylidner and make the pipe connect move up as well" (F4).

Run `python -I art/hatchery/nursery_art.py art/hatchery` to rebuild D, E, F, F2, F3 and F4.

In-game sheets (ignored, main checkout `work/contact-sheets/`):
- `nursery-candidates-ingame.png`: C2, D, E and F beside the refinery and dispenser (run `20261120-175635-spearfishing-nursery-look-s1-c322f3f6`).
- `nursery-f4-ingame.png` and `nursery-f4-ingame-row.png`: C2 and F4, the second at game zoom across the whole vanilla row (run `20261120-195352-spearfishing-nursery-look-s1-0b8814a8`).
- `nursery-f4-deployed-ingame.png`: the deployed F4 drawn through the game's own texture atlas, placed at its placing rotation as a player places it (run `20261120-195839-spearfishing-nursery-look-s1-51b4f18f`).

Those candidate runs spawned the hatchery facing south. A `Graphic_Single` turns with its thing, so the deployed C2 in them is drawn turned 180 degrees (it is nearly symmetric), and the candidates were pre-turned to compensate, so they show as they look in play. The batch now spawns a non-rotatable building at its `defaultPlacingRot` and loads candidates unturned.

## Approval

- **Approved:** 2026-11-20, by the author, after seeing F4 in game beside vanilla.
- **Author's words:** "Approve F4".
- **In the game:** `HatcheryF4.png` copied unchanged to `Textures/Things/Spearfishing/Building/Hatchery.png` (Graphic_Single, drawSize 2x2, not rotatable). The def drops its `shadowData` (1.8, 0.4, 1.8), because the box shadow showed through the open ground as a dark square.
- **Hashes (SHA-256):**
  - `HatcheryF4.png` and `Hatchery.png`: `b949dc6aaff47921b87a7702f65544aa52d502795f9fe8a03ccae6a079e8e634`
  - `HatcheryF4_master.png`: `22b3c8ed429b0aff6f188410547871cc5ed7957f5c9a0f1466fc0254d31067cf`
  - `nursery_art.py`: `5ff26fe56bd158e8fd2eb96e16746b4cbaa63b4211b0ef3a71927b62c998c71f`

## Animated tank (2026-11-23): the author's tank replaces F4

The author drew a round tank with a central feeder in Vectorcraft (`Spearfishing fish nursery.vectorcraft`, repo root, untracked) and asked for fish swimming round it. The source and every export are in `art/nursery-tank/`.

- **Author's art:** `tank.png` (the tank, empty water, 612x792) and `fish-area.png` (the rim and the feeder above the water, marking where fish may show). It lines up with the tank's rim at (31, 236) with no scaling.
- **Fish:** one species, the game's slim dive outline (`Textures/Spearfishing/Dive/FishSlim_Medium.png`), widened to the author's plumper fish, solid navy, 20 of them swimming anticlockwise. Each has a depth. A deeper fish is smaller, lighter and softer, sits lower on screen, slips under the front rim and is hidden by the feeder's submerged part when it passes behind. Fish swim over the back wall and in front of the submerged feeder, never over the feeder above the water.
- **Loop:** the school repeats every quarter turn, so 75 frames at 15 a second (4 ticks each) make a seamless 5 s loop and a 20 s lap.
- **In the game:** `Textures/Things/Spearfishing/Building/Hatchery.png` is frame 0 of the whole tank (256x256, the tank 97% of the width), so a blueprint shows fish too. `HatcheryWater/HatcheryWater_000` to `_074` (256x112 each, at (0, 16) of the tank texture) are the water alone. `CompHatchery.PostDraw` draws the current one over the tank at `BuildingOnTop`, by game ticks, offset by the building's ID so neighbouring hatcheries don't swim in step. The tank stays in the map mesh. About 8.6 MB of texture memory uncompressed (about 11.5 MB with mipmaps), and one draw a visible hatchery a frame.
- **Rebuild:** `python -I art/nursery-tank/swim_anim.py` rewrites the frames, `preview.webp` and both game textures, and prints the water rectangle for `Buildings_Hatchery.xml`.
- **Checked in game:** run `20261123-232635-spearfishing-nursery-look-s1`. The two hatcheries in its `deployed-close` still show fish at different points in the loop, so the overlay draws with no seam at the rim. The run's recording did not start ("The showcase ended before capture started"), so motion in game was not filmed.

The author's words, in order: "Could you animate the fish swimming around? They would need to swim around just in the blue"; then bigger fish, one species, softer edges, slower; solid fish with some depth, as in their drawing ("all those fish feel like they are on the surface"); the faded part under the feeder is "the pillar in the middle fading down into the water", not a reflection; 15 frames a second; and "Wire it into the game and make this the new nursery artwork".

- **Approved:** 2026-11-23, by the author ("looks great"; "make this the new nursery artwork").
- **Hashes (SHA-256):**
  - `Hatchery.png`: `95ad579bbd87a08d9ba3ba46afaccffe18fa3417f7a49bf5e4696d1537d41575`
  - `tank.png`: `5f2d4098df17d0109566df978923acc0e094c432c668cabcab268c7aafe28cc6`
  - `fish-area.png`: `b136bed201d89e21e6f84e43f76ef2127bac9f1afa7f4be2ab90318e05db4ea5`
  - `swim_anim.py`: `827d533b3336418acb9d50caa0db025deb3d3e511a69dc1afb462bdf45055972`
