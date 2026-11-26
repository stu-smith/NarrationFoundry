"""Generates the watercolour washes behind the entry numbers and the ticks with Qwen Image 2.1, and cuts
them out of their paper so they lie on the video's journal page like real paint.

Usage: python generate_washes.py [wash ...]   (all washes if none given)
Set COMFYUI_URL to point at the server (default http://127.0.0.1:8188).
Images are written to ../images/<wash>.png; existing images are skipped.
"""
import io
import json
import sys
import time
import urllib.parse

import numpy as np
from PIL import Image

from generate_images import HERE, get, graph, post

PAPER = (
    " Painted on plain bright white watercolour paper, seen flat from directly above, isolated in the middle "
    "with wide margins of untouched white paper all round. Absolutely no text, no letters, no pencil lines, "
    "no other objects, no shadows, no watermark."
)

# name -> (seed, width, height, description)
WASHES = {
    "wash-number": (2101, 1536, 640,
                    "A single loose, wide horizontal swash of indigo blue watercolour, laid with one sweep of a broad "
                    "flat brush: soft wet edges, a darker tide-line where the pigment dried at the rim, blooms and "
                    "granulation inside, slightly ragged at the ends."),
    "wash-tick": (2102, 1024, 1024,
                  "A single round blot of sap green watercolour, dropped on wet paper: soft feathered edges, a darker "
                  "tide-line where the pigment dried at the rim, a paler centre with blooms and granulation."),
}


def cut_out(picture):
    """Separates paint from white paper: what the paint darkens becomes opacity, and the colour is unmixed
    from the white beneath it, so the wash can sit on any paper colour."""
    rgb = np.asarray(picture, dtype=np.float32) / 255
    paper = np.percentile(rgb.reshape(-1, 3), 99, axis=0)  # the brightest paper, taken as white
    rgb = np.clip(rgb / paper, 0, 1)
    alpha = np.clip((1 - rgb.min(axis=2) - 0.03) / 0.97, 0, 1)  # a little headroom drops the paper's grain
    colour = np.where(alpha[..., None] > 0.01, 1 - (1 - rgb) / np.maximum(alpha[..., None], 0.01), 1)
    rgba = np.dstack([np.clip(colour, 0, 1), alpha])
    image = Image.fromarray((rgba * 255).round().astype(np.uint8), "RGBA")
    return image.crop(image.getchannel("A").point(lambda a: 255 if a > 8 else 0).getbbox())


def main(names):
    out = HERE.parent / "images"
    pending = {}
    for name, (seed, width, height, description) in WASHES.items():
        if names and name not in names:
            continue
        if (out / f"{name}.png").exists():
            print(f"{name}: exists, skipped")
            continue
        result = post("/prompt", {"prompt": graph(description + PAPER, seed, f"names_{name}", width, height)})
        if result.get("node_errors"):
            sys.exit(f"{name}: {result['node_errors']}")
        pending[result["prompt_id"]] = name
        print(f"{name}: queued {result['prompt_id']}")

    while pending:
        time.sleep(5)
        for prompt_id, name in list(pending.items()):
            history = json.loads(get(f"/history/{prompt_id}")).get(prompt_id)
            if not history:
                continue
            for output in history.get("outputs", {}).values():
                for image in output.get("images", []):
                    picture = Image.open(io.BytesIO(get(f"/view?{urllib.parse.urlencode(image)}"))).convert("RGB")
                    picture.save(HERE.parent / "output" / f"{name}-raw.png")
                    cut_out(picture).save(out / f"{name}.png")
                    print(f"{name}: saved")
            del pending[prompt_id]


if __name__ == "__main__":
    main(set(sys.argv[1:]))
