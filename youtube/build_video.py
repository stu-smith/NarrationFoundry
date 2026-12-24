"""Builds the Promo Foundry project for the Narration Foundry promo video.

The timeline follows the narration: each clip's length, cue times and word times are read from the
<sample>.words.json files Narration Foundry writes beside audio/*.wav, so re-rendering the narration re-times the
video. The demos are samples in the same project (demo-*): the video draws their regions from narration.ttsproj,
their phonemes from audio/<demo>.tokens.json and their pitch from audio/<demo>.pitch.json
(workflows/render_narration.py writes all three). The score comes from music/ (workflows/make_music.py), sound
effects from sfx/ (workflows/make_sfx.py), pictures from images/ (workflows/make_assets.py and
workflows/generate_images.py).

Usage: python build_video.py
Writes narration-foundry-promo.promoproj and timeline.json. Then fit the score to the timeline
(workflows/make_music.py), run this again so the score is in, and export with workflows/export_movie.py.
"""
import json
import math
import pathlib
import wave

from PIL import Image, ImageFont

HERE = pathlib.Path(__file__).parent
W, H = 1920, 1080
FPS = 30
CAPTIONS = True        # burn in captions, for players that start muted
MOTION_BLUR = True     # off makes draft exports quicker

# ==============================================================================================
# Look: Narration Foundry's periwinkle speech bubble on near-black graphite, with the app's region colours
# ==============================================================================================
CANVAS = "#0E0F12"
INK = "#FFFFFF"
MUTED = "#A0A4AC"
ACCENT = "#7B93FF"     # the app's accent (Themes/Dark.xaml)
PERI = "#9DB0FF"       # the icon's bubble
DEEP = "#3A4AA8"
RED = "#FF7070"        # guessed words
PHONEME = "#8C919B"
SELECTION = "#607B93FF"
# The designer's region colours (Controls/RegionColors.cs)
TEAL = "#3FC8C9"       # pronunciation
AMBER = "#F5A64C"      # inflection
GREEN = "#6CCB7A"      # timing
PINK = "#E872AE"       # loudness
GREY = "#9AA3B8"       # pause
GOLD = "#E6C83C"       # cue
VIOLET = "#A98AFF"     # mixed
HEAD = ("Bahnschrift", 700)
BODY = ("Segoe UI", 400)
BODY_BOLD = ("Segoe UI", 600)
SENT = ("Segoe UI", 400)          # the designer's text
MONO = ("Cascadia Code", 400)
LEFT = 130

FONT_FILES = {
    ("Bahnschrift", 700): ("bahnschrift.ttf", b"Bold"),
    ("Bahnschrift", 400): ("bahnschrift.ttf", b"Regular"),
    ("Segoe UI", 400): ("segoeui.ttf", None),
    ("Segoe UI", 600): ("seguisb.ttf", None),
    ("Segoe UI", 700): ("segoeuib.ttf", None),
    ("Cascadia Code", 400): ("CascadiaCode.ttf", None),
}
_fonts = {}


def font(face, size):
    key = (face, size)
    if key not in _fonts:
        file, instance = FONT_FILES[face]
        f = ImageFont.truetype(f"C:/Windows/Fonts/{file}", size)
        if instance:
            f.set_variation_by_name(instance)
        _fonts[key] = f
    return _fonts[key]


def measure(value, face, size):
    left, _, right, _ = font(face, size).getbbox(value)
    return right - left


def advance(value, face, size):
    """The pen advance of a run of text, spaces included (for laying words out one after another)."""
    return font(face, size).getlength(value)


def top_for(value, face, size, centre_y):
    """The y that puts a text layer's ink, vertically, on centre_y."""
    _, top, _, bottom = font(face, size).getbbox(value)
    return centre_y - (top + bottom) / 2


def cap_top(face, size, centre_y):
    """The y that centres a line's capitals on centre_y as Promo Foundry draws it: its 1.2x line height puts half
    the leading above the ascent, which PIL's bbox leaves out (for Segoe UI the leading is negative)."""
    ascent, descent = font(face, size).getmetrics()
    return top_for("H", face, size, centre_y) - (1.2 * size - ascent - descent) / 2


def fit(value, face, size, width):
    return min(size, int(size * width / measure(value, face, size)))


def picture_size(path, width, height):
    w, h = Image.open(HERE / path.replace("\\", "/")).size
    scale = min(width / w, height / h)
    return w * scale, h * scale


def wav_length(path):
    with wave.open(str(HERE / path.replace("\\", "/"))) as w:
        return w.getnframes() / w.getframerate()


def art(scene):
    """The generated background if there is one, else make_assets.py's stand-in."""
    if (HERE / "images" / "art" / f"{scene}.jpg").exists():
        return f"images\\art\\{scene}.jpg"
    return f"images\\art-standin\\{scene}.jpg"


# ==============================================================================================
# Narration Foundry's own data: the project, and what rendering it wrote
# ==============================================================================================
PROJECT = json.loads((HERE / "narration.ttsproj").read_text(encoding="utf-8"))
SAMPLES = {s["name"]: s for s in PROJECT["samples"]}


def words_file(sample):
    return json.loads((HERE / "audio" / f"{sample}.words.json").read_text(encoding="utf-8"))


def tokens(sample):
    """The demo's words with the phonemes they were spoken with, and where those came from (guessed...)."""
    return json.loads((HERE / "audio" / f"{sample}.tokens.json").read_text(encoding="utf-8"))


def pitch(sample):
    return json.loads((HERE / "audio" / f"{sample}.pitch.json").read_text(encoding="utf-8"))


def region_of(sample, label=None, text=None):
    s = SAMPLES[sample]
    for r in s["regions"]:
        if (label is None or r.get("label") == label) and (text is None or s["text"][r["start"]:r["end"]] == text):
            return r
    raise KeyError(f"{sample}: no region {label or text!r}")


# ==============================================================================================
# Layers
# ==============================================================================================
layers = []       # bottom-most first while building; reversed on save (the file is top-most first)
overlays = []     # transitions, added on top of everything at the end
captions = []     # captions, above the pictures and below the transitions
counter = 0
chapters = []
demos = []        # (start, end) of every demo clip, where the score is silent
hook_voice = 0.0


def anim(start, end, entrance=None, exit=None, idle=None, keyframes=None):
    a = {"startTime": round(start, 3), "endTime": round(end, 3), "holdUntilEnd": False}
    if entrance:
        a["entrance"] = entrance
    if exit:
        a["exit"] = exit
    if idle:
        a["idle"] = idle
    if keyframes:
        a["keyframes"] = [dict({"offsetX": 0, "offsetY": 0, "scale": 1, "rotation": 0, "tiltX": 0, "tiltY": 0,
                                "opacity": 1, "easing": "easeInOut"}, **k) for k in keyframes]
    return a


def make(layer_type, name, **props):
    global counter
    counter += 1
    layer = {"type": layer_type, "id": props.pop("id", f"{layer_type}{counter}"), "name": name}
    layer.update(props)
    return layer


def add(layer_type, name, **props):
    layer = make(layer_type, name, **props)
    layers.append(layer)
    return layer


def group(name, x, y, children, animation, **props):
    """A group; children are given bottom-most first, positioned relative to the group."""
    return add("group", name, x=x, y=y, children=list(reversed(children)), animation=animation, **props)


def solid(color):
    return {"kind": "solid", "color": color}


def linear(color, color2, angle=90):
    return {"kind": "linearGradient", "color": color, "color2": color2, "angle": angle}


def alpha(colour, a):
    """#RRGGBB with an alpha of a (0..1) in front, as #AARRGGBB."""
    return f"#{int(a * 255):02X}{colour[1:]}"


def outline(color, thickness, position="outside"):
    return {"isEnabled": True, "color": color, "thickness": thickness, "position": position}


def shadow(distance=10, blur=24, opacity=0.5, color="#000000", angle=270):
    return {"isEnabled": True, "color": color, "opacity": opacity, "angle": angle, "distance": distance,
            "blurRadius": blur}


def text_shadow(size):
    """The black drop shadow under text that sits on the background art rather than on a panel."""
    return shadow(max(2, min(8, round(size * 0.04))), max(6, min(24, round(size * 0.15))), 0.85)


def glow(color, size=20, opacity=0.8):
    return {"isEnabled": True, "color": color, "opacity": opacity, "size": size}


def fade(duration=0.4, easing="easeOut"):
    return {"kind": "fade", "duration": duration, "easing": easing}


def move(kind, duration=0.5, distance=80, easing="easeOut", fade=True):
    return {"kind": kind, "duration": duration, "easing": easing, "fade": fade, "distance": distance}


def pop(duration=0.45):
    return {"kind": "pop", "duration": duration, "easing": "backOut"}


def leave(duration=0.35):
    return fade(duration, "easeIn")


def wipe(kind="wipeRight", duration=0.5, easing="easeOut"):
    return move(kind, duration, 0, easing, False)


BRAND = linear(PERI, TEAL, 0)            # periwinkle to teal, left to right
TITLE_FILL = linear("#FFFFFF", "#D6DEFF", 90)


def rise_words(duration=0.5, stagger=0.07, unit="word"):
    """Per-word (or character) entrance for headings."""
    return {"unit": unit, "order": "forward", "seed": 1,
            "entrance": {"kind": "rise", "duration": duration, "stagger": stagger, "easing": "easeOut"}}


def animation_unit(fill):
    """Words rise one by one, except across a sideways gradient, which each word would otherwise restart."""
    sideways = isinstance(fill, dict) and fill.get("kind") == "linearGradient" and fill.get("angle", 90) % 180 != 90
    return "line" if sideways else "word"


def text_layer(name, value, x, y, face, size, color, **extra):
    family, weight = face
    fill = color if isinstance(color, dict) else solid(color)
    return make("text", name, text=value, fontFamily=family, fontWeight=weight, fontSize=size, x=round(x, 1),
                y=round(y, 1), fill=fill, **extra)


