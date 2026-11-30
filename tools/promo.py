"""Films and edits the Wild Waters: Spearfishing gallery video (tickets 31 and 41). Developer-only; footage and build files go
to work/promo/, the video to work/gallery-video/wild-waters-spearfishing.mp4.

    python tools/spear_test.py promo                    film every shot in one RimWorld launch, then edit
    python tools/spear_test.py promo --shot gear --mixed-runs
                                                        refilm one shot, then edit with the other shots' saved footage
                                                        (without --mixed-runs the edit takes one run's footage only)
    python tools/spear_test.py promo --edit-only        edit again from saved footage, without launching the game
    python tools/spear_test.py promo --music FILE       use another music file (--no-music drops it)
    python tools/spear_test.py promo --shot surf-clip   film and cut soft surf's before/after clip alone (--take earlier
                                                        uses the earlier hour; with --edit-only, recut without filming)

Filming runs the DevTests batch spearfishing-promo (or spearfishing-promo-<shot>) with --record. The batch writes shots.json
(each shot's start, end and marks on the game's clock) and sounds.jsonl (every one-shot sound played, because the capture has
no audio) beside build.mp4. Shots are filmed and edited at normal game speed: each one is a few short real-time moments around
its marks, joined by cuts, never sped up. Each shot is cut into work/promo/footage/<shot>/ with its marks and sounds, so one shot can be
refilmed alone. The edit builds a sound-effect track from the logged clips and a separate music track, and mixes them only
in the final file. Clips, music and the font come from the game's Assets.zip and stay in work/promo/assets/; never commit them.
"""
from pathlib import Path
import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
HARNESS = Path(os.environ.get("RIMWORLD_DEV_TESTS_ROOT", str(ROOT.parent / "RimWorldDevTests")))
PROMO = ROOT / "work" / "promo"
FOOTAGE = PROMO / "footage"
ASSETS = PROMO / "assets"
BUILD = PROMO / "build"
GAME = Path(os.environ.get("RIMWORLD_DIR", "E:/Steam/steamapps/common/RimWorld"))
ASSETS_ZIP = GAME / "Assets.zip"
# The lettering of the Workshop preview image (About/Preview.png, tools/render_preview.py), which the user asked for: "the
# rimworld font used in the preview image". It is a local file and is never committed or shipped.
FONT = Path(os.environ.get("SPEARFISHING_TITLE_FONT",
                           str(ROOT.parent / "Configurable Quality" / "artifacts" / "steam-page-mockup" / "RimWordFont.ttf")))
# The preview image's colours and its kelp coast background, so the cards match the Workshop page.
FOAM, SAND, INK = "0xe8f0e8", "0xecc470", "0x060e12"
CARD_BACKGROUND = ROOT / "art" / "preview" / "kelp-coast.png"
DEFAULT_MUSIC = "Resources/Sounds/Songs/Relax/These_Lands.mp3"

SHOTS = ["diver", "thinning", "freshwater", "snorkeler", "gear", "wetsuit", "buoy", "shark", "hatchery", "reef", "urchins", "predators",
         "seafloor", "shoal", "edge", "balance"]
# The shots in the gallery cut, in order (ticket 46, round 2; PromoBatch.GalleryShots films them): the title over the diver
# shot's zoom-in from past the map edge, the diver, freshwater, snorkeler, gear and shark, then the visuals section (sea floor,
# shoal, the sea past the edge) and the balance section (a zone and its inspect pane). Thinning, hatchery and urchins were
# dropped for the balance section's captions (the user, 2026-11-23); wetsuit, buoy, reef and predators were dropped in ticket 41.
GALLERY_SHOTS = ["diver", "freshwater", "snorkeler", "gear", "shark", "seafloor", "shoal", "edge", "balance"]
W, H, FPS = 1920, 1080, 30
# The share of the capture's width and height each shot keeps: 1920x1080 of the native 2560x1440, so the subject is a third
# larger than at the game's closest zoom (ticket 46, "a closer camera"). PromoBatch's PromoCrop must match.
CROP = 0.75
# Where each shot's crop sits, as the share of the leftover width and height to its left and above it: the middle, except the
# balance shot, which keeps the bottom-left, where the game draws the inspect pane.
CROP_AT = {"balance": (0.0, 1.0)}
BACKGROUND = "0x1d1f22"
# Ticket 41's Steam gallery video, about a minute. The Workshop gallery takes only images and YouTube links, so the user
# uploads this file to YouTube themselves.
GALLERY = ROOT / "work" / "gallery-video" / "wild-waters-spearfishing.mp4"
LENGTH_RANGE = (55.0, 65.0)

