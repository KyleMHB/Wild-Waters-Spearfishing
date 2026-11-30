# Wooden buoy: approval record

- **Piece:** wooden buoy item sprite, `Textures/Things/Spearfishing/Apparel/WoodenBuoy.png` (128x128, Graphic_Single, drawSize 1, fixed colour, no mask). Item only: no worn graphic, like the wooden fins.
- **Approved:** 2026-11-15, by the author through the orchestrator.
- **Author's words:** "B cask float". Export at the fins' size, about 100 px on a 128 canvas.
- **Source:** `WoodenBuoy_master512.png` (candidate B, drawn by `buoy_art.py`, `candidate_b`), SHA-256 `e5abc2edcc08a15deef5d7d249e8d6ecd1745f1b7c527b95b844c0274b584745`.
- **Export recipe:** `buoy_art.py` `export(master, fill=100)`: crop to alpha bounds, uniform Lanczos scale so the longer side is 100 px, centre on a transparent 128x128 canvas.
- **Exported texture:** SHA-256 `5d5c5858cf1c377b20799dd7d25137a1409c146b3f497fdcecf45c430aa81f18`.

Approval is final: a change to these pixels, framing or colour is a new candidate that needs a new approval.

## Afloat beside a pawn floating home (ticket 44): approved

- **Piece:** `Textures/Things/Spearfishing/Apparel/Afloat/WoodenBuoy_<south|east|north|west>.png` (256x256 each, Graphic_Multi, drawSize 2, drawn by `Source/Visuals/BuoyAfloat.cs` centred on the swimmer's head and under it, with a small bob and drift). Shown only while the wearer floats home and Waves has them swimming, also with the dive visuals setting off.
- **Status:** approved 2026-11-19 by the author ("Approve") from the in-game stills (`work/contact-sheets/44-buoy-afloat-D.png`, run `20261119-123244-spearfishing-buoy-look-s1-814885cf`). Approval is final: a change to these pixels or the layout is a new candidate.
- **Look:** candidate D, "alongside, no arm": the float lengthwise at the pawn's right side, clear of the head, a little behind it, tow end forward. No rope to the pawn; the wooden buoy's own cord tail is part of the approved master and stays.
- **User's words:** The user, 2026-11-19: draw it "Only floating home"; "No rope"; hold pose "just along side, no arm over it"; position "Trails behind, drifts"; with the dive visuals setting off "Yes, always draw it". Earlier: a buoy is "on a long rope attached to the diver so it doest stay on them but near them".
- **Source:** the approved master above (SHA-256 checked by the script), not repainted.
- **Recipe:** `art/buoy-afloat/buoy_afloat_art.py --export Textures`, `LAYOUT["D"]` (axis, tow end, offset from the head in cells; all drawn under the head): south `("v", "bottom", (-0.62, 0.08))`, north `("v", "top", (0.62, -0.08))`, east `("h", "right", (-0.15, -0.56))`, west `("h", "left", (0.15, 0.50))`. Crop to alpha bounds, scale the longer side to 100 px at 128 px per cell, turn or mirror for the facing, tint and fade the band along the lower edge (35% of the thickness) toward the sea with a pale waterline, place at the offset on a 2-cell canvas, reduce from 4x with Lanczos.
- **Exported textures (SHA-256):**
  - `WoodenBuoy_south.png` `7019c348734dc826e8ec4bba980dd87ad6fc4973e54be4d787bbdcc4d70a928a`
  - `WoodenBuoy_east.png` `30cb9c7b32174fad56d1dbf44a9fdbe538331d68274f47e6f304eb7857132230`
  - `WoodenBuoy_north.png` `30f96d654765cf9b3f2694df4fe05ddc544ee69adac5f3569feff20beff45ad9`
  - `WoodenBuoy_west.png` `5f9d0e742d36c4a749ee2036f4983e0a699aa0306839d75a2fa702fe6aeb799e`