def say(name, value, x, y, face, size, color, start, end, entrance=None, exit=None, idle=None, keyframes=None,
        **extra):
    extra.setdefault("shadow", text_shadow(size))
    extra = {k: v for k, v in extra.items() if v is not None}   # shadow=None: none
    layer = text_layer(name, value, x, y, face, size, color,
                       animation=anim(start, end, entrance=entrance, exit=exit, idle=idle, keyframes=keyframes),
                       **extra)
    layers.append(layer)
    return layer


def heading(name, value, x, cy, size, start, end, fill=None, width=1660, exit=None, **extra):
    """A heading whose words rise in, left-aligned at x with its capitals centred on cy."""
    size = fit(value, HEAD, size, width)
    fill = fill or TITLE_FILL
    return say(name, value, x, top_for("H", HEAD, size, cy), HEAD, size, fill, start, end,
               exit=exit or leave(), textAnimation=rise_words(unit=animation_unit(fill)), **extra)


def centred(name, value, cy, size, start, end, face=HEAD, fill=None, entrance=None, exit=None, words=True,
            width=1700, **extra):
    size = fit(value, face, size, width)
    x = (W - measure(value, face, size)) / 2
    probe = "H" if face == HEAD else "Hg"
    extra = dict(extra)
    if words and entrance is None:
        extra["textAnimation"] = rise_words(unit=animation_unit(fill or TITLE_FILL))
    return say(name, value, x, top_for(probe, face, size, cy), face, size, fill or TITLE_FILL, start, end,
               entrance=entrance, exit=exit or leave(), **extra)


def kicker(label, start, end, x=LEFT, y=96):
    """The small uppercase section tag at the top left, over a short gradient rule."""
    size = 26
    say(f"kicker {label}", label, x, top_for("H", BODY_BOLD, size, y), BODY_BOLD, size, PERI, start, end,
        entrance=move("slideRight", 0.45, 30), exit=leave())
    add("shape", f"kicker rule {label}", shape="rectangle", x=x, y=y + 26, width=64, height=4, cornerRadius=2,
        fill=BRAND, animation=anim(start + 0.1, end, entrance=wipe(), exit=leave()))


def panel_props():
    return {"fill": linear("#E61D1E22", "#E614151A", 90), "outline": outline("#3E414A", 1.5, "inside"),
            "shadow": shadow(10, 30, 0.55)}


def panel(name, x, y, w, h, start, end, entrance=None, radius=18, **extra):
    return add("shape", name, shape="rectangle", x=x, y=y, width=w, height=h, cornerRadius=radius,
               animation=anim(start, end, entrance=entrance or fade(0.4), exit=leave()), **panel_props(), **extra)


def chip_width(label, size=32, dot=False):
    pad = round(size * 0.75)
    return pad + (size * 0.75 if dot else 0) + measure(label, BODY_BOLD, size) + pad


def chip(name, label, x, y, start, end, size=32, dot=None, color=INK, entrance=None, exit=None, icon=None,
         keyframes=None, **extra):
    """A rounded label with an optional coloured dot or icon, as one group whose top-left is x, y."""
    height = round(size * 1.85)
    pad = round(size * 0.75)
    width = chip_width(label, size, bool(dot or icon))
    children = [make("shape", f"{name} back", shape="rectangle", x=0, y=0, width=width, height=height,
                     cornerRadius=height / 2, **panel_props())]
    tx = pad
    if dot:
        d = size * 0.42
        children.append(make("shape", f"{name} dot", shape="ellipse", x=pad, y=(height - d) / 2, width=d, height=d,
                             fill=solid(dot), glow=glow(dot, 8, 0.7)))
        tx = pad + size * 0.75
    if icon:
        s = size * 0.9
        children.append(make("image", f"{name} icon", sourcePath=icon, x=pad * 0.8, y=(height - s) / 2, width=s,
                             height=s, stretch="uniform"))
        tx = pad * 0.8 + s + size * 0.3
        width = tx + measure(label, BODY_BOLD, size) + pad
        children[0]["width"] = width
    children.append(text_layer(f"{name} text", label, tx, cap_top(BODY_BOLD, size, height / 2), BODY_BOLD,
                               size, color))
    group(name, round(x, 1), round(y, 1), children,
          anim(start, end, entrance=entrance or move("slideUp", 0.4, 30), exit=exit or leave(), keyframes=keyframes),
          **extra)
    return width, height


def centred_chip(name, label, cy, start, end, size=30, **extra):
    w = chip_width(label, size, bool(extra.get("dot") or extra.get("icon")))
    return chip(name, label, (W - w) / 2, cy - round(size * 1.85) / 2, start, end, size=size, **extra)


def background(scene, start, end, zoom_from=1.0, zoom_to=1.08, drift=-30, shade=0.92, dim=0.0):
    length = end - start
    add("image", f"{scene} art", sourcePath=art(scene), x=0, y=0, width=W, height=H,
        stretch="uniformToFill", animation=anim(start, end, entrance=fade(0.6), exit=fade(0.4), keyframes=[
            {"time": 0, "scale": zoom_from, "easing": "linear"},
            {"time": length, "scale": zoom_to, "offsetX": drift, "easing": "linear"}]))
    add("shape", f"{scene} shade", shape="rectangle", x=0, y=0, width=W, height=H,
        fill=linear(f"#{int(shade * 255):02X}0E0F12", "#100E0F12", 0),
        animation=anim(start, end, entrance=fade(0.6), exit=fade(0.4)))
    if dim:
        add("shape", f"{scene} dim", shape="rectangle", x=0, y=0, width=W, height=H,
            fill=solid(alpha(CANVAS, dim)), animation=anim(start, end, entrance=fade(0.6), exit=fade(0.4)))
    add("shape", f"{scene} floor shade", shape="rectangle", x=0, y=H - 300, width=W, height=300,
        fill=linear("#000E0F12", "#E60E0F12", 90), animation=anim(start, end, entrance=fade(0.6), exit=fade(0.4)))


def shot(name, path, cx, cy, width, height, start, end, tilt_y=0, tilt_x=0, entrance=None, exit=None,
         keyframes=None, device=None, radius=10, frame=True, **extra):
    """A screenshot fitted in width x height, centred on cx, cy."""
    w, h = picture_size(path, width, height)
    props = {}
    if frame and not device:
        props = {"outline": outline("#3E414A", 1.5), "shadow": shadow(18, 40, 0.6), "glow": glow(ACCENT, 30, 0.22)}
    if device:
        props["device"] = {"kind": device, "color": "#1F2024", "title": "Narration Foundry"}
        props["shadow"] = shadow(18, 40, 0.6)
    props.update(extra)
    return add("image", name, sourcePath=path, x=round(cx - w / 2, 1), y=round(cy - h / 2, 1), width=round(w, 1),
               height=round(h, 1), stretch="fill", cornerRadius=radius, tiltY=tilt_y, tiltX=tilt_x,
               animation=anim(start, end, entrance=entrance or move("slideLeft", 0.6, 120), exit=exit or leave(),
                              keyframes=keyframes), **props)


def wave_strip(name, image, x, y, width, height, start, end, sweep=None, entrance=None, **extra):
    """A waveform drawn from the rendered audio; sweep wipes it in over that many seconds, like a playhead."""
    entrance = entrance or (wipe("wipeRight", sweep, "linear") if sweep else wipe("wipeRight", 0.5))
    return add("image", f"wave {name}", sourcePath=f"images\\waves\\{image}.png", x=round(x, 1), y=round(y, 1),
               width=width, height=height, stretch="fill", animation=anim(start, end, entrance=entrance, exit=leave()),
               **extra)


# ==============================================================================================
# The designer, drawn: words laid out like the app's text view, with tints, region bars and phonemes
# ==============================================================================================
def lay_out(text, x, size, face=SENT):
    """Each word of text (split on spaces) with its character range and its x range, starting at x."""
    out, char, pen = [], 0, x
    for word in text.split(" "):
        start = text.index(word, char)
        w = advance(word, face, size)
        out.append({"text": word, "start": start, "end": start + len(word), "x0": pen, "x1": pen + w})
        pen += w + advance(" ", face, size)
        char = start + len(word)
    return out


def span(words, start, end, pad=6):
    """The x range of the words a character range covers."""
    covered = [w for w in words if w["end"] > start and w["start"] < end]
    return covered[0]["x0"] - pad, covered[-1]["x1"] + pad


def sentence(prefix, text, x, cy, size, start, end, face=SENT, colour=INK, stagger=0.04, entrance=None, exit=None):
    """The words of text as separate layers (so each can be lit), capitals centred on cy. Returns lay_out()."""
    words = lay_out(text, x, size, face)
    top = cap_top(face, size, cy)
    for i, w in enumerate(words):
        say(f"{prefix} word {i}", w["text"], w["x0"], top, face, size, colour, start + i * stagger, end,
            entrance=entrance or fade(0.3), exit=exit or leave(), shadow=text_shadow(size))
    return words


def light_words(prefix, words, cy, size, play_at, timing, face=SENT, colour=PERI, end_pad=0.25):
    """Lights each word as it is spoken: a copy in colour over it, from when the word starts to just after it
    ends. timing is the demo's words (words.json or tokens), matched to the laid-out words in order."""
    top = cap_top(face, size, cy)
    spoken = [t for t in timing if any(ch.isalnum() for ch in t["text"])]
    for i, (w, t) in enumerate(zip(words, spoken)):
        say(f"{prefix} lit {i}", w["text"], w["x0"], top, face, size, colour, play_at + t["start"] - 0.03,
            play_at + t["end"] + end_pad, entrance=fade(0.06), exit=fade(0.3, "easeIn"),
            glow=glow(colour, 14, 0.6))


def tint(name, x0, x1, cy, size, colour, start, end, a=0.3, entrance=None, exit=None):
    """A region's tint behind its words, as the designer draws it."""
    h = size * 1.25
    return add("shape", name, shape="rectangle", x=round(x0, 1), y=round(cy - h / 2, 1), width=round(x1 - x0, 1),
               height=round(h, 1), cornerRadius=8, fill=solid(alpha(colour, a)),
               animation=anim(start, end, entrance=entrance or wipe("wipeRight", 0.3), exit=exit or leave()))


