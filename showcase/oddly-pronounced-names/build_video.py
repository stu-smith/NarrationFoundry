"""Builds the Promo Foundry project for the video, styled as an artist's travel journal: pen and
watercolour sketches, taped-in cards, corrections in red ink.

Timings come from the Narration Foundry renders (narration.ttsproj -> audio/*.wav): for each entry,
the time the naive pronunciation starts and the time the real one starts. Re-render the
narration and update ENTRIES if the script changes.

Usage: python build_video.py   (writes oddly-pronounced-names.promoproj, with art from images/)
Then open the project in Promo Foundry (or via its MCP server) and export the movie.
"""
import json
import pathlib

from PIL import ImageFont

HERE = pathlib.Path(__file__).parent
W, H = 1920, 1080

FONTS = {  # family -> file, for measuring text
    ("Segoe UI Symbol", 400): "seguisym.ttf",
    ("Perpetua", 400): "PER_____.TTF",
    ("Perpetua", 700): "PERB____.TTF",
    ("Perpetua Titling MT", 700): "PERTIBD.TTF",
    ("Segoe Print", 400): "segoepr.ttf",
    ("Segoe Print", 700): "segoeprb.ttf",
}

# name, image, chip, naive respelling, real respelling, wav length,
# then start and end of the as-spelled name, and start and end of the real one (end of "Castle" for Belvoir)
ENTRIES = [
    (10, "Leominster", "leominster", "MARKET TOWN  ·  HEREFORDSHIRE", "lee-oh-MIN-ster", "LEM-ster", 7.95, 1.225, 2.075, 6.5, 7.7),
    (9, "Beauchamp", "beauchamp", "SURNAME  ·  NORMAN ORIGIN", "BOH-champ", "BEE-chum", 7.8, 1.325, 1.925, 6.425, 7.6),
    (8, "Mousehole", "mousehole", "FISHING VILLAGE  ·  CORNWALL", "MOUSE-hole", "MOW-zul", 8.3, 1.2, 1.8, 6.95, 8.075),
    (7, "Menzies", "menzies", "SCOTTISH CLAN NAME", "MEN-zeez", "MING-iss", 9.98, 1.45, 2.125, 8.625, 9.75),
    (6, "Belvoir", "belvoir", "CASTLE & VALE  ·  LEICESTERSHIRE", "bel-VWAH", "BEE-ver", 9.57, 1.35, 1.85, 8.075, 9.375),
    (5, "Marjoribanks", "marjoribanks", "SURNAME  ·  SCOTTISH ARISTOCRACY", "MAR-jor-ee-banks", "MARCH-banks", 10.32, 1.4, 2.375, 8.625, 10.1),
    (4, "Happisburgh", "happisburgh", "VILLAGE  ·  NORFOLK COAST", "HAP-iz-burg", "HAZE-bruh", 11.33, 1.35, 2.45, 9.85, 11.075),
    (3, "Cholmondeley", "cholmondeley", "SURNAME  ·  CHESHIRE", "CHOL-mon-duh-lee", "CHUM-lee", 10.92, 1.225, 1.975, 9.6, 10.7),
    (2, "Woolfardisworthy", "woolfardisworthy", "TWO VILLAGES  ·  DEVON", "wool-FAR-dis-wur-thee", "WOOL-zer-ee", 10.05, 1.275, 2.25, 8.6, 9.825),
    (1, "Featherstonehaugh", "featherstonehaugh", "SURNAME  ·  17 LETTERS, 2 SYLLABLES", "FEATHER-stone-haw", "FAN-shaw", 8.8, 1.725, 2.475, 7.225, 8.6),
]
# Entries narrated as several samples (e.g. so one sentence can follow a recording), played back to back:
# image -> (sample, wav length) for each part. The entry's wav length and timings above span all the parts.
SPLIT = {
    "happisburgh": [("04-happisburgh-a", 3.2), ("04-happisburgh-b", 4.85), ("04-happisburgh-c", 3.28)],
}
INTRO_WAV, OUTRO_WAV = 10.05, 17.58

