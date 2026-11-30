"""The spearfishing zone's designator icon (ticket 49): the approved pole spear and raw fish, combined. No new drawing.

The spear (`PoleSpear.png`, 128 px, horizontal, point right) is turned to a 45 degree diagonal, point to the upper right,
running nearly corner to corner. The raw fish (`RawFish_a.png`) is turned to lie across the shaft and drawn over its
middle, so the shaft runs behind it and the barbed point stands clear above it: a fish on a spear. The two keep separate
silhouettes at gizmo size. Vanilla's zone icons fill most of their 64 px canvas, so this does too.

Both pieces are enlarged 4x with nearest neighbour, rotated and placed on a 256 px master, and the master is reduced to
64 px with Lanczos, so the outlines stay hard and the rotation does not blur them twice.

Usage: python -I zone_icon_art.py <textures_dir> <out_png> [<master_png>]

Reads the spear and fish from <textures_dir> (the mod's `Textures/`) and writes the 64x64 RGBA icon to <out_png>.
A rerun gives byte-identical PNGs.
"""
import sys
from pathlib import Path

from PIL import Image

S = 256  # master size; the export is S // 4
OUT = 64
UP = 4  # nearest-neighbour enlargement before rotating

SPEAR_LENGTH = 0.97  # spear length on the master as a share of the canvas diagonal
SPEAR_ANGLE = 45  # degrees anticlockwise: point to the upper right
FISH_SCALE = 1.1  # fish size against its own 64 px cell
FISH_ANGLE = -45  # degrees anticlockwise: the fish lies across the shaft, head down and to the right
FISH_CENTRE = (0.47, 0.53)  # fish centre on the master, as a share of the canvas: mid-shaft, clear of the point


def crop(img):
    return img.crop(img.getbbox())


def spear_layer(src):
    spear = crop(src)
    spear = spear.resize((spear.width * UP, spear.height * UP), Image.NEAREST)
    spear = spear.rotate(SPEAR_ANGLE, resample=Image.BICUBIC, expand=True)
    spear = crop(spear)
    # A 45 degree turn makes the length the box's diagonal; fit that to SPEAR_LENGTH of the canvas diagonal.
    target = round(S * SPEAR_LENGTH)
    scale = target / max(spear.size)
    spear = spear.resize((round(spear.width * scale), round(spear.height * scale)), Image.LANCZOS)
    layer = Image.new("RGBA", (S, S))
    layer.alpha_composite(spear, ((S - spear.width) // 2, (S - spear.height) // 2))
    return layer


def fish_layer(src):
    fish = crop(src)
    k = UP * FISH_SCALE
    fish = fish.resize((round(fish.width * UP), round(fish.height * UP)), Image.NEAREST)
    if FISH_ANGLE:
        fish = crop(fish.rotate(FISH_ANGLE, resample=Image.BICUBIC, expand=True))
    fish = fish.resize((round(fish.width * k / UP), round(fish.height * k / UP)), Image.LANCZOS)
    layer = Image.new("RGBA", (S, S))
    cx, cy = FISH_CENTRE[0] * S, FISH_CENTRE[1] * S
    layer.alpha_composite(fish, (round(cx - fish.width / 2), round(cy - fish.height / 2)))
    return layer


def build(textures):
    spear = Image.open(textures / "Things/Spearfishing/Weapon/PoleSpear.png").convert("RGBA")
    fish = Image.open(textures / "Things/Spearfishing/Item/RawFish/RawFish_a.png").convert("RGBA")
    master = spear_layer(spear)
    master.alpha_composite(fish_layer(fish))
    return master


if __name__ == "__main__":
    textures, out = Path(sys.argv[1]), Path(sys.argv[2])
    master = build(textures)
    if len(sys.argv) > 3:
        master.save(sys.argv[3])
    out.parent.mkdir(parents=True, exist_ok=True)
    master.resize((OUT, OUT), Image.LANCZOS).save(out)
    print(out)