def region_bar(name, x0, x1, y, colour, label, start, end, height=44, size=22, entrance=None, exit=None,
               keyframes=None):
    """A region's bar in its lane under the text: a tinted pill with a solid left edge and its summary."""
    w = max(x1 - x0, measure(label, BODY_BOLD, size) + 30)
    group(name, round(x0, 1), round(y, 1), [
        make("shape", "back", shape="rectangle", x=0, y=0, width=w, height=height, cornerRadius=8,
             fill=solid(alpha(colour, 0.32))),
        make("shape", "edge", shape="rectangle", x=0, y=0, width=5, height=height, cornerRadius=2.5,
             fill=solid(colour)),
        text_layer("label", label, 16, cap_top(BODY_BOLD, size, height / 2), BODY_BOLD, size, INK)],
        anim(start, end, entrance=entrance or wipe("wipeRight", 0.35), exit=exit or leave(), keyframes=keyframes))


def phonemes(prefix, words, toks, cy, size, start, end, colour=PHONEME, only=None, stagger=0.03, **extra):
    """Each word's phonemes centred under it (only: the indices of the words to draw)."""
    spoken = [t for t in toks if any(ch.isalnum() for ch in t["text"])]
    for i, (w, t) in enumerate(zip(words, spoken)):
        if only is not None and i not in only:
            continue
        value = t["phonemes"]
        x = (w["x0"] + w["x1"]) / 2 - measure(value, BODY, size) / 2
        say(f"{prefix} phonemes {i}", value, x, top_for("lˈʌ", BODY, size, cy), BODY, size, colour,
            start + i * stagger, end, entrance=fade(0.3), exit=leave(), **extra)


def pitch_panel(name, sample, x, y, w, h, start, end, play_at, colour=PERI, seconds=None, ghost_until=None,
                lo=110, hi=360, labels=True, grid=True, trace=True):
    """The app's pitch and timing view, drawn from the demo's real audio: the measured pitch traced across the
    panel as it plays (x is time), the words at the times they're spoken. ghost_until leaves a faint copy of the
    trace there afterwards."""
    data = pitch(sample)
    length = wav_length(f"audio\\{sample}.wav")
    seconds = seconds or length
    px = w / seconds

    def yy(f):
        return round(h - 16 - min(max(math.log(f / lo) / math.log(hi / lo), 0), 1) * (h - 56), 1)

    if grid:
        add("shape", f"{name} back", shape="rectangle", x=x, y=y, width=w, height=h, cornerRadius=14,
            animation=anim(start, end, entrance=fade(0.4), exit=leave()), **panel_props())
        for hz in (150, 200, 300):
            add("shape", f"{name} grid {hz}", shape="rectangle", x=x + 70, y=y + yy(hz), width=w - 90, height=1,
                fill=solid("#2E3036"), animation=anim(start, end, entrance=fade(0.4), exit=leave()))
            say(f"{name} hz {hz}", f"{hz} Hz", x + 14, top_for("Hz", BODY, 16, y + yy(hz)), BODY, 16, "#6E737C",
                start, end, entrance=fade(0.4), exit=leave(), shadow=None)
    if not trace:
        return length
    # The trace, in pieces where the voice is voiced
    hop = data["hop"]
    parts, run = [], []
    for i, f in enumerate(data["f0"]):
        if f:
            run.append((round(i * hop * px, 1), yy(f)))
        elif run:
            parts.append(run)
            run = []
    if run:
        parts.append(run)
    path = " ".join("M " + " L ".join(f"{a} {b}" for a, b in p) for p in parts if len(p) > 2)
    until = ghost_until or end
    add("path", f"{name} trace", data=path, x=x, y=y, strokeColor=colour, strokeWidth=5, strokeCap="round",
        glow=glow(colour, 10, 0.7), animation=anim(play_at, until, entrance=wipe("wipeRight", length, "linear"),
                                                   exit=leave()))
    if ghost_until:
        layers[-1]["animation"] = anim(play_at, end, entrance=wipe("wipeRight", length, "linear"), exit=leave(0.4),
                                       keyframes=[{"time": 0, "opacity": 1}, {"time": length + 0.2, "opacity": 1},
                                                  {"time": length + 0.8, "opacity": 0.22}])
    if labels:
        for i, wd in enumerate(t for t in words_file(sample)["words"] if any(ch.isalnum() for ch in t["text"])):
            wx = x + wd["start"] * px
            add("shape", f"{name} word line {i}", shape="rectangle", x=round(wx, 1), y=y + 40, width=1,
                height=h - 50, fill=solid("#303239"),
                animation=anim(play_at + wd["start"], until, entrance=fade(0.15), exit=leave()))
            say(f"{name} word {i}", wd["text"].strip(".,?!"), wx + 4, top_for("Hg", BODY, 20, y + 24), BODY, 20,
                MUTED, play_at + wd["start"], until, entrance=fade(0.15), exit=leave(), shadow=None)
    return length


# ==============================================================================================
# Sound
# ==============================================================================================
SYNC = {"whoosh-in": 0.8, "whoosh-out": 0.03, "swish-pop": 0.18, "link": 0.3, "chime": 0.018}  # template sync points
voice_layers = []


def audio(name, file, start, length, volume=1.0, role="effects", **extra):
    return add("audio", name, sourcePath=file, volume=volume, role=role,
               animation=anim(max(0, start), start + length), **extra)


def sfx(name, hit, volume=0.6, length=None, fade_out=0.0, file=None):
    """An effect placed so its sync point (its hit) lands on `hit`."""
    file = file or name
    path = f"sfx\\{file}.wav"
    full = wav_length(path)
    start = hit - SYNC.get(name, 0.0)
    trim = max(0.0, -start)
    length = min(length or full, full - trim)
    extra = {"trimStart": round(trim, 3)} if trim else {}
    if fade_out:
        extra["fadeOut"] = fade_out
    return audio(name, path, start + trim, length, volume, **extra)


def demo(sample, start, volume=1.0):
    """A demo sample played on its own: the score is silent over it. Returns its length."""
    path = f"audio\\{sample}.wav"
    length = wav_length(path)
    layer = audio(f"demo {sample}", path, start, length, volume, role="voice", id=f"demo-{sample}")
    demos.append((round(start - 0.2, 3), round(start + length + 0.15, 3)))
    return length, layer


def karaoke(name, layer, cy, start, end, size=60, width=1500, lines=2):
    """The demo's words, lit as they're spoken (Promo Foundry reads the words file beside its audio)."""
    captions.append(make("caption", name, audioLayerId=layer["id"], x=(W - width) / 2,
                         y=round(cy - lines * size * 1.2 / 2, 1), maxWidth=width, maxLines=lines, maxWords=24,
                         mode="karaoke", alignment="center", fontFamily="Segoe UI", fontWeight=600, fontSize=size,
                         fill=solid("#C9CEDA"), highlightFill=solid(PERI), highlightScale=1.0,
                         shadow=text_shadow(size), hold=1.5, animation=anim(start, end, exit=leave())))


def narrate(samples, at, caption=True, gap=0.175):
    """The clip on the timeline, and its captions. Returns its length, cue times and a word-end finder, all in
    movie seconds. A list of samples is laid end to end, each one's first word gap seconds after the last one's
    last word, so a sentence can be its own sample and still play as one line."""
    if isinstance(samples, str):
        samples = [samples]
    cues, words, clip_at, end = {}, [], at, at
    for sample in samples:
        data = words_file(sample)
        if words:
            clip_at = words[-1]["end"] + gap - data["words"][0]["start"]
        length = data["duration"]
        layer = audio(f"narration {sample}", f"audio\\{sample}.wav", clip_at, length, 1.0, role="voice",
                      id=f"voice-{sample}")
        voice_layers.append((clip_at, clip_at + length))
        if CAPTIONS and caption:
            captions.append(make("caption", f"captions {sample}", audioLayerId=layer["id"], x=(W - 1400) / 2, y=968,
                maxWidth=1400, maxLines=1, maxWords=8, mode="phrase", fontFamily="Segoe UI", fontWeight=700,
                fontSize=38, fill=solid("#F2F4FA"), highlightFill=solid(PERI), highlightScale=1.0,
                outline={"isEnabled": True, "color": "#000000", "thickness": 4, "position": "outside"},
                shadow=shadow(3, 10, 0.7), animation=anim(clip_at, clip_at + length + 0.3)))
        cues.update({k: clip_at + v for k, v in data["cues"].items()})
        words += [{"text": w["text"], "start": clip_at + w["start"], "end": clip_at + w["end"]}
                  for w in data["words"]]
        end = clip_at + length

    def word_end(text, occurrence=1):
        n = 0
        for w in words:
            if w["text"].strip(".,!?:;\u201c\u201d\"").lower() == text.lower():
                n += 1
                if n == occurrence:
                    return w["end"]
        raise KeyError(f"{samples}: no word {text!r}")

    return end - at, cues, word_end


def transition(kind, cut, duration=0.6, color="#FFFFFF", sound="whoosh-in", volume=0.45):
    overlays.append(make("transition", f"transition {kind}", kind=kind, color=color, width=W, height=H, x=0, y=0,
                         animation=anim(cut - duration / 2, cut + duration / 2)))
    if sound:
        sfx(sound, cut, volume)


# ==============================================================================================
# 3D
# ==============================================================================================
LIGHTING = {"background": "sky", "skyTop": "#050608", "skyHorizon": "#16203A", "skyIntensity": 1.2,
            "sunColor": "#C8D2FF", "sunIntensity": 1.8, "sunAzimuth": 30, "sunElevation": 38, "sunSize": 8,
            "exposure": 0.2}
FLOOR = {"isEnabled": True, "color": "#0C0D12", "roughness": 0.07, "reflectivity": 0.72}


