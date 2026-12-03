using NarrationFoundry.Core.Engine;
using NarrationFoundry.Core.Model;

namespace NarrationFoundry.Core;

public static class Exporter
{
    public static IReadOnlyList<string> Formats { get; } = ["wav", "flac", "ogg", "mp3"];

    public static string NormalizeFormat(string? format)
    {
        string f = (format ?? "wav").Trim().TrimStart('.').ToLowerInvariant();
        return Formats.Contains(f) ? f : throw new ArgumentException($"Unsupported format '{format}'. Use wav, flac, ogg or mp3.");
    }

    public static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string s = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return s.Length == 0 ? "sample" : s;
    }

    /// <summary>Export folder for a project (relative folders resolve against the project file).</summary>
    public static string ExportFolder(Project project, string? projectPath)
    {
        string folder = string.IsNullOrWhiteSpace(project.ExportFolder) ? "audio" : project.ExportFolder;
        if (Path.IsPathRooted(folder)) return folder;
        string baseDir = projectPath is null ? Environment.CurrentDirectory : Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
        return Path.GetFullPath(Path.Combine(baseDir, folder));
    }

    /// <summary>Output paths for every sample, made unique when two samples share a name.</summary>
    public static Dictionary<Sample, string> PlanExport(Project project, string? projectPath, string? format = null)
    {
        string ext = NormalizeFormat(format ?? project.ExportFormat);
        string folder = ExportFolder(project, projectPath);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plan = new Dictionary<Sample, string>();
        foreach (var s in project.Samples)
        {
            string stem = SafeFileName(s.ExportName), name = stem;
            for (int n = 2; !used.Add(name); n++) name = $"{stem} ({n})";
            plan[s] = Path.Combine(folder, $"{name}.{ext}");
        }
        return plan;
    }

    /// <param name="subtitles">none, srt, vtt or both; null for the project's setting.</param>
    public static async Task<List<ExportedSample>> ExportAllAsync(
        EngineClient engine, Project project, string? projectPath, string? format = null,
        IProgress<(int Done, int Total, Sample Sample)>? progress = null, string? subtitles = null, CancellationToken ct = default)
    {
        var results = new List<ExportedSample>();
        var plan = PlanExport(project, projectPath, format).Where(kv => !string.IsNullOrWhiteSpace(kv.Key.Text)).ToList();
        for (int i = 0; i < plan.Count; i++)
        {
            var (sample, path) = (plan[i].Key, plan[i].Value);
            progress?.Report((i, plan.Count, sample));
            results.Add(await ExportSampleAsync(engine, project, projectPath, sample, path, subtitles, ct));
        }
        return results;
    }

    /// <summary>Renders one sample to a file, plus the word timings and subtitles the project asks for.</summary>
    public static async Task<ExportedSample> ExportSampleAsync(EngineClient engine, Project project, string? projectPath, Sample sample,
                                                               string path, string? subtitles = null, CancellationToken ct = default)
    {
        var request = SynthesisRequest.For(project, sample, path, projectPath: projectPath);
        var result = await engine.SynthesizeAsync(request, ct);
        return WriteSidecars(project, sample, path, result, request.ContentKey(), subtitles);
    }

    /// <summary>Writes the words file (if the project exports word timings) and subtitles beside an exported audio file.</summary>
    public static ExportedSample WriteSidecars(Project project, Sample sample, string path, SynthesisResult result, string? contentKey,
                                               string? subtitles = null, bool? wordTimings = null)
    {
        string subs = Subtitles.NormalizeOption(subtitles, fallback: project.ExportSubtitles);
        bool words = wordTimings ?? project.ExportWordTimings;
        if (!words && subs == "none") return new ExportedSample(sample, path, result, null, []);
        var timings = WordTimings.Build(sample, result, path, contentKey);
        string? wordsPath = null;
        if (words)
        {
            wordsPath = WordTimings.PathFor(path);
            WordTimings.Save(timings, wordsPath);
        }
        return new ExportedSample(sample, path, result, wordsPath, Subtitles.Write(timings, path, subs), timings);
    }

    /// <summary>
    /// A sample's word timings at its export path: read from the words file when it matches the sample
    /// as it is now, otherwise rendered (audio and words file both written, as by an export).
    /// </summary>
    public static async Task<(WordTimingsFile Timings, string AudioPath, bool Rendered)> GetWordTimingsAsync(
        Func<CancellationToken, Task<EngineClient>> engine, Project project, string? projectPath, Sample sample, CancellationToken ct = default)
    {
        string path = PlanExport(project, projectPath)[sample];
        var request = SynthesisRequest.For(project, sample, path, projectPath: projectPath);
        string key = request.ContentKey();
        if (File.Exists(path) && WordTimings.Load(WordTimings.PathFor(path)) is { } cached && cached.ContentKey == key)
            return (cached, path, false);
        var result = await (await engine(ct)).SynthesizeAsync(request, ct);
        var exported = WriteSidecars(project, sample, path, result, key, subtitles: "none", wordTimings: true);
        return (exported.Timings!, path, true);
    }
}

/// <summary>An exported sample: its audio, and the words and subtitle files written beside it.</summary>
public sealed record ExportedSample(Sample Sample, string Path, SynthesisResult Result, string? WordsPath,
                                    IReadOnlyList<string> SubtitlePaths, WordTimingsFile? Timings = null);
