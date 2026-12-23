# Plan: Qwen3-TTS as a second, "expressive" engine

Offer Qwen3-TTS (0.6B and 1.7B) next to Kokoro-82M. Kokoro stays the default, precise engine. Qwen is the
"sounds human, less control" option: far more natural delivery, voice design and voice cloning, but no phoneme
input and no direct handle on durations or pitch.

Model card and API: https://github.com/QwenLM/Qwen3-TTS (Apache-2.0, package `qwen-tts`).

## Phase 0 results (2026-12-22)

Measured on a Ryzen 7 7800X3D (8 cores), 64 GB RAM, RTX 5080 16 GB, Windows 11, Python 3.12, torch 2.11+cu128.
Spike code and its locked environment: `engine/spikes/qwen-tts/` (`bench.py`, `gen_instruct.py`, `align.py`,
`analyze.py`); `engine/spikes/qwen-tts-fast/` has the faster-qwen3-tts 0.5 benchmark. RTF = seconds to synthesise
one second of audio (lower is better; < 1 is faster than real time).

**Speed and memory** (CustomVoice, speaker Ryan, three lines of 3–23 s):

| Size | Device | Implementation | RTF | Peak memory |
|---|---|---|---|---|
| 0.6B | CPU fp32 | qwen-tts 0.1.1 | 3.43 | 6.8 GB RAM |
| 0.6B | CPU bf16 | qwen-tts 0.1.1 | 2.46 | 4.1 GB RAM |
| 1.7B | CPU fp32 | qwen-tts 0.1.1 | 5.66 | 11.4 GB RAM |
| 0.6B | GPU bf16 | qwen-tts 0.1.1 | 2.10 | 2.6 GB VRAM |
| 0.6B | GPU bf16 | faster-qwen3-tts 0.3.2 (CUDA graphs) | 0.51 | 2.9 GB VRAM |
| 0.6B | GPU bf16 | faster-qwen3-tts 0.5.4 (CUDA graphs) | 0.26 | 2.9 GB VRAM |
| 1.7B | GPU bf16 | faster-qwen3-tts 0.5.4 (CUDA graphs) | 0.29 | 4.7 GB VRAM |

