"""Speech backends the worker can drive. A backend loads its models, lists its voices, says which
controls it honours (capabilities) and synthesises parsed lines into a SynthResult.

Kokoro supports every control. Qwen3-TTS (qwen.py) has no phoneme input and no duration or pitch
hooks, and reports that here, so the app can disable those controls rather than have them silently
ignored. Backends are imported only when created, so each needs only its own packages.
"""

from __future__ import annotations

from typing import TYPE_CHECKING, Callable, Protocol

from . import markup
from .common import SAMPLE_RATE, SynthResult
from .markup import Document
from .prosody import Reference

if TYPE_CHECKING:
    from .engine import Engine

# English voices only: the markup relies on misaki's English G2P.
KOKORO_VOICES = [
    "af_heart", "af_bella", "af_nicole", "af_aoede", "af_kore", "af_sarah", "af_nova",
    "af_sky", "af_alloy", "af_jessica", "af_river",
    "am_michael", "am_fenrir", "am_puck", "am_echo", "am_eric", "am_liam", "am_onyx",
    "am_adam", "am_santa",
    "bf_emma", "bf_isabella", "bf_alice", "bf_lily",
    "bm_george", "bm_fable", "bm_lewis", "bm_daniel",
]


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
        line_gap, breaths, take (which seeded take, for backends that sample), respellings
        ({word: how to spell it so it is said right}, for backends without phoneme input) and voice_clone
        ({"audio": clip, "text": its transcript}, for a voice cloned from a clip)."""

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
        from .engine import Engine
        log("Loading Kokoro model (downloads ~330 MB if not already cached)...")
        self.engine = Engine(self.device)
        self.engine.pipeline(self.default_voice)  # load G2P now rather than on the first request

    def voices(self) -> list[dict]:
        return [_describe_voice(v) for v in KOKORO_VOICES]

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
            "respellings": False,  # says words as say-as respellings (it uses phonemes instead)
            "takes": False,  # sampled, so another take number gives another reading
        }

    def synthesize_docs(self, docs: list[Document], *, reference: Reference | None = None, prosody: bool = True,
                        **args) -> SynthResult:
        args.pop("take", None)  # deterministic: there is only one take
        args.pop("respellings", None)  # phonemes say it exactly
        args.pop("voice_clone", None)  # only Qwen clones voices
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


BACKENDS = ("kokoro", "qwen")


def create(name: str, device: str | None = None, model_size: str | None = None) -> Backend:
    if name == "kokoro":
        return KokoroBackend(device or "cpu")
    if name == "qwen":
        from .qwen import QwenBackend
        return QwenBackend(device, model_size or "0.6b")
    raise ValueError(f"Unknown backend '{name}'. Use one of: {', '.join(BACKENDS)}")
