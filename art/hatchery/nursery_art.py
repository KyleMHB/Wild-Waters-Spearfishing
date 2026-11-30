"""Redraw candidates for the hatchery (the fish nursery), after the author found the approved C2 did not sit with vanilla.

The author's reasons (2026-11-20): it reads as an app icon (a symmetric rounded plate filling the footprint), it has no height
(pure overhead, where vanilla production buildings show their body and a front face), it is too clean and vector-like, and its
water is too bright. Anchor: vanilla only, no house-style piece. New designs, not a restyle of C2.

Reference: in-game stills of the nursery beside vanilla production buildings (DevTests NurseryLookBatch,
run 20261120-174713-spearfishing-nursery-look-s1-bf3415de). The biofuel refinery is the closest role: free-standing light-grey
cylinders seen three-quarter, each with its top and its front face, joined by copper pipe, with open ground between them and no
base plate. The paste dispenser and stove are boxes with a light top and a darker front face. No vanilla pixels are used.

Rendering for every candidate: three-quarter camera (tops plus south-facing front faces), light from the upper left, a black
exterior contour (LINE, 2.25 px at 64 px per cell) and black lines only between materials; faces of one material differ by value
only. Light warm steel, muted deep water (saturation about 0.35), copper pipe, one small green power light. A soft, low-frequency
value variation keeps large faces from reading as flat vector fills.

Usage: python -I nursery_art.py <out_dir>
  Writes Hatchery{D,E,F,F2,F3,F4}_master.png (1024x1024) and Hatchery{D,E,F,F2,F3,F4}.png (256x256, 128 px per cell, 2x2) to out_dir.
"""
import math
import sys
from pathlib import Path

import numpy as np
from scipy import ndimage

sys.path.insert(0, str(Path(__file__).resolve().parent))
from hatchery_art import Canvas, LINE, MAT_LINE, CELL, FRY, clip, fry_shapes, export_building, outline_px, sat_p90  # noqa: E402

STEEL_TOP = np.array([196, 196, 192], float)   # warm light steel, the tops
STEEL_SIDE = np.array([150, 151, 150], float)  # the same steel on a front face
STEEL_DARK = np.array([112, 114, 116], float)  # machinery housing
WATER = np.array([58, 88, 92], float)          # muted deep water, saturation 0.37
COPPER = np.array([170, 112, 66], float)       # pipe
LIGHT = np.array([104, 168, 88], float)        # power light
HAY = np.array([168, 146, 98], float)          # feed lid
SLOT = np.array([44, 46, 48], float)           # vents and openings

S = 2 * CELL
RNG = np.random.default_rng(20261120)
GRAIN = ndimage.gaussian_filter(RNG.standard_normal((S, S)), 22)
GRAIN /= np.abs(GRAIN).max()


def flat(color):
    return np.zeros((S, S, 3)) + color


def cyl_shade(c, x0, x1, base, strength=0.30):
    """A vertical cylinder's front lit from the left: bright left of centre, dark at the right edge."""
    xx = np.mgrid[0:c.h, 0:c.w][1].astype(float)
    u = np.clip((xx - (x0 + x1) / 2) / ((x1 - x0) / 2), -1, 1)
    light = 1.0 - strength * u + 0.10 * np.exp(-((u + 0.45) ** 2) / 0.05)
    return np.clip(base[None, None, :] * light[..., None], 0, 255)


