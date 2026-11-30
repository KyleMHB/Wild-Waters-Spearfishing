"""Crops each floating pawn out of the spearfishing-buoy-look stills (ticket 44) for the contact sheet.

Reads <run_dir>/buoy-look.jsonl (each still's pixels per cell and each pawn's head on screen) and the @2x stills, and writes
<out_dir>/<Buoy>_<cand>_<facing>.png and bare_<facing>.png (the same swimmer with no buoy drawn), each a square of CELLS cells
round the head.

Usage: python -I crop_stills.py <run_dir> <out_dir>
"""
import json
import sys
from pathlib import Path

from PIL import Image

CELLS = 2.2


def main(run_dir, out_dir):
    out_dir.mkdir(parents=True, exist_ok=True)
    for raw in (run_dir / "buoy-look.jsonl").read_text(encoding="utf-8").splitlines():
        shot = json.loads(raw)
        still = run_dir / f"{shot['name']}@2x.png"
        if not still.exists():
            continue
        img = Image.open(still).convert("RGB")
        k = img.width / shot["screen"][0]
        half = CELLS * shot["pxPerCell"] * k / 2
        kind, facing = shot["name"].split("-", 1)
        for s in shot["subjects"]:
            x, y = s["x"] * k, s["y"] * k
            crop = img.crop((round(x - half), round(y - half), round(x + half), round(y + half))).resize((320, 320), Image.LANCZOS)
            buoy, cand = s["label"].split()
            if kind == "afloat":
                crop.save(out_dir / f"{buoy}_{cand}_{facing}.png")
            elif buoy == "WoodenBuoy" and cand == "A":
                crop.save(out_dir / f"bare_{facing}.png")


if __name__ == "__main__":
    main(Path(sys.argv[1]), Path(sys.argv[2]))
