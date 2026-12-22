"""Renders the showcase narration through the Qwen worker, with say-as respellings for its pronunciations.

    python render_showcase.py [--device cpu] [--voice qwen:ryan] [--samples 00-intro,10-leominster]

Writes out/showcase-<device>/<sample>.wav and prints timings and warnings. Not shipped.
"""

from __future__ import annotations

import argparse
import json
import os
import subprocess
import sys
import time
from pathlib import Path

HERE = Path(__file__).parent
ENGINE = HERE.parents[1]
PROJECT = ENGINE.parent / "showcase" / "oddly-pronounced-names" / "narration.ttsproj"

SAY_AS = {
    "leominster": "Lemster", "cholmondeley": "Chumlee", "featherstonehaugh": "Fanshaw", "menzies": "Mingis",
    "marjoribanks": "Marchbanks", "mousehole": "Mowzle", "woolfardisworthy": "Woolsery",
    "happisburgh": "Haze-bruh", "beauchamp": "Beecham", "belvoir": "Beaver",
}


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--device")
    ap.add_argument("--voice", default="qwen:ryan")
    ap.add_argument("--samples", help="comma-separated sample names (default: all)")
    args = ap.parse_args()

    project = json.loads(PROJECT.read_text(encoding="utf-8"))
    out = HERE / "out" / f"showcase-{args.device or 'auto'}"
    out.mkdir(parents=True, exist_ok=True)
    env = {**os.environ, "PYTHONPATH": str(ENGINE), "PYTHONIOENCODING": "utf-8",
           "HF_HOME": os.environ.get("HF_HOME", str(HERE / "hf"))}
    cmd = [sys.executable, "-m", "ttsengine.worker", "--backend", "qwen"] + (["--device", args.device] if args.device else [])
    proc = subprocess.Popen(cmd, cwd=ENGINE, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                            stderr=subprocess.DEVNULL, text=True, encoding="utf-8")
    t0 = time.perf_counter()
    while json.loads(proc.stdout.readline()).get("event") != "ready":
        pass
    print(f"worker ready in {time.perf_counter() - t0:.1f}s", flush=True)

    wanted = set(args.samples.split(",")) if args.samples else None
    total_audio = total_wall = 0.0
    for n, sample in enumerate(project["samples"], 1):
        if wanted and sample["name"] not in wanted:
            continue
        text = sample["text"]
        regions = []
        for r in sample.get("regions", []):
            r = dict(r)
            if r.get("pronunciation"):
                r["sayAs"] = SAY_AS.get(text[r["start"]:r["end"]].strip(" .,?!…").lower())
            regions.append(r)
        params = {"text": text, "regions": regions, "voice": args.voice, "output": str(out / f"{sample['name']}.wav"),
                  "breaths": sample.get("breaths"), "lineGapMs": sample.get("lineGapMs"),
                  "sentencePauseMs": sample.get("sentencePauseMs")}
        t = time.perf_counter()
        proc.stdin.write(json.dumps({"id": n, "method": "synthesize", "params": params}) + "\n")
        proc.stdin.flush()
        while (msg := json.loads(proc.stdout.readline())).get("id") != n:
            pass
        wall = time.perf_counter() - t
        if "error" in msg:
            print(f"{sample['name']}: ERROR {msg['error']['message']}")
            continue
        r = msg["result"]
        total_audio += r["duration"]
        total_wall += wall
        print(f"{sample['name']}: {r['duration']:.1f}s audio in {wall:.1f}s (RTF {wall / r['duration']:.2f})")
        for w in r["warnings"]:
            print(f"    ! {w}")
    print(f"total: {total_audio:.1f}s audio in {total_wall:.1f}s (RTF {total_wall / max(total_audio, 1e-9):.2f})")
    proc.stdin.write(json.dumps({"id": 0, "method": "shutdown"}) + "\n")
    proc.stdin.flush()
    proc.wait(timeout=60)


if __name__ == "__main__":
    main()