def tank(c, cx, top, rx, ry, height, water_rx=None, curved_band=False, rim_width=None):
    """An open-top steel tank: body front face, a lit top rim, and recessed water with fry."""
    bottom = top + height
    body = np.maximum(c.ellipse(cx, bottom, rx, ry), c.poly([(cx - rx, top), (cx + rx, top), (cx + rx, bottom), (cx - rx, bottom)]))
    body = np.maximum(body, c.ellipse(cx, top, rx, ry))
    c.part(body, cyl_shade(c, cx - rx, cx + rx, STEEL_SIDE))
    rim = c.ellipse(cx, top, rx, ry)
    c.tint(rim, c.shade(rim, STEEL_TOP, strength=0.16, highlight=0.05))
    wrx = water_rx or rx - 30
    wry, wy = wrx * ry / rx, top + 4
    if rim_width:
        # F3, after the author marked the rim on F2 ("the rim should go all the way around a bit better"): the water is
        # centred on the top and the steel showing past its material line is rim_width across and about 0.7 of it top and
        # bottom (foreshortened), where F2's scaled water left almost none at the top.
        wrx, wry, wy = rx - MAT_LINE - rim_width, ry - MAT_LINE - rim_width * 0.7, top
    water = c.ellipse(cx, wy, wrx, wry)
    c.part(water, c.shade(water, WATER, strength=0.20, highlight=0.06, invert=True), line=MAT_LINE)
    spots = [(cx + wrx * 0.55 * math.cos(a), wy + wry * 0.5 * math.sin(a), math.degrees(a) + 100)
             for a in np.linspace(0.4, 0.4 + 2 * math.pi, 4, endpoint=False)]
    c.tint(clip(fry_shapes(c, spots, wrx * 0.26) * water), FRY)
    # A band welded round the body, same steel, shown by value only. Curved, it follows the near half of the cylinder like
    # the tank's bottom edge (F2, the author's refinement); straight, it is the first candidates' flat stripe.
    yb = top + height * 0.55
    if curved_band:
        xs = np.linspace(cx - rx, cx + rx, 81)
        arc = [(x, yb + ry * math.sqrt(max(0.0, 1 - ((x - cx) / rx) ** 2))) for x in xs]
        band = c.poly(arc + [(x, y + 22) for x, y in reversed(arc)])
    else:
        band = c.poly([(cx - rx, yb), (cx + rx, yb), (cx + rx, yb + 22), (cx - rx, yb + 22)])
    c.tint(band * body, cyl_shade(c, cx - rx, cx + rx, STEEL_SIDE * 0.86))
    return body


def box(c, x0, y0, x1, y1, depth, top_color, side_color, r=18):
    """A box seen three-quarter: lit top face above a darker south face, one material, no line between them."""
    whole = c.rrect(x0, y0, x1, y1 + depth, r)
    c.part(whole, c.shade(whole, side_color, strength=0.18))
    top = c.rrect(x0, y0, x1, y1, r)
    c.tint(top, c.shade(top, top_color, strength=0.16, highlight=0.05))
    return top


def light(c, x, y, r=22):
    m = c.ellipse(x, y, r, r)
    c.part(m, c.shade(m, LIGHT, strength=0.2, highlight=0.25), line=MAT_LINE)


def vents(c, x0, x1, y, n, step=26, h=12):
    for i in range(n):
        v = c.rrect(x0, y + i * step, x1, y + i * step + h, 5)
        c.part(v, flat(SLOT), line=0)


def pipe(c, pts, width=34):
    m = c.stroke(pts, width)
    c.part(m, c.shade(m, COPPER, strength=0.24, highlight=0.10), line=MAT_LINE)


def finish(c):
    """Soft value variation (about 4%) over the opaque art, so large faces are not flat fills."""
    k = 1.0 + 0.04 * GRAIN
    on = c.alpha > 0
    c.rgb[on] = np.clip(c.rgb[on] * k[on][:, None], 0, 255)
    return c.image()


# ---- Candidates ------------------------------------------------------------------------------------------------------------

def hatchery_d():
    """Twin tanks: two open-top steel tanks side by side across the north of the footprint, piped to a low pump and feeder
    cabinet in the south centre, with open ground between the parts."""
    c = Canvas(S, S)
    pipe(c, [(300, 560), (300, 700), (420, 700)])
    pipe(c, [(724, 560), (724, 700), (604, 700)])
    tank(c, 290, 260, 200, 92, 250)
    tank(c, 734, 260, 200, 92, 250)
    top = box(c, 390, 620, 634, 800, 120, STEEL_TOP, STEEL_DARK * 1.08)
    lid = c.rrect(420, 646, 560, 770, 14)
    c.part(lid, c.shade(lid, HAY, strength=0.2), line=MAT_LINE)
    light(c, 596, 672)
    vents(c, 420, 604, 826, 3)
    return finish(c)


