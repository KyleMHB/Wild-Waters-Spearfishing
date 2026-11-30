"""Redraw candidates for the artificial reef, after the author found the approved C read as a flat icon (2026-11-20).

The author's answers: the one problem is the flat icon look (a square lattice seen straight down); it keeps no outline, since it
sits under the water like the reef overlay; and both a restyle of the steel frame and new designs are wanted.

So every candidate takes vanilla's three-quarter camera, as the hatchery redraw (F4) did: top surfaces seen from above and the
south faces below them, light from the upper left, a few broad shapes. What stays from the approved pipeline
(artificial_reef_art.py): greyscale, because the game multiplies the texture by vanilla Steel's colour; body alpha 0.8; a soft
dark rim and a faint contact shadow to the lower right in place of a black outline; and crust() for the half-way and
nearly-reef stages. The masters are 256 px (that script's S, which crust() needs) drawn from 4x supersampled masks, and the
exports are 128 px per cell, as the hatchery is; the game prints the frame on a 1x1 plane, so the size is free.

Usage: python -I reef_redraw_art.py <out_dir>
  Writes ArtificialReef-<key>.png (built), -<key>_HalfWay.png and -<key>_NearlyReef.png (128x128) and
  ArtificialReef-<key>_master256.png for G, H, I, G2 and C2.
"""
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

sys.path.insert(0, str(Path(__file__).resolve().parent))
from artificial_reef_art import S, BODY_ALPHA, SHADOW_ALPHA, blur, smoothstep, noise, crust  # noqa: E402

SS = 4          # supersampling for masks
OUT = 128       # export px per cell
TOP, SIDE, BACK = 0.86, 0.60, 0.50   # albedo of lit tops, south faces, and far parts seen through the frame


class Sheet:
    """Greyscale fill, coverage and a rough height (1 for tops), painted part by part, near parts last."""

    def __init__(self):
        self.grey = np.zeros((S, S))
        self.cover = np.zeros((S, S))
        self.height = np.zeros((S, S))

    @staticmethod
    def mask(draw):
        m = Image.new("L", (S * SS, S * SS), 0)
        draw(ImageDraw.Draw(m), SS)
        return np.asarray(m.resize((S, S), Image.BOX), dtype=float) / 255

    def poly(self, pts):
        return self.mask(lambda d, k: d.polygon([(x * S * k, y * S * k) for x, y in pts], fill=255))

    def ellipse(self, cx, cy, rx, ry):
        return self.mask(lambda d, k: d.ellipse(((cx - rx) * S * k, (cy - ry) * S * k, (cx + rx) * S * k, (cy + ry) * S * k), fill=255))

    def bar(self, a, b, w):
        def draw(d, k):
            d.line([(a[0] * S * k, a[1] * S * k), (b[0] * S * k, b[1] * S * k)], fill=255, width=int(w * S * k))
            for x, y in (a, b):
                r = w * S * k / 2
                d.ellipse((x * S * k - r, y * S * k - r, x * S * k + r, y * S * k + r), fill=255)
        return self.mask(draw)

    def paint(self, m, value, height, gradient=0.12):
        """Paint a part over what is there: value lit a little from the upper left across the part's own extent."""
        ys, xs = np.nonzero(m > 0.5)
        if len(xs):
            yy, xx = np.mgrid[0:S, 0:S].astype(float)
            u = (xx - xs.mean()) / max(np.ptp(xs) / 2, 1)
            v = (yy - ys.mean()) / max(np.ptp(ys) / 2, 1)
            fill = value * (1 - gradient * np.clip((u + v) / 2, -1, 1))
        else:
            fill = np.full((S, S), value)
        self.grey = self.grey * (1 - m) + fill * m
        self.height = self.height * (1 - m) + height * m
        self.cover = np.maximum(self.cover, m)

    def hole(self, m, depth=0.75):
        """Darken an opening in what is painted, without changing coverage."""
        self.grey = self.grey * (1 - depth * m)
        self.height = self.height * (1 - 0.5 * m)

    def master(self, seed, weathering=True):
        """The approved finish: faint weathering, a soft dark rim inside the edge, a contact shadow down-right."""
        grey = self.grey * (0.93 + 0.07 * noise(seed, 24)) if weathering else self.grey
        rim = 1 - smoothstep(0.0, 0.06, blur(self.cover, 5) - 0.5)
        grey = grey * (1 - 0.3 * rim * self.cover)
        shift = int(S * 0.04)
        shadow = blur(np.roll(np.roll(self.cover, shift, 0), shift, 1), 7) * (1 - self.cover)
        alpha = self.cover * BODY_ALPHA + shadow * SHADOW_ALPHA
        grey = np.where(self.cover > 0, grey, 0.0)
        rgba = np.dstack([np.clip(grey, 0, 1)] * 3 + [np.clip(alpha, 0, 1)])
        return Image.fromarray((rgba * 255 + 0.5).astype(np.uint8), "RGBA"), (self.height, self.cover)


