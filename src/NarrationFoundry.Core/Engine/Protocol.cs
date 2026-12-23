using System.Text.Json;
using System.Text.Json.Serialization;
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

    /// <summary>Which take of a sampling engine's reading (see <see cref="Sample.Take"/>); 0 is the first.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Take { get; set; }

    /// <summary>Say-as respellings from the lexicon ({lowercase word: text}), for engines without phoneme input.</summary>
    public Dictionary<string, string>? Respellings { get; set; }

    /// <summary>The engine that speaks <see cref="Voice"/> (from its id; not sent to the worker).</summary>
    [JsonIgnore] public string Engine => SpeechEngines.For(Voice);

    /// <summary>Qwen model size (0.6b or 1.7b), for Qwen voices only. Picks the worker rather than being read by it.</summary>
    public string? ModelSize { get; set; }

    /// <summary>The device class (cpu or cuda) a sampling engine runs on, for Qwen voices only: a seeded
    /// render is only reproducible on the same kind of device. Picks the worker rather than being read by it.</summary>
    public string? Device { get; set; }

    /// <summary>The clip (and its transcript) a project's own voice is cloned from, for qwen-clone: and qwen-design: voices.</summary>
    public VoiceClone? VoiceClone { get; set; }

    /// <summary>The Qwen models the request needs: built-in speakers, or cloning for a project's own voice.</summary>
    [JsonIgnore]
    public QwenModels QwenModels => Engine != SpeechEngines.Qwen ? QwenModels.None
        : Voice.StartsWith(SpeechEngines.QwenPrefix, StringComparison.Ordinal) ? QwenModels.CustomVoice : QwenModels.Base;

    /// <summary>Warnings about how the request was made, added to the result's (e.g. 1.7B not enabled, so 0.6B).</summary>
    [JsonIgnore] public List<string> Notes { get; set; } = [];

    /// <param name="projectPath">The project file, which relative reference-recording paths are resolved against.</param>
    public static SynthesisRequest For(Project project, Sample sample, string output, string? baselineOutput = null,
                                       string? projectPath = null)
    {
        string voice = project.IsKnownVoice(sample.Voice) ? sample.Voice! : project.DefaultVoice;
        var own = project.FindVoice(voice);
        bool qwen = SpeechEngines.For(voice) == SpeechEngines.Qwen;
        var respellings = qwen ? project.RespellingMap() : null;
        string? size = qwen ? SpeechEngines.NormalizeQwenModelSize(project.QwenModelSize) : null;
        var notes = new List<string>();
        if (size == "1.7b" && !SpeechEngines.LargeQwenEnabled)
        {
            size = "0.6b";
            notes.Add("The project uses the Qwen 1.7B model, which is not enabled on this machine (see Settings), so this was rendered with 0.6B.");
        }
        return new()
        {
            Text = sample.Text,
            Regions = sample.Regions.ToList(),
            Voice = voice,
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
            Take = qwen ? sample.Take : 0,
            Respellings = respellings is { Count: > 0 } ? respellings : null,
            ModelSize = size,
            Notes = notes,
            VoiceClone = own is null ? null : new VoiceClone
            {
                Audio = ReferenceRecordings.Resolve(own.Audio, projectPath) ?? "",
                Text = own.Transcript?.Trim() ?? "",
            },
            Device = qwen ? SpeechEngines.DeviceClass(SpeechEngines.QwenDevice) : null,
        };
    }

    /// <summary>Identifies the audio this request produces, so unchanged samples need not be re-rendered.</summary>
    public string ContentKey()
    {
        var copy = new SynthesisRequest
        {
            Text = Text, Regions = Regions, Voice = Voice, Speed = Speed, Pitch = Pitch,
            PitchRange = PitchRange, Lexicon = new(Lexicon.OrderBy(kv => kv.Key)),
            ReferenceAudio = ReferenceAudio, ReferenceTiming = ReferenceTiming, ReferencePitch = ReferencePitch,
            LineGapMs = LineGapMs, SentencePauseMs = SentencePauseMs, Breaths = Breaths, Take = Take,
            Respellings = Respellings is null ? null : new(Respellings.OrderBy(kv => kv.Key)),
            ModelSize = ModelSize, Device = Device, VoiceClone = VoiceClone,
        };
        string json = System.Text.Json.JsonSerializer.Serialize(copy, ProjectFile.JsonOptions);
        // A re-recorded reference changes the audio even though its path is the same.
        foreach (var file in new[] { ReferenceAudio, VoiceClone?.Audio })
            if (file is not null && File.Exists(file))
                json += $"|{File.GetLastWriteTimeUtc(file).Ticks}:{new FileInfo(file).Length}";
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)))[..16];
    }
}

