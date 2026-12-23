"""JSON-lines worker driven by Narration Foundry over stdin/stdout.

    python -m ttsengine.worker [--backend kokoro|qwen] [--model-size 0.6b|1.7b] [--device cpu|cuda]

Requests are one JSON object per line: {"id": 1, "method": "synthesize", "params": {...}}.
Responses: {"id": 1, "result": {...}} or {"id": 1, "error": {"message": "..."}}.
Events (no id): {"event": "log", "message": "..."} and {"event": "ready", ...} once the model
has loaded. The protocol owns the real stdout; anything else that writes to stdout (Python or
native code) is redirected to stderr, which the host treats as a log.
"""

from __future__ import annotations

import argparse
import json
import math
import os
import sys
import traceback
from pathlib import Path

import numpy as np
import soundfile as sf

from . import backend as backends
from . import breath, document
from .backend import Backend
from .common import F0_HOP, F0_RATE, LINE_GAP_S, SynthResult
from .prosody import Reference

# 2: hello gains engine and capabilities, and lists voices as objects rather than ids.
PROTOCOL_VERSION = 2
FORMATS = {".wav": ("WAV", "PCM_16"), ".flac": ("FLAC", "PCM_16"), ".ogg": ("OGG", "VORBIS"),
           ".mp3": ("MP3", "MPEG_LAYER_III")}


class Worker:
    def __init__(self, out, backend: Backend):
        self.out = out
        self.backend = backend
        self._references: dict[tuple[str, int], np.ndarray] = {}

    def send(self, msg: dict) -> None:
        self.out.write(json.dumps(msg, ensure_ascii=False, allow_nan=False) + "\n")
        self.out.flush()

    def log(self, message: str) -> None:
        self.send({"event": "log", "message": message})

    # ------------------------------------------------------------------ methods

    def hello(self, _params: dict) -> dict:
        return {"protocol": PROTOCOL_VERSION, "engine": self.backend.name,
                "capabilities": self.backend.capabilities(), "voices": self.backend.voices(),
                "sampleRate": self.backend.sample_rate, "formats": sorted(f.lstrip(".") for f in FORMATS)}

    def synthesize(self, p: dict) -> dict:
        text = p.get("text", "")
        regions = [document.Region.from_json(r) for r in p.get("regions", [])]
        breaths = breath.normalize_mode(p.get("breaths"))
        lines, warnings = document.build(text, regions, sentence_pause_ms=float(p.get("sentencePauseMs") or 0.0),
                                         breaths=breaths != "off")
        if not lines:
            raise ValueError("The sample has no text to speak")
        args = dict(
            voice=p.get("voice") or self.backend.default_voice,
            speed=float(p.get("speed") or 1.0),
            lexicon={k.lower(): v.strip("/") for k, v in (p.get("lexicon") or {}).items()},
            global_pitch=float(p.get("pitch") or 0.0),
            global_range=float(p.get("pitchRange", 1.0) if p.get("pitchRange") is not None else 1.0),
            line_gap=float(p["lineGapMs"]) / 1000 if p.get("lineGapMs") is not None else LINE_GAP_S,
            breaths=breaths,
            take=int(p.get("take") or 0),
            respellings={k.lower(): v for k, v in (p.get("respellings") or {}).items() if v and v.strip()},
            voice_clone=p.get("voiceClone"),
        )
        docs = [ln.doc for ln in lines]
        reference = self._reference(p, docs, warnings)
        try:
            result = self.backend.synthesize_docs(docs, reference=reference, **args)
        except ValueError as e:
            if reference is None:
                raise
            warnings.append(f"The reference recording was not used: {e}.")
            result = self.backend.synthesize_docs(docs, **args)
        result.warnings[:0] = warnings
        out = _write(result.audio, p["output"], self.backend.sample_rate)
        reply = self._describe(result, lines)
        reply["output"] = out
        if p.get("baselineOutput"):
            base = self.backend.synthesize_docs(docs, prosody=False, **args)
            reply["baseline"] = {"output": _write(base.audio, p["baselineOutput"], self.backend.sample_rate),
                                 "duration": base.duration}
        return reply

    def _reference(self, p: dict, docs: list, warnings: list[str]) -> Reference | None:
        """The request's reference recording, or None (with a warning if one was asked for but
        cannot be used). Decoded recordings are cached by path and modification time."""
        path = p.get("referenceAudio")
        def strength(key: str) -> float:
            return min(max(float(p[key]), 0.0), 1.0) if p.get(key) is not None else 1.0
        timing, pitch = strength("referenceTiming"), strength("referencePitch")
        if not path or (timing <= 0 and pitch <= 0):
            return None
        if not self.backend.capabilities().get("referenceProsody"):
            warnings.append(f"The reference recording was not used: the {self.backend.name} engine cannot follow one.")
            return None
        if len(docs) != 1:
            warnings.append("The reference recording was not used: it only works on a single line of text.")
            return None
        try:
            stamp = os.stat(path).st_mtime_ns
        except OSError:
            warnings.append(f"The reference recording was not found: {path}")
            return None
        key = (path, stamp)
        if key not in self._references:
            try:
                self._references = {key: Reference.load(path).audio}  # keep only the latest
            except Exception as e:  # unreadable or unsupported file
                warnings.append(f"The reference recording could not be read: {e}")
                return None
        return Reference(self._references[key], timing=timing, pitch=pitch)

    def design_voice(self, p: dict) -> dict:
        """Speaks p["text"] in a new voice made from p["description"], to clone that voice from (Qwen only)."""
        design = getattr(self.backend, "design_voice", None)
        if design is None or not self.backend.capabilities().get("voiceDesign"):
            raise ValueError(f"The {self.backend.name} engine cannot design voices.")
        description, text = (p.get("description") or "").strip(), (p.get("text") or "").strip()
        if not description or not text:
            raise ValueError("Designing a voice needs a description and a line of text to speak.")
        audio, warnings = design(description, text, take=int(p.get("take") or 0))
        out = _write(audio, p["output"], self.backend.sample_rate)
        return {"output": out, "duration": len(audio) / self.backend.sample_rate, "warnings": warnings}

    def phonemize(self, p: dict) -> dict:
        """Dictionary pronunciation of plain text (lexicon applied), word by word."""
        lexicon = {k.lower(): v.strip("/") for k, v in (p.get("lexicon") or {}).items()}
        return self.backend.phonemize(p.get("text", ""), p.get("voice") or self.backend.default_voice, lexicon)

    def _describe(self, result: SynthResult, lines: list[document.Line]) -> dict:
        tokens = []
        for t in result.tokens:
            char = lines[t.line].orig_range(t.vis) if t.vis else None
            tokens.append({
                "text": t.text, "phonemes": t.phonemes, "source": t.source,
                "start": _num(t.start), "end": _num(t.end), "controls": t.controls,
                "charStart": char[0] if char else None, "charEnd": char[1] if char else None,
                "line": t.line,
            })
        audio = result.audio
        n = len(audio) // F0_HOP
        envelope = np.abs(audio[: n * F0_HOP]).reshape(n, F0_HOP).max(axis=1) if n else np.zeros(0)
        return {
            "duration": result.duration,
            "sampleRate": self.backend.sample_rate,
            "synthSeconds": result.synth_seconds,
            "phonemes": result.phonemes,
            "warnings": list(dict.fromkeys(result.warnings)),
            "tokens": tokens,
            "f0Rate": F0_RATE,
            "f0Predicted": _curve(result.f0_predicted),
            "f0Final": _curve(result.f0_final),
            "f0Reference": _curve(result.f0_reference) if result.f0_reference is not None else [],
            "envelope": [round(float(x), 4) for x in envelope],
        }

    # ------------------------------------------------------------------ loop

    def handle(self, line: str) -> None:
        req_id = None
        try:
            req = json.loads(line)
            req_id = req.get("id")
            method = req.get("method", "")
            if method == "shutdown":
                self.send({"id": req_id, "result": {}})
                raise SystemExit(0)
            fn = {"hello": self.hello, "synthesize": self.synthesize, "phonemize": self.phonemize,
                  "designVoice": self.design_voice}.get(method)
            if fn is None:
                raise ValueError(f"Unknown method '{method}'")
            self.send({"id": req_id, "result": fn(req.get("params") or {})})
        except SystemExit:
            raise
        except Exception as e:  # report every failure to the host rather than dying
            traceback.print_exc(file=sys.stderr)
            self.send({"id": req_id, "error": {"message": str(e) or type(e).__name__, "type": type(e).__name__}})

    def run(self) -> None:
        self.backend.load(self.log)
        self.send({"event": "ready", **self.hello({})})
        for line in sys.stdin:
            if line.strip():
                self.handle(line)


