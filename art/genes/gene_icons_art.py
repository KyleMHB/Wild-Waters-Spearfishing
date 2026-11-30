"""Procedural candidates for the three diving gene icons (diving genes ticket 06, part 1).

Vanilla's gene icons (`UI/Icons/Genes/Gene_*`) are 128x128 RGBA: a few flat fills with at most one darker tone per part,
a black exterior contour about 4 px wide, black lines between parts about 3 px wide, and content inside roughly
18-110 px on each axis. These are drawn the same way at 4x (512 px masters) and reduced with Lanczos to 128.

Pieces: nictitating membrane, gills, enlarged spleen; three candidates each (A, B, C).

Usage: python -I gene_icons_art.py <out_dir> [<sheet.png> <vanilla_dir>]

Writes <Gene>-<key>-<name>.png and _master512.png into out_dir. Never writes to Textures/. The sheet needs a folder of
vanilla gene icons decoded from the local game (Gene_WebbedPhalanges.png, Gene_Darkvision.png, Gene_StrongStomach.png,
GeneBackground_Xenogene.png); they go on the sheet only, as references, and nothing here is drawn from them.
"""
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy import ndimage

S = 512  # master size
OUT = 128  # vanilla gene icon size
EXT = 16  # exterior contour on the master: 4 px at 128
MAT = 12  # line between parts on the master: 3 px at 128
SHADOW = 0.78  # the darker tone of a part, as a multiple of its fill

# Muted palette, saturation kept near vanilla's gene icons.
SKIN = (238, 236, 232)  # the pale body-part fill webbed phalanges uses for the hand
SKIN_DARK = (172, 170, 168)
SCLERA = (232, 230, 226)
IRIS = (70, 92, 120)
PUPIL = (26, 30, 38)
MEMBRANE = (150, 196, 196)  # clear, faintly blue-green inner eyelid
WATER = (92, 150, 176)
GILL = (184, 104, 108)
GILL_SLIT = (120, 40, 50)
BONE = (226, 216, 196)
SPLEEN = (138, 72, 96)
VESSEL = (176, 70, 72)
BUBBLE = (196, 226, 236)


# --- Shape masks on the 512 master ---------------------------------------------------------------------------------

def canvas():
    return Image.new("L", (S, S), 0)


def as_mask(img):
    return np.asarray(img, dtype=np.uint8) > 127


def ellipse(cx, cy, rx, ry):
    img = canvas()
    ImageDraw.Draw(img).ellipse((cx - rx, cy - ry, cx + rx, cy + ry), fill=255)
    return as_mask(img)


def circle(cx, cy, r):
    return ellipse(cx, cy, r, r)


def polygon(points):
    img = canvas()
    ImageDraw.Draw(img).polygon([tuple(p) for p in points], fill=255)
    return as_mask(img)


def stroke(points, width):
    """A round-capped, round-jointed polyline."""
    img = canvas()
    d = ImageDraw.Draw(img)
    d.line([tuple(p) for p in points], fill=255, width=int(width), joint="curve")
    r = width / 2
    for x, y in (points[0], points[-1]):
        d.ellipse((x - r, y - r, x + r, y + r), fill=255)
    return as_mask(img)


def arc(cx, cy, r, a0, a1, width, n=40):
    t = np.radians(np.linspace(a0, a1, n))
    return stroke(list(zip(cx + r * np.cos(t), cy + r * np.sin(t))), width)


def union(*masks):
    out = np.zeros((S, S), bool)
    for m in masks:
        out |= m
    return out


def grow(mask, r):
    return ndimage.distance_transform_edt(~mask) <= r


def shrink(mask, r):
    return ndimage.distance_transform_edt(mask) > r


def offset(mask, dx, dy):
    """mask moved by (dx, dy), empty where it leaves the canvas."""
    out = np.zeros_like(mask)
    h, w = mask.shape
    ys, yd = (slice(0, h - dy), slice(dy, h)) if dy >= 0 else (slice(-dy, h), slice(0, h + dy))
    xs, xd = (slice(0, w - dx), slice(dx, w)) if dx >= 0 else (slice(-dx, w), slice(0, w + dx))
    out[yd, xd] = mask[ys, xs]
    return out


def lower_right(mask, k=26):
    """The part's lower-right rim: where vanilla's gene icons put their one darker tone (light from the upper left)."""
    return mask & ~offset(mask, -k, -k)


