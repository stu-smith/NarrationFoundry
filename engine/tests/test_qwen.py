"""The Qwen backend's text, alignment and audio logic, without loading a model (runs anywhere), plus
end-to-end tests through the worker that run only where the Qwen packages are installed:

    spikes/qwen-tts/.venv/Scripts/python -m pytest tests/test_qwen.py
"""

import importlib.util
import json
import os
import subprocess
import sys
from pathlib import Path

import numpy as np
import pytest
import soundfile as sf

from ttsengine import breath
from ttsengine.common import SAMPLE_RATE
from ttsengine.document import Region, build
from ttsengine.markup import Pause
from ttsengine.qwen import (QwenBackend, Word, aligner_word_spans, apply_volume, chunk_ranges, insert_pauses,
                            line_respellings, map_words, spoken_text, take_problems)

ROOT = Path(__file__).resolve().parents[1]


def test_short_lines_are_one_chunk_and_long_ones_split_at_sentences():
    assert chunk_ranges("One. Two.") == [(0, 9)]
    text = " ".join(f"Sentence number {i} is here and it goes on for a while." for i in range(12))
    chunks = chunk_ranges(text, limit=120)
    assert len(chunks) > 1 and all(b - a <= 120 for a, b in chunks)
    assert all(text[b - 1] == "." for _, b in chunks)
    assert " ".join(text[a:b] for a, b in chunks) == text  # nothing lost or repeated


def test_respellings_are_spoken_and_map_back_to_the_original_word():
    visible = "Lord Cholmondeley arrived."
    spoken, segments = spoken_text(visible, 0, len(visible), [(5, 17, "Chum lee")])
    assert spoken == "Lord Chum lee arrived."
    times = [(0.1, 0.4), (0.5, 0.7), (0.7, 0.9), (1.0, 1.5)]  # Lord, Chum, lee, arrived
    words = map_words(times, spoken, segments)
    assert [(visible[w.vis[0]:w.vis[1]], w.start, w.end) for w in words] == [
        ("Lord", 0.1, 0.4), ("Cholmondeley", 0.5, 0.9), ("arrived", 1.0, 1.5)]


def test_aligner_words_are_whitespace_pieces_with_letters_digits_or_apostrophes():
    text = "Well-known, don't — 1990s!"
    assert [text[a:b] for a, b in aligner_word_spans(text)] == ["Well-known", "don't", "1990s"]


def test_region_say_as_beats_the_respellings_map_and_matching_ignores_case():
    lines, _ = build("Menzies met menzies.", [Region(0, 7, say_as="Mingis")])
    respell = line_respellings(lines[0].doc, {"menzies": "Menzees"})
    assert respell == [(0, 7, "Mingis"), (12, 19, "Menzees")]


def _words(*spans):
    return [Word(s, e, (i * 10, i * 10 + 5)) for i, (s, e) in enumerate(spans)]


def test_take_problems_catch_stalls_run_ons_and_squeezed_words():
    good = _words((0.1, 0.5), (0.6, 1.0), (1.1, 1.6))
    assert take_problems(good, 1.8, 20) == []
    assert any("stalls" in p for p in take_problems(_words((0.1, 0.5), (45.0, 45.4)), 45.6, 10))
    assert any("runs on" in p for p in take_problems(good, 9.0, 20))
    assert any("too long" in p for p in take_problems(good, 9.0, 20))
    assert any("missing" in p for p in take_problems(_words((0.1, 0.5), (0.6, 0.6), (0.6, 0.6), (0.6, 0.6)), 1.0, 20))
    assert take_problems([], 1.0, 10) == ["no words were found in it"]