# Captions over each shot, in the words of steam-description.md and GLOSSARY.md and following writing-copy.md: short and
# plain, no hype, no em dashes. A shot's caption is one line for the whole shot, or a list of (from, to, text) in seconds
# of the shot's segment, to None for its end. They sit at the top of the frame with no band (the user, 2026-11-23).
CAPTIONS = {
    "diver": [(6.0 - 0.5, None, "Divers wade out, spear fish and swim home")],
    # At CAPTION_SIZE a line of about 52 characters fills the frame; keep each under that.
    "seafloor": "Reef and kelp now grow on the sea floor",
    "shoal": "Fish shoal around anyone in the water",
    "edge": "Supports Endless Horizon: the sea runs past the edge",
    "balance": [(0.0, 3.5, "Fish regrow, and divers stop at the fish-down limit"),
                (3.5, 7.0, "Reef and kelp, natural or restored, speed regrowth"),
                (7.0, 10.5, "Hatcheries and artificial reefs restock the water"),
                (10.5, None, "Urchin barrens and invasive predators slow regrowth")],
    "thinning": "Every catch lowers the water's fish stock",
    "freshwater": "Deep lakes and rivers hold fish too",
    "snorkeler": "Colonists snorkel near shore to relax",
    "gear": "Spears, masks, snorkels and fins in four tiers",
    "wetsuit": "Wetsuits let divers work colder water",
    "buoy": "A buoy keeps an exhausted diver afloat",
    "shark": "Over deep ocean, a shark may take the catch",
    "hatchery": "A hatchery fills pails of fry to release",
    "reef": "An artificial reef turns bare floor to reef",
    "urchins": "Urchins graze kelp bare until divers cull them",
    "predators": "Divers cull invasive lionfish as they fish",
}
# Cards as (text, size, colour) lines, laid out like the preview image: "Wild Waters" small in sand over a large "Spearfishing".
TITLE = [("Wild Waters", 84, SAND), ("Spearfishing", 190, FOAM), ("An add-on for RimWorld: Waves", 60, SAND)]
CLOSING = [("Wild Waters", 84, SAND), ("Spearfishing", 190, FOAM), ("Requires RimWorld: Waves", 60, SAND)]

# Each shot's moments as (mark, seconds before it, seconds after it), played at 1x and joined by cuts. A moment with an end
# mark after those runs unbroken from before its mark to after the end mark (at most MAX_TAKE seconds). A moment may end with
# options: {"zoom": z} punches in on the middle of the shot's frame by z, for a subject the closest zoom leaves small.
MOMENTS = {
    # Every take is at least 3 s; quicker cuts read as jarring (user, 2026-11-19). Takes inside a shot crossfade (XFADE).
    # The title over the zoom in from past the map edge (round 2), then the swim out, a catch, punched in so the speared fish
    # reads (readability 03), and the swim home with the stringer drawn at the hip (readability 01).
    # The catch take opens just before the catch mark, while the speared fish rides the spear, and holds through the diver
    # surfacing with the flash of the fish (readability 03). The fourth catch, which in round 2's runs came up at the surface
    # in frame; punched in because the closest zoom leaves the fish small.
    "diver": [("opening", 0.0, 6.0), ("swim", 0.3, 3.2), ("catch-4", 0.2, 3.0, {"zoom": 1.5}), ("home", 0.2, 3.2)],
    "seafloor": [("seafloor", -0.5, 5.0)],
    "shoal": [("swim-facedown", 0.5, 3.5, {"zoom": 1.25})],
    "edge": [("edge", -0.5, 5.5)],
    "balance": [("balance", -0.5, 14.5)],
    # The stock marks fall 2.5 s apart, so one take shows the shoal thinning from 45 to 10 percent.
    "thinning": [("stock-45", 0.3, 1.2, "stock-10")],
    # The river, where the shadow and fish show clearly; on the deep lake the depth fade makes them faint.
    "freshwater": [("river-catch", 2.8, 1.4)],
    "snorkeler": [("snorkel", 0.0, 4.2)],
    "gear": [("pose", 0.0, 3.6)],
    "shark": [("shark", 0.8, 1.3, "bite")],
    # Filling the pail, carrying it and the release in one take.
    "hatchery": [("pail", 0.5, 1.1, "release")],
    # The barren held still, from half a second in, after the camera has settled on it.
    "urchins": [("barren", -0.5, 3.5), ("culling", 1.4, 2.6)],
    # Filmed but not in the gallery cut.
    "wetsuit": [("pose", 0.2, 1.8), ("wade", 0.5, 2.2)],
    "buoy": [("float", 0.5, 2.0), ("ashore", 1.5, 0.4)],
    "reef": [("built", 0.2, 1.0), ("half", 0.1, 0.9), ("nearly", 0.1, 0.9), ("reef", 0.1, 1.2)],
    "predators": [("submerged", 2.2, 0.8)],
}
XFADE = 0.5
# When a mark is missing from the footage, the first of these that is present stands in for it.
FALLBACK = {
    "swim": ["swim-faceup", "wade"], "swim-facedown": ["swim", "submerged"],"catch": ["submerged", "wade"], "catch-3": ["catch-2", "catch"], "catch-4": ["catch-3", "catch-2", "catch"], "home": ["ashore"], "ashore": ["home"], "wade": ["go"],
    "river-catch": ["river-submerged", "river", "lake-catch", "lake"],
    "snorkel": ["freedive"],
    "float": ["tired", "catch"], "shark": ["bite", "deep"], "carry": ["pail"], "release": ["carry"],
    "culling": ["cull-job", "culled", "diver"], "cull": ["submerged"],
}
# Long enough for the swim out before the first dive.
MAX_TAKE = 20.0
CLOSE_LENGTH = 4.0
# The title lies over the opening's wide hold, from the first frame (the preview, so never faded in), and fades out before
# the zoom in ends.
TITLE_UNTIL, TITLE_FADE = 3.4, 0.6
# The caption lettering: sand on the footage with a dark outline and drop shadow instead of a band, at the top of the frame.
CAPTION_SIZE, CAPTION_Y, CAPTION_BORDER, CAPTION_FADE = 44, 46, 5, 0.25

