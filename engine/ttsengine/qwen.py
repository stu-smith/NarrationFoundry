"""Qwen3-TTS backend: natural, expressive speech with far less control than Kokoro.

Qwen3-TTS generates speech codes one frame at a time from plain text, so there are no phonemes,
durations or pitch curve to edit. What this backend can still do, it does on the finished audio:

  * words are said as the text, or as a respelling (region say-as, or the request's respellings);
  * word timings come from a forced aligner (Qwen3-ForcedAligner), which the cues, subtitles and
    the pauses and volume below all rely on;
  * pauses are spliced in at the quietest point between the aligned words, volume is a gain over
    the aligned words, and lines are joined (with breaths) as Kokoro's are;
  * the model samples, so a take is seeded from its text, voice, model size and take number: the
    same input gives the same audio on the same device, and another take number gives another
    reading. Each take is aligned and checked, because sampling sometimes stalls, laughs or runs
    on; a bad one is retried with the next seed.

Other controls (pitch, rate, contour, range, energy, stress, phoneme pronunciations, the sample's
speed and pitch) are ignored with a warning; capabilities() reports them as unsupported.

On CUDA the model runs through faster-qwen3-tts (CUDA graphs, ~8x faster than the stock package);
on CPU through qwen-tts. See docs/plans/qwen-tts-engine.md for the measurements behind the numbers.
"""

from __future__ import annotations

import re
import time
import zlib
from dataclasses import dataclass
from typing import Callable

import numpy as np

from . import breath, document, prosody
from .common import (F0_HOP, PAUSE_SEARCH_BACK, SAMPLE_RATE, LineJoiner, SynthResult, TokenInfo, fade_edges,
                     quiet_point)
from .markup import _LINK, Document, Pause
from .prosody import Reference

VOICE_PREFIX = "qwen:"
# (speaker id, display name, language, gender); English speakers first.
SPEAKERS = [
    ("ryan", "Ryan", "en", "male"),
    ("aiden", "Aiden", "en", "male"),
    ("vivian", "Vivian", "zh", "female"),
    ("serena", "Serena", "zh", "female"),
    ("uncle_fu", "Uncle Fu", "zh", "male"),
    ("dylan", "Dylan", "zh", "male"),
    ("eric", "Eric", "zh", "male"),
    ("ono_anna", "Ono Anna", "ja", "female"),
    ("sohee", "Sohee", "ko", "female"),
]
MODEL_SIZES = ("0.6b", "1.7b")
ALIGNER_REPO = "Qwen/Qwen3-ForcedAligner-0.6B"

CHUNK_CHARS = 250  # longer lines are synthesised a few sentences at a time: fewer stalls, cheaper retries
SENTENCE_GAP_S = 0.3  # between chunks of one line (they always break at a sentence end)
LEAD_KEEP_S, TAIL_KEEP_S = 0.12, 0.2  # silence kept before the first and after the last aligned word
MAX_ATTEMPTS = 3
# A take is suspect if: a silence (or non-speech) between words is longer than this,
MAX_WORD_GAP_S = 1.5
# there is this much before the first word or after the last,
MAX_EDGE_S = 1.0
# it is slower than this many characters a second (with 2 s to spare) or faster than the other,
SLOWEST_CPS, FASTEST_CPS = 5.0, 30.0
# or this share of its words were squeezed to nothing (the aligner placing words the take skipped).
MAX_SQUEEZED = 0.3
TOKENS_PER_S = 12  # the model's frame rate; bounds generation so a runaway take stops early
VOLUME_RAMP_S = 0.02


@dataclass
class Word:
    """An aligned word: seconds in its audio, and the visible-text range it stands for."""
    start: float
    end: float
    vis: tuple[int, int]


# ---------------------------------------------------------------------------- text (no model needed)

def _is_word_char(ch: str) -> bool:
    return ch.isalnum() or ch in "'’-"


