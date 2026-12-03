# Plan: Narration Foundry features for video production

Ideas from building the Foundry Bundle video (`C:\git\PromoFoundry\youtube`). The main one: that video's timeline
(`build_video.py`'s `NARRATION` table) was built from word timings copied out by hand, and has to be updated by
hand whenever the script changes.

Related plans: `C:\git\PromoFoundry\docs\plans\video-quality-features.md` (captions layer, ducking),
`C:\git\MusicFoundry\docs\plans\video-integration.md` (markers on spoken words).

## Priorities

| # | Feature | Impact | Effort |
|---|---------|--------|--------|
| 1 | Word timings export | Very high (unlocks captions and auto-timing) | Small |
| 2 | Cue markers in the text | High | Small–medium |
| 3 | Delivery presets | Medium | Small |
| 4 | Breaths between sentences | Medium | Medium |
| 5 | Subtitle export (SRT / VTT) | Medium | Small |

## 1. Word timings export

**Most of the data is already there.** The engine records `TokenInfo.start` / `end` (seconds in the final audio)
for every token (`engine/ttsengine/engine.py`), and they arrive in C# as `SynthesisResult.Tokens`
(`List<TokenTiming>` in `NarrationFoundry.Core/Engine/Protocol.cs`). Nothing writes them out.

**Output.** Beside each exported audio file, write `<sample>.words.json`:

```json
{
  "sample": "04-soundfx",
  "audio": "04-soundfx.wav",
  "duration": 23.58,
  "words": [
    { "text": "Ask", "start": 15.28, "end": 15.52, "line": 0, "charStart": 212, "charEnd": 215 }
  ],
  "lines": [ { "start": 0.0, "end": 6.1 } ]
}
```

- Words, not tokens: merge tokens that make up one written word (contractions, hyphenation) using the `vis`
  offsets into the visible text, and drop punctuation tokens (but keep the punctuation attached to the
  preceding word's `text`, which captions need).
- Times must include inserted pauses (`pauseBeforeMs` / `pauseAfterMs`) and the gaps between lines, which is
  how they come out of the final audio already. Add a check that the last word ends within the duration.
- Reference-audio (human reading) samples follow the recording's timing, so their timings come out after that
  warping. Verify this.

**Where.** `Exporter.ExportAllAsync` and the single-sample export: a project setting `ExportWordTimings`
(default on). The App's export does the same.

**MCP.**

- `export_all` returns each sample's words file path.
- New `get_word_timings(path, sample)`: renders if needed and returns the words JSON, so an agent can time
  pictures to words without parsing files.
- New `find_word_times(path, sample, phrases[])`: returns the start time of each phrase (first match, or the
  nth with `"phrase#2"`). This is exactly what `build_video.py`'s cue table needs.

**Tests.** A sample with pauses and two lines: words are ordered, non-overlapping, within the duration, and the
pause shifts later words by its length.

## 2. Cue markers in the text

A zero-width region property `cue: "name"` (or markup like `{#reveal}`) placed at a point in the text.
Exported in the words JSON as `"cues": { "reveal": 12.85 }`. The script then carries its own cue points, so
`build_video.py` (or Promo Foundry directly) reads `cues` instead of a hand-kept table. Show cues in the
editor as small flags in the annotated text view.

## 3. Delivery presets

Sample-level `Delivery` presets that set voice speed, pitch range and default emphasis style:

| Preset | Speed | Pitch range | Notes |
|--------|-------|-------------|-------|
| Calm explainer | 0.95 | 0.9 | longer sentence pauses |
| Excited launch | 1.08 | 1.5 | emphasis preset stronger (+3 st) |
| Trailer | 0.85 | 1.2 | lower pitch -2, long pauses before key phrases |
| Conversational | 1.0 | 1.2 | shorter line gaps |

Presets write explicit values into the sample (so the project stays deterministic and editable), and are
listed by `get_guide`.

## 4. Breaths

Optional, quiet breath sounds in the pause before a sentence or line (`Breaths`: `off`, `subtle`, `natural`),
taken from a few bundled breath samples per voice gender, level-matched to the speech and seeded per sample.
Real narration has them, and they make synthetic narration sound much less clinical. Breaths must not move word
timings unless they lengthen a pause. If they do, the timings include it.

## 5. Subtitle export

From the same word timings, write `<sample>.srt` / `.vtt` with phrases broken at punctuation, pauses and a
maximum characters-per-line (default 42, 2 lines). `export_all` gets a `subtitles` option. This is useful for
YouTube uploads even when the video has burned-in captions.