SUBTITLE = "Surnames and place names that sound NOTHING like they look"
BRAND = "10 BRITISH NAMES YOU'RE SAYING WRONG"
TOOLS = [
    ("Narration Foundry", "Text-to-speech you can direct, word by word",
     ["Every word of narration in this video", "Custom pronunciations for every name",
      "Pitch, pauses, emphasis and pace"]),
    ("Promo Foundry", "Layered, animated promo images and videos",
     ["Every title, card and animation here", "Ken Burns pans, pops, wipes and glows",
      "Narration, music and effects mixed in"]),
]
# Real Promo Foundry examples pinned up beside its card: image, then x, y, width, height and tilt
WALL = [
    ("promo-sale-banner", 1060, 200, 400, 225, -2),
    ("promo-thumbnail", 1075, 462, 400, 225, 1.5),
    ("promo-game-capsule", 1055, 724, 400, 229, -1),
    ("promo-podcast-story", 1555, 205, 250, 444, 2),
    ("promo-quote-card", 1545, 690, 250, 250, -1.5),
]
CREDITS = [
    ("Narration", "Narration Foundry  ·  Kokoro-82M"),
    ("Video", "Promo Foundry"),
    ("Artwork", "ComfyUI  ·  Qwen Image 2.1"),
    ("Music & sound effects", "SoundFX Foundry"),
]

layers = []  # bottom-most first while building; reversed on save (file is top-most first)
counter = 0


def font(family, weight, size):
    return ImageFont.truetype(f"C:/Windows/Fonts/{FONTS[(family, weight)]}", size)


def measure(text, family, weight, size):
    left, _, right, _ = font(family, weight, size).getbbox(text)
    return right - left


def x_middle(family, weight, size):
    """How far below a text layer's top the middle of its lower-case letters sits (where a strike goes)."""
    _, top, _, bottom = font(family, weight, size).getbbox("x")
    return (top + bottom) / 2


def top_for(value, face, size, centre_y):
    """The y that puts a text layer's ink, vertically, on centre_y."""
    _, top, _, bottom = font(*face, size).getbbox(value)
    return centre_y - (top + bottom) / 2


def left_for(value, face, size, centre_x):
    """The x that puts a text layer's ink, horizontally, on centre_x."""
    left, _, right, _ = font(*face, size).getbbox(value)
    return centre_x - (left + right) / 2


def fit(value, face, size, width):
    """The size, at most the given one, at which the text is no wider than width."""
    return min(size, int(size * width / measure(value, *face, size)))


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


def add(kind, name, **props):
    global counter
    counter += 1
    layer = {"type": kind, "id": f"{kind}{counter}", "name": name}
    layer.update(props)
    layers.append(layer)
    return layer


def audio(name, path, start, length, volume=1.0, **extra):
    return add("audio", name, sourcePath=path, volume=volume, animation=anim(start, start + length), **extra)


def text(name, value, x, y, start, end, family="Segoe UI", weight=700, size=48, color="#FFFFFF", **extra):
    props = dict(text=value, fontFamily=family, fontWeight=weight, fontSize=size, x=x, y=y,
                 fill={"kind": "solid", "color": color})
    props.update(extra)
    props.setdefault("animation", anim(start, end))
    return add("text", name, **props)


def rect(name, x, y, width, height, start, end, **props):
    props.setdefault("animation", anim(start, end))
    return add("shape", name, shape="rectangle", x=x, y=y, width=width, height=height, **props)


def solid(color):
    return {"kind": "solid", "color": color}


def gradient(color, color2, angle=90):
    return {"kind": "linearGradient", "color": color, "color2": color2, "angle": angle}


def outline(color, thickness, position="inside"):
    return {"isEnabled": True, "color": color, "thickness": thickness, "position": position}


def shadow(distance=6, blur=14, opacity=0.75, color="#000000", angle=315):
    return {"isEnabled": True, "color": color, "opacity": opacity, "angle": angle, "distance": distance,
            "blurRadius": blur}


def fade_in(duration=0.4):
    return {"kind": "fade", "duration": duration, "easing": "easeOut"}


def fade_out(duration=0.35):
    return {"kind": "fade", "duration": duration, "easing": "easeIn"}