def line_respellings(doc: Document, respellings: dict[str, str]) -> list[tuple[int, int, str]]:
    """The line's respellings: its say-as regions, then whole words in respellings ({lowercase word:
    text}) that no region already covers. Sorted, non-overlapping (start, end, text) in visible."""
    out = list(doc.respellings)
    if respellings:
        taken = [(a, b) for a, b, _ in out]
        for m in re.finditer(r"[\w'’-]+", doc.visible):
            say = respellings.get(m.group(0).lower())
            if say and not any(a < m.end() and m.start() < b for a, b in taken):
                out.append((m.start(), m.end(), say))
    return sorted(out)


def chunk_ranges(visible: str, limit: int = CHUNK_CHARS) -> list[tuple[int, int]]:
    """Splits a line into runs of whole sentences of up to limit characters (a longer sentence stays whole)."""
    if len(visible) <= limit:
        return [(0, len(visible))]
    cuts = [b for _, b in document.sentence_breaks(visible)]
    sentences, a = [], 0
    for b in cuts:
        sentences.append((a, b))
        a = b + (len(visible[b:]) - len(visible[b:].lstrip()))
    sentences.append((a, len(visible)))
    chunks: list[tuple[int, int]] = []
    for a, b in sentences:
        if chunks and b - chunks[-1][0] <= limit:
            chunks[-1] = (chunks[-1][0], b)
        else:
            chunks.append((a, b))
    return chunks


def spoken_text(visible: str, a: int, b: int, respell: list[tuple[int, int, str]]) -> tuple[str, list[tuple]]:
    """The text to speak for visible[a:b], with respellings substituted. Also returns segments
    (spoken start, spoken end, visible start, visible end, respelled) covering it, to map back."""
    parts, segments, pos, out = [], [], a, 0
    for ra, rb, say in respell:
        if ra < a or rb > b:
            continue
        if ra > pos:
            parts.append(visible[pos:ra])
            segments.append((out, out + ra - pos, pos, ra, False))
            out += ra - pos
        parts.append(say)
        segments.append((out, out + len(say), ra, rb, True))
        out += len(say)
        pos = rb
    if pos < b:
        parts.append(visible[pos:b])
        segments.append((out, out + b - pos, pos, b, False))
    return "".join(parts), segments


def aligner_word_spans(text: str) -> list[tuple[int, int]]:
    """Where in text each word the aligner times is: it splits on whitespace and keeps the pieces with
    letters, digits or apostrophes (qwen_asr's tokenize_space_lang, for space-separated languages)."""
    spans = []
    for m in re.finditer(r"\S+", text):
        kept = [i for i, ch in enumerate(m.group(0)) if ch == "'" or ch.isalnum()]
        if kept:
            spans.append((m.start() + kept[0], m.start() + kept[-1] + 1))
    return spans


def map_words(items: list[tuple[float, float]], spoken: str, segments: list[tuple]) -> list[Word]:
    """Aligned (start, end) times, one per aligner word of spoken, as Words on the visible text. The
    words of one respelling (e.g. "Chum lee") become one Word for the original ("Cholmondeley")."""
    def to_vis(pos: int, end: bool) -> int:
        for sa, sb, va, vb, respelled in segments:
            if sa <= pos < sb or (end and sa < pos <= sb):
                if respelled:
                    return vb if end else va
                return va + (pos - sa)
        return segments[-1][3] if segments else 0

    words: list[Word] = []
    for (s, e), (a, b) in zip(items, aligner_word_spans(spoken)):
        vis = (to_vis(a, False), to_vis(b, True))
        if words and words[-1].vis == vis:  # another word of the same respelling
            words[-1].end = max(words[-1].end, e)
        else:
            words.append(Word(s, max(e, s), vis))
    return words


