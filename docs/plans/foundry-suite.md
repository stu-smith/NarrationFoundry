# Bringing Narration Foundry into the suite

Plan, December 2026. All three phases are done.

## The suite standard

The same text is in all five repositories' plans. Change it in all of them or not at all.

**Shared code.** The `Foundry.Desktop` WPF library has a public repository of its own, `FoundryDesktop` (MIT, but
for the apps' names and icons), and each app takes it from nuget.org as the package
`WhiteLightRising.Foundry.Desktop`. Public, because Narration Foundry is GPL and must offer the source of what it is
built from; on nuget.org, so that each app still builds from a plain clone and in CI. To try a change before it is
published, build an app with `-p:FoundryDesktopSource=C:/git/FoundryDesktop`.

**Names.** Promo Foundry, Music Foundry, Narration Foundry, SoundFX Foundry: always two words in
anything a person reads. Executables, namespaces, settings folders, file extensions and MCP server names
do not change.

**Colour.** One palette of blue-grey neutrals, taken from the website, in light and dark; follows Windows
unless told otherwise. Each app has one accent, used for the primary button, selection, focus and
progress, and nothing else:

| App | On dark | On light |
| --- | --- | --- |
| Promo Foundry | `#FF8A4C` orange | `#B8430F` |
| Music Foundry | `#E07BE0` orchid | `#A02CA6` |
| Narration Foundry | `#7B93FF` periwinkle | `#3F5BE0` |
| SoundFX Foundry | `#4FC3F7` cyan | `#086A9E` |

Colours that carry meaning in an editor (track roles, node ports, pitch curves) stay the app's own.

**Startup.** Splash screen, at least five seconds, with real loading steps → main window → launch screen
over it: Blank project, Example project, Open a project, Open recent, Connect an AI agent. Closing
the launch screen means a blank project. Cancelling a file picker, a project that will not load, or closing
the agent window comes back to it. A project file on the command line gets the splash screen but not the
launch screen. `--mcp` and other windowless or helper modes get neither.

**Window, top to bottom.** Menu bar, toolbar, workspace, status bar. Panels: the project's contents on
the left, the work in the middle, properties on the right. Panel sizes, window position and maximized
state are remembered.

**Menus,** in this order, in sentence case, with "…" on anything that opens a dialog:

| Menu | Holds |
| --- | --- |
| File | New project, Open project…, Open recent, Save, Save as…, exports, Exit |
| Edit | Undo, Redo, then cut/copy/duplicate/delete as they apply, then Settings… |
| *the app's own* | Such as Composition and Layer, or Track and Randomize |
| View | Zoom in, Zoom out, Fit, panels |
| Tools | Connect an AI agent… |
| Help | How it works, Keyboard shortcuts, About |

**Toolbar.** Left: New, Open, Save | Undo, Redo | the app's own actions. Right: Export (the accent
button) | Connect an AI agent | Settings. Segoe Fluent Icons, the same glyph for the same thing: New `E8A5`, Open `E838`,
Save `E74E`, Undo `E7A7`, Redo `E7A6`, Play `E768`, Stop `E71A`, Export `EDE1`,
Connect an AI agent `E99A`, Settings `E713`.

**Shortcuts.** Ctrl+N, O, S, Shift+S, Z, Y (and Ctrl+Shift+Z), D duplicate, E export, comma settings;
Space (outside a text box) and F5 play or stop; Del delete; F2 rename; Ctrl+0 fit, Ctrl+plus and minus zoom.

**Settings.** One window, Ctrl+comma, changes applied as they are made, a Close button. Sections:
Appearance (System, Light, Dark), then the app's own, then AI agents (a button that opens the window
below), then Folders. Theme is chosen here only.

**Connect an AI agent window.** One small window, the same in every app and wherever it is opened from:
Claude Code and Claude Desktop, each with its state and Add, Update (when it points at another copy of the
app) or Remove; the command and the JSON to copy for other agents; an example request to try.

