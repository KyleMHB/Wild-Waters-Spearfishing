# Urchin barren: approval record

**Status:** approved 2026-11-19: candidate B, drained floor (approved 2026-11-18), with a faint copy over Waves' shore veil (ticket 43, "Back to B, with the veil copy" at the end). Ticket 43 briefly replaced B with candidate D; after seeing D in the game the author went back to B. D and the other candidates stay here for history. Ticket: `.scratch/threat-events/issues/02-urchin-barrens.md`, part 1.

## Piece

The look of an urchin barren: reef or kelp in the sea that urchins have grazed bare (GLOSSARY "Urchin barren"). It is drawn like the reef and kelp overlays (`art/reef`, `art/kelp`): a 512x512 RGBA texture that tiles every 8x8 cells at 64 px per cell, alpha-blended under the water surface by a `SectionLayer_FloorOverlay` at Waves' sea-life render queue, with patch edges faded and deep cells at 0.7 strength. It has no outline, like the reef. The decisions ask for "the reef overlay drained of colour with a scatter of small dark urchins".

## Candidates

The three differ in structure, not only in look, because each means different part 2 code.

| Key | Name | Look | Textures | What it means in part 2 |
| --- | --- | --- | --- | --- |
| A | Coralline rock | The reef's rock shelves redrawn pale pink-grey (the coralline crust real barrens show) over a faint pale wash, with urchins. The same over reef and both kelps. | `UrchinBarren-A-coralline-rock.png` | One texture and one new layer. Reef and kelp layers skip barren cells. |
| B | Drained floor | Each approved overlay drained of colour, lightened and thinned (kelp more than reef) over a faint pale wash, with urchins. Shows what grew there. | `UrchinBarren-B-drained-floor-Reef.png`, `-KelpBrown.png`, `-KelpOlive.png` | Three textures. The layer picks one by the cell's old mark, which the barren keeps anyway for recovery. Reef and kelp layers skip barren cells. |
| C | Urchins over the floor | A pale wash that dulls the unchanged reef or kelp under it, with denser urchins. | `UrchinBarren-C-urchins-over-floor.png` | One texture, drawn above the reef and kelp layers, which keep drawing barren cells. Barren kelp would still sway under the urchins. |

Urchins in all three: dark purple-black discs about 6 px across at 64 px per cell (3 px at normal zoom), a soft spine halo and a small highlight to the upper left, gathered in loose groups by a tiling density field. Fine spines vanish at game size, so there are none. A and B average 6 urchins a cell, C 8.

## Contact sheet

`work/contact-sheets/urchin-barren-candidates.png` in the main checkout (ignored). Rows: the healthy approved look, then each candidate. For reef, brown kelp and olive kelp, in shallow and deep ocean, it shows:

- a patch of 11x7 cells at 32 px per cell (normal zoom) with a barren eating into its right side, the healthy and barren parts sharing a border;
- a close-up of 4x3 cells at 64 px per cell, left half healthy, right half barren.

The sheet is a model, not a game capture. It uses the artificial reef sheet's water model (flat sea fills sampled from Waves' water at noon, `SectionLayer_FloorOverlay`'s corner fade and deep strength 0.7) and plain alpha blending.

## Source

`urchin_barren_art.py` in this folder, procedural with fixed seeds (Pillow 12.3, NumPy 2.3). A and B start from the approved reef and kelp masters in `art/reef` and `art/kelp`; no reference images and no vanilla, Waves, Living Waters or third-party art. Every noise field is periodic and every urchin is drawn at its wrapped offsets, so the tile repeats without seams (checked 2026-11-18: edge-to-edge differences match neighbouring-row differences).

- Run `python -I art/urchin-barren/urchin_barren_art.py art/urchin-barren E:/Coding/Rimworld/Spearfishing/work/contact-sheets/urchin-barren-candidates.png`. Leave out the sheet path to write the candidates only. It never writes to `Textures/`, and a rerun gives byte-identical PNGs.
- Export: each PNG is its own master, already the game texture's size and tiling, so there is no separate master.

Hashes (SHA-256) at this version:

