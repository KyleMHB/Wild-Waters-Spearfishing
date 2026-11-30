# Predator fish: approval record

- **Piece:** the invasive predator fish (ticket 42), one generic top-down silhouette drawn among the shoals in any body of water with a predator count above zero, sea, lake and river alike. White on transparent, 128x128, facing east like the shoal fish, at the depth blur levels of `art/depth_blur.py` (crisp 0.8, medium 1.6 and soft 2.8 texels). The renderer (`Source/Visuals/FishShoals.cs`) will tint it with the shoal `Tint`, scale, fade, bend and turn it.
- **Status:** candidate **A Barracuda approved** (2026-11-19, after the in-game stills over sea, lake and river from run `20261119-122939-spearfishing-predator-look-s1-f2c36fda`). The author's words: "A, barracuda", then "Approve" on the in-game stills. The pick holds the proposed values below: 1.6 cells over the shallowest water and x0.72 over the deepest, material alpha 0.62 shallow and 0.45 deep, and sway 0.07. A change to the shape, size, alpha or sway after that review is a new candidate.
- **Exported textures** (`Textures/Spearfishing/Dive/PredatorFish_<Level>.png`, byte for byte `PredatorA_<Level>.png` in this folder, SHA-256):
  - `PredatorFish_Crisp.png` `12f731bd0b3dc049dd7d13ad71a7621046f6e5e8a0f68886efcb3a924ba12614`
  - `PredatorFish_Medium.png` `8e931017a8773c33e608974ffe566ac1ed8ab1e62172a1dcd7603f8c0ad37d0c`
  - `PredatorFish_Soft.png` `b22bf5df46af33a535f84c16202cfae8b994f74898bb1fa1fe672a5f715c6ea1`
- **Renderer values** (`Source/Visuals/FishShoals.cs`): `PredatorSize` 1.6, `PredatorShallowAlpha` 0.62, `PredatorDeepAlpha` 0.45, `PredatorSway` 0.07, scaled by the fish's `DeepSize` 0.72 and tinted with the shoal `Tint`. Its own material ladder tops out at 0.62, since the fish ladder stops at 0.5.
- **Candidates** (`Predator<A|B|C>_<Crisp|Medium|Soft>.png` in this folder):
  - **A Barracuda:** long and slender, with a pointed jaw, tiny pectorals, a small forked tail and two short dark dorsal marks. 1.6 cells of canvas over the shallowest water.
  - **B Pike:** a broad, flat, rounded snout, a body that stays wide far back, a long dark dorsal line set to the rear and a rounded paddle tail. 1.5 cells.
  - **C Jack:** a heavy torpedo with swept sickle pectorals and a deep, sharply forked tail on a thin stalk. 1.4 cells. Its tail and fins are closest to the shark's (2.35 cells), so it is the likeliest to be mistaken for a small shark.
- **Shared values (proposed with the art):**
  - **Size:** each candidate's length above over the shallowest water, scaled like the shoal fish to 0.72 over the deepest. That puts it between the largest shoal fish (Long, 1.0 cell) and the shark (2.35).
  - **Alpha:** material alpha 0.62 over the shallowest water, 0.45 over the deepest. That is between the shoal fish (0.50 and 0.28) and the shark (0.85 and 0.70).
  - **Texture:** body at texture alpha 200/255 and dorsal marks at full alpha, so the tint draws a darker line down the back.
  - **Sway:** 0.07 of length, between the fish's 0.09 and the shark's 0.06.
  - **Texture size:** 128 px gives about 85 texels per cell at 1.5 cells, against the shoal fish's about 107. 64 px would give 43 and look far blurrier than the shoal.
- **Contact sheets** (ignored `work/contact-sheets/`, laid out by this folder's script at 1:1 so the captures stay at normal zoom):
  - `predator-fish-candidates.png`, SHA-256 `5a9af3d3abe05328145cce031faa13ff0a848d3cd5e0d9212e85b5979f701445`. Each candidate row has four panels:
    - the outline at 2x beside the slim, large and long fish on a one-cell grid;
    - shallow water drawn by script with the game's fish values (66 px per cell);
    - an in-game river capture (`work/river-check/frames/close-after.png`, top middle frame, about 60 px per cell, measured from the swimmer and the shoal fish), with the predator at mid depth;
    - an in-game deep-sea capture (`work/gear-look-2/shark-stills.png`, the "gone" frame, 66 px per cell), with the predator at the deepest values.
  - `predator-fish-sizes.png`, SHA-256 `3c9e971dfdb84ecd6a1e5b2e82c120dd1530cc532d4b851b8fc9e6c5bd0ea7ee`: each candidate at 0.85x, 1x and 1.15x its proposed size over the river capture.
- **Caveat:** the captures are composited mockups, not in-game renders. The first approved shark looked right on a mockup and was too faint and small in game (`art/shark/APPROVAL.md`). So treat a pick as provisional until an in-game recapture of the predator over sea, lake and river confirms it.
- **Source:** `predator_fish_art.py` in this folder draws the three shapes procedurally with Pillow. No reference images, vanilla, Waves, Living Waters, DLC or third-party art went into the shapes. The captures are used only as panel backgrounds in `work/` and are never shipped.
  - Run `python -I art/predator-fish/predator_fish_art.py <out_dir> <sea.png> <river.png> [<texture_dir>]` with the crops below. With a texture folder and `PICK` set, it writes the picked candidate as `PredatorFish_<Level>.png`. `PICK` is `"A"` since 2026-11-19.
  - Script SHA-256 (LF line endings) `c5809ca06878d799b79ebbabb03165d659e435afe4831bd40279aaa5f0e48c89`.
  - Run `python -I art/predator-fish/predator_fish_art.py --sheets <out_dir> work/contact-sheets` for the sheets.
  - Background crops (Pillow box): sea `shark-stills.png` `(1310, 610, 1948, 1128)`, river `close-after.png` `(820, 0, 1636, 516)`.

Once approved, approval is final: a change to these pixels, the shape, the size or the alpha is a new candidate that needs a new approval.
