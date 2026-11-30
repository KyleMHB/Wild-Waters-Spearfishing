"""Animate fish swimming slowly round the nursery tank's feeder, on the author's tank artwork.

Inputs (the author's art):
- tank.png: the tank without fish, 612x792.
- fish-area.png: the tank's rim (grey ring) and the feeder above the water (grey), at the rim's place in tank.png. Fish show
  only inside the ring and never over the feeder; they do cross the back wall, and pass in front of the feeder where it
  fades into the water.

The fish are one species, the game's slim dive outline (Textures/Spearfishing/Dive/FishSlim_Medium.png, head to the right),
widened to the author's plumper fish and drawn as a black overlay. As in the author's drawing they sit at two depths: big
fish near the surface are darker and crisper, small deep ones lighter and softer. They swim anticlockwise (seen from above).
The school repeats every quarter turn, so one quarter lap is a seamless loop: FRAMES frames cover it, and the whole tank
appears to turn once every 4 * FRAMES frames.

Writes frames/Nursery_NNN.png (full canvas, transparent, lossless) and preview.webp (lossless, for looking at only), and
the game's textures (the hatchery, 2x2 at 128 px per cell):
- Textures/Things/Spearfishing/Building/Hatchery.png: the whole tank, from frame 0, so a blueprint or a hatchery that
  is not drawn in real time still shows fish.
- Textures/Things/Spearfishing/Building/HatcheryWater/HatcheryWater_NNN.png: only the water, one per frame. The game
  draws the tank once into the map mesh and only this small piece each frame (CompHatchery.PostDraw). Its rectangle sits
  on 16 px boundaries of the tank texture so mipmaps and compression line up; its edge fades out on the rim, where every
  frame matches the tank texture, so no seam shows. The script prints the rectangle in cells for Buildings_Hatchery.xml.

    python -I art/nursery-tank/swim_anim.py
"""
import math
import os

import numpy as np
from PIL import Image
from scipy import ndimage

HERE = os.path.dirname(os.path.abspath(__file__))
DIVE = os.path.join(HERE, "..", "..", "Textures", "Spearfishing", "Dive")
SYMMETRY = 4  # the school repeats every 1/SYMMETRY lap
FRAMES = 75  # frames in one loop (a quarter lap): 15 a second, so 5 s a loop and 20 s a full lap
FRAME_MS = 1000 / 15  # the preview's frame time; in game, 4 ticks a frame
GAME_PX = 256  # the hatchery's texture: 2x2 cells at 128 px per cell
GAME_FILL = 0.97  # the tank's width across the texture
TEXTURES = os.path.join(HERE, "..", "..", "Textures", "Things", "Spearfishing", "Building")
SS = 4  # supersampling for the fish layer
# Depth, as in the author's drawing: fish near the surface are darker and crisper, deeper ones lighter and softer.
# The fish are solid (the water never shows through them). (R, G, B, edge blur in screen pixels) for depth 0 (surface)
# and 1 (deep), blended between.
SHALLOW = (8, 38, 54, 0.3)
DEEP = (12, 58, 80, 0.8)
# How far a fish at depth 1 sits below the surface, in screen pixels (about the back wall's band). A deeper fish draws lower,
# so the tank's walls hide it near the back and front, and the feeder's underwater column hides it when it passes behind.
DEPTH_PX = 28
FISH_SQUASH = 0.9  # how flat a fish heading up or down the screen draws
GIRTH = 1.4  # the slim outline widened to the plumper body of the author's fish
WIGGLE_DEG = 6
WIGGLES_PER_LOOP = 6
FISH_PX = 80  # screen length of a fish at scale 1; the outline fills its 64 px canvas

# One species (the slim outline, medium edges); only its size varies, smaller with depth as in the author's drawing.
# One quarter of the school: (shape, ring radius as a fraction of the fish area's, angle within the quarter 0..1, scale,
# depth 0..1).
QUARTER = [
    ("FishSlim_Medium", 0.76, 0.10, 1.00, 0.25),
    ("FishSlim_Medium", 0.52, 0.62, 0.92, 0.35),
    ("FishSlim_Medium", 0.84, 0.70, 0.62, 1.0),
    ("FishSlim_Medium", 0.62, 0.30, 0.58, 0.9),
    ("FishSlim_Medium", 0.40, 0.95, 0.55, 1.0),
]