def ken_burns(image_path, name, start, end, zoom_from, zoom_to, drift, mirrored):
    length = end - start
    add("image", name, sourcePath=image_path, x=0, y=0, width=W, height=H,
        stretch="uniformToFill", scaleX=-1 if mirrored else 1,
        animation=anim(start, end, entrance=fade_in(0.5), keyframes=[
            {"time": 0, "scale": zoom_from, "easing": "linear"},
            {"time": length, "scale": zoom_to, "offsetX": drift, "easing": "linear"}]))


# ==============================================================================================
# The look: an artist's travel journal, with taped-in cards and corrections in red ink
# ==============================================================================================
JOURNAL = "#F6F0E2"
CARD_PAPER = "#FBF7EE"
SEPIA, PENCIL = "#2E241B", "#7A6A58"
INDIGO, INDIGO_INK = "#3E5C8A", "#1F2A44"
MADDER = "#B4413A"
SAP_GREEN = "#2F5E2A"
TAPE = "#A6E6D9B0"
BOOK, BOOK_BOLD = ("Perpetua", 400), ("Perpetua", 700)
TITLING = ("Perpetua Titling MT", 700)
HAND, HAND_BOLD = ("Segoe Print", 400), ("Segoe Print", 700)


def say(name, value, x, y, start, end, face, size, color=SEPIA, **extra):
    family, weight = face
    return text(name, value, x, y, start, end, family=family, weight=weight, size=size, color=color, **extra)


def centred(value, face, size):
    return (W - measure(value, *face, size)) / 2


def laid_down():
    """A card dropped lightly onto the page."""
    return {"kind": "slideDown", "duration": 0.45, "easing": "easeOut", "fade": True, "distance": 30}


def written(duration=0.8):
    """Written on by hand, left to right."""
    return {"kind": "wipeRight", "duration": duration, "easing": "linear"}


def bleed(duration=0.6):
    """A wash spreading into damp paper."""
    return {"kind": "blur", "duration": duration, "easing": "easeOut"}


