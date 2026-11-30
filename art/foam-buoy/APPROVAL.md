# Foam buoy: approval record

- **Piece:** foam buoy item sprite, `Textures/Things/Spearfishing/Apparel/FoamBuoy.png` (128x128, Graphic_Single, drawSize 1, fixed colour, no mask). Item only: no worn graphic, like the wooden buoy.
- **Approved:** 2026-11-17, by the author through the orchestrator.
- **Author's words:** "as recommended, except for 05 must be B". For this ticket (06) that means the recommendation: candidate A, torpedo float, at the wooden buoy's export size.
- **Source:** `FoamBuoy_master512.png` (candidate A, drawn by `foam_buoy_art.py`, `candidate_a`), SHA-256 `2ea8939c455c322d10e1cea7205e834bad7ff06bfacf21a6d230fd3a6de297ac`.
- **Export recipe:** `buoy_art.py` `export(master, fill=100)`: crop to alpha bounds, uniform Lanczos scale so the longer side is 100 px, centre on a transparent 128x128 canvas.
- **Exported texture:** SHA-256 `694f4044fb844865f3a18a26056f380a5f81124ccf29bb4f48e3808f9f851e1c`.

Approval is final: a change to these pixels, framing or colour is a new candidate that needs a new approval.

## Afloat beside a pawn floating home (ticket 44): approved

- **Piece:** `Textures/Things/Spearfishing/Apparel/Afloat/FoamBuoy_<south|east|north|west>.png` (256x256 each, Graphic_Multi, drawSize 2, drawn by `Source/Visuals/BuoyAfloat.cs` centred on the swimmer's head and under it, with a small bob and drift). Shown only while the wearer floats home and Waves has them swimming, also with the dive visuals setting off.
- **Status:** approved 2026-11-19 by the author ("Approve") from the in-game stills (`work/contact-sheets/44-buoy-afloat-D.png`, run `20261119-123244-spearfishing-buoy-look-s1-814885cf`). Approval is final: a change to these pixels or the layout is a new candidate.
- **Look:** candidate D, "alongside, no arm": the float lengthwise at the pawn's right side, clear of the head, a little behind it, tow end forward. No rope to the pawn; the wooden buoy's own cord tail is part of the approved master and stays.
- **User's words:** The user, 2026-11-19: draw it "Only floating home"; "No rope"; hold pose "just along side, no arm over it"; position "Trails behind, drifts"; with the dive visuals setting off "Yes, always draw it". Earlier: a buoy is "on a long rope attached to the diver so it doest stay on them but near them".
- **Source:** the approved master above (SHA-256 checked by the script), not repainted.
- **Recipe:** `art/buoy-afloat/buoy_afloat_art.py --export Textures`, `LAYOUT["D"]` (axis, tow end, offset from the head in cells; all drawn under the head): south `("v", "bottom", (-0.62, 0.08))`, north `("v", "top", (0.62, -0.08))`, east `("h", "right", (-0.15, -0.56))`, west `("h", "left", (0.15, 0.50))`. Crop to alpha bounds, scale the longer side to 100 px at 128 px per cell, turn or mirror for the facing, tint and fade the band along the lower edge (35% of the thickness) toward the sea with a pale waterline, place at the offset on a 2-cell canvas, reduce from 4x with Lanczos.
- **Exported textures (SHA-256):**
  - `FoamBuoy_south.png` `2a6f4e817a99a001700ce707e13c1457f9b7e28d59d8fe197631b56e73b86918`
  - `FoamBuoy_east.png` `0931d456eab6c670bd0fc1e21eb0796ca1f4cc0dc2957477707b630ded64e6ea`
  - `FoamBuoy_north.png` `33fb06dd74b2ea350a352710e96d4c681603fa7611a09d83d18b00975535ac51`
  - `FoamBuoy_west.png` `15f3b17da98e878bd90293237bff566c2e2323c7b04c104388f99bfb0b1eab7e`
