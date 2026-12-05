using System.Text.Json;
using NarrationFoundry.Core.Engine;

namespace NarrationFoundry.Core;

/// <summary>
/// Hand-off between the MCP server and the app's recorder (NarrationFoundry.exe --record &lt;request.json&gt;):
/// the request says what to show and where to save; the app writes the outcome to <see cref="ResultPath"/>.
/// </summary>
public sealed class RecordingRequest
{
    public const string Switch = "--record";

    /// <summary>The text to read aloud.</summary>
    public string Text { get; set; } = "";

    /// <summary>Shown above the text, e.g. the sample name.</summary>
    public string? Title { get; set; }

    /// <summary>Where to save the WAV.</summary>
    public string Output { get; set; } = "";

    /// <summary>
    /// The sample's synthesis settings, so the recorder can play the voice following a take; its
    /// ReferenceTiming and ReferencePitch are where the recorder's sliders start. No voice preview if null.
    /// </summary>
    public SynthesisRequest? Voice { get; set; }

    public static string ResultPath(string requestPath) => requestPath + ".result.json";

    public static RecordingRequest Load(string path) =>
        JsonSerializer.Deserialize<RecordingRequest>(File.ReadAllText(path), ProjectFile.JsonOptions)
        ?? throw new InvalidDataException("Empty recording request.");

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, ProjectFile.JsonOptions));
}

/// <summary>What happened in the recorder.</summary>
public sealed class RecordingResult
{
    /// <summary>saved, cancelled or error.</summary>
    public string Outcome { get; set; } = "cancelled";

    public string? Output { get; set; }
    public double? Seconds { get; set; }

    /// <summary>How closely the user last chose to follow the take's timing, if the recorder offered the voice preview.</summary>
    public double? ReferenceTiming { get; set; }

    /// <summary>How closely the user last chose to follow the take's pitch, if the recorder offered the voice preview.</summary>
    public double? ReferencePitch { get; set; }
    public string? Error { get; set; }

    public static RecordingResult? Load(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<RecordingResult>(File.ReadAllText(path), ProjectFile.JsonOptions) : null;

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, ProjectFile.JsonOptions));
}
