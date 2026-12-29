# Narration Foundry promo video

A showcase / landing-page video for Narration Foundry: about 2 min 34 s, 1920×1080, 30 fps, with chapters,
burnt-in captions (for players that start muted) and a thumbnail. Every word of speech in it, the narrator and the
demos, was rendered by Narration Foundry through its own MCP server, and the video says so. It follows the Music
Foundry promo (`C:\git\MusicFoundry\youtube`): same narrator (`am_michael`), same pipeline, same layout helpers.
The score is Music Foundry's and the sound effects are SoundFX Foundry's.

The demos are real renders, and what's drawn around them is their real data: each region on screen is a region in
`narration.ttsproj`, the phonemes and red "guessed" underlines are what `render_sample` reported, and every pitch
curve is measured from the demo's audio.

## Sections

| # | Time | Narration | What's on screen |
|---|------|-----------|------------------|
| 1 | 0:00 | `01-hook`, `01-direct` | "I never said she stole the money." read four times (`demo-stress-1`..`4`), the emphasis region moving word to word, each reading's pitch traced as it plays; then the four meanings; "Most text-to-speech just reads your script. This one lets you direct it." |
| 2 | 0:22 | `02-title`, `02-what` | Path-traced 3D title: the icon on a plinth before four of the app's screens; "Runs on your PC · No GPU needed · No account" |
| 3 | 0:32 | `03-regions` | The designer, drawn: a selection becomes a region, then pitch, rate, pause and rise regions appear as they're named, overlapping (`demo-regions`); then "Statement, or question?": the same words with and without a rise region, played with their pitch traced |
| 4 | 0:52 | `04-names` | "Lunch with Cholmondeley in Leominster." read wrong (`demo-names-before`); its phonemes, the guesses underlined in red; pronunciation regions and the phoneme palette; read right (`demo-names-after`) |
| 5 | 1:14 | `05-reading` | The recorder; "Follows your timing / melody" |
| 6 | 1:24 | `06-qwen`, `06-design` | Kokoro and Qwen3-TTS; Qwen's Aiden (`demo-qwen`) with karaoke words; a voice designed from a description (`demo-designed`, the project's "Storyteller" voice) |
| 7 | 1:48 | `07-video` | This line's own words on a timeline from `07-video.words.json`, its cues dropping markers and cutting shots, `07-video.srt`, and the cuts moving when the script changes |
| 8 | 2:04 | `08-mcp` | Claude Code ↔ Narration Foundry over MCP; the app's MCP dialog; no API key needed |
| 9 | 2:18 | `09-meta` | "Every word of narration in this video was spoken by Narration Foundry", the project's samples scrolling; credits for the other Foundry apps |
| 10 | 2:25 | `10-outro` | Path-traced end card: name, "Say it how you mean it.", itch.io / Microsoft Store, website |

## Files

| Path | Made with | What it is |
|------|-----------|------------|
| `narration.ttsproj` | Narration Foundry | The script (voice `am_michael`), with a cue on every word a picture changes on, and the demos (`demo-*`). Written by `workflows/make_narration.py`. Opens in the app. |
| `voices/` | Narration Foundry (Qwen 1.7B VoiceDesign) | The designed Storyteller voice's clip, which every render clones. Kept, so re-rendering doesn't design a different voice. |
| `audio/` | Narration Foundry | Every sample (`export_all`), with `.words.json` timings (which `build_video.py` and the captions read) and `.srt` subtitles; for the demos also `.tokens.json` (phonemes) and `.pitch.json` (measured pitch). |
| `music.mfproj`, `music/` | Music Foundry | The score (corporate, D major), fitted to `timeline.json` and silent where a demo plays, with its beat map. |
| `sound-effects.sfxproj`, `sfx/` | SoundFX Foundry | Transitions and interface sounds (whooshes, ticks, clicks, swish-pops, a thump, a chime, the MCP link). |
| `images/art/` | ComfyUI (Qwen Image 2.1), and externally | Background art, one per scene (`workflows/generate_images.py`). `hook`, `mcp`, `names`, `regions` and `video` were made externally; they are listed in the script's `EXTERNAL` and never regenerated. |
| `images/art-standin/` | `make_assets.py` | Abstract backgrounds, used for any scene without generated art. |
| `images/icons/`, `images/waves/` | `make_assets.py` | The icon (drawn from `AppIcon.svg`) and the demos' waveforms. |
| `images/shots/` | PromoFoundry's `tools/screenshots` | Screenshots of the app and details of them. |
| `build_video.py` | Python | Writes `narration-foundry-promo.promoproj` and `timeline.json` from the narration's timings and the demos' data. |
| `narration-foundry-promo.promoproj` | Promo Foundry | The video: one movie composition. Music is ducked under the voice by Promo Foundry, and the export is mastered to -14 LUFS. |
| `workflows/` | | The scripts above, `render_narration.py`, `pitch.py`, `make_sfx.py`, `make_music.py`, `export_movie.py` and `mcp_client.py` (a small stdio MCP client they share). |

## Rebuilding

1. Narration: edit `workflows/make_narration.py` (it overwrites `narration.ttsproj`, keeping its voices), then
   `python workflows/render_narration.py`. That renders everything to `audio/` through the MCP server beside the
   app's Debug build (`src/NarrationFoundry.App/bin/Debug/...`), so build the app first. It needs Qwen set up in
   the app, and 1.7B enabled in Settings the first time (to design the Storyteller voice). `build_video.py` reads
   the timings, so nothing else changes unless a cue is renamed.
2. `python workflows/make_sfx.py` (needs the SoundFX Foundry Debug build).
3. `python workflows/make_assets.py`, and `python workflows/generate_images.py` with ComfyUI up for the art.
4. `python build_video.py`, which writes `timeline.json`; then `python workflows/make_music.py` to fit the score
   to it (needs the Music Foundry Debug build), and `python build_video.py` again. Re-fit the score whenever the
   timeline moves.
5. `python workflows/export_movie.py --draft` for a quick half-size check, or without `--draft` for the final
   `output/narration-foundry-promo.mp4` (with `.chapters.txt` and `.thumbnail.png` beside it). The full export
   takes a long time (the 3D scenes are path-traced); set `MOTION_BLUR = False` in `build_video.py` to save time.

## Notes

- The end card shows `whitelightrising.com/products/narration-foundry` and names itch.io and the Microsoft Store.
  Change `stores` and `url` in `outro()` to match the real listings.
- The narrator says "Qwen" as /kwɛn/ (a lexicon entry in `make_narration.py`).
- Qwen renders are sampled: `demo-qwen` and `demo-designed` sound the same on this machine every time, but may
  differ on another. Change a sample's `take` for another reading.
- The screenshots are the repository's (1426×873). Higher-resolution captures saved over `images/shots/*` (keep
  the names) would sharpen the title scene and the recorder.
