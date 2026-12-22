"""Phase 0 spike: faster-qwen3-tts (CUDA graphs) speed and seed reproducibility. Not shipped.

    python bench_fast.py --size 0.6B
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import time
from pathlib import Path

HERE = Path(__file__).parent
os.environ.setdefault("HF_HOME", str(HERE.parent / "qwen-tts" / "hf"))  # share the downloaded models
os.environ.setdefault("HF_HUB_DISABLE_TELEMETRY", "1")

import numpy as np  # noqa: E402
import soundfile as sf  # noqa: E402
import torch  # noqa: E402
from faster_qwen3_tts import FasterQwen3TTS  # noqa: E402

sys.path.insert(0, str(HERE.parent / "qwen-tts"))
from bench import LINES  # noqa: E402


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--size", choices=["0.6B", "1.7B"], required=True)
    ap.add_argument("--speaker", default="ryan")
    args = ap.parse_args()
    tag = f"fast032-{args.size}-cuda-bfloat16"
    out = HERE / "out" / tag
    out.mkdir(parents=True, exist_ok=True)

    t0 = time.perf_counter()
    model = FasterQwen3TTS.from_pretrained(f"Qwen/Qwen3-TTS-12Hz-{args.size}-CustomVoice", device="cuda",
                                           dtype=torch.bfloat16)
    model.warmup()
    load_s = time.perf_counter() - t0

    def gen(text, seed=1234, **kw):
        torch.manual_seed(seed)
        torch.cuda.synchronize()
        t = time.perf_counter()
        wavs, sr = model.generate_custom_voice(text=text, speaker=args.speaker, language="English", **kw)
        torch.cuda.synchronize()
        return np.asarray(wavs[0], dtype=np.float32).reshape(-1), sr, time.perf_counter() - t

    gen("Warm up.")
    torch.cuda.reset_peak_memory_stats()
    runs, sr = {}, None
    for name, text in LINES.items():
        audio, sr, secs = gen(text)
        dur = len(audio) / sr
        sf.write(out / f"{name}.wav", audio, sr)
        runs[name] = {"audio_s": round(dur, 2), "synth_s": round(secs, 2), "rtf": round(secs / dur, 3)}
        print(f"[{tag}] {name}: {dur:.2f}s audio in {secs:.2f}s (RTF {secs / dur:.2f})", flush=True)

    a, _, _ = gen(LINES["short"])
    b, _, _ = gen(LINES["short"])
    np.save(out / "short-seed1234.npy", a)
    total_a = sum(r["audio_s"] for r in runs.values())
    total_s = sum(r["synth_s"] for r in runs.values())
    result = {"tag": tag, "load_and_warmup_s": round(load_s, 1), "sample_rate": sr, "runs": runs,
              "rtf_overall": round(total_s / total_a, 3),
              "peak_vram_gb": round(torch.cuda.max_memory_allocated() / 2**30, 2),
              "same_seed_identical": bool(len(a) == len(b) and np.array_equal(a, b))}
    (out / "result.json").write_text(json.dumps(result, indent=2))
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