# Soft surf ticket 05: a before/after clip of the ocean alone, for Discord. Not one of SHOTS and not in the long or short cut:
# its own shot (PromoBatch's surf-clip) and its own cut, with no sound. The shot films each take twice, Waves' surf ("off")
# then soft surf ("on"), with the same camera move; each pass is titled and the two are joined by a short crossfade.
SURF_CLIP = "surf-clip"
SURF_CLIP_OUT = ROOT / "work" / "soft-surf-clip" / "soft-surf-before-after.mp4"
SURF_CLIP_TAKES = ["golden", "earlier"]
SURF_CLIP_PASSES = [("off", "RimWorld: Waves Stock"), ("on", "Wild Waters: Spearfishing")]
# The clip's titles use RimWorld's title lettering (the user, 2026-11-22: "use the rimworld font (not arial the title font
# thing)"). It is a local file, not the game's Assets.zip, and never committed or shipped: it is copied into the ignored
# work/promo/assets/ from SURF_CLIP_FONT_SOURCE when missing.
SURF_CLIP_FONT_SOURCE = Path(r"E:\Coding\Rimworld\Configurable Quality\artifacts\steam-page-mockup\RimWordFont.ttf")
# PromoBatch's PassSeconds; the crossfade overlaps the end of the first pass with the start of the second.
SURF_CLIP_PASS, SURF_CLIP_FADE = 15.0, 0.5


def ffmpeg_paths():
    for candidate in [shutil.which("ffmpeg"), ROOT / "work/ffmpeg/ffmpeg.exe", HARNESS / "work/ffmpeg/ffmpeg.exe"]:
        if candidate and Path(candidate).is_file():
            exe = Path(candidate)
            probe = exe.with_name("ffprobe" + exe.suffix)
            if probe.is_file():
                return str(exe), str(probe)
    sys.exit("ffmpeg with ffprobe not found (PATH, work/ffmpeg or the shared harness's work/ffmpeg)")


FFMPEG, FFPROBE = ffmpeg_paths()


def run(args, cwd=PROMO):
    result = subprocess.run([FFMPEG, "-hide_banner", "-loglevel", "error", "-y"] + args, cwd=cwd, capture_output=True, text=True)
    if result.returncode != 0:
        sys.exit("ffmpeg failed: " + " ".join(map(str, args))[:600] + "\n" + result.stderr[-3000:])


def duration(path):
    out = subprocess.run([FFPROBE, "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", str(path)],
                         capture_output=True, text=True, check=True).stdout
    return float(out.strip())


def rel(path):
    return Path(os.path.relpath(path, PROMO)).as_posix()


# ---- Filming ------------------------------------------------------------------------------------------------------------