def test_pauses_go_between_words_and_shift_later_ones():
    audio = np.concatenate([np.full(SAMPLE_RATE // 2, 0.3, np.float32), np.zeros(SAMPLE_RATE // 10, np.float32),
                            np.full(SAMPLE_RATE // 2, 0.3, np.float32)])
    words = [Word(0.0, 0.5, (0, 5)), Word(0.6, 1.1, (6, 11))]
    out = insert_pauses(audio, words, [Pause(5, 0.4)], breath.Breather("off", 0, SAMPLE_RATE, False), 0.3)
    assert len(out) == len(audio) + int(0.4 * SAMPLE_RATE)
    assert words[0].start == 0.0 and words[1].start == pytest.approx(1.0, abs=0.01)


def test_volume_applies_only_over_the_region_words():
    audio = np.full(SAMPLE_RATE, 0.1, np.float32)
    words = [Word(0.0, 0.4, (0, 5)), Word(0.6, 1.0, (6, 11))]
    lines, _ = build("hello there", [Region(6, 11, volume=6.0)])
    out = apply_volume(audio, words, lines[0].doc.spans)
    assert out[int(0.2 * SAMPLE_RATE)] == pytest.approx(0.1)
    assert out[int(0.8 * SAMPLE_RATE)] == pytest.approx(0.1 * 10 ** (6 / 20), rel=1e-3)


def test_unsupported_controls_and_unsaid_pronunciations_are_reported():
    text = "Lord Cholmondeley and Mr Menzies spoke quickly."
    lines, _ = build(text, [Region(5, 17, pronunciation="ʧˈʌmli"), Region(38, 46, rate=1.3, pitch=2)])
    warnings = []
    QwenBackend()._warn_unsupported([ln.doc for ln in lines], 1.2, 0.0, 1.0, {"menzies": "mˈɪŋɪs"}, {}, warnings)
    text_all = " ".join(warnings)
    assert "speed" in text_all
    assert "Pitch changes (e.g. on 'quickly') and rate changes (e.g. on 'quickly') need the Kokoro engine" in text_all
    assert "'Cholmondeley'" in text_all and "'Menzies'" in text_all
    # With respellings for both, only the controls are left to warn about.
    lines, _ = build(text, [Region(5, 17, pronunciation="ʧˈʌmli", say_as="Chumley")])
    warnings = []
    QwenBackend()._warn_unsupported([ln.doc for ln in lines], 1.0, 0.0, 1.0, {"menzies": "mˈɪŋɪs"},
                                    {"menzies": "Mingis"}, warnings)
    assert warnings == []


# ---------------------------------------------------------------------------- with the model

HAVE_QWEN = all(importlib.util.find_spec(m) for m in ("qwen_tts", "qwen_asr"))
needs_qwen = pytest.mark.skipif(not HAVE_QWEN, reason="the Qwen packages are not installed in this environment")


@pytest.fixture(scope="module")
def worker():
    env = {**os.environ, "PYTHONPATH": str(ROOT), "PYTHONIOENCODING": "utf-8"}
    proc = subprocess.Popen([sys.executable, "-m", "ttsengine.worker", "--backend", "qwen"], cwd=ROOT, env=env,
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
    proc.wait(timeout=60)


def _spoken_words(result):
    return [t for t in result["tokens"] if t["source"] == "aligned"]


@needs_qwen
def test_qwen_hello(worker):
    r = worker("hello")["result"]
    assert r["engine"] == "qwen" and r["capabilities"]["wordTimings"] == "aligned"
    assert r["capabilities"]["phonemes"] is False and r["voices"][0]["id"] == "qwen:ryan"


@needs_qwen
def test_qwen_words_lines_pauses_and_takes(worker, tmp_path):
    text = "The quick brown fox jumps over the lazy dog.\nIt was not amused."
    plain = worker("synthesize", text=text, voice="qwen:ryan", output=str(tmp_path / "a.wav"))["result"]
    words = _spoken_words(plain)
    assert [w["text"] for w in words] == "The quick brown fox jumps over the lazy dog It was not amused".split()
    assert all(a["end"] <= b["start"] + 0.05 for a, b in zip(words, words[1:]))
    assert words[-1]["end"] <= plain["duration"] and {w["line"] for w in words} == {0, 1}
    assert words[3]["charStart"] == text.index("fox")

    again = worker("synthesize", text=text, voice="qwen:ryan", output=str(tmp_path / "b.wav"))["result"]
    assert np.array_equal(sf.read(tmp_path / "a.wav")[0], sf.read(tmp_path / "b.wav")[0])  # same take, same audio
    other = worker("synthesize", text=text, voice="qwen:ryan", take=1, output=str(tmp_path / "c.wav"))["result"]
    assert other["duration"] != plain["duration"] or not np.array_equal(
        sf.read(tmp_path / "a.wav")[0], sf.read(tmp_path / "c.wav")[0])

    fox = text.index("fox")
    paused = worker("synthesize", text=text, voice="qwen:ryan", output=str(tmp_path / "d.wav"),
                    regions=[{"start": fox, "end": fox + 3, "pauseAfterMs": 700}])["result"]
    assert paused["duration"] == pytest.approx(plain["duration"] + 0.7, abs=0.02)
    pw = _spoken_words(paused)
    assert pw[4]["start"] - pw[3]["end"] > 0.65  # the pause is between "fox" and "jumps"


@needs_qwen
def test_qwen_respelling_and_warnings(worker, tmp_path):
    text = "Lord Cholmondeley spoke."
    r = worker("synthesize", text=text, voice="qwen:ryan", output=str(tmp_path / "a.wav"),
               regions=[{"start": 5, "end": 17, "sayAs": "Chumley", "pitch": 3}])["result"]
    assert [w["text"] for w in _spoken_words(r)] == ["Lord", "Cholmondeley", "spoke"]
    assert r["phonemes"] == ["Lord Chumley spoke."]
    assert any(w.startswith("Pitch changes (e.g. on 'Cholmondeley')") for w in r["warnings"])
    assert "error" in worker("phonemize", text="hello")


def test_builtin_and_cloned_voices_are_told_apart(tmp_path):
    backend = QwenBackend()
    aiden = backend._voice("qwen:aiden", None)
    assert (aiden.speaker, aiden.male, aiden.clone_audio) == ("aiden", True, None)
    with pytest.raises(ValueError, match="clip"):
        backend._voice("qwen-clone:abc", None)
    with pytest.raises(ValueError, match="not found"):
        backend._voice("qwen-design:abc", {"audio": str(tmp_path / "missing.wav")})
    with pytest.raises(ValueError, match="Unknown qwen voice"):
        backend._voice("qwen:nobody", None)
    if importlib.util.find_spec("librosa") is None:
        return
    t = np.arange(SAMPLE_RATE * 2) / SAMPLE_RATE
    sf.write(tmp_path / "low.wav", 0.3 * np.sin(2 * np.pi * 110 * t), SAMPLE_RATE)
    sf.write(tmp_path / "high.wav", 0.3 * np.sin(2 * np.pi * 230 * t), SAMPLE_RATE)
    low = backend._voice("qwen-clone:a", {"audio": str(tmp_path / "low.wav"), "text": " Hello. "})
    assert (low.clone_text, low.male, low.speaker) == ("Hello.", True, None)
    assert backend._voice("qwen-clone:b", {"audio": str(tmp_path / "high.wav")}).male is False


def _cached(repo):
    if not HAVE_QWEN:
        return False
    from huggingface_hub import snapshot_download
    try:
        snapshot_download(repo, local_files_only=True)
        return True
    except Exception:
        return False


@pytest.mark.skipif(not _cached("Qwen/Qwen3-TTS-12Hz-0.6B-Base"), reason="the Qwen Base model is not cached")
def test_qwen_clones_a_voice_from_a_clip(worker, tmp_path):
    line = "This is the voice to clone, speaking clearly and steadily."
    worker("synthesize", text=line, voice="qwen:aiden", output=str(tmp_path / "ref.wav"))
    clone = {"audio": str(tmp_path / "ref.wav"), "text": line}
    text = "A different sentence, in the same voice."
    a = worker("synthesize", text=text, voice="qwen-clone:t", voiceClone=clone, output=str(tmp_path / "a.wav"))["result"]
    assert [w["text"] for w in _spoken_words(a)] == "A different sentence in the same voice".split()
    worker("synthesize", text=text, voice="qwen-clone:t", voiceClone=clone, output=str(tmp_path / "b.wav"))
    assert np.array_equal(sf.read(tmp_path / "a.wav")[0], sf.read(tmp_path / "b.wav")[0])  # seeded, as built-in voices are
    xvec = worker("synthesize", text=text, voice="qwen-clone:t", voiceClone={"audio": clone["audio"]}, output=str(tmp_path / "c.wav"))
    assert "result" in xvec  # no transcript: cloned from the sound alone
    missing = worker("synthesize", text=text, voice="qwen-clone:t", output=str(tmp_path / "d.wav"))
    assert "clip" in missing["error"]["message"]


@pytest.mark.skipif(not _cached("Qwen/Qwen3-TTS-12Hz-1.7B-VoiceDesign"), reason="the Qwen VoiceDesign model is not cached")
def test_qwen_designs_a_voice(worker, tmp_path):
    r = worker("designVoice", description="A calm, deep male voice, slow and warm.", text="Hello there. This is my voice.",
               output=str(tmp_path / "v.wav"))["result"]
    audio, sr = sf.read(tmp_path / "v.wav")
    assert sr == SAMPLE_RATE and 1.0 < r["duration"] < 8 and len(audio) == pytest.approx(r["duration"] * SAMPLE_RATE, abs=2)
    assert "error" in worker("designVoice", description="", text="x", output=str(tmp_path / "w.wav"))
