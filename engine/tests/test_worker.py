"""Runs the worker as a subprocess over its real stdin/stdout protocol."""

import io
import json
import os
import subprocess
import sys
from pathlib import Path

import numpy as np
import pytest
import soundfile as sf

ROOT = Path(__file__).resolve().parents[1]


@pytest.fixture(scope="module")
def worker():
    env = {**os.environ, "PYTHONPATH": str(ROOT), "PYTHONIOENCODING": "utf-8"}
    proc = subprocess.Popen([sys.executable, "-m", "ttsengine.worker"], cwd=ROOT, env=env,
                            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                            text=True, encoding="utf-8")
    ids = iter(range(1, 1000))

    def call(method, **params):
        req_id = next(ids)
        proc.stdin.write(json.dumps({"id": req_id, "method": method, "params": params}) + "\n")
        proc.stdin.flush()
        while True:
            msg = json.loads(proc.stdout.readline())
            if msg.get("id") == req_id:
                return msg

    while json.loads(proc.stdout.readline()).get("event") != "ready":
        pass
    yield call
    call("shutdown")
    proc.wait(timeout=30)


def test_synthesize_overlapping_regions_and_formats(worker, tmp_path):
    text = "Generate an IOSS return,\nthen file it today."
    regions = [
        {"start": 12, "end": 16, "pronunciation": "ˈIɑs"},
        {"start": 0, "end": 16, "pitch": 2},
        {"start": 9, "end": 23, "rate": 0.8, "pauseAfterMs": 300},
        {"start": text.index("today"), "end": text.index("today") + 5, "contour": "rise", "contourSemitones": 5},
    ]
    for ext in ("wav", "flac", "ogg", "mp3"):
        out = tmp_path / f"s.{ext}"
        reply = worker("synthesize", text=text, regions=regions, voice="af_heart", output=str(out),
                       lexicon={"nguyen": "wˈɪn"}, baselineOutput=str(tmp_path / f"b.{ext}") if ext == "wav" else None)
        assert "result" in reply, reply
        assert sf.info(str(out)).duration > 1.5
    r = reply["result"]
    ioss = next(t for t in r["tokens"] if t["text"] == "IOSS")
    assert (ioss["phonemes"], ioss["source"], ioss["charStart"], ioss["charEnd"]) == ("ˈIɑs", "markup", 12, 16)
    today = next(t for t in r["tokens"] if t["text"] == "today")
    assert today["charStart"] == text.index("today")
    assert (ioss["line"], today["line"]) == (0, 1)
    assert len(r["f0Final"]) == len(r["envelope"]) or abs(len(r["f0Final"]) - len(r["envelope"])) <= 2


def test_phonemize_and_errors(worker):
    r = worker("phonemize", text="Loughborough station", lexicon={"loughborough": "lˈʌfbəɹə"})["result"]
    assert r["tokens"][0]["phonemes"] == "lˈʌfbəɹə"
    assert worker("nope")["error"]["message"].startswith("Unknown method")
    assert "error" in worker("synthesize", text="   ", output="x.wav")


def test_reference_recording(worker, tmp_path):
    text = "Here are ten surnames that sound nothing like they look."
    # A stand-in recording: another voice reading the same text with a slower, different rhythm.
    ref = tmp_path / "reading.flac"
    made = worker("synthesize", text=text, regions=[{"start": 9, "end": 12, "rate": 0.5}], voice="am_adam", output=str(ref))
    assert "result" in made, made

    plain = worker("synthesize", text=text, voice="bf_emma", output=str(tmp_path / "plain.wav"))["result"]
    led = worker("synthesize", text=text, voice="bf_emma", output=str(tmp_path / "led.wav"),
                 referenceAudio=str(ref), referenceTiming=1.0, referencePitch=1.0)["result"]
    assert plain["f0Reference"] == [] and any(v for v in led["f0Reference"])
    assert led["duration"] > plain["duration"] + 0.2  # it took on the slower reading
    assert led["warnings"] == []

    # Timing and pitch are followed independently.
    melody = worker("synthesize", text=text, voice="bf_emma", output=str(tmp_path / "melody.wav"),
                    referenceAudio=str(ref), referenceTiming=0, referencePitch=1)["result"]
    assert any(v for v in melody["f0Reference"])
    rhythm = worker("synthesize", text=text, voice="bf_emma", output=str(tmp_path / "rhythm.wav"),
                    referenceAudio=str(ref), referenceTiming=1, referencePitch=0)["result"]
    assert rhythm["duration"] > plain["duration"] + 0.2
    # Without the timing it keeps Kokoro's rhythm (give or take frame rounding).
    assert abs(melody["duration"] - plain["duration"]) < abs(rhythm["duration"] - plain["duration"])

    off = worker("synthesize", text=text, voice="bf_emma", output=str(tmp_path / "off.wav"),
                 referenceAudio=str(ref), referenceTiming=0, referencePitch=0)["result"]
    assert off["f0Reference"] == []

    two_lines = worker("synthesize", text=text + "\nAnd again.", voice="bf_emma", output=str(tmp_path / "two.wav"),
                       referenceAudio=str(ref))["result"]
    assert any("single line" in w for w in two_lines["warnings"])
    missing = worker("synthesize", text=text, voice="bf_emma", output=str(tmp_path / "m.wav"),
                     referenceAudio=str(tmp_path / "nope.wav"))["result"]
    assert any("not found" in w for w in missing["warnings"])
    wrong = worker("synthesize", text="Thanks!", voice="bf_emma", output=str(tmp_path / "w.wav"),
                   referenceAudio=str(ref))["result"]
    assert any("may not be a reading of this text" in w for w in wrong["warnings"])


