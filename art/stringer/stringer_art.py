"""Candidate stringers for a diver carrying catch (readability ticket 01). Not approved: the user picks one.

Derived, not redrawn: every fish is the approved raw fish (art/raw-fish), drawn by that script's own fish_layer() and
with_outline(), which are run from its source after its SHA-256 (line endings as LF) is checked against APPROVAL.md. The fish
is turned, scaled to about 0.3 cells long and placed; nothing about its body is repainted. The cord, clip, ring and toggle
are drawn here, procedurally.

The game draws the stringer itself (StringerDraw in Source/Visuals), so each layer is small and centred where the code puts
it: on land at the pawn's left hip, in the water trailing at the swimmer's left side.

  Stringer_<stage>_<facing>.png   1-cell layer (128 px, drawSize 1), Graphic_Multi, the hanging view on land.
  StringerAfloat_<stage>.png      1-cell layer, Graphic_Single, seen from above in the water, nose toward the swimmer's
                                  heading (north); the game turns it with the heading.

Stages follow the fill over capacity, rounded up into thirds: 1 a few fish (2 drawn), 2 about half (4), 3 full (6). An empty
stringer is never drawn.

Candidates:
  A  Cord loop: a dark cord from a belt clip, the fish hung by the gills in a loose bunch, noses up.
  B  Steel ring: a ring at the hip, the fish hung from it in a fan.
  C  Line and toggle: a single rope line, the fish threaded one under another, a wooden toggle at the end.

Usage: python -I stringer_art.py <out_dir>
  Writes <cand>/Stringer_<stage>_<facing>.png, <cand>/StringerAfloat_<stage>.png and preview_<cand>_<stage>.png (the four
  facings on a grey stand-in pawn and the afloat layer on sea, for the contact sheet).
python -I stringer_art.py --export <cand> <textures_dir>
  Writes one candidate as the game's textures under <textures_dir>/Things/Spearfishing/Stringer/.
"""
import hashlib
import math
import sys
from pathlib import Path

from PIL import Image, ImageDraw

HERE = Path(__file__).resolve().parent
ART = HERE.parent
FISH_SCRIPT = ART / "raw-fish/raw_fish_art.py"
FISH_SHA = "8aa3b91719ef83f10b389395367a1d4eef013792f0a31d38416b9da6b091cab0"

PPC = 128            # output pixels per cell
SUPER = 4            # drawn at 4x (512 px per cell, the fish layer's own scale), reduced with Lanczos
S = PPC * SUPER      # canvas side at super scale: one cell
FISH_SCALE = 0.58    # the raw fish is 0.52 cells long; on the stringer about 0.3
OUTLINE = 2 * SUPER  # 2 px at 128 px per cell
CORD = (58, 44, 30, 255)
STEEL, STEEL_DARK = (170, 176, 182, 255), (92, 98, 104, 255)
WOOD = (140, 98, 58, 255)
INK = (12, 10, 10, 255)
SEA = (46, 92, 120)
STAGE_FISH = {1: 2, 2: 4, 3: 6}
FACINGS = ("south", "east", "north", "west")


def load_fish():
    src = FISH_SCRIPT.read_bytes().replace(b"\r\n", b"\n")
    if hashlib.sha256(src).hexdigest() != FISH_SHA:
        sys.exit("raw_fish_art.py does not match its approved SHA-256")
    text = src.decode("utf-8")
    text = text[:text.index("POSES = {")]  # the drawing functions only, not the export at the end
    scratch = HERE / "_fishscratch"
    argv, sys.argv = sys.argv, [str(FISH_SCRIPT), str(scratch)]
    ns = {"__name__": "raw_fish_art"}
    try:
        exec(compile(text, str(FISH_SCRIPT), "exec"), ns)
    finally:
        sys.argv = argv
        if scratch.exists() and not any(scratch.iterdir()):
            scratch.rmdir()
    fish = ns["fish_layer"]()  # 512 px canvas, nose to the right, 512 px per cell
    fish = fish.crop(fish.getbbox())
    w, h = fish.size
    fish = fish.resize((round(w * FISH_SCALE), round(h * FISH_SCALE)), Image.LANCZOS)
    return fish, ns["with_outline"]


