"""Contact sheets of urchin barren candidates from in-game captures (ticket 43).

Reads one run of the DevTests batch spearfishing-urchin-look (DevTests/UrchinLookBatch.cs): its stills and urchin-look.jsonl,
which gives each still's pixels per cell and every block's and barren's screen rectangle. Every pixel on the sheets is cropped
from those game stills; nothing is modelled.

Usage: python -I ingame_sheet.py <run folder> <out dir> [<key> ...]

Keys are the round names in the run (the candidate folder names under <evidence root>/urchin-candidates, or "deployed").
Writes urchin-barren-ingame-deep.png (deep sea, beyond the shore veil: normal zoom and the closest zoom) and
urchin-barren-ingame-shallow.png (shallow sea, inside the shore veil: normal zoom at two moments of the swell).
"""
import json
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

FLOORS = [("reef", "reef"), ("kelp-brown", "brown kelp"), ("kelp-olive", "olive kelp")]
LABELS = {"deployed": "B  drained floor (approved, deployed)", "B-drained-floor": "B  drained floor (approved)",
          "D-bleached-floor": "D  bleached floor", "E-coralline-pink": "E  coralline pink", "F-lifted-drained": "F  B lifted"}
BG, FG, DIM = (24, 26, 28), (235, 235, 235), (170, 170, 170)
GAP, LEFT, HEAD = 16, 250, 40


def font(size):
    for name in ("segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"):
        try:
            return ImageFont.truetype(name, size)
        except OSError:
            pass
    return ImageFont.load_default()


def shots(run):
    return {d["name"]: d for d in (json.loads(line) for line in (run / "urchin-look.jsonl").read_text().splitlines() if line)}


def block_of(shot, floor, depth):
    return next(b for b in shot["blocks"] if b["floor"] == floor and b["depth"] == depth)


def normal_crop(run, meta, name, floor, depth):
    """The block and one and a half cells round it, at normal zoom (32 px per cell)."""
    shot = meta[name]
    x0, y0, x1, y1 = block_of(shot, floor, depth)["block"]
    m = 1.5 * shot["pxPerCell"]
    return Image.open(run / f"urchin-look-{name}.png").convert("RGB").crop((round(x0 - m), round(y0 - m), round(x1 + m), round(y1 + m)))


def close_crop(run, meta, name, floor, depth, w_cells=8, h_cells=6):
    """At the closest zoom, centred on the barren's west edge: healthy cover on the left, barren on the right."""
    shot = meta[name]
    ppc = shot["pxPerCell"]
    x0, y0, x1, y1 = block_of(shot, floor, depth)["barren"]
    cy = (y0 + y1) / 2
    return Image.open(run / f"urchin-look-{name}.png").convert("RGB").crop(
        (round(x0 - w_cells / 2 * ppc), round(cy - h_cells / 2 * ppc), round(x0 + w_cells / 2 * ppc), round(cy + h_cells / 2 * ppc)))


def sheet(rows, columns, title, note, path):
    """rows: [(label, [image per column])]; columns: [header per column]."""
    widths = [max(r[1][c].width for r in rows) for c in range(len(columns))]
    heights = [max(im.height for im in r[1]) for r in rows]
    W = LEFT + sum(widths) + GAP * (len(columns) + 1)
    H = 110 + HEAD + sum(heights) + GAP * len(rows) + 60
    out = Image.new("RGB", (W, H), BG)
    d = ImageDraw.Draw(out)
    d.text((16, 14), title, fill=FG, font=font(30))
    d.text((16, 60), note, fill=DIM, font=font(17))
    x = LEFT + GAP
    for c, header in enumerate(columns):
        d.text((x, 110), header, fill=FG, font=font(19))
        x += widths[c] + GAP
    y = 110 + HEAD
    for (label, images), h in zip(rows, heights):
        d.text((16, y + 8), label, fill=FG, font=font(21))
        x = LEFT + GAP
        for c, im in enumerate(images):
            out.paste(im, (x, y))
            x += widths[c] + GAP
        y += h + GAP
    d.text((16, H - 40), "Game captures, RimWorld 1.7 with Waves, noon, clear weather. Candidates were swapped into the barren "
           "materials in the running game; nothing on this sheet is modelled.", fill=DIM, font=font(15))
    path.parent.mkdir(parents=True, exist_ok=True)
    out.save(path)
    print(path)


def main():
    run, out = Path(sys.argv[1]), Path(sys.argv[2])
    meta = shots(run)
    keys = sys.argv[3:] or sorted({n.split("-normal-")[0] for n in meta if "-normal-" in n})
    deep_rows, shallow_rows = [], []
    for key in keys:
        deep, shallow = [], []
        for floor, _ in FLOORS:
            deep.append(normal_crop(run, meta, f"{key}-normal-deep-a", floor, "deep"))
            deep.append(close_crop(run, meta, f"{key}-close-{floor}-deep", floor, "deep"))
            shallow.append(normal_crop(run, meta, f"{key}-normal-shallow-a", floor, "shallow"))
            shallow.append(normal_crop(run, meta, f"{key}-normal-shallow-b", floor, "shallow"))
        deep_rows.append((LABELS.get(key, key), deep))
        shallow_rows.append((LABELS.get(key, key), shallow))
    deep_cols = [h for _, label in FLOORS for h in (f"{label}, deep: normal zoom", f"{label}, deep: closest zoom")]
    shallow_cols = [h for _, label in FLOORS for h in (f"{label}, shallow: swell moment a", f"{label}, shallow: moment b")]
    sheet(deep_rows, deep_cols, "Urchin barren candidates in the game: deep sea (ticket 43)",
          "Each block is healthy cover with a 6x6-cell barren in its middle. Normal zoom is 32 px per cell; the closest zoom is "
          "the game's own (65 px per cell here), centred on the barren's west edge, healthy on the left.",
          out / "urchin-barren-ingame-deep.png")
    sheet(shallow_rows, shallow_cols, "Urchin barren candidates in the game: shallow sea, inside Waves' shore veil (ticket 43)",
          "The same blocks 3 to 18 cells off the beach, at normal zoom, at two moments about 2.5 s apart: Waves' swell bands "
          "and foam sweep over this strip. Kelp draws a faint copy over the veil; the barren layer does not.",
          out / "urchin-barren-ingame-shallow.png")


if __name__ == "__main__":
    main()
