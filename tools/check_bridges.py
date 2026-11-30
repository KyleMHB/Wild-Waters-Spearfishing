"""Fail when shipped C# names a Waves, Living Waters or Endless Horizon type outside its bridge folder.

AGENTS.md: every reference to those mods lives in Source/Waves/ or Source/Horizon/, reached by
reflection, so a missing or changed mod disables one feature instead of breaking the assembly.
DevTests are developer-only and may reach into those mods directly.

    python tools/check_bridges.py
"""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
RULES = [
    ("Source/Waves", re.compile(r"\b(RimWorldWaves|RimWorldRivers|WavesApi|LivingWatersApi)\b")),
    ("Source/Horizon", re.compile(r"\b(EndlessHorizon|Compat_Waves)\b")),
]


def main():
    problems = []
    for path in sorted((ROOT / "Source").rglob("*.cs")):
        relative = path.relative_to(ROOT).as_posix()
        for number, line in enumerate(path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
            for home, names in RULES:
                if not relative.startswith(home + "/") and (match := names.search(line)):
                    problems.append(f"{relative}:{number}: '{match.group(0)}' belongs in {home}/; expose it through the bridge")
    if problems:
        print("\n".join(problems))
        print(f"bridge check: FAILED ({len(problems)})")
        return 1
    print("bridge check: passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
