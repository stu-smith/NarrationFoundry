using NarrationFoundry.Core.Model;

namespace NarrationFoundry.Core.Engine;

public sealed class SynthesisRequest
{
    public string Text { get; set; } = "";
    public List<Region> Regions { get; set; } = [];
    public string Voice { get; set; } = Voices.Default;
    public double Speed { get; set; } = 1.0;
    public double Pitch { get; set; }
    public double PitchRange { get; set; } = 1.0;
    public Dictionary<string, string> Lexicon { get; set; } = [];

    /// <summary>Output file; the extension picks the format (wav, flac, ogg, mp3).</summary>
    public string Output { get; set; } = "";

    /// <summary>Optional second render with prosody ignored (pronunciations kept), for A/B listening.</summary>
    public string? BaselineOutput { get; set; }

    /// <summary>Full path of a recording of the text to follow (timing and intonation), if any.</summary>
    public string? ReferenceAudio { get; set; }

    /// <summary>How closely to follow <see cref="ReferenceAudio"/>'s timing: 0 ignores it, 1 follows it fully.</summary>
    public double ReferenceTiming { get; set; } = 1.0;

    /// <summary>How closely to follow <see cref="ReferenceAudio"/>'s pitch: 0 ignores it, 1 follows it fully.</summary>
    public double ReferencePitch { get; set; } = 1.0;

    /// <summary>Silence between lines in ms, or null for the engine default (200).</summary>
    public double? LineGapMs { get; set; }

    /// <summary>Extra silence between sentences within a line, in ms.</summary>
    public double? SentencePauseMs { get; set; }

    /// <summary>off, subtle or natural (see <see cref="Model.BreathModes"/>).</summary>
    public string? Breaths { get; set; }

    /// <param name="projectPath">The project file, which relative reference-recording paths are resolved against.</param>
    public static SynthesisRequest For(Project project, Sample sample, string output, string? baselineOutput = null,
                                       string? projectPath = null) => new()
    {
        Text = sample.Text,
        Regions = sample.Regions.ToList(),
        Voice = Voices.IsKnown(sample.Voice) ? sample.Voice! : project.DefaultVoice,
        Speed = sample.Speed ?? project.DefaultSpeed,
        Pitch = sample.Pitch,
        PitchRange = sample.PitchRange,
        Lexicon = project.LexiconMap(),
        Output = output,
        BaselineOutput = baselineOutput,
        ReferenceAudio = ReferenceRecordings.Resolve(sample.ReferenceAudio, projectPath),
        ReferenceTiming = sample.ReferenceTiming,
        ReferencePitch = sample.ReferencePitch,
        LineGapMs = sample.LineGapMs,
        SentencePauseMs = sample.SentencePauseMs,
        Breaths = Model.BreathModes.IsOn(sample.Breaths) ? sample.Breaths : null,
    };

    /// <summary>Identifies the audio this request produces, so unchanged samples need not be re-rendered.</summary>
    public string ContentKey()
    {
        var copy = new SynthesisRequest
        {
            Text = Text, Regions = Regions, Voice = Voice, Speed = Speed, Pitch = Pitch,
            PitchRange = PitchRange, Lexicon = new(Lexicon.OrderBy(kv => kv.Key)),
            ReferenceAudio = ReferenceAudio, ReferenceTiming = ReferenceTiming, ReferencePitch = ReferencePitch,
            LineGapMs = LineGapMs, SentencePauseMs = SentencePauseMs, Breaths = Breaths,
        };
        string json = System.Text.Json.JsonSerializer.Serialize(copy, ProjectFile.JsonOptions);
        // A re-recorded reference changes the audio even though its path is the same.
        if (ReferenceAudio is not null && File.Exists(ReferenceAudio))
            json += $"|{File.GetLastWriteTimeUtc(ReferenceAudio).Ticks}:{new FileInfo(ReferenceAudio).Length}";
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)))[..16];
    }
}

public sealed class SynthesisResult
{
    public string Output { get; set; } = "";
    public double Duration { get; set; }
    public int SampleRate { get; set; }
    public double SynthSeconds { get; set; }
    public List<string> Phonemes { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public List<TokenTiming> Tokens { get; set; } = [];
    public double F0Rate { get; set; } = 80;
    public List<double?> F0Predicted { get; set; } = [];
    public List<double?> F0Final { get; set; } = [];

    /// <summary>The reference recording's pitch contour as followed (on the sample's voice), when one was used.</summary>
    public List<double?> F0Reference { get; set; } = [];
    public List<double> Envelope { get; set; } = [];
    public BaselineResult? Baseline { get; set; }
}

public sealed class BaselineResult
{
    public string Output { get; set; } = "";
    public double Duration { get; set; }
}

/// <summary>One G2P token: its phonemes, where they came from, when it is spoken and where it is in the text.</summary>
public sealed class TokenTiming
{
    public string Text { get; set; } = "";
    public string Phonemes { get; set; } = "";

    /// <summary>markup (region), lexicon, gold / silver (dictionary), derived, guessed (espeak-ng fallback), punct.</summary>
    public string Source { get; set; } = "";
    public double? Start { get; set; }
    public double? End { get; set; }
    public string Controls { get; set; } = "";
    public int? CharStart { get; set; }
    public int? CharEnd { get; set; }

    /// <summary>Index of the (non-empty) text line the token is on.</summary>
    public int? Line { get; set; }

    public bool IsGuessed => Source == "guessed";
}

public sealed class PhonemizeResult
{
    public string Phonemes { get; set; } = "";
    public List<TokenTiming> Tokens { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
}

public sealed class EngineInfo
{
    public int Protocol { get; set; }
    public List<string> Voices { get; set; } = [];
    public int SampleRate { get; set; }
    public List<string> Formats { get; set; } = [];
}

public sealed class EngineException(string message) : Exception(message);
