"""Measures the pitch of each demo in ../audio, for the pitch curves the video draws.

Usage: python pitch.py   (render_narration.py runs it)
Writes ../audio/<demo>.pitch.json: {"hop": seconds, "f0": [Hz or null per frame]}. A plain normalised-
autocorrelation tracker, which is plenty for one clean synthetic voice; unvoiced frames are null.
"""
import json
import pathlib
import wave

import numpy as np

HERE = pathlib.Path(__file__).parent
AUDIO = HERE.parent / "audio"
HOP = 0.01
FRAME = 0.04
LOW, HIGH = 65, 420


def read(path):
    with wave.open(str(path)) as w:
        data = np.frombuffer(w.readframes(w.getnframes()), np.int16).astype(np.float32) / 32768
        return data.reshape(-1, w.getnchannels()).mean(axis=1), w.getframerate()


def track(data, rate):
    n, hop = int(FRAME * rate), int(HOP * rate)
    lo, hi = int(rate / HIGH), int(rate / LOW)
    loud = np.sqrt(np.mean(data ** 2)) * 0.35
    f0 = []
    for start in range(0, len(data) - n, hop):
        x = data[start:start + n] - data[start:start + n].mean()
        if np.sqrt(np.mean(x ** 2)) < loud:
            f0.append(None)
            continue
        ac = np.correlate(x, x, "full")[n - 1:]
        energy = np.sqrt(np.cumsum(x[::-1] ** 2)[::-1] * (x ** 2).sum()) + 1e-9   # normalise each lag
        norm = ac / energy[:len(ac)]
        lag = lo + int(np.argmax(norm[lo:hi]))
        if norm[lag] < 0.6:
            f0.append(None)
            continue
        # Parabolic interpolation around the peak
        a, b, c = norm[lag - 1], norm[lag], norm[lag + 1]
        shift = 0.5 * (a - c) / (a - 2 * b + c) if a - 2 * b + c else 0
        f0.append(float(rate / (lag + shift)))
    # Remove octave jumps and single-frame blips with a running median over voiced frames
    out = list(f0)
    for i, v in enumerate(f0):
        if v is None:
            continue
        near = [x for x in f0[max(0, i - 3):i + 4] if x is not None]
        med = float(np.median(near))
        out[i] = round(float(v) if abs(np.log2(v / med)) < 0.4 else med, 1) if len(near) >= 3 else None
    return out


def main():
    for path in sorted(AUDIO.glob("demo-*.wav")):
        data, rate = read(path)
        f0 = track(data, rate)
        (AUDIO / f"{path.stem}.pitch.json").write_text(json.dumps({"hop": HOP, "f0": f0}), encoding="utf-8")
        voiced = [v for v in f0 if v]
        print(f"  {path.stem:20} {len(voiced)} voiced frames, {min(voiced):.0f}-{max(voiced):.0f} Hz")


if __name__ == "__main__":
    main()
