"""Writes the script, and the demos the video plays, as a Narration Foundry project: ../narration.ttsproj.

Usage: python make_narration.py
Then render it with render_narration.py (or export_all in the app): the WAVs, their <sample>.words.json word and
cue timings and .srt subtitles go to ../audio, where build_video.py reads them. Running this again overwrites the
project's samples and lexicon, but keeps its own voices (the designed storyteller), so re-rendering doesn't design
a new one.

Samples named 01-..10- are the narrator. A cue marks the word a picture changes on; build_video.py looks cues up by
name, so renaming one means changing it there too. Samples named demo-* are the examples the video plays, each
showing one thing the app does; build_video.py draws their regions and phonemes from this file.
"""
import json
import pathlib
import zlib

HERE = pathlib.Path(__file__).parent
ROOT = HERE.parent
PATH = ROOT / "narration.ttsproj"
VOICE = "am_michael"   # the narrator of the Music Foundry and SoundFX Foundry videos
DEMO_VOICE = "af_heart"
STORYTELLER = "Storyteller"  # the designed voice (render_narration.py designs it on first run)

EMPHASIS = {"label": "emphasis", "pitch": 2.5, "rate": 0.85, "volume": 1.5}
LIGHT = {"label": "emphasis", "pitch": 1, "volume": 1.5}
# The name is said "NARRATION Foundry", not the default "Narration FOUNDRY": "Foundry" is de-stressed
UNSTRESSED = {"stress": -1}
STRONG = {"label": "emphasis", "pitch": 8, "rate": 0.6, "volume": 5}

# word -> phonemes, for the narrator
LEXICON = {"Qwen": "kwˈɛn"}

# name -> (text, [(phrase, properties)]); a "cue" property names the cue on the phrase's first word. A phrase may
# end in "#n" for its nth occurrence.
SCRIPT = {
    "01-hook": ("Same words. Four different meanings.",
                [("Same", {"cue": "same"}), ("Four", {"cue": "four", **LIGHT})]),
    "01-direct": ("Most text-to-speech just reads your script. This one lets you direct it.",
                  [("Most", {"cue": "most"}), ("This one", {"cue": "this"}), ("direct", {"cue": "direct", **LIGHT})]),
    "02-title": ("This is Narration Foundry.",
                 [("This", {"cue": "this"}), ("Narration", {"cue": "name", **EMPHASIS}), ("Foundry", UNSTRESSED)]),
    "02-what": ("Text-to-speech with control over every word, running on your own PC.",
                [("Text", {"cue": "what"}), ("running", {"cue": "pc"})]),
    "03-regions": ("Select any words, and make them a region. Raise the pitch, slow them down, add a pause, "
                   "or let a question rise at the end. Regions can overlap, and their effects add up.",
                   [("Select", {"cue": "select"}), ("make them", {"cue": "region"}), ("Raise", {"cue": "pitch"}),
                    ("slow", {"cue": "slow"}), ("add a pause", {"cue": "pause"}), ("or let", {"cue": "question"}),
                    ("Regions can", {"cue": "overlap"}), ("add up", {"cue": "add"})]),
    "04-names": ("When a name comes out wrong, you can see why. Every word shows the sounds it was spoken with, "
                 "and guesses are underlined in red. Type the right sounds, or pick them from the palette.",
                 [("When", {"cue": "wrong"}), ("Every word", {"cue": "sounds"}), ("guesses", {"cue": "guesses"}),
                  ("Type", {"cue": "type"}), ("pick", {"cue": "palette"})]),
    "05-reading": ("Or skip the settings, and just show it. Record yourself reading a line, "
                   "and the voice follows your timing and your melody.",
                   [("Or skip", {"cue": "show"}), ("Record", {"cue": "record"}), ("and the voice", {"cue": "follows"}),
                    ("timing", {"cue": "timing"}), ("melody", {"cue": "melody"})]),
    "06-qwen": ("Want it to sound more human? Switch to Qwen, a second engine with a far more natural delivery.",
                [("Want", {"cue": "human"}), ("Switch", {"cue": "qwen"}), ("natural", {"cue": "natural"})]),
    "06-design": ("Or describe a voice, and it makes one to match.",
                  [("Or describe", {"cue": "describe"}), ("makes", {"cue": "makes"})]),
    "07-video": ("It's made for video, too. Every export says when each word is spoken, with subtitles to match. "
                 "Put a cue on a word, and your cuts follow the script. Change the script, and they move with it.",
                 [("It's made", {"cue": "video"}), ("Every export", {"cue": "words"}), ("subtitles", {"cue": "subs"}),
                  ("Put a cue", {"cue": "cue"}), ("your cuts", {"cue": "cuts"}), ("Change", {"cue": "change"})]),
    "08-mcp": ("And it's an MCP server. Claude Code can write your narration, check how every word is said, "
               "and time your video to it, using the Claude subscription you already have.",
               [("MCP", {"cue": "mcp"}), ("Claude Code", {"cue": "claude"}), ("check", {"cue": "check"}),
                ("and time", {"cue": "time"}), ("using", {"cue": "sub"})]),
    "09-meta": ("In fact, every word of narration in this video was spoken by Narration Foundry.",
                [("In fact", {"cue": "fact"}), ("every word", {"cue": "every"}), ("was spoken", {"cue": "spoken"}),
                 ("Narration", LIGHT), ("Foundry", UNSTRESSED)]),
    "10-outro": ("Narration Foundry. Say it how you mean it. Get it today.",
                 [("Narration", {"cue": "name", **EMPHASIS}), ("Foundry", UNSTRESSED), ("Say", {"cue": "say"}), ("Get", {"cue": "get"})]),
}

