"""Speech backends the worker can drive. A backend loads its models, lists its voices, says which
controls it honours (capabilities) and synthesises parsed lines into a SynthResult.

Kokoro is the only backend so far; it supports every control. A backend without some of them (no
phoneme input, no duration or pitch hooks) reports that here, so the app can disable those controls
rather than have them silently ignored.
"""

from __future__ import annotations

from typing import Callable, Protocol

from . import markup
from .engine import SAMPLE_RATE, VOICES, Engine, SynthResult
from .markup import Document
from .prosody import Reference


class Backend(Protocol):
    name: str
    sample_rate: int
    default_voice: str

    def load(self, log: Callable[[str], None]) -> None:
        """Loads the models (downloading them if needed); called once before any request."""

    def voices(self) -> list[dict]:
        """{id, name, language, gender, kind} for each voice."""

    def capabilities(self) -> dict:
        """Which controls this backend honours; see KokoroBackend.capabilities for the keys."""

    def synthesize_docs(self, docs: list[Document], *, reference: Reference | None = None, prosody: bool = True,
                        **args) -> SynthResult:
        """Synthesises lines (one Document each). args: voice, speed, lexicon, global_pitch, global_range,
        line_gap, breaths."""

    def phonemize(self, text: str, voice: str, lexicon: dict[str, str]) -> dict:
        """Dictionary pronunciation of plain text, word by word: {phonemes, tokens, warnings}."""


class KokoroBackend:
    name = "kokoro"
    sample_rate = SAMPLE_RATE
    default_voice = "af_heart"

    def __init__(self, device: str = "cpu"):
        self.device = device
        self.engine: Engine | None = None

    def load(self, log: Callable[[str], None]) -> None:
        log("Loading Kokoro model (downloads ~330 MB if not already cached)...")
        self.engine = Engine(self.device)
        self.engine.pipeline(self.default_voice)  # load G2P now rather than on the first request

    def voices(self) -> list[dict]:
        return [_describe_voice(v) for v in VOICES]

    def capabilities(self) -> dict:
        return {
            "phonemes": True,  # pronunciation regions and the lexicon (phoneme input)
            "stress": True,
            "regionPitch": True,
            "regionRate": True,
            "contour": True,
            "pitchRange": True,
            "energy": True,
            "pauses": True,
            "volume": True,
            "referenceProsody": True,  # follows a reference recording's timing and pitch
            "wordTimings": "exact",  # exact (from the model), aligned (measured afterwards) or none
            "f0Predicted": True,  # the result carries the model's own pitch curve
            "voiceDesign": False,
            "voiceClone": False,
        }

    def synthesize_docs(self, docs: list[Document], *, reference: Reference | None = None, prosody: bool = True,
                        **args) -> SynthResult:
        return self.engine.synthesize_docs(docs, reference=reference, prosody=prosody, **args)

    def phonemize(self, text: str, voice: str, lexicon: dict[str, str]) -> dict:
        pipe = self.engine.pipeline(voice)
        doc = markup.Document(text, text)
        _, mtokens = pipe.g2p(text)
        warnings: list[str] = []
        infos = self.engine._token_infos(mtokens, doc, lexicon, warnings)
        tokens = [{"text": t.text, "phonemes": t.phonemes, "source": t.source} for t in infos]
        ps = "".join(t.phonemes + (" " if tk.whitespace else "") for t, tk in zip(infos, mtokens)).strip()
        return {"phonemes": ps, "tokens": tokens, "warnings": warnings}


def _describe_voice(voice_id: str) -> dict:
    """Kokoro ids are <accent a|b><gender f|m>_<name>, e.g. bf_emma."""
    return {
        "id": voice_id,
        "name": voice_id[3:].capitalize(),
        "language": "en-GB" if voice_id.startswith("b") else "en-US",
        "gender": "male" if voice_id[1] == "m" else "female",
        "kind": "builtin",
    }


BACKENDS: dict[str, type] = {"kokoro": KokoroBackend}


def create(name: str, device: str | None = None) -> Backend:
    if name not in BACKENDS:
        raise ValueError(f"Unknown backend '{name}'. Use one of: {', '.join(BACKENDS)}")
    cls = BACKENDS[name]
    return cls(device) if device else cls()