def _words(result):
    return [t for t in result["tokens"] if t["start"] is not None and t["source"] != "punct"]


def test_reference_reading_timings_follow_the_warped_audio(worker, tmp_path):
    text = "Here are ten surnames that sound nothing like they look."
    ref = tmp_path / "reading.wav"
    made = worker("synthesize", text=text, regions=[{"start": 0, "end": 12, "rate": 0.5, "pauseAfterMs": 400}],
                  voice="am_adam", output=str(ref))["result"]
    led = worker("synthesize", text=text, voice="bf_emma", output=str(tmp_path / "led.wav"), referenceAudio=str(ref))["result"]
    words = _words(led)
    assert all(a["end"] <= b["start"] + 1e-6 for a, b in zip(words, words[1:]))
    assert words[-1]["end"] <= led["duration"] + 1e-6
    # The word times are the recording's, not Kokoro's own: "surnames" comes after the long pause.
    surnames = lambda r: next(t["start"] for t in _words(r) if t["text"] == "surnames")
    assert surnames(led) == pytest.approx(surnames(made), abs=0.1)


def test_line_gap_sentence_pauses_and_breaths(worker, tmp_path):
    text = "One sentence here. Another one.\nNext line."
    base = worker("synthesize", text=text, output=str(tmp_path / "a.wav"))["result"]
    more = worker("synthesize", text=text, output=str(tmp_path / "b.wav"), lineGapMs=700, sentencePauseMs=300)["result"]
    assert more["duration"] - base["duration"] == pytest.approx(0.5 + 0.3, abs=0.03)
    breathy = worker("synthesize", text=text, output=str(tmp_path / "c.wav"), breaths="natural")["result"]
    assert breathy["duration"] > base["duration"] + 0.5
    assert "error" not in worker("synthesize", text=text, output=str(tmp_path / "d.wav"), breaths="nonsense")


def test_hello_describes_engine_capabilities_and_voices(worker):
    r = worker("hello")["result"]
    assert (r["protocol"], r["engine"], r["sampleRate"]) == (2, "kokoro", 24000)
    assert r["capabilities"]["phonemes"] is True and r["capabilities"]["wordTimings"] == "exact"
    emma = next(v for v in r["voices"] if v["id"] == "bf_emma")
    assert emma == {"id": "bf_emma", "name": "Emma", "language": "en-GB", "gender": "female", "kind": "builtin"}
    assert "mp3" in r["formats"]


def test_unknown_backend_is_rejected():
    env = {**os.environ, "PYTHONPATH": str(ROOT), "PYTHONIOENCODING": "utf-8"}
    proc = subprocess.run([sys.executable, "-m", "ttsengine.worker", "--backend", "nope"], cwd=ROOT, env=env,
                          capture_output=True, text=True, timeout=60)
    assert proc.returncode == 2 and "invalid choice" in proc.stderr


class _NoReferenceBackend:
    """A backend that cannot follow a reference recording, without loading any model."""
    name = "fake"
    sample_rate = 24000
    default_voice = "v"

    def __init__(self):
        self.calls = []

    def capabilities(self):
        return {"referenceProsody": False}

    def synthesize_docs(self, docs, *, reference=None, prosody=True, **args):
        from ttsengine.engine import SynthResult
        self.calls.append((reference, args["voice"]))
        return SynthResult(np.zeros(2400, np.float32), [], [], np.zeros(8), np.zeros(8), 0.0, 0.0)


def test_reference_is_skipped_with_a_warning_when_the_backend_cannot_follow_it(tmp_path):
    from ttsengine.worker import Worker
    ref = tmp_path / "reading.wav"
    sf.write(str(ref), np.zeros(24000, np.float32), 24000)
    backend = _NoReferenceBackend()
    r = Worker(io.StringIO(), backend).synthesize(
        {"text": "Hello there.", "output": str(tmp_path / "out.wav"), "referenceAudio": str(ref)})
    assert backend.calls == [(None, "v")]  # no reference passed; the backend's default voice
    assert any("fake engine cannot follow" in w for w in r["warnings"])
    assert sf.info(str(tmp_path / "out.wav")).duration == pytest.approx(0.1)