def obj(kind, name, x, y, z, width=1, height=1, depth=1, color="#808088", roughness=0.35, metallic=0,
        emission=0, yaw=0, spin=0, bob=0, bob_period=3, **extra):
    o = {"name": name, "isVisible": True, "kind": kind, "x": x, "y": y, "z": z, "yaw": yaw, "pitch": 0, "roll": 0,
         "width": width, "height": height, "depth": depth, "color": color, "roughness": roughness,
         "metallic": metallic, "emission": emission, "sourcePath": "", "frameWidth": 0.04, "frameColor": "#1A1B22",
         "back": "board", "faceCamera": False, "spinSpeed": spin, "bobHeight": bob, "bobPeriod": bob_period,
         "keyframes": []}
    o.update(extra)
    return o


def picture(name, path, x, y, z, width, height, yaw=0, emission=0.75, **extra):
    extra.setdefault("frameWidth", 0.05)
    extra.setdefault("frameColor", "#262A36")
    return obj("picture", name, x, y, z, width, height, color="#808088", roughness=0.2, emission=emission, yaw=yaw,
               sourcePath=path, **extra)


def camera(time, x, y, z, tx, ty, tz, fov=40, easing="easeInOut"):
    return {"time": round(time, 3), "easing": easing, "x": round(x, 4), "y": round(y, 4), "z": round(z, 4),
            "targetX": round(tx, 4), "targetY": round(ty, 4), "targetZ": round(tz, 4), "fieldOfView": fov,
            "aperture": 0.0, "focusDistance": 0}


def scene3d(name, start, end, objects, cameras, entrance=None, exit=None, samples=40):
    first = {k: v for k, v in cameras[0].items() if k not in ("time", "easing")}
    return add("scene3d", name, x=0, y=0, width=W, height=H,
               scene={"camera": first, "cameraKeyframes": cameras, "objects": objects, "lighting": dict(LIGHTING),
                      "floor": dict(FLOOR)},
               previewSamples=8, exportSamples=samples, maxBounces=3, denoise=True,
               animation=anim(start, end, entrance=entrance, exit=exit))


def brand_props():
    """Chrome orbs either side, and glowing beads in the brand's colours."""
    return [obj("sphere", "Chrome orb", -2.2, 0.42, 1.4, 0.84, 0.84, 0.84, color="#E8E8F0", roughness=0.03,
                metallic=1, bob=0.06, bob_period=3.6),
            obj("sphere", "Chrome orb R", 2.2, 0.42, 1.4, 0.84, 0.84, 0.84, color="#E8E8F0", roughness=0.03,
                metallic=1, bob=0.06, bob_period=3.3),
            obj("sphere", "Peri bead", 1.3, 0.2, 2.4, 0.4, 0.4, 0.4, color=PERI, emission=3.0, bob=0.1,
                bob_period=2.6),
            obj("sphere", "Teal bead", -1.2, 0.15, 2.4, 0.3, 0.3, 0.3, color=TEAL, emission=3.0, bob=0.08,
                bob_period=3.1)]


# ==============================================================================================
# Sections
# ==============================================================================================
# The hook's demos: which word each one stresses, and what the sentence then means
STRESS = [("I", "\u2026someone else said it."), ("she", "\u2026someone else stole it."),
          ("stole", "\u2026she only borrowed it."), ("money", "\u2026she stole something else.")]


def hook(t):
    """One sentence, its stress moved word to word, each reading played with its region and its pitch traced."""
    global hook_voice
    start = t
    add("particles", "starfield", emitter="rectangle", emitterX=0, emitterY=0, emitterWidth=W, emitterHeight=H,
        rate=0, burst=220, lifetime=120, lifetimeVariance=0, speed=6, spread=360, gravity=0, drag=0, turbulence=1.5,
        turbulenceFrequency=0.5, sizeStart=2.2, sizeEnd=2.2, sizeVariance=0.7, opacityStart=0.6, opacityEnd=0.6,
        colorStart="#FFFFFF", colorEnd="#C8D2FF", colorVariance=1, softness=0.5, width=W, height=H, x=0, y=0,
        animation=anim(start, start + 14, exit=fade(0.6)))

    # The four readings, back to back
    names = [f"demo-stress-{i}" for i in range(1, 5)]
    lengths = [wav_length(f"audio\\{n}.wav") for n in names]
    plays, at = [], start + 0.9
    for length in lengths:
        plays.append(at)
        at += length + 0.35
    demos_end = at
    text = SAMPLES[names[0]]["text"]
    size = 92
    face = BODY_BOLD
    x = (W - advance(text, face, size)) / 2
    cy = 250
    words = sentence("hook", text, x, cy, size, start + 0.2, demos_end, face=face, stagger=0.05)
    sfx("swish-pop", start + 0.25, 0.25, file="swish-pop-01")
    px, py, pw, ph = 260, 470, 1400, 380
    seconds = max(lengths) + 0.1
    pitch_panel("hook pitch", names[0], px, py, pw, ph, start + 0.5, demos_end + 0.1, plays[0], grid=True,
                seconds=seconds, labels=False, trace=False)
    say("hook pitch label", "PITCH", px + 20, top_for("H", BODY_BOLD, 18, py + 24), BODY_BOLD, 18, MUTED,
        start + 0.5, demos_end + 0.1, entrance=fade(0.4), exit=leave(), shadow=None)
    for k, (name, play, length) in enumerate(zip(names, plays, lengths)):
        r = SAMPLES[name]["regions"][0]
        x0, x1 = span(words, r["start"], r["end"], pad=10)
        until = plays[k + 1] - 0.12 if k < 3 else demos_end + 0.1
        tint(f"hook tint {k}", x0, x1, cy, size, AMBER, play - 0.25, until, a=0.32)
        label = f"emphasis \u00B7 pitch +{r['pitch']:g} \u00B7 rate {r['rate']:g}"
        region_bar(f"hook region {k}", x0, x1, cy + 78, AMBER, label, play - 0.2, until)
        sfx("tick", play - 0.2, 0.25, file=f"tick-0{k + 1}")
        light_words(f"hook {k}", words, cy, size, play, words_file(name)["words"], face=face, colour=AMBER)
        pitch_panel(f"hook pitch {k}", name, px, py, pw, ph, play - 0.05, demos_end + 0.1, play, colour=AMBER,
                    seconds=seconds, grid=False, labels=False, ghost_until=until if k < 3 else None)
        demo(name, play)

    # "Same words. Four different meanings."
    voice = demos_end + 0.5
    hook_voice = voice
    length, c, _ = narrate(["01-hook", "01-direct"], voice)
    end = voice + length + 0.4
    background("hook", demos_end - 0.1, end, 1.05, 1.0, 0, shade=0.8, dim=0.3)
    rows_end = c["most"] - 0.15
    centred("same head", "Same words, four meanings.", 170, 84, c["same"] - 0.05, rows_end)
    for i, (word, meaning) in enumerate(STRESS):
        y = 330 + i * 125
        at = c["four"] + i * 0.18
        rs = 46
        row = lay_out(text, 230, rs)
        r = SAMPLES[names[i]]["regions"][0]
        x0, x1 = span(row, r["start"], r["end"], pad=6)
        panel(f"meaning back {i}", 190, y - 48, 1540, 96, at, rows_end, entrance=move("slideUp", 0.35, 20))
        tint(f"meaning tint {i}", x0, x1, y, rs, AMBER, at + 0.15, rows_end, a=0.4)
        say(f"meaning text {i}", text, 230, cap_top(SENT, rs, y), SENT, rs, INK, at, rows_end,
            entrance=move("slideUp", 0.35, 20), exit=leave())
        say(f"meaning {i}", meaning, 1060, cap_top(BODY, 36, y), BODY, 36, MUTED, at + 0.3, rows_end,
            entrance=fade(0.3), exit=leave())
        sfx("tick", at, 0.25, file=f"tick-0{i + 5}")

    # "Most text-to-speech just reads your script."
    most_end = c["this"] - 0.12
    centred("most", "Most text-to-speech just reads your script.", 400, 76, c["most"] - 0.05, most_end, face=BODY_BOLD,
            fill=solid("#C9CEDA"))
    flat = " ".join(f"{'M' if i == 0 else 'L'} {i * 12} {round(6 * math.sin(i * 0.9), 1)}" for i in range(76))
    add("path", "monotone", data=flat, x=(W - 900) / 2, y=540, strokeColor="#6E737C", strokeWidth=5, strokeCap="round",
        animation=anim(c["most"] + 0.4, most_end, entrance=wipe("wipeRight", 1.4, "linear"), exit=leave()))

    # "This one lets you direct it."
    heading("direct 1", "This one lets you", LEFT, 420, 110, c["this"] - 0.05, end + 0.2, width=760)
    heading("direct 2", "direct it.", LEFT, 550, 130, c["direct"] - 0.1, end + 0.2, fill=BRAND, width=760)
    shot("app", "images\\shots\\app-dark.png", 1330, 520, 1000, 640, c["this"] - 0.1, end + 0.2, tilt_y=-16,
         device="laptop", radius=4, keyframes=[{"time": 0, "scale": 0.95}, {"time": end - c["this"] + 0.3,
                                                                            "scale": 1.03}])
    sfx("whoosh-in", c["this"] - 0.1, 0.3)
    return end


