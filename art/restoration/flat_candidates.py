"""Flat restoration icon and mark candidates; never writes to shipped Textures/."""
from pathlib import Path
import sys

import numpy as np
from PIL import Image, ImageDraw

sys.path.insert(0, str(Path(__file__).resolve().parent))
import restoration_art as old


ROOT = Path(__file__).resolve().parents[2]
OUT = Path(__file__).resolve().parent / "flat-candidates"
SHEET = ROOT / "work/contact-sheets/restoration-flat-candidates.png"
VANILLA = Path("E:/AI/rimworld-lora/extracted/UI/Designators")
INK = (0, 0, 0)
PAPER = (236, 232, 220)
CORAL = (204, 119, 104)
KELP = (132, 147, 84)


def draw_parts(parts):
    img = Image.new("RGBA", (old.S, old.S))
    for mask, color in parts:
        outline = Image.fromarray((old.grow(mask, 8) * 255).astype("uint8"))
        fill = Image.fromarray((mask * 255).astype("uint8"))
        img.paste((*INK, 255), mask=outline)
        img.paste((*color, 255), mask=fill)
    return img


def coral(x, y, height):
    # One bold connected cutting retains its identity at small cell sizes.
    return old.sprig(x, y, height, 19)


def floor(x1=48, x2=208):
    return old.stroke([(x1, 219), (x2, 219)], 11)


def candidate(key, monochrome):
    light = PAPER
    red = light if monochrome else CORAL
    green = light if monochrome else KELP
    if key == "A":
        parts = [(floor(), light), (coral(141, 209, 130), red),
                 (old.down_arrow(53, 47, 91, 44), light)]
    elif key == "B":
        plus = old.union(old.stroke([(190, 57), (190, 112)], 15),
                         old.stroke([(163, 84), (217, 84)], 15))
        parts = [(floor(), light), (coral(115, 209, 145), red), (plus, light)]
    else:
        leaf = old.kelp_blade(175, 211, 118, 32, bend=0.55)
        parts = [(floor(), light), (coral(102, 209, 140), red), (leaf, green),
                 (old.down_arrow(51, 43, 73, 36), light)]
    return draw_parts(parts)


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    current_icon = Image.open(ROOT / "art/restoration/Restoration-A-cutting-and-arrow-Icon.png").convert("RGBA")
    current_mark = Image.open(ROOT / "art/restoration/Restoration-A-cutting-and-arrow-Mark.png").convert("RGBA")
    made = {"Previous": ("approved", current_icon, current_mark, "previous")}
    names = {"A": "coral + arrow", "B": "coral + plus", "C": "coral + kelp"}
    for key, name in names.items():
        pieces = []
        for label, monochrome in (("Icon", False), ("Mark", True)):
            master = candidate(key, monochrome)
            master.save(OUT / f"{key}-{label}-master256.png")
            small = old.export(master)
            small.save(OUT / f"{key}-{label}.png")
            print(f"{key} {label}: outline {old.outline_px(small):.1f} px")
            pieces.append(small)
        made[key] = (name, *pieces, key)
    old.sheet(made, SHEET)
    sheet = Image.open(SHEET).convert("RGB")
    canvas = Image.new("RGB", (sheet.width, sheet.height + 160), (24, 26, 28))
    canvas.paste(sheet, (0, 0))
    draw = ImageDraw.Draw(canvas)
    draw.rectangle((0, 0, sheet.width, 80), fill=(24, 26, 28))
    draw.text((16, 12), "Restore sea floor: flat icon and mark candidates", font=old.font(28), fill=(235, 235, 235))
    draw.text((16, 53), "Previous and A-C: icon at 64 px and 2x; marks over modeled water at 64 and 32 px per cell.",
              font=old.font(17), fill=(185, 185, 185))
    draw.rectangle((0, sheet.height - 30, sheet.width, sheet.height), fill=(24, 26, 28))
    y = sheet.height + 12
    draw.text((16, y), "Vanilla same-role references (untinted source, 64 px):", font=old.font(18), fill=(210, 210, 210))
    for i, name in enumerate(("ReplantTree", "ExtractTree", "ZoneCreate_Growing")):
        icon = Image.open(VANILLA / f"{name}.png").convert("RGBA").resize((64, 64), Image.Resampling.LANCZOS)
        x = 16 + i * 170
        canvas.paste(icon, (x, y + 30), icon)
        draw.text((x + 70, y + 48), name, font=old.font(14), fill=(200, 200, 200))
    canvas.save(SHEET)
    print(SHEET)


if __name__ == "__main__":
    main()
