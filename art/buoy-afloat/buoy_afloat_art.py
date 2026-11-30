"""Candidate looks for a buoy on a pawn floating home (ticket 44), for the wooden and the foam buoy.

Derived, not redrawn: each layer is the buoy's approved 512 px master (art/wooden-buoy, art/foam-buoy; their SHA-256 are checked
against APPROVAL.md first), cropped to its alpha bounds, scaled to the item sprite's size (the longer side 100 px at 128 px per
cell, as export() does), turned or mirrored for the facing, and given a waterline: the band along its lower edge is the part
under the water, tinted toward the sea and faded, with a pale line where the float meets the surface. Nothing is repainted.

A floating pawn is drawn in Waves' swimmer look: the body hidden, the head sunk 0.5 cells, and one of four facings (Rot4). So
each candidate is four layers, one per facing, on a 2-cell canvas (256 px, 128 px per cell, drawSize 2) centred on where the
game draws the swimmer's head. Each layer is drawn either over the head ("front") or under it ("back"), named in the file.

Candidates:
  A  Hugged: held across the chest just under the chin, crosswise to the way the pawn faces.
  B  Lying on it: lengthwise under the chest, the head at its front end and the tow end in the hands, the float trailing behind.
  C  Alongside: lengthwise at the pawn's right side, an arm over it, tow end forward.
  D  Alongside, no arm (the user's pick on 2026-11-19, from C): lengthwise at the pawn's right side, clear of the head in every
     facing, a little behind the head, tow end forward. A separate object floating beside the swimmer; no rope is drawn to the
     pawn (the wooden buoy's own cord tail is part of its approved master and stays). All four layers draw under the head.
     The game adds a gentle bob and drift (BuoyAfloat in Source/Visuals).

Usage: python -I buoy_afloat_art.py <out_dir>
  Writes <Buoy>_<cand>_<facing>_<front|back>.png (256x256) and preview.png (every layer on sea round a head marker).
python -I buoy_afloat_art.py --export <textures_dir>
  Writes candidate D as the game's textures, <textures_dir>/Things/Spearfishing/Apparel/Afloat/<Buoy>_<facing>.png (256x256,
  Graphic_Multi names), and prints each file's SHA-256 for APPROVAL.md.
"""
import hashlib
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

HERE = Path(__file__).resolve().parent
ART = HERE.parent

BUOYS = {
    "WoodenBuoy": (ART / "wooden-buoy/WoodenBuoy_master512.png", "e5abc2edcc08a15deef5d7d249e8d6ecd1745f1b7c527b95b844c0274b584745"),
    "FoamBuoy": (ART / "foam-buoy/FoamBuoy_master512.png", "2ea8939c455c322d10e1cea7205e834bad7ff06bfacf21a6d230fd3a6de297ac"),
}

PPC = 128             # output pixels per cell, as the item sprite
SUPER = 4             # drawn at 4x, reduced with Lanczos
CELLS = 2             # canvas size in cells (drawSize 2)
LENGTH = 100          # the float's longer side at 128 px per cell, the item sprite's export size
SEA = np.array([46, 92, 120], float)
FOAM = np.array([214, 240, 255], float)
UNDER_SHARE = 0.35    # share of the float's thickness under the water, along its lower edge
UNDER_TINT, UNDER_ALPHA = 0.55, 0.55

# Per candidate and facing: the float's axis ("h" across the screen, "v" up and down the screen), where its tow end points
# (right/left for h, top/bottom for v), its centre in cells from the head (x east, z north) and whether it draws over the head.
LAYOUT = {
    "A": {  # hugged, crosswise under the chin, tow end in the right hand
        "south": ("h", "left", (0.00, -0.30), True),
        "north": ("h", "right", (0.00, 0.12), False),
        "east": ("v", "bottom", (0.20, -0.26), True),
        "west": ("v", "top", (-0.20, -0.26), True),
    },
    "B": {  # lying on it, head at the front end, float trailing behind
        "south": ("v", "bottom", (0.00, 0.36), False),
        "north": ("v", "top", (0.00, -0.40), True),
        "east": ("h", "right", (-0.40, -0.06), False),
        "west": ("h", "left", (0.40, -0.06), False),
    },
    "C": {  # alongside at the right side, tow end forward
        "south": ("v", "bottom", (-0.42, 0.00), False),
        "north": ("v", "top", (0.42, 0.04), False),
        "east": ("h", "right", (0.00, -0.34), True),
        "west": ("h", "left", (0.00, 0.30), False),
    },
    "D": {  # alongside with no arm: clear of the head, trailing a little behind it, tow end forward
        "south": ("v", "bottom", (-0.62, 0.08), False),
        "north": ("v", "top", (0.62, -0.08), False),
        "east": ("h", "right", (-0.15, -0.56), False),
        "west": ("h", "left", (0.15, 0.50), False),
    },
}
NAMES = {"A": "Hugged", "B": "Lying on it", "C": "Alongside", "D": "Alongside, no arm"}
EXPORT = "D"
FACINGS = ("south", "east", "north", "west")


def load_master(name):
    path, want = BUOYS[name]
    got = hashlib.sha256(path.read_bytes()).hexdigest()
    if got != want:
        sys.exit(f"{path} is not the approved master (SHA-256 {got})")
    img = Image.open(path).convert("RGBA")
    return img.crop(img.getbbox())


