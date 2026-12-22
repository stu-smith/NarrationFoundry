"""What every backend shares: result types, audio constants, pause splicing and joining lines.

Nothing here imports a speech model, so the worker can start any backend without the others'
packages installed.
"""

from __future__ import annotations

from dataclasses import dataclass, field

import numpy as np

from . import breath

SAMPLE_RATE = 24000
HOP = 600  # Kokoro duration frame (25 ms)
F0_HOP = HOP // 2
F0_RATE = SAMPLE_RATE / F0_HOP  # 80 F0 frames per second
LINE_GAP_S = 0.2
# Pause placement: how far before the preceding word's end and after the planned cut to look for the
# quietest point, the RMS window used to judge it, and the fade either side of the cut.
PAUSE_SEARCH_BACK = int(0.04 * SAMPLE_RATE)
PAUSE_SEARCH_AHEAD = int(0.15 * SAMPLE_RATE)
PAUSE_RMS_WINDOW = int(0.01 * SAMPLE_RATE)
PAUSE_FADE = int(0.008 * SAMPLE_RATE)


@dataclass
class TokenInfo:
    text: str
    phonemes: str
    source: str  # markup | lexicon | gold | silver | guessed | derived | punct | aligned
    start: float | None = None  # seconds in the final audio
    end: float | None = None
    controls: str = ""
    line: int = 0  # index of the Document (line) the token came from
    vis: tuple[int, int] | None = None  # offsets into that Document's visible text


@dataclass
class SynthResult:
    audio: np.ndarray
    tokens: list[TokenInfo]
    phonemes: list[str]  # one entry per model call (chunk)
    f0_predicted: np.ndarray  # Hz at F0_RATE, NaN in inserted silences; empty if the model has none
    f0_final: np.ndarray
    g2p_seconds: float
    synth_seconds: float
    warnings: list[str] = field(default_factory=list)
    f0_reference: np.ndarray | None = None  # reference contour on the sample's voice, with a reference

    @property
    def duration(self) -> float:
        return len(self.audio) / SAMPLE_RATE

    @property
    def rtf(self) -> float:
        return self.synth_seconds / self.duration if self.duration else 0.0


def quiet_point(audio: np.ndarray, target: int, lo: int, hi: int) -> int:
    """The sample in [lo, hi), searched up to PAUSE_SEARCH_AHEAD past the target, where the audio is
    quietest over a PAUSE_RMS_WINDOW; ties go to the point nearest the target."""
    lo = max(0, lo)
    hi = min(len(audio), hi, target + PAUSE_SEARCH_AHEAD)
    if hi <= lo:
        return int(np.clip(target, 0, len(audio)))
    half = PAUSE_RMS_WINDOW // 2
    padded = np.pad(audio.astype(np.float64) ** 2, (half, half))
    energy = np.concatenate([[0.0], np.cumsum(padded)])
    candidates = np.arange(lo, hi + 1)
    rms = np.sqrt((energy[candidates + 2 * half] - energy[candidates]) / (2 * half))
    nearness = np.abs(candidates - target) / max(hi - lo, 1)
    return int(candidates[np.argmin(rms + 1e-4 * nearness)])


def fade_edges(audio: np.ndarray, pos: int, n: int = 0) -> None:
    """Fades the audio out just before pos and in just after it (in place), so silence spliced in at
    pos never starts or ends mid-waveform."""
    n = n or PAUSE_FADE
    ramp = (0.5 - 0.5 * np.cos(np.linspace(0, np.pi, n))).astype(audio.dtype)  # 0 -> 1
    k = min(n, pos)
    audio[pos - k:pos] *= ramp[::-1][n - k:]
    k = min(n, len(audio) - pos)
    audio[pos:pos + k] *= ramp[:k]


class LineJoiner:
    """Joins synthesised lines with line_gap seconds of silence between them, shifting each line's token
    times onto the joined audio. With breaths on, an in-breath goes in each gap: in the silence the
    model left at the end of one line and the start of the next, the gap only growing if that is too
    short for one."""

    def __init__(self, line_gap: float, breather: breath.Breather):
        self.line_gap = line_gap
        self.breather = breather
        self.audio: list[np.ndarray] = []
        self.f0p: list[np.ndarray] = []
        self.f0f: list[np.ndarray] = []
        self.n = 0  # samples so far
        self.level = 0.0  # speech level of the latest line, for matching breaths to it
        self._breaths: list[tuple[int, int, float]] = []  # (speech onset, quiet samples before it, level)

    def add(self, parts: list[tuple[np.ndarray, np.ndarray, np.ndarray]], tokens: list[TokenInfo],
            level: float) -> None:
        """parts: (audio, f0 predicted, f0 final) for each piece of the line, in order; token times are
        relative to the line's start."""
        if not parts:
            return
        if self.audio:
            gap = int(max(self.line_gap, 0.0) * SAMPLE_RATE)
            if self.breather.on:
                tail = breath.quiet_tail(self.audio[-1], self.level)
                lead = breath.quiet_lead(parts[0][0], level)
                gap = max(gap, int(breath.needed_seconds() * SAMPLE_RATE) - tail - lead)
                self._breaths.append((self.n + gap + lead, tail + gap + lead, self.level))
            self.audio.append(np.zeros(gap, dtype=np.float32))
            nan = np.full(gap // F0_HOP, np.nan, dtype=np.float32)
            self.f0p.append(nan)
            self.f0f.append(nan)
            self.n += gap
        clock = self.n / SAMPLE_RATE
        for t in tokens:
            if t.start is not None:
                t.start += clock
                t.end += clock
        for audio, f0p, f0f in parts:
            self.audio.append(audio)
            self.f0p.append(f0p)
            self.f0f.append(f0f)
            self.n += len(audio)
        self.level = level

    def finish(self) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
        """(audio, f0 predicted, f0 final) of the whole, with the breaths drawn in."""
        if not self.audio:
            raise ValueError("Nothing to say")
        full = np.concatenate(self.audio)
        for onset, room, level in self._breaths:
            self.breather.place(full, onset, room, level)
        return full, np.concatenate(self.f0p), np.concatenate(self.f0f)