It does not run a server or show what agents do. Agents start their own copy of the server and talk to it
over its standard input and output, and they already show each call to the person using them. The activity
log that Promo Foundry and SoundFX Foundry had is removed, along with the pipe that fed it. If a log is ever needed
for support, have the server write a file when asked to, not a window.

**Messages.** Themed dialogs, never `MessageBox`: Save / Don't save / Cancel, in that order.

## Where this app is now

| | Now | Change |
| --- | --- | --- |
| Startup | Opens the last project, or the demo the first time; no choice, no splash screen | Shared splash and launch screens |
| Menus | None | Suite menus |
| Toolbar | Everything is here, plus the app's logo | Suite toolbar |
| Recent projects | Only `LastProject` | A list of ten |
| Settings | Close to the standard; `Views/SettingsWindow.cs` | Its Qwen section moves to the shared window |
| MCP | Set-up only, as the suite wants; `Views/McpWindow.cs` | Shared window |
| MCP server | A separate `NarrationFoundry.Mcp.exe`, on the `ModelContextProtocol` package | Stays as it is |
| Theme | Own names and greys, rounder controls, periwinkle accent | Shared palette and controls, same accent |
| Export key | Ctrl+E means emphasis | Ctrl+E exports |

Already built, tested, and used below: `FoundryApp`, `FoundryTheme`, `WindowFrame`, `FoundryStartup`,
`FoundrySplash`, `LaunchDialog`. Still to build in `FoundryDesktop` (the plan in `whitelightrising`, phase 2) before the phases
here that need them: the shared settings, agent, About and message windows, the toolbar styles, and styles
for the controls `Controls.xaml` does not cover yet.

## Licence

This repository is public and GPL. The shared library is public too, under the MIT licence, which the GPL allows. The
apps' names and icons are not covered by it: `ASSETS.md` in `FoundryDesktop` says so.

## Phase 1: theme, splash and launch screens (done)

As planned below, except that the settings are read before the splash screen rather than as one of its steps, since
the theme needs them; the app's box style is called `PanelBox`, as the shared `Card` is a different thing; and
`SubtleToggle` was not used, so it has gone. Left for phase 2: at the smallest window size the panels are wider than
the window, so the right one is cut off, as it was before.

1. Reference the package `WhiteLightRising.Foundry.Desktop` from `NarrationFoundry.App.csproj`.
2. **Theme.** Replace `ThemeManager` and `TitleBar` with `FoundryTheme` and `WindowFrame`, and rename the colours:

   | Here | Shared |
   | --- | --- |
   | `BgBrush` | `WindowBrush` |
   | `Panel2Brush`, `ControlBrush` | `PanelAltBrush` (`InputBrush` for text boxes) |
   | `TextDimBrush` | `MutedTextBrush` |
   | `TextFaintBrush` | `FaintTextBrush`; only for text that can be missed, as its contrast is low |
   | `AccentSoftBrush`, `OnAccentBrush`, `BorderStrongBrush` | the same names |
   | `PressedBrush` | `AccentDimBrush` |
   | `PanelBrush`, `BorderBrush`, `HoverBrush`, `TextBrush`, `DangerBrush`, `SuccessBrush`, `WarningBrush`, scroll bars | the same names |

   - Keep the designer and pitch colours (`PhonemeBrush` to `ReferencePitchBrush`) as this app's `appPalette`.
   - `Theme.xaml` keeps only what the shared styles lack: `SegmentRadio`, `ChipButton`, `SubtleButton`,
     `SubtleToggle`, `DangerButton`, `Card`. The first and last are wanted by all four apps, so move those to
     the library. A brush name that is missing shows nothing at all rather than failing, so search for the old
     names afterwards: there should be none.
   - `ThemeChoice` replaces the `AppTheme` enum. It has the same members, so saved settings still load.