- `urchin_barren_art.py`: `bc79045bea868817553b1cbfae74cbc502e8cb94023f9aefa53829ae6b223047`
- `UrchinBarren-A-coralline-rock.png`: `ea46e94d84e1e002c417315ccc8a7de53f70018bc25e919c4b9a99d59df99842`
- `UrchinBarren-B-drained-floor-Reef.png`: `0b5c7d31c4cbda64bc0171bd3cf7029a23833c3ca184a6e20913690e4e7afc51`
- `UrchinBarren-B-drained-floor-KelpBrown.png`: `cb145a7e1fef8054778874f578ea66bf05efcddd399a9186b0bad031216929e0`
- `UrchinBarren-B-drained-floor-KelpOlive.png`: `a93867489abfa087d65b4a6fa738b2d8e8e6ac52ebc941d190cecf028f5d560e`
- `UrchinBarren-C-urchins-over-floor.png`: `091ee1c130a2f817299927ea0836a321fa16438a9773ebfce38b896069640770`

## Culled cells

A culled cell shows plain bare sea floor (nothing drawn) until its reef or kelp returns about 5 days later. The author answered this through the orchestrator on 2026-11-18.

## Pick

Pick: B, drained floor with dark urchins, 2026-11-18, by the author through the orchestrator.

## Approval

- **In the game:** the three B textures are copied unchanged to `Textures/Spearfishing/Terrain/`. `SectionLayer_UrchinBarren` draws each over barren cells whose kept floor matches it, at the reef overlay's render queue, edge fade and deep strength. The barren replaces the reef or kelp look on those cells rather than drawing over it, so barren kelp doesn't sway.
  - `UrchinBarren-B-drained-floor-Reef.png` becomes `UrchinBarrenReef.png`: `0b5c7d31c4cbda64bc0171bd3cf7029a23833c3ca184a6e20913690e4e7afc51`
  - `UrchinBarren-B-drained-floor-KelpBrown.png` becomes `UrchinBarrenKelpBrown.png`: `cb145a7e1fef8054778874f578ea66bf05efcddd399a9186b0bad031216929e0`
  - `UrchinBarren-B-drained-floor-KelpOlive.png` becomes `UrchinBarrenKelpOlive.png`: `a93867489abfa087d65b4a6fa738b2d8e8e6ac52ebc941d190cecf028f5d560e`
- **Seen in the game:** 2026-11-19, ticket 43, RimWorld 1.7 with Waves (default mod set), run `20261119-120047-spearfishing-urchin-look-s1-e696297a` of the look batch `spearfishing-urchin-look` (`DevTests/UrchinLookBatch.cs`): a cleared coast, each of reef, brown kelp and olive kelp as a 16x10 block in shallow sea (3-18 cells off the beach) and in deep sea (31-46 cells off), each with a 6x6 barren in its middle, at noon, at normal zoom (32 px per cell) and the closest zoom (65 px per cell at 2560x1440). What it showed:
  - Deep sea, beyond Waves' shore veil: the barren draws as designed but reads weakly. Sampled at normal zoom, bare deep water is about L 66 (RGB 35, 69, 79), healthy cover L 56-63 and the barren L 75-84, a paler tint of the water's own blue (reef 64, 88, 94; brown kelp 53, 79, 87; olive kelp 55, 81, 89). Over kelp, the drained blades keep kelp's shapes, so the barren looks like faded kelp. The 3 px purple urchins are close to the dark water and barely show at normal zoom; at the closest zoom they read.
  - Shallow sea, inside the shore veil: Waves' swell bands and white foam sweep over the strip and wipe the barren out as they pass; its pale web of drained reef is easily taken for foam. Kelp keeps a faint copy over the veil (`SectionLayer_Kelp`, 0.45), the barren layer has none, so healthy kelp stays visible where the barren vanishes. Sampled contrast flips with the swell's phase.
  - The plain alpha-blend model (texture over the sampled water at strength 0.7) predicts the captured deep barren colour within about 2 levels per channel for reef, 7 for kelp.

Approval is final: a change to these pixels, the tile size or the colour is a new candidate that needs a new approval.

## Ticket 43: higher-contrast candidates

**Status:** picked 2026-11-19: D, then withdrawn the same day for B with the veil copy (below). Ticket: `.scratch/spearfishing/issues/43-urchin-barren-contrast.md`.

All three keep B's structure: three textures, one per kept floor, drawn by the existing `SectionLayer_UrchinBarren` in place of the reef or kelp, so a pick needs no code change. Urchins in all three: near-black discs about 8 px across at 64 px per cell (4 px at normal zoom), 7-8 a cell, with a wider spine halo.

| Key | Name | Look |
| --- | --- | --- |
| D | Bleached floor | A strong pale sand-grey wash (alpha 0.85, mottled); the old cover is only faint relief in it, so the three textures look nearly alike. Reads as bare rock. |
| E | Coralline pink | D's structure in a pink coralline crust, the colour real barrens show. Strongest hue contrast with blue water and brown or olive kelp. |
| F | B lifted | B's drained cover, much paler (near white) and stronger, on a firmer wash. Still shows what grew there (rock or kelp shapes). |

