using System.Globalization;
using System.Text;

namespace NarrationFoundry.Core;

/// <summary>One subtitle: its time on screen and its text (one or two lines).</summary>
public sealed record SubtitleCue(double Start, double End, IReadOnlyList<string> Lines);

/// <summary>
/// SRT and WebVTT subtitles from word timings: phrases break at sentence ends, line breaks and pauses,
/// at clause punctuation once a phrase is half a line long, and wherever the next word would not fit
/// in the line limit.
/// </summary>
public static class Subtitles
{
    public const int DefaultMaxChars = 42, DefaultMaxLines = 2;

    /// <summary>A silence at least this long between words starts a new subtitle.</summary>
    public const double PauseBreak = 0.5;

    /// <summary>Subtitles stay up this long after their last word, unless the next one starts sooner.</summary>
    public const double Hold = 0.4;
    public const double MinDuration = 0.8;

    /// <summary>Values of the subtitles setting.</summary>
    public static IReadOnlyList<string> Options { get; } = ["none", "srt", "vtt", "both"];

    public static string NormalizeOption(string? option, string fallback = "none")
    {
        string o = (option ?? "").Trim().TrimStart('.').ToLowerInvariant();
        return o switch
        {
            "" => fallback,
            "off" or "false" => "none",
            "srt" or "vtt" or "both" or "none" => o,
            _ => throw new ArgumentException($"Unknown subtitles option '{option}'. Use none, srt, vtt or both."),
        };
    }

    /// <summary>File extensions for a subtitles option ("both" → srt and vtt).</summary>
    public static IReadOnlyList<string> Formats(string option) => NormalizeOption(option) switch
    {
        "srt" => ["srt"],
        "vtt" => ["vtt"],
        "both" => ["srt", "vtt"],
        _ => [],
    };

    public static List<SubtitleCue> Build(WordTimingsFile timings, int maxChars = DefaultMaxChars, int maxLines = DefaultMaxLines)
    {
        var groups = new List<List<WordTiming>>();
        var cur = new List<WordTiming>();
        foreach (var w in timings.Words)
        {
            if (cur.Count > 0)
            {
                var prev = cur[^1];
                bool hard = prev.Line != w.Line || w.Start - prev.End >= PauseBreak || EndsSentence(prev.Text);
                bool clause = EndsClause(prev.Text) && Length(cur) >= maxChars / 2;
                if (hard || clause || Layout([.. cur, w], maxChars).Count > maxLines)
                {
                    groups.Add(cur);
                    cur = [];
                }
            }
            cur.Add(w);
        }
        if (cur.Count > 0) groups.Add(cur);

        var cues = new List<SubtitleCue>();
        for (int k = 0; k < groups.Count; k++)
        {
            double start = groups[k][0].Start, end = groups[k][^1].End;
            double limit = k + 1 < groups.Count ? groups[k + 1][0].Start : timings.Duration;
            end = Math.Max(end, Math.Min(Math.Max(end + Hold, start + MinDuration), limit));
            cues.Add(new SubtitleCue(start, end, Layout(groups[k], maxChars)));
        }
        return cues;
    }

    private static int Length(List<WordTiming> words) => words.Sum(w => w.Text.Length) + words.Count - 1;

    private static bool EndsSentence(string word) => LastMark(word) is char c && ".!?…".Contains(c);

    private static bool EndsClause(string word) => LastMark(word) is char c && ",;:—–".Contains(c);

    /// <summary>The word's last character, looking past closing quotes and brackets.</summary>
    private static char? LastMark(string word) => word.TrimEnd('"', '\'', ')', ']', '”', '’', '»') is { Length: > 0 } w ? w[^1] : null;

    /// <summary>The words as lines of at most maxChars (a longer single word gets a line to itself), split evenly when there are two.</summary>
    internal static List<string> Layout(List<WordTiming> words, int maxChars)
    {
        string all = string.Join(" ", words.Select(w => w.Text));
        if (all.Length <= maxChars) return [all];
        // Two lines: the most even split where both fit.
        string? best = null;
        int bestDiff = int.MaxValue;
        for (int k = 1; k < words.Count; k++)
        {
            string a = string.Join(" ", words.Take(k).Select(w => w.Text)), b = string.Join(" ", words.Skip(k).Select(w => w.Text));
            if (a.Length > maxChars || b.Length > maxChars) continue;
            if (Math.Abs(a.Length - b.Length) < bestDiff)
            {
                bestDiff = Math.Abs(a.Length - b.Length);
                best = a + "\n" + b;
            }
        }
        if (best is not null) return [.. best.Split('\n')];
        // Greedy, for more than two lines.
        var lines = new List<string>();
        var line = new StringBuilder();
        foreach (var w in words)
        {
            if (line.Length > 0 && line.Length + 1 + w.Text.Length > maxChars)
            {
                lines.Add(line.ToString());
                line.Clear();
            }
            if (line.Length > 0) line.Append(' ');
            line.Append(w.Text);
        }
        if (line.Length > 0) lines.Add(line.ToString());
        return lines;
    }

    public static string ToSrt(IEnumerable<SubtitleCue> cues)
    {
        var sb = new StringBuilder();
        int n = 1;
        foreach (var c in cues)
        {
            sb.Append(n++).Append('\n');
            sb.Append(Time(c.Start, ',')).Append(" --> ").Append(Time(c.End, ',')).Append('\n');
            foreach (var l in c.Lines) sb.Append(l).Append('\n');
            sb.Append('\n');
        }
        return sb.ToString();
    }

    public static string ToVtt(IEnumerable<SubtitleCue> cues)
    {
        var sb = new StringBuilder("WEBVTT\n\n");
        foreach (var c in cues)
        {
            sb.Append(Time(c.Start, '.')).Append(" --> ").Append(Time(c.End, '.')).Append('\n');
            // In WebVTT, & and < start markup.
            foreach (var l in c.Lines) sb.Append(l.Replace("&", "&amp;").Replace("<", "&lt;")).Append('\n');
            sb.Append('\n');
        }
        return sb.ToString();
    }

    private static string Time(double seconds, char sep)
    {
        var t = TimeSpan.FromMilliseconds(Math.Round(Math.Max(0, seconds) * 1000));
        return string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}{sep}{t.Milliseconds:000}");
    }

    /// <summary>Writes &lt;audio name&gt;.srt / .vtt beside the audio file; returns the paths written.</summary>
    public static List<string> Write(WordTimingsFile timings, string audioPath, string option)
    {
        var paths = new List<string>();
        var formats = Formats(option);
        if (formats.Count == 0) return paths;
        var cues = Build(timings);
        foreach (var f in formats)
        {
            string path = Path.ChangeExtension(audioPath, f);
            File.WriteAllText(path, f == "srt" ? ToSrt(cues) : ToVtt(cues), new UTF8Encoding(false));
            paths.Add(path);
        }
        return paths;
    }
}
