using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using NarrationFoundry.Core;
using NarrationFoundry.Core.Engine;
using NarrationFoundry.Core.Model;

namespace NarrationFoundry.Mcp;

/// <summary>MCP tools over .ttsproj files. Each call loads the file, applies the change and saves it.</summary>
[McpServerToolType]
public sealed class ProjectTools(EngineService engine)
{
    private const string PathDesc = "Path to the .ttsproj file (absolute, or relative to the working directory).";
    private const string SampleDesc = "Sample id or name.";
    private const string DeliveryDesc = "Delivery preset: calm, excited, trailer or conversational (see get_guide). Writes its speed, pitch, pitch range, sentence pause and line gap into the sample (other parameters in the same call override them) and sets the pitch of emphasis regions.";
    private const string SentencePauseDesc = "Extra silence between sentences within a line, in ms.";
    private const string LineGapDesc = "Silence between lines in ms (default 200).";
    private const string BreathsDesc = "Quiet in-breaths before sentences and lines: off, subtle or natural.";
    private const string ReferenceTimingDesc = "How closely to follow the recording's timing (the length of each sound and pause): 0 ignores it, 1 (the default) follows it fully.";
    private const string ReferencePitchDesc = "How closely to follow the recording's pitch (its melody): 0 ignores it, 1 (the default) follows it fully.";
    private const string ReferenceStrengthDesc = "Sets referenceTiming and referencePitch together (either given separately overrides it).";
    private const string SayAsDesc = "Respelling said instead of the covered word(s) by Qwen voices, which take text rather than phonemes, e.g. Chumley for Cholmondeley. Empty string removes it.";
    private const string TakeDesc = "Qwen voices: which reading of the text (0 is the first). Another number gives another take, e.g. when one sounds wrong. Kokoro ignores it.";
    private const string QwenModelSizeDesc = "The Qwen3-TTS model for this project's Qwen voices: 0.6b (default) or 1.7b. 1.7b needs enabling in the app's Settings on this machine; until then it renders with 0.6b.";
    private const string CueDesc ="Cue name (no spaces): the time the region's first word is spoken is exported as this cue in the word timings. Empty string removes it.";

    // ------------------------------------------------------------------ reference

    [McpServerTool(Name = "get_guide", ReadOnly = true, Idempotent = true)]
    [Description("Reference for region properties, the phoneme set used for pronunciations, the quick markup syntax and the suggested workflow.")]
    public static string GetGuide() => Guide.Full;

    [McpServerTool(Name = "list_voices", ReadOnly = true, Idempotent = true)]
    [Description("Lists the voices, and the engines that speak them with what each can do (capabilities: which region and sample properties it honours). " +
                 "With a project path, its own designed and cloned voices come first.")]
    public static string ListVoices([Description("Optional project whose own voices to include.")] string? path = null) => Json(new
    {
        engines = new[] { SpeechEngines.Kokoro, SpeechEngines.Qwen }.Select(e => new
        {
            id = e,
            name = SpeechEngines.DisplayName(e),
            description = SpeechEngines.Description(e),
            capabilities = SpeechEngines.Capabilities(e),
        }),
        voices = (path is null ? Voices.All : Load(path).Project.AllVoices())
            .Select(v => new { v.Id, v.Name, v.Accent, v.Gender, v.Engine, v.Language, v.Kind }),
    });

    // ------------------------------------------------------------------ the project's own voices

    [McpServerTool(Name = "design_voice")]
    [Description("Creates a voice from a description (e.g. \"a warm, older British woman, slow and low\") and adds it to the project as qwen-design:<id>, " +
                 "for samples to use like any voice. Renders a short clip of the voice once (Qwen's 1.7B VoiceDesign model; needs Qwen set up " +
                 "and 1.7B enabled in the app) and clones it for every sample, so the voice stays the same. Another take gives another voice for the same description.")]
    public async Task<string> DesignVoice(
        [Description(PathDesc)] string path,
        string name,
        [Description("What the voice should sound like: age, gender, accent, pace, character.")] string description,
        [Description("What the clip says (default: a short varied line). The voice is cloned from it, so a line in the style of the script works best.")] string? text = null,
        [Description("Which of the voices the description gives (default 0).")] int take = 0,
        [Description("Replace this existing designed voice (id or name) instead of adding a new one, e.g. to try another take.")] string? replace = null,
        CancellationToken ct = default)
    {
        var (project, full) = Load(path);
        var existing = replace is null ? null : FindVoice(project, replace);
        string clip = ProjectVoice.NewClipPath(full, name);
        string line = string.IsNullOrWhiteSpace(text) ? ProjectVoice.DefaultDesignLine : text.Trim();
        var result = await Setup(async () =>
        {
            try { return await engine.DesignVoiceAsync(description.Trim(), line, clip, Math.Max(take, 0), project.QwenModelSize, ct); }
            catch (InvalidOperationException e) when (e is not QwenNotSetUpException) { throw new McpException(e.Message); }
        });
        return Edit(path, (p, f) =>
        {
            var v = existing is null ? null : p.Voices.FirstOrDefault(x => x.Id == existing.Id);
            if (v is null) p.Voices.Add(v = new ProjectVoice { Kind = ProjectVoice.Designed });
            v.Name = name;
            v.Description = description.Trim();
            v.DesignTake = Math.Max(take, 0);
            v.Audio = ReferenceRecordings.Store(result.Output, f);
            v.Transcript = line;
            return new { voice = VoiceDetail(v), clip = result.Output, seconds = Math.Round(result.Duration, 2), result.Warnings };
        });
    }