3. **Startup.** Keep the `RecordingRequest.Switch` branch first, before the splash screen: the MCP server uses it
   to show only the recorder. Steps for `FoundryStartup.RunAsync`:

   | Step | Work | Thread |
   | --- | --- | --- |
   | Loading settings… | `AppSettings.Load`, theme | UI |
   | Checking the speech engine… | `Runtime.IsSetUp`; if it is, start the engine without waiting for it | `Task.Run` |
   | Opening the editor… | `new MainWindow(settings)`, not yet shown | UI |

   **Do not hold the splash screen for the engine.** It can take a long time to start, and the first time it
   downloads gigabytes after asking. The status pill already shows its progress, and editing works without it.
4. Offer the engine download (`StartEngineCommand`, now in `Loaded`) only after the launch screen has closed;
   otherwise two dialogs open at once.
5. Replace `Initialize(path)`: a path opens that file; otherwise `LaunchDialog.Run`. "Example project" is
   `DemoProject`. **This changes what people are used to:** the last project no longer opens by itself, but is
   first under Open recent.
6. Add `RecentFiles` to `AppSettings`, filled from `LastProject` the first time, and added to on open and save.
7. If startup fails before the window opens, show it and `Shutdown(1)`; `OnUnhandled` marks everything handled.

## Phase 2: menus, toolbar, settings (done)

As planned below, and also:

- The panels now fit a small window: they shrink to leave the text room, and go back to the chosen sizes when the
  window grows. View has "Reset panel sizes". The least window height is 640.
- Ctrl+D duplicates the sample. Space is left to a check box, list or menu that has the focus.
- Pressing Play during a live render of the same text shares that render. It used to render twice, and could fail
  because the file was already playing.
- It needs version 0.2.0 of the library, which adds a several-line `MessageDialog.Prompt`, a size for `ShowText`,
  and menu separators and spacing that follow the theme.

For the release notes: **Ctrl+E now exports the sample; emphasis has moved to Ctrl+B.** Space plays. There is a
menu bar, and the speech reference is under Help. The README's pictures need taking again, after phase 3.

1. Add the menu bar, bound to the commands that exist. The app's own menus are:
   - **Sample:** New, Import markup…, Duplicate, Delete, Move up, Move down, Edit text, Attach, Record and Remove a reference reading
   - **Region:** Add, the presets in the region context menu, Pronunciation…, Play region, Delete
   - **Voice:** Design a voice…, Clone a voice…

   The speech reference goes to Help, and the engine log to Tools.
2. Toolbar to the standard: the logo and name go (the title bar has both, and the file name); New, Open, Save |
   Undo, Redo | Play, A/B on the left; the engine pill, Export (with Export all in its drop-down), Connect
   an AI agent and Settings on the right. Save as goes to the menu only. Change the Open and agent glyphs to the standard ones.
3. **Shortcuts.** Ctrl+E becomes export and emphasis moves to Ctrl+B. Space plays when no text box has the
   focus. F2 stays Edit text. Say so in the release notes.
4. Move the Qwen section and the runtime folder link to the shared settings window.
5. `Views/Dialog.cs` is the best of the four apps' message boxes and is what the shared one is made from. Move over to it, then delete this.

## Phase 3: Connect an AI agent window (done)

Replace `McpWindow` and `AgentIntegration`. The command to start is `NarrationFoundry.Mcp.exe`, without `--mcp`:
the shared window takes a program and arguments, not a switch it assumes. The server itself does not change.

Left for the next version of the library: the window says that an agent does not change what is open in the app. Here
it can, as a project that an agent saves is loaded again, so the app needs to be able to give its own words for that.

## Done when

- `dotnet test` passes, with new tests for the recent list and for `LastProject` being carried over.
- Started with nothing, with a `.ttsproj`, with a broken one, and with the recording switch, it behaves as above.
- On a machine without the engine, the launch screen comes first and the download offer second; declining it
  leaves a working editor.
- Add, from the shared window, registers `NarrationFoundry.Mcp.exe`, and an agent can then call it.
- `Publish-Itch.ps1` still finds both programs.