Deep-sea means predicted by the model above at normal zoom: B L 77-83, D L 109, E L 91 (pink, so lower luminance but a different hue), F L 108-114.

Contact sheets, built only from game captures (each candidate swapped into the barren materials in the running game, run `20261119-120459-spearfishing-urchin-look-s1-f36a12b9`; a file-loaded B matched the deployed B within 0.2 levels):

- `work/contact-sheets/urchin-barren-ingame-deep.png` in the main checkout: rows B, D, E, F; for each floor in deep sea, the block at normal zoom and the barren's west edge at the closest zoom.
- `work/contact-sheets/urchin-barren-ingame-shallow.png`: the shallow blocks at normal zoom at two moments of the swell.
- Selected raw captures in `work/contact-sheets/urchin-barren-ingame/`.

Inside the shore veil every candidate still vanishes under a passing swell band; only code changes that (a faint copy over the veil like kelp's: `SectionLayer_UrchinBarren`'s render queue, which the ticket allows if the pick needs it).

Source: `urchin_barren_art.py` (D, E, F added; A, B and C still come out byte-identical) and `ingame_sheet.py` (crops a look-batch run into the two sheets). Rerun the candidates with `python -I art/urchin-barren/urchin_barren_art.py <out_dir>`; capture them by copying each candidate's three PNGs, renamed `UrchinBarren{Reef,KelpBrown,KelpOlive}.png`, into `<evidence root>/urchin-candidates/<key>/` and running `python tools/spear_test.py run spearfishing-urchin-look --seed 1`; then `python -I art/urchin-barren/ingame_sheet.py <run folder> <out dir> <key...>`.

Hashes (SHA-256), working tree:

- `urchin_barren_art.py`: `c0436c46625a340d29e504757d82d87abb95e5fdacaa724cc9961be23b7acb02`
- `ingame_sheet.py`: `98c5c716ee0afd205c130b09ad974d747407bad1c1da7f5139f374eb336ce7ef`
- `UrchinBarren-D-bleached-floor-Reef.png`: `7376318e6ac72879479c1a187a1763ee77cba4dd190cc5c7cb5366072d21cf0f`
- `UrchinBarren-D-bleached-floor-KelpBrown.png`: `11f057bce2a899a95f79e642385c06a82f991c9e571802700e806da4cb4cac20`
- `UrchinBarren-D-bleached-floor-KelpOlive.png`: `0350327fa17519f3121d6ab9ee472e3cdfa729d97f1898dfcb626b09cda86719`
- `UrchinBarren-E-coralline-pink-Reef.png`: `eb7edf10ba1fe84db99d3775e9fcacf20140b7ef46063e11f5278af3b5504ad5`
- `UrchinBarren-E-coralline-pink-KelpBrown.png`: `687d2b97f50070617b28afd1261ec821414cee1879eed140ef6bfc3176f4456f`
- `UrchinBarren-E-coralline-pink-KelpOlive.png`: `2f46a1e3c1aa991c92405a559c56f86a70fc866c1fcd831e70b8e5c912a5165b`
- `UrchinBarren-F-lifted-drained-Reef.png`: `898f3716e73db7a502db508e4d3777d9253c706d7f039f80f6fdb924e8494dd2`
- `UrchinBarren-F-lifted-drained-KelpBrown.png`: `c6c4ae711cdab533b896c8d40cfb19b4978a926ec3fda884324f499bae339b3a`
- `UrchinBarren-F-lifted-drained-KelpOlive.png`: `5d6469cc2378132373403b424e60d67bbbd73dbdb24ac3a8f83d166048c01fce`

### Pick

Pick: D, bleached floor, 2026-11-19, by the author through the orchestrator ("D, bleached floor (Recommended)"). The author also asked for the barren to stay visible inside the shore veil "like kelp".

### Approval