tank = np.array(Image.open(os.path.join(HERE, "tank.png")).convert("RGBA")).astype(np.float32)
h, w = tank.shape[:2]

# Place fish-area.png on the tank by matching its ring to the tank's rim (the light grey of the rim).
area = np.array(Image.open(os.path.join(HERE, "fish-area.png")).convert("RGBA"))
rim = (np.abs(tank[..., 0] - 182) < 5) & (np.abs(tank[..., 2] - 182) < 5) & (tank[..., 3] > 200)
labels, n = ndimage.label(rim)
rim = labels == (np.argmax(ndimage.sum(rim, labels, range(1, n + 1))) + 1)
ry, rx = np.nonzero(rim)
ox, oy = rx.min(), ry.min()
solid = area[..., 3] > 128
ring_labels, _ = ndimage.label(solid)
ring = ring_labels == ring_labels[area.shape[0] // 2, 0]
inside = ndimage.binary_fill_holes(ring) & ~solid  # inside the ring, minus the feeder
allowed_small = ndimage.gaussian_filter(inside.astype(np.float32), 0.6)
allowed = np.zeros((h, w), np.float32)
allowed[oy:oy + area.shape[0], ox:ox + area.shape[1]] = allowed_small



def place(m):
    full = np.zeros((h, w), np.float32)
    full[oy:oy + area.shape[0], ox:ox + area.shape[1]] = m
    return full


def shift_down(m, px):
    out = np.zeros_like(m)
    out[px:] = m[:h - px] if px else m
    return out


# The tank's inside (within the rim) and the feeder, on the tank canvas. At a depth, both are the same shapes moved down.
disc_soft = place(ndimage.gaussian_filter(ndimage.binary_fill_holes(ring).astype(np.float32), 0.6))
feeder_soft = place(ndimage.gaussian_filter((solid & ~ring).astype(np.float32), 0.6))


# The feeder runs on down into the water, fading as it goes (the bluish part under it in tank.png). How strongly it shows
# there, measured as how far it differs from the plain water (taken row by row as a straight blend between the water just
# either side of it), is how much it hides a fish swimming behind it. A fish in front swims over it.
fy, fx = np.nonzero(feeder_soft > 0.5)
rx0, rx1 = fx.min() - 6, fx.max() + 6
ry0, ry1 = fy.max() - 4, min(h, fy.max() + 60)
xs_ = np.arange(rx0, rx1 + 1)
base = tank[ry0:ry1, rx0:rx0 + 1, :3] + (tank[ry0:ry1, rx1:rx1 + 1, :3] - tank[ry0:ry1, rx0:rx0 + 1, :3]) * (
    (xs_ - rx0) / (rx1 - rx0))[None, :, None]
submerged = np.zeros((h, w), np.float32)
submerged[ry0:ry1, rx0:rx1 + 1] = np.clip(np.abs(tank[ry0:ry1, rx0:rx1 + 1, :3] - base).sum(2) / 60, 0, 1)
submerged = ndimage.gaussian_filter(submerged, 0.7) * (1 - feeder_soft)
# Fill the column between the feeder's sides, so its dark holes and light face hide a fish alike.
submerged[ry0:ry1, fx.min():fx.max() + 1] = np.maximum(submerged[ry0:ry1, fx.min():fx.max() + 1],
                                                       ndimage.maximum_filter(submerged, size=(1, 15))[ry0:ry1, fx.min():fx.max() + 1])

masks = {}


def depth_masks(px):
    """(in front of the feeder, behind it): where a fish px below the surface shows."""
    if px not in masks:
        front = allowed * shift_down(disc_soft, px)
        masks[px] = (front, front * (1 - submerged))
    return masks[px]


iy, ix = np.nonzero(inside)
cx, cy = ox + (ix.min() + ix.max()) / 2, oy + (iy.min() + iy.max()) / 2
ax, by = (ix.max() - ix.min()) / 2, (iy.max() - iy.min()) / 2

sprites = {}
for name in {f[0] for f in QUARTER}:
    im = Image.open(os.path.join(DIVE, f"{name}.png")).convert("RGBA").getchannel("A")
    sprites[name] = im.resize((im.width * SS, im.height * SS), Image.BICUBIC)

rng = np.random.default_rng(5)
fish = []
for shape, ring_r, at, scale, depth in QUARTER:
    phase = rng.uniform(0, 2 * math.pi)
    for q in range(SYMMETRY):
        fish.append(dict(shape=shape, r=ring_r, theta=2 * math.pi * (q + at) / SYMMETRY, scale=scale, phase=phase,
                         depth=depth))


def depth_look(depth):
    return tuple(s + (d - s) * depth for s, d in zip(SHALLOW, DEEP))


def fish_layer(t):
    """t in [0, 1) across one loop (a quarter lap): the fish colour and coverage of each pixel."""
    size = (w * SS, h * SS)
    colour = np.zeros((h, w, 3), np.float32)
    cover = np.zeros((h, w), np.float32)
    # Deepest first, so where a shallower fish crosses a deeper one the shallower one shows on top.
    for f in sorted(fish, key=lambda f: -f["depth"]):
        sprite = sprites[f["shape"]]
        # Anticlockwise from above: on screen (y down) theta decreases.
        th = f["theta"] - 2 * math.pi * t / SYMMETRY
        r = f["r"] * (1 + 0.03 * math.sin(2 * math.pi * t + f["phase"]))
        sink = round(DEPTH_PX * f["depth"])
        px, py = cx + r * ax * math.cos(th), cy + r * by * math.sin(th) + sink
        dx, dy = ax * math.sin(th), -by * math.cos(th)
        sway = math.radians(WIGGLE_DEG) * math.sin(2 * math.pi * WIGGLES_PER_LOOP * t + f["phase"])
        phi = math.atan2(dy / FISH_SQUASH, dx) + sway
        c, s = math.cos(phi), math.sin(phi)
        k = f["scale"] * FISH_PX / 64
        # Forward map sprite -> screen: diag(1, squash) . R(phi) . diag(k, k * girth); PIL wants the inverse, output -> sprite.
        g = k * GIRTH
        inv = np.linalg.inv(np.array([[c * k, -s * g], [FISH_SQUASH * s * k, FISH_SQUASH * c * g]]))
        X, Y = px * SS, py * SS
        sw, sh = sprite.size
        a, b = inv[0]
        d, e = inv[1]
        coeffs = (a, b, sw / 2 - a * X - b * Y, d, e, sh / 2 - d * X - e * Y)
        warped = sprite.transform(size, Image.AFFINE, coeffs, resample=Image.BICUBIC)
        box = warped.getbbox()
        if box is None:
            continue
        # Downsample only the fish's own box (padded to whole pixels plus blur room) to keep this fast.
        pad = 8 * SS
        x0, y0 = max(0, (box[0] - pad) // SS * SS), max(0, (box[1] - pad) // SS * SS)
        x1, y1 = min(size[0], -(-(box[2] + pad) // SS) * SS), min(size[1], -(-(box[3] + pad) // SS) * SS)
        piece = warped.crop((x0, y0, x1, y1)).resize(((x1 - x0) // SS, (y1 - y0) // SS), Image.LANCZOS)
        *rgb, blur = depth_look(f["depth"])
        ys_, xs_ = slice(y0 // SS, y1 // SS), slice(x0 // SS, x1 // SS)
        front, behind = depth_masks(sink)
        visible = behind if math.sin(th) < 0 else front  # the far half of the tank is behind the feeder
        a_ = ndimage.gaussian_filter(np.asarray(piece, np.float32) / 255, blur) * visible[ys_, xs_]
        # Over-composite, deepest first: a shallower fish covers a deeper one.
        colour[ys_, xs_] = colour[ys_, xs_] * (1 - a_[..., None]) + np.array(rgb, np.float32) * a_[..., None]
        cover[ys_, xs_] = cover[ys_, xs_] * (1 - a_) + a_
    return colour, cover


def frame(t):
    colour, cover = fish_layer(t)  # colour is premultiplied by cover
    out = tank.copy()
    out[..., :3] = out[..., :3] * (1 - cover)[..., None] + colour
    return Image.fromarray(np.clip(out, 0, 255).astype(np.uint8), "RGBA")


def to_game(im, box, side):
    """Crops the square `box` of side `side` from a full-canvas image and scales it to the game texture."""
    square = Image.new(im.mode, (side, side), 0)
    square.paste(im.crop(box), (0, 0))
    return square.resize((GAME_PX, GAME_PX), Image.LANCZOS)


def export_game(frames):
    # The square around the tank, the tank centred in it.
    ty, tx = np.nonzero(tank[..., 3] > 0)
    tw, th = tx.max() - tx.min() + 1, ty.max() - ty.min() + 1
    side = int(round(tw / GAME_FILL))
    x0 = int(round((tx.min() + tx.max()) / 2 - side / 2))
    y0 = int(round((ty.min() + ty.max()) / 2 - side / 2))
    box = (x0, y0, x0 + side, y0 + side)

    # The water overlay's shape: inside the rim (feeder included), reaching 2 px onto the rim and fading there.
    inside_full = Image.fromarray((place(ndimage.binary_fill_holes(ring).astype(np.float32)) * 255).astype(np.uint8))
    inner = np.asarray(to_game(inside_full, box, side), np.float32) / 255 > 0.5
    reach = ndimage.binary_dilation(inner, iterations=2)
    fade = np.clip(ndimage.gaussian_filter(reach.astype(np.float32), 0.8) * 2 - 0.5, 0, 1)
    fade[inner] = 1
    ys, xs = np.nonzero(fade > 0)
    rx0, ry0 = xs.min() // 16 * 16, ys.min() // 16 * 16
    rx1, ry1 = min(GAME_PX, -(-(xs.max() + 1) // 16) * 16), min(GAME_PX, -(-(ys.max() + 1) // 16) * 16)

    water_dir = os.path.join(TEXTURES, "HatcheryWater")
    os.makedirs(water_dir, exist_ok=True)
    for old in os.listdir(water_dir):
        if old.startswith("HatcheryWater_") and old.endswith(".png"):
            os.remove(os.path.join(water_dir, old))
    for i, im in enumerate(frames):
        game = to_game(im, box, side)
        if i == 0:
            game.save(os.path.join(TEXTURES, "Hatchery.png"), optimize=True)
        px = np.asarray(game, np.float32).copy()
        px[..., 3] *= fade
        piece = Image.fromarray(np.clip(px, 0, 255).astype(np.uint8), "RGBA").crop((rx0, ry0, rx1, ry1))
        piece.save(os.path.join(water_dir, f"HatcheryWater_{i:03d}.png"), optimize=True)
    cell = GAME_PX / 2
    off = ((rx0 + rx1) / 2 - GAME_PX / 2) / cell, (GAME_PX / 2 - (ry0 + ry1) / 2) / cell
    size = (rx1 - rx0) / cell, (ry1 - ry0) / cell
    print(f"water piece {rx1 - rx0}x{ry1 - ry0} px at ({rx0},{ry0}): waterOffset ({off[0]:g}, {off[1]:g}), "
          f"waterSize ({size[0]:g}, {size[1]:g}), waterFrames {len(frames)}")


def main():
    frames_dir = os.path.join(HERE, "frames")
    os.makedirs(frames_dir, exist_ok=True)
    frames = [frame(i / FRAMES) for i in range(FRAMES)]
    for i, im in enumerate(frames):
        im.save(os.path.join(frames_dir, f"Nursery_{i:03d}.png"), optimize=True)
    frames[0].save(os.path.join(HERE, "preview.webp"), save_all=True, append_images=frames[1:],
                   duration=FRAME_MS, loop=0, lossless=True)
    export_game(frames)
    print(f"{len(fish)} fish, {FRAMES} frames a loop, rim at ({ox},{oy}), fish area c=({cx:.0f},{cy:.0f}) r=({ax:.0f},{by:.0f})")


if __name__ == "__main__":
    main()
