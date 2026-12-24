"""Prepares the video's pictures: Narration Foundry's icon, the repository's screenshots and crops of them,
waveforms drawn from the rendered demos, and stand-in backgrounds.

Usage: python make_assets.py   (run render_narration.py first: the waveforms are drawn from ../audio/demo-*.wav)
Writes ../images/icons, ../images/shots, ../images/waves and ../images/art-standin.
"""
import math
import pathlib
import random
import shutil
import wave

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

HERE = pathlib.Path(__file__).parent
ROOT = HERE.parent
REPO = ROOT.parent
IMAGES = ROOT / "images"
AUDIO = ROOT / "audio"

SHOTS = {"main-dark.png": "app-dark.png", "main-overlapping-light.png": "app-light.png", "mcp-dark.png": "mcp.png",
         "voice-recording-dark.png": "recorder.png"}
# Detail crops of the dark screenshot: name -> box
CROPS = {"designer": (292, 88, 1054, 595), "pitch": (292, 605, 1054, 833), "samples": (12, 88, 280, 500),
         "reading": (1066, 620, 1405, 830)}

# The brand gradient: the icon's bubble, periwinkle to teal
GRADIENT = [(157, 176, 255), (123, 147, 255), (63, 200, 201)]


def icon(size=512):
    """AppIcon.svg, drawn at 4x and scaled down: a dark tile, a periwinkle speech bubble and a white waveform."""
    s = size * 4 / 256

    def box(x0, y0, x1, y1):
        return [x0 * s, y0 * s, x1 * s, y1 * s]

    big = size * 4
    image = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    d = ImageDraw.Draw(image)
    tile = Image.new("RGBA", (big, big))
    td = ImageDraw.Draw(tile)
    for y in range(big):   # #2A2C31 to #16171A, top to bottom
        f = y / big
        td.line([(0, y), (big, y)], fill=tuple(int(a + (b - a) * f) for a, b in zip((42, 44, 49), (22, 23, 26))))
    mask = Image.new("L", (big, big), 0)
    ImageDraw.Draw(mask).rounded_rectangle(box(8, 8, 248, 248), radius=52 * s, fill=255)
    image.paste(tile, (0, 0), mask)
    d.rounded_rectangle(box(8, 8, 248, 248), radius=52 * s, outline=(62, 65, 74), width=int(4 * s))
    bubble = Image.new("RGBA", (big, big))
    bd = ImageDraw.Draw(bubble)
    for i in range(0, 2 * big, 2):   # #9DB0FF to #6880F0, top-left to bottom-right
        f = i / (2 * big)
        colour = tuple(int(a + (b - a) * f) for a, b in zip((157, 176, 255), (104, 128, 240)))
        bd.line([(i, 0), (0, i)], fill=colour, width=3)
    mask = Image.new("L", (big, big), 0)
    md = ImageDraw.Draw(mask)
    md.rounded_rectangle(box(36, 40, 220, 188), radius=48 * s, fill=255)
    md.polygon([(112 * s, 188 * s), (66 * s, 222 * s), (74 * s, 180 * s), (100 * s, 180 * s)], fill=255)
    image.paste(bubble, (0, 0), mask)
    for x, y, h in [(65, 98, 30), (95, 76, 74), (125, 60, 106), (155, 82, 62), (185, 100, 26)]:
        d.rounded_rectangle(box(x, y, x + 18, y + h), radius=9 * s, fill=(255, 255, 255))
    return image.resize((size, size), Image.LANCZOS)


def icons():
    out = IMAGES / "icons"
    out.mkdir(parents=True, exist_ok=True)
    icon(512).save(out / "app.png")


def copy_shots():
    out = IMAGES / "shots"
    out.mkdir(parents=True, exist_ok=True)
    for source, name in SHOTS.items():
        shutil.copy(REPO / "screenshots" / source, out / name)
    dark = Image.open(out / "app-dark.png").convert("RGB")
    for name, crop in CROPS.items():
        dark.crop(crop).save(out / f"crop-{name}.png")


def read_wav(path):
    with wave.open(str(path)) as w:
        frames = w.readframes(w.getnframes())
        channels = w.getnchannels()
    data = np.frombuffer(frames, np.int16).astype(np.float32) / 32768
    return data.reshape(-1, channels).mean(axis=1)


def gradient_colour(f):
    f = min(max(f, 0), 1) * (len(GRADIENT) - 1)
    i = min(int(f), len(GRADIENT) - 2)
    t = f - i
    return tuple(int(a + (b - a) * t) for a, b in zip(GRADIENT[i], GRADIENT[i + 1]))


