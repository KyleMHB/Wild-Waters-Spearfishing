"""Ticket 42 candidates: the invasive predator fish, one generic top-down silhouette for sea and fresh water alike.

A white shape facing east (head to the right), like the shoal fish and the shark, that the renderer tints, scales,
fades, bends and turns by heading. Drawn procedurally with Pillow; no reference images, vanilla, Waves, Living Waters,
DLC or third-party art went into the shapes.

Three candidates, each different in silhouette and not only in length:
  A  Barracuda: long and slender, a pointed jaw, tiny pectorals, a small forked tail, two short dorsal marks.
  B  Pike: a broad, flat, rounded snout, a body that stays wide to far back, a long dark dorsal line set to the rear
     and a rounded paddle tail.
  C  Jack: a heavy torpedo with a deep, sharply forked tail on a thin stalk and swept sickle pectorals.

Sizes sit between the largest shoal fish (Long, 1.0 cell) and the shark (2.35 cells), so the predator reads as neither:
SIZE cells of canvas over the shallowest water, scaled like the shoal fish to DEEP_SIZE over the deepest. Its material
alpha (SHALLOW_ALPHA to DEEP_ALPHA) sits between the shoal fish (0.50 to 0.28) and the shark (0.85 to 0.70). The body is
drawn at texture alpha BODY / 255 and the dorsal marks at full alpha, so the tint shows a darker line down the back.

Textures are 128 x 128 (the fish's 64 would give about 43 texels per cell at 1.5 cells, much blurrier than the shoal at
about 107); at 1.5 cells that is about 85 texels per cell. One texture per depth blur level of art/depth_blur.py.

Usage:
  python -I predator_fish_art.py <out_dir> <sea.png> <river.png> [<texture_dir>]
      sea.png and river.png are in-game captures at normal zoom (kept in ignored work/, never shipped): sea from
      work/gear-look-2/shark-stills.png ("gone", deep ocean, SEA_PX px per cell) and river from
      work/river-check/frames/close-after.png (top middle frame, RIVER_PX px per cell). Writes the candidate textures,
      the panels for the contact sheet and the size strip into out_dir. With texture_dir it also writes the picked
      candidate's three textures there as PredatorFish_<Level>.png (only after approval; set PICK first).
  python -I predator_fish_art.py --sheets <panels_dir> <sheet_dir>
      Lays the panels out at 1:1 as predator-fish-candidates.png and predator-fish-sizes.png. (The Templates
      contact-sheet tool shrinks panels and draws version arrows, which suit a before/after, not candidates at
      normal zoom.)
"""
import math
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from depth_blur import BLUR_LEVELS, blur_levels  # noqa: E402

N = 128
ROOT = Path(__file__).resolve().parent.parent.parent
DIVE = ROOT / "Textures" / "Spearfishing" / "Dive"

# Canvas length in cells over the shallowest water, per candidate.
SIZE = {"A": 1.6, "B": 1.5, "C": 1.4}
NAMES = {"A": "Barracuda", "B": "Pike", "C": "Jack"}
SIZE_STRIP = (0.85, 1.0, 1.15)  # factors of SIZE for the size sheet
SHALLOW_ALPHA, DEEP_ALPHA = 0.62, 0.45
DEEP_SIZE = 0.72  # as the shoal fish (FishShoals.DeepSize)
# The shoal fish's own values (FishShoals.cs), for the fish drawn by script on the shallow panel.
FISH_SHALLOW_ALPHA, FISH_DEEP_ALPHA = 0.50, 0.28
FISH_SIZE = {"Slim": 0.55, "Stocky": 0.6, "Large": 0.85, "Long": 1.0}
SWAY = 0.07  # a little stiffer than the shoal fish's 0.09, softer than the shark's 0.06
PICK = "A"  # the author picked A, Barracuda (2026-11-19)

BODY = 200
RIDGE = 255
TINT = (8, 20, 26)  # FishShoals.Tint, the dive shadows' colour
WATER_SHALLOW = (58, 104, 100)
LABEL = (225, 235, 235)
# Measured on the captures: the swimmer is about one cell across and the shoal fish match their game sizes there.
SEA_PX, RIVER_PX = 66, 60
SHALLOW_PX = 66
PANEL = (600, 450)
font = ImageFont.load_default(size=15)


def profile(d, u, snout, stalk, hw, body=BODY):
    """A body outline from the snout (x = snout) to the tail stalk (x = stalk), symmetric about y = 64, in 128-space."""
    steps = 160
    xs = [snout - (snout - stalk) * i / steps for i in range(steps + 1)]
    top = [(x, 64 - hw((snout - x) / (snout - stalk))) for x in xs]
    bottom = [(x, 64 + hw((snout - x) / (snout - stalk))) for x in reversed(xs)]
    d.polygon([(x * u, y * u) for x, y in top + bottom], fill=body)