def steel_frame_g():
    """G, the steel frame restyled: a welded pyramid frame standing on the floor, seen three-quarter. Its base is a rectangle
    foreshortened in depth; the legs rise to a smaller top ring lifted up the screen, so the frame has height. Far bars are
    darker and drawn first, the south bars and legs last and lit."""
    s = Sheet()
    w = 0.07
    bl, br, fl, fr = (0.14, 0.40), (0.86, 0.40), (0.10, 0.84), (0.90, 0.84)   # base: back left/right, front left/right
    tl, tr, ftl, ftr = (0.34, 0.14), (0.66, 0.14), (0.32, 0.40), (0.68, 0.40)  # top ring, lifted
    far = [(bl, br), (bl, tl), (br, tr), (tl, tr), ((0.5, 0.40), (0.5, 0.14))]
    for a, b in far:
        s.paint(s.bar(a, b, w * 0.85), BACK, 0.4)
    side = [(bl, fl), (br, fr), (tl, ftl), (tr, ftr), ((0.12, 0.62), (0.33, 0.27)), ((0.88, 0.62), (0.67, 0.27))]
    for a, b in side:
        s.paint(s.bar(a, b, w), SIDE + 0.06, 0.6)
    # The top ring's near edge and a plate welded on top: the lit top surface.
    plate = s.poly([tl, tr, ftr, ftl])
    s.paint(plate, TOP, 1.0)
    s.hole(s.poly([(0.42, 0.21), (0.58, 0.21), (0.59, 0.33), (0.41, 0.33)]), 0.55)
    # South face: the front base bar, the front legs and a crossbar, nearest of all.
    near = [(fl, fr), (fl, ftl), (fr, ftr), ((0.5, 0.84), (0.5, 0.40))]
    for a, b in near:
        s.paint(s.bar(a, b, w * 1.1), SIDE + 0.14, 0.7)
    s.paint(s.bar((0.21, 0.62), (0.79, 0.62), w * 0.9), SIDE + 0.1, 0.6)
    return s.master(61)


def concrete_module_h():
    """H, a sunk concrete reef module: a hollow block with an open top and two fish holes in its south face, and a smaller
    block beside it on the east, so the pair is not a symmetric badge."""
    s = Sheet()

    def block(x0, x1, top, front, bottom, holes):
        s.paint(s.poly([(x0, front), (x1, front), (x1, bottom), (x0, bottom)]), SIDE, 0.5)   # south face
        s.paint(s.poly([(x0, top), (x1, top), (x1, front), (x0, front)]), TOP, 1.0)          # top
        ix = (x1 - x0) * 0.2
        iy = (front - top) * 0.22
        s.hole(s.poly([(x0 + ix, top + iy), (x1 - ix, top + iy), (x1 - ix, front - iy), (x0 + ix, front - iy)]), 0.7)
        for hx, hr in holes:
            s.hole(s.ellipse(hx, (front + bottom) / 2, hr, (bottom - front) * 0.28), 0.75)

    block(0.62, 0.92, 0.42, 0.62, 0.84, [(0.77, 0.08)])
    block(0.08, 0.66, 0.18, 0.50, 0.86, [(0.24, 0.09), (0.50, 0.09)])
    return s.master(62)