    [McpServerTool(Name = "add_cloned_voice")]
    [Description("Adds a voice cloned from a recording to the project as qwen-clone:<id>, for samples to use like any voice (Qwen's Base model; needs Qwen set up in the app). " +
                 "5 to 20 seconds of one person speaking clearly works best, with its transcript. Only clone a voice with its owner's permission. " +
                 "The recording is copied into the project's voices folder.")]
    public static string AddClonedVoice(
        [Description(PathDesc)] string path,
        string name,
        [Description("The recording (wav, flac, ogg or mp3), or omit and give fromSample.")] string? audio = null,
        [Description("What is said in the recording. Without it the voice is cloned from its sound alone, which is less close.")] string? transcript = null,
        [Description("Clone the reading attached to this sample (its referenceAudio), with the sample's text as the transcript.")] string? fromSample = null)
    {
        return Edit(path, (project, full) =>
        {
            string source;
            if (fromSample is not null)
            {
                var s = FindSample(project, fromSample);
                source = ReferenceRecordings.Resolve(s.ReferenceAudio, full) ?? throw new McpException($"'{s.Name}' has no recording (referenceAudio).");
                transcript ??= s.Text;
            }
            else
            {
                source = audio is not null ? FullPath(audio) : throw new McpException("Give audio or fromSample.");
            }
            if (!File.Exists(source)) throw new McpException($"Recording not found: {source}");
            if (!ReferenceRecordings.IsSupported(source))
                throw new McpException($"The engine reads {string.Join(", ", ReferenceRecordings.Formats)} recordings. Convert it first.");
            string clip = Path.ChangeExtension(ProjectVoice.NewClipPath(full, name), Path.GetExtension(source));
            Directory.CreateDirectory(Path.GetDirectoryName(clip)!);
            File.Copy(source, clip, overwrite: true);
            var v = new ProjectVoice
            {
                Name = name, Kind = ProjectVoice.Cloned, Audio = ReferenceRecordings.Store(clip, full),
                Transcript = string.IsNullOrWhiteSpace(transcript) ? null : transcript.Trim(),
            };
            project.Voices.Add(v);
            return VoiceDetail(v);
        });
    }

    [McpServerTool(Name = "remove_voice", Destructive = true)]
    [Description("Removes one of the project's own voices. Samples that used it go back to the project default voice (its clip file is left in the voices folder).")]
    public static string RemoveVoice([Description(PathDesc)] string path, [Description("Voice id (qwen-design:..., qwen-clone:...) or name.")] string voice)
    {
        return Edit(path, (project, _) =>
        {
            var v = FindVoice(project, voice);
            project.Voices.Remove(v);
            var reset = project.Samples.Where(s => s.Voice == v.VoiceId).ToList();
            foreach (var s in reset) s.Voice = null;
            if (project.DefaultVoice == v.VoiceId) project.DefaultVoice = Voices.Default;
            return new { removed = v.VoiceId, samplesReset = reset.Select(s => s.Name) };
        });
    }

    // ------------------------------------------------------------------ project

    [McpServerTool(Name = "create_project")]
    [Description("Creates a new, empty project file.")]
    public static string CreateProject(
        [Description(PathDesc)] string path,
        [Description("Project name.")] string? name = null,
        [Description("Default voice id (see list_voices).")] string? defaultVoice = null,
        [Description("Overwrite an existing file.")] bool overwrite = false)
    {
        string full = FullPath(path);
        if (File.Exists(full) && !overwrite) throw new McpException($"{full} already exists (pass overwrite=true to replace it).");
        var project = new Project { Name = name ?? Path.GetFileNameWithoutExtension(full) };
        if (defaultVoice is not null) project.DefaultVoice = CheckVoice(defaultVoice);
        ProjectFile.Save(project, full);
        return Json(ProjectSummary(project, full));
    }

    [McpServerTool(Name = "get_project", ReadOnly = true, Idempotent = true)]
    [Description("Project settings, lexicon and a list of samples (id, name, text, region count).")]
    public static string GetProject([Description(PathDesc)] string path)
    {
        var (project, full) = Load(path);
        return Json(ProjectSummary(project, full));
    }

    [McpServerTool(Name = "update_project_settings")]
    [Description("Changes project-wide settings. Omitted parameters are left unchanged.")]
    public static string UpdateProjectSettings(
        [Description(PathDesc)] string path,
        string? name = null,
        [Description("Default voice id.")] string? defaultVoice = null,
        [Description("Default speed (1 = normal).")] double? defaultSpeed = null,
        [Description("Folder for export_all, relative to the project file.")] string? exportFolder = null,
        [Description("wav, flac, ogg or mp3.")] string? exportFormat = null,
        [Description("Write <sample>.words.json (word, line and cue timings) beside each exported audio file. On by default.")] bool? exportWordTimings = null,
        [Description("Subtitles written beside each exported audio file: none, srt, vtt or both.")] string? exportSubtitles = null,
        [Description(QwenModelSizeDesc)] string? qwenModelSize = null)
    {
        return Edit(path, (project, full) =>
        {
            if (qwenModelSize is not null) project.QwenModelSize = QwenModelSize(qwenModelSize);
            if (name is not null) project.Name = name;
            if (defaultVoice is not null) project.DefaultVoice = CheckVoice(defaultVoice, project);
            if (defaultSpeed is not null) project.DefaultSpeed = CheckRange("defaultSpeed", defaultSpeed.Value, 0.3, 3);
            if (exportFolder is not null) project.ExportFolder = exportFolder;
            if (exportFormat is not null) project.ExportFormat = Format(exportFormat);
            if (exportWordTimings is not null) project.ExportWordTimings = exportWordTimings.Value;
            if (exportSubtitles is not null) project.ExportSubtitles = SubtitleOption(exportSubtitles);
            return ProjectSummary(project, full);
        });
    }