def title(t):
    """The title over a path-traced scene: the icon on a plinth before the app's screens."""
    start = t
    voice = start + 1.1
    length, c, _ = narrate(["02-title", "02-what"], voice)
    end = voice + length + 1.0
    sfx("thump", start, 0.45)
    screens = [("images/shots/recorder.png", -3.9, 1.55, -1.4, 28, 1.86),
               ("images/shots/crop-designer.png", -1.4, 1.7, -2.3, 9, 2.1),
               ("images/shots/crop-pitch.png", 1.15, 1.7, -2.3, -9, 2.33),
               ("images/shots/app-dark.png", 3.7, 1.55, -1.4, -28, 2.29)]
    objects = [picture(f"screen {i + 1}", path, x, y, z, w, 1.4, yaw=yaw, bob=0.04, bob_period=3.4 + i * 0.3)
               for i, (path, x, y, z, yaw, w) in enumerate(screens)]
    objects += [obj("cylinder", "Plinth", 0, 0.14, 0.9, 1.5, 0.28, 1.5, color="#14151C", roughness=0.25, metallic=0.7),
                picture("Icon", "images/icons/app.png", 0, 0.92, 0.9, 1.25, 1.25, emission=0.8, frameWidth=0.03,
                        back="image", bob=0.05, bob_period=3.0)]
    objects += brand_props()
    length3d = end - start
    keys = [camera(0, -0.8, 1.1, 11.0, 0, 1.1, 0, 36), camera(length3d * 0.45, 0, 1.25, 9.6, 0, 1.15, 0, 38),
            camera(length3d, 0.6, 1.45, 8.6, 0.1, 1.15, 0, 40)]
    scene3d("title scene", start, end, objects, keys, entrance=fade(0.3), exit=fade(0.4, "easeIn"))
    add("shape", "title backing", shape="rectangle", x=0, y=0, width=W, height=380,
        fill=linear("#E60E0F12", "#000E0F12", 90), animation=anim(start, end, entrance=fade(0.3), exit=fade(0.4)))
    add("shape", "title floor backing", shape="rectangle", x=0, y=H - 300, width=W, height=300,
        fill=linear("#000E0F12", "#E60E0F12", 90), animation=anim(start, end, entrance=fade(0.3), exit=fade(0.4)))
    centred("title kicker", "INTRODUCING", 92, 30, start + 0.25, end, face=BODY_BOLD, fill=solid(PERI), words=False,
            entrance=move("slideDown", 0.5, 30))
    say("title", "Narration Foundry", (W - measure("Narration Foundry", HEAD, 132)) / 2,
        top_for("H", HEAD, 132, 190), HEAD, 132, TITLE_FILL, c["name"] - 0.15, end, exit=leave(),
        shadow=text_shadow(132), glow=glow(ACCENT, 24, 0.35), textAnimation=rise_words(0.45, 0.035, "character"))
    add("shape", "title rule", shape="rectangle", x=W / 2 - 230, y=278, width=460, height=4, cornerRadius=2,
        fill=BRAND, glow=glow(PERI, 10, 0.6), animation=anim(c["name"] + 0.4, end, entrance=wipe(), exit=leave()))
    centred("title tagline", "Text-to-speech with control over every word", 330, 44, c["what"] - 0.1, end, face=BODY,
            fill=solid("#C9CEDA"))
    labels = ["Runs on your PC", "No GPU needed", "No account"]
    widths = [chip_width(s, 28, True) for s in labels]
    x = (W - sum(widths) - 16 * (len(labels) - 1)) / 2
    for i, (label, w) in enumerate(zip(labels, widths)):
        chip(f"title chip {i}", label, x, 845, c["pc"] + i * 0.15, end, size=28, dot=[TEAL, GREEN, PERI][i],
             entrance=pop(0.35))
        x += w + 16
    sfx("swish-pop", c["pc"], 0.3, file="swish-pop-02")
    add("shape", "title flash", shape="rectangle", x=0, y=0, width=W, height=H, fill=solid(PERI),
        animation=anim(start, start + 0.45, keyframes=[{"time": 0, "opacity": 0.7, "easing": "easeOut"},
                                                       {"time": 0.45, "opacity": 0}]))
    return end


def regions(t):
    """Regions appearing on a sentence as the narration names them; then a statement turned into a question."""
    start = t
    voice = start + 0.5
    length, c, _ = narrate("03-regions", voice)
    demo_at = voice + length + 0.6
    first_end = demo_at - 0.25
    sample = "demo-regions"
    text = SAMPLES[sample]["text"]
    toks = tokens(sample)
    rows = [("demo-statement", "no regions", None), ("demo-question", None, region_of("demo-question", "rise"))]
    at = demo_at + 0.4
    plays = []
    for name, _, _ in rows:
        plays.append(at)
        at += wav_length(f"audio\\{name}.wav") + 0.6
    end = at + 0.4
    background("regions", start, first_end + 0.3, dim=0.3)
    background("regions", first_end - 0.1, end, 1.04, 1.0, dim=0.4)
    kicker("REGIONS", start + 0.2, end)

    # The designer: a sentence, its phonemes, and a region per thing named
    heading("regions head", "Select words. Make a region.", LEFT, 200, 84, c["select"] - 0.05, first_end, width=1660)
    panel("designer", LEFT, 290, 1660, 330, c["select"] - 0.2, first_end)
    size, cy = 62, 370
    words = sentence("regions", text, LEFT + 60, cy, size, c["select"] - 0.15, first_end)
    phonemes("regions", words, toks, cy + 58, 26, c["select"] + 0.2, first_end)
    lanes = [cy + 110, cy + 168, cy + 226]
    really = region_of(sample, "higher")
    x0, x1 = span(words, really["start"], really["end"])
    add("shape", "selection", shape="rectangle", x=x0, y=cy - size * 0.62, width=x1 - x0, height=size * 1.25,
        cornerRadius=6, fill=solid(SELECTION),
        animation=anim(c["select"] + 0.5, c["region"] + 0.1, entrance=wipe("wipeRight", 0.35), exit=fade(0.2)))
    tint("tint new", x0, x1, cy, size, "#7C8597", c["region"], c["pitch"], a=0.35, exit=fade(0.15))
    region_bar("bar new", x0, x1, lanes[0], "#7C8597", "new region", c["region"], c["pitch"], exit=fade(0.15))
    sfx("click", c["region"], 0.4, file="click-01")
    steps = [("higher", AMBER, f"pitch +{really['pitch']:g}", 0, "pitch"),
             ("slower", GREEN, "slower \u00B7 rate {rate:g}", 1, "slow"),
             ("pause", GREY, "pause after \u00B7 {pauseAfterMs:g} ms", 0, "pause"),
             ("rise", AMBER, "rise \u00B7 {contourSemitones:g} st", 0, "question")]
    for i, (label, colour, summary, lane, cue) in enumerate(steps):
        r = region_of(sample, label)
        x0, x1 = span(words, r["start"], r["end"])
        tint(f"tint {label}", x0, x1, cy, size, colour, c[cue], first_end, a=0.26)
        region_bar(f"bar {label}", x0, x1, lanes[lane], colour, summary.format(**r), c[cue], first_end)
        sfx("tick", c[cue], 0.3, file=f"tick-0{i + 1}")
    centred_chip("overlap", "Regions overlap  \u00B7  their effects add up", 700, c["overlap"] - 0.05, first_end,
                 size=30, color=PERI, entrance=pop(0.4))
    sfx("swish-pop", c["overlap"], 0.3, file="swish-pop-03")

    # Statement, or question: the same words, one with a rise on its last word, played and traced
    heading("question head", "Statement, or question?", LEFT, 200, 84, demo_at - 0.2, end, width=1660)
    for k, (name, note, r) in enumerate(rows):
        y0 = 300 + k * 300
        size, rcy = 58, y0 + 70
        text = SAMPLES[name]["text"]
        words = sentence(f"q{k}", text, LEFT + 10, rcy, size, demo_at + k * 0.2, end)
        if r:
            x0, x1 = span(words, r["start"], r["end"])
            tint(f"q{k} tint", x0, x1, rcy, size, AMBER, demo_at + 0.4, end, a=0.3)
            region_bar(f"q{k} bar", x0, x1, rcy + 62, AMBER, f"rise \u00B7 {r['contourSemitones']:g} st",
                       demo_at + 0.4, end)
        else:
            say(f"q{k} note", note, LEFT + 10, top_for("Hg", BODY, 26, rcy + 84), BODY, 26, MUTED, demo_at, end,
                entrance=fade(0.3), exit=leave())
        light_words(f"q{k}", words, rcy, size, plays[k], words_file(name)["words"], colour=AMBER if r else PERI)
        pitch_panel(f"q{k} pitch", name, 900, y0, 890, 240, demo_at + k * 0.2, end, plays[k],
                    colour=AMBER if r else PERI, seconds=2.0)
        demo(name, plays[k])
    return end


