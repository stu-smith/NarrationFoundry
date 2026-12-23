using NarrationFoundry.Core.Engine;

namespace NarrationFoundry.Core.Model;

/// <param name="Engine">The engine that speaks it (see <see cref="SpeechEngines"/>).</param>
/// <param name="Language">BCP 47, e.g. en-GB.</param>
/// <param name="Kind">builtin, designed or cloned.</param>
public sealed record VoiceInfo(string Id, string Name, string Accent, string Gender, string Engine = SpeechEngines.Kokoro,
                               string Language = "en", string Kind = "builtin")
{
    public string Display => Engine == SpeechEngines.Kokoro
        ? $"{Name} ({Accent} {Gender.ToLowerInvariant()})"
        : $"{Name} ({SpeechEngines.DisplayName(Engine)}, {(Accent + " " + Gender.ToLowerInvariant()).Trim()})";
}

/// <summary>
/// The voice catalogue: every engine's voices, Kokoro's first. Built in from the engines' known voices,
/// so it works before any engine has started, and updated from each engine's hello (<see cref="Update"/>).
/// </summary>
public static class Voices
{
    public const string Default = "af_heart";

    /// <summary>Kokoro's English voices (the annotations rely on misaki's English G2P).</summary>
    public static IReadOnlyList<string> KokoroIds { get; } =
    [
        "af_heart", "af_bella", "af_nicole", "af_aoede", "af_kore", "af_sarah", "af_nova",
        "af_sky", "af_alloy", "af_jessica", "af_river",
        "am_michael", "am_fenrir", "am_puck", "am_echo", "am_eric", "am_liam", "am_onyx",
        "am_adam", "am_santa",
        "bf_emma", "bf_isabella", "bf_alice", "bf_lily",
        "bm_george", "bm_fable", "bm_lewis", "bm_daniel",
    ];

    /// <summary>Qwen3-TTS CustomVoice's speakers, English natives first (as the worker lists them).</summary>
    private static readonly EngineVoice[] QwenBuiltins =
    [
        Qwen("ryan", "Ryan", "en", "male"), Qwen("aiden", "Aiden", "en", "male"),
        Qwen("vivian", "Vivian", "zh", "female"), Qwen("serena", "Serena", "zh", "female"),
        Qwen("uncle_fu", "Uncle Fu", "zh", "male"), Qwen("dylan", "Dylan", "zh", "male"),
        Qwen("eric", "Eric", "zh", "male"), Qwen("ono_anna", "Ono Anna", "ja", "female"),
        Qwen("sohee", "Sohee", "ko", "female"),
    ];

    private static EngineVoice Qwen(string id, string name, string language, string gender) =>
        new() { Id = SpeechEngines.QwenPrefix + id, Name = name, Language = language, Gender = gender };

    private static readonly object Gate = new();
    private static Dictionary<string, IReadOnlyList<VoiceInfo>> _byEngine = new()
    {
        [SpeechEngines.Kokoro] = KokoroIds.Select(DescribeKokoro).ToList(),
        [SpeechEngines.Qwen] = QwenBuiltins.Select(v => FromEngine(SpeechEngines.Qwen, v)).ToList(),
    };

    public static IReadOnlyList<VoiceInfo> All
    {
        get { lock (Gate) return _byEngine.Values.SelectMany(v => v).ToList(); }
    }

    public static IReadOnlyList<string> Ids => All.Select(v => v.Id).ToList();

    public static bool IsKnown(string? id) => id is not null && Find(id) is not null;

    public static VoiceInfo? Find(string id)
    {
        lock (Gate) return _byEngine.Values.SelectMany(v => v).FirstOrDefault(v => v.Id == id);
    }

    /// <summary>Replaces an engine's voices with those its worker reports (protocol 1 workers send ids only).</summary>
    public static void Update(EngineInfo info)
    {
        if (info.Voices.Count == 0) return;
        var voices = info.Voices.Select(v => v.Name == v.Id && info.Engine == SpeechEngines.Kokoro ? DescribeKokoro(v.Id) : FromEngine(info.Engine, v)).ToList();
        lock (Gate) _byEngine = new(_byEngine) { [info.Engine] = voices };
    }

    public static VoiceInfo Describe(string id) => Find(id) ?? DescribeKokoro(id);

    /// <summary>A Kokoro voice from its id: af_heart is an American female voice called Heart.</summary>
    private static VoiceInfo DescribeKokoro(string id)
    {
        string accent = id.StartsWith('b') ? "British" : "American";
        string gender = id.Length > 1 && id[1] == 'm' ? "Male" : "Female";
        string name = id.Length > 3 ? char.ToUpperInvariant(id[3]) + id[4..] : id;
        return new VoiceInfo(id, name, accent, gender, SpeechEngines.Kokoro, accent == "British" ? "en-GB" : "en-US");
    }

    private static VoiceInfo FromEngine(string engine, EngineVoice v) =>
        new(v.Id, v.Name, LanguageName(v.Language), Capitalize(v.Gender), engine, v.Language, v.Kind);

    private static string LanguageName(string language) => language.Split('-')[0] switch
    {
        "en" => "English", "zh" => "Chinese", "ja" => "Japanese", "ko" => "Korean", "de" => "German",
        "fr" => "French", "es" => "Spanish", "it" => "Italian", "pt" => "Portuguese", "ru" => "Russian",
        _ => language,
    };

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
