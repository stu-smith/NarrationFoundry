using System.Globalization;
using NarrationFoundry.Core.Engine;
using NarrationFoundry.Core.Model;

namespace NarrationFoundry.Core;

public enum RegionKind { Pronunciation, Inflection, Timing, Loudness, Pause, Cue, Mixed, Empty }

/// <summary>Human-readable descriptions of regions, shared by the designer and the MCP server.</summary>
public static partial class RegionTools
{
    public static RegionKind Kind(Region r)
    {
        var kinds = new List<RegionKind>();
        if (!string.IsNullOrWhiteSpace(r.Pronunciation) || !string.IsNullOrWhiteSpace(r.SayAs) || r.Stress is not null) kinds.Add(RegionKind.Pronunciation);
        if (r.Pitch is not null || r.Contour is not null || r.PitchRange is not null) kinds.Add(RegionKind.Inflection);
        if (r.Rate is not null) kinds.Add(RegionKind.Timing);
        if (r.Volume is not null || r.Energy is not null) kinds.Add(RegionKind.Loudness);
        if (r.PauseBeforeMs is not null || r.PauseAfterMs is not null) kinds.Add(RegionKind.Pause);
        // A cue does not change the speech, so it only sets the kind of a region that does nothing else.
        if (kinds.Count == 0 && !string.IsNullOrWhiteSpace(r.Cue)) return RegionKind.Cue;
        return kinds.Count switch { 0 => RegionKind.Empty, 1 => kinds[0], _ => RegionKind.Mixed };
    }

    /// <summary>Short summary such as "/ˈIɑs/ · pitch +2 · rise 6".</summary>
    public static string Summary(Region r)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(r.Pronunciation)) parts.Add($"/{r.Pronunciation.Trim('/')}/");
        else if (r.Stress is double st) parts.Add($"stress {Signed(st)}");
        if (!string.IsNullOrWhiteSpace(r.SayAs)) parts.Add($"say “{r.SayAs.Trim()}”");
        if (r.Pitch is double p) parts.Add($"pitch {Signed(p)}");
        if (r.Contour is { } c) parts.Add($"{c} {F(r.ContourSemitones ?? 4)}");
        if (r.PitchRange is double g) parts.Add($"range {F(g)}");
        if (r.Rate is double rate) parts.Add($"rate {F(rate)}");
        if (r.Volume is double v) parts.Add($"vol {Signed(v)}dB");
        if (r.Energy is double e) parts.Add($"energy {Signed(e)}");
        if (r.PauseBeforeMs is double pb) parts.Add($"pause {F(pb)}ms before");
        if (r.PauseAfterMs is double pa) parts.Add($"pause {F(pa)}ms after");
        if (!string.IsNullOrWhiteSpace(r.Cue)) parts.Add($"cue #{r.Cue.Trim()}");
        return parts.Count == 0 ? "no properties" : string.Join(" · ", parts);
    }

    /// <summary>
    /// The properties set on a region that an engine ignores (by their JSON names), e.g. pitch on a Qwen voice.
    /// They stay in the project, so switching back to an engine that has them restores them.
    /// </summary>
    public static IReadOnlyList<string> Ignored(Region r, EngineCapabilities caps)
    {
        var ignored = new List<string>();
        if (!caps.Phonemes && !string.IsNullOrWhiteSpace(r.Pronunciation)) ignored.Add("pronunciation");
        if (!caps.Stress && r.Stress is not null) ignored.Add("stress");
        if (!caps.Respellings && !string.IsNullOrWhiteSpace(r.SayAs)) ignored.Add("sayAs");
        if (!caps.RegionPitch && r.Pitch is not null) ignored.Add("pitch");
        if (!caps.Contour && r.Contour is not null) ignored.Add("contour");
        if (!caps.PitchRange && r.PitchRange is not null) ignored.Add("pitchRange");
        if (!caps.RegionRate && r.Rate is not null) ignored.Add("rate");
        if (!caps.Volume && r.Volume is not null) ignored.Add("volume");
        if (!caps.Energy && r.Energy is not null) ignored.Add("energy");
        if (!caps.Pauses && (r.PauseBeforeMs is not null || r.PauseAfterMs is not null)) ignored.Add("pauses");
        return ignored;
    }

    /// <summary>The sample-wide settings an engine ignores (by their JSON names), when they differ from the defaults.</summary>
    public static IReadOnlyList<string> Ignored(Sample s, EngineCapabilities caps)
    {
        var ignored = new List<string>();
        // The engines without per-region pitch and rate (Qwen) have no sample-wide pitch, speed or range either.
        if (!caps.RegionRate && s.Speed is not null && s.Speed != 1) ignored.Add("speed");
        if (!caps.RegionPitch && s.Pitch != 0) ignored.Add("pitch");
        if (!caps.PitchRange && s.PitchRange != 1) ignored.Add("pitchRange");
        if (!caps.ReferenceProsody && s.ReferenceAudio is not null) ignored.Add("referenceAudio");
        return ignored;
    }

    /// <summary>
    /// Text as an engine without phonemes says it: each whole word in <paramref name="respellings"/> ({lowercase
    /// word: text}, from the lexicon's say-as entries) replaced by its respelling. Regions' own sayAs are not applied.
    /// </summary>
    public static string Respell(string text, IReadOnlyDictionary<string, string> respellings) =>
        respellings.Count == 0 ? text : WordPattern().Replace(text, m =>
            respellings.TryGetValue(m.Value.ToLowerInvariant(), out var say) ? say : m.Value);

    [System.Text.RegularExpressions.GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}'’-]*")]
    private static partial System.Text.RegularExpressions.Regex WordPattern();

    public static string Title(Region r) => string.IsNullOrWhiteSpace(r.Label) ? Summary(r) : $"{r.Label}: {Summary(r)}";

    private static string F(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);
    private static string Signed(double d) => (d > 0 ? "+" : "") + F(d);

    /// <summary>
    /// Assigns each region a display lane so overlapping regions sit on separate rows
    /// (longest-first within a start position, first free lane wins).
    /// </summary>
    public static Dictionary<Region, int> AssignLanes(IEnumerable<Region> regions)
    {
        var lanes = new Dictionary<Region, int>();
        var laneEnds = new List<int>();
        foreach (var r in regions.OrderBy(r => r.Start).ThenByDescending(r => r.End).ThenBy(r => r.Id, StringComparer.Ordinal))
        {
            int lane = laneEnds.FindIndex(end => end <= r.Start);
            if (lane < 0)
            {
                lane = laneEnds.Count;
                laneEnds.Add(0);
            }
            laneEnds[lane] = r.End;
            lanes[r] = lane;
        }
        return lanes;
    }

    /// <summary>Expands a range to whole words (letters, digits, apostrophes, hyphens).</summary>
    public static (int Start, int End) SnapToWords(string text, int start, int end)
    {
        start = Math.Clamp(start, 0, text.Length);
        end = Math.Clamp(end, start, text.Length);
        while (start < end && char.IsWhiteSpace(text[start])) start++;
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
        while (start > 0 && Markup.IsWordChar(text[start - 1]) && (start == text.Length || Markup.IsWordChar(text[start]))) start--;
        while (end < text.Length && Markup.IsWordChar(text[end]) && end > 0 && Markup.IsWordChar(text[end - 1])) end++;
        return (start, end);
    }
}