    [McpServerTool(Name = "set_lexicon_entry")]
    [Description("Adds or changes a project-wide pronunciation: every occurrence of the word (case-insensitive) uses it unless a region overrides it. Kokoro voices use the phonemes, Qwen voices the sayAs respelling; give either or both (omitted ones are left unchanged).")]
    public static string SetLexiconEntry(
        [Description(PathDesc)] string path,
        string word,
        [Description("Phonemes for Kokoro voices, e.g. wˈɪn. Empty string removes them.")] string? phonemes = null,
        [Description("Respelling for Qwen voices, e.g. Win for Nguyen. Empty string removes it.")] string? sayAs = null)
    {
        if (phonemes is null && sayAs is null) throw new McpException("Give phonemes, sayAs or both.");
        return Edit(path, (project, _) =>
        {
            var entry = project.Lexicon.FirstOrDefault(e => string.Equals(e.Word, word, StringComparison.OrdinalIgnoreCase));
            if (entry is null) project.Lexicon.Add(entry = new LexiconEntry { Word = word.Trim() });
            if (phonemes is not null) entry.Phonemes = phonemes.Trim().Trim('/');
            if (sayAs is not null) entry.SayAs = sayAs.Trim() is { Length: > 0 } say ? say : null;
            return project.Lexicon;
        });
    }

    [McpServerTool(Name = "remove_lexicon_entry", Destructive = true)]
    [Description("Removes a project-wide pronunciation.")]
    public static string RemoveLexiconEntry([Description(PathDesc)] string path, string word)
    {
        return Edit(path, (project, _) =>
        {
            var entry = project.Lexicon.FirstOrDefault(e => string.Equals(e.Word, word, StringComparison.OrdinalIgnoreCase))
                        ?? throw new McpException($"'{word}' is not in the lexicon.");
            project.Lexicon.Remove(entry);
            return project.Lexicon;
        });
    }

    // ------------------------------------------------------------------ samples

    [McpServerTool(Name = "get_sample", ReadOnly = true, Idempotent = true)]
    [Description("A sample's text, settings and regions. Each region lists the text it covers and a summary of its properties.")]
    public static string GetSample([Description(PathDesc)] string path, [Description(SampleDesc)] string sample)
    {
        var (project, _) = Load(path);
        return Json(SampleDetail(project, FindSample(project, sample)));
    }

    [McpServerTool(Name = "add_sample")]
    [Description("Adds a sample. Give plain `text`, or `markup` to create text and regions in one go (see get_guide), e.g. \"I didn't say *she* stole it.\".")]
    public static string AddSample(
        [Description(PathDesc)] string path,
        string name,
        [Description("Plain text to speak.")] string? text = null,
        [Description("Annotated markup; alternative to text.")] string? markup = null,
        [Description("Voice id; omit for the project default.")] string? voice = null,
        [Description("Speed multiplier; omit for the project default.")] double? speed = null,
        [Description("Overall pitch shift in semitones.")] double? pitch = null,
        [Description("Overall pitch range (0 monotone, 1 natural).")] double? pitchRange = null,
        [Description("Export file name without extension; defaults to the name.")] string? fileName = null,
        string? notes = null,
        [Description("Recording of someone reading the text (wav, flac, ogg or mp3; absolute, or relative to the working directory). The speech follows its timing and intonation; regions still apply on top. Only used on single-line text. Empty string removes it.")] string? referenceAudio = null,
        [Description(ReferenceTimingDesc)] double? referenceTiming = null,
        [Description(ReferencePitchDesc)] double? referencePitch = null,
        [Description(ReferenceStrengthDesc)] double? referenceStrength = null,
        [Description(DeliveryDesc)] string? delivery = null,
        [Description(SentencePauseDesc)] double? sentencePauseMs = null,
        [Description(LineGapDesc)] double? lineGapMs = null,
        [Description(BreathsDesc)] string? breaths = null,
        [Description(TakeDesc)] int? take = null,
        [Description("Insert at this index (default: end).")] int? index = null)
    {
        return Edit(path, (project, full) =>
        {
            var s = new Sample { Name = name, FileName = fileName, Notes = notes };
            SetContent(s, text, markup);
            ApplyDelivery(s, delivery);
            ApplySampleSettings(project, s, voice, speed, pitch, pitchRange);
            ApplyPacing(s, sentencePauseMs, lineGapMs, breaths);
            ApplyReference(s, full, referenceAudio, referenceTiming ?? referenceStrength, referencePitch ?? referenceStrength);
            ApplyTake(s, take);
            project.Samples.Insert(Math.Clamp(index ?? project.Samples.Count, 0, project.Samples.Count), s);
            return SampleDetail(project, s);
        });
    }

    [McpServerTool(Name = "update_sample")]
    [Description("Changes a sample. Omitted parameters are left unchanged. A new `text` keeps existing regions attached to the words they covered (regions whose words are deleted are removed); `markup` replaces the text and all regions.")]
    public static string UpdateSample(
        [Description(PathDesc)] string path,
        [Description(SampleDesc)] string sample,
        string? name = null,
        string? text = null,
        string? markup = null,
        [Description("Voice id; empty string for the project default.")] string? voice = null,
        double? speed = null,
        double? pitch = null,
        double? pitchRange = null,
        string? fileName = null,
        string? notes = null,
        [Description("Recording of someone reading the text (wav, flac, ogg or mp3; absolute, or relative to the working directory). The speech follows its timing and intonation; regions still apply on top. Only used on single-line text. Empty string removes it.")] string? referenceAudio = null,
        [Description(ReferenceTimingDesc)] double? referenceTiming = null,
        [Description(ReferencePitchDesc)] double? referencePitch = null,
        [Description(ReferenceStrengthDesc)] double? referenceStrength = null,
        [Description(DeliveryDesc)] string? delivery = null,
        [Description(SentencePauseDesc + " 0 for none.")] double? sentencePauseMs = null,
        [Description(LineGapDesc + " Negative resets it to the default.")] double? lineGapMs = null,
        [Description(BreathsDesc)] string? breaths = null,
        [Description(TakeDesc)] int? take = null)
    {
        return Edit(path, (project, full) =>
        {
            var s = FindSample(project, sample);
            if (name is not null) s.Name = name;
            if (fileName is not null) s.FileName = fileName.Length == 0 ? null : fileName;
            if (notes is not null) s.Notes = notes;
            List<object>? removed = null;
            if (markup is not null) SetContent(s, null, markup);
            else if (text is not null) removed = s.ReplaceText(text).Select(r => (object)new { r.Id, summary = RegionTools.Summary(r) }).ToList();
            ApplyDelivery(s, delivery);
            ApplySampleSettings(project, s, voice, speed, pitch, pitchRange);
            ApplyPacing(s, sentencePauseMs, lineGapMs, breaths);
            ApplyReference(s, full, referenceAudio, referenceTiming ?? referenceStrength, referencePitch ?? referenceStrength);
            ApplyTake(s, take);
            return new { sample = SampleDetail(project, s), removedRegions = removed };
        });
    }