FISH, WITH_OUTLINE = load_fish()


def turned(angle):
    """The fish turned anticlockwise by angle degrees (0: nose right, 90: nose up), on a padded canvas."""
    pad = max(FISH.size) + 8
    canvas = Image.new("RGBA", (pad, pad), (0, 0, 0, 0))
    canvas.alpha_composite(FISH, ((pad - FISH.width) // 2, (pad - FISH.height) // 2))
    return canvas.rotate(angle, resample=Image.BICUBIC, expand=True)


def put_fish(img, angle, nose_xy, flip=False):
    """Place a fish whose nose (the hang point) lands at nose_xy, in super-scale pixels."""
    f = turned(angle)
    if flip:
        f = f.transpose(Image.FLIP_LEFT_RIGHT)
    # The nose is the fish's far right before turning; find it after turning from the angle.
    half = FISH.width / 2 * 0.96
    a = math.radians(angle)
    nx, ny = math.cos(a) * half, -math.sin(a) * half
    if flip:
        nx = -nx
    x = round(nose_xy[0] - (f.width / 2 + nx))
    y = round(nose_xy[1] - (f.height / 2 + ny))
    layer = Image.new("RGBA", img.size, (0, 0, 0, 0))
    layer.alpha_composite(f, (max(0, x), max(0, y)), (max(0, -x), max(0, -y)))
    img.alpha_composite(WITH_OUTLINE(layer, OUTLINE))


def line(d, pts, fill, width):
    d.line(pts, fill=INK, width=width + 2 * SUPER, joint="curve")
    d.line(pts, fill=fill, width=width, joint="curve")


def clip(d, x, y):
    d.rounded_rectangle([x - 5 * SUPER, y - 7 * SUPER, x + 5 * SUPER, y + 4 * SUPER], radius=2 * SUPER, fill=STEEL, outline=INK, width=2 * SUPER)


# ------------------------------------------------------------------------------------------------- hanging (land) views
def hanging(cand, stage):
    """South view: the hang point near the top centre, fish below it, noses up."""
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    n = STAGE_FISH[stage]
    top = (S // 2, int(S * 0.16))
    over = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(over)
    if cand == "A":
        knot = (top[0], top[1] + 22 * SUPER)
        spread = [(-1, 0), (1, 0), (-2, 1), (2, 1), (0, 2), (-1, 3)][:n]
        hangs = [(knot[0] + sx * 11 * SUPER, knot[1] + 6 * SUPER + sy * 9 * SUPER) for sx, sy in spread]
        for hx, hy in sorted(hangs, key=lambda p: p[1]):
            put_fish(img, 90 + (hx - knot[0]) / SUPER * 0.9, (hx, hy))
        dd = ImageDraw.Draw(img)
        for hx, hy in hangs:
            line(dd, [knot, (hx, hy)], CORD, 2 * SUPER)
        line(dd, [top, knot], CORD, 3 * SUPER)
        clip(dd, *top)
    elif cand == "B":
        ring_c, r = (top[0], top[1] + 12 * SUPER), 9 * SUPER
        angles = [-50, 50, -20, 20, -80, 80][:n]
        hangs = []
        for ang in angles:
            a = math.radians(90 + ang)
            hangs.append((ring_c[0] - math.cos(a) * r, ring_c[1] + math.sin(a) * r, ang))
        for hx, hy, ang in sorted(hangs, key=lambda p: abs(p[2]), reverse=True):
            put_fish(img, 90 - ang * 0.8, (hx, hy + 3 * SUPER))
        dd = ImageDraw.Draw(img)
        dd.ellipse([ring_c[0] - r, ring_c[1] - r, ring_c[0] + r, ring_c[1] + r], outline=INK, width=6 * SUPER)
        dd.ellipse([ring_c[0] - r, ring_c[1] - r, ring_c[0] + r, ring_c[1] + r], outline=STEEL, width=3 * SUPER)
        dd.arc([ring_c[0] - r, ring_c[1] - r, ring_c[0] + r, ring_c[1] + r], 20, 160, fill=STEEL_DARK, width=2 * SUPER)
        line(dd, [top, (ring_c[0], ring_c[1] - r)], CORD, 3 * SUPER)
        clip(dd, *top)
    else:  # C
        top = (S // 2, int(S * 0.06))
        step = 13 * SUPER
        hangs = [(top[0] + (-7 if i % 2 else 7) * SUPER, top[1] + 12 * SUPER + i * step) for i in range(n)]
        end = (top[0], hangs[-1][1] + 30 * SUPER)
        dd = ImageDraw.Draw(img)
        line(dd, [top, end], CORD, 3 * SUPER)
        for i, (hx, hy) in enumerate(hangs):
            put_fish(img, 90 + (32 if i % 2 else -32), (hx, hy))
        dd = ImageDraw.Draw(img)
        line(dd, [top, (top[0], hangs[0][1])], CORD, 3 * SUPER)
        dd.rounded_rectangle([end[0] - 9 * SUPER, end[1] - 3 * SUPER, end[0] + 9 * SUPER, end[1] + 3 * SUPER], radius=3 * SUPER, fill=WOOD, outline=INK, width=2 * SUPER)
        clip(dd, *top)
    img.alpha_composite(over)
    return img


def facing_views(cand, stage):
    south = hanging(cand, stage)
    # North shows the stringer from behind; east and west in profile, a little narrower. Mirrored so the clip side stays
    # toward the pawn's body, which the code puts on the screen's side of the left hip for each facing.
    side = south.resize((int(S * 0.86), S), Image.LANCZOS)
    side_canvas = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    side_canvas.alpha_composite(side, ((S - side.width) // 2, 0))
    return {
        "south": south,
        "north": south.transpose(Image.FLIP_LEFT_RIGHT),
        "east": side_canvas.transpose(Image.FLIP_LEFT_RIGHT),
        "west": side_canvas,
    }


# --------------------------------------------------------------------------------------------------- afloat (top-down)
def afloat(cand, stage):
    """Seen from above trailing behind the swimmer: north is the heading, the tie point at the top."""
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    n = STAGE_FISH[stage]
    top = (S // 2, int(S * 0.14))
    if cand == "C":
        hangs = [(top[0] + (-7 if i % 2 else 7) * SUPER, top[1] + 10 * SUPER + i * 10 * SUPER) for i in range(n)]
        end = (top[0], hangs[-1][1] + 14 * SUPER)
        dd = ImageDraw.Draw(img)
        line(dd, [top, end], CORD, 3 * SUPER)
        for i, (hx, hy) in enumerate(hangs):
            put_fish(img, 90 + (25 if i % 2 else -25), (hx, hy))
        dd = ImageDraw.Draw(img)
        dd.rounded_rectangle([end[0] - 9 * SUPER, end[1] - 3 * SUPER, end[0] + 9 * SUPER, end[1] + 3 * SUPER], radius=3 * SUPER, fill=WOOD, outline=INK, width=2 * SUPER)
    else:
        knot = (top[0], top[1] + 8 * SUPER)
        # Trailing behind on the cord: a narrow fan, the later fish tied a little further back.
        angles = [-12, 12, -30, 30, 0, -46][:n]
        hangs = [(knot[0] + math.sin(math.radians(a)) * 6 * SUPER, knot[1] + 4 * SUPER + (10 * SUPER if i >= 4 else 0), a)
                 for i, a in enumerate(angles)]
        for hx, hy, a in sorted(hangs, key=lambda p: abs(p[2]), reverse=True):
            put_fish(img, 90 + a, (hx, hy))
        dd = ImageDraw.Draw(img)
        if cand == "B":
            r = 7 * SUPER
            dd.ellipse([knot[0] - r, knot[1] - r, knot[0] + r, knot[1] + r], outline=INK, width=6 * SUPER)
            dd.ellipse([knot[0] - r, knot[1] - r, knot[0] + r, knot[1] + r], outline=STEEL, width=3 * SUPER)
        line(dd, [top, knot], CORD, 3 * SUPER)
    # Half sunk: the whole layer tinted toward the sea, as the buoy's under-water band is.
    r, g, b, a = img.split()
    tint = Image.merge("RGB", (r, g, b))
    tint = Image.blend(tint, Image.new("RGB", img.size, SEA), 0.28)
    out = tint.convert("RGBA")
    out.putalpha(a)
    return out


def small(img):
    return img.resize((PPC, PPC), Image.LANCZOS)


# ------------------------------------------------------------------------------------------------------------ preview
LAND_BG, PAWN = (196, 186, 160, 255), (120, 120, 126, 255)
# Where the code puts the layer's centre from the pawn's draw position, in cells (x east, z north), and whether it is
# drawn over the body; must match StringerDraw. All over the body: facing east the left hip is away from the viewer, but a
# stringer hidden behind the body would not read, so it peeks out at the back of the hip instead.
LAND_AT = {"south": (0.30, -0.30, True), "north": (-0.30, -0.30, True), "east": (-0.16, -0.30, True), "west": (0.10, -0.30, True)}


def preview(cand, stage, views, floating):
    cell = PPC
    panel = int(cell * 1.8)
    # Three across, two down so the sheet tiles stay near square: south, east, north; west, afloat.
    out = Image.new("RGBA", (panel * 3, panel * 2), LAND_BG)
    spot = [(0, 0), (panel, 0), (2 * panel, 0), (0, panel), (panel, panel)]
    for i, facing in enumerate(FACINGS):
        p = Image.new("RGBA", (panel, panel), LAND_BG)
        d = ImageDraw.Draw(p)
        cx, cy = panel // 2, panel // 2
        x, z, front = LAND_AT[facing]
        lay = small(views[facing])
        at = (int(cx + x * cell - cell / 2), int(cy - z * cell - cell / 2))
        body = [cx - int(cell * (0.36 if facing in ("south", "north") else 0.26)), cy - int(cell * 0.30), cx + int(cell * (0.36 if facing in ("south", "north") else 0.26)), cy + int(cell * 0.42)]
        head = [cx - int(cell * 0.24), cy - int(cell * 0.62), cx + int(cell * 0.24), cy - int(cell * 0.16)]
        if not front:
            p.alpha_composite(lay, at)
        d = ImageDraw.Draw(p)
        d.rounded_rectangle(body, radius=int(cell * 0.18), fill=PAWN, outline=INK, width=3)
        d.ellipse(head, fill=PAWN, outline=INK, width=3)
        if front:
            p.alpha_composite(lay, at)
        ImageDraw.Draw(p).text((6, 4), facing, fill=INK)
        out.alpha_composite(p, spot[i])
    p = Image.new("RGBA", (panel, panel), SEA + (255,))
    d = ImageDraw.Draw(p)
    cx, cy = panel // 2, panel // 2
    # The swimmer heading north, sunk head; the layer trails at its left side and behind.
    lay = small(floating)
    p.alpha_composite(lay, (int(cx - 0.40 * cell - cell / 2), int(cy + 0.20 * cell - cell / 2)))
    d = ImageDraw.Draw(p)
    d.ellipse([cx - int(cell * 0.22), cy - int(cell * 0.22), cx + int(cell * 0.22), cy + int(cell * 0.22)], fill=PAWN, outline=INK, width=3)
    d.text((6, 4), "afloat", fill=(230, 240, 245, 255))
    out.alpha_composite(p, spot[4])
    return out


def write(cand, root, previews):
    root.mkdir(parents=True, exist_ok=True)
    for stage in STAGE_FISH:
        views = facing_views(cand, stage)
        for facing, img in views.items():
            small(img).save(root / f"Stringer_{stage}_{facing}.png")
        fl = afloat(cand, stage)
        small(fl).save(root / f"StringerAfloat_{stage}.png")
        if previews is not None:
            preview(cand, stage, views, fl).save(previews / f"preview_{cand}_{stage}.png")


if __name__ == "__main__":
    if sys.argv[1] == "--export":
        cand, textures = sys.argv[2], Path(sys.argv[3])
        dest = textures / "Things/Spearfishing/Stringer"
        write(cand, dest, None)
        for f in sorted(dest.glob("*.png")):
            print(f.name, hashlib.sha256(f.read_bytes()).hexdigest())
    else:
        out = Path(sys.argv[1])
        out.mkdir(parents=True, exist_ok=True)
        for cand in "ABC":
            write(cand, out / cand, out)