def mirrored(d, u, pts_, fill=BODY):
    for side in (-1, 1):
        d.polygon([(x * u, (64 + side * y) * u) for x, y in pts_], fill=fill)


def poly(d, u, pts_, fill=BODY):
    d.polygon([(x * u, (64 + y) * u) for x, y in pts_], fill=fill)


def barracuda(d, u):
    u = u * N / 128

    def hw(s):
        if s < 0.3:
            return 7.2 * math.sin(math.pi / 2 * s / 0.3) ** 1.15  # a long pointed jaw
        return 1.9 + 5.3 * (1 - (s - 0.3) / 0.7) ** 1.25

    profile(d, u, 125, 22, hw)
    mirrored(d, u, [(94, 6.5), (88, 11.5), (85, 11), (87, 6.5)])  # tiny pectorals
    mirrored(d, u, [(62, 5), (57, 8.5), (55, 8), (57, 4.5)])  # tiny pelvics
    # Small forked tail.
    poly(d, u, [(24, -2), (16, -7), (8, -12.5), (11, -6), (14, 0), (11, 6), (8, 12.5), (16, 7), (24, 2)])
    # Two short dorsal marks, the barracuda's two separate dorsal fins seen edge-on.
    poly(d, u, [(80, 0), (75, -1.8), (68, -1.8), (64, 0), (68, 1.8), (75, 1.8)], RIDGE)
    poly(d, u, [(44, 0), (40, -1.4), (34, -1.4), (31, 0), (34, 1.4), (40, 1.4)], RIDGE)


def pike(d, u):
    u = u * N / 128

    def hw(s):
        if s < 0.1:
            return 5.0 + 3.6 * math.sqrt(s / 0.1)  # a broad, flat, rounded duckbill snout
        if s < 0.62:
            return 8.6 + 0.9 * math.sin(math.pi * (s - 0.1) / 0.52)
        return 3.2 + 5.4 * (1 - (s - 0.62) / 0.38) ** 1.1

    profile(d, u, 124, 20, hw)
    # Round the snout's corners off: a half disc over the blunt end.
    d.ellipse([118 * u, 59 * u, 126 * u, 69 * u], fill=BODY)
    mirrored(d, u, [(98, 8), (93, 13), (89, 13.5), (88, 9)])  # small rounded pectorals
    mirrored(d, u, [(66, 9), (61, 12.5), (58, 12), (58, 9)])  # pelvics
    # Rear-set dorsal and anal fins seen from above: they flare the body slightly just ahead of the tail.
    mirrored(d, u, [(44, 7.5), (36, 9), (26, 7.5), (22, 4), (34, 6)])
    # Rounded paddle tail: a fan that widens from the stalk to a convex trailing edge (not a disc, which reads as a head).
    edge = [(4 + 6 * (1 - math.cos(math.radians(t))), 11 * math.sin(math.radians(t))) for t in range(-80, 81, 10)]
    poly(d, u, [(22, -3.2), (14, -7.5)] + edge + [(14, 7.5), (22, 3.2)])
    # A long dark dorsal line set to the rear.
    poly(d, u, [(66, 0), (58, -1.6), (34, -1.8), (24, 0), (34, 1.8), (58, 1.6)], RIDGE)


def jack(d, u):
    u = u * N / 128

    def hw(s):
        if s < 0.3:
            return 12.5 * math.sin(math.pi / 2 * s / 0.3) ** 0.8  # blunt-pointed head
        return 1.6 + 10.9 * (1 - (s - 0.3) / 0.7) ** 1.6

    profile(d, u, 122, 30, hw)
    # Swept sickle pectorals, smaller than the shark's.
    mirrored(d, u, [(90, 10), (82, 17), (72, 22), (76, 15), (84, 10)])
    # Deep, sharply forked tail on a thin stalk.
    poly(d, u, [(32, -1.6), (24, -8), (12, -18), (5, -22), (12, -13), (17, -5), (19, 0), (17, 5), (12, 13), (5, 22),
                (12, 18), (24, 8), (32, 1.6)])
    poly(d, u, [(88, 0), (80, -2.2), (66, -2.6), (56, 0), (66, 2.6), (80, 2.2)], RIDGE)
    poly(d, u, [(54, 0), (46, -1.4), (34, 0), (46, 1.4)], 235)


SHAPES = {"A": barracuda, "B": pike, "C": jack}


