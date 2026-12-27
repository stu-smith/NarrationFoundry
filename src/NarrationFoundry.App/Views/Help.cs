using System.Windows;
using WhiteLightRising.Foundry;

namespace NarrationFoundry.App.Views;

/// <summary>What the Help menu shows, but for the speech reference, which the MCP server shares.</summary>
public static class Help
{
    public static void ShowHowItWorks(Window owner) => MessageDialog.Show(owner, "How it works",
        "A project holds any number of samples, listed on the left. Each sample is a piece of text, spoken by one voice.\n\n" +
        "To change how some of it is said, select the words and add a region. A region can set the pronunciation, pitch, " +
        "speed, loudness and pauses of what it covers. Regions can overlap, and their effects add up.\n\n" +
        "Every change is rendered again as you go. The pitch view shows the voice's own melody as a dashed line and yours as " +
        "a solid one. A/B plays the sample without your edits, to compare.\n\n" +
        "Kokoro voices run on any PC and follow every setting. Qwen voices sound more natural, but decide pitch and rhythm for " +
        "themselves; you can design one from a description, or clone one from a recording.\n\n" +
        "Export writes audio files, with word timings and subtitles beside them if you want them.");

    public static void ShowShortcuts(Window owner) => MessageDialog.Show(owner, "Keyboard shortcuts",
        "Playing\n" +
        "F5 or Space — play the sample, or stop\n" +
        "F6 — play it without your edits\n\n" +
        "Project\n" +
        "Ctrl+N, Ctrl+O — new project, open project\n" +
        "Ctrl+S, Ctrl+Shift+S — save, save as\n" +
        "Ctrl+E — export the sample\n" +
        "Ctrl+Z — undo\n" +
        "Ctrl+Y or Ctrl+Shift+Z — redo\n" +
        "Ctrl+comma — settings\n\n" +
        "Samples\n" +
        "Ctrl+M, Ctrl+D — new sample, duplicate sample\n" +
        "F2 — edit the text, or finish editing; Esc finishes too\n\n" +
        "Regions\n" +
        "Drag over the text — select words; hold Alt to select single letters\n" +
        "Ctrl+R or Enter — add a region over the selection\n" +
        "Ctrl+B — emphasise the selection or region\n" +
        "Ctrl+P — set its pronunciation\n" +
        "Del — delete the region");

    public static void ShowAbout(Window owner) => AboutWindow.Show(owner, FoundryApp.Narration, typeof(App).Assembly.GetName().Version!.ToString(3),
        """
        Narration Foundry is free software under the GNU General Public License, version 3 or later.
        Source code: https://github.com/stu-smith/NarrationFoundry

        The speech engine is downloaded separately, and is made with:

        Kokoro-82M, the voice model (Apache License 2.0)
        misaki, which turns English into phonemes (Apache License 2.0)
        espeak-ng, for words misaki does not know (GNU General Public License, version 3)
        Qwen3-TTS, for the optional Qwen voices
        """);
}
