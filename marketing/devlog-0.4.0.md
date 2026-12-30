# Narration Foundry 0.4.0: a new look, and proper menus

Narration Foundry has grown a lot of features, and they were getting hard to find. This update tidies
up the whole window and gives everything a sensible home.

## One change to watch for

**Ctrl+E now exports the sample. Emphasis has moved to Ctrl+B.** This matches my other apps, and
it's closer to what most programs do.

## A new look

Narration Foundry now shares its design with Promo Foundry, Music Foundry and SoundFX Foundry:

- **A menu bar.** Everything is in there, including things that used to be tucked away in side panels and
  right-click menus, such as designing a voice or adding a region.
- **A tidier toolbar** for opening, saving, undo, playing and exporting.
- **A launch screen** where you can start a blank project, open the example or pick a recent one. The app no
  longer opens your last project by itself, but it's the first one under Open recent.
- **Refreshed light and dark themes**, and a sunrise while the app loads.

## Easier to use

- **Space** plays and stops the sample, as long as you're not typing.
- **Ctrl+D** duplicates a sample.
- The panels now fit a small window instead of being cut off, and View > Reset panel sizes puts them back.
- There's a list of all the keys under Help > Keyboard shortcuts.

## Fixed

- If you set one pronunciation for two or more words together, the word timings and subtitles could repeat
  a word ("play buttonbutton"). They're now correct. Export the sample again to update its files.
- Pressing Play while a line was still rendering could render it twice, and sometimes fail. It now waits for
  the render already under way.

## Connecting an AI agent

There's a simpler window for connecting Claude Code or Claude Desktop, under Tools > Connect an AI agent.
If you've already connected one, open it after updating: it offers an Update button if your agent is
pointing at an old copy of the app.

## Getting the update

The itch app will update you automatically. Otherwise, grab the new download from the page. The speech
engine hasn't changed, so there's nothing to download again, and your projects will open as before.

Questions or ideas? Help > Contact us is the quickest way to reach me.
