"""Makes the video's sound effects with SoundFX Foundry, through its MCP server.

Usage: python make_sfx.py
Writes ../sound-effects.sfxproj (open it in SoundFX Foundry to audition or tweak an effect) and each effect as
../sfx/<name>.wav; effects with variations also write <name>-01.wav onwards. Set SOUNDFX_FOUNDRY_EXE to use
another build of the app.

These are only the video's transitions and interface sounds: every musical sound in the video is Music Foundry's
(Music Foundry, workflows/make_music.py).
"""
import json
import os
import pathlib

from mcp_client import Server

HERE = pathlib.Path(__file__).parent
ROOT = HERE.parent
EXE = os.environ.get("SOUNDFX_FOUNDRY_EXE", r"C:\git\SoundFXFoundry\src\SoundFxFoundry.App\bin\Debug"
                                            r"\net10.0-windows\SoundFxFoundry.exe")

# Name in the project (and file name) -> template
TEMPLATES = {
    "whoosh-in": "whooshin", "whoosh-out": "whooshout", "swish-pop": "swishpop", "tick": "softtick",
    "click": "uiclick", "thump": "thump",
}
# Name -> patch file in this folder, for effects designed here rather than taken from a template
PATCHES = {"link": "sfx-link.json", "chime": "sfx-chime.json"}
VARIATIONS = {"tick": 8, "swish-pop": 4, "click": 4}


def main():
    out = ROOT / "sfx"
    out.mkdir(exist_ok=True)
    with Server(EXE, cwd=str(ROOT)) as sfx:
        sfx.call("new_project", name="Narration Foundry promo - sound effects", discard_unsaved=True)
        for name, template in TEMPLATES.items():
            sfx.call("new_effect", name=name, template=template)
            if name in VARIATIONS and name != "tick":  # the tick template has its own variation setting
                sfx.call("set_variation", count=VARIATIONS[name])
        for name, file in PATCHES.items():
            sfx.call("new_effect", name=name)
            sfx.call("build_patch", **json.loads((HERE / file).read_text(encoding="utf-8")))
        print(sfx.call("save_project", path=str(ROOT / "sound-effects.sfxproj")))
        for name in [*TEMPLATES, *PATCHES]:
            sfx.call("export_wav", effect=name, path=str(out / f"{name}.wav"))
            if name in VARIATIONS:
                sfx.call("export_wav", effect=name, path=str(out / f"{name}.wav"), variations=VARIATIONS[name])
        print(f"{len(TEMPLATES) + len(PATCHES)} effects exported to {out}")


if __name__ == "__main__":
    main()
