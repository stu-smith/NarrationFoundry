"""Exports the promo through Promo Foundry's MCP server, without a window.

Usage: python export_movie.py [--draft] [--start S] [--end S]
--draft writes output/narration-foundry-promo-draft.mp4: half size, fewer 3D rays, no motion blur, for review.
Without it, output/narration-foundry-promo.mp4 at full quality, its loudness mastered to YouTube's -14 LUFS by the
app, with its chapters (<name>.chapters.txt) and thumbnail (<name>.thumbnail.png) beside it.
Set PROMO_FOUNDRY_EXE to use another build of the app; it needs its bundled ffmpeg.
"""
import argparse
import os
import pathlib
import time

from mcp_client import Server

HERE = pathlib.Path(__file__).parent
ROOT = HERE.parent
EXE = os.environ.get("PROMO_FOUNDRY_EXE",
                     r"C:\git\PromoFoundry\src\PromoFoundry\bin\Debug\net10.0-windows\PromoFoundry.exe")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--draft", action="store_true")
    parser.add_argument("--start", type=float)
    parser.add_argument("--end", type=float)
    args = parser.parse_args()
    (ROOT / "output").mkdir(exist_ok=True)
    name = "narration-foundry-promo" + ("-draft" if args.draft else "")
    options = {"draft": args.draft}
    if args.start is not None:
        options["start"] = args.start
    if args.end is not None:
        options["end"] = args.end
    started = time.time()
    with Server(EXE, cwd=str(ROOT)) as promo:
        promo.call("open_project", path=str(ROOT / "narration-foundry-promo.promoproj"), discard_unsaved=True)
        print(promo.call("export_movie", path=str(ROOT / "output" / f"{name}.mp4"), **options), flush=True)
    print(f"done in {(time.time() - started) / 60:.1f} min")


if __name__ == "__main__":
    main()