- **In the game:** the three D textures are copied unchanged to `Textures/Spearfishing/Terrain/`, replacing B's. `SectionLayer_UrchinBarren` keeps the reef overlay's render queue, edge fade and deep strength, and now also draws a faint copy (0.45, kelp's `ThroughSwell`) at Waves' sea-art queue just over the shore veil, as `SectionLayer_Kelp` does, so a passing swell band dims the barren instead of wiping it out. The copy is in `SectionLayer_UrchinBarren.cs`; `SectionLayer_FloorOverlay.cs` is unchanged.
  - `UrchinBarren-D-bleached-floor-Reef.png` becomes `UrchinBarrenReef.png`: `7376318e6ac72879479c1a187a1763ee77cba4dd190cc5c7cb5366072d21cf0f`
  - `UrchinBarren-D-bleached-floor-KelpBrown.png` becomes `UrchinBarrenKelpBrown.png`: `11f057bce2a899a95f79e642385c06a82f991c9e571802700e806da4cb4cac20`
  - `UrchinBarren-D-bleached-floor-KelpOlive.png` becomes `UrchinBarrenKelpOlive.png`: `0350327fa17519f3121d6ab9ee472e3cdfa729d97f1898dfcb626b09cda86719`
- **Seen in the game:** 2026-11-19, RimWorld 1.7 with Waves (default mod set), run `20261119-121435-spearfishing-urchin-look-s1-1fad8a80` of `spearfishing-urchin-look` with the D textures deployed and the over-veil copy (no candidates staged). Stills copied to `work/contact-sheets/urchin-barren-ingame-D/` in the main checkout. What it showed, mean luminance of each 6x6 barren at normal zoom:
  - Deep sea: barren L 110-111 against bare water about 66 and healthy cover below 72, a pale bare patch with dark urchins that reads at once over reef and both kelps. That is about 10 levels paler than candidate D in the capture the pick was made from (run `20261119-120459-spearfishing-urchin-look-s1-f36a12b9`, L 99-101), because the over-veil copy draws over every barren cell, deep ones too, as kelp's does.
  - Shallow sea, inside the shore veil: the barren stays visible through passing swell bands at both swell moments, L 112-121 (moment a) and 125-133 (moment b), against D without the copy at 89-98 and 104-114. The urchins show through the bands.
  - Culled cells: unchanged. The copy reuses the layer's own mesh, which `Shows` builds only from barren cells; a culled cell is recovering with a live mark of Bare and is not barren, so it draws nothing (threats batch, run `20261119-121259-spearfishing-threats-s1-737a6d6b`, PASS).

This approval was withdrawn the same day; see the next section.

## Back to B, with the veil copy

**Pick:** B, drained floor, with the over-veil copy, 2026-11-19, by the author through the orchestrator. After seeing D in the game: "I preferd the barren option we originally had now"; asked whether to keep the copy over the veil, they chose "B plus the veil copy".

### Approval

- **In the game:** B's three textures (the original drained floor and B's original urchins, not D's) are copied unchanged back to `Textures/Spearfishing/Terrain/`, with the hashes of the first approval above:
  - `UrchinBarren-B-drained-floor-Reef.png` becomes `UrchinBarrenReef.png`: `0b5c7d31c4cbda64bc0171bd3cf7029a23833c3ca184a6e20913690e4e7afc51`
  - `UrchinBarren-B-drained-floor-KelpBrown.png` becomes `UrchinBarrenKelpBrown.png`: `cb145a7e1fef8054778874f578ea66bf05efcddd399a9186b0bad031216929e0`
  - `UrchinBarren-B-drained-floor-KelpOlive.png` becomes `UrchinBarrenKelpOlive.png`: `a93867489abfa087d65b4a6fa738b2d8e8e6ac52ebc941d190cecf028f5d560e`

  `SectionLayer_UrchinBarren` keeps D's code: the reef overlay's render queue, edge fade and deep strength, plus the faint copy (0.45) at Waves' sea-art queue over the shore veil.
- **Seen in the game:** 2026-11-19, RimWorld 1.7 with Waves (default mod set), run `20261119-124648-spearfishing-urchin-look-s1-2934b57a` of `spearfishing-urchin-look` with B and the copy deployed (no candidates staged). Stills copied to `work/contact-sheets/urchin-barren-ingame-B-veil/` in the main checkout. Mean luminance of each 6x6 barren at normal zoom, against B without the copy (run `20261119-120047-spearfishing-urchin-look-s1-e696297a`):
  - Deep sea: reef 84 (was 78), brown and olive kelp 77 (was 72). Still a pale tint of the water's blue rather than D's bare patch; the copy lifts it about 5 levels, as it lifted D.
  - Shallow sea, inside the shore veil: reef 103-117 (was 98-109), brown kelp 95-105 (was 84-100), olive kelp 99-102 (was 81-98). The drained floor and its urchins now show through a passing swell band instead of vanishing.
  - Culled cells: unchanged, draw nothing (threats batch, run `20261119-124509-spearfishing-threats-s1-ca6e803a`, PASS).

Approval is final: a change to these pixels, the tile size or the colour is a new candidate that needs a new approval.
