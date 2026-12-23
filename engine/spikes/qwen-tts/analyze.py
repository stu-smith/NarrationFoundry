"""Phase 0 spike: measures Qwen renders with the engine's own tools. Run from the engine's venv:

    cd engine && .venv/Scripts/python spikes/qwen-tts/analyze.py spikes/qwen-tts/out/instruct-1.7B

For each render: speech length, median pitch, pitch spread and end glide (YIN, prosody.pitch), and word timings
by DTW against a Kokoro render of the same text (the plan's phase 2 approach). If <file>.align.json exists
(words from a forced aligner, see align.py), the DTW word starts are compared with it. Not shipped.
"""

from __future__ import annotations

import json
import sys
from collections import defaultdict
from pathlib import Path

import numpy as np
import soundfile as sf

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from ttsengine import prosody  # noqa: E402
from ttsengine.engine import Engine  # noqa: E402

KOKORO_VOICE = "am_michael"
FPS = prosody.SAMPLE_RATE / prosody.FEAT_HOP  # 100 MFCC frames per second
F0_FPS = prosody.SAMPLE_RATE / prosody.F0_HOP  # 80 pitch frames per second


def semitones(f0: np.ndarray, ref: float) -> np.ndarray:
    return 12 * np.log2(f0 / ref)


def pitch_stats(audio: np.ndarray) -> dict:
    f0 = prosody.pitch(audio)
    voiced = f0[f0 > 0]
    if len(voiced) < 10:
        return {}
    med = float(np.median(voiced))
    st = semitones(voiced, med)
    n = len(st)
    tail, before = st[int(n * 0.8):], st[int(n * 0.5):int(n * 0.8)]
    return {"median_hz": round(med, 1), "spread_st": round(float(np.std(st)), 2),
            "end_glide_st": round(float(np.median(tail) - np.median(before)), 2)}


def speech_seconds(audio: np.ndarray) -> float:
    a, b = prosody._speech_span(audio)
    return (b - a) / FPS


class Aligner:
    """Kokoro render + DTW: word start/end times in another recording of the same text."""

    def __init__(self):
        self.engine = Engine()
        self.cache: dict[str, tuple[np.ndarray, list]] = {}

    def words(self, text: str, audio: np.ndarray) -> list[dict]:
        if text not in self.cache:
            r = self.engine.synthesize(text, voice=KOKORO_VOICE)
            words = [(t.text, t.start, t.end) for t in r.tokens if t.source != "punct" and t.start is not None]
            self.cache[text] = (prosody.mfcc(r.audio), words)
        kfeat, words = self.cache[text]
        warp = prosody.dtw(kfeat, prosody.mfcc(audio))  # Kokoro frame -> fractional Qwen frame

        def at(t: float) -> float:
            i = min(max(int(round(t * FPS)), 0), len(warp) - 1)
            return round(float(warp[i]) / FPS, 3)

        return [{"text": w, "start": at(s), "end": at(e)} for w, s, e in words]


def span(words: list[dict], phrase: str) -> tuple[float, float] | None:
    toks = phrase.lower().split()
    texts = [w["text"].lower() for w in words]
    for i in range(len(texts) - len(toks) + 1):
        if texts[i:i + len(toks)] == toks:
            return words[i]["start"], words[i + len(toks) - 1]["end"]
    return None


def phrase_pitch(audio: np.ndarray, s: float, e: float) -> float | None:
    f0 = prosody.pitch(audio)
    voiced = f0[f0 > 0]
    seg = f0[int(s * F0_FPS):int(e * F0_FPS)]
    seg = seg[seg > 0]
    if len(seg) < 3 or len(voiced) < 10:
        return None
    return round(float(np.median(semitones(seg, np.median(voiced)))), 2)


def main() -> None:
    folder = Path(sys.argv[1])
    manifest = json.loads((folder / "manifest.json").read_text())
    aligner = Aligner()
    rows = defaultdict(list)
    align_err = []
    for m in manifest:
        audio, sr = sf.read(folder / m["file"], dtype="float32")
        assert sr == prosody.SAMPLE_RATE
        words = aligner.words(m["text"], audio)
        row = {"speech_s": round(speech_seconds(audio), 2), **pitch_stats(audio)}
        if sp := span(words, "quite another"):
            row["quite_another_s"] = round(sp[1] - sp[0], 2)
        if sp := span(words, "spoken"):
            row["spoken_st"] = phrase_pitch(audio, *sp)
        ref_path = folder / (m["file"] + ".align.json")
        if ref_path.exists():
            ref = json.loads(ref_path.read_text())
            if len(ref) == len(words):
                align_err += [abs(a["start"] - b["start"]) for a, b in zip(words, ref)]
        rows[m["case"]].append(row)
        (folder / (m["file"] + ".dtw.json")).write_text(json.dumps(words, indent=1))

    keys = ["speech_s", "median_hz", "spread_st", "end_glide_st", "quite_another_s", "spoken_st"]
    print(f"{'case':16}" + "".join(f"{k:>16}" for k in keys))
    for case, rs in rows.items():
        cells = []
        for k in keys:
            vals = [r[k] for r in rs if r.get(k) is not None]
            cells.append(f"{np.mean(vals):9.2f} ±{np.std(vals):4.2f}" if vals else "")
        print(f"{case:16}" + "".join(f"{c:>16}" for c in cells))
    if align_err:
        e = np.array(align_err) * 1000
        print(f"\nDTW vs forced aligner word starts: median {np.median(e):.0f} ms, p90 {np.percentile(e, 90):.0f} ms, "
              f"max {e.max():.0f} ms over {len(e)} words")


if __name__ == "__main__":
    main()