def reef_ball_i():
    """I, a reef ball seen three-quarter: a cast dome on a ring base, its fish holes foreshortened on the curve."""
    s = Sheet()
    s.paint(s.ellipse(0.5, 0.78, 0.40, 0.12), SIDE - 0.05, 0.3)   # the base ring's south edge
    dome = np.maximum.reduce([s.ellipse(0.5, 0.52, 0.40, 0.36), s.ellipse(0.5, 0.78, 0.40, 0.12),
                              s.poly([(0.10, 0.52), (0.90, 0.52), (0.90, 0.78), (0.10, 0.78)])])
    s.paint(dome, SIDE + 0.08, 0.6, gradient=0.25)
    s.paint(s.ellipse(0.47, 0.42, 0.30, 0.24), TOP, 1.0, gradient=0.18)   # the lit crown
    for hx, hy, rx, ry in [(0.5, 0.36, 0.07, 0.05), (0.27, 0.52, 0.05, 0.06), (0.73, 0.52, 0.05, 0.06),
                           (0.38, 0.68, 0.06, 0.06), (0.62, 0.68, 0.06, 0.06)]:
        s.hole(s.ellipse(hx, hy, rx, ry), 0.8)
    return s.master(63)


def steel_frame_g2():
    """G2, G with clean lines after the author's pick ("G but clean up the lines", 2026-11-20): one projected frustum, its
    base rectangle, a smaller top ring lifted up the screen, four legs joining their corners, and one crossbar across the
    south face. Every bar has one width and ends on a corner, so nothing stubs past a joint; G's extra side struts, the doubled
    lines at its shoulders and its top plate are gone. Far edges are darker and drawn first, the south face last."""
    s = Sheet()
    w = 0.072
    bl, br, fl, fr = (0.12, 0.50), (0.88, 0.50), (0.10, 0.86), (0.90, 0.86)   # base: back and front corners
    tl, tr, ftl, ftr = (0.33, 0.14), (0.67, 0.14), (0.31, 0.34), (0.69, 0.34)  # top ring: back and front corners

    def bars(pairs, value, height, width=w):
        for a, b in pairs:
            s.paint(s.bar(a, b, width), value, height, gradient=0.06)

    bars([(bl, br), (bl, tl), (br, tr)], BACK, 0.4, w * 0.9)        # back of the base and the back legs
    bars([(bl, fl), (br, fr)], SIDE, 0.5)                            # base sides, along the floor
    bars([(tl, tr), (tl, ftl), (tr, ftr), (ftl, ftr)], TOP, 1.0)     # the top ring
    mid = 0.5
    cl = (fl[0] + (ftl[0] - fl[0]) * mid, fl[1] + (ftl[1] - fl[1]) * mid)
    cr = (fr[0] + (ftr[0] - fr[0]) * mid, fr[1] + (ftr[1] - fr[1]) * mid)
    bars([(fl, ftl), (fr, ftr), (cl, cr), (fl, fr)], SIDE + 0.14, 0.7)  # south face: front legs, crossbar, base bar
    return s.master(64)