def take_problems(words: list[Word], duration: float, n_chars: int) -> list[str]:
    """Why a take looks broken (empty if it looks fine). n_chars: length of the text it should say."""
    if not words:
        return ["no words were found in it"]
    problems = []
    if words[0].start > MAX_EDGE_S:
        problems.append(f"it starts {words[0].start:.1f}s late")
    if duration - words[-1].end > MAX_EDGE_S:
        problems.append(f"it runs on {duration - words[-1].end:.1f}s after the last word")
    gaps = [b.start - a.end for a, b in zip(words, words[1:])]
    if gaps and max(gaps) > MAX_WORD_GAP_S:
        problems.append(f"it stalls for {max(gaps):.1f}s mid-line")
    if duration > n_chars / SLOWEST_CPS + 2:
        problems.append(f"it is too long for its text ({duration:.1f}s)")
    if words[-1].end - words[0].start < n_chars / FASTEST_CPS:
        problems.append("it is too short for its text")
    squeezed = sum(w.end - w.start < 0.03 for w in words)
    if len(words) >= 4 and squeezed / len(words) > MAX_SQUEEZED:
        problems.append("words seem to be missing")
    return problems


# ---------------------------------------------------------------------------- audio edits (no model needed)

def insert_pauses(audio: np.ndarray, words: list[Word], pauses: list[Pause], breather: breath.Breather,
                  level: float) -> np.ndarray:
    """Splices each pause's silence in at the quietest point after the last word before it (in place on
    words' times). A breath pause is lengthened to hold a breath."""
    inserts = []  # (sample position, n samples, breath)
    for pause in pauses:
        before = [w for w in words if w.vis[1] <= pause.offset]
        after = [w for w in words if w.vis[0] >= pause.offset]
        pos = 0
        if before:
            end = int(before[-1].end * SAMPLE_RATE)
            limit = int(after[0].start * SAMPLE_RATE) if after else len(audio)
            pos = quiet_point(audio, end, end - PAUSE_SEARCH_BACK, max(limit, end))
        seconds = breather.pause_seconds(pause.seconds) if pause.breath else pause.seconds
        if seconds > 0:
            inserts.append((pos, int(seconds * SAMPLE_RATE), pause.breath))
    audio = audio.copy()
    for pos, _, _ in inserts:
        fade_edges(audio, pos)
        for w in words:  # a cut moved back into a word's tail ends that word there
            if w.start * SAMPLE_RATE < pos < w.end * SAMPLE_RATE:
                w.end = pos / SAMPLE_RATE
    inserts.sort(key=lambda x: x[0])
    silences = [breather.silence(n, level) if is_breath else np.zeros(n, dtype=np.float32)
                for _, n, is_breath in inserts]
    for (pos, n, _), silence in reversed(list(zip(inserts, silences))):
        audio = np.concatenate([audio[:pos], silence, audio[pos:]])
        for w in words:
            if w.start * SAMPLE_RATE >= pos - 1:
                w.start += n / SAMPLE_RATE
                w.end += n / SAMPLE_RATE
    return audio


def apply_volume(audio: np.ndarray, words: list[Word], spans) -> np.ndarray:
    """Each span's volume (dB) as a gain over its aligned words, ramped at the edges; overlaps add up."""
    gain_db = np.zeros(len(audio))
    ramp = int(VOLUME_RAMP_S * SAMPLE_RATE)
    for span in spans:
        if not span.controls.vol:
            continue
        hit = [w for w in words if span.start < w.vis[1] and span.end > w.vis[0]]
        if not hit:
            continue
        a, b = int(hit[0].start * SAMPLE_RATE), int(hit[-1].end * SAMPLE_RATE)
        shape = np.ones(b - a + 2 * ramp)
        shape[:ramp] = np.linspace(0, 1, ramp)
        shape[len(shape) - ramp:] = np.linspace(1, 0, ramp)
        lo, hi = a - ramp, b + ramp
        cut_lo, cut_hi = max(0, -lo), max(0, hi - len(audio))
        gain_db[max(lo, 0):min(hi, len(audio))] += span.controls.vol * shape[cut_lo:len(shape) - cut_hi]
    return audio if not gain_db.any() else (audio * 10 ** (gain_db / 20)).astype(np.float32)


