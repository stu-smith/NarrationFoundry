using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using NarrationFoundry.Core.Engine;

namespace NarrationFoundry.Core.Model;

/// <summary>
/// A voice of the project's own, spoken by Qwen's Base model cloning it from a clip: a designed voice (made from
/// a description, whose clip the VoiceDesign model rendered once) or a cloned one (a recording of a real voice).
/// Cloning the same clip for every sample keeps the voice the same throughout the project.
/// </summary>
public sealed partial class ProjectVoice : ObservableObject
{
    public const string DesignPrefix = "qwen-design:";
    public const string ClonePrefix = "qwen-clone:";
    public const string Designed = "designed";
    public const string Cloned = "cloned";

    [ObservableProperty] public partial string Id { get; set; } = Ids.New();
    [ObservableProperty] public partial string Name { get; set; } = "New voice";

    /// <summary>designed or cloned.</summary>
    [ObservableProperty] public partial string Kind { get; set; } = Cloned;

    /// <summary>For a designed voice, the description it was made from.</summary>
    [ObservableProperty] public partial string? Description { get; set; }

    /// <summary>Which of the voices the description gives (another number designs another voice).</summary>
    [ObservableProperty] public partial int DesignTake { get; set; }

    /// <summary>The clip it is cloned from: relative to the project file's folder, or absolute (see <see cref="ReferenceRecordings"/>).</summary>
    [ObservableProperty] public partial string Audio { get; set; } = "";

    /// <summary>What is said in the clip. Without it the voice is cloned from its sound alone, which is less close.</summary>
    [ObservableProperty] public partial string? Transcript { get; set; }

    /// <summary>BCP 47, e.g. en.</summary>
    [ObservableProperty] public partial string Language { get; set; } = "en";

    /// <summary>The voice id samples use: qwen-design:&lt;id&gt; or qwen-clone:&lt;id&gt;.</summary>
    [JsonIgnore] public string VoiceId => (Kind == Designed ? DesignPrefix : ClonePrefix) + Id;

    [JsonIgnore] public string KindLabel => Kind == Designed ? "designed" : "cloned";

    public VoiceInfo Describe() => new(VoiceId, Name, KindLabel, "", SpeechEngines.Qwen, Language, Kind, Description,
                                       Voices.CountryOf(Language));

    /// <summary>Folder next to the project file where voice clips are kept.</summary>
    public const string Folder = "voices";

    /// <summary>A new clip path for a voice: voices/&lt;name&gt;.wav next to the project, numbered to keep earlier ones.</summary>
    public static string NewClipPath(string projectPath, string name)
    {
        string folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectPath))!, Folder);
        string stem = Exporter.SafeFileName(name), path = Path.Combine(folder, stem + ".wav");
        for (int n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{stem} ({n}).wav");
        return path;
    }

    /// <summary>A line for a designed voice to speak (and be cloned from), when the user gives none.</summary>
    public const string DefaultDesignLine =
        "Hello. This is how I sound reading your script: some quiet lines, some brighter ones, and a question or two. Ready?";

    /// <summary>A passage to read aloud for a cloned voice: varied sounds, about fifteen seconds.</summary>
    public const string DefaultCloneLine =
        "The quick brown fox jumps over the lazy dog. She sells sea shells by the seashore, " +
        "and on a bright, cold morning in June, we watched the boats come home.";
}