/// <summary>A clip to clone a voice from, and what is said in it (empty: clone from the sound of the voice alone).</summary>
public sealed class VoiceClone
{
    /// <summary>Full path of the clip.</summary>
    public string Audio { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>A designed voice's clip, from <see cref="EngineService.DesignVoiceAsync"/>.</summary>
public sealed class DesignResult
{
    public string Output { get; set; } = "";
    public double Duration { get; set; }
    public List<string> Warnings { get; set; } = [];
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

    /// <summary>
    /// markup (region), lexicon, gold / silver (dictionary), derived, guessed (espeak-ng fallback), punct;
    /// aligned for engines whose timings are measured from the audio (no phonemes).
    /// </summary>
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

/// <summary>The worker's hello. Protocol 1 workers (Kokoro only) send no engine or capabilities, and voices as ids.</summary>
public sealed class EngineInfo
{
    public int Protocol { get; set; }

    /// <summary>The backend the worker runs, e.g. kokoro.</summary>
    public string Engine { get; set; } = "kokoro";

    /// <summary>Which controls the engine honours; Kokoro's (all of them) when the worker does not say.</summary>
    public EngineCapabilities Capabilities { get; set; } = new();

    [JsonConverter(typeof(EngineVoiceListConverter))]
    public List<EngineVoice> Voices { get; set; } = [];
    public int SampleRate { get; set; }
    public List<string> Formats { get; set; } = [];
}

/// <summary>What an engine can do with a sample's regions and settings. Defaults are Kokoro's.</summary>
public sealed class EngineCapabilities
{
    /// <summary>Pronunciation regions and the lexicon (phoneme input).</summary>
    public bool Phonemes { get; set; } = true;
    public bool Stress { get; set; } = true;
    public bool RegionPitch { get; set; } = true;
    public bool RegionRate { get; set; } = true;
    public bool Contour { get; set; } = true;
    public bool PitchRange { get; set; } = true;
    public bool Energy { get; set; } = true;
    public bool Pauses { get; set; } = true;
    public bool Volume { get; set; } = true;

    /// <summary>Follows a reference recording's timing and pitch.</summary>
    public bool ReferenceProsody { get; set; } = true;

    /// <summary>exact (from the model), aligned (measured from the audio afterwards) or none.</summary>
    public string WordTimings { get; set; } = "exact";

    /// <summary>Results carry the model's own predicted pitch curve as well as the final one.</summary>
    public bool F0Predicted { get; set; } = true;
    public bool VoiceDesign { get; set; }
    public bool VoiceClone { get; set; }

    /// <summary>Says words as their say-as respellings (engines without phoneme input).</summary>
    public bool Respellings { get; set; }

    /// <summary>Samples, so another take number gives another reading.</summary>
    public bool Takes { get; set; }
}

public sealed class EngineVoice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>BCP 47, e.g. en-GB.</summary>
    public string Language { get; set; } = "";
    public string Gender { get; set; } = "";

    /// <summary>builtin, designed or cloned.</summary>
    public string Kind { get; set; } = "builtin";
}

/// <summary>Reads a voice list of objects (protocol 2) or of plain ids (protocol 1).</summary>
internal sealed class EngineVoiceListConverter : JsonConverter<List<EngineVoice>>
{
    public override List<EngineVoice> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        return doc.RootElement.EnumerateArray()
            .Select(e => e.ValueKind == JsonValueKind.String
                ? new EngineVoice { Id = e.GetString()!, Name = e.GetString()! }
                : e.Deserialize<EngineVoice>(options)!)
            .ToList();
    }

    public override void Write(Utf8JsonWriter writer, List<EngineVoice> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var voice in value) JsonSerializer.Serialize(writer, voice, options);
        writer.WriteEndArray();
    }
}

public sealed class EngineException(string message) : Exception(message);