def names(t):
    """A sentence of British names read wrong, why (its phonemes, the guesses underlined), the fix, and the
    sentence read right."""
    start = t
    before = "demo-names-before"
    after = "demo-names-after"
    text = SAMPLES[before]["text"]
    play1 = start + 0.9
    l1 = wav_length(f"audio\\{before}.wav")
    voice = play1 + l1 + 0.6
    length, c, _ = narrate("04-names", voice)
    play2 = voice + length + 0.5
    l2 = wav_length(f"audio\\{after}.wav")
    end = play2 + l2 + 1.0
    background("names", start, end, dim=0.2)
    kicker("PRONUNCIATION", start + 0.2, end)

    panel("names designer", LEFT, 290, 1660, 330, start + 0.2, end)
    size, cy = 76, 380
    words = sentence("names", text, LEFT + 70, cy, size, start + 0.3, end)
    light_words("names before", words, cy, size, play1, words_file(before)["words"])
    demo(before, play1)
    say("names before label", "as the dictionary guesses it", LEFT + 70, top_for("Hg", BODY, 26, 580), BODY, 26,
        MUTED, start + 0.6, c["type"], entrance=fade(0.3), exit=leave())

    heading("names head", "See why it's wrong.", LEFT, 200, 84, c["wrong"] - 0.05, c["type"] - 0.1, width=1660)
    heading("names fix head", "Then fix it.", LEFT, 200, 84, c["type"], end, fill=BRAND, width=1660)
    toks_before, toks_after = tokens(before), tokens(after)
    spoken = [t_ for t_ in toks_before if any(ch.isalnum() for ch in t_["text"])]
    guessed = [i for i, t_ in enumerate(spoken) if t_["source"] == "guessed"]
    fixed = [i for i, t_ in enumerate(spoken) if t_["text"] in {"Cholmondeley", "Leominster"}]
    keep = [i for i in range(len(words)) if i not in fixed]
    phonemes("names", words, toks_before, cy + 70, 30, c["sounds"], end, only=keep)
    phonemes("names old", words, toks_before, cy + 70, 30, c["sounds"], c["type"] + 0.1, only=fixed)
    for i in guessed:
        w = words[i]
        add("shape", f"guess line {i}", shape="rectangle", x=w["x0"], y=cy + 44, width=w["x1"] - w["x0"], height=5,
            cornerRadius=2.5, fill=solid(RED), glow=glow(RED, 8, 0.6),
            animation=anim(c["guesses"] + 0.1 * guessed.index(i), c["type"], entrance=wipe("wipeRight", 0.3),
                           exit=leave()))
    chip("guessed", "guessed", words[guessed[0]]["x0"], 520, c["guesses"] + 0.2, c["type"], size=22, color=RED,
         dot=RED, entrance=pop(0.3))
    sfx("swish-pop", c["guesses"], 0.3, file="swish-pop-04")
    # The fix: a pronunciation region on each name, and its new phonemes
    for k, i in enumerate(fixed):
        w = words[i]
        r = region_of(after, text=w["text"].strip(".,"))
        at = c["type"] + k * 0.5
        tint(f"fix tint {i}", w["x0"] - 6, w["x1"] + 6, cy, size, TEAL, at, end, a=0.3)
        region_bar(f"fix bar {i}", w["x0"] - 6, w["x1"] + 6, 520, TEAL, f"/{r['pronunciation']}/", at, end)
        sfx("tick", at, 0.3, file=f"tick-0{k + 2}")
    phonemes("names new", words, toks_after, cy + 70, 30, c["type"] + 0.3, end, colour=TEAL, only=fixed,
             stagger=0.5)
    # The phoneme palette, the fix's symbols lit one by one
    symbols = ["i", "ɪ", "ɛ", "æ", "ʌ", "ɑ", "ɔ", "ʊ", "u", "ə", "ɜ", "A", "I", "O",
               "p", "t", "k", "m", "n", "ŋ", "l", "s", "ʃ", "ʧ", "ʤ", "θ", "ð", "ɹ"]
    lit = "ʧʌmli"
    panel("palette", LEFT, 660, 1660, 230, c["palette"] - 0.2, play2 - 0.1)
    say("palette label", "PHONEMES", LEFT + 30, top_for("H", BODY_BOLD, 18, 690), BODY_BOLD, 18, MUTED,
        c["palette"] - 0.1, play2 - 0.1, entrance=fade(0.3), exit=leave(), shadow=None)
    cw, gap = 104, 10
    for i, s in enumerate(symbols):
        col, row = i % 14, i // 14
        x, y = LEFT + 30 + col * (cw + gap), 715 + row * 82
        hit = lit.find(s)
        frames = None
        if hit >= 0:
            when = c["palette"] + 0.4 + hit * 0.22 - (c["palette"] - 0.1)
            frames = [{"time": 0, "scale": 1}, {"time": when, "scale": 1},
                      {"time": when + 0.12, "scale": 1.15, "easing": "easeOut"}, {"time": when + 0.3, "scale": 1}]
        group(f"phoneme key {s}", x, y, [
            make("shape", "back", shape="rectangle", x=0, y=0, width=cw, height=70, cornerRadius=10,
                 fill=solid("#2A2C31"), outline=outline("#3E414A", 1, "inside")),
            text_layer("symbol", s, (cw - measure(s, BODY, 34)) / 2, top_for("lˈʌ", BODY, 34, 35), BODY, 34, INK)],
            anim(c["palette"] - 0.1 + i * 0.012, play2 - 0.1, entrance=fade(0.25), exit=leave(), keyframes=frames))
        if hit >= 0:
            when = c["palette"] + 0.4 + hit * 0.22
            add("shape", f"phoneme lit {s}", shape="rectangle", x=x, y=y, width=cw, height=70, cornerRadius=10,
                fill=solid(alpha(TEAL, 0.45)), glow=glow(TEAL, 14, 0.7),
                animation=anim(when, play2 - 0.1, entrance=fade(0.1), exit=leave()))
            sfx("click", when, 0.3, file=f"click-0{hit % 4 + 1}")
    # Read right
    light_words("names after", words, cy, size, play2, words_file(after)["words"], colour=TEAL)
    demo(after, play2)
    centred_chip("names right", "\u2713  Chumley  \u00B7  Lemster", 760, play2 - 0.05, end, size=32, color=TEAL,
                 entrance=pop(0.4))
    return end


def reading(t):
    start = t
    voice = start + 0.5
    length, c, _ = narrate("05-reading", voice)
    end = voice + length + 0.6
    background("reading", start, end, dim=0.2)
    kicker("HUMAN READING", start + 0.2, end)
    heading("reading head 1", "Or just", LEFT, 290, 110, c["show"] - 0.05, end, width=700)
    heading("reading head 2", "show it.", LEFT, 420, 110, c["show"] + 0.4, end, fill=BRAND, width=700)
    shot("recorder", "images\\shots\\recorder.png", 1340, 470, 860, 650, c["record"] - 0.1, end, tilt_y=-12,
         keyframes=[{"time": 0, "scale": 0.97}, {"time": end - c["record"], "scale": 1.02}])
    sfx("whoosh-in", c["record"] - 0.1, 0.3)
    for i, (label, cue, colour) in enumerate([("Follows your timing", "timing", GREEN),
                                              ("Follows your melody", "melody", "#3FD3C4")]):
        chip(f"reading {cue}", f"\u2713  {label}", LEFT, 540 + i * 88, c[cue] - 0.05, end, size=30, color=colour,
             entrance=move("slideRight", 0.4, 40))
        sfx("tick", c[cue], 0.3, file=f"tick-0{i + 6}")
    chip("reading regions", "Regions still apply on top", LEFT, 716, c["melody"] + 0.6, end, size=26,
         color=MUTED, entrance=fade(0.4))
    return end


ENGINES = [("Kokoro", "Every control \u00B7 exact timing \u00B7 CPU", PERI),
           ("Qwen3-TTS", "Natural delivery \u00B7 takes \u00B7 your own voices", TEAL)]


def qwen(t):
    start = t
    voice = start + 0.5
    length, c, _ = narrate("06-qwen", voice)
    play1 = voice + length + 0.5
    l1, layer1 = demo("demo-qwen", play1)
    voice2 = play1 + l1 + 0.5
    length2, c2, _ = narrate("06-design", voice2)
    play2 = voice2 + length2 + 0.5
    l2 = wav_length("audio\\demo-designed.wav")
    end = play2 + l2 + 0.9
    background("qwen", start, end, dim=0.3)
    kicker("TWO ENGINES", start + 0.2, end)

    # Two engines
    cards_end = play1 - 0.15
    heading("qwen head", "Want it more human?", LEFT, 210, 84, c["human"] - 0.05, voice2 - 0.15, width=1660)
    for i, (name, about, colour) in enumerate(ENGINES):
        bw, bh = 760, 220
        x = LEFT + i * (bw + 140)
        at = c["human"] + 0.6 if i == 0 else c["qwen"]
        frames = None
        if i == 0:
            frames = [{"time": 0, "opacity": 1}, {"time": c["natural"] - at, "opacity": 1},
                      {"time": c["natural"] - at + 0.5, "opacity": 0.45}]
        group(f"engine {name}", x, 340, [
            make("shape", "back", shape="rectangle", x=0, y=0, width=bw, height=bh, cornerRadius=26, **panel_props()),
            make("shape", "edge", shape="rectangle", x=0, y=0, width=8, height=bh, cornerRadius=4, fill=solid(colour)),
            text_layer("name", name, 48, top_for("H", HEAD, 64, 80), HEAD, 64, colour),
            text_layer("about", about, 48, top_for("Hg", BODY, 30, 160), BODY, 30, "#C9CEDA")],
            anim(at, cards_end, entrance=pop(0.45), exit=leave(), keyframes=frames),
            glow=glow(colour, 24, 0.35 if i else 0.15))
        sfx("swish-pop", at, 0.3, file=f"swish-pop-0{i + 1}")
    # Aiden, Qwen's built-in voice
    centred_chip("aiden", "Qwen \u00B7 Aiden", 330, play1 - 0.1, voice2 - 0.15, size=30, dot=TEAL, entrance=pop(0.35))
    karaoke("aiden words", layer1, 500, play1 - 0.05, voice2 - 0.15, size=64)
    wave_strip("aiden", "demo-qwen", 360, 640, 1200, 150, play1, voice2 - 0.15, sweep=l1)

    # A voice designed from a description
    heading("design head", "Describe a voice.", LEFT, 210, 84, voice2, end, width=1660)
    description = next(v for v in PROJECT["voices"] if v["name"] == "Storyteller")
    panel("design box", LEFT, 290, 1660, 150, c2["describe"] - 0.1, end, entrance=move("slideUp", 0.4, 30))
    say("design label", "VOICE DESCRIPTION", LEFT + 40, top_for("H", BODY_BOLD, 18, 318), BODY_BOLD, 18, MUTED,
        c2["describe"], end, entrance=fade(0.3), exit=leave(), shadow=None)
    say("design text", f"\u201c{description['description']}\u201d", LEFT + 40, cap_top(BODY, 40, 382), BODY, 40, INK,
        c2["describe"] + 0.2, end, exit=leave(), shadow=None,
        textAnimation={"unit": "character", "order": "forward", "seed": 1,
                       "entrance": {"kind": "fade", "duration": 0.05, "stagger": 0.022, "easing": "linear"}})
    for k in range(10):
        sfx("tick", c2["describe"] + 0.25 + k * 0.17, 0.12, file=f"tick-0{k % 8 + 1}")
    centred_chip("designed", f"qwen-design \u00B7 {description['name']}", 520, c2["makes"] - 0.05, end, size=30,
                 dot=TEAL, color=TEAL, entrance=pop(0.4))
    sfx("chime", c2["makes"], 0.3)
    _, layer2 = demo("demo-designed", play2)
    karaoke("designed words", layer2, 690, play2 - 0.05, end, size=54)
    wave_strip("designed", "demo-designed", 360, 790, 1200, 120, play2, end, sweep=l2, opacity=0.85)
    return end