def oriented(crop, axis, tow):
    """The master turned to the axis with its tow end (the master's right end) where asked. Transposing keeps the upper-left
    light; the other turns mirror it, which is the closest the master's own shading allows."""
    img = crop
    if axis == "h":
        if tow == "left":
            img = img.transpose(Image.FLIP_LEFT_RIGHT)
    else:
        img = img.transpose(Image.TRANSPOSE)  # right end to the bottom
        if tow == "top":
            img = img.transpose(Image.FLIP_TOP_BOTTOM)
    scale = LENGTH * SUPER / max(img.size)
    return img.resize((round(img.width * scale), round(img.height * scale)), Image.LANCZOS)


def waterline(float_img):
    """Tints the band along the float's lower edge as under the water and draws the pale cut where it meets the surface."""
    a = np.array(float_img, float)
    alpha = a[..., 3] / 255.0
    solid = alpha > 0.5
    h, w = solid.shape
    # The body's thickness across its axis (the median column height of a level float, row width of an upright one), so the
    # wooden buoy's cord tail does not count.
    cols, rows = solid.sum(axis=0), solid.sum(axis=1)
    thickness = np.median(cols[cols > 0]) if w >= h else np.median(rows[rows > 0])
    d = max(1, int(round(UNDER_SHARE * thickness)))
    # A pixel is under the water when the float ends within d pixels below it in its column.
    below = np.zeros_like(solid)
    for k in range(1, d + 1):
        shifted = np.zeros_like(solid)
        shifted[:-k] = solid[k:]
        below |= ~shifted
    under = solid & below
    rgb = a[..., :3]
    rgb[under] = rgb[under] * (1 - UNDER_TINT) + SEA * UNDER_TINT
    a[..., 3] = np.where(under, a[..., 3] * UNDER_ALPHA, a[..., 3])
    # The cut: the top row of the under-water band in each column, a few pixels thick, widened a little past the float's sides.
    cut = np.zeros_like(solid)
    top_of_under = under & ~np.vstack([np.zeros((1, w), bool), under[:-1]])
    cut |= top_of_under
    cut_img = Image.fromarray((cut * 255).astype(np.uint8)).filter(ImageFilter.MaxFilter(7))
    cut_m = np.array(cut_img, float) / 255.0
    line_a = cut_m * 0.75
    out_rgb = rgb * (1 - line_a[..., None]) + FOAM * line_a[..., None]
    out_a = np.maximum(a[..., 3], cut_m * 255 * 0.6 * (alpha > 0.05))
    return Image.fromarray(np.dstack([out_rgb, out_a]).clip(0, 255).astype(np.uint8), "RGBA")


def layer(crop, axis, tow, offset):
    big = CELLS * PPC * SUPER
    canvas = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    f = waterline(oriented(crop, axis, tow))
    cx = big / 2 + offset[0] * PPC * SUPER
    cy = big / 2 - offset[1] * PPC * SUPER
    canvas.alpha_composite(f, (round(cx - f.width / 2), round(cy - f.height / 2)))
    return canvas.resize((CELLS * PPC, CELLS * PPC), Image.LANCZOS)


def preview(out_dir, layers):
    """Every layer on flat sea round a plain head marker, for a quick look before the in-game captures."""
    cell = 256
    sheet = Image.new("RGBA", (cell * 4 * 2 + 40, cell * len(LAYOUT) + 20), (30, 30, 34, 255))
    for bi, buoy in enumerate(BUOYS):
        for ci, cand in enumerate(LAYOUT):
            for fi, facing in enumerate(FACINGS):
                img, front = layers[(buoy, cand, facing)]
                tile = Image.new("RGBA", (cell, cell), tuple(SEA.astype(int)) + (255,))
                head = Image.new("RGBA", (cell, cell), (0, 0, 0, 0))
                ImageDraw.Draw(head).ellipse((cell / 2 - 36, cell / 2 - 36, cell / 2 + 36, cell / 2 + 36), fill=(214, 170, 140, 255))
                for part in ((head, img) if front else (img, head)):
                    tile.alpha_composite(part)
                sheet.alpha_composite(tile, (bi * (cell * 4 + 40) + fi * cell, ci * cell + 10))
    sheet.convert("RGB").save(out_dir / "preview.png")


def main(out_dir):
    out_dir.mkdir(parents=True, exist_ok=True)
    layers = {}
    for buoy in BUOYS:
        crop = load_master(buoy)
        for cand, facings in LAYOUT.items():
            for facing, (axis, tow, offset, front) in facings.items():
                img = layer(crop, axis, tow, offset)
                img.save(out_dir / f"{buoy}_{cand}_{facing}_{'front' if front else 'back'}.png")
                layers[(buoy, cand, facing)] = (img, front)
    preview(out_dir, layers)


def export(tex_root):
    out = tex_root / "Things/Spearfishing/Apparel/Afloat"
    out.mkdir(parents=True, exist_ok=True)
    for buoy in BUOYS:
        crop = load_master(buoy)
        for facing in FACINGS:
            axis, tow, offset, front = LAYOUT[EXPORT][facing]
            assert not front, "the game draws every afloat layer under the head"
            path = out / f"{buoy}_{facing}.png"
            layer(crop, axis, tow, offset).save(path)
            print(f"{path.relative_to(tex_root).as_posix()} {hashlib.sha256(path.read_bytes()).hexdigest()}")


if __name__ == "__main__":
    if sys.argv[1] == "--export":
        export(Path(sys.argv[2]))
    else:
        main(Path(sys.argv[1]))