    [McpServerTool(Name = "delete_sample", Destructive = true)]
    [Description("Deletes a sample.")]
    public static string DeleteSample([Description(PathDesc)] string path, [Description(SampleDesc)] string sample)
    {
        return Edit(path, (project, full) =>
        {
            project.Samples.Remove(FindSample(project, sample));
            return ProjectSummary(project, full);
        });
    }

    // ------------------------------------------------------------------ regions

    [McpServerTool(Name = "add_region")]
    [Description("Highlights part of a sample's text and gives it speech properties. Locate it with `match` (text to find, optionally the n-th `occurrence`) or with character offsets `start`/`end`. Regions may overlap other regions.")]
    public static string AddRegion(
        [Description(PathDesc)] string path,
        [Description(SampleDesc)] string sample,
        [Description("Text to find in the sample.")] string? match = null,
        [Description("Which occurrence of `match` (1-based).")] int occurrence = 1,
        [Description("Start offset (inclusive), if not using match.")] int? start = null,
        [Description("End offset (exclusive), if not using match.")] int? end = null,
        [Description("Expand the range to whole words.")] bool snapToWords = true,
        string? label = null,
        [Description("Phonemes for the covered word(s) (Kokoro voices).")] string? pronunciation = null,
        [Description(SayAsDesc)] string? sayAs = null,
        [Description("-2, -1, +1 or +2.")] double? stress = null,
        [Description("Semitones.")] double? pitch = null,
        [Description("Speaking rate, >1 faster.")] double? rate = null,
        [Description("rise or fall.")] string? contour = null,
        double? contourSemitones = null,
        [Description("0 monotone .. 2 animated.")] double? pitchRange = null,
        [Description("dB.")] double? volume = null,
        [Description("Experimental, -3..3.")] double? energy = null,
        double? pauseBeforeMs = null,
        double? pauseAfterMs = null,
        [Description(CueDesc)] string? cue = null)
    {
        return Edit(path, (project, _) =>
        {
            var s = FindSample(project, sample);
            var (a, b) = Locate(s, match, occurrence, start, end);
            if (snapToWords) (a, b) = RegionTools.SnapToWords(s.Text, a, b);
            if (b <= a) throw new McpException("The region would be empty.");
            var r = new Region { Start = a, End = b };
            SetRegionProperties(r, label, pronunciation, sayAs, stress, pitch, rate, contour, contourSemitones, pitchRange, volume, energy, pauseBeforeMs, pauseAfterMs, cue);
            s.Regions.Add(r);
            return RegionDetail(project, s, r);
        });
    }

    [McpServerTool(Name = "update_region")]
    [Description("Changes a region's range or properties. Omitted parameters are left unchanged; list property names in `clear` to unset them (e.g. [\"pitch\", \"rate\"]).")]
    public static string UpdateRegion(
        [Description(PathDesc)] string path,
        [Description(SampleDesc)] string sample,
        string regionId,
        int? start = null,
        int? end = null,
        string? label = null,
        string? pronunciation = null,
        [Description(SayAsDesc)] string? sayAs = null,
        double? stress = null,
        double? pitch = null,
        double? rate = null,
        string? contour = null,
        double? contourSemitones = null,
        double? pitchRange = null,
        double? volume = null,
        double? energy = null,
        double? pauseBeforeMs = null,
        double? pauseAfterMs = null,
        [Description(CueDesc)] string? cue = null,
        [Description("Property names to unset.")] string[]? clear = null)
    {
        return Edit(path, (project, _) =>
        {
            var s = FindSample(project, sample);
            var r = FindRegion(s, regionId);
            int a = start ?? r.Start, b = end ?? r.End;
            if (a < 0 || b > s.Text.Length || b <= a) throw new McpException($"Invalid range [{a}, {b}) for text of length {s.Text.Length}.");
            (r.Start, r.End) = (a, b);
            foreach (var prop in clear ?? []) ClearProperty(r, prop);
            SetRegionProperties(r, label, pronunciation, sayAs, stress, pitch, rate, contour, contourSemitones, pitchRange, volume, energy, pauseBeforeMs, pauseAfterMs, cue);
            return RegionDetail(project, s, r);
        });
    }

    [McpServerTool(Name = "delete_region", Destructive = true)]
    [Description("Deletes a region.")]
    public static string DeleteRegion([Description(PathDesc)] string path, [Description(SampleDesc)] string sample, string regionId)
    {
        return Edit(path, (project, _) =>
        {
            var s = FindSample(project, sample);
            s.Regions.Remove(FindRegion(s, regionId));
            return SampleDetail(project, s);
        });
    }

    // ------------------------------------------------------------------ engine