def waveform(data, width, height, bars=None, gap=0.35, colour=None):
    """A mirrored bar waveform on transparency, coloured along the brand gradient (or one colour)."""
    bars = bars or max(16, width // 9)
    chunks = np.array_split(np.abs(data), bars)
    peaks = np.array([np.sqrt(np.mean(c ** 2)) * 2.2 if len(c) else 0 for c in chunks])
    peaks = np.clip(peaks / max(peaks.max(), 1e-6), 0, 1)
    image = Image.new("RGBA", (width, height), (0, 0, 0, 0))
    draw = ImageDraw.Draw(image)
    step = width / bars
    bar_w = max(1.0, step * (1 - gap))
    mid = height / 2
    for i, p in enumerate(peaks):
        h = max(2.0, p * (height * 0.46))
        x = i * step + (step - bar_w) / 2
        fill = colour or gradient_colour(i / max(bars - 1, 1))
        draw.rounded_rectangle([x, mid - h, x + bar_w, mid + h], radius=bar_w / 2, fill=tuple(fill) + (255,))
    halo = image.filter(ImageFilter.GaussianBlur(8))
    out = Image.new("RGBA", image.size, (0, 0, 0, 0))
    out.alpha_composite(halo)
    out.alpha_composite(image)
    return out


def waves():
    """Each demo's waveform, as wide as it is long (300 px a second), for drawing under its words."""
    out = IMAGES / "waves"
    out.mkdir(parents=True, exist_ok=True)
    for path in sorted(AUDIO.glob("demo-*.wav")):
        data = read_wav(path)
        with wave.open(str(path)) as w:
            seconds = w.getnframes() / w.getframerate()
        width = int(seconds * 300)
        waveform(data, width, 240, bars=int(seconds * 40)).save(out / f"{path.stem}.png")


def standin_art():
    """Abstract backgrounds in the icon's blue, used until generate_images.py has made a scene's art: dark
    graphite, soft glows and bokeh on the right, the left left dark for titles."""
    out = IMAGES / "art-standin"
    out.mkdir(parents=True, exist_ok=True)
    scenes = {"hook": (123, 147, 255), "regions": (245, 166, 76), "names": (63, 200, 201), "reading": (108, 203, 122),
              "qwen": (232, 114, 174), "video": (230, 200, 60), "mcp": (63, 200, 201)}
    w, h = 1920, 1080
    for i, (scene, colour) in enumerate(scenes.items()):
        rng = random.Random(100 + i)
        base = np.zeros((h, w, 3), np.float32)
        base[:] = (14, 15, 18)
        yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
        for cx, cy, r, c, a in [(w * 0.72, h * 0.45, 700, colour, 0.5), (w * 0.95, h * 0.15, 500, (60, 72, 160), 0.5),
                                (w * 0.55, h * 1.05, 600, (63, 200, 201), 0.18)]:
            glow = np.exp(-(((xx - cx) ** 2 + (yy - cy) ** 2) / (2 * (r / 2) ** 2)))[..., None]
            base += glow * np.array(c, np.float32) * a
        image = Image.fromarray(np.clip(base, 0, 255).astype(np.uint8), "RGB").convert("RGBA")
        layer = Image.new("RGBA", (w, h), (0, 0, 0, 0))
        d = ImageDraw.Draw(layer)
        for line in range(5):   # a speech waveform on the horizon
            y0 = h * 0.62 + line * 22
            points = [(x, y0 + math.sin(x / 60 + line + i) * 50 * math.exp(-((x - w * 0.7) / 420) ** 2)
                       * abs(math.sin(x / 230)))
                      for x in range(int(w * 0.3), w + 10, 6)]
            d.line(points, fill=tuple(colour) + (60,), width=3)
        for _ in range(38):
            x, y, r = rng.uniform(w * 0.45, w), rng.uniform(0, h), rng.uniform(8, 60)
            d.ellipse([x - r, y - r, x + r, y + r], fill=tuple(colour) + (rng.randint(14, 45),))
        image.alpha_composite(layer.filter(ImageFilter.GaussianBlur(6)))
        image.convert("RGB").save(out / f"{scene}.jpg", quality=90)


if __name__ == "__main__":
    icons()
    copy_shots()
    waves()
    standin_art()
    (IMAGES / "art").mkdir(exist_ok=True)
    print("done")