def hatchery_e():
    """Raceway: a long steel trough across the north of the footprint, split into two runs, with an aerator pump housing in the
    south-east and a feed bin in the south-west, joined to the trough by copper pipe."""
    c = Canvas(S, S)
    pipe(c, [(780, 640), (780, 560)])
    pipe(c, [(250, 650), (250, 560)], width=28)
    trough = box(c, 70, 150, 954, 500, 110, STEEL_TOP, STEEL_SIDE)
    for x0, x1 in ((112, 494), (530, 912)):
        water = c.rrect(x0, 190, x1, 462, 16)
        c.part(water, c.shade(water, WATER, strength=0.18, highlight=0.05, invert=True), line=MAT_LINE)
        cx = (x0 + x1) / 2
        spots = [(cx - 110, 260, 10), (cx + 60, 300, 190), (cx - 30, 400, 20), (cx + 120, 410, 170)]
        c.tint(clip(fry_shapes(c, spots, 70) * water), FRY)
    box(c, 640, 620, 920, 800, 130, STEEL_DARK * 1.25, STEEL_DARK)
    fan = c.ellipse(760, 708, 70, 62)
    c.part(fan, flat(SLOT), line=MAT_LINE)
    hub = c.ellipse(760, 708, 22, 20)
    c.part(hub, c.shade(hub, STEEL_TOP, strength=0.2), line=0)
    light(c, 880, 660)
    vents(c, 680, 880, 830, 3)
    bin_top = box(c, 140, 640, 360, 790, 120, STEEL_TOP, STEEL_SIDE)
    lid = c.rrect(166, 662, 334, 768, 14)
    c.part(lid, c.shade(lid, HAY, strength=0.2), line=MAT_LINE)
    return finish(c)


def hatchery_f():
    """Pond tank: one large open-top tank on the west, the nursery's old idea given a body, with a tall pump and feeder
    cabinet on the east and a copper pipe from the cabinet over the rim."""
    c = Canvas(S, S)
    tank(c, 400, 300, 320, 140, 320, water_rx=280)
    cab_top = box(c, 760, 200, 960, 330, 470, STEEL_TOP, STEEL_DARK * 1.1)
    lid = c.rrect(784, 222, 936, 310, 14)
    c.part(lid, c.shade(lid, HAY, strength=0.2), line=MAT_LINE)
    light(c, 860, 400)
    vents(c, 790, 930, 470, 6)
    pipe(c, [(770, 560), (700, 560), (640, 420), (560, 330)])
    return finish(c)


def hatchery_f2(rim_width=None, cabinet_depth=470, pipe_y=690):
    """F refined after the author's pick (2026-11-20): "the tube should go in the bottom and the stripe should curve on the
    cylinder in the middle should follow the curve of the tank aka be mirrored vertically". The copper pipe now runs level
    from the cabinet's foot into the tank's lower right side, ending in a flange on the body; the band curves with the near
    half of the cylinder, parallel to its bottom edge. Everything else is F's."""
    c = Canvas(S, S)
    tank(c, 400, 300, 320, 140, 320, water_rx=280, curved_band=True, rim_width=rim_width)
    pipe(c, [(780, pipe_y), (680, pipe_y)])
    flange = c.ellipse(672, pipe_y, 16, 34)
    c.part(flange, c.shade(flange, COPPER * 0.92, strength=0.2), line=MAT_LINE)
    box(c, 760, 200, 960, 330, cabinet_depth, STEEL_TOP, STEEL_DARK * 1.1)
    lid = c.rrect(784, 222, 936, 310, 14)
    c.part(lid, c.shade(lid, HAY, strength=0.2), line=MAT_LINE)
    light(c, 860, 400)
    vents(c, 790, 930, 470, 6)
    return finish(c)


def hatchery_f3():
    """F2 with an even rim all the way round the water (the author's mark on F2, 2026-11-20)."""
    return hatchery_f2(rim_width=44)


def hatchery_f4():
    """F3 with the cabinet's foot level with the tank's lowest point (330 + 430 = 760 = 300 + 320 + 140) and the pipe raised
    to meet the body higher up, both marked by the author on F3 (2026-11-20): "make the bottom of the square piece aligned to
    the bottom of the cylinder and make the pipe connect move up as well"."""
    return hatchery_f2(rim_width=44, cabinet_depth=430, pipe_y=630)


CANDIDATES = {"D": ("Twin tanks", hatchery_d), "E": ("Raceway", hatchery_e), "F": ("Pond tank with cabinet", hatchery_f),
              "F2": ("Pond tank with cabinet, refined", hatchery_f2),
              "F3": ("Pond tank with cabinet, even rim", hatchery_f3),
              "F4": ("Pond tank with cabinet, aligned foot", hatchery_f4)}


def main(out_dir):
    out = Path(out_dir)
    out.mkdir(parents=True, exist_ok=True)
    for key, (name, draw) in CANDIDATES.items():
        master = draw()
        master.save(out / f"Hatchery{key}_master.png")
        tex = export_building(master)
        tex.save(out / f"Hatchery{key}.png")
        print(f"{key} {name}: outline {outline_px(tex) * 64 / 128:.1f} px at 64 px per cell, saturation p90 {sat_p90(tex):.2f}")


if __name__ == "__main__":
    main(sys.argv[1])