def tinted(img, alpha):
    t = Image.new("RGBA", img.size, TINT + (0,))
    t.putalpha(img.getchannel("A").point(lambda v: int(v * alpha)))
    return t


def bend(img, phase, amp):
    """The game's sway: the tail half shifts sideways by a travelling wave, the head stays put."""
    w, h = img.size
    out = Image.new("RGBA", img.size, (255, 255, 255, 0))
    for x in range(w):
        t = 1 - x / (w - 1)
        off = amp * h * t * t * math.sin(phase + 2.4 * t)
        out.alpha_composite(img.crop((x, 0, x + 1, h)), (x, int(round(off))))
    return out


def place(bg, tex, size_px, alpha, cx, cy, heading, phase=0.8, sway=SWAY):
    f = tex.resize((max(4, int(size_px)), max(4, int(size_px))), Image.LANCZOS)
    f = bend(f, phase, sway)
    f = tinted(f, alpha).rotate(heading, expand=True, resample=Image.BICUBIC)
    bg.alpha_composite(f, (int(round(cx - f.width / 2)), int(round(cy - f.height / 2))))


def at_depth(depth):
    """Size factor, alpha and blur level for a swim depth 0 (shallowest) to 1 (deepest), as the shoal fish do."""
    level = ("Crisp", "Medium", "Soft")[round(depth * 2)]
    return 1 + (DEEP_SIZE - 1) * depth, SHALLOW_ALPHA + (DEEP_ALPHA - SHALLOW_ALPHA) * depth, level


def caption(bg, text):
    d = ImageDraw.Draw(bg)
    d.rectangle([0, bg.height - 24, bg.width, bg.height], fill=(20, 24, 28, 170))
    d.text((8, bg.height - 21), text, font=font, fill=LABEL)


def scale_panel(key, preds, fish):
    """The outline at twice game scale beside the shoal fish's slim, large and long outlines and a one-cell grid."""
    px = SHALLOW_PX * 2
    bg = Image.new("RGBA", PANEL, WATER_SHALLOW + (255,))
    d = ImageDraw.Draw(bg)
    for x in range(0, PANEL[0], px):
        d.line([(x, 0), (x, PANEL[1])], fill=(255, 255, 255, 40))
    for y in range(0, PANEL[1], px):
        d.line([(0, y), (PANEL[0], y)], fill=(255, 255, 255, 40))
    place(bg, preds["Crisp"], SIZE[key] * px, SHALLOW_ALPHA, 300, 120, 0, 0.0)
    for (name, cx, cy) in (("Slim", 90, 330), ("Large", 270, 330), ("Long", 470, 330)):
        place(bg, fish[name]["Crisp"], FISH_SIZE[name] * px, FISH_SHALLOW_ALPHA, cx, cy, 0, 0.0, 0.09)
    caption(bg, f"{key} {NAMES[key]}: {SIZE[key]} cells at 2x; below, slim, large, long fish; grid 1 cell")
    return bg


def shallow_panel(key, preds, fish):
    """Shallow water drawn by script: a slim shoal and a stocky shoal with the game's tint and alpha, and the predator."""
    bg = Image.new("RGBA", PANEL, WATER_SHALLOW + (255,))
    offsets = [(0, 0), (-0.7, 0.45), (-0.7, -0.45), (-1.35, 0.0), (-1.35, 0.85), (-1.35, -0.85), (-2.0, 0.4), (-2.0, -0.4)]
    for name, n, hx, hy, heading in (("Slim", 8, 470, 110, 20.0), ("Stocky", 5, 430, 340, -25.0)):
        a = math.radians(heading)
        for i in range(n):
            ox, oz = offsets[i]
            x = hx + (ox * math.cos(a) + oz * math.sin(a)) * SHALLOW_PX
            y = hy - (ox * math.sin(a) - oz * math.cos(a)) * SHALLOW_PX
            place(bg, fish[name]["Crisp"], FISH_SIZE[name] * SHALLOW_PX, FISH_SHALLOW_ALPHA, x, y,
                  heading + (i * 7 % 11) - 5, i * 1.3, 0.09)
    size, alpha, level = at_depth(0.0)
    place(bg, preds[level], SIZE[key] * size * SHALLOW_PX, alpha, 170, 230, 10)
    caption(bg, f"shallow water (script), {SHALLOW_PX} px/cell: {SIZE[key] * size:.2f} cells, alpha {alpha:.2f}")
    return bg


def capture_panel(preds, key, path, box, px, depth, cx, cy, heading, label):
    bg = Image.open(path).convert("RGBA").crop(box)
    size, alpha, level = at_depth(depth)
    place(bg, preds[level], SIZE[key] * size * px, alpha, cx, cy, heading)
    caption(bg, f"{label} (in-game), {px} px/cell: {SIZE[key] * size:.2f} cells, alpha {alpha:.2f}")
    return bg


