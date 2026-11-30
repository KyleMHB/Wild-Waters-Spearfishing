# Stringer: approval record

- **Piece:** the stringer drawn on a diver carrying catch (readability ticket 01), `Textures/Things/Spearfishing/Stringer/`.
  - `Stringer_<stage>_<facing>.png`: 128x128 RGBA, one cell, read by `StringerDraw` as `Graphic_Multi` (north, east, south, west), the hanging view at the pawn's left hip on land.
  - `StringerAfloat_<stage>.png`: 128x128 RGBA, one cell, read as `Graphic_Single`, seen from above trailing at the swimmer's left side, turned with the heading.
  - Stages 1 to 3 (a few fish, about half, full) follow the fill over the stringer's capacity in thirds, rounded up. An empty stringer is never drawn.
- **Approved:** 2026-11-21, by the author, relayed by the orchestrator.
- **Author's pick:** candidate A, the cord loop: a dark cord from a belt clip, the fish hung by the gills in a loose bunch. Candidates B (steel ring) and C (line and toggle) were not chosen.
- **Compared:** A, B and C at each stage, the four facings on a grey stand-in pawn and the afloat layer on sea. Sheet: `work/contact-sheets/stringer.png` (local, not committed).
- **Placement:** the author kept the left hip on land and the left side in the water, and asked for in-game stills on land and afloat for a last check: `work/contact-sheets/stringer-in-game.png` (local, not committed), from the `spearfishing-stringer-look` batch. That check is the author's.
- **Source:**
  - `stringer_art.py` in this folder draws every candidate. Every fish is the approved raw fish, drawn by `art/raw-fish/raw_fish_art.py`'s own `fish_layer()`, whose SHA-256 the script checks first. The cord and clip are procedural.
  - No reference images, vanilla, DLC or third-party art went into the textures.
  - Script SHA-256 (LF line endings) `d99f9640637d3c2de40a8db4bff026a0fdb8181f1711c53bf540b7472d76a03a`, with Pillow 12.3.
- **Export recipe:** `python -I art/stringer/stringer_art.py --export A Textures`. The candidate's layers are copied at their own size and renamed; the script prints each texture's SHA-256.
- **Exported textures (SHA-256):** the same bytes as candidate A on the sheet. The script's docstring still says "Not approved"; it is left unchanged so the script hash above stays valid.
  - `Stringer_1_east.png` 040cc2a02056bd480bce91052e35813393540fb060a694fb27446dd9163703ad
  - `Stringer_1_north.png` da15b2240c14c2ad1950d233c5398871508e74e0a6fab89e46710f61ac4b88ff
  - `Stringer_1_south.png` e8ef0cebdf925805cf7d471c9ed90f1188170cc2ce543a19853ae3a9e53c608b
  - `Stringer_1_west.png` 7ff0d7fe5ade1aec0cbf9fd421e91da280726ebda1365a23675e05fbd86e20fd
  - `Stringer_2_east.png` fb918f54cc444f1e9c7d20562062186606d151b0b8bfd5d0cebbab29bf2570ad
  - `Stringer_2_north.png` 2c4de512da5d70ad7794a4cecb6722197139eddbfa1e98d7f44f122fb883c12c
  - `Stringer_2_south.png` cd035c2be683849af59ddae2ff1f8978ae7c4256aba3897497e28110b92e0556
  - `Stringer_2_west.png` 1536181889500af484ab673dcd3d42b7e40ff2c02218ae6e4e667f22718f930d
  - `Stringer_3_east.png` 2fbb20349781763829176aa6bee96405b84dda5a55d42f9d8d027595011456af
  - `Stringer_3_north.png` c29a553d8ff89afa9e879c1ab71a7ab9a2a8267f8f4ad89821767e77b1702376
  - `Stringer_3_south.png` 7789e697506fd1f1902b0b8889e69e040914d337a489fd99b1db9adce5580ad9
  - `Stringer_3_west.png` b8ef15dc58d0823c70e32397ade53e3d1738563cbaf843f1cf02df0f42e78fea
  - `StringerAfloat_1.png` c3c2477841a7b6e6fe6a6d7c7e122d24f6ef429de4149f4ecf15309daf099489
  - `StringerAfloat_2.png` d46f326a1a5d56f02ff36e1aa7d7456de126dae6a07d4ec39c04f285c99d82cf
  - `StringerAfloat_3.png` 1e651222eae42fe26c43bc95d4745b9e8513860401d5434b75a5dce84c3f68c1
- **Not covered:** the drawing's placement and layering in game are code (`Source/Visuals/StringerDraw.cs`), not this art; the stills above are where they are checked.

Approval is final: a change to these pixels, the framing or the colour is a new candidate that needs a new approval.
