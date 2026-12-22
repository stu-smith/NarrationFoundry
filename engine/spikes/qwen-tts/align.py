"""Phase 0 spike: word timings from Qwen3-ForcedAligner-0.6B, as a reference for analyze.py's DTW timings.

    python align.py out/instruct-1.7B

Writes <file>.align.json beside each render in the folder's manifest.json. Not shipped.
"""

from __future__ import annotations

import json
import os
import sys
import time
from pathlib import Path

os.environ.setdefault("HF_HOME", str(Path(__file__).parent / "hf"))
os.environ.setdefault("HF_HUB_DISABLE_TELEMETRY", "1")

import soundfile as sf  # noqa: E402
import torch  # noqa: E402
from qwen_asr import Qwen3ForcedAligner  # noqa: E402


def main() -> None:
    folder = Path(sys.argv[1])
    manifest = json.loads((folder / "manifest.json").read_text())
    model = Qwen3ForcedAligner.from_pretrained("Qwen/Qwen3-ForcedAligner-0.6B", device_map="cuda:0",
                                               dtype=torch.bfloat16)
    t = time.perf_counter()
    for m in manifest:
        audio, sr = sf.read(folder / m["file"], dtype="float32")
        result = model.align(audio=(audio, sr), text=m["text"], language="English")[0]
        words = [{"text": it.text, "start": round(it.start_time, 3), "end": round(it.end_time, 3)} for it in result]
        (folder / (m["file"] + ".align.json")).write_text(json.dumps(words, indent=1))
    print(f"aligned {len(manifest)} files in {time.perf_counter() - t:.1f}s")


if __name__ == "__main__":
    main()