def steel_frame_c2():
    """C2, the approved top-down steel frame C with clean lines, after the author chose it over G2 ("I prefer the old one
    clean it up like we did for g2", 2026-11-20). C's layout is kept: a square base ring, a small top ring at the centre, four
    corner legs and four mid-side crossbars rising to it. C's lumps and streaks came from lighting a blurred height field;
    here each part is a crisp shape of one width, legs and crossbars are drawn first so the rings cover their ends, and
    each sloping side of the pyramid has one value, lit from the upper left: north and west lighter, south and east darker."""
    s = Sheet()
    lo, hi, t0, t1 = 0.093, 0.907, 0.368, 0.632  # C's base and top ring on the cell (C drew them enlarged 1.1x)
    w = 0.0825                                   # C's bar width on the cell
    c = 0.5
    # Corner legs, lit by which sides of the pyramid they lie between.
    legs = [((lo + w / 2, lo + w / 2), (t0, t0), 0.82), ((hi - w / 2, lo + w / 2), (t1, t0), 0.70),
            ((hi - w / 2, hi - w / 2), (t1, t1), 0.56), ((lo + w / 2, hi - w / 2), (t0, t1), 0.70)]
    # Mid crossbars: north and west sides face the light, south and east away.
    cross = [((c, lo + w / 2), (c, t0), 0.80), ((lo + w / 2, c), (t0, c), 0.78),
             ((c, hi - w / 2), (c, t1), 0.58), ((hi - w / 2, c), (t1, c), 0.60)]
    # Flat steel, after the author asked to "remove the overly complex shading": one value for every bar and the base,
    # the top ring a step lighter as the highest part, no per-side values, gradients or weathering.
    for a, b, _ in legs + cross:
        s.paint(s.bar(a, b, w), 0.70, 0.6, gradient=0.0)
    ring = lambda x0, x1, width: np.clip(s.poly([(x0, x0), (x1, x0), (x1, x1), (x0, x1)])
                                         - s.poly([(x0 + width, x0 + width), (x1 - width, x0 + width), (x1 - width, x1 - width), (x0 + width, x1 - width)]), 0, 1)
    s.paint(ring(lo, hi, w), 0.70, 0.25, gradient=0.0)     # the base, on the floor
    s.paint(ring(t0, t1, w * 0.8), 0.80, 1.0, gradient=0.0)  # the top ring, a step lighter, its opening kept open
    return s.master(65, weathering=False)


CANDIDATES = {"G": ("Steel frame, three-quarter", steel_frame_g), "H": ("Concrete module", concrete_module_h),
              "I": ("Reef ball, three-quarter", reef_ball_i), "G2": ("Steel frame, clean lines", steel_frame_g2),
              "C2": ("C, clean lines", steel_frame_c2)}
STAGES = {"": 0.0, "_HalfWay": 0.5, "_NearlyReef": 0.9}   # crust() amounts, as the approved stages use


def shaded_crust(master, field, amount):
    """crust(), then the growth takes the shading of the shape under it, so a solid design (H, I) keeps its faces and holes
    as it crusts over; crust() alone paints one flat reef colour, which suited C's open lattice but floods a solid shape."""
    grown = np.asarray(crust(master, field, amount), dtype=float) / 255
    base = np.asarray(master, dtype=float) / 255
    lum = base[..., 0]
    ref = lum[base[..., 3] > 0.5].mean() if (base[..., 3] > 0.5).any() else 1.0
    k = np.clip(0.45 + 0.75 * lum / max(ref, 1e-6), 0.3, 1.5)[..., None]
    rgb = np.clip(grown[..., :3] * k, 0, 1)
    return Image.fromarray((np.dstack([rgb, grown[..., 3]]) * 255 + 0.5).astype(np.uint8), "RGBA")


def flat_crust(master, field, amount):
    """C2's stages: the whole frame blends evenly toward the reef overlay's colour and fades toward its alpha, with no
    blotches, so the growth stays as plain as the frame."""
    from artificial_reef_art import REEF_RGB
    base = np.asarray(master, dtype=float) / 255
    k = base[..., :1] / 0.70
    rgb = base[..., :3] * (1 - amount) + np.clip(REEF_RGB * 1.6 * k, 0, 1) * amount
    alpha = base[..., 3] * (1 - (1 - 0.55 / BODY_ALPHA) * amount * amount)
    return Image.fromarray((np.dstack([np.clip(rgb, 0, 1), alpha]) * 255 + 0.5).astype(np.uint8), "RGBA")


FLAT_STAGES = {"C2"}


def main(out_dir):
    out = Path(out_dir)
    out.mkdir(parents=True, exist_ok=True)
    for key, (name, draw) in CANDIDATES.items():
        master, field = draw()
        master.save(out / f"ArtificialReef-{key}_master256.png")
        for suffix, amount in STAGES.items():
            grow = flat_crust if key in FLAT_STAGES else shaded_crust
            stage = master if amount == 0 else grow(master, field, amount)
            stage.resize((OUT, OUT), Image.LANCZOS).save(out / f"ArtificialReef-{key}{suffix}.png")
        print(f"{key} {name}")


if __name__ == "__main__":
    main(sys.argv[1])
