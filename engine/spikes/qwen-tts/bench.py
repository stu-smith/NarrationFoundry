"""Phase 0 spike: speed, memory, sample rate and seed reproducibility of Qwen3-TTS CustomVoice.

    python bench.py --size 0.6B --device cpu --dtype float32

Writes out/<size>-<device>-<dtype>/*.wav and a result JSON. Not shipped (docs/plans/qwen-tts-engine.md).
"""

from __future__ import annotations

import argparse
import json
import os
import time
from pathlib import Path

HERE = Path(__file__).parent
os.environ.setdefault("HF_HOME", str(HERE / "hf"))
os.environ.setdefault("HF_HUB_DISABLE_TELEMETRY", "1")

import numpy as np  # noqa: E402
import psutil  # noqa: E402
import soundfile as sf  # noqa: E402
import torch  # noqa: E402
from qwen_tts import Qwen3TTSModel  # noqa: E402

LINES = {
    "short": "The quick brown fox jumps over the lazy dog.",
    "medium": "Some English place names are spelled one way and spoken quite another, "
              "and the locals will happily let you get them wrong.",
    "long": "Narration Foundry turns a script into speech you can direct word by word. Mark a phrase to slow it "
            "down, lift the pitch on the word that matters, add a pause before the reveal, and export the audio "
            "with timings for every word, so your video cuts land exactly where the narrator says them.",
}


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--size", choices=["0.6B", "1.7B"], required=True)
    ap.add_argument("--device", choices=["cpu", "cuda"], required=True)
    ap.add_argument("--dtype", choices=["float32", "bfloat16", "float16"], default="float32")
    ap.add_argument("--speaker", default="Ryan")
    ap.add_argument("--threads", type=int, default=0)
    args = ap.parse_args()
    if args.threads:
        torch.set_num_threads(args.threads)

    tag = f"{args.size}-{args.device}-{args.dtype}"
    out = HERE / "out" / tag
    out.mkdir(parents=True, exist_ok=True)
    proc = psutil.Process()
    repo = f"Qwen/Qwen3-TTS-12Hz-{args.size}-CustomVoice"

    t0 = time.perf_counter()
    model = Qwen3TTSModel.from_pretrained(repo, device_map=args.device if args.device == "cpu" else "cuda:0",
                                          dtype=getattr(torch, args.dtype), attn_implementation="sdpa")
    load_s = time.perf_counter() - t0
    print(f"[{tag}] loaded in {load_s:.1f}s; speakers={model.get_supported_speakers()}", flush=True)

    def gen(text: str, seed: int = 1234, **kw):
        torch.manual_seed(seed)
        if args.device == "cuda":
            torch.cuda.synchronize()
        t = time.perf_counter()
        wavs, sr = model.generate_custom_voice(text=text, speaker=args.speaker, language="English", **kw)
        if args.device == "cuda":
            torch.cuda.synchronize()
        return wavs[0].astype(np.float32), sr, time.perf_counter() - t

    gen("Warm up.")  # first call pays for lazy init / kernel selection
    if args.device == "cuda":
        torch.cuda.reset_peak_memory_stats()

    runs = {}
    sample_rate = None
    for name, text in LINES.items():
        audio, sr, secs = gen(text)
        sample_rate = sr
        dur = len(audio) / sr
        sf.write(out / f"{name}.wav", audio, sr)
        runs[name] = {"audio_s": round(dur, 2), "synth_s": round(secs, 2), "rtf": round(secs / dur, 3)}
        print(f"[{tag}] {name}: {dur:.2f}s audio in {secs:.2f}s (RTF {secs / dur:.2f})", flush=True)

    # Same seed twice: identical? Different seed: how different?
    a, _, _ = gen(LINES["short"], seed=1234)
    b, _, _ = gen(LINES["short"], seed=1234)
    c, _, _ = gen(LINES["short"], seed=99)
    np.save(out / "short-seed1234.npy", a)
    same_seed = {"identical": bool(len(a) == len(b) and np.array_equal(a, b)),
                 "max_abs_diff": float(np.max(np.abs(a - b))) if len(a) == len(b) else None,
                 "lengths": [len(a), len(b)]}
    other_seed_len = len(c)

    # Greedy decoding: deterministic without a seed? Capped, since it can fail to stop (12 tokens per second).
    cap = 12 * 15
    g1, _, _ = gen(LINES["short"], seed=1, do_sample=False, subtalker_dosample=False, max_new_tokens=cap)
    g2, _, _ = gen(LINES["short"], seed=2, do_sample=False, subtalker_dosample=False, max_new_tokens=cap)
    sf.write(out / "short-greedy.wav", g1, sample_rate)
    greedy = {"identical": bool(len(g1) == len(g2) and np.array_equal(g1, g2)), "audio_s": round(len(g1) / sample_rate, 2),
              "hit_cap": len(g1) / sample_rate >= 14.0}

    total_audio = sum(r["audio_s"] for r in runs.values())
    total_synth = sum(r["synth_s"] for r in runs.values())
    result = {
        "tag": tag, "repo": repo, "torch": torch.__version__, "threads": torch.get_num_threads(),
        "load_s": round(load_s, 1), "sample_rate": sample_rate, "runs": runs,
        "rtf_overall": round(total_synth / total_audio, 3),
        "peak_rss_gb": round(proc.memory_info().peak_wset / 2**30, 2) if hasattr(proc.memory_info(), "peak_wset") else None,
        "peak_vram_gb": round(torch.cuda.max_memory_allocated() / 2**30, 2) if args.device == "cuda" else None,
        "same_seed": same_seed, "other_seed_len": other_seed_len, "greedy": greedy,
    }
    (out / "result.json").write_text(json.dumps(result, indent=2))
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