class Journal:
    title = "Top Ten Oddly Pronounced Names"
    canvas = JOURNAL
    card_accents = (INDIGO, MADDER)
    mirrored = set()  # scenes whose subject would otherwise sit under the text panel

    def image(self, scene):
        return f"images\\{scene}.jpg"

    def wash(self, name, cx, cy, width, height, color, opacity, start, end, out, blur=16):
        """A soft watercolour blot: a broad pale wash, with pigment pooling off-centre where it dried."""
        for part, (dx, dy, scale, strength, softness, angle) in enumerate(
                [(0, 0, 1.0, 0.75, 1.6, -4), (width * 0.08, height * 0.06, 0.72, 0.55, 1.0, 7)]):
            w, h = width * scale, height * scale
            add("shape", name if part == 0 else f"{name} pool", shape="ellipse", x=cx + dx - w / 2,
                y=cy + dy - h / 2, width=w, height=h, rotation=angle, fill=solid(color), opacity=opacity * strength,
                blur={"isEnabled": True, "radius": blur * softness},
                animation=anim(start, end, entrance=bleed(), exit=out))

    def paint(self, name, image, cx, cy, width, height, opacity, rotation, start, end, out):
        """A painted watercolour wash (see workflows/generate_washes.py), centred on cx, cy."""
        add("image", name, sourcePath=f"images\\{image}.png", x=cx - width / 2, y=cy - height / 2, width=width,
            height=height, stretch="fill", rotation=rotation, opacity=opacity,
            animation=anim(start, end, entrance=bleed(), exit=out))

    def underline(self, name, x, y, width, start, end, out):
        """A quick stroke of indigo ink."""
        rect(name, x, y, width, 4, start, end, cornerRadius=2, rotation=-0.8, fill=solid(INDIGO), opacity=0.7,
             animation=anim(start, end, entrance=written(0.4), exit=out))

    def tape(self, name, cx, cy, angle, start, end, out, length=150):
        rect(name, cx - length / 2, cy - 19, length, 38, start, end, rotation=angle, fill=solid(TAPE),
             animation=anim(start, end, entrance=fade_in(0.3), exit=out))

    def card(self, name, x, y, width, height, start, end, out, tilt=-0.6):
        """A sheet of good paper taped into the journal at its two top corners."""
        rect(name, x, y, width, height, start, end, rotation=tilt, fill=solid(CARD_PAPER),
             shadow=shadow(6, 18, 0.22, SEPIA), animation=anim(start, end, entrance=laid_down(), exit=out))
        self.tape(f"{name} tape", x + 30, y + 8, -38, start + 0.25, end, out)
        self.tape(f"{name} tape", x + width - 30, y + 8, 38, start + 0.3, end, out)

    def background(self, image, start, end, zoom_from=1.0, zoom_to=1.12, drift=-40):
        ken_burns(self.image(image), f"{image} background", start, end, zoom_from, zoom_to, drift,
                  image in self.mirrored)
        rect(f"{image} paper", 0, 0, W, H, start, end, fill=gradient("#D9F6F0E2", "#00F6F0E2", 0),
             animation=anim(start, end, entrance=fade_in(0.5)))

    def flash(self, at):
        """The page turns: fresh paper, fading into the next drawing."""
        rect("page", 0, 0, W, H, at, at + 0.5, fill=solid(JOURNAL),
             animation=anim(at, at + 0.5, keyframes=[{"time": 0, "opacity": 1, "easing": "easeIn"},
                                                     {"time": 0.5, "opacity": 0}]))

    def intro(self, slam, sub_at, end):
        line1, line2 = "10 British Names", "you're saying wrong!"
        self.card("title card", 260, 190, W - 520, 600, slam - 0.15, end, fade_out(), tilt=-1)
        say("title line 1", line1, centred(line1, TITLING, 96), top_for("H", TITLING, 96, 330), slam, end, TITLING,
            96, color=SEPIA, animation=anim(slam, end, entrance=fade_in(0.5), exit=fade_out()))
        size = fit(line2, HAND_BOLD, 120, 1200)
        x2 = centred(line2, HAND_BOLD, size)
        say("title line 2", line2, x2, top_for("H", HAND_BOLD, size, 480), slam + 0.3, end, HAND_BOLD, size,
            color=MADDER, rotation=-3, animation=anim(slam + 0.3, end, entrance=written(0.9), exit=fade_out()))
        self.wash("title wash", W / 2, 560, measure(line2, *HAND_BOLD, size) + 80, 46, MADDER, 0.25, slam + 1.1,
                  end, fade_out(), blur=14)
        say("subtitle", SUBTITLE, centred(SUBTITLE, BOOK, 46), top_for("H", BOOK, 46, 668), sub_at, end, BOOK, 46,
            color=SEPIA, animation=anim(sub_at, end, entrance=fade_in(0.6), exit=fade_out()))

    @staticmethod
    def name_size(name):
        return 128 if len(name) <= 13 else 108

    def panel(self, name, chip, naive, real, at, end, out):
        width = max(measure(name, *BOOK_BOLD, self.name_size(name)), measure(chip, *TITLING, 24),
                    measure(naive, *BOOK_BOLD, 62) + 20, measure(real, *HAND_BOLD, 100) + 170) + 110
        self.card("entry card", 50, 322, width, 660, at, end, out)

    def badge(self, number, at, end, out):
        label = f"No. {number}"
        nw = measure(label, *TITLING, 100)
        cx, cy = 70 + (nw + 140) / 2, 170
        self.paint("number wash", "wash-number", cx + 10, cy + 6, nw + 150, 170, 0.5, -2, at - 0.1, end, out)
        say("number", label, left_for(label, TITLING, 100, cx), top_for(label, TITLING, 100, cy), at, end, TITLING,
            100, color=INDIGO_INK, animation=anim(at, end, entrance=fade_in(0.4), exit=out))

    def name_and_chip(self, name, chip, at, end, out):
        size = self.name_size(name)
        say("name", name, 94, top_for("H", BOOK_BOLD, size, 424), at, end, BOOK_BOLD, size, color=SEPIA,
            animation=anim(at, end, entrance=fade_in(0.5), exit=out))
        cw = measure(chip, *TITLING, 24)
        say("chip text", chip, 98, top_for("H", TITLING, 24, 512), at + 0.35, end, TITLING, 24, color=INDIGO,
            animation=anim(at + 0.35, end, entrance=fade_in(0.4), exit=out))
        self.underline("chip underline", 94, 532, cw + 10, at + 0.45, end, out)

    def guess(self, naive, at, strike_at, end, out):
        say("you'd say", "you'd say...", 98, top_for("y", HAND, 28, 588), at, end, HAND, 28, color=PENCIL,
            animation=anim(at, end, entrance=written(0.5), exit=out))
        gw = measure(naive, *BOOK_BOLD, 62)
        y = top_for("H", BOOK_BOLD, 62, 650)
        say("naive", naive, 96, y, at, end, BOOK_BOLD, 62, color=SEPIA,
            animation=anim(at, end, entrance=fade_in(0.4), exit=out,
                           keyframes=[{"time": 0, "opacity": 1}, {"time": strike_at - at, "opacity": 1},
                                      {"time": strike_at - at + 0.3, "opacity": 0.6}]))
        # Crossed out with a stroke of red ink
        rect("strike", 86, y + x_middle(*BOOK_BOLD, 62) - 3, gw + 24, 6, strike_at, end, cornerRadius=3,
             rotation=-3, fill=solid(MADDER), animation=anim(strike_at, end, entrance=written(0.25), exit=out))

    def answer(self, real, at, ding_at, end, out):
        say("locals say", "but locals say...", 98, top_for("y", HAND, 28, 738), at - 0.25, end, HAND, 28,
            color=MADDER, animation=anim(at - 0.25, end, entrance=written(0.5), exit=out))
        centre_y = 846
        say("real", real, 94, top_for("H", HAND_BOLD, 100, centre_y), at, end, HAND_BOLD, 100, color=MADDER,
            rotation=-2, animation=anim(at, end, entrance=written(0.6), exit=out))
        # A tick in green ink on a blot of green wash
        centre_x = 94 + measure(real, *HAND_BOLD, 100) + 50 + 65
        self.paint("tick wash", "wash-tick", centre_x + 4, centre_y + 4, 150, 146, 0.75, 0, ding_at, end, out)
        tick_face = ("Segoe UI Symbol", 400)
        say("tick", "✓", left_for("✓", tick_face, 96, centre_x), top_for("✓", tick_face, 96, centre_y), ding_at,
            end, tick_face, 96, color=SAP_GREEN, animation=anim(ding_at, end, entrance=written(0.3), exit=out))

    def question(self, at, until):
        gone = {"kind": "fade", "duration": 0.3, "easing": "easeIn"}
        line = "How many did you get right?"
        size = fit(line, HAND_BOLD, 110, 1300)
        self.card("question card", 220, 360, W - 440, 300, at - 0.15, until, gone, tilt=1)
        say("question", line, centred(line, HAND_BOLD, size), top_for("H", HAND_BOLD, size, 510), at, until,
            HAND_BOLD, size, color=INDIGO_INK, animation=anim(at, until, entrance=written(0.9), exit=gone))

    def tool_card(self, index, title, tagline, bullets, at, until):
        accent = self.card_accents[index]
        gone = {"kind": "slideLeft", "duration": 0.35, "easing": "easeIn", "fade": True, "distance": 120}
        size = fit(title, BOOK_BOLD, 120, 800)
        width = max(measure(title, *BOOK_BOLD, size), measure(tagline, *BOOK, 42),
                    *(measure(b, *BOOK, 40) + 50 for b in bullets)) + 110
        self.card(f"{title} card", 60, 220, width, 610, at - 0.05, until, gone)
        say("made with", "made with", 112, top_for("H", HAND, 30, 285), at, until, HAND, 30, color=PENCIL,
            animation=anim(at, until, entrance=written(0.4), exit=gone))
        say(f"{title} title", title, 106, top_for("H", BOOK_BOLD, size, 385), at + 0.1, until, BOOK_BOLD, size,
            color=SEPIA, animation=anim(at + 0.1, until, entrance=fade_in(0.5), exit=gone))
        say(f"{title} tagline", tagline, 112, top_for("H", BOOK, 42, 500), at + 0.35, until, BOOK, 42, color=accent,
            animation=anim(at + 0.35, until, entrance=fade_in(0.5), exit=gone))
        for i, bullet in enumerate(bullets):
            appear = at + 0.7 + i * 0.45
            cy = 590 + i * 70
            self.wash("bullet wash", 124, cy, 26, 24, accent, 0.6, appear, until, gone, blur=3)
            say("bullet", bullet, 154, top_for("H", BOOK, 40, cy), appear, until, BOOK, 40, color=SEPIA,
                animation=anim(appear, until, entrance=fade_in(0.4), exit=gone))

    def screenshot(self, at, until):
        """Pasted into the journal like a photograph, with tape across its top corners."""
        x, y, width, height = 1040, 250, 800, 507
        add("image", "Narration Foundry screenshot", sourcePath="images\\narration-foundry.png", x=x, y=y,
            width=width, height=height, stretch="uniform", rotation=1.5, outline=outline(CARD_PAPER, 14, "outside"),
            shadow=shadow(8, 22, 0.3, SEPIA),
            animation=anim(at, until, entrance=laid_down(),
                           exit={"kind": "slideRight", "duration": 0.35, "easing": "easeIn", "fade": True,
                                 "distance": 200}))
        gone = {"kind": "fade", "duration": 0.3, "easing": "easeIn"}
        self.tape("screenshot tape", x + 20, y + 2, -38, at + 0.3, until, gone)
        self.tape("screenshot tape", x + width - 20, y + 22, 38, at + 0.35, until, gone)

    def wall_tile(self, tile, appear, until):
        image, x, y, width, height, tilt = tile
        gone = {"kind": "fade", "duration": 0.3, "easing": "easeIn"}
        add("image", f"wall {image}", sourcePath=f"images\\{image}.jpg", x=x, y=y, width=width, height=height,
            stretch="uniformToFill", rotation=tilt, outline=outline(CARD_PAPER, 10, "outside"),
            shadow=shadow(6, 14, 0.3, SEPIA), animation=anim(appear, until, entrance=laid_down(), exit=gone))
        self.tape(f"wall {image} tape", x + width / 2, y - 4, tilt * 2, appear + 0.2, until, gone, length=110)

    def thanks(self, at, end):
        line = "Thanks for watching!"
        self.card("thanks card", 300, 250, W - 600, 640, at - 0.15, end, None, tilt=-1)
        size = fit(line, HAND_BOLD, 120, 1150)
        say("thanks", line, centred(line, HAND_BOLD, size), top_for("H", HAND_BOLD, size, 390), at, end, HAND_BOLD,
            size, color=MADDER, rotation=-2, animation=anim(at, end, entrance=written(0.9)))
        for i, (role, tool) in enumerate(CREDITS):
            line = f"{role}:  {tool}"
            appear = at + 0.6 + i * 0.2
            say("credit", line, centred(line, BOOK, 40), top_for("H", BOOK, 40, 560 + i * 68), appear, end, BOOK,
                40, color=SEPIA, animation=anim(appear, end, entrance=fade_in(0.4)))

    def overlay(self, start, end, total):
        bw = measure(BRAND, *TITLING, 20)
        say("brand", BRAND, W - bw - 70, top_for("H", TITLING, 20, 70), start, end, TITLING, 20, color=SEPIA,
            animation=anim(start, end, entrance=fade_in(0.5), exit=fade_out()))
        self.underline("brand underline", W - bw - 74, 86, bw + 10, start, end, fade_out())