def tube(points, widths):
    """A filled band along a polyline whose half-width varies per point."""
    p = np.asarray(points, float)
    w = np.asarray(widths, float)
    d = np.gradient(p, axis=0)
    n = np.stack([-d[:, 1], d[:, 0]], axis=1)
    n /= np.linalg.norm(n, axis=1, keepdims=True)
    left = p + n * w[:, None]
    right = p - n * w[:, None]
    m = polygon(list(map(tuple, left)) + list(map(tuple, right[::-1])))
    r = w[0]
    m |= circle(p[0, 0], p[0, 1], r) if r > 1 else m
    r = w[-1]
    m |= circle(p[-1, 0], p[-1, 1], r) if r > 1 else m
    return m


# --- Rendering -----------------------------------------------------------------------------------------------------

class Icon:
    """Parts back to front, flat fills, black exterior contour and black lines where a part covers another."""

    def __init__(self):
        self.rgb = np.zeros((S, S, 3))
        self.body = np.zeros((S, S), bool)

    def part(self, mask, colour, shade=True, line=True, k=26):
        if line:
            self.rgb[grow(mask, MAT) & self.body & ~mask] = 0
        col = np.array(colour, float) / 255
        self.rgb[mask] = col
        if shade:
            self.rgb[lower_right(mask, k)] = col * SHADOW
        self.body |= mask
        return self

    def glaze(self, mask, colour, amount, edge=True):
        """A translucent sheet over what is already drawn, with a black line along its edge inside the body."""
        m = mask & self.body
        col = np.array(colour, float) / 255
        self.rgb[m] = self.rgb[m] * (1 - amount) + col * amount
        if edge:
            rim = m & ~shrink(m, MAT * 0.5) & shrink(self.body, MAT * 0.6)
            self.rgb[grow(rim, MAT * 0.25) & m] = 0
        return self

    def ink(self, mask):
        """Black detail inside the body (a slit, a pupil rim)."""
        self.rgb[mask & self.body] = 0
        return self

    def image(self):
        alpha = grow(self.body, EXT)
        out = np.dstack([self.rgb, alpha.astype(float)])
        return Image.fromarray((out * 255 + 0.5).astype(np.uint8), "RGBA")


def export(master):
    return master.resize((OUT, OUT), Image.LANCZOS)


# --- Nictitating membrane ------------------------------------------------------------------------------------------

def almond(cx, cy, a, h):
    """An eye: two circular arcs meeting at pointed corners, half-width a, half-height h."""
    r = (a * a + h * h) / (2 * h)
    return circle(cx, cy - h + r, r) & circle(cx, cy + h - r, r)


def eye(icon, cx, cy, a, h, iris_r):
    white = almond(cx, cy, a, h)
    icon.part(white, SCLERA, k=18)
    iris = circle(cx, cy, iris_r) & white
    icon.part(iris, IRIS, k=14)
    icon.part(circle(cx, cy, iris_r * 0.42) & white, PUPIL, shade=False, line=False)
    return white


def membrane_a():
    """A clear inner eyelid drawn across from the inner corner, its curved leading edge past the pupil."""
    icon = Icon()
    white = eye(icon, 256, 256, 178, 104, 84)
    sheet = white & circle(-40, 256, 360)  # leading edge at x = 320, bowed toward the outer corner
    icon.glaze(sheet, MEMBRANE, 0.62)
    return icon.image()


def membrane_b():
    """The membrane eye above two wave lines: an eye made for water."""
    icon = Icon()
    white = eye(icon, 256, 214, 168, 96, 78)
    icon.glaze(white & circle(-30, 214, 330), MEMBRANE, 0.62)
    for y, x0 in ((356, 108), (420, 140)):
        t = np.linspace(0, 1, 40)
        xs = x0 + t * (512 - 2 * x0)
        ys = y + 16 * np.sin(t * np.pi * 3)
        icon.part(stroke(list(zip(xs, ys)), 30), WATER, shade=False)
    return icon.image()


def membrane_c():
    """The membrane drawn shut over the whole iris, with two glassy highlight bars to show it is clear."""
    icon = Icon()
    white = eye(icon, 256, 256, 178, 104, 84)
    sheet = white & circle(-130, 256, 500)  # leading edge at x = 370, just past the iris
    icon.glaze(sheet, MEMBRANE, 0.55)
    bars = (polygon([(178, 220), (206, 192), (226, 212), (198, 240)])
            | polygon([(222, 190), (240, 172), (256, 188), (238, 206)]))
    icon.rgb[bars & sheet] = np.array((246, 250, 250)) / 255
    return icon.image()