    [McpServerTool(Name = "phonemize", ReadOnly = true, Idempotent = true)]
    [Description("Shows how the engine would pronounce plain text, word by word (phonemes and where they came from: gold/silver = dictionary, lexicon, guessed = not in the dictionary). Use it to find phonemes for pronunciation fixes. For a Qwen voice it shows the text as respelled instead (Qwen has no phonemes).")]
    public async Task<string> Phonemize(
        string text,
        [Description("Voice id (American and British voices differ).")] string? voice = null,
        [Description("Optional project whose lexicon to apply.")] string? path = null,
        CancellationToken ct = default)
    {
        var project = path is null ? null : Load(path).Project;
        if (voice is not null && SpeechEngines.For(CheckVoice(voice)) == SpeechEngines.Qwen)
        {
            var respellings = project?.RespellingMap() ?? [];
            return Json(new
            {
                engine = SpeechEngines.Qwen,
                spoken = RegionTools.Respell(text, respellings),
                respelled = respellings.Where(kv => System.Text.RegularExpressions.Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){System.Text.RegularExpressions.Regex.Escape(kv.Key)}(?![\p{{L}}\p{{N}}])",
                                                                                              System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                                       .ToDictionary(),
                note = "Qwen voices read text, not phonemes: this is the text they are given, with the lexicon's sayAs respellings. " +
                       "Fix a word with a region's sayAs or set_lexicon_entry sayAs.",
            });
        }
        var result = await engine.PhonemizeAsync(text, voice is null ? Voices.Default : voice, project?.LexiconMap() ?? [], ct);
        return Json(result);
    }

    [McpServerTool(Name = "render_sample")]
    [Description("Synthesises a sample to an audio file and reports the phonemes and timing of every word plus warnings (e.g. guessed pronunciations). Default output is the sample's export path.")]
    public async Task<string> RenderSample(
        [Description(PathDesc)] string path,
        [Description(SampleDesc)] string sample,
        [Description("Output file; the extension picks the format.")] string? output = null,
        [Description("wav, flac, ogg or mp3 (when output is omitted).")] string? format = null,
        CancellationToken ct = default)
    {
        var (project, full) = Load(path);
        var s = FindSample(project, sample);
        if (string.IsNullOrWhiteSpace(s.Text)) throw new McpException("The sample has no text.");
        string outPath = output is not null ? FullPath(output) : Exporter.PlanExport(project, full, format is null ? null : Format(format))[s];
        var r = await Setup(() => engine.SynthesizeAsync(SynthesisRequest.For(project, s, outPath, projectPath: full), ct));
        return Json(new
        {
            output = r.Output,
            duration = Math.Round(r.Duration, 2),
            synthSeconds = Math.Round(r.SynthSeconds, 2),
            r.Warnings,
            r.Phonemes,
            words = r.Tokens.Where(t => t.Source != "punct").Select(t => new { t.Text, t.Phonemes, t.Source, t.Start, t.End, t.CharStart, t.Controls }),
        });
    }