# ---------------------------------------------------------------------------- the backend

class QwenBackend:
    name = "qwen"
    sample_rate = SAMPLE_RATE
    default_voice = VOICE_PREFIX + "ryan"

    def __init__(self, device: str | None = None, model_size: str = "0.6b"):
        if model_size not in MODEL_SIZES:
            raise ValueError(f"Unknown Qwen model size '{model_size}'. Use one of: {', '.join(MODEL_SIZES)}")
        self.device = device
        self.model_size = model_size
        self.tts = None
        self.aligner = None
        self.log: Callable[[str], None] = lambda _: None

    @property
    def repo(self) -> str:
        return f"Qwen/Qwen3-TTS-12Hz-{self.model_size.upper()}-CustomVoice"

    def load(self, log: Callable[[str], None]) -> None:
        import torch
        self.log = log
        self.device = self.device or ("cuda" if torch.cuda.is_available() else "cpu")
        cuda = self.device.startswith("cuda")
        log(f"Loading {self.repo} on {'the GPU' if cuda else 'the CPU'}...")
        repo = local_repo(self.repo)
        if cuda:
            from faster_qwen3_tts import FasterQwen3TTS
            self.tts = FasterQwen3TTS.from_pretrained(repo, device=self.device, dtype=torch.bfloat16)
            log("Preparing CUDA graphs...")
            self.tts.warmup()
        else:
            from qwen_tts import Qwen3TTSModel
            self.tts = Qwen3TTSModel.from_pretrained(repo, device_map="cpu", dtype=torch.float32,
                                                     attn_implementation="sdpa")
        log(f"Loading {ALIGNER_REPO}...")
        from qwen_asr import Qwen3ForcedAligner
        self.aligner = Qwen3ForcedAligner.from_pretrained(local_repo(ALIGNER_REPO), device_map=self.device,
                                                          dtype=torch.bfloat16 if cuda else torch.float32)

    def voices(self) -> list[dict]:
        return [{"id": VOICE_PREFIX + sid, "name": name, "language": lang, "gender": gender, "kind": "builtin"}
                for sid, name, lang, gender in SPEAKERS]

    def capabilities(self) -> dict:
        return {
            "phonemes": False, "stress": False, "regionPitch": False, "regionRate": False, "contour": False,
            "pitchRange": False, "energy": False, "pauses": True, "volume": True, "referenceProsody": False,
            "wordTimings": "aligned", "f0Predicted": False, "voiceDesign": False, "voiceClone": False,
            "respellings": True, "takes": True,
        }

    def phonemize(self, text: str, voice: str, lexicon: dict[str, str]) -> dict:
        raise ValueError("The qwen engine has no phonemes: it reads text (use say-as respellings to change how a word is said).")

    # ------------------------------------------------------------------ synthesis

    def synthesize_docs(self, docs: list[Document], *, reference: Reference | None = None, prosody: bool = True,
                        voice: str | None = None, speed: float = 1.0, lexicon: dict[str, str] | None = None,
                        global_pitch: float = 0.0, global_range: float = 1.0, line_gap: float = 0.2,
                        breaths: str = "off", take: int = 0, respellings: dict[str, str] | None = None,
                        ) -> SynthResult:
        speaker = self._speaker(voice or self.default_voice)
        male = next(g for sid, _, _, g in SPEAKERS if sid == speaker) == "male"
        warnings: list[str] = []
        self._warn_unsupported(docs, speed, global_pitch, global_range, lexicon or {}, respellings or {}, warnings)
        breather = breath.Breather(breaths if prosody else "off", breath.seed_for([d.visible for d in docs], voice),
                                   SAMPLE_RATE, male=male)
        joiner = LineJoiner(line_gap, breather)
        tokens: list[TokenInfo] = []
        spoken_all: list[str] = []
        t_syn = 0.0

        for line_no, doc in enumerate(docs):
            respell = line_respellings(doc, respellings or {})
            pieces, words, local = [], [], 0.0
            for a, b in chunk_ranges(doc.visible):
                spoken, segments = spoken_text(doc.visible, a, b, respell)
                if not any(ch.isalnum() for ch in spoken):
                    continue
                t0 = time.perf_counter()
                audio, chunk_words = self._take(spoken, segments, speaker, take, line_no, warnings)
                t_syn += time.perf_counter() - t0
                spoken_all.append(spoken)
                lo = max(0, int((chunk_words[0].start - LEAD_KEEP_S) * SAMPLE_RATE)) if chunk_words else 0
                hi = min(len(audio), int((chunk_words[-1].end + TAIL_KEEP_S) * SAMPLE_RATE)) if chunk_words else len(audio)
                audio = audio[lo:hi]
                if pieces:
                    pieces.append(np.zeros(int(SENTENCE_GAP_S * SAMPLE_RATE), dtype=np.float32))
                    local += SENTENCE_GAP_S
                for w in chunk_words:
                    w.start, w.end = w.start - lo / SAMPLE_RATE + local, w.end - lo / SAMPLE_RATE + local
                pieces.append(audio)
                words += chunk_words
                local += len(audio) / SAMPLE_RATE
            if not pieces:
                continue
            audio = np.concatenate(pieces)
            level = breath.speech_rms(audio)
            if prosody:
                audio = insert_pauses(audio, words, doc.pauses, breather, level)
                audio = apply_volume(audio, words, doc.spans)
            f0 = prosody_pitch(audio)
            tokens += [TokenInfo(doc.visible[w.vis[0]:w.vis[1]], "", "aligned", w.start, w.end, line=line_no, vis=w.vis)
                       for w in words]
            line_tokens = tokens[len(tokens) - len(words):]
            joiner.add([(audio, np.full(len(f0), np.nan, dtype=np.float32), f0)], line_tokens, level)

        full, f0p, f0f = joiner.finish()
        return SynthResult(full, tokens, spoken_all, f0p, f0f, 0.0, t_syn, warnings)

    def _speaker(self, voice: str) -> str:
        sid = voice[len(VOICE_PREFIX):] if voice.startswith(VOICE_PREFIX) else voice
        if sid not in {s for s, *_ in SPEAKERS}:
            raise ValueError(f"Unknown qwen voice '{voice}'. Use one of: "
                             + ", ".join(VOICE_PREFIX + s for s, *_ in SPEAKERS))
        return sid

    def _take(self, spoken: str, segments, speaker: str, take: int, line_no: int,
              warnings: list[str]) -> tuple[np.ndarray, list[Word]]:
        """Generates and aligns a take of spoken, retrying with the next seed while it looks broken."""
        best = None
        max_tokens = min(int(TOKENS_PER_S * (len(spoken) / SLOWEST_CPS + 3)), 1800)
        for attempt in range(MAX_ATTEMPTS):
            seed = zlib.crc32(f"{spoken}|{speaker}|{self.model_size}|{take}|{attempt}".encode("utf-8"))
            audio = self._generate(spoken, speaker, seed, max_tokens)
            words = map_words(self._align(audio, spoken), spoken, segments)
            problems = take_problems(words, len(audio) / SAMPLE_RATE, len(spoken))
            if not problems:
                return audio, words
            self.log(f"Line {line_no + 1}: take {take} attempt {attempt + 1} of \"{_clip(spoken)}\" rejected "
                     f"({'; '.join(problems)})")
            if best is None or len(problems) < len(best[2]):
                best = (audio, words, problems)
        audio, words, problems = best
        warnings.append(f"Line {line_no + 1}: every take of \"{_clip(spoken)}\" looked flawed "
                        f"({'; '.join(problems)}). Try another take.")
        return audio, words

    def _generate(self, text: str, speaker: str, seed: int, max_tokens: int) -> np.ndarray:
        import torch
        torch.manual_seed(seed)
        wavs, sr = self.tts.generate_custom_voice(text=text, speaker=speaker, language="English",
                                                  max_new_tokens=max_tokens)
        if sr != SAMPLE_RATE:
            raise RuntimeError(f"Qwen3-TTS produced {sr} Hz audio; expected {SAMPLE_RATE}")
        return np.asarray(wavs[0], dtype=np.float32).reshape(-1)

    def _align(self, audio: np.ndarray, text: str) -> list[tuple[float, float]]:
        result = self.aligner.align(audio=(audio, SAMPLE_RATE), text=text, language="English")[0]
        return [(float(it.start_time), float(it.end_time)) for it in result.items]

    def _warn_unsupported(self, docs, speed, global_pitch, global_range, lexicon, respellings, warnings) -> None:
        if speed != 1.0 or global_pitch or global_range != 1.0:
            warnings.append("The sample's speed, pitch and pitch range need the Kokoro engine; the qwen engine "
                            "ignores them.")
        kinds = {}
        for doc in docs:
            for span in doc.spans:
                c, text = span.controls, doc.visible[span.start:span.end].strip()
                for kind, used in (("Pitch changes", c.pitch), ("Rate changes", c.rate != 1.0),
                                   ("Pitch contours", c.contour), ("Pitch range changes", c.range is not None),
                                   ("Energy changes", c.energy)):
                    if used:
                        kinds.setdefault(kind, text)
        if kinds:
            listed = [f"{kind.lower()} (e.g. on '{_clip(text, 30)}')" for kind, text in kinds.items()]
            listed = ", ".join(listed[:-1]) + " and " + listed[-1] if len(listed) > 1 else listed[0]
            warnings.append(f"{listed[0].upper()}{listed[1:]} need the Kokoro engine; the qwen engine ignores them.")

        # Pronunciations: phonemes the engine cannot use, unless a respelling says the word.
        unsaid = []
        for doc in docs:
            covered = [(a, b) for a, b, _ in line_respellings(doc, respellings)]
            extra = 0
            for m in _LINK.finditer(doc.g2p_text):
                label = m.group(1)
                a = m.start() - extra
                extra += len(m.group(0)) - len(label)
                if not any(ra <= a < rb for ra, rb in covered):
                    unsaid.append(label)
            for m in re.finditer(r"[\w'’-]+", doc.visible):
                word = m.group(0)
                if word.lower() in lexicon and word.lower() not in respellings and \
                        not any(ra <= m.start() < rb for ra, rb in covered):
                    unsaid.append(word)
        if unsaid:
            names = ", ".join(f"'{w}'" for w in dict.fromkeys(unsaid))
            warnings.append(f"{names}: pronunciations given as phonemes or stress need the Kokoro engine. "
                            "Add a say-as respelling for the qwen engine, or it says them its own way.")


def local_repo(repo: str) -> str:
    """The repo's folder in the Hugging Face cache, or the repo id if it is not there. Narration Foundry's setup
    fetches the models and runs the worker offline; loading by id would still ask the Hub about the tokenizer
    (transformers 4.57's Mistral regex check), which fails offline."""
    from huggingface_hub import snapshot_download
    try:
        return snapshot_download(repo, local_files_only=True)
    except Exception:  # not cached (e.g. a dev run with no setup): let from_pretrained fetch it
        return repo


def prosody_pitch(audio: np.ndarray) -> np.ndarray:
    """Pitch (Hz) per F0 frame, NaN where unvoiced, for the prosody view."""
    f0 = prosody.pitch(audio, SAMPLE_RATE, F0_HOP).astype(np.float32)
    f0[f0 <= 0] = np.nan
    return f0


def _clip(text: str, n: int = 40) -> str:
    return text if len(text) <= n else text[: n - 1] + "…"