# --- Gills -----------------------------------------------------------------------------------------------------------

def gills_a():
    """Three curved gill slits on a pale patch of neck skin."""
    icon = Icon()
    neck = polygon([(150, 92), (360, 92), (412, 210), (396, 420), (116, 420), (100, 220)])
    neck = shrink(grow(neck, 40), 40)  # round the corners
    icon.part(neck, SKIN, k=30)
    for x in (178, 256, 334):
        slit = arc(x - 150, 256, 150, -42, 42, 34)
        icon.part(slit, GILL_SLIT, shade=False)
        icon.part(shrink(slit, 7) & offset(slit, -8, 0), GILL, shade=False, line=False)
    return icon.image()


def frond(base, tip, n, width, filament):
    """An external gill stalk from base to tip with a comb of filaments along its upper side."""
    bx, by = base
    tx, ty = tip
    stalk = stroke([base, ((bx + tx) / 2, (by + ty) / 2 - 10), tip], width)
    d = np.array([tx - bx, ty - by], float)
    L = np.linalg.norm(d)
    u = d / L
    nrm = np.array([u[1], -u[0]])  # upper side
    fil = np.zeros((S, S), bool)
    for i in range(n):
        t = 0.28 + 0.72 * i / max(n - 1, 1)
        p = np.array(base) + d * t
        q = p + nrm * filament + u * filament * 0.35
        fil |= stroke([tuple(p), tuple(q)], width * 0.62)
    return stalk, fil


def gills_b():
    """Feathered external gills: three stalks fanning up from a pale base, each fringed with filaments."""
    icon = Icon()
    stalks = [((150, 380), (300, 118)), ((168, 396), (388, 220)), ((184, 410), (420, 344))]
    parts = [frond(b, t, 5, 34, 52) for b, t in stalks]
    for stalk, fil in parts:
        icon.part(fil, GILL, k=12)
    for stalk, fil in parts:
        icon.part(stalk, GILL, k=14, line=False)
    icon.part(ellipse(150, 392, 70, 56), SKIN, k=22)
    return icon.image()


def gills_c():
    """Two gill arches: pale curved bars, each with a comb of red filaments on its outer side."""
    icon = Icon()
    cx = 118
    for r in (100, 170):
        comb = np.zeros((S, S), bool)
        for ang in np.linspace(-54, 54, 7 if r < 150 else 9):
            t = np.radians(ang)
            p0 = (cx + r * np.cos(t), 256 + r * np.sin(t))
            p1 = (cx + (r + 50) * np.cos(t), 256 + (r + 50) * np.sin(t))
            comb |= stroke([p0, p1], 26)
        icon.part(comb, GILL, k=10)
        icon.part(arc(cx, 256, r, -60, 60, 30), BONE, k=10)
    return icon.image()


# --- Enlarged spleen -----------------------------------------------------------------------------------------------

def spleen(cx, cy, r):
    """A spleen: a curved, blunt-ended organ bowed toward the upper left around the centre (cx, cy), radius r, with
    two notches on its inner (concave) edge. Returns the mask and the middle of the inner edge (for the vessels)."""
    t = np.linspace(0, 1, 48)
    ang = np.radians(150 + 150 * t)  # lower left, round the upper left, to the upper right
    xs = cx + r * np.cos(ang)
    ys = cy + r * np.sin(ang)
    widths = r * (0.32 + 0.22 * np.sin(np.pi * t))
    m = tube(list(zip(xs, ys)), widths)
    for tt in (0.36, 0.64):
        i = int(tt * 47)
        ux, uy = np.cos(ang[i]), np.sin(ang[i])  # outward from the centre
        ex, ey = xs[i] - ux * widths[i], ys[i] - uy * widths[i]  # the inner edge
        m &= ~polygon([(ex - ux * 20, ey - uy * 20), (ex + ux * r * 0.2 - uy * 14, ey + uy * r * 0.2 + ux * 14),
                       (ex + ux * r * 0.2 + uy * 14, ey + uy * r * 0.2 - ux * 14)])
    i = 23
    hilum = (xs[i] - np.cos(ang[i]) * widths[i], ys[i] - np.sin(ang[i]) * widths[i])
    return m, hilum


