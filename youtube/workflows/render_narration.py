"""Writes the script (make_narration.py) and renders it with Narration Foundry, through its MCP server.

Usage: python render_narration.py
Designs the storyteller voice the first time (Qwen's 1.7B VoiceDesign model: Qwen must be set up in the app and
1.7B enabled in its Settings), then exports every sample to ../audio as WAV with <sample>.words.json and .srt.
Writes each Kokoro demo's phonemes to <demo>.tokens.json. Then measures each demo's pitch (pitch.py) for the pitch curves the video draws. Set NARRATION_FOUNDRY_MCP to use
another build of the MCP server.
"""
import json
import os
import pathlib

import make_narration
import pitch
from mcp_client import Server

HERE = pathlib.Path(__file__).parent
ROOT = HERE.parent
REPO = ROOT.parent
EXE = os.environ.get("NARRATION_FOUNDRY_MCP", str(REPO / "src" / "NarrationFoundry.App" / "bin" / "Debug" /
                                                    "net10.0-windows" / "NarrationFoundry.Mcp.exe"))


def main():
    make_narration.main()
    path = str(make_narration.PATH)
    with Server(EXE, cwd=str(ROOT), args=()) as nf:
        voices = json.loads(make_narration.PATH.read_text(encoding="utf-8")).get("voices", [])
        if not any(v.get("name") == make_narration.STORYTELLER for v in voices):
            print(nf.call("design_voice", path=path, name=make_narration.STORYTELLER,
                          description=make_narration.STORYTELLER_DESCRIPTION,
                          text="Come closer, and I'll tell you a story about the sea, and the people who lived by it."))
            make_narration.main()   # now with the demo that uses it
        result = json.loads(nf.call("export_all", path=path))
        for r in result:
            print(f"  {r['sample']:20} {r['duration']:6.2f} s")
        # Each Kokoro demo's words with the phonemes they were spoken with (and which were guessed), for the
        # designer-style pictures build_video.py draws
        for name, (_, _, settings) in make_narration.DEMOS.items():
            if not settings.get("voice", make_narration.DEMO_VOICE).startswith(("af_", "am_", "bf_", "bm_")):
                continue
            rendered = json.loads(nf.call("render_sample", path=path, sample=name))
            (ROOT / "audio" / f"{name}.tokens.json").write_text(json.dumps(rendered["words"], ensure_ascii=False,
                                                                           indent=1), encoding="utf-8")
    pitch.main()


if __name__ == "__main__":
    main()
