using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace NarrationFoundry.Core.Model;

/// <summary>One text-to-speech sample: plain text plus annotated regions.</summary>
public sealed partial class Sample : ObservableObject
{
    [ObservableProperty] public partial string Id { get; set; } = Ids.New();
    [ObservableProperty] public partial string Name { get; set; } = "New sample";

    /// <summary>Export file name without extension; defaults to the sample name.</summary>
    [ObservableProperty] public partial string? FileName { get; set; }

    /// <summary>The text to speak. Change it with <see cref="ReplaceText"/> to keep regions aligned.</summary>
    [ObservableProperty] public partial string Text { get; set; } = "";

    /// <summary>Voice id, or null for the project default.</summary>
    [ObservableProperty] public partial string? Voice { get; set; }

    /// <summary>Overall speed, or null for the project default.</summary>
    [ObservableProperty] public partial double? Speed { get; set; }

    /// <summary>Overall pitch shift in semitones.</summary>
    [ObservableProperty] public partial double Pitch { get; set; }

    /// <summary>Overall pitch range multiplier (0 monotone, 1 natural).</summary>
    [ObservableProperty] public partial double PitchRange { get; set; } = 1.0;

    [ObservableProperty] public partial string? Notes { get; set; }

    /// <summary>
    /// Optional recording of someone reading the text: the speech follows its timing and intonation.
    /// A path relative to the project file's folder, or absolute (see <see cref="ReferenceRecordings"/>).
    /// </summary>
    [ObservableProperty] public partial string? ReferenceAudio { get; set; }

    /// <summary>How closely to follow the reference recording's timing (sound lengths and pauses): 0 ignores it, 1 follows it fully.</summary>
    [ObservableProperty] public partial double ReferenceTiming { get; set; } = 1.0;

    /// <summary>How closely to follow the reference recording's pitch (its melody): 0 ignores it, 1 follows it fully.</summary>
    [ObservableProperty] public partial double ReferencePitch { get; set; } = 1.0;

    /// <summary>Files saved before timing and pitch were separate had one strength for both; reading it sets both.</summary>
    [JsonPropertyName("referenceStrength")]
    public double? LegacyReferenceStrength
    {
        get => null;
        set
        {
            if (value is not { } v) return;
            ReferenceTiming = v;
            ReferencePitch = v;
        }
    }

    /// <summary>Silence between lines in ms, or null for the default (200 ms).</summary>
    [ObservableProperty] public partial double? LineGapMs { get; set; }

    /// <summary>Extra silence between sentences within a line, in ms (null or 0 for none).</summary>
    [ObservableProperty] public partial double? SentencePauseMs { get; set; }

    /// <summary>Breath sounds in the pauses before sentences and lines: off (null), subtle or natural.</summary>
    [ObservableProperty] public partial string? Breaths { get; set; }

    /// <summary>The delivery preset last applied (see <see cref="DeliveryPresets"/>); the values it set are stored explicitly.</summary>
    [ObservableProperty] public partial string? Delivery { get; set; }

    /// <summary>
    /// Which take of a sampling engine's (Qwen's) reading: another number gives another reading of the
    /// same text. Kokoro is deterministic and ignores it.
    /// </summary>
    [ObservableProperty] public partial int Take { get; set; }

    public ObservableCollection<Region> Regions { get; set; } = [];

    /// <summary>
    /// Replaces the text and moves, resizes or removes regions to follow the edit, as if the
    /// change had been typed. Returns the regions that were removed because their text was deleted.
    /// </summary>
    public IReadOnlyList<Region> ReplaceText(string newText)
    {
        var removed = TextEdits.Apply(Text, newText, Regions);
        Text = newText;
        return removed;
    }

    public string TextOf(Region r)
    {
        int a = Math.Clamp(r.Start, 0, Text.Length), b = Math.Clamp(r.End, a, Text.Length);
        return Text[a..b];
    }

    public string ExportName => string.IsNullOrWhiteSpace(FileName) ? Name : FileName!;
}