# The demos: name -> (text, regions, sample settings). The emphasis demos are one sentence with its stress moved.
EMPHASIS_LINE = "I never said she stole the money."
# stressed word -> its emphasis pitch (semitones); words that are already high in the sentence need less
EMPHASIS_WORDS = {"I": 8, "she": 8, "stole": 6, "money": 5}
NAMES_LINE = "Lunch with Cholmondeley in Leominster."
NAMES = {"Cholmondeley": "ʧˈʌmli", "Leominster": "lˈɛmstə"}   # British: Chumley, Lemster
DEMOS = {
    **{f"demo-stress-{i}": (EMPHASIS_LINE, [(w, {**STRONG, "pitch": p}), ("never", UNSTRESSED)], {"pitchRange": 0.6})
       for i, (w, p) in enumerate(EMPHASIS_WORDS.items(), 1)},
    # Drawn (not played) in the regions section, one region appearing per thing the narration names
    "demo-regions": ("Honestly, do you think this could really work?",
                     [("Honestly,", {"label": "pause", "pauseAfterMs": 400}),
                      ("this could really work", {"label": "slower", "rate": 0.8}),
                      ("really", {"label": "higher", "pitch": 3}),
                      ("work", {"label": "rise", "contour": "rise", "contourSemitones": 6})], {}),
    "demo-statement": ("You're leaving tomorrow.", [], {}),
    "demo-question": ("You're leaving tomorrow.",
                      [("tomorrow", {"label": "rise", "contour": "rise", "contourSemitones": 10})], {}),
    "demo-names-before": (NAMES_LINE, [], {"voice": "bf_emma"}),
    "demo-names-after": (NAMES_LINE, [(w, {"pronunciation": p}) for w, p in NAMES.items()], {"voice": "bf_emma"}),
    "demo-qwen": ("Honestly? I didn't expect it to sound this natural.", [], {"voice": "qwen:aiden"}),
    "demo-designed": ("Once upon a time, in a village by the sea, there lived an old lighthouse keeper.", [],
                      {"voice": STORYTELLER}),
}
# The designed voice's description (shown on screen as typed)
STORYTELLER_DESCRIPTION = "A warm, older British woman, unhurried, like a storyteller by the fire"


def ident(*parts):
    """A stable 8-digit id, so re-running this doesn't churn the file."""
    return f"{zlib.crc32('/'.join(parts).encode()):08x}"


def find(text, phrase):
    phrase, _, n = phrase.partition("#")
    start = -1
    for _ in range(int(n or 1)):
        start = text.index(phrase, start + 1)
    return start, start + len(phrase)


def region(name, text, phrase, props):
    start, end = find(text, phrase)
    return {"id": ident(name, phrase), "start": start, "end": end, **props}


def main():
    old = json.loads(PATH.read_text(encoding="utf-8")) if PATH.exists() else {}
    voices = old.get("voices", [])
    storyteller = next((f"qwen-design:{v['id']}" for v in voices if v.get("name") == STORYTELLER), None)
    samples = []
    for name, (text, marks) in SCRIPT.items():
        samples.append({"id": ident(name), "name": name, "text": text, "speed": 1, "pitch": 0, "pitchRange": 1.2,
                        "lineGapMs": 100, "delivery": "conversational", "breaths": "subtle",
                        "regions": [region(name, text, phrase, props) for phrase, props in marks],
                        "fileName": name})
    for name, (text, marks, settings) in DEMOS.items():
        voice = settings.get("voice", DEMO_VOICE)
        if voice == STORYTELLER:
            if not storyteller:
                print(f"{name}: no {STORYTELLER} voice yet (render_narration.py designs it); skipped")
                continue
            voice = storyteller
        samples.append({"id": ident(name), "name": name, "text": text, "voice": voice, "speed": 1, "pitch": 0,
                        "pitchRange": settings.get("pitchRange", 1), "lineGapMs": 100, "breaths": "off",
                        "regions": [region(name, text, phrase, props) for phrase, props in marks],
                        "fileName": name})
    project = {"format": "narration-foundry-project", "version": 1, "name": "Narration Foundry promo",
               "defaultVoice": VOICE, "defaultSpeed": 1, "exportFolder": "audio", "exportFormat": "wav",
               "exportWordTimings": True, "exportSubtitles": "srt",
               "lexicon": [{"word": w, "phonemes": p} for w, p in LEXICON.items()], "voices": voices,
               "samples": samples}
    for key in ("qwenModelSize",):
        if key in old:
            project[key] = old[key]
    PATH.write_text(json.dumps(project, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"{PATH}: {len(samples)} samples, {sum(len(s['text'].split()) for s in samples)} words")


if __name__ == "__main__":
    main()