# ==============================================================================================
# The timeline
# ==============================================================================================
def build(theme):
    global layers, counter
    layers, counter = [], 0

    # Intro
    intro_voice = 2.4  # after the riser and title slam, so they don't drown the first words
    intro_end = intro_voice + INTRO_WAV + 0.45
    slam = 2.0
    theme.background("intro", 0, intro_end, zoom_from=1.15, zoom_to=1.0, drift=0)
    audio("riser", "sfx\\riser.wav", 0, 2.2, volume=0.5)
    audio("intro narration", "audio\\00-intro.wav", intro_voice, INTRO_WAV)
    theme.flash(slam)
    audio("title impact", "sfx\\impact.wav", slam, 1.3)
    theme.intro(slam, intro_voice + 3.9, intro_end)  # the subtitle arrives with "Here are ten..."

    # Countdown entries
    lead, tail = 0.5, 1.6
    t = intro_end
    for number, name, image, chip, naive, real, wav, naive_at, naive_end, real_at, real_end in ENTRIES:
        start = t
        voice = start + lead
        end = voice + wav + tail
        t_number = voice + 0.3
        t_name = voice + naive_at - 0.15
        t_strike = voice + naive_end + 0.03  # buzzer fills the gap before the next sentence
        t_real = voice + real_at
        t_ding = voice + real_end + 0.1  # once the real pronunciation has been said
        out = {"kind": "fade", "duration": 0.3, "easing": "easeIn"}

        theme.background(image, start, end)
        theme.flash(start)
        if number == 1:
            audio("riser", "sfx\\riser.wav", t_number - 2.0, 2.2, volume=0.7)
        audio("whoosh", "sfx\\whoosh.wav", start - 0.35, 1.2, volume=0.8)
        offset = 0
        for part, length in SPLIT.get(image, [(f"{number:02d}-{image}", wav)]):
            audio(f"{name} narration", f"audio\\{part}.wav", voice + offset, length)
            offset += length
        audio("number impact", "sfx\\impact.wav", t_number, 1.3, volume=0.9)
        audio("wrong buzzer", "sfx\\wrong.wav", t_strike, 0.55, volume=0.5)
        audio("ding", "sfx\\ding.wav", t_ding, 1.8, volume=0.6)

        theme.panel(name, chip, naive, real, t_name - 0.2, end, out)
        theme.badge(number, t_number, end, out)
        theme.name_and_chip(name, chip, t_name, end, out)
        theme.guess(naive, t_name + 0.2, t_strike, end, out)
        theme.answer(real, t_real, t_ding, end, out)
        t = end

    # Outro: the tools behind the video
    outro = t
    outro_voice = outro + 0.6
    outro_end = outro_voice + OUTRO_WAV + 2.2
    nf_at = outro_voice + 4.7        # "...spoken by Narration Foundry"
    pf_at = outro_voice + 10.05      # "And the whole thing was put together in Promo Foundry"
    thanks_at = outro_voice + 15.95  # "Thanks for watching!"

    theme.background("outro", outro, outro_end, zoom_from=1.0, zoom_to=1.08, drift=0)
    theme.flash(outro)
    audio("whoosh", "sfx\\whoosh.wav", outro - 0.35, 1.2, volume=0.8)
    audio("outro narration", "audio\\99-outro.wav", outro_voice, OUTRO_WAV)
    theme.question(outro + 0.3, nf_at - 0.2)
    audio("question impact", "sfx\\impact.wav", outro + 0.3, 1.3, volume=0.6)

    for index, ((title, tagline, bullets), at, until) in enumerate(
            [(TOOLS[0], nf_at, pf_at - 0.1), (TOOLS[1], pf_at, thanks_at - 0.1)]):
        theme.tool_card(index, title, tagline, bullets, at, until)
        audio("card whoosh", "sfx\\whoosh.wav", at - 0.3, 1.2, volume=0.6)
        if index == 0:
            theme.screenshot(at + 0.2, until)
        else:  # a wall of things made with it
            for i, tile in enumerate(WALL):
                theme.wall_tile(tile, at + 0.3 + i * 0.12, until)

    theme.thanks(thanks_at, outro_end)
    audio("thanks impact", "sfx\\impact.wav", thanks_at, 1.3, volume=0.6)

    # Whole-movie layers
    total = round(outro_end, 2)
    add("audio", "music", sourcePath="sfx\\music-loop.wav", volume=0.16, loop=True, fadeIn=1.0, fadeOut=2.5,
        animation=anim(0, total))
    theme.overlay(intro_end, outro, total)

    project = {
        "name": "Oddly Pronounced British Names",
        "formatVersion": 1,
        "compositions": [{
            "type": "movie", "duration": total, "frameRate": 30, "id": "oddlypronouncednames",
            "name": theme.title, "width": W, "height": H, "background": theme.canvas,
            "layers": list(reversed(layers)),
        }],
    }
    path = HERE / "oddly-pronounced-names.promoproj"
    path.write_text(json.dumps(project, indent=2), encoding="utf-8")
    print(f"{path.name}: {len(layers)} layers, {total:.1f} s")


if __name__ == "__main__":
    build(Journal())
