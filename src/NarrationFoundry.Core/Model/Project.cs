using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace NarrationFoundry.Core.Model;

public sealed partial class Project : ObservableObject
{
    public const string FormatName = "narration-foundry-project";

    /// <summary>The format name before the app was renamed from TTS Studio; still read, and saved as <see cref="FormatName"/>.</summary>
    public const string LegacyFormatName = "tts-studio-project";
    public const int CurrentVersion = 1;

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = CurrentVersion;

    [ObservableProperty] public partial string Name { get; set; } = "Untitled";
    [ObservableProperty] public partial string DefaultVoice { get; set; } = Voices.Default;
    [ObservableProperty] public partial double DefaultSpeed { get; set; } = 1.0;

    /// <summary>Which Qwen3-TTS model speaks Qwen voices: 0.6b or 1.7b (see <see cref="Engine.SpeechEngines.QwenModelSizes"/>).</summary>
    [ObservableProperty] public partial string QwenModelSize { get; set; } = Engine.SpeechEngines.DefaultQwenModelSize;

    /// <summary>Folder for "export all", relative to the project file.</summary>
    [ObservableProperty] public partial string ExportFolder { get; set; } = "audio";

    /// <summary>wav, flac, ogg or mp3.</summary>
    [ObservableProperty] public partial string ExportFormat { get; set; } = "wav";

    /// <summary>Write a &lt;sample&gt;.words.json with word, line and cue timings beside each exported audio file.</summary>
    [ObservableProperty] public partial bool ExportWordTimings { get; set; } = true;

    /// <summary>Subtitles written beside each exported audio file: none, srt, vtt or both.</summary>
    [ObservableProperty] public partial string ExportSubtitles { get; set; } = "none";

    /// <summary>Pronunciations applied to every sample (inline region pronunciations win).</summary>
    public ObservableCollection<LexiconEntry> Lexicon { get; set; } = [];

    public ObservableCollection<Sample> Samples { get; set; } = [];

    public Sample? FindSample(string idOrName) =>
        Samples.FirstOrDefault(s => s.Id == idOrName)
        ?? Samples.FirstOrDefault(s => string.Equals(s.Name, idOrName, StringComparison.OrdinalIgnoreCase));

    public Dictionary<string, string> LexiconMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Lexicon)
            if (!string.IsNullOrWhiteSpace(e.Word) && !string.IsNullOrWhiteSpace(e.Phonemes))
                map[e.Word.Trim().ToLowerInvariant()] = e.Phonemes.Trim().Trim('/');
        return map;
    }

    /// <summary>Say-as respellings ({lowercase word: text}) for engines without phoneme input.</summary>
    public Dictionary<string, string> RespellingMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Lexicon)
            if (!string.IsNullOrWhiteSpace(e.Word) && !string.IsNullOrWhiteSpace(e.SayAs))
                map[e.Word.Trim().ToLowerInvariant()] = e.SayAs.Trim();
        return map;
    }
}

public sealed partial class LexiconEntry : ObservableObject
{
    [ObservableProperty] public partial string Word { get; set; } = "";
    [ObservableProperty] public partial string Phonemes { get; set; } = "";

    /// <summary>How to spell the word so an engine without phoneme input says it right, e.g. "Chumley".</summary>
    [ObservableProperty] public partial string? SayAs { get; set; }
}