def video(t):
    """The narration's own words on a timeline, its cues dropping markers, the subtitles, and the cuts moving
    when the script changes."""
    start = t
    voice = start + 0.5
    length, c, _ = narrate("07-video", voice)
    end = voice + length + 0.6
    background("video", start, end, dim=0.45)
    kicker("MADE FOR VIDEO", start + 0.2, end)
    centred("video head", "Made for video.", 175, 84, c["video"] - 0.05, end)

    data = words_file("07-video")
    span_s = 7.2
    wx, ww = 230, 1460
    wpx = ww / span_s
    shown = [w for w in data["words"] if w["start"] < span_s]
    cues = sorted((v, k) for k, v in data["cues"].items() if v < span_s)
    lanes_at = c["words"] - 0.1
    for name, y, h in [("words", 290, 130), ("markers", 456, 64), ("cuts", 556, 104)]:
        add("shape", f"lane {name}", shape="rectangle", x=wx, y=y, width=ww, height=h, cornerRadius=10,
            fill=solid("#B014151A"), outline=outline("#3E414A", 1, "inside"),
            animation=anim(lanes_at, end, entrance=wipe("wipeRight", 0.4), exit=leave()))
        say(f"lane label {name}", name, wx - 20 - measure(name, BODY_BOLD, 22), top_for("Hg", BODY_BOLD, 22, y + h / 2),
            BODY_BOLD, 22, MUTED, lanes_at, end, entrance=fade(0.3), exit=leave())
    say("words file", "07-video.words.json", wx, top_for("Hg", MONO, 20, 272), MONO, 20, MUTED, lanes_at, end,
        entrance=fade(0.3), exit=leave())
    # The script changes: everything after its first sentence moves along, as if words were added
    change_at = c["change"] + 0.2
    first_end = data["words"][4]["end"]       # "too."
    shift = 110

    def moves(at, x_seconds):
        if x_seconds <= first_end:
            return None
        return [{"time": 0, "offsetX": 0}, {"time": max(0.01, change_at - at), "offsetX": 0},
                {"time": change_at - at + 0.6, "offsetX": shift, "easing": "easeInOut"}]

    for i, w in enumerate(shown):
        at = c["words"] + i * 0.035
        cued = any(abs(w["start"] - v) < 0.06 for v, _ in cues)
        say(f"tl word {i}", w["text"], wx + w["start"] * wpx + 4, top_for("Hg", BODY_BOLD, 24, 330 + (i % 2) * 44),
            BODY_BOLD, 24, GOLD if cued else "#D9DCE5", at, end, entrance=fade(0.25), exit=leave(),
            keyframes=moves(at, w["start"]))
    for k, (v, name) in enumerate(cues):
        x = wx + v * wpx
        drop = c["cue"] + 0.3 + k * 0.2
        add("shape", f"cue line {name}", shape="rectangle", x=x - 1.5, y=290, width=3, height=370, fill=solid(GOLD),
            glow=glow(GOLD, 8, 0.7), animation=anim(drop, end, entrance=wipe("wipeDown", 0.3), exit=leave(),
                                                    keyframes=moves(drop, v)))
        chip(f"cue {name}", f"\u25BC {name}", x - 6, 462, drop + 0.15, end, size=22, color=GOLD, entrance=pop(0.3),
             keyframes=moves(drop + 0.15, v))
        sfx("tick", drop + 0.15, 0.25, file=f"tick-0{k % 8 + 1}")
    # The cuts: a shot per cue, cut where the cue is
    edges = [v for v, _ in cues] + [span_s]
    scenes = ["hook", "regions", "names", "reading", "qwen", "mcp"]
    for k in range(len(edges) - 1):
        x0, x1 = wx + edges[k] * wpx, wx + edges[k + 1] * wpx
        at = c["cuts"] + k * 0.12
        add("image", f"cut {k}", sourcePath=art(scenes[k % len(scenes)]), x=round(x0 + 3, 1), y=559,
            width=round(x1 - x0 - 6, 1), height=98, stretch="uniformToFill", cornerRadius=6,
            animation=anim(at, end, entrance=fade(0.3), exit=leave(), keyframes=moves(at, edges[k])))
    chip("moved", "script changed \u2192 cues re-timed", wx + first_end * wpx + 6, 686, change_at + 0.3, end, size=24,
         color=GOLD, entrance=pop(0.35))
    sfx("swish-pop", change_at, 0.3, file="swish-pop-02")
    # The subtitles
    srt = (HERE / "audio" / "07-video.srt").read_text(encoding="utf-8").strip().split("\n\n")[:2]
    snippet = "\n".join("\n".join(block.splitlines()[:3]) + "\n" for block in srt).rstrip()
    group("srt", 1030, 690, [
        make("shape", "back", shape="rectangle", x=0, y=0, width=660, height=230, cornerRadius=16, **panel_props()),
        text_layer("name", "07-video.srt", 24, top_for("Hg", MONO, 18, 26), MONO, 18, MUTED),
        text_layer("text", snippet, 24, 50, MONO, 20, "#D9DCE5", lineSpacing=1.1)],
        anim(c["subs"] - 0.05, end, entrance=move("slideUp", 0.4, 30), exit=leave()))
    return end


def mcp(t):
    start = t
    voice = start + 0.5
    length, c, _ = narrate("08-mcp", voice)
    end = voice + length + 0.6
    background("mcp", start, end, dim=0.2)
    kicker("CLAUDE CODE \u00B7 MCP", start + 0.2, end)
    first_end = c["claude"] - 0.15
    heading("mcp head", "An MCP server, built in.", LEFT, 250, 92, voice, first_end, width=1660)
    y = 590
    for name, x, icon in [("Claude Code", 430, None), ("Narration Foundry", 1490, "images\\icons\\app.png")]:
        bw, bh = 440, 200
        kids = [make("shape", f"{name} box", shape="rectangle", x=0, y=0, width=bw, height=bh, cornerRadius=28,
                     **panel_props())]
        if icon:
            kids.append(make("image", f"{name} icon", sourcePath=icon, x=(bw - 96) / 2, y=22, width=96, height=96,
                             stretch="uniform"))
        else:
            kids.append(text_layer(f"{name} glyph", ">_", (bw - measure(">_", MONO, 64)) / 2,
                                   top_for("Hg", MONO, 64, 70), MONO, 64, "#E8875A"))
        kids.append(text_layer(f"{name} label", name, (bw - measure(name, BODY_BOLD, 34)) / 2,
                               top_for("Hg", BODY_BOLD, 34, 160), BODY_BOLD, 34, INK))
        group(f"{name} card", x - bw / 2, y - bh / 2, kids,
              anim(c["mcp"] + (0.2 if icon else 0.5), first_end, entrance=pop(0.45), exit=leave()),
              glow=glow(ACCENT if icon else "#E8875A", 24, 0.35))
    beam_at = c["mcp"] + 0.9
    add("shape", "beam", shape="rectangle", x=650, y=y - 3, width=620, height=6, cornerRadius=3, fill=BRAND,
        glow=glow(PERI, 14, 0.8), animation=anim(beam_at, first_end, entrance=wipe("wipeLeft", 0.5), exit=leave()))
    add("particles", "beam sparks", emitterX=1270, emitterY=y, rate=60, lifetime=0.9, lifetimeVariance=0.1, speed=680,
        speedVariance=0.1, direction=180, spread=3, gravity=0, drag=0, sizeStart=5, sizeEnd=2, colorStart="#FFFFFF",
        colorEnd=PERI, sprite="circle", softness=0.5, blendMode="add", width=W, height=H, x=0, y=0,
        animation=anim(beam_at + 0.3, first_end, exit=leave()))
    chip("mcp tag", "MCP", W / 2 - chip_width("MCP", 30) / 2, y - 100, beam_at + 0.3, first_end, size=30, color=PERI,
         entrance=pop(0.4))
    sfx("link", beam_at + 0.3, 0.35)

    heading("claude head", "Claude Code does the legwork.", LEFT, 230, 80, c["claude"] - 0.05, end, width=1000)
    shot("mcp dialog", "images\\shots\\mcp.png", 1460, 560, 520, 700, c["claude"] + 0.1, end, tilt_y=-14,
         entrance=move("slideLeft", 0.6, 160))
    sfx("whoosh-in", c["claude"] + 0.1, 0.3)
    steps = [("\u2713  Writes your narration", c["claude"] + 0.4), ("\u2713  Checks how every word is said", c["check"]),
             ("\u2713  Times your video to it", c["time"])]
    for i, (label, at) in enumerate(steps):
        chip(f"mcp step {i + 1}", label, LEFT, 340 + i * 86, at - 0.05, end, size=30,
             entrance=move("slideRight", 0.4, 40))
        sfx("tick", at, 0.3, file=f"tick-0{i + 3}")
    tools = "add_sample \u00B7 render_sample \u00B7 phonemize \u00B7 find_word_times"
    say("mcp tools", tools, LEFT, top_for("Hg", MONO, 22, 620), MONO, 22, MUTED, c["time"] + 0.3, end,
        entrance=fade(0.4), exit=leave())
    chip("subscription", "\u2713  Uses your Claude subscription \u2014 no API key", LEFT, 690, c["sub"] - 0.05, end,
         size=28, color=PERI, entrance=pop(0.45))
    sfx("chime", c["sub"] + 0.1, 0.35)
    return end


