Text-to-speech that does what you tell it. Type a line, highlight the words that matter, and set exactly how they're said: how a name is pronounced, which word gets the emphasis, where the voice rises into a question, where it slows down, pauses or drops to an aside. It all runs on your own PC, with no account, no cloud service and nothing to pay for.

Narration Foundry is for anyone who needs spoken lines that sound intended: video narration, game dialogue and barks, tutorials, prototypes, podcasts, accessibility audio.

## Two voice engines

- **Kokoro** is the default. It's small and fast, runs on any PC without a graphics card, and follows every setting below.
- **Qwen3-TTS** is optional, and sounds far more natural. It decides pitch and rhythm for itself, so you direct it with pauses, volume and respellings, and ask for another take if you don't like the first.

With Qwen you can also **design a voice** from a description ("a warm, older British woman, unhurried"), or **clone a voice** from a short recording. Please only clone voices you have permission to use.

## Regions: the core idea

Each sample is plain text plus *regions*, highlighted ranges that carry their own settings:

- **Pronunciation:** replace a word's phonemes, with a dictionary lookup and a clickable phoneme palette. Cholmondeley becomes "Chumley" and stays that way.
- **Stress:** move or remove a word's stress without respelling it.
- **Pitch and contour:** lift a word for emphasis, or glide the voice up or down across a phrase.
- **Expressiveness:** from flat monotone to very animated.
- **Rate, pauses before and after, volume and energy.**

Regions can overlap, and their effects add up. One-click styles (Emphasise, Rising, Falling, Slower, Softer, Flat) cover the common cases, and whole-sample deliveries such as Calm explainer or Trailer give you a starting point.

## See what you're hearing

- **Live render:** every change re-renders in the background. Kokoro is typically 5–7× faster than real time on a desktop CPU.
- **Phonemes under every word**, with the words the dictionary had to guess underlined in red. Those are almost always the mispronunciations, so you know where to look.
- **Pitch and timing view:** the model's own pitch against your edited pitch, with the waveform and word timings. Click anywhere to play from there.
- **A/B:** press F6 to hear the line with all your edits switched off.

## Read it yourself

Record a line in your own voice, or attach an existing recording, and a Kokoro voice follows your timing and intonation. Separate Timing and Pitch sliders set how closely it follows each one, and your regions still apply on top. The built-in recorder shows the text, a level meter and play-back before you keep a take.

## Made for video

- **Word timings:** every export can say when each word and line is spoken.
- **Subtitles:** SRT, WebVTT or both, made from those timings.
- **Cues:** name a moment in the script, and its time is exported too, so your cuts can follow the words.

## Built for projects

- Projects are readable JSON files with undo/redo and a project-wide pronunciation lexicon.
- Export one sample or the whole project as WAV, FLAC, Ogg Vorbis or MP3.
- Type annotated markup such as `I didn't say *she* stole it.` and get a sample with the regions already made.
- Light and dark themes, or follow your Windows setting.

## Works with coding agents

The download includes an MCP server, so an AI coding agent such as Claude Code or Claude Desktop can create and edit projects, look up pronunciations, render audio and check its own results. Tools > Connect an AI agent sets it up in one click. If an agent changes a project you have open, the app reloads it. This is entirely optional.

## See it in action

"10 British Names You're Saying Wrong" is a countdown of surnames and place names that sound nothing like they look, with all the narration made in Narration Foundry. Each name is read once as spelled, with a rising "question" contour, then again with its real pronunciation.

https://youtu.be/R3OBoAFE8sA

## Requirements

- **Windows 10 or 11, 64-bit.**
- **Nothing to install first.** The download includes its own .NET runtime.
- **First run downloads the speech engine.** The app lists what it needs, with sizes, and asks before fetching anything: a portable Python, CPU-only PyTorch and the Kokoro model weights. That's about 610 MB to download (1.2 GB on disk) and a few minutes. It all goes into one folder under `%LOCALAPPDATA%` and nothing is installed system-wide.
- **Qwen is a separate, optional download** of several GB, offered the first time you pick a Qwen voice. It works on the CPU, but slowly; an NVIDIA graphics card is recommended, and designing voices really needs one.
- Kokoro's voices are English (American and British). Qwen's include native speakers of English, Chinese, Japanese and Korean.

## Free and open source

Narration Foundry is free software under the GNU GPL v3 or later. The full source is on GitHub: https://github.com/stu-smith/NarrationFoundry, and bug reports and pull requests are welcome there. If you find it useful, a donation is appreciated but never expected.

Narration Foundry uses Kokoro-82M (Apache-2.0), misaki (Apache-2.0), espeak-ng (GPL-3.0) and, optionally, Qwen3-TTS.