# Crops of the captures and where the predator goes (crop pixels), heading towards the capture's shoal.
SEA_BOX, SEA_AT = (38, 0, 638, 450), (300, 140, 35)
RIVER_BOX, RIVER_AT = (100, 0, 700, 450), (150, 250, 30)
SEA_DEPTH, RIVER_DEPTH = 1.0, 0.5  # deep ocean; the river at mid depth (its fish draw at about 0.86 of full size)


def sheet(out_png, panels_dir, columns, title, subtitle):
    """Panels at 1:1 (so the captures stay at normal zoom), a row per candidate and a column per panel name."""
    big = ImageFont.load_default(size=28)
    mid = ImageFont.load_default(size=20)
    pad, head, side = 16, 110, 170
    w, h = PANEL
    img = Image.new("RGB", (side + len(columns) * (w + pad) + pad, head + len(SHAPES) * (h + pad) + pad), (30, 32, 36))
    d = ImageDraw.Draw(img)
    d.text((pad, 14), title, font=big, fill=(240, 240, 240))
    d.text((pad, 52), subtitle, font=mid, fill=(185, 190, 195))
    for c, (suffix, label) in enumerate(columns):
        d.text((side + c * (w + pad) + 6, head - 30), label, font=mid, fill=(220, 225, 230))
    for r, key in enumerate(SHAPES):
        y = head + r * (h + pad)
        d.text((pad, y + h // 2 - 12), f"{key} {NAMES[key]}", font=mid, fill=(240, 240, 240))
        for c, (suffix, _) in enumerate(columns):
            img.paste(Image.open(Path(panels_dir) / f"{key}-{suffix}.png").convert("RGB"), (side + c * (w + pad), y))
    img.save(out_png)
    print(out_png, img.size)


def main():
    if sys.argv[1] == "--sheets":
        panels, out_dir = sys.argv[2], Path(sys.argv[3])
        sheet(out_dir / "predator-fish-candidates.png", panels,
              [("1-scale", "Outline at 2x beside slim, large, long fish"), ("2-shallow", "Shallow water (script)"),
               ("3-river", "River (in-game capture)"), ("4-sea", "Deep sea (in-game capture)")],
              "Invasive predator fish: three candidates",
              "Panels at 1:1, normal zoom. Shallow drawn by script with the game's fish values; river and deep sea are "
              "in-game captures with the predator composited in.")
        sheet(out_dir / "predator-fish-sizes.png", panels,
              [("size-1", "Smaller (x0.85)"), ("size-2", "Proposed"), ("size-3", "Larger (x1.15)")],
              "Invasive predator fish: size options", "Over the river capture at mid depth, panels at 1:1.")
        return
    out = Path(sys.argv[1])
    out.mkdir(parents=True, exist_ok=True)
    sea, river = sys.argv[2], sys.argv[3]
    tex = Path(sys.argv[4]) if len(sys.argv) > 4 else None
    fish = {name: {lvl: Image.open(DIVE / f"Fish{name}_{lvl}.png").convert("RGBA") for lvl in BLUR_LEVELS}
            for name in FISH_SIZE}
    for key, fn in SHAPES.items():
        preds = blur_levels(fn, N)
        for level, img in preds.items():
            img.save(out / f"Predator{key}_{level}.png")
            if tex and key == PICK:
                img.save(tex / f"PredatorFish_{level}.png")
        scale_panel(key, preds, fish).save(out / f"{key}-1-scale.png")
        shallow_panel(key, preds, fish).save(out / f"{key}-2-shallow.png")
        capture_panel(preds, key, river, RIVER_BOX, RIVER_PX, RIVER_DEPTH, *RIVER_AT, "river").save(out / f"{key}-3-river.png")
        capture_panel(preds, key, sea, SEA_BOX, SEA_PX, SEA_DEPTH, *SEA_AT, "deep sea").save(out / f"{key}-4-sea.png")
        for i, factor in enumerate(SIZE_STRIP, 1):
            size, alpha, level = at_depth(RIVER_DEPTH)
            bg = Image.open(river).convert("RGBA").crop(RIVER_BOX)
            place(bg, preds[level], SIZE[key] * factor * size * RIVER_PX, alpha, *RIVER_AT)
            caption(bg, f"{SIZE[key] * factor:.2f} cells over the shallowest water")
            bg.save(out / f"{key}-size-{i}.png")
    print(out)


if __name__ == "__main__":
    main()