    [McpServerTool(Name = "record_reading")]
    [Description("Opens Narration Foundry's voice recorder on the user's screen, showing the sample's text with record, stop, play-back and keep controls, so the user can record themselves reading it. " +
                 "The user can also play the voice following their take, with a slider for how closely it follows. " +
                 "Waits until they keep a take or cancel (this can take a few minutes; tell the user to look for the recorder window). " +
                 "A kept take is saved as a WAV and attached as the sample's referenceAudio, so the speech follows its timing and intonation, " +
                 "as closely as the user chose on the timing and pitch sliders. Only used on single-line samples.")]
    public async Task<string> RecordReading(
        [Description(PathDesc)] string path,
        [Description(SampleDesc)] string sample,
        [Description("Where to save the WAV; default recordings/<sample name>.wav next to the project (numbered if taken).")] string? output = null,
        [Description("Where the recorder's slider for following the recording's timing starts, 0..1 (default: the sample's setting, initially 1). Where the user leaves it is saved.")] double? referenceTiming = null,
        [Description("Where the recorder's slider for following the recording's pitch starts, 0..1 (default: the sample's setting, initially 1). Where the user leaves it is saved.")] double? referencePitch = null,
        [Description("Starts both sliders here (referenceTiming and referencePitch override it).")] double? referenceStrength = null,
        CancellationToken ct = default)
    {
        referenceTiming ??= referenceStrength;
        referencePitch ??= referenceStrength;
        if (referenceTiming is not null) CheckRange("referenceTiming", referenceTiming.Value, 0, 1);
        if (referencePitch is not null) CheckRange("referencePitch", referencePitch.Value, 0, 1);
        var (project, full) = Load(path);
        var s = FindSample(project, sample);
        if (string.IsNullOrWhiteSpace(s.Text)) throw new McpException("The sample has no text to read.");
        string app = Path.Combine(AppContext.BaseDirectory, "NarrationFoundry.exe");
        if (!File.Exists(app))
            throw new McpException("The recorder is part of the Narration Foundry app. Run this MCP server from the app's folder (NarrationFoundry.Mcp.exe next to NarrationFoundry.exe).");
        string wav = output is not null ? FullPath(output) : ReferenceRecordings.NewRecordingPath(full, s.Name);
        if (!wav.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) throw new McpException("The recording is saved as WAV; give an output path ending in .wav.");

        string dir = Path.Combine(Path.GetTempPath(), "NarrationFoundry");
        Directory.CreateDirectory(dir);
        string requestPath = Path.Combine(dir, $"record-{Guid.NewGuid():N}.json");
        var voice = SynthesisRequest.For(project, s, "", projectPath: full);
        voice.ReferenceTiming = referenceTiming ?? s.ReferenceTiming;
        voice.ReferencePitch = referencePitch ?? s.ReferencePitch;
        new RecordingRequest { Text = s.Text, Title = s.Name, Output = wav, Voice = voice }.Save(requestPath);
        RecordingResult? result;
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(app) { ArgumentList = { RecordingRequest.Switch, requestPath } })
                                ?? throw new McpException("Could not start the Narration Foundry recorder.");
            try
            {
                await process.WaitForExitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                process.Kill();
                throw;
            }
            result = RecordingResult.Load(RecordingRequest.ResultPath(requestPath));
        }
        finally
        {
            File.Delete(requestPath);
            File.Delete(RecordingRequest.ResultPath(requestPath));
        }

        if (result is null) throw new McpException("The recorder closed without reporting a result.");
        if (result.Outcome == "error") throw new McpException("The recorder failed: " + result.Error);
        if (result.Outcome != "saved" || !File.Exists(wav)) return Json(new { outcome = "cancelled", message = "The user closed the recorder without keeping a take." });

        // Re-load: the project may have changed (e.g. in the app) while the user was recording.
        return Edit(path, (p, f) =>
        {
            var target = FindSample(p, s.Id);
            ApplyReference(target, f, wav, result.ReferenceTiming ?? referenceTiming, result.ReferencePitch ?? referencePitch);
            return new { outcome = "saved", recording = wav, seconds = result.Seconds, sample = SampleDetail(p, target) };
        });
    }

    [McpServerTool(Name = "export_all")]
    [Description("Renders every sample into the project's export folder, with a <sample>.words.json of word, line and cue timings beside each (unless the project turns that off) and optional subtitles.")]
    public async Task<string> ExportAll(
        [Description(PathDesc)] string path,
        [Description("wav, flac, ogg or mp3; defaults to the project's export format.")] string? format = null,
        [Description("Also write subtitles beside each file: none, srt, vtt or both. Defaults to the project's exportSubtitles setting.")] string? subtitles = null,
        CancellationToken ct = default)
    {
        var (project, full) = Load(path);
        string? subs = subtitles is null ? null : SubtitleOption(subtitles);
        var results = await Setup(() => Exporter.ExportAllAsync(engine, project, full, format is null ? null : Format(format), subtitles: subs, ct: ct));
        return Json(results.Select(x => new
        {
            sample = x.Sample.Name,
            file = x.Path,
            duration = Math.Round(x.Result.Duration, 2),
            words = x.WordsPath,
            subtitles = x.SubtitlePaths.Count > 0 ? x.SubtitlePaths : null,
            cues = x.Timings is { Cues.Count: > 0 } t ? t.Cues : null,
            x.Result.Warnings,
        }));
    }

    [McpServerTool(Name = "get_word_timings")]
    [Description("When each word of a sample is spoken: the words JSON written beside its exported audio (word text with punctuation, start and end in seconds, line, character range; each line's start and end; and cue times). " +
                 "Renders the sample to its export path first if it has changed since the last render, so the times always match the audio file.")]
    public async Task<string> GetWordTimings(
        [Description(PathDesc)] string path,
        [Description(SampleDesc)] string sample,
        CancellationToken ct = default)
    {
        var (timings, audio, rendered) = await WordTimingsFor(path, sample, ct);
        return Json(new { audioPath = audio, wordsPath = WordTimings.PathFor(audio), rendered, timings });
    }

    [McpServerTool(Name = "find_word_times")]
    [Description("The times at which phrases are spoken in a sample, for timing pictures to the narration. Each phrase matches words ignoring case and punctuation; " +
                 "\"phrase#2\" finds the second occurrence, and \"#name\" gives the time of the cue called name. Renders first if the sample changed.")]
    public async Task<string> FindWordTimes(
        [Description(PathDesc)] string path,
        [Description(SampleDesc)] string sample,
        [Description("Phrases to find, e.g. [\"Ask\", \"sound effects#2\", \"#reveal\"].")] string[] phrases,
        CancellationToken ct = default)
    {
        var (timings, audio, rendered) = await WordTimingsFor(path, sample, ct);
        return Json(new
        {
            audioPath = audio,
            duration = timings.Duration,
            rendered,
            times = phrases.Select(p => WordTimings.Find(timings, p)),
        });
    }

    private async Task<(WordTimingsFile Timings, string AudioPath, bool Rendered)> WordTimingsFor(string path, string sample, CancellationToken ct)
    {
        var (project, full) = Load(path);
        var s = FindSample(project, sample);
        if (string.IsNullOrWhiteSpace(s.Text)) throw new McpException("The sample has no text.");
        return await Setup(() => Exporter.GetWordTimingsAsync(engine, project, full, s, ct));
    }

    // ------------------------------------------------------------------ helpers

    private static string Json(object? value) => JsonSerializer.Serialize(value, ProjectFile.JsonOptions);

    private static string FullPath(string path) => Path.GetFullPath(Environment.ExpandEnvironmentVariables(path));

    private static (Project Project, string FullPath) Load(string path)
    {
        string full = FullPath(path);
        if (!File.Exists(full)) throw new McpException($"Project file not found: {full}");
        try
        {
            return (ProjectFile.Load(full), full);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            throw new McpException($"Could not read {full}: {e.Message}");
        }
    }

    private static string Edit(string path, Func<Project, string, object?> change)
    {
        var (project, full) = Load(path);
        object? result;
        try
        {
            result = change(project, full);
        }
        catch (MarkupException e)
        {
            throw new McpException("Markup error: " + e.Message);
        }
        ProjectFile.Save(project, full);
        return Json(result);
    }

    private static Sample FindSample(Project p, string idOrName) =>
        p.FindSample(idOrName) ?? throw new McpException(
            $"No sample '{idOrName}'. Samples: {string.Join(", ", p.Samples.Select(s => $"{s.Name} ({s.Id})"))}");

    private static Region FindRegion(Sample s, string id) =>
        s.Regions.FirstOrDefault(r => r.Id == id) ?? throw new McpException(
            $"No region '{id}' in sample '{s.Name}'. Regions: {string.Join(", ", s.Regions.Select(r => r.Id))}");

    /// <summary>
    /// Runs an engine call, passing on a missing Qwen setup as a tool error the agent can read: the server never
    /// downloads Qwen's gigabytes itself, so the agent has to ask the user to set it up in the app.
    /// </summary>
    private static async Task<T> Setup<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (QwenNotSetUpException e) { throw new McpException(e.Message + " Ask the user to do that; don't retry until they have."); }
    }

    private static void ApplyTake(Sample s, int? take)
    {
        if (take is not null) s.Take = (int)CheckRange("take", take.Value, 0, 1_000_000);
    }

    private static string QwenModelSize(string size) =>
        SpeechEngines.QwenModelSizes.Contains(size.Trim().ToLowerInvariant())
            ? size.Trim().ToLowerInvariant()
            : throw new McpException($"qwenModelSize must be {string.Join(" or ", SpeechEngines.QwenModelSizes)}.");

    private static string CheckVoice(string voice, Project? project = null) =>
        (project?.IsKnownVoice(voice) ?? Voices.IsKnown(voice)) ? voice : throw new McpException($"Unknown voice '{voice}'. Use list_voices (with the project path for its own voices).");

    private static ProjectVoice FindVoice(Project project, string voice) =>
        project.FindVoice(voice)
        ?? project.Voices.FirstOrDefault(v => v.Id == voice || string.Equals(v.Name, voice, StringComparison.OrdinalIgnoreCase))
        ?? throw new McpException($"The project has no voice '{voice}'. Its voices: {string.Join(", ", project.Voices.Select(v => $"{v.Name} ({v.VoiceId})"))}.");

    private static object VoiceDetail(ProjectVoice v) => new { id = v.VoiceId, v.Name, v.Kind, v.Description, v.DesignTake, v.Audio, v.Transcript };

    private static string Format(string format)
    {
        try { return Exporter.NormalizeFormat(format); }
        catch (ArgumentException e) { throw new McpException(e.Message); }
    }

    private static double CheckRange(string name, double v, double min, double max) =>
        v >= min && v <= max ? v : throw new McpException($"{name} must be between {min} and {max}.");

    private static void SetContent(Sample s, string? text, string? markup)
    {
        if (markup is not null)
        {
            var (t, regions) = Markup.Parse(markup);
            s.Regions.Clear();
            s.Text = t;
            foreach (var r in regions) s.Regions.Add(r);
        }
        else if (text is not null)
        {
            s.Regions.Clear();
            s.Text = text;
        }
    }

    private static void ApplySampleSettings(Project project, Sample s, string? voice, double? speed, double? pitch, double? pitchRange)
    {
        if (voice is not null) s.Voice = voice.Length == 0 ? null : CheckVoice(voice, project);
        if (speed is not null) s.Speed = CheckRange("speed", speed.Value, 0.3, 3);
        if (pitch is not null) s.Pitch = CheckRange("pitch", pitch.Value, -12, 12);
        if (pitchRange is not null) s.PitchRange = CheckRange("pitchRange", pitchRange.Value, 0, 3);
    }

    private static void ApplyReference(Sample s, string projectPath, string? referenceAudio, double? referenceTiming, double? referencePitch)
    {
        if (referenceAudio is not null)
        {
            if (referenceAudio.Length == 0) s.ReferenceAudio = null;
            else
            {
                string file = FullPath(referenceAudio);
                if (!File.Exists(file)) throw new McpException($"Recording not found: {file}");
                if (!ReferenceRecordings.IsSupported(file))
                    throw new McpException($"The engine reads {string.Join(", ", ReferenceRecordings.Formats)} recordings. " +
                                           "Convert it first (the Narration Foundry app converts m4a and similar when you attach them there).");
                s.ReferenceAudio = ReferenceRecordings.Store(file, projectPath);
            }
        }
        if (referenceTiming is not null) s.ReferenceTiming = CheckRange("referenceTiming", referenceTiming.Value, 0, 1);
        if (referencePitch is not null) s.ReferencePitch = CheckRange("referencePitch", referencePitch.Value, 0, 1);
    }

    private static string SubtitleOption(string option)
    {
        try { return Subtitles.NormalizeOption(option); }
        catch (ArgumentException e) { throw new McpException(e.Message); }
    }

    private static void ApplyDelivery(Sample s, string? delivery)
    {
        if (string.IsNullOrWhiteSpace(delivery)) return;
        var preset = DeliveryPresets.Find(delivery) ?? throw new McpException(
            $"Unknown delivery '{delivery}'. Use {string.Join(", ", DeliveryPresets.All.Select(p => p.Key))}.");
        DeliveryPresets.Apply(s, preset);
    }

    private static void ApplyPacing(Sample s, double? sentencePauseMs, double? lineGapMs, string? breaths)
    {
        if (sentencePauseMs is not null)
            s.SentencePauseMs = CheckRange("sentencePauseMs", sentencePauseMs.Value, 0, 5000) is > 0 and var ms ? ms : null;
        if (lineGapMs is not null) s.LineGapMs = lineGapMs < 0 ? null : CheckRange("lineGapMs", lineGapMs.Value, 0, 10000);
        if (breaths is not null)
        {
            string b = breaths.Trim().ToLowerInvariant();
            if (b.Length > 0 && !BreathModes.All.Contains(b)) throw new McpException("breaths must be off, subtle or natural.");
            s.Breaths = BreathModes.IsOn(b) ? b : null;
        }
    }

    private static (int, int) Locate(Sample s, string? match, int occurrence, int? start, int? end)
    {
        if (!string.IsNullOrEmpty(match))
        {
            // Exact case if it occurs that way, otherwise case-insensitive.
            var comparison = s.Text.Contains(match, StringComparison.Ordinal) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            int at = -1;
            for (int n = 0; n < Math.Max(1, occurrence); n++)
            {
                at = s.Text.IndexOf(match, at + 1, comparison);
                if (at < 0) throw new McpException($"'{match}' (occurrence {occurrence}) not found in the text of '{s.Name}'.");
            }
            return (at, at + match.Length);
        }
        if (start is null || end is null) throw new McpException("Give either match, or both start and end.");
        if (start < 0 || end > s.Text.Length || end <= start)
            throw new McpException($"Invalid range [{start}, {end}) for text of length {s.Text.Length}.");
        return (start.Value, end.Value);
    }

    private static void SetRegionProperties(Region r, string? label, string? pronunciation, string? sayAs, double? stress, double? pitch,
        double? rate, string? contour, double? contourSemitones, double? pitchRange, double? volume, double? energy,
        double? pauseBeforeMs, double? pauseAfterMs, string? cue)
    {
        if (label is not null) r.Label = label.Length == 0 ? null : label;
        if (pronunciation is not null) r.Pronunciation = pronunciation.Trim().Trim('/') is { Length: > 0 } ps ? ps : null;
        if (sayAs is not null) r.SayAs = sayAs.Trim() is { Length: > 0 } say ? say : null;
        if (stress is not null) r.Stress = CheckRange("stress", stress.Value, -2, 2);
        if (pitch is not null) r.Pitch = CheckRange("pitch", pitch.Value, -24, 24);
        if (rate is not null) r.Rate = CheckRange("rate", rate.Value, 0.1, 5);
        if (contour is not null)
        {
            string c = contour.Trim().ToLowerInvariant();
            r.Contour = c switch
            {
                "rise" or "fall" => c,
                "" or "none" => null,
                _ => throw new McpException("contour must be rise, fall or none."),
            };
        }
        if (contourSemitones is not null) r.ContourSemitones = CheckRange("contourSemitones", contourSemitones.Value, 0, 24);
        if (pitchRange is not null) r.PitchRange = CheckRange("pitchRange", pitchRange.Value, 0, 4);
        if (volume is not null) r.Volume = CheckRange("volume", volume.Value, -40, 20);
        if (energy is not null) r.Energy = CheckRange("energy", energy.Value, -5, 5);
        if (pauseBeforeMs is not null) r.PauseBeforeMs = CheckRange("pauseBeforeMs", pauseBeforeMs.Value, 0, 10000);
        if (pauseAfterMs is not null) r.PauseAfterMs = CheckRange("pauseAfterMs", pauseAfterMs.Value, 0, 10000);
        if (cue is not null)
        {
            string c = cue.Trim().TrimStart('#');
            if (c.Any(char.IsWhiteSpace)) throw new McpException("A cue name cannot contain spaces.");
            r.Cue = c.Length == 0 ? null : c;
        }
    }

    private static void ClearProperty(Region r, string name)
    {
        switch (name.Trim().ToLowerInvariant())
        {
            case "label": r.Label = null; break;
            case "pronunciation": r.Pronunciation = null; break;
            case "sayas": r.SayAs = null; break;
            case "stress": r.Stress = null; break;
            case "pitch": r.Pitch = null; break;
            case "rate": r.Rate = null; break;
            case "contour": r.Contour = null; r.ContourSemitones = null; break;
            case "contoursemitones": r.ContourSemitones = null; break;
            case "pitchrange": r.PitchRange = null; break;
            case "volume": r.Volume = null; break;
            case "energy": r.Energy = null; break;
            case "pausebeforems": r.PauseBeforeMs = null; break;
            case "pauseafterms": r.PauseAfterMs = null; break;
            case "cue": r.Cue = null; break;
            default: throw new McpException($"Unknown property '{name}'.");
        }
    }

    private static object ProjectSummary(Project p, string full) => new
    {
        path = full,
        p.Name,
        p.DefaultVoice,
        p.DefaultSpeed,
        p.ExportFolder,
        p.ExportFormat,
        p.ExportWordTimings,
        p.ExportSubtitles,
        p.QwenModelSize,
        qwen17BEnabled = SpeechEngines.LargeQwenEnabled,
        voices = p.Voices.Select(VoiceDetail),
        lexicon = p.Lexicon,
        samples = p.Samples.Select(s => new { s.Id, s.Name, s.Text, s.Voice, regions = s.Regions.Count }),
    };

    /// <summary>The engine that speaks a sample, and what it can do.</summary>
    private static (string Engine, EngineCapabilities Caps) EngineOf(Project p, Sample s)
    {
        string engine = SpeechEngines.For(p.IsKnownVoice(s.Voice) ? s.Voice : p.DefaultVoice);
        return (engine, SpeechEngines.Capabilities(engine));
    }

    private static object SampleDetail(Project p, Sample s) => new
    {
        s.Id,
        s.Name,
        s.FileName,
        s.Text,
        s.Voice,
        engine = EngineOf(p, s).Engine,
        take = EngineOf(p, s).Caps.Takes ? s.Take : (int?)null,
        s.Speed,
        s.Pitch,
        s.PitchRange,
        ignored = RegionTools.Ignored(s, EngineOf(p, s).Caps) is { Count: > 0 } ignored ? ignored : null,
        s.Notes,
        s.ReferenceAudio,
        referenceTiming = s.ReferenceAudio is null ? (double?)null : s.ReferenceTiming,
        referencePitch = s.ReferenceAudio is null ? (double?)null : s.ReferencePitch,
        s.Delivery,
        s.SentencePauseMs,
        s.LineGapMs,
        s.Breaths,
        regions = s.Regions.OrderBy(r => r.Start).Select(r => RegionDetail(p, s, r)),
    };

    private static object RegionDetail(Project p, Sample s, Region r) => new
    {
        r.Id,
        r.Start,
        r.End,
        text = s.TextOf(r),
        summary = RegionTools.Summary(r),
        r.Label,
        r.Pronunciation,
        r.SayAs,
        r.Stress,
        r.Pitch,
        r.Rate,
        r.Contour,
        r.ContourSemitones,
        r.PitchRange,
        r.Volume,
        r.Energy,
        r.PauseBeforeMs,
        r.PauseAfterMs,
        r.Cue,
        ignored = RegionTools.Ignored(r, EngineOf(p, s).Caps) is { Count: > 0 } ignored ? ignored : null,
    };
}