- **The stock package is slow even on a fast GPU** (RTF 2.1, 16% GPU use). It is limited by kernel-launch
  overhead: about 16 small forward passes per 80 ms frame. CUDA graphs
  ([faster-qwen3-tts](https://github.com/andimarafioti/faster-qwen3-tts), MIT) fix that (8× faster). **With CUDA
  graphs, model size barely matters for speed**, so on an NVIDIA GPU 1.7B costs only VRAM and download size.
- CUDA-graph capture adds ~15 s to the first load (warm-up), once per worker start.
- **On CPU, 0.6B runs about 2.5× slower than real time (bf16) and 1.7B about 5.7× slower (fp32).** So the
  caveat should be stronger than "probably needs a GPU": 1.7B on CPU takes ~1 minute per 10 s of speech. 0.6B on
  CPU is slow but usable for short samples. bf16 on CPU is 30% faster than fp32 (Zen 4 has AVX-512 BF16); quality
  still needs checking by ear.
- Blackwell GPUs (RTX 50xx) need a CUDA 12.8+ torch build (cu128 index).

**Install** (Windows, no flash-attn): `qwen-tts` installs and runs cleanly on SDPA attention; flash-attn is not
needed. SoX is only used by the old 25 Hz tokenizer, so the 12 Hz models don't need it (it prints a warning).
Dependency pain:

- `qwen-tts` pins `transformers==4.57.3`; `qwen-asr` (forced aligner) pins `==4.57.6`; faster-qwen3-tts ≥ 0.4 needs
  transformers ≥ 5.15 and its own fork `qwen-tts-hf`, which breaks on transformers 5.24 (pin 5.15.1), and `qwen-asr`
  does not import on transformers 5.
- **One environment that works:** `qwen-tts` + `faster-qwen3-tts==0.3.2` + `qwen-asr`, with a uv override to
  `transformers==4.57.3` (the aligner's output is identical on it). That costs half the speed of 0.5.4 (RTF 0.51 vs
  0.26) but keeps TTS and alignment in one process. Same seed → same audio in 0.3.2 and 0.5.4.
- The venv is ~5 GB, of which the CUDA torch is 4.1 GB.

**Downloads:** 0.6B CustomVoice 2.4 GB, 1.7B CustomVoice 4.3 GB, ForcedAligner 1.8 GB. **Each model repo bundles
its own copy of the 651 MB speech tokenizer**, so adding Base models (cloning) would download it again unless
setup fetches only the weights and shares one tokenizer.

**Output:** 24 kHz mono float, the same as Kokoro, so no resampling.

**Determinism:**

- Same seed, same device and implementation → bit-identical audio (CPU and GPU).
- CPU vs GPU with the same seed → different audio (different lengths). Confirms the device must be in the content key.
- Seeds vary a lot: the same line was 5.0–6.7 s across three seeds (±12%). A "take" (seed) the user can change is a
  feature, not just a cache detail.
- Greedy decoding (`do_sample=False`) is unusable: on GPU it failed to stop (3.7 s line → 14 s at the cap).

**Failed takes:** 2 of 10 long CPU renders stalled mid-line: a 45 s silence/babble after the first sentence (85 s
of audio for a 21 s script), and a 3.8 s gap plus a 1.5 s lead-in. Forced alignment shows these clearly (unrequested
gaps between words, or audio far longer than the words). Sampling can fail on any device.

**Instructions** (1.7B only — **the 0.6B CustomVoice model ignores `instruct`**; the package drops it). Mean of 3
seeds, `out/instruct-1.7B`:

| Instruction | Effect |
|---|---|
| "Speak slowly" | ✗ no change in length (+2%) |
| "Speak quickly" | ✓ 26% shorter, but pitch +5 st too |
| higher pitch | ✓ +5 st, but 20% faster too |
| lower pitch | ✗ no change |
| monotone / animated | weak: spread 4.4 / 5.7 st vs 4.7 |
| question, rising | ✓ end glide +5.4 st (vs +0.9 with "?" alone) |
| statement, falling | ✓ end glide −1.1 st, lower overall |
| slow down two words | ✗ slowed the whole line by 60%; the two words only by 24% |
| raise one word | ✗ raised the whole line; that word unchanged |

Instructions are coarse and tangled (pitch, rate and energy move together), and **sub-phrase control doesn't
work**. Region prosody can only come from post-processing.

**Word timings:** checked against the ends of silent gaps measured in the audio (60 gaps):

| Method | Median error | p90 |
|---|---|---|
| DTW against a Kokoro render (plan's phase 2 idea) | 140 ms | 646 ms |
| Qwen3-ForcedAligner-0.6B | 45 ms | 298 ms |

DTW fails when Qwen's pacing differs a lot from Kokoro's (e.g. 1.1 s off on the slowed line). **The forced aligner
is required**, not optional. It is cheap: 39 files in 17 s on GPU, 0.67 s for 8.7 s of audio on CPU.

**Listening (Stu, 2026-12-22):**

- 0.6B (stock, GPU) is "absolutely fine" and sounded better than 1.7B (faster-qwen3-tts 0.5.4). That compares
  size and implementation at once, on one seed each. Still to check: `qwen-tts-fast/out/fast-0.6B-*` against
  `fast-1.7B-*`, which share an implementation.
- Same implementation (`fast-0.6B` vs `fast-1.7B`): the difference seems to be the speaker more than the size;
  1.7B's Ryan sounds tired on `short.wav`. Both sizes are worth offering.
- The 85 s CPU take (`0.6B-cpu-float32/long.wav`) is laughter, not speech: a failed take, which take validation must
  catch.
- The 1.7B instruction renders are "pretty good": by ear the intonation is there and matches what is asked. So the
  instructions are better than the measured numbers suggest (they are more than pitch and length).

### Plan changes from phase 0

1. Word timings use the forced aligner (moved from phase 7 into phase 2); the DTW approach is dropped.
2. Take validation: align every render. Retry with the next seed if the audio is much longer than the words, or has
   an unrequested gap over ~1.5 s; give up after 3 tries with a warning. Synthesise long lines sentence by
   sentence to make stalls rarer and retries cheaper.
3. A sample gets a `take` number (the seed offset) with "Try another take" in the UI and MCP.
4. Instructions only for what works, on 1.7B: rising/falling endings, faster, higher, animated. Slower and lower
   come from post-processing or are warned about. On 0.6B there are no instructions at all.
5. GPU path uses faster-qwen3-tts 0.3.2 with CUDA graphs, in the same venv as `qwen-tts` and `qwen-asr` (transformers
   override). Revisit 0.5.x (2× faster) if `qwen-asr` gains transformers 5 support.
6. CPU path: bf16 if quality holds up by ear. Default size on a machine without an NVIDIA GPU: 0.6B; offering 1.7B
   there needs the stronger warning ("about a minute per 10 s of speech").

## Why it is not a drop-in

`engine/ttsengine/engine.py` runs Kokoro stage by stage (phonemes → durations → F0/energy → vocoder) and edits
the intermediate values in `_forward`. Nearly every feature depends on that:

| Feature | Kokoro (today) | Qwen3-TTS |
|---|---|---|
| Pronunciation / lexicon | phonemes fed straight in | text only, so needs a respelling |
| Stress | phoneme stress marks | not possible (ignored, with a warning) |
| Rate, pauses | edit `pred_dur` | pauses: cut and insert silence at word times; rate: instruction, or DSP later |
| Pitch, contour, pitchRange | edit F0 before the vocoder | instruction, or DSP later |
| Volume | gain on the output | the same: gain over the region's word span |
| Energy | push on N | not possible |
| Word timings, cues | from durations | forced aligner (Qwen3-ForcedAligner-0.6B), phase 2 |
| Reference reading (timing/pitch) | duration and F0 transfer | not possible; the recording can be a **clone source** instead |
| Prosody graph | predicted and final F0 | final F0 measured from the audio (YIN in `prosody.pitch`) |
| Determinism | deterministic | sampled, so seed it from the content key |

## Model variants

| Variant | Sizes | Use |
|---|---|---|
| CustomVoice | 0.6B, 1.7B | 9 built-in speakers; `instruct` style on **1.7B only** (0.6B ignores it). English natives: **Ryan**, **Aiden** (the others speak English with an accent) |
| VoiceDesign | **1.7B only** | a voice from a text description ("warm, older British woman, slow") |
| Base | 0.6B, 1.7B | clones a voice from ~3 s of audio (+ transcript) |

Model size is a **project setting** (`QwenModelSize`: `0.6b` / `1.7b`, default `0.6b`). **Decision (2026-12-22):
1.7B is hidden by default.** It only becomes selectable after the user enables it in Settings, behind a warning that
it needs an NVIDIA GPU (on CPU it is ~5.7× slower than real time; see phase 0). The Settings text also says that
style instructions and voice design need 1.7B. A project that asks for 1.7B on a machine where it is not enabled
renders with 0.6B and warns. A project set to 0.6B that
uses a designed voice renders it with 1.7B and warns about it, so the project keeps working rather than failing.

## Phase 0: spike (before any product code) — done, see *Phase 0 results*

Throwaway script under `engine/spikes/` (not shipped). On this machine, CPU and (if present) CUDA:

1. Install `qwen-tts` into a scratch uv project on Windows / Python 3.12 **without flash-attn** (`attn_implementation="sdpa"`).
   Check it installs at all, and whether it needs native extras (sox, ffmpeg).
2. Real-time factor for 0.6B and 1.7B CustomVoice on CPU (fp32, and bf16 if it works) and GPU (bf16). This decides
   how strongly to word the GPU caveat, and whether 0.6B on CPU is usable.
3. Output sample rate (expected 24 kHz, the same as Kokoro, so no resampling).
4. Download size of each checkpoint + tokenizer, and peak RAM/VRAM.
5. Is a fixed seed reproducible across runs (CPU)? Across CPU vs GPU? (Expect not; see *Caching*.)
6. How well `instruct` follows "slower", "higher", "rising, like a question" on a **sub-phrase**. Probably only
   whole-line, which decides the region mapping below.
7. Word timings via DTW against a Kokoro render (reuse `prosody.mfcc` / `prosody.dtw`): error against hand-marked
   times on a few lines.

Go/no-go: if 0.6B on CPU is far slower than ~3× real time, ship Qwen as "GPU recommended" for both sizes.

## Phase 1: backend interface in the Python worker — done

Done as planned, except `--model-size`, which arrives with the Qwen backend in phase 2 (`--backend` accepts only
`kokoro` until then). The C# side reads the new hello into `EngineInfo.Engine` / `Capabilities` / `Voices`, which
nothing uses yet (phase 3). A backend without `referenceProsody` skips the reference recording with a warning.

- `engine/ttsengine/backend.py`: a `Backend` protocol with `name`, `voices()`, `capabilities()`,
  `synthesize_docs(docs, **args) -> SynthResult`, `phonemize` (optional).
- `KokoroBackend` wraps the existing `Engine` unchanged. Move the Kokoro-specific bits out of `Worker`
  (`self.engine.pipeline(...)` in `phonemize`, the "Loading Kokoro" log line, the `VOICES` import).
- `python -m ttsengine.worker --backend kokoro|qwen [--model-size 0.6b|1.7b] [--device auto|cpu|cuda]`.
- `hello` gains `engine`, `capabilities` and `voices` as objects (`id`, `name`, `language`, `gender`, `kind`). Bump
  `PROTOCOL_VERSION` to 2; the C# side accepts 1 (Kokoro, implied capabilities) so a stale worker still works.

Capabilities (booleans, with the region properties they gate):

```json
{ "phonemes": true, "stress": true, "regionPitch": true, "regionRate": true, "contour": true,
  "pitchRange": true, "energy": true, "pauses": true, "volume": true, "referenceProsody": true,
  "wordTimings": "exact", "f0Predicted": true, "voiceDesign": false, "voiceClone": false }
```

`wordTimings` is `"exact"` | `"aligned"` | `"none"`. No behaviour change for Kokoro in this phase; existing tests must pass.

## Phase 2: Qwen backend (CustomVoice) — done (Python side)

`engine/ttsengine/qwen.py`, run with `python -m ttsengine.worker --backend qwen [--model-size 1.7b] [--device cpu]`.
Shared result types, pause splicing and line joining moved to `common.py`, so the worker starts without
Kokoro installed. Built as below, with these differences:

- No instructions yet (they work only on 1.7B): a later step.
- Sample speed/pitch/range and region pitch/rate/contour/range/energy give one combined warning. Phoneme pronunciations
  and lexicon words without a respelling give a warning naming the words.
- Protocol additions, Python side only (C# in phases 3 and 5): region `sayAs`, request `respellings`
  ({word: text}) and `take`. Capabilities gain `respellings` and `takes`.
- Rejected takes are logged to the engine log. A line whose 3 takes all look broken keeps the least broken one and
  warns "Try another take".
- `phonemize` returns an error on the qwen engine.
- Measured on the showcase project (12 samples, 167 s): RTF 0.30 on the RTX 5080 including alignment. On CPU, RTF 3.2.
  `engine/spikes/qwen-tts/render_showcase.py` renders it, with say-as respellings for its pronunciations.
- Tests: `engine/tests/test_qwen.py`. The logic tests run anywhere; the worker tests run only where the Qwen packages
  are installed (for now the spike venv).

`engine/ttsengine/qwen.py`, `QwenBackend`:

- **Text in.** The worker renders the document's visible text per line, with lexicon and region `sayAs`
  respellings substituted (see *Pronunciation*). Lines are synthesised separately and joined with `line_gap`,
  as Kokoro's are, so line gaps, sentence pauses and breaths reuse `synthesize_docs`' joining logic.
  Factor that joining out of `Engine.synthesize_docs` so both backends share it.
- **Instruction.** Built per line from: the sample's `delivery` preset (each preset in `DeliveryPresets.cs` gets an
  `instruct` phrase), sample-wide speed/pitch/pitchRange ("speak a little faster", "lower than usual", "very
  animated"), and regions that cover **the whole line** (contour rise → "as a question"). A region covering only
  part of a line can't be steered by an instruction. Apply what can be done in post-processing (below) and warn
  about the rest ("pitch on 'really' needs the Kokoro engine").
- **Seed.** `torch.manual_seed` from a hash of the line's text + instruction + voice + model size, so an unchanged
  line re-renders identically (on the same device) and editing one line doesn't change the others.
- **Word timings (aligned).** Qwen3-ForcedAligner-0.6B on each rendered line (phase 0: DTW against Kokoro was too
  inaccurate). This keeps word timings, cues, subtitles and `find_word_times` working. Tokens get
  `source: "aligned"`. Its resolution is 80 ms and it can emit zero-length words, so clamp and merge.
- **Take validation.** From the alignment: retry with the next seed if the audio is much longer than its words or has
  an unrequested gap over ~1.5 s; give up after 3 tries with a warning. Long lines are synthesised sentence by
  sentence. A sample's `take` number offsets the seed ("Try another take").
- **Post-processing at word times.** `pauseBeforeMs` / `pauseAfterMs`: split at the nearest quiet point
  (`_quiet_point`) and insert silence. `volume`: gain ramp over the region's span. Both are exact enough with aligned
  times.
- **Prosody graph.** `f0Final` = YIN on the output; `f0Predicted` empty (the view already copes with empty curves,
  as for `f0Reference`).
- Speakers: expose all 9, with English natives first. Voice ids are namespaced: `qwen:ryan`, `qwen:aiden`, ...
  Kokoro ids stay bare (`af_heart`) so existing projects are unchanged.

## Phase 3: C# engine routing and model — done

Built as below, with these differences:

- `Voices` is one catalogue of every engine's voices, with Qwen's 9 built-in speakers built in next to Kokoro's, so
  Qwen voice ids are known (and pickable) before the Qwen worker has started. Each worker's hello replaces its
  engine's voices (`Voices.Update`). `SpeechEngines.For(voice)` routes by prefix (`qwen:`, `qwen-design:`,
  `qwen-clone:` → qwen; anything else → kokoro).
- `EngineService.SynthesizeAsync(request)` routes by the request's voice; callers (app, recorder, exporter, MCP) no
  longer hold an `EngineClient`. `PhonemizeAsync` always uses Kokoro (with the default Kokoro voice for a Qwen voice).
  Kokoro's worker drives `State` as before; the Qwen worker starts lazily, logs to the same log and only shows in
  `StatusText` while loading. Changing the model size restarts it (one Qwen model in memory at a time).
- The device is chosen on the C# side (`SpeechEngines.QwenDevice`: cuda if `nvidia-smi.exe` is in System32, else cpu;
  `NARRATION_FOUNDRY_QWEN_DEVICE` overrides) and passed as `--device`, so the content key and the worker agree.
- Until phase 4, the Qwen Python is `<Root>/venv-qwen`, or `NARRATION_FOUNDRY_QWEN_PYTHON` (e.g. the spike venv).
  A missing one fails the render with "The Qwen speech engine is not installed".
- Also added the phase 2 protocol fields on the C# side: `Sample.Take`, `Region.SayAs`, `LexiconEntry.SayAs`
  (`Project.RespellingMap()`), and request `take` / `respellings` / `modelSize` / `device`. They are set only for Qwen
  voices and left out of the JSON otherwise, so **Kokoro content keys are unchanged**. No UI or MCP for them yet
  (phase 5), nor for `QwenModelSize` (with the 1.7B Settings gate, phase 4).
- Tests: `tests/NarrationFoundry.Core.Tests/EngineRoutingTests.cs`. Checked end to end against the spike venv on the
  RTX 5080: lazy start, lexicon respelling, aligned timings and a region pause.

- `Voices` becomes a catalogue fed by each engine's `hello` (keeping the current static Kokoro list as the
  offline fallback, which `Voices.IsKnown` and `SynthesisRequest.For` use before an engine has started). `VoiceInfo`
  gains `Engine`, `Language`, `Kind` (builtin / designed / cloned).
- `EngineService` holds a worker per backend and starts the Qwen worker **lazily**, the first time a Qwen voice is
  rendered. The engine is chosen from the voice id's prefix.
- `EngineInfo` gains `Engine` and `Capabilities`; `SynthesisResult.Tokens[].Source` can be `aligned`.
- `Project.QwenModelSize`; `SynthesisRequest` carries `ModelSize` (and it is part of `ContentKey`).
- **Caching.** `ContentKey` includes the engine, model size and device class (cpu/cuda), since a seeded Qwen
  render is only reproducible on the same device. Moving a project to a GPU machine re-renders Qwen samples once.

## Phase 4: runtime setup — done

Built as below, with these differences:

- The uv project is `engine/qwen/` (shipped as `engine/qwen/`, beside the Kokoro one, so `NARRATION_FOUNDRY_ENGINE`
  still points at both). Extras `cpu` and `cuda` conflict (`[tool.uv] conflicts`) and pick the torch index; `cuda`
  adds faster-qwen3-tts 0.3.2. torch is held to 2.11 in both (the newest on the cu128 index). gradio and flask (the
  packages' demo UIs) are left out with `exclude-dependencies`. 63 packages, 2.97 GB to download for CUDA.
- `UvLock` evaluates markers properly (parentheses, `and`/`or`, and the selected extra), which the conflicting extras
  need: the lock has a third, no-extra fork with PyPI's torch 2.16 that must not be counted.
- GPU detection is `nvidia-smi.exe` in System32 (no process run); it picks both the venv's extra and the worker's
  device. The install marker records the extra, so a CPU venv is redone if a GPU appears.
- Models: setup downloads only the `*.json`, `*.txt` and `*.safetensors` files (`snapshot_download`) and marks each
  repo complete in its cache folder; sizes come from the Hugging Face tree API. 0.6B: 4.34 GB with the aligner;
  1.7B: 6.36 GB. The speech tokenizer is still duplicated per size (682 MB); sharing it waits for phase 6. The
  worker runs with `HF_HUB_OFFLINE=1`, so it never downloads anything itself.
- **1.7B gate:** a machine-wide flag (`<Root>/qwen-1.7b.enabled`, `RuntimeManager.IsLargeQwenEnabled`), so the app and
  the MCP server agree. Settings has "Enable the 1.7B model" (with a confirmation on machines without an NVIDIA GPU).
  The project's Qwen model is picked in the Project tab; 1.7B is listed once enabled. Disabled → the request is
  made at 0.6B with a warning (`SynthesisRequest.Notes`), and the content key follows the size actually used.
- App: rendering, exporting, or choosing a Qwen voice (or model size) that isn't set up offers `SetupWindow` for just
  that component. Auto-renders don't pop up the window; they say how to set it up.
- MCP: `QwenNotSetUpException` names the download size and tells the agent to ask the user to set it up in the app.
- Two traps found installing for real (into the TtsStudio runtime on the RTX 5080; 7.3 GB, ~13 min):
  - huggingface_hub 0.36's symlink check records "supported" before testing, per repo folder, so
    `snapshot_download`'s parallel threads symlinked without the privilege (WinError 1314). Setup runs
    `are_symlinks_supported(<repo folder>)` first; files are then copied, as Kokoro's are.
  - transformers 4.57 asks the Hub whether a tokenizer is Mistral's when loading by repo id, even offline. The
    worker loads from the cached snapshot folder instead (`qwen.local_repo`).

Qwen needs transformers, `qwen-tts` and (for GPU) a CUDA build of PyTorch, while Kokoro's venv is CPU-only and
small. Keep them **separate**:

- New uv project `engine-qwen/` (its own `pyproject.toml` + `uv.lock`, depending on `qwen-tts` and sharing the
  `ttsengine` source through `PYTHONPATH`), installed into `<Root>/venv-qwen`. Kokoro setup is untouched, so users
  who never pick Qwen download nothing extra.
- **GPU detection.** If `nvidia-smi` reports a GPU, sync with a CUDA torch index, otherwise the CPU index. Two lock
  variants via uv's `[tool.uv.sources]` with markers/extras (`--extra cuda` / `--extra cpu`), so `UvLock.RequiredFiles`
  can size either download. Size the CUDA torch wheel honestly in the setup window (4.1 GB installed; cu128 or later, which
  Blackwell GPUs need).
- `RuntimeManager` grows a component per optional engine: `RuntimeComponent.QwenPackages`,
  `QwenModel(size)`. `PlanAsync(engine, size)` sizes them from Hugging Face as it does for Kokoro today.
  Model repos: `Qwen/Qwen3-TTS-12Hz-{0.6B,1.7B}-CustomVoice`, `...-1.7B-VoiceDesign`, `...-{size}-Base`, plus
  `Qwen/Qwen3-TTS-Tokenizer-12Hz`. Fetch only what the chosen size and features need.
- `SetupWindow`: picking a Qwen voice (or the size in Settings) without the component installed opens setup for
  just that component, showing its size and, for 1.7B on a machine without an NVIDIA GPU, the warning:
  *"The 1.7B model will run on the CPU, probably several times slower than real time. 0.6B is recommended on this
  machine."*
- MCP: the first Qwen render without the component fails with an error naming the download size and telling the
  agent to ask the user to install it from the app (don't silently download GBs from an agent call).

## Phase 5: capability gating in the UI and MCP — done

Built as below, plus the controls phases 3–4 left for here (say-as, take, model size). Differences:

- Capabilities are known in C# before a worker starts (`SpeechEngines.Capabilities`, Qwen's as its worker reports
  them) and replaced by each hello. `RegionTools.Ignored(region | sample, caps)` lists what an engine ignores.
- Region editor: on a Qwen voice, Kokoro-only controls are disabled and a note at the top says they are kept and
  why, instead of a tooltip on each (WPF hides tooltips on disabled controls). A "Say as" field sits under the
  phonemes; "Add to lexicon" copies phonemes and/or say-as. The lexicon has a Say as column.
- Sample panel (Qwen): "Take N" with back and "Try another take"; speed, pitch and expressiveness disabled with a
  note; the human-reading section disabled with a note (the recording is kept).
- The pronunciation lookup is disabled for Qwen. The pronunciation panel does not show respelled text; MCP
  `phonemize` does (for a Qwen voice it returns the text as respelled by the lexicon, and which words were).
- MCP: `list_voices` returns `{engines: [{id, name, description, capabilities}], voices}`; `get_sample` gives the
  sample's `engine`, `take` and an `ignored` list per region and for the sample; `sayAs` on `add_region`,
  `update_region` (and `clear`) and `set_lexicon_entry` (phonemes now optional); `take` on `add_sample` and
  `update_sample`; `qwenModelSize` on `update_project_settings`. `get_guide` has an engine table.
- Checked by driving the built MCP server over stdio against a Qwen project (render included). The app UI was
  built but not clicked through.

- Region editor: properties the sample's engine can't honour are shown disabled with a tooltip ("Needs the Kokoro
  engine"). Regions are **kept** in the project, so switching back to Kokoro restores them.
- `phonemize` / the pronunciation panel: for Qwen, show the respelled text, not phonemes.
- MCP `list_voices` returns engine, language, kind and capabilities. `get_guide` gets a section on the Qwen engine
  and the property support table. `render_sample` returns the warnings for ignored properties (it already returns
  warnings).
- Server instructions in `NarrationFoundry.Mcp`: one line saying Qwen voices exist, sound more natural, and ignore
  phoneme-level controls.

## Phase 6: voice design and cloning — done

Built as below, with these differences and findings:

- `Project.Voices` holds `ProjectVoice { id, name, kind (designed | cloned), description, designTake, audio, transcript,
  language }`; samples use them as `qwen-design:<id>` / `qwen-clone:<id>`. Both kinds render the same way: the Base
  model at the project's size cloning the clip (`voices/<name>.wav` beside the project), with the transcript; without
  one, from the speaker embedding alone (`x_vector_only`). The request carries `voiceClone: {audio, text}`; the clip's
  file stamp is in the content key.
- Designing needs 1.7B enabled (as the Settings text says), and VoiceDesign + Base set up. The design clip is retried
  like a take while the aligner finds it broken, then trimmed; the design model is released after each use.
- The worker loads only the aligner at start; CustomVoice, Base and VoiceDesign load on first use, so a project using
  only its own voices never loads CustomVoice. Clone prompts are cached per clip (by modification time): faster-qwen3-tts
  caches by path itself, so its cache is cleared when the clip changes. Breaths for a cloned voice are male or female by
  the clip's median pitch (below 165 Hz is male).
- **Shared tokenizer:** setup fetches each model without `speech_tokenizer/` and hard-links the tokenizer files into it
  from a copy on disk: `Qwen/Qwen3-TTS-Tokenizer-12Hz` if fetched, otherwise any complete model repo's own copy, so
  existing installs download nothing extra. Measured: Base 0.6B + VoiceDesign = 5.67 GB, the tokenizer files one inode.
  `QwenModels` flags (CustomVoice, Base, VoiceDesign) say what a render or setup needs.
- App: Project tab VOICES (rename, play, remove; Design a voice…, Clone a voice…), the sample's "Clone this voice…"
  (clones its human reading with the sample's text as the transcript, and has the sample speak with it). The clone
  dialog shows the consent notice and requires a "this is my voice, or I have permission" tick.
- MCP: `design_voice` (with `replace` + `take` to try another voice), `add_cloned_voice` (file or `fromSample`),
  `remove_voice`; `list_voices(path)` includes the project's voices.
- Measured on the RTX 5080: designing (1.7B load + CUDA graphs + render) 19 s; first clone render 12 s (Base load),
  then like built-in voices. Median pitch of the designed clip 178 Hz, its clones 172–198 Hz (Ryan: 126 Hz).

- **Designed voices** (1.7B VoiceDesign): a project-level list of voices `{ id, name, description, language }` with
  ids `qwen-design:<id>`. Since a description renders a slightly different voice every time, render a short
  reference line with the design model once (seeded), then **clone from that clip** with the Base model for every
  sample. That keeps the voice consistent across samples and lets it run on 0.6B Base too. The clip is stored
  beside the project (`voices/<id>.wav`).
- **Cloned voices** (Base): `qwen-clone:<id>` with a recording + transcript. Reuse `record_reading` / `RecordWindow`
  to capture it, and allow importing a file. Cache the `create_voice_clone_prompt` result per voice in the worker.
- A sample's existing `referenceAudio` can be offered as "Clone this voice" in one click.
- Consent: cloning someone else's voice gets a short notice in the clone dialog.

## Phase 7 (optional, later)

- **Region pitch/rate by DSP**: pitch-shift and time-stretch a region's span (WORLD via `pyworld`, or PSOLA) with
  crossfades at the aligned edges. It sounds worse than Kokoro's native edits, so it's opt-in.
- Other languages: the forced aligner covers 11 languages, so timings would work; the editor's G2P-based features
  (phonemes, lexicon) stay English-only.

## Pronunciation

The lexicon stays IPA for Kokoro. Add an optional `sayAs` respelling:

- `LexiconEntry.SayAs` ("Cholmondeley" → "Chumley") and a region property `sayAs`.
- Qwen substitutes `sayAs` text before synthesis. Kokoro ignores it when phonemes are given and otherwise uses it as
  text, so one entry can serve both engines.
- If a Qwen render covers a lexicon word with no `sayAs`, warn ("'Featherstonehaugh' has phonemes but no respelling;
  Qwen will guess"). The showcase project is a good regression test for this.

## Tests

- Python: backend selection; capability flags; instruction builder (delivery + sample settings + whole-line regions,
  partial regions warn); seed stability (the same line gives the same audio on CPU); DTW timings ordered, within the
  duration and shifted by inserted pauses; `sayAs` substitution. Qwen model tests are marked `slow` and skipped
  when the Qwen venv is absent.
- C#: voice id routing; `ContentKey` changes with model size/engine; protocol v1 compatibility; `UvLock` sizing of
  the CUDA and CPU variants; plan for a missing Qwen component.

## Open questions

1. Real CPU speed of 0.6B: phase 0 decides whether to say "GPU recommended" or "GPU required" for 1.7B, and
   whether 0.6B is a reasonable default on CPU.
2. Does `qwen-tts` install cleanly on Windows without flash-attn? If not, fall back to calling the model through
   plain `transformers`.
3. AMD/Intel GPUs: out of scope (CPU path) unless DirectML/XPU builds of torch prove easy.
4. Should a sample be able to pin its own model size, or is a project setting enough? (Plan: project setting.)
