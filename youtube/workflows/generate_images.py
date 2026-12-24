"""Generates the video's background art with Qwen Image 2.1 on a ComfyUI server.

Usage: python generate_images.py [scene ...]   (all scenes if none given)
Set COMFYUI_URL to point at the server (default http://127.0.0.1:8188).
Images are written to ../images/art/<scene>.jpg; existing images are skipped (delete one to redo it), and so
are the EXTERNAL scenes, whose art was made elsewhere. Until a scene has one, build_video.py uses make_assets.py's stand-in from ../images/art-standin.
"""
import io
import json
import os
import pathlib
import sys
import time
import urllib.parse
import urllib.request

from PIL import Image

HERE = pathlib.Path(__file__).parent
SERVER = os.environ.get("COMFYUI_URL", "http://127.0.0.1:8188").rstrip("/")

# Narration Foundry's look: near-black graphite, lit by its icon's periwinkle blue with teal and a little warm amber.
STYLE = ("A cinematic, ultra-detailed 3D render with a premium tech-keynote look: a near-black graphite world "
         "lit by glowing light in periwinkle blue and soft teal, with touches of warm amber, glossy dark "
         "surfaces with subtle reflections, gentle volumetric haze, shallow depth of field and soft bokeh. "
         "The subject sits in the right half of a wide frame; the left half is calm, dark and nearly empty "
         "negative space, for titles to be laid over it. The scene is still, quiet and uninhabited. "
         "Absolutely no text, no letters, no words, no numbers, no signs, "
         "no logos, no user interface, no watermark. It shows: ")

SCENES = {
    "hook": "a classic studio microphone in a dark recording booth, ribbons of glowing blue and teal light "
            "curling out of it like sound made visible, tiny sparks drifting off them.",
    "regions": "translucent bars of coloured glass in teal, amber, green and pink, laid in overlapping rows on a "
               "dark glossy desk, glowing softly from within.",
    "names": "a deserted English village lane at dusk , a row of old stone cottages with warm lit "
             "windows under a deep blue twilight sky, a little mist on the empty cobbles.",
    "reading": "a condenser microphone with a round pop filter in a dark home studio, one warm desk lamp and cool "
               "blue light from a window, acoustic foam softly lit.",
    "qwen": "a cosy dark room with a leather armchair beside a glowing fireplace, shelves of old books, warm amber "
            "firelight meeting cool blue moonlight from a tall window.",
    "video": "a dark editing suite: a large glowing monitor seen from the side, strips of coloured light like a "
             "timeline reflected in a glossy desk, blue and warm amber light.",
    "mcp": "two sleek dark devices on a glossy desk, joined by a bright beam of flowing blue and teal light "
           "carrying tiny glowing particles between them.",
}


# Scenes whose first seed put a person in the picture
SEEDS = {"names": 5302}

# Scenes whose art was made outside this script: never generated, even when named or deleted
EXTERNAL = {"hook", "mcp", "names", "regions", "video"}


def graph(prompt, seed, prefix, width=1920, height=1088):
    """Qwen Image 2.1 text-to-image in ComfyUI API format (no prompt enhancer)."""
    return {
        "1": {"class_type": "UNETLoader",
              "inputs": {"unet_name": "qwen_image_2.1_int8_convrot.safetensors", "weight_dtype": "default"}},
        "2": {"class_type": "QwenImage21Cache", "inputs": {"model": ["1", 0], "device": "auto", "dtype": "default"}},
        "3": {"class_type": "CLIPLoader",
              "inputs": {"clip_name": "qwen3vl_8b_int8_convrot.safetensors", "type": "qwen_image", "device": "default"}},
        "4": {"class_type": "TextEncodeQwenImage21",
              "inputs": {"clip": ["3", 0], "prompt": prompt, "negative_prompt": "", "resolution": 1024}},
        "5": {"class_type": "VAELoader", "inputs": {"vae_name": "qwen_image_2.1_vae_bf16.safetensors"}},
        "6": {"class_type": "EmptyLatentImage", "inputs": {"width": width, "height": height, "batch_size": 1}},
        "7": {"class_type": "KSampler",
              "inputs": {"model": ["2", 0], "positive": ["4", 0], "negative": ["4", 1], "latent_image": ["6", 0],
                         "seed": seed, "steps": 30, "cfg": 1, "sampler_name": "euler", "scheduler": "simple",
                         "denoise": 1}},
        "8": {"class_type": "VAEDecode", "inputs": {"samples": ["7", 0], "vae": ["5", 0]}},
        "9": {"class_type": "SaveImage", "inputs": {"images": ["8", 0], "filename_prefix": prefix}},
    }


def post(path, body):
    req = urllib.request.Request(SERVER + path, json.dumps(body).encode(), {"Content-Type": "application/json"})
    return json.load(urllib.request.urlopen(req))


def get(path):
    return urllib.request.urlopen(SERVER + path).read()


def main(only):
    out = HERE.parent / "images" / "art"
    out.mkdir(parents=True, exist_ok=True)
    pending = {}
    for index, (scene, subject) in enumerate(SCENES.items()):
        if only and scene not in only:
            continue
        if scene in EXTERNAL:
            print(f"{scene}: external art, skipped")
            continue
        if (out / f"{scene}.jpg").exists():
            print(f"{scene}: exists, skipped")
            continue
        result = post("/prompt", {"prompt": graph(STYLE + subject, SEEDS.get(scene, 5100 + index), f"nfpromo_{scene}")})
        if result.get("node_errors"):
            sys.exit(f"{scene}: {result['node_errors']}")
        pending[result["prompt_id"]] = scene
        print(f"{scene}: queued", flush=True)

    while pending:
        time.sleep(5)
        for prompt_id, scene in list(pending.items()):
            history = json.loads(get(f"/history/{prompt_id}")).get(prompt_id)
            if not history:
                continue
            status = history.get("status", {})
            if status.get("status_str") == "error":
                print(f"{scene}: FAILED {status.get('messages')}")
                del pending[prompt_id]
                continue
            for output in history.get("outputs", {}).values():
                for image in output.get("images", []):
                    picture = Image.open(io.BytesIO(get(f"/view?{urllib.parse.urlencode(image)}"))).convert("RGB")
                    picture.save(out / f"{scene}.jpg", quality=90)
                    print(f"{scene}: saved", flush=True)
            del pending[prompt_id]


if __name__ == "__main__":
    main(set(sys.argv[1:]))