def spleen_a():
    """An enlarged spleen on its own, with the splenic vessels leaving its inner hollow."""
    icon = Icon()
    m, (hx, hy) = spleen(296, 296, 150)
    icon.part(stroke([(hx - 10, hy - 10), (hx + 40, hy + 44), (hx + 58, hy + 110)], 30), VESSEL, shade=False)
    icon.part(m, SPLEEN, k=30)
    return icon.image()


def spleen_b():
    """The spleen with three air bubbles rising beside it: a held breath."""
    icon = Icon()
    m, _ = spleen(300, 320, 134)
    icon.part(m, SPLEEN, k=28)
    for x, y, r in ((392, 290, 30), (408, 206, 22), (386, 140, 15)):
        b = circle(x, y, r)
        icon.part(b, BUBBLE, shade=False)
        icon.rgb[circle(x - r * 0.35, y - r * 0.35, r * 0.28) & b] = 1.0
    return icon.image()


def spleen_c():
    """The spleen with two growth arcs on its outer side: an organ that swells to hold more."""
    icon = Icon()
    m, _ = spleen(306, 306, 112)
    icon.part(m, SPLEEN, k=26)
    for r in (196, 236):
        icon.part(arc(306, 306, r, 166, 284, 22), WATER, shade=False)
    return icon.image()


CANDIDATES = {
    "NictitatingMembrane": {
        "A": ("half-drawn", membrane_a),
        "B": ("over-waves", membrane_b),
        "C": ("drawn-shut", membrane_c),
    },
    "Gills": {
        "A": ("neck-slits", gills_a),
        "B": ("feathered", gills_b),
        "C": ("gill-arches", gills_c),
    },
    "EnlargedSpleen": {
        "A": ("organ", spleen_a),
        "B": ("breath-bubbles", spleen_b),
        "C": ("growth-arcs", spleen_c),
    },
}


# --- Measurements --------------------------------------------------------------------------------------------------

def outline_px(img):
    """Median black run inward from the alpha edge along rows and columns (every channel <= 25), at 128 px."""
    a = np.asarray(img.convert("RGBA"), dtype=float)
    solid = a[..., 3] > 127
    black = solid & (a[..., :3].max(axis=2) <= 25)
    runs = []
    for arr_s, arr_b in ((solid, black), (solid.T, black.T)):
        for row_s, row_b in zip(arr_s, arr_b):
            idx = np.flatnonzero(row_s)
            if idx.size == 0:
                continue
            for start, step in ((idx[0], 1), (idx[-1], -1)):
                n, i = 0, start
                while 0 <= i < row_s.size and row_b[i]:
                    n, i = n + 1, i + step
                runs.append(n)
    return float(np.median(runs))


def saturation_p90(img):
    a = np.asarray(img.convert("RGBA"), dtype=float) / 255
    keep = (a[..., 3] > 0.5) & (a[..., :3].max(axis=2) > 0.1)
    rgb = a[..., :3][keep]
    mx, mn = rgb.max(axis=1), rgb.min(axis=1)
    return float(np.percentile((mx - mn) / np.maximum(mx, 1e-6), 90))


def bbox(img):
    a = np.asarray(img.convert("RGBA"))[..., 3] > 8
    ys, xs = np.nonzero(a)
    return f"{xs.min()}-{xs.max()} x {ys.min()}-{ys.max()}"


def metrics(img):
    return f"outline {outline_px(img):.1f} px, sat p90 {saturation_p90(img):.2f}, bbox {bbox(img)}"


# --- Sheet ---------------------------------------------------------------------------------------------------------

def font(size):
    for name in ("segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"):
        try:
            return ImageFont.truetype(name, size)
        except OSError:
            pass
    return ImageFont.load_default()


def on_gene_card(icon, background, size):
    """A model of the xenotype editor's gene card: the xenogene hexagon with the icon over it, both at `size`.
    The proportions are an estimate, not measured from the game's UI code."""
    card = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    card.alpha_composite(background.resize((size, size), Image.LANCZOS))
    card.alpha_composite(icon.resize((size, size), Image.LANCZOS))
    return card


