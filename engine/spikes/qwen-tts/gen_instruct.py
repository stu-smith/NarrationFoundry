"""Phase 0 spike: renders lines with different `instruct` texts (1.7B CustomVoice) for analyze.py to measure.

    python gen_instruct.py [--fast] [--size 1.7B] [--seeds 3]

--fast uses faster-qwen3-tts (run it from that spike's venv). Writes out/instruct-<size>/<case>-s<seed>.wav and
manifest.json. Not shipped (docs/plans/qwen-tts-engine.md).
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
import soundfile as sf  # noqa: E402
import torch  # noqa: E402

LINE = "Some English place names are spelled one way and spoken quite another."
QUESTION = "You thought it was pronounced the way it is spelled"

CASES = {
    "plain": (LINE, None),
    "slow": (LINE, "Speak slowly."),
    "fast": (LINE, "Speak quickly."),
    "high": (LINE, "Speak in a higher pitch than usual."),
    "low": (LINE, "Speak in a lower, deeper pitch than usual."),
    "monotone": (LINE, "Speak in a flat, monotone voice."),
    "animated": (LINE, "Speak in a very animated, expressive voice."),
    "question-plain": (QUESTION + "?", None),
    "question-rise": (QUESTION + "?", "Ask it as a question, with the pitch rising at the end."),
    "statement-fall": (QUESTION + ".", "Say it as a flat statement, with the pitch falling at the end."),
    # Sub-phrase control: does an instruction about two words change only those words?
    "phrase-plain": (LINE, None),
    "phrase-slow": (LINE, "Speak normally, but say the words 'quite another' very slowly, stretching them out."),
    "phrase-high": (LINE, "Speak normally, but say the word 'spoken' with a much higher pitch, for emphasis."),
}


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--size", default="1.7B")
    ap.add_argument("--speaker", default="ryan")
    ap.add_argument("--seeds", type=int, default=3)
    ap.add_argument("--fast", action="store_true")
    args = ap.parse_args()
    out = HERE / "out" / f"instruct-{args.size}"
    out.mkdir(parents=True, exist_ok=True)
    repo = f"Qwen/Qwen3-TTS-12Hz-{args.size}-CustomVoice"

    if args.fast:
        from faster_qwen3_tts import FasterQwen3TTS
        model = FasterQwen3TTS.from_pretrained(repo, device="cuda", dtype=torch.bfloat16)
        model.warmup()
    else:
        from qwen_tts import Qwen3TTSModel
        model = Qwen3TTSModel.from_pretrained(repo, device_map="cuda:0", dtype=torch.bfloat16, attn_implementation="sdpa")

    manifest = []
    for name, (text, instruct) in CASES.items():
        for seed in range(1, args.seeds + 1):
            torch.manual_seed(seed)
            t = time.perf_counter()
            kw = {"instruct": instruct} if instruct else {}
            wavs, sr = model.generate_custom_voice(text=text, speaker=args.speaker, language="English", **kw)
            audio = np.asarray(wavs[0], dtype=np.float32).reshape(-1)
            path = out / f"{name}-s{seed}.wav"
            sf.write(path, audio, sr)
            manifest.append({"case": name, "seed": seed, "text": text, "instruct": instruct, "file": path.name,
                             "audio_s": round(len(audio) / sr, 2), "synth_s": round(time.perf_counter() - t, 2)})
            print(f"{name} s{seed}: {len(audio) / sr:.2f}s", flush=True)
    (out / "manifest.json").write_text(json.dumps(manifest, indent=2))


if __name__ == "__main__":
    main()
