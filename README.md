# Narration Foundry

A Windows desktop app for managing text-to-speech samples with precise control over how they
are spoken. Each sample is plain text plus **regions**: highlighted ranges that can override
pronunciation and shape inflection (pitch, glides, expressiveness, rate, pauses, loudness).
Regions can overlap freely, and their effects combine. Audio is generated on the **CPU** with
[Kokoro-82M](https://huggingface.co/hexgrad/Kokoro-82M); no GPU is needed.

The app also includes an **MCP server**, so a coding agent can create and edit projects, look
up pronunciations and render audio.

![Narration Foundry with the sample list, a line of text with its phonemes and a pronunciation region, the pitch and timing view, and the settings of the sample](screenshots/main-dark.png)

## Features

![Overlapping regions in the designer, each drawn in its own lane, in the light theme](screenshots/main-overlapping-light.png)

- **Designer**: the text is laid out with each region tinted behind its words and drawn as a
  bar in its own lane, so overlapping regions stay distinct. Drag to select (snaps to whole
  words; hold Alt for character precision), right-click or press Ctrl+R to add a region, and
  click a bar or tinted word to select it. Clicking the same spot again cycles through
  overlapping regions. Drag the handles at the ends of a selected bar to resize it.
- **Properties panel**: pronunciation (with a dictionary lookup and a clickable phoneme
  palette), stress, pitch, rising/falling contour, expressiveness, rate, pauses before/after,
  volume and energy. One-click styles cover common cases: Emphasise, Rising, Falling, Slower,
  Softer, Flat and others.
- **Live render**: every change re-renders in the background, typically 5–7× faster than real
  time on a desktop CPU. Each word's phonemes are shown under it. Words the dictionary had to
  guess are underlined in red; these are usually the mispronunciations.
- **Pitch and timing view**: the model's predicted pitch (dashed) against the pitch after your
  edits (solid), with the waveform, word timings and the selected region's span. Click it to
  play from that point.
- **Human reading**: record yourself (or anyone) reading a single-line sample, or attach an
  existing recording, and the voice follows its timing and intonation (the recording's melody
  appears dotted in the pitch view). Timing and Pitch sliders set how closely it follows each,
  from 0% to 100% (e.g. your melody with the voice's own rhythm), and regions still apply on top. The built-in recorder shows the text to read, a microphone level
  meter and play-back before you keep a take; takes go in a `recordings` folder next to the
  project. Attached files can be WAV, FLAC, Ogg or MP3, or m4a (e.g. from Windows Voice Recorder)
  and similar, which are converted to WAV. A coding agent can open the recorder for you with the
  MCP server's `record_reading` tool.
- **A/B**: F6 plays the sample with all prosody edits switched off, for comparison.
- **Projects** (`.ttsproj`, readable JSON): load, save, undo/redo, and a project-wide
  pronunciation lexicon. If another program (such as an agent) changes the file, the app
  reloads it automatically.
- **Delivery and pacing**: one-click sample styles (Calm explainer, Excited launch, Trailer,
  Conversational) that write their speed, pitch, pauses and emphasis into the sample, plus
  settings for extra pauses between sentences, the gap between lines, and quiet in-breaths
  before sentences and lines (off, subtle or natural).
- **Export**: a single sample, or every sample into the project's export folder, as WAV, FLAC,
  Ogg Vorbis or MP3.
- **Video timing**: each export also writes `<sample>.words.json` with when every word and line
  is spoken, and optionally SRT / WebVTT subtitles. Give a region a **cue** name (or write
  `{#reveal}` in markup) and its time is exported too, so a video's cuts can follow the script
  instead of hand-copied timings. Cues show as small flags in the designer.
- **Markup import**: type annotated text such as `I didn't say *she* stole it.` and get a sample
  with regions (see Help > Speech reference).
- **Settings** (gear icon or Ctrl+,): light, dark or system theme, the larger Qwen model, and
  links to the settings and speech runtime folders. Help > Keyboard shortcuts lists the keys.

<img src="screenshots/voice-recording-dark.png" alt="The voice recorder, showing the text to read, the microphone level and a finished take" width="500">

## Example

[![10 British Names You're Saying Wrong, on YouTube](https://img.youtube.com/vi/R3OBoAFE8sA/maxresdefault.jpg)](https://youtu.be/R3OBoAFE8sA)

[**10 British Names You're Saying Wrong**](https://youtu.be/R3OBoAFE8sA) is a countdown of
British surnames and place names that sound nothing like they look. All the narration comes from
Narration Foundry. Each name is read twice: once as spelled, with a rising "question" contour,
and once with its real pronunciation set by a region. The project files and build scripts are in
[`showcase/oddly-pronounced-names`](showcase/oddly-pronounced-names).

## Running

Requires Windows 10/11 and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download)
(or publish self-contained, as below).

```sh
dotnet run --project src/NarrationFoundry.App
```

The app starts by asking whether to open a blank project, an example or a recent one. Give it a
`.ttsproj` file on the command line to open that instead.

**First run.** After that the app checks what the speech engine is missing and lists what it
will download, with sizes, before fetching anything into `%LOCALAPPDATA%\NarrationFoundry\runtime`;
nothing is installed system-wide.

1. [uv](https://github.com/astral-sh/uv) 0.13.8, a single exe pinned by version and SHA-256.
2. A portable CPython 3.12, downloaded by uv.
3. The engine's packages from the shipped `engine/uv.lock`, with CPU-only PyTorch.
4. The Kokoro model weights (~330 MB) from Hugging Face.

This is about 610 MB to download (1.2 GB installed) and takes a few minutes. If you cancel,
click the engine status pill to set it up later. Setup is logged to `runtime\engine.log`, as is
the engine (click the pill for its log). The MCP server doesn't ask: it downloads whatever is
missing on first use. Set `NARRATION_FOUNDRY_RUNTIME` to use a
different folder. Deleting the folder resets everything.

To build a distributable folder:

```sh
dotnet publish src/NarrationFoundry.App -c Release -r win-x64 --self-contained -o publish
```

`publish/` then contains `NarrationFoundry.exe`, `NarrationFoundry.Mcp.exe` and the `engine/` folder.

## Connecting an AI agent (MCP)

`NarrationFoundry.Mcp.exe` sits next to `NarrationFoundry.exe` and speaks MCP over stdio. **Connect an AI agent**,
on the toolbar and in the Tools menu, shows the exact command for your install, and can add or remove the server for
Claude Code and Claude Desktop in one click.

<img src="screenshots/mcp-dark.png" alt="The Connect an AI agent window" width="400">

To set it up by hand in Claude Code:

```sh
claude mcp add narration-foundry -- "C:\path\to\NarrationFoundry.Mcp.exe"
```

Or in an `.mcp.json`:

```json
{ "mcpServers": { "narration-foundry": { "command": "C:\\path\\to\\NarrationFoundry.Mcp.exe" } } }
```

Tools: `get_guide`, `list_voices`, `create_project`, `get_project`, `update_project_settings`,
`set_lexicon_entry`, `remove_lexicon_entry`, `get_sample`, `add_sample`, `update_sample`,
`delete_sample`, `add_region`, `update_region`, `delete_region`, `phonemize`, `render_sample`,
`record_reading`, `export_all`, `get_word_timings`, `find_word_times`.

- Samples can be referenced by id or name.
- Regions can be located by `match` text rather than offsets.
- `update_sample` with new text keeps each region attached to its words, even when the text
  changed in several places.
- `render_sample` reports each word's phonemes and flags guessed pronunciations, so an agent
  can check and fix them.
- `record_reading` opens the app's recorder on your screen with the sample's text, waits while
  you record and keep a take, then attaches it so the voice follows your reading.
- `get_word_timings` returns when each word, line and cue of a sample is spoken (rendering it
  first if it changed), and `find_word_times` returns the start of phrases such as
  `"sound effects"`, `"now#2"` (second occurrence) or `"#reveal"` (a cue), so an agent can time
  pictures to the narration. `export_all` lists the words and subtitle files it wrote.

## How it works

```
text + regions ─▶ misaki G2P ─▶ phonemes ─▶ durations ─▶ pitch (F0) + energy ─▶ vocoder ─▶ audio
                  (pronunciations          (rate)       (pitch, contour, range,     (volume)
                   become [word](/IPA/))                 energy edits)
```

The engine (`engine/ttsengine`) comes from the earlier Kokoro workbench experiment. It
re-implements Kokoro's forward pass with hooks between the stages.

- Rate scales the predicted durations, so the pitch predictor adapts to the new timing.
- Pitch, contour and range edit the F0 curve, smoothed so edits don't click.
- Energy offsets the model's energy curve.
- Volume is applied to the waveform.

`document.py` compiles a sample's text and overlapping regions directly into the engine's
per-line documents. The app talks to the engine over JSON lines on stdio (`worker.py`).

| Path | Contents |
|---|---|
| `src/NarrationFoundry.App` | WPF app (designer control, pitch view, view model, theme) |
| `src/NarrationFoundry.Core` | Project model and file format, region-preserving text edits, markup import, runtime installer, engine client |
| `src/NarrationFoundry.Mcp` | MCP server |
| `engine/` | Python engine; `uv run pytest` runs its tests |
| `tests/` | .NET unit tests (`dotnet test`) |

The look, splash and launch screens come from the package
[WhiteLightRising.Foundry.Desktop](https://github.com/stu-smith/FoundryDesktop), which the Foundry Suite's apps share.

## Licence

GPL-3.0-or-later (see [LICENSE](LICENSE)). Kokoro and misaki are Apache-2.0, but misaki falls
back to **espeak-ng (GPL-3.0)** for words that aren't in its dictionary. The engine loads it
in-process, so the project as a whole is GPL.
