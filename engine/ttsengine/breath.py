"""Quiet breath sounds for the pauses between sentences and lines.

Real narration has audible in-breaths before most sentences; synthetic speech without them sounds
clinical. A breath here is shaped noise rather than a recording: white noise filtered to the broad,
breathy spectrum of an inhale through the mouth (lower for male voices), under a slow-rise,
quicker-fall envelope. Every breath is drawn from a seeded generator, so the same sample always
gets the same breaths, and each is level-matched to the speech around it.
"""

from __future__ import annotations

import zlib

import numpy as np

# Breath level relative to the speech's RMS, in dB.
LEVELS_DB = {"subtle": -32.0, "natural": -25.0}
MODES = ("off", *LEVELS_DB)
MIN_SECONDS, MAX_SECONDS = 0.32, 0.46
MARGIN_S = 0.06  # silence kept either side of a breath, so it never touches a word


def normalize_mode(mode: str | None) -> str:
    m = (mode or "off").strip().lower()
    return m if m in MODES else "off"


def seed_for(texts: list[str], voice: str) -> int:
    return zlib.crc32(("\n".join(texts) + "|" + voice).encode("utf-8"))


def needed_seconds() -> float:
    """The pause length that always fits a breath and its margins."""
    return MAX_SECONDS + 2 * MARGIN_S


def make(rng: np.random.Generator, sample_rate: int, male: bool) -> np.ndarray:
    """One breath at unit RMS."""
    seconds = rng.uniform(MIN_SECONDS, MAX_SECONDS)
    n = int(seconds * sample_rate)
    noise = rng.standard_normal(n)
    # Spectral shape: a broad bump on a log-frequency axis, plus a little high "air".
    spec = np.fft.rfft(noise)
    f = np.fft.rfftfreq(n, 1 / sample_rate)
    centre = (900.0 if male else 1400.0) * rng.uniform(0.85, 1.15)
    logf = np.log2(np.maximum(f, 20.0) / centre)
    shape = np.exp(-0.5 * (logf / 1.1) ** 2) + 0.15 * np.exp(-0.5 * (np.log2(np.maximum(f, 20.0) / 5000) / 0.8) ** 2)
    shape[f < 120] = 0
    audio = np.fft.irfft(spec * shape, n)
    # Inhale envelope: rises over most of the breath, then falls away quickly.
    t = np.linspace(0, 1, n)
    peak = rng.uniform(0.55, 0.7)
    env = np.where(t < peak, np.sin(0.5 * np.pi * t / peak) ** 2, np.clip(np.cos(0.5 * np.pi * (t - peak) / (1 - peak)), 0, 1) ** 1.5)
    audio *= env
    rms = np.sqrt(np.mean(audio ** 2))
    return (audio / rms if rms > 0 else audio).astype(np.float32)


def speech_rms(audio: np.ndarray) -> float:
    """RMS over the sounding part of the speech (silences would understate it)."""
    a = np.abs(audio)
    loud = audio[a > 0.02 * a.max()] if len(a) and a.max() > 0 else audio
    return float(np.sqrt(np.mean(loud.astype(np.float64) ** 2))) if len(loud) else 0.0


QUIET_DB = -40.0  # below the speech level, audio counts as silence a breath may go in
WINDOW = 240  # 10 ms at 24 kHz


def _quiet_run(audio: np.ndarray, speech_level: float) -> int:
    """Samples of near-silence at the start of audio (in whole windows)."""
    limit = speech_level * 10 ** (QUIET_DB / 20)
    n = len(audio) // WINDOW
    if n == 0 or speech_level <= 0:
        return 0
    rms = np.sqrt(np.mean(audio[: n * WINDOW].astype(np.float64).reshape(n, WINDOW) ** 2, axis=1))
    loud = np.flatnonzero(rms > limit)
    return (loud[0] if len(loud) else n) * WINDOW


def quiet_lead(audio: np.ndarray, speech_level: float) -> int:
    return _quiet_run(audio, speech_level)


def quiet_tail(audio: np.ndarray, speech_level: float) -> int:
    return _quiet_run(audio[::-1], speech_level)


def fill(silence: np.ndarray, breath: np.ndarray, level_db: float, speech_level: float, sample_rate: int) -> None:
    """Places a breath, at level_db below the speech, ending MARGIN_S before the end of the silence
    (in place). A silence too short for the breath and its margins is left as it is."""
    margin = int(MARGIN_S * sample_rate)
    if len(silence) - 2 * margin < len(breath) or speech_level <= 0:
        return
    b = breath * (speech_level * 10 ** (level_db / 20))
    end = len(silence) - margin
    silence[end - len(b):end] += b


class Breather:
    """Breaths for one synthesis: off, or a level and a seeded generator so they repeat exactly."""

    def __init__(self, mode: str | None, seed: int, sample_rate: int, male: bool):
        self.level_db = LEVELS_DB.get(normalize_mode(mode))
        self.rng = np.random.default_rng(seed)
        self.sample_rate = sample_rate
        self.male = male

    @property
    def on(self) -> bool:
        return self.level_db is not None

    def pause_seconds(self, seconds: float) -> float:
        """How long a pause that holds a breath must be."""
        return max(seconds, needed_seconds()) if self.on else seconds

    def silence(self, n: int, speech_level: float) -> np.ndarray:
        """n samples of silence, with a breath in them when breaths are on."""
        out = np.zeros(n, dtype=np.float32)
        if self.on:
            fill(out, make(self.rng, self.sample_rate, self.male), self.level_db, speech_level, self.sample_rate)
        return out

    def place(self, audio: np.ndarray, onset: int, room: int, speech_level: float) -> None:
        """Mixes a breath into audio (in place) to end MARGIN_S before onset, within the room
        samples of quiet before it."""
        if not self.on or room <= 0:
            return
        a = max(0, onset - room)
        segment = self.silence(onset - a, speech_level)
        audio[a:onset] += segment
