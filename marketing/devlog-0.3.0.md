# Narration Foundry 0.3.0 — a second, more human voice

Kokoro, the engine Narration Foundry has used from the start, is small, fast and very controllable. You
can set every phoneme, bend the pitch of a single word and stretch a pause to the millisecond. What it
can't always do is sound like a person who means what they're saying. So 0.3.0 adds a second speech
engine: **Qwen3-TTS**.

## Two engines, two jobs

Kokoro stays the default, and nothing about it has changed. Qwen is the "sounds human, less control"
option. Its delivery is far more natural, but it reads plain text, so it has no phoneme input and no
direct control over pitch or timing.

Every voice now belongs to one engine or the other, and you pick between them in the same voice list.
Qwen comes with nine built-in speakers. Ryan and Aiden are native English speakers; the others speak
Chinese, Japanese or Korean natively (and English with an accent).

When you're on a Qwen voice, the editor greys out the controls Qwen can't follow, such as phonemes,
stress, pitch, contour and rate. Your settings for those are kept, not deleted, so switching the sample
back to a Kokoro voice brings them all back. These still work with Qwen:

- **Pauses**, **volume**, line gaps and breaths
- **Cues**, word timings and subtitles. Qwen doesn't report when it speaks each word, so a second model
  (a forced aligner) listens to every render and works it out.
- **Pronunciation**, through a new **Say as** field on regions and lexicon entries. Instead of phonemes
  you write a respelling, such as "Neeve" for "Niamh", and Qwen reads that in place of the word.

## Takes

Qwen doesn't speak a line the same way twice, so each sample now has a **take** number. If you don't
like the read you got, click **Try another take** for a different one. On the same machine, a given take
always sounds the same, so your project still renders the same tomorrow.

Now and then a take goes wrong, with a long stall in the middle of a line or (really) a burst of
laughter. The app checks every render against its word timings and quietly retries any take that
looks broken.

## Your own voices

This is the part I've enjoyed most. A project can now have voices of its own:

- **Designed voices**: describe a voice ("a warm, older British woman, unhurried") and Qwen makes one
  to match.
- **Cloned voices**: from a recording you make in the app, an audio file, or a sample's human reading.
  A few seconds of clear speech is enough. The app asks you to confirm you have permission to clone
  the voice; please only clone voices you have the right to use.

Both kinds are saved in a `voices` folder next to the project, so a voice sounds the same in every
sample, and you can share it along with the project.

## A better voice picker

With nearly forty voices across two engines, the voice list needed some help. Each entry now shows
a flag for the accent, the voice's gender and a short description. There's also a play button, so you
can hear a voice before you choose it.

## Setting Qwen up

Qwen isn't installed unless you use it. The first time you pick a Qwen voice, the app shows what it
needs to download, with sizes, and asks before it starts. The download is several gigabytes, and
bigger on machines with an NVIDIA GPU, which get a CUDA build of PyTorch.

There are two model sizes:

- **0.6B** is the default. On an NVIDIA GPU it renders about three times faster than real time. It
  also runs on the CPU, but slowly, at about three seconds per second of speech. That's fine for short
  lines but tedious for a long script.
- **1.7B** is needed for designed voices. Turn it on in Settings, and only if you have an NVIDIA GPU,
  because on the CPU it takes about a minute for every ten seconds of speech.

Kokoro still runs entirely on the CPU, with no GPU needed, just as before.

## For AI agents

The MCP server knows about both engines:

- `list_voices` describes each engine and what it supports.
- `get_sample` warns about settings the sample's voice will ignore.
- New `design_voice`, `add_cloned_voice` and `remove_voice` tools manage a project's own voices.
- The tools take `sayAs`, `take` and `qwenModelSize`.

The MCP server never installs Qwen itself. If an agent asks for a Qwen voice before Qwen is set up, it
reports the download size and asks you to set Qwen up from the app.

## Also in this update

- A tidier project panel layout.
- The download's readme covers Qwen setup and where it all lives on disk.

As always, I'd love to hear what you make with it, and which voices you end up designing.
