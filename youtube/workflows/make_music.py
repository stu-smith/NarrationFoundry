"""Makes the video's score with Music Foundry, through its MCP server.

Usage: python make_music.py   (run build_video.py first: the score is fitted to ../timeline.json)
Writes ../music.mfproj (open it in Music Foundry to audition or tweak it) and ../music/score.wav with its
score.beats.json. Re-run it whenever the timeline moves, then run build_video.py again. Set MUSIC_FOUNDRY_EXE to
use another build of Music Foundry.

The score sits under a speech product, so it stays light: quiet under the narration (Promo Foundry ducks it
further), silent wherever a demo plays so each reading is heard on its own, with builds into the title and the end
card, where it lands a hit.
"""
import json
import os
import pathlib
import re

from mcp_client import Server

HERE = pathlib.Path(__file__).parent
ROOT = HERE.parent
EXE = os.environ.get("MUSIC_FOUNDRY_EXE", r"C:\git\MusicFoundry\src\MusicFoundry.App\bin\Debug\net10.0-windows"
                                          r"\MusicFoundry.exe")
PROJECT = ROOT / "music.mfproj"
OUT = ROOT / "music"
KEY = "D major"


def part_ids(track_text):
    """The part ids in a get_track / new_track reply."""
    section = track_text.split("Parts:", 1)[1].split("Regions", 1)[0]
    return re.findall(r"^\s+(\S+): \"", section, re.M)


def quiet_spans(spans, edges, gap=3.0, snap=1.5):
    """The demos' spans as regions to silence the score in: an edge near a section edge moves onto it, and spans
    with less than `gap` seconds of score between them join up, so the score never plays a sliver of a bar."""
    snapped = []
    for a, b in sorted(spans):
        a = next((e for e in edges if abs(e - a) < snap), a)
        b = next((e for e in edges if abs(e - b) < snap), b)
        snapped.append([a, b])
    merged = []
    for a, b in snapped:
        if merged and a - merged[-1][1] < gap:
            merged[-1][1] = max(merged[-1][1], b)
        else:
            merged.append([a, b])
    return [tuple(m) for m in merged]


def score(mf):
    timeline = json.loads((ROOT / "timeline.json").read_text(encoding="utf-8"))
    s, total = timeline["sections"], timeline["total"]
    mf.call("new_project", name="Narration Foundry promo - music", discard_unsaved=True)
    reply = mf.call("new_track", name="score", style="corporate", key=KEY, tempo=100, duration=total, seed=31)
    parts = part_ids(reply)
    mf.call("set_track", tempo_flex=0.12, intensity=0.4, ending="button", reverb=0.35)
    mf.call("set_progression", id="prog-1", chords="I vi IV V", make_default=True, name="Score")
    mf.call("set_progression", id="prog-2", chords="IV I V vi", name="Lift")

    title_hit, outro_hit = s["title"], s["outro"]
    quiet = {"melody": "none"}
    # Section by section: (name, start, end, intensity, ramp, extra)
    plan = [
        ("hook", 0, title_hit - 4.5, 0.25, False, quiet),
        ("build into the title", title_hit - 4.5, title_hit, 0.75, True, quiet),
        ("title", title_hit, s["regions"], 0.9, False, {"progression": "prog-2"}),
        ("regions", s["regions"], s["names"], 0.35, False, quiet),
        ("names", s["names"], s["reading"], 0.3, False, quiet),
        ("reading", s["reading"], s["qwen"], 0.35, False, quiet),
        ("qwen", s["qwen"], s["video"], 0.3, False, quiet),
        ("video", s["video"], s["mcp"], 0.45, False, quiet),
        ("mcp", s["mcp"], s["meta"], 0.5, False, quiet),
        ("build to the end card", s["meta"], outro_hit, 0.8, True, {"progression": "prog-2", "melody": "none"}),
        ("end card", outro_hit, total, 0.95, False, {"progression": "prog-2"}),
    ]
    # Silence wherever a demo plays, so the reading is heard alone: the sections are cut around the demos' spans
    demo_spans = quiet_spans(timeline["demos"], list(s.values()), gap=2.0, snap=0.8)
    for name, start, end, intensity, ramp, extra in plan:
        pieces = [(start, end)]
        for a, b in demo_spans:
            pieces = [p for x, y in pieces for p in ((x, min(y, a)), (max(x, b), y)) if p[1] - p[0] > 0.05]
        for x, y in pieces:
            mf.call("add_region", name=name, start=round(x, 3), end=round(y, 3), intensity=intensity, ramp=ramp,
                    **extra)
    for i, (start, end) in enumerate(demo_spans, 1):
        mf.call("add_region", name=f"demo {i}", start=round(start, 3), end=round(end, 3), intensity=0.05,
                mute_parts=parts)
    mf.call("add_marker", name="title hit", time=round(title_hit, 3), hit="cymbal", rise_beats=8)
    mf.call("add_marker", name="end card hit", time=round(outro_hit, 3), hit="cymbal", rise_beats=4)
    print(mf.call("get_arrangement"))
    print(mf.call("analyze_render"))
    print(mf.call("export_wav", track="score", path=str(OUT / "score.wav")))
    print(mf.call("save_project", path=str(PROJECT)))


def main():
    OUT.mkdir(exist_ok=True)
    with Server(EXE, cwd=str(ROOT)) as mf:
        score(mf)


if __name__ == "__main__":
    main()