def _num(x):
    return None if x is None else round(float(x), 4)


def _curve(a: np.ndarray) -> list:
    return [None if not math.isfinite(v) or v <= 1 else round(float(v), 1) for v in a]


def _write(audio: np.ndarray, path: str, sample_rate: int) -> str:
    p = Path(path)
    fmt = FORMATS.get(p.suffix.lower())
    if fmt is None:
        raise ValueError(f"Unsupported audio format '{p.suffix}'. Use one of: {', '.join(FORMATS)}")
    p.parent.mkdir(parents=True, exist_ok=True)
    sf.write(str(p), audio, sample_rate, format=fmt[0], subtype=fmt[1])
    return str(p)


def main(argv: list[str] | None = None) -> None:
    ap = argparse.ArgumentParser(prog="python -m ttsengine.worker")
    ap.add_argument("--backend", choices=backends.BACKENDS, default="kokoro")
    ap.add_argument("--model-size", choices=("0.6b", "1.7b"), help="Qwen model size (default 0.6b)")
    ap.add_argument("--device", help="torch device, e.g. cpu or cuda (default: Kokoro cpu, Qwen cuda if available)")
    args = ap.parse_args(argv)
    # Keep the real stdout for the protocol and point fd 1 at stderr, so stray output from
    # libraries (including native ones such as espeak-ng) cannot corrupt the stream.
    proto = os.fdopen(os.dup(1), "w", encoding="utf-8", newline="\n")
    os.dup2(2, 1)
    sys.stdout = sys.stderr
    sys.stdin.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")
    try:
        Worker(proto, backends.create(args.backend, args.device, args.model_size)).run()
    except SystemExit:
        pass


if __name__ == "__main__":
    main()
