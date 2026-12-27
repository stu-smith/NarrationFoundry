Narration Foundry
=================

A Windows desktop app for text-to-speech with precise control over how each
line is spoken: pronunciation, pitch, glides, expressiveness, rate, pauses and
loudness, set on highlighted regions of the text. Audio is generated on the CPU
with Kokoro-82M; no GPU is needed.

Running it
----------

Double-click NarrationFoundry.exe. Nothing is installed and nothing is written
to the registry -- this build carries its own copy of the .NET runtime, so it
runs on a clean Windows 10 or 11 (64-bit) machine with nothing set up first.

First run
---------

The speech engine is not in this download. On first start the app lists what
it needs, with sizes, and asks before fetching anything:

  uv (a single exe, pinned by version and SHA-256)
  a portable CPython 3.12
  the engine's Python packages, with CPU-only PyTorch
  the Kokoro model weights (~330 MB) from Hugging Face

That is about 610 MB to download (1.2 GB installed) and takes a few minutes.
If you cancel, click the engine status pill to set it up later.

Qwen voices (optional)
----------------------

Besides Kokoro, the app can speak with Qwen3-TTS: far more natural delivery,
voices designed from a description, and voices cloned from a recording, but
less fine control (no phonemes, pitch or rate per region). It is set up
separately, only when you first pick a Qwen voice, and the app shows the
download size before fetching anything. It is a large download (several GB,
more on a machine with an NVIDIA GPU, which gets a CUDA build of PyTorch).

The 0.6B model works on the CPU, slowly (a few seconds per second of speech).
The 1.7B model, needed for designed voices, is enabled in Settings and really
wants an NVIDIA GPU. Only clone voices you have permission to use.

Connecting a coding agent (MCP)
-------------------------------

NarrationFoundry.Mcp.exe, next to NarrationFoundry.exe, is an MCP server that
lets a coding agent such as Claude Code create and edit projects and render
audio. Tools > Connect an AI agent shows the exact command for this folder and
can add it to Claude Code or Claude Desktop in one click.

If you move this folder, use Connect an AI agent again so the agent points at
the new location.

Where things go
---------------

  %AppData%\NarrationFoundry\               app settings
  %LocalAppData%\NarrationFoundry\runtime\  the speech engine, model and logs

Your projects (.ttsproj) are saved wherever you choose. Set the environment
variable NARRATION_FOUNDRY_RUNTIME to keep the engine somewhere else.

Uninstalling
------------

Delete this folder. Optionally delete the two folders above too; the runtime
one is the large one.

Licence and source
------------------

Narration Foundry is free software under the GNU General Public License,
version 3 or later; see LICENSE.txt. The engine uses espeak-ng (GPL-3.0) for
words that are not in its dictionary, which is why the whole is GPL.

Source code: https://github.com/stu-smith/NarrationFoundry
