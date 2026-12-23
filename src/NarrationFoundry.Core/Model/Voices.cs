using NarrationFoundry.Core.Engine;

namespace NarrationFoundry.Core.Model;

/// <param name="Engine">The engine that speaks it (see <see cref="SpeechEngines"/>).</param>
/// <param name="Language">BCP 47, e.g. en-GB.</param>
/// <param name="Kind">builtin, designed or cloned.</param>
/// <param name="Description">What it sounds like, when known: a Qwen speaker's character, or a designed voice's description.</param>
/// <param name="Country">ISO 3166 code of where it is from (US, GB, CN...), when known; plain "en" says nothing.</param>
public sealed record VoiceInfo(string Id, string Name, string Accent, string Gender, string Engine = SpeechEngines.Kokoro,
                               string Language = "en", string Kind = "builtin", string? Description = null, string? Country = null)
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

    /// <summary>What Qwen's speakers sound like (from the Qwen3-TTS model card), and where from when their language doesn't say.</summary>
    private static readonly Dictionary<string, (string Description, string? Country)> QwenSpeakerNotes = new()
    {
        [SpeechEngines.QwenPrefix + "ryan"] = ("Dynamic, with a strong rhythmic drive", null),
        [SpeechEngines.QwenPrefix + "aiden"] = ("Sunny and American, with a clear midrange", "US"),
        [SpeechEngines.QwenPrefix + "vivian"] = ("Bright, slightly edgy and young", null),
        [SpeechEngines.QwenPrefix + "serena"] = ("Warm, gentle and young", null),
        [SpeechEngines.QwenPrefix + "uncle_fu"] = ("Seasoned, with a low, mellow timbre", null),
        [SpeechEngines.QwenPrefix + "dylan"] = ("Youthful Beijing voice, clear and natural", null),
        [SpeechEngines.QwenPrefix + "eric"] = ("Lively Chengdu voice, with a slightly husky brightness", null),
        [SpeechEngines.QwenPrefix + "ono_anna"] = ("Playful, with a light, nimble timbre", null),
        [SpeechEngines.QwenPrefix + "sohee"] = ("Warm, with rich emotion", null),
    };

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
        return new VoiceInfo(id, name, accent, gender, SpeechEngines.Kokoro, accent == "British" ? "en-GB" : "en-US",
                             Country: accent == "British" ? "GB" : "US");
    }

    private static VoiceInfo FromEngine(string engine, EngineVoice v)
    {
        var notes = QwenSpeakerNotes.GetValueOrDefault(v.Id);
        return new(v.Id, v.Name, LanguageName(v.Language), Capitalize(v.Gender), engine, v.Language, v.Kind,
                   notes.Description, notes.Country ?? CountryOf(v.Language));
    }

    /// <summary>Where a language is from: its region if it names one (en-GB), else where it is mostly spoken; null for plain English.</summary>
    public static string? CountryOf(string language)
    {
        var parts = language.Split('-');
        if (parts.Length > 1 && parts[^1].Length == 2) return parts[^1].ToUpperInvariant();
        return parts[0] switch
        {
            "zh" => "CN", "ja" => "JP", "ko" => "KR", "de" => "DE", "fr" => "FR", "es" => "ES", "it" => "IT",
            "pt" => "PT", "ru" => "RU",
            _ => null,
        };
    }

    private static string LanguageName(string language) => language.Split('-')[0] switch
    {
        "en" => "English", "zh" => "Chinese", "ja" => "Japanese", "ko" => "Korean", "de" => "German",
        "fr" => "French", "es" => "Spanish", "it" => "Italian", "pt" => "Portuguese", "ru" => "Russian",
        _ => language,
    };

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