def sheet(made, path, vanilla_dir):
    refs = [("Webbed phalanges", "Gene_WebbedPhalanges"), ("Darkvision", "Gene_Darkvision"),
            ("Strong stomach", "Gene_StrongStomach")]
    vanilla = [(name, Image.open(vanilla_dir / f"{file}.png").convert("RGBA")) for name, file in refs]
    hexagon = Image.open(vanilla_dir / "GeneBackground_Xenogene.png").convert("RGBA")

    cell_w, gap, left, title_h = 330, 16, 260, 120
    row_h = 128 + 48 + 40
    rows = [("Vanilla (reference)", vanilla)] + [
        (gene, [(f"{k}  {n}", img) for k, (n, img) in cands.items()]) for gene, cands in made.items()]
    W = left + 3 * (cell_w + gap) + gap
    H = title_h + len(rows) * (row_h + gap) + 210
    out = Image.new("RGB", (W, H), (36, 38, 40))
    d = ImageDraw.Draw(out)
    d.text((16, 12), "Diving gene icons: candidates beside vanilla (diving genes ticket 06, part 1)",
           fill=(235, 235, 235), font=font(28))
    d.text((16, 54), "Each cell: the icon at its own 128 px on the panel colour, then on a model gene card at 87 px and "
           "44 px (xenogene hexagon under it; "
           "card sizes are estimates).",
           fill=(185, 185, 185), font=font(17))
    d.text((16, 80), "Numbers under each: black exterior outline width at 128 px, saturation p90, content bounds. "
           "Awaiting the author's pick.",
           fill=(185, 185, 185), font=font(17))
    y = title_h
    for label, items in rows:
        d.text((16, y + 50), label, fill=(235, 235, 235), font=font(22))
        x = left
        for name, img in items:
            d.text((x, y), name, fill=(220, 220, 220), font=font(16))
            panel = Image.new("RGBA", (128, 128), (52, 56, 60, 255))
            panel.alpha_composite(img)
            out.paste(panel, (x, y + 24))
            for size, ox in ((87, 140), (44, 240)):
                card = on_gene_card(img, hexagon, size)
                out.paste(card, (x + ox, y + 24 + (128 - size) // 2), card)
            d.text((x, y + 160), f"outline {outline_px(img):.1f}  sat {saturation_p90(img):.2f}",
                   fill=(170, 170, 170), font=font(14))
            d.text((x, y + 180), f"bounds {bbox(img)}", fill=(150, 150, 150), font=font(14))
            x += cell_w + gap
        y += row_h + gap

    # Line-up: one candidate from each gene beside webbed phalanges, as a xenotype's gene row might read.
    d.text((16, y + 8), "Line-up at 64 px", fill=(235, 235, 235), font=font(22))
    x = left
    for key in "ABC":
        lineup = [vanilla[0][1]] + [made[g][key][1] for g in made]
        d.text((x, y), f"webbed + all {key}", fill=(200, 200, 200), font=font(15))
        for i, img in enumerate(lineup):
            card = on_gene_card(img, hexagon, 64)
            out.paste(card, (x + i * 68, y + 24), card)
        x += 4 * 68 + 40
    y += 110
    d.text((16, y), "Vanilla icons decoded from the local game's Biotech Assets.zip for this sheet only; the candidates are "
           "drawn procedurally by gene_icons_art.py and use no vanilla, Waves or third-party pixels.",
           fill=(160, 160, 160), font=font(15))
    path.parent.mkdir(parents=True, exist_ok=True)
    out.save(path)
    print(path)


if __name__ == "__main__":
    out_dir = Path(sys.argv[1])
    out_dir.mkdir(parents=True, exist_ok=True)
    made = {}
    for gene, cands in CANDIDATES.items():
        made[gene] = {}
        for key, (name, make) in cands.items():
            stem = f"{gene}-{key}-{name}"
            master = make()
            master.save(out_dir / f"{stem}_master512.png")
            small = export(master)
            small.save(out_dir / f"{stem}.png")
            made[gene][key] = (name, small)
            print(f"{stem}.png  {metrics(small)}")
    if len(sys.argv) > 3:
        vanilla_dir = Path(sys.argv[3])
        for f in ("Gene_WebbedPhalanges", "Gene_Darkvision", "Gene_StrongStomach"):
            print(f"vanilla {f}  {metrics(Image.open(vanilla_dir / f'{f}.png'))}")
        sheet(made, Path(sys.argv[2]), vanilla_dir)