def film(shot, seed, timeout, mods="promo"):
    batch = "spearfishing-promo" + ("-" + shot if shot else "")
    # The promo mod set adds Odyssey (lakes) and Living Waters, for the freshwater shot, and Endless Horizon, which draws the
    # landscape past the map edge (the user, 2026-11-22), to the default set.
    command = [sys.executable, str(ROOT / "tools" / "spear_test.py"), "run", batch, "--seed", str(seed), "--mods", mods, "--record",
               "--timeout", str(timeout)]
    print("Filming:", " ".join(command[1:]), flush=True)
    process = subprocess.Popen(command, cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    run_dir = None
    for line in process.stdout:
        print(line, end="", flush=True)
        match = re.match(r"Run \S+: evidence (.+)$", line.strip())
        if match:
            run_dir = Path(match.group(1))
    code = process.wait()
    if run_dir is None:
        sys.exit("the launcher printed no run folder")
    needed = [run_dir / n for n in ("build.mp4", "recording.json", "shots.json", "sounds.jsonl")]
    missing = [p.name for p in needed if not p.is_file()]
    if missing:
        sys.exit(f"filming did not produce {', '.join(missing)} in {run_dir} (exit {code})")
    if code != 0:
        print(f"Warning: the run exited {code}; cutting whatever shots it filmed. See {run_dir / 'summary.txt'}.")
    cut(run_dir)


def cut(run_dir):
    """Cuts each filmed shot out of build.mp4 into footage/<shot>/, with its marks and sounds relative to the clip's start."""
    origin = json.loads((run_dir / "recording.json").read_text(encoding="utf-8"))["videoOriginMonotonicSeconds"]
    shots = json.loads((run_dir / "shots.json").read_text(encoding="utf-8"))["shots"]
    sounds = [json.loads(line) for line in (run_dir / "sounds.jsonl").read_text(encoding="utf-8").splitlines() if line.strip()]
    video = run_dir / "build.mp4"
    length = duration(video)
    height = int(subprocess.run([FFPROBE, "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=height", "-of", "csv=p=0",
                                 str(video)], capture_output=True, text=True, check=True).stdout.strip())
    if height * CROP < H:
        print(f"Warning: the capture is {height} pixels high, so the {CROP:.0%} crop is scaled up to {H}")
    for shot in shots:
        if not shot["ok"]:
            # The edit refuses footage from more than one run (edit()), so a failed shot's earlier footage can't slip into the cut.
            print(f"Shot {shot['name']} was not filmed; its earlier footage, if any, is from another run.")
            continue
        start, end = shot["start"] - origin, min(shot["end"] - origin, length - 2.0)
        if end - start < 1.0:
            print(f"Shot {shot['name']} lies outside the recording ({start:.1f}-{end:.1f} s of {length:.1f} s); skipped.")
            continue
        out = FOOTAGE / shot["name"]
        if out.exists():
            shutil.rmtree(out)
        out.mkdir(parents=True)
        # The capture is cropped and scaled to 1080p here; the edit drops it to 30 fps. The gallery shots keep the middle CROP
        # of the frame, which PromoBatch frames them for (PromoCamera.CropShare); the surf clip keeps the whole frame.
        ax, ay = CROP_AT.get(shot["name"], (0.5, 0.5))
        crop = f"crop=iw*{CROP}:ih*{CROP}:iw*{(1 - CROP) * ax:.4f}:ih*{(1 - CROP) * ay:.4f}," if shot["name"] in SHOTS else ""
        run(["-ss", f"{start:.3f}", "-to", f"{end:.3f}", "-i", str(video), "-an", "-vf", f"{crop}scale={W}:{H}:flags=lanczos,format=yuv420p",
             "-c:v", "libx264", "-preset", "medium", "-crf", "14", str(out / "clip.mp4")])
        marks = {k: round(v - shot["start"], 3) for k, v in shot["marks"].items()}
        clip_sounds = [dict(s, t=round(s["t"] - shot["start"], 4)) for s in sounds if shot["start"] <= s["t"] <= shot["end"]]
        meta = {"name": shot["name"], "length": round(end - start, 3), "marks": marks, "source": str(run_dir)}
        (out / "shot.json").write_text(json.dumps(meta, indent=2), encoding="utf-8")
        (out / "sounds.json").write_text(json.dumps(clip_sounds, indent=1), encoding="utf-8")
        print(f"Cut {shot['name']}: {meta['length']:.1f} s, {len(clip_sounds)} sounds, marks {', '.join(marks)}")


# ---- Assets -------------------------------------------------------------------------------------------------------------

def read_entry(archive, name):
    """Reads one Assets.zip entry. RimWorld 1.6+ stores many entries as zstd, which Python's zipfile reads only from 3.14,
    so those go through Windows' bsdtar (libarchive with zstd) instead."""
    try:
        return archive.read(name)
    except NotImplementedError:
        tar = Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32" / "tar.exe"
        return subprocess.run([str(tar), "-xOf", archive.filename, name], check=True, capture_output=True).stdout


def mod_sound_paths():
    """Each of the mod's SoundDefs as its grains: a clip grain is one file, a folder grain is every file in the folder.
    The game gives its loaded clips no names, so the log records the def and the edit plays these files in turn."""
    paths = {}
    for xml in sorted((ROOT / "Defs" / "SoundDefs").glob("*.xml")):
        for sound in ET.parse(xml).getroot().iter("SoundDef"):
            grains = [("clip", g.text) for g in sound.iter("clipPath")] + [("folder", g.text) for g in sound.iter("clipFolderPath")]
            paths[sound.findtext("defName")] = grains
    return paths


def extract_assets(music):
    """Takes the font, the mod's sound clips and the default music out of the game's Assets.zip, into work/promo/assets/.
    Returns each of the mod's SoundDefs with its clip files in a fixed order. Other mods' and vanilla sounds (alerts, animal
    calls) are left out of the promo."""
    ASSETS.mkdir(parents=True, exist_ok=True)
    if not FONT.is_file():
        sys.exit(f"no title font at {FONT}; set SPEARFISHING_TITLE_FONT to RimWordFont.ttf")
    shutil.copyfile(FONT, ASSETS / FONT.name)
    wanted = {}
    if music == "default":
        wanted[DEFAULT_MUSIC] = ASSETS / Path(DEFAULT_MUSIC).name
    variants = {}
    with zipfile.ZipFile(ASSETS_ZIP) as archive:
        names = sorted(n for n in archive.namelist() if n.startswith("Resources/Sounds/") and not n.endswith("/"))
        for def_name, grains in mod_sound_paths().items():
            files = []
            for kind, path in grains:
                prefix = "Resources/Sounds/" + path
                files += [n for n in names
                          if (Path(n).with_suffix("").as_posix() if kind == "clip" else Path(n).parent.as_posix()) == prefix]
            if not files:
                print(f"No game file for {def_name}, left silent")
                continue
            variants[def_name] = []
            for name in files:
                target = ASSETS / name.removeprefix("Resources/Sounds/").replace("/", "_")
                wanted[name] = target
                variants[def_name].append(target)
        for name, target in wanted.items():
            if not target.is_file():
                target.write_bytes(read_entry(archive, name))
    return variants


# ---- Edit ---------------------------------------------------------------------------------------------------------------

def text_file(name, text):
    path = BUILD / "text" / (name + ".txt")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")
    return rel(path)


def drawtext(name, text, size, y, color=FOAM, border=4, outline=INK, font=None, shown=None, shadow="black@0.5"):
    """Text centred across the frame in RimWorld's title lettering (FONT) unless `font` names another file, with a
    `border`-pixel `outline` round the letters. `shown` = (from, to, fade in, fade out) shows it only in that span of the
    clip's seconds, fading in and out over those seconds; a fade of 0 cuts."""
    # RimWordFont draws capital O as a decorative star; its lowercase o is plain (tools/render_preview.py).
    font = rel(font or ASSETS / FONT.name)
    out = (f"drawtext=fontfile={font}:textfile={text_file(name, text.replace('O', 'o'))}:fontsize={size}:fontcolor={color}"
           f":borderw={border}:bordercolor={outline}:x=(w-text_w)/2:y={y}:shadowcolor={shadow}:shadowx=3:shadowy=4")
    if shown:
        a, b, fade_in, fade_out = shown
        ramps = ([f"(t-{a:.3f})/{fade_in}"] if fade_in else []) + ([f"({b:.3f}-t)/{fade_out}"] if fade_out else [])
        alpha = "1"
        for ramp in ramps:
            alpha = f"min({alpha},{ramp})"
        # Quoted, so the expressions' commas don't split the filter graph.
        out += f":enable='between(t,{a:.3f},{b:.3f})':alpha='max(0,{alpha})'"
    return out


def fades(length, fade=0.35, fade_in=True):
    # A video's opening segment passes fade_in=False: its first frame is the preview Discord and YouTube show, and it must
    # not be black (the user, 2026-11-22).
    out = f"fade=t=out:st={length - fade:.3f}:d={fade}"
    return f"fade=t=in:st=0:d={fade}," + out if fade_in else out


def card(out, lines, length, name, fade_in=True, background=CARD_BACKGROUND):
    """A card over a darkened still (the preview image's kelp coast unless `background` names another), in the preview's
    lettering and colours."""
    gap = 24
    block = sum(size for _, size, _ in lines) + gap * (len(lines) - 1)
    y = (H - block) // 2
    filters = [f"scale={W}:{H}:force_original_aspect_ratio=increase,crop={W}:{H},setsar=1,fps={FPS}",
               "eq=brightness=-0.12:saturation=0.85", "drawbox=x=0:y=0:w=iw:h=ih:color=black@0.35:t=fill"]
    for i, (line, size, color) in enumerate(lines):
        filters.append(drawtext(f"{name}-{i}", line, size, y, color, border=max(3, size // 22)))
        y += size + gap
    run(["-loop", "1", "-t", f"{length}", "-i", rel(background), "-vf", ",".join(filters + [fades(length, fade_in=fade_in)]),
         "-t", f"{length}", "-c:v", "libx264", "-crf", "16", "-pix_fmt", "yuv420p", "-r", str(FPS), rel(out)])


def windows(shot, moments):
    """The shot's source windows as (start, length, options): each moment around its mark (or a fallback mark), clamped to
    the clip and kept from overlapping the one before. A shot with none of its marks gets one window from the middle of the
    clip."""
    meta = json.loads((FOOTAGE / shot / "shot.json").read_text(encoding="utf-8"))
    length, marks = meta["length"], meta["marks"]
    result, used = [], set()
    for mark, before, after, *rest in moments:
        options = rest.pop() if rest and isinstance(rest[-1], dict) else {}
        until = rest
        name = next((m for m in [mark] + FALLBACK.get(mark, []) if m in marks and m not in used), None)
        if name is None:
            print(f"{shot}: no {mark} mark; moment left out")
            continue
        used.add(name)
        span = min(before + after, length)
        if until and until[0] in marks and marks[until[0]] > marks[name]:
            span = min(marks[until[0]] - marks[name] + before + after, MAX_TAKE, length)
        elif until:
            print(f"{shot}: no {until[0]} mark after {name}; moment kept short")
        start = min(max(0.0, marks[name] - before), length - span)
        if result and start < result[-1][0] + result[-1][1]:
            start = result[-1][0] + result[-1][1]
        if start + 0.5 <= length:
            result.append((start, min(span, length - start), options))
    if not result:
        span = min(sum(m[1] + m[2] for m in moments), length)
        result.append(((length - span) / 2, span, {}))
    return result


def caption_spans(shot, length):
    """The shot's captions as (from, to, text) in the segment's seconds."""
    captions = CAPTIONS[shot]
    if isinstance(captions, str):
        return [(0.0, length, captions)]
    return [(a, length if b is None else min(b, length), text) for a, b, text in captions]


def shot_segment(out, shot, parts, title=False):
    """Joins the shot's windows at normal speed, crossfading XFADE seconds between them, with its captions at the top of the
    frame, outlined and shadowed with no band behind them (the user, 2026-11-23). With `title`, the title's lines lie over
    the opening from its first frame, which is never faded in because it is the video's preview."""
    graph = []
    for i, (start, span, options) in enumerate(parts):
        zoom = options.get("zoom", 1.0)
        punch = f",crop=iw/{zoom}:ih/{zoom},scale={W}:{H}:flags=lanczos" if zoom != 1.0 else ""
        graph.append(f"[0:v]trim=start={start:.3f}:duration={span:.3f},setpts=PTS-STARTPTS,fps={FPS},settb=1/{FPS}{punch},setsar=1[p{i}]")
    length, last = parts[0][1], "p0"
    for i, (_, span, _) in enumerate(parts[1:], 1):
        graph.append(f"[{last}][p{i}]xfade=transition=fade:duration={XFADE}:offset={length - XFADE:.3f}[x{i}]")
        length, last = length + span - XFADE, f"x{i}"
    filters = []
    if title:
        gap = 24
        y = (H - sum(size for _, size, _ in TITLE) - gap * (len(TITLE) - 1)) // 2
        for i, (line, size, color) in enumerate(TITLE):
            filters.append(drawtext(f"gallery-title-{i}", line, size, y, color, border=max(4, size // 18), shadow="black@0.7",
                                    shown=(0.0, TITLE_UNTIL, 0, TITLE_FADE)))
            y += size + gap
    spans = caption_spans(shot, length)
    for i, (a, b, text) in enumerate(spans):
        # A caption fades in unless it opens the segment (the segment's own fade covers that), and fades out unless it ends it.
        filters.append(drawtext(f"gallery-{shot}-{i}", text, CAPTION_SIZE, CAPTION_Y, SAND, border=CAPTION_BORDER, shadow="black@0.8",
                                shown=(a, b, CAPTION_FADE if a > 0 else 0, CAPTION_FADE if b < length - 0.01 else 0)))
    filters.append(fades(length, 0.3, fade_in=not title))
    graph.append(f"[{last}]" + ",".join(filters) + "[v]")
    run(["-i", rel(FOOTAGE / shot / "clip.mp4"), "-an", "-filter_complex", ";".join(graph), "-map", "[v]", "-t", f"{length:.3f}",
         "-c:v", "libx264", "-crf", "16", "-pix_fmt", "yuv420p", "-r", str(FPS), rel(out)])
    return length, spans


def sfx_events(shot, parts, at):
    """The shot's logged on-screen sounds inside its windows, at their real times in the edit, following the crossfades.
    Sounds between windows are dropped."""
    sounds = json.loads((FOOTAGE / shot / "sounds.json").read_text(encoding="utf-8"))
    events, offset = [], at
    for start, span, _ in parts:
        for s in sorted(sounds, key=lambda s: s["t"]):
            if s.get("onScreen", True) and start <= s["t"] < start + span:
                events.append({"t": offset + s["t"] - start, "def": s["def"], "volume": s["volume"], "pitch": s.get("pitch", 1.0)})
        offset += span - XFADE
    return events


def sfx_track(out, events, total, variants):
    # Each def plays its clip files in turn, standing in for the game's random pick.
    turn = {}
    for e in events:
        files = variants.get(e["def"])
        if files:
            e["clip"] = files[turn.get(e["def"], 0) % len(files)]
            turn[e["def"]] = turn.get(e["def"], 0) + 1
    events = [e for e in events if e.get("clip")]
    clips = {e["clip"]: e["clip"] for e in events}
    if not events:
        run(["-f", "lavfi", "-i", f"anullsrc=r=48000:cl=stereo", "-t", f"{total:.3f}", rel(out)])
        return 0
    # One input per distinct clip, split for each use, delayed to its time and mixed without normalising.
    used = sorted({e["clip"] for e in events})
    args, parts, labels = [], [], []
    for i, clip in enumerate(used):
        args += ["-i", rel(clips[clip])]
        uses = [e for e in events if e["clip"] == clip]
        split = "".join(f"[c{i}u{j}]" for j in range(len(uses)))
        parts.append(f"[{i}:a]aformat=sample_rates=48000:channel_layouts=stereo,asplit={len(uses)}{split}" if len(uses) > 1
                     else f"[{i}:a]aformat=sample_rates=48000:channel_layouts=stereo[c{i}u0]")
        for j, e in enumerate(uses):
            ms = int(e["t"] * 1000)
            parts.append(f"[c{i}u{j}]asetrate={48000 * e['pitch']:.0f},aresample=48000,"
                         f"volume={min(max(e['volume'], 0.05), 1.5):.3f},adelay={ms}|{ms}[e{i}_{j}]")
            labels.append(f"[e{i}_{j}]")
    parts.append(f"{''.join(labels)}amix=inputs={len(labels)}:normalize=0:dropout_transition=0,alimiter=limit=0.9,apad[sfx]")
    script = BUILD / (out.stem + "-filter.txt")
    script.write_text(";\n".join(parts), encoding="utf-8")
    # The output's -t ends the endless apad; an atrim inside the graph once failed to stop it and the wav ran to 265 GB.
    run(args + ["-/filter_complex", rel(script), "-map", "[sfx]", "-ar", "48000", "-t", f"{total:.3f}", rel(out)])
    return len(events)


def music_track(out, music, total):
    run(["-i", str(Path(music).resolve()), "-vn",
         "-af", f"aformat=sample_rates=48000:channel_layouts=stereo,atrim=duration={total:.3f},apad,atrim=duration={total:.3f},"
                f"afade=t=in:d=1.0,afade=t=out:st={max(0.0, total - 3.0):.3f}:d=3.0",
         "-ar", "48000", "-t", f"{total:.3f}", rel(out)])


def assemble(cut_name, segments, events, total, clips, music, out):
    listing = BUILD / f"{cut_name}-segments.txt"
    listing.write_text("".join(f"file '{p.name}'\n" for p in segments), encoding="utf-8")
    video = BUILD / f"{cut_name}-video.mp4"
    run(["-f", "concat", "-safe", "0", "-i", rel(listing), "-c", "copy", rel(video)])
    sfx = BUILD / f"{cut_name}-sfx.wav"
    count = sfx_track(sfx, events, total, clips)
    inputs = ["-i", rel(video), "-i", rel(sfx)]
    if music:
        track = BUILD / f"{cut_name}-music.wav"
        music_track(track, music, total)
        inputs += ["-i", rel(track)]
        mix = "[1:a]volume=1.0[s];[2:a]volume=0.32[m];[s][m]amix=inputs=2:normalize=0:duration=first,alimiter=limit=0.95[a]"
    else:
        mix = "[1:a]alimiter=limit=0.95[a]"
    out.parent.mkdir(parents=True, exist_ok=True)
    run(inputs + ["-filter_complex", mix, "-map", "0:v", "-map", "[a]", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k",
                  "-movflags", "+faststart", "-t", f"{total:.3f}", str(out.resolve())])
    print(f"{out}: {duration(out):.1f} s, {count} sound effects, music {'on' if music else 'off'}")
    return out


def edit(music, mixed_runs=False):
    missing = [s for s in GALLERY_SHOTS if not (FOOTAGE / s / "clip.mp4").is_file()]
    if missing:
        sys.exit("no footage for " + ", ".join(missing) + "; film them with promo or promo --shot <name>")
    # Every shot from one filming run (ticket 46, round 2: "just refilm the whole thing to be sure"), so footage a failed
    # refilm left behind from an older run never reaches the cut.
    sources = {s: json.loads((FOOTAGE / s / "shot.json").read_text(encoding="utf-8")).get("source") for s in GALLERY_SHOTS}
    if len(set(sources.values())) > 1 and not mixed_runs:
        sys.exit("the gallery footage comes from more than one run; refilm with promo, or pass --mixed-runs:\n" +
                 "\n".join(f"  {s}: {src}" for s, src in sources.items()))
    clips = extract_assets(music)
    if music == "default":
        music = ASSETS / Path(DEFAULT_MUSIC).name
    if BUILD.exists():
        shutil.rmtree(BUILD)
    BUILD.mkdir(parents=True)
    # The gallery cut: the title over the opening zoom in (round 2), every shot with its captions laid over it, and a closing
    # card. Ticket 31's long cut with caption cards and its 15-second clip were dropped in ticket 41.
    plan = {shot: windows(shot, MOMENTS[shot]) for shot in GALLERY_SHOTS}
    lengths = {shot: sum(span for _, span, _ in parts) - XFADE * (len(parts) - 1) for shot, parts in plan.items()}
    total = CLOSE_LENGTH + sum(lengths.values())
    for shot, parts in plan.items():
        print(f"{shot}: {lengths[shot]:.1f} s in {len(parts)} take(s), shortest {min(span for _, span, _ in parts):.1f} s")
    if not LENGTH_RANGE[0] <= total <= LENGTH_RANGE[1]:
        sys.exit(f"the gallery cut would run {total:.1f} s, outside {LENGTH_RANGE[0]:.0f} to {LENGTH_RANGE[1]:.0f} s; adjust MOMENTS")
    segments, events, at = [], [], 0.0
    for i, shot in enumerate(GALLERY_SHOTS, 1):
        clip = BUILD / f"gallery-{i:02}-{shot}.mp4"
        length, spans = shot_segment(clip, shot, plan[shot], title=i == 1)
        for a, b, text in spans:
            print(f"  {at + a:5.1f}-{at + b:5.1f} s {text}")
        segments.append(clip)
        events += sfx_events(shot, plan[shot], at)
        at += length
    # The closing card's background is this run's own opening wide hold, the coast past the map edge with soft surf, not
    # the preview image, which was made before soft surf (round 2).
    opening = plan[GALLERY_SHOTS[0]][0][0]
    background = BUILD / "closing-background.png"
    run(["-ss", f"{opening + 1.0:.3f}", "-i", rel(FOOTAGE / GALLERY_SHOTS[0] / "clip.mp4"), "-frames:v", "1", rel(background)])
    closing = BUILD / "gallery-99-closing.mp4"
    card(closing, CLOSING, CLOSE_LENGTH, "gallery-closing", background=background)
    segments.append(closing)
    at += CLOSE_LENGTH
    return [assemble("gallery", segments, events, at, clips, music, GALLERY)]


def surf_clip(take, out=SURF_CLIP_OUT):
    """Cuts the soft surf before/after clip from footage/surf-clip/: the take's Waves pass then its soft surf pass, each
    titled at the top in RimWorld's title lettering, with no band, joined by a crossfade. Video only, 1080p at 30 fps."""
    meta = json.loads((FOOTAGE / SURF_CLIP / "shot.json").read_text(encoding="utf-8"))
    marks = meta["marks"]
    missing = [f"{take}-{p}" for p, _ in SURF_CLIP_PASSES if f"{take}-{p}" not in marks]
    if missing:
        sys.exit(f"no {', '.join(missing)} mark in the surf-clip footage; film it with promo --shot {SURF_CLIP}")
    font = ASSETS / SURF_CLIP_FONT_SOURCE.name
    if not font.is_file():
        if not SURF_CLIP_FONT_SOURCE.is_file():
            sys.exit(f"the clip's title font is missing: copy it to {font}")
        ASSETS.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(SURF_CLIP_FONT_SOURCE, font)
    graph = [f"[0:v]split={len(SURF_CLIP_PASSES)}" + "".join(f"[s{i}]" for i in range(len(SURF_CLIP_PASSES)))]
    for i, (p, label) in enumerate(SURF_CLIP_PASSES):
        start, end = marks[f"{take}-{p}"], marks.get(f"{take}-{p}-end", meta["length"])
        if end - start < SURF_CLIP_PASS:
            print(f"Warning: the {take} {p} pass is {end - start:.2f} s, under {SURF_CLIP_PASS} s")
        graph.append(f"[s{i}]trim=start={start:.3f}:duration={SURF_CLIP_PASS:.3f},setpts=PTS-STARTPTS,fps={FPS},"
                     f"{drawtext('surf-clip-' + p, label, 58, '44', 'white', 3, 'black@0.55', font=font)},settb=AVTB[p{i}]")
    total = len(SURF_CLIP_PASSES) * SURF_CLIP_PASS - (len(SURF_CLIP_PASSES) - 1) * SURF_CLIP_FADE
    joined, at = "[p0]", SURF_CLIP_PASS
    for i in range(1, len(SURF_CLIP_PASSES)):
        graph.append(f"{joined}[p{i}]xfade=transition=fade:duration={SURF_CLIP_FADE}:offset={at - SURF_CLIP_FADE:.3f}[x{i}]")
        joined, at = f"[x{i}]", at + SURF_CLIP_PASS - SURF_CLIP_FADE
    graph.append(f"{joined}{fades(total, 0.3, fade_in=False)},format=yuv420p[v]")
    out.parent.mkdir(parents=True, exist_ok=True)
    run(["-i", rel(FOOTAGE / SURF_CLIP / "clip.mp4"), "-an", "-filter_complex", ";".join(graph), "-map", "[v]", "-t", f"{total:.3f}",
         "-c:v", "libx264", "-preset", "slow", "-crf", "16", "-pix_fmt", "yuv420p", "-r", str(FPS), "-movflags", "+faststart",
         rel(out)])
    print(f"{out}: {duration(out):.1f} s, {take} take, no sound")
    return out


def main(argv):
    parser = argparse.ArgumentParser(prog="spear_test.py promo", description=__doc__.split("\n\n")[0])
    parser.add_argument("--shot", choices=SHOTS + ["shoals", SURF_CLIP],
                        help="refilm only this shot (or 'shoals': every shot with a shoal, in one launch), then edit with "
                             "the others' saved footage")
    parser.add_argument("--edit-only", action="store_true", help="edit from saved footage without filming")
    parser.add_argument("--mixed-runs", action="store_true", help="let the edit take footage from more than one filming run")
    parser.add_argument("--take", choices=SURF_CLIP_TAKES, default="golden", help=f"the light the {SURF_CLIP} cut uses")
    parser.add_argument("--music", default="default", help="music file (default: the game's These Lands, from Assets.zip)")
    parser.add_argument("--no-music", action="store_true", help="leave the music out")
    parser.add_argument("--seed", type=int, default=1)
    parser.add_argument("--timeout", type=int, default=3600, help="seconds for the filming run")
    parser.add_argument("--mods", default="promo",
                        help=f"the mod set to film with (promo includes Endless Horizon; with another set the {SURF_CLIP} "
                             "cut goes to its own file)")
    args = parser.parse_args(argv)
    music = None if args.no_music else args.music
    if music not in (None, "default") and not Path(music).is_file():
        parser.error(f"music file not found: {music}")
    PROMO.mkdir(parents=True, exist_ok=True)
    if args.shot == SURF_CLIP:
        # Its own cut only: the long and short cuts need every shot's footage.
        if not args.edit_only:
            film(args.shot, args.seed, args.timeout, args.mods)
        out = SURF_CLIP_OUT
        if args.mods != "promo":
            out = out.with_name(f"{out.stem}-{args.mods.removeprefix('promo-')}{out.suffix}")
        print("Wrote", surf_clip(args.take, out))
        return 0
    if not args.edit_only:
        film(args.shot, args.seed, args.timeout, args.mods)
    for out in edit(music, args.mixed_runs):
        print("Wrote", out)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