def meta(t):
    start = t
    voice = start + 0.4
    length, c, _ = narrate("09-meta", voice, caption=False)
    end = voice + length + 0.8
    background("hook", start, end, 1.0, 1.06, 0, shade=0.85, dim=0.2)
    centred("meta fact", "IN FACT", 250, 34, c["fact"], end, face=BODY_BOLD, fill=solid(PERI), words=False,
            entrance=fade(0.4))
    centred("meta every", "Every word of narration in this video", 370, 88, c["every"] - 0.05, end)
    centred("meta made", "was spoken by Narration Foundry.", 490, 88, c["spoken"] - 0.05, end, fill=BRAND)
    # The project's samples, scrolling past
    voices = {"am_michael": "Michael", "af_heart": "Heart", "bf_emma": "Emma", "qwen:aiden": "Aiden"}
    for v in PROJECT.get("voices", []):
        voices[f"qwen-design:{v['id']}"] = v["name"]
    labels = [f"{s['name']} \u00B7 {voices.get(s.get('voice') or PROJECT['defaultVoice'], '?')}"
              for s in PROJECT["samples"]]
    x, kids = 0, []
    for i, name in enumerate(labels + labels):
        w = chip_width(name, 28, True)
        kids += [make("shape", f"sample {i} back", shape="rectangle", x=x, y=0, width=w, height=52, cornerRadius=26,
                      **panel_props()),
                 make("shape", f"sample {i} dot", shape="ellipse", x=x + 21, y=20, width=12, height=12,
                      fill=solid(PERI), glow=glow(PERI, 6, 0.6)),
                 text_layer(f"sample {i}", name, x + 42, cap_top(BODY_BOLD, 28, 26), BODY_BOLD, 28, INK)]
        x += w + 16
    group("sample ticker", 80, 650, kids, anim(c["every"] + 0.3, end, entrance=fade(0.5), exit=leave(), keyframes=[
        {"time": 0, "offsetX": 0, "easing": "linear"}, {"time": end - c["every"], "offsetX": -1100, "easing": "linear"}]))
    chip("meta project", "narration.ttsproj", (W - chip_width("narration.ttsproj", 30, True)) / 2, 770,
         c["spoken"] + 0.5, end, size=30, color=MUTED, icon="images\\icons\\app.png", entrance=pop(0.4))
    credits = "Music: Music Foundry  \u00B7  Sound effects: SoundFX Foundry  \u00B7  Video: Promo Foundry"
    centred("meta credits", credits, 900, 26, c["spoken"] + 1.0, end, face=BODY, fill=solid(MUTED), words=False,
            entrance=fade(0.5))
    return end


def outro(t):
    start = t
    voice = start + 0.9
    length, c, _ = narrate("10-outro", voice, caption=False)
    end = voice + length + 3.2
    objects = [obj("cylinder", "Plinth", 0, 0.3, 0, 1.9, 0.6, 1.9, color="#14151C", roughness=0.25, metallic=0.75),
               picture("Icon", "images/icons/app.png", 0, 1.45, 0, 1.6, 1.6, emission=0.8, frameWidth=0.03,
                       back="image", bob=0.05, bob_period=3.0, spinSpeed=0)]
    objects += brand_props()[:2]   # the orbs; the beads would sit behind the store chips
    length3d = end - start
    keys = [camera(0, 0, 2.6, 11.5, 0, 1.2, 0, 36), camera(length3d, 0, 1.7, 8.6, 0, 1.25, 0, 40, easing="easeOut")]
    scene3d("end scene", start, end, objects, keys, entrance=fade(0.5))
    add("shape", "end backing", shape="rectangle", x=0, y=0, width=W, height=340,
        fill=linear("#E60E0F12", "#000E0F12", 90), animation=anim(start, end, entrance=fade(0.4)))
    add("shape", "end floor backing", shape="rectangle", x=0, y=H - 330, width=W, height=330,
        fill=linear("#000E0F12", "#F00E0F12", 90), animation=anim(start, end, entrance=fade(0.4)))
    say("end title", "Narration Foundry", (W - measure("Narration Foundry", HEAD, 132)) / 2,
        top_for("H", HEAD, 132, 150), HEAD, 132, TITLE_FILL, c["name"] - 0.1, end, exit=fade(0.6),
        shadow=text_shadow(132), glow=glow(ACCENT, 24, 0.35), textAnimation=rise_words(0.45, 0.035, "character"))
    add("shape", "end rule", shape="rectangle", x=W / 2 - 230, y=238, width=460, height=4, cornerRadius=2, fill=BRAND,
        glow=glow(PERI, 10, 0.6), animation=anim(c["name"] + 0.4, end, entrance=wipe(), exit=fade(0.6)))
    centred("end tagline", "Say it how you mean it.", 290, 52, c["say"] - 0.1, end, face=BODY, fill=solid("#E4E6F2"),
            exit=fade(0.6))
    stores = ["itch.io", "Microsoft Store"]
    widths = [chip_width(s, 36) for s in stores]
    x = (W - sum(widths) - 24) / 2
    for s, w in zip(stores, widths):
        chip(f"store {s}", s, x, 860, c["get"] + 0.1, end, size=36, color=INK, entrance=move("slideUp", 0.45, 40),
             exit=fade(0.6))
        x += w + 24
    url = "whitelightrising.com/products/narration-foundry"
    centred("end url", url, 985, 30, c["get"] + 0.5, end, face=BODY, fill=solid(MUTED), words=False,
            entrance=fade(0.5), exit=fade(0.6))
    return end


# ==============================================================================================
# The whole thing
# ==============================================================================================
# Chapter names; None continues the previous chapter (YouTube needs every chapter to be at least 10 s)
SECTIONS = [("hook", "Introducing Narration Foundry"), ("title", None), ("regions", "Regions"),
            ("names", "Pronunciation"), ("reading", None), ("qwen", "Two engines and your own voices"),
            ("video", "Made for video"), ("mcp", "Claude Code and MCP"), ("meta", None), ("outro", None)]
CUT_STYLE = {"title": None, "regions": "crossZoom", "names": "whipLeft", "reading": "whipLeft", "qwen": "glitch",
             "video": "crossZoom", "mcp": "whipLeft", "meta": "dip", "outro": "lightLeak"}

MUSIC = "music\\score.wav"
MUSIC_VOLUME = 0.3


def build():
    global layers, overlays, captions, counter, chapters, demos, voice_layers
    layers, overlays, captions, counter, chapters, demos, voice_layers = [], [], [], 0, [], [], []
    parts_ = {"hook": hook, "title": title, "regions": regions, "names": names, "reading": reading, "qwen": qwen,
              "video": video, "mcp": mcp, "meta": meta, "outro": outro}
    sections = {}
    t = 0.0
    for key, chapter in SECTIONS:
        sections[key] = round(t, 3)
        if chapter:
            chapters.append({"name": chapter, "time": round(t, 2)})
        kind = CUT_STYLE.get(key)
        if kind:
            transition(kind, t, 0.7, color="#C8D2FF" if kind == "lightLeak" else "#FFFFFF",
                       sound="whoosh-in" if kind not in ("dip",) else None, volume=0.35)
        t = parts_[key](t)
    total = round(t, 2)

    # Watermark between the title and the outro
    add("image", "watermark icon", sourcePath="images\\icons\\app.png", x=W - 300, y=40, width=34, height=34,
        stretch="uniform", opacity=0.8, animation=anim(sections["regions"] + 0.5, sections["outro"] - 0.3,
                                                       entrance=fade(0.6), exit=fade(0.3)))
    say("watermark", "Narration Foundry", W - 256, top_for("Hg", BODY_BOLD, 22, 57), BODY_BOLD, 22, MUTED,
        sections["regions"] + 0.5, sections["outro"] - 0.3, entrance=fade(0.6), exit=fade(0.3), opacity=0.8)

    # The score, ducked under the narration by Promo Foundry
    if (HERE / MUSIC.replace("\\", "/")).exists():
        beat_map = HERE / "music" / "score.beats.json"
        add("audio", "score", sourcePath=MUSIC, volume=MUSIC_VOLUME, role="music", fadeIn=0.0, fadeOut=0.0,
            ducking={"isEnabled": True, "under": "voice", "amount": -12, "attack": 0.2, "release": 0.6},
            beatMapPath="music\\score.beats.json" if beat_map.exists() else "",
            animation=anim(0, total))
    else:
        print("music/score.wav not found: no score yet (python workflows/make_music.py)")

    (HERE / "timeline.json").write_text(json.dumps({
        "total": total, "sections": sections, "speech": voice_layers, "hook_voice": round(hook_voice, 3),
        "demos": demos, "chapters": chapters}, indent=1), encoding="utf-8")

    finish = {"exposure": 0, "contrast": 0.06, "saturation": 0.04, "temperature": 0, "tint": 0, "lift": 0,
              "gamma": 1, "gain": 1, "lutPath": "", "lutAmount": 1, "bloom": 0.18, "bloomThreshold": 0.72,
              "bloomRadius": 22, "chromaticAberration": 0.0, "vignette": 0.28, "vignetteSoftness": 0.6,
              "grain": 0.02, "grainSize": 1.4, "grainAnimated": True, "seed": 7}
    project = {
        "name": "Narration Foundry promo",
        "formatVersion": 1,
        "compositions": [{
            "type": "movie", "duration": total, "frameRate": FPS, "id": "nfpromo", "name": "Narration Foundry promo",
            "width": W, "height": H, "background": CANVAS,
            "loudness": {"target": "youtube", "integrated": -14, "truePeak": -1.5},
            "motionBlur": {"isEnabled": MOTION_BLUR, "samples": 8, "shutter": 180},
            "chapters": chapters,
            "thumbnail": {"isEnabled": True, "time": round(sections["regions"] - 0.6, 2), "compositionId": ""},
            "finish": finish,
            "layers": list(reversed(layers + captions + overlays)),
        }],
    }
    path = HERE / "narration-foundry-promo.promoproj"
    path.write_text(json.dumps(project, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"{path.name}: {len(layers) + len(captions) + len(overlays)} layers, {total:.1f} s")
    for key, at in sections.items():
        print(f"  {at:7.2f}  {key}")


if __name__ == "__main__":
    build()
