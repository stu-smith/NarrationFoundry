using System.Text.Json;
using System.Text.RegularExpressions;
using NarrationFoundry.Core.Engine;
using NarrationFoundry.Core.Model;

namespace NarrationFoundry.Core;

/// <summary>
/// When each written word of a rendered sample is spoken, written beside the audio as
/// &lt;sample&gt;.words.json so videos can be timed (and captioned) from the script.
/// Times are seconds in the audio file, pauses and line gaps included.
/// </summary>
public sealed class WordTimingsFile
{
    public string Sample { get; set; } = "";

    /// <summary>The audio file's name (it sits in the same folder).</summary>
    public string Audio { get; set; } = "";
    public double Duration { get; set; }
    public List<WordTiming> Words { get; set; } = [];
    public List<LineTiming> Lines { get; set; } = [];

    /// <summary>Cue name to the time its region's first word starts (see <see cref="Region.Cue"/>).</summary>
    public Dictionary<string, double> Cues { get; set; } = [];

    /// <summary>Identifies the render (see <see cref="SynthesisRequest.ContentKey"/>), so a stale file can be detected.</summary>
    public string? ContentKey { get; set; }
}

/// <summary>A written word: its text as in the script (punctuation attached), when it is spoken and where it is in the text.</summary>
public sealed class WordTiming
{
    public string Text { get; set; } = "";
    public double Start { get; set; }
    public double End { get; set; }
    public int Line { get; set; }
    public int CharStart { get; set; }
    public int CharEnd { get; set; }
}

public sealed class LineTiming
{
    public double Start { get; set; }
    public double End { get; set; }
}

/// <summary>When a phrase (or cue) is spoken; <see cref="Error"/> says why it was not found.</summary>
public sealed record PhraseTime(string Phrase, double? Start, double? End, string? Text = null, string? Error = null);

public static partial class WordTimings
{
    public const string Extension = ".words.json";

    /// <summary>The words file for an audio file: "04-soundfx.wav" → "04-soundfx.words.json".</summary>
    public static string PathFor(string audioPath) => Path.ChangeExtension(audioPath, null) + Extension;

    public static void Save(WordTimingsFile file, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(file, ProjectFile.JsonOptions) + Environment.NewLine);
    }

    /// <summary>Reads a words file, or returns null if it is missing or unreadable.</summary>
    public static WordTimingsFile? Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<WordTimingsFile>(File.ReadAllText(path), ProjectFile.JsonOptions) : null;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Merges the engine's tokens into written words: tokens within one whitespace-separated chunk of
    /// the text (contractions, hyphenations, attached punctuation) become one word, whose text is that
    /// chunk. A token over several chunks (a pronunciation given to "play button") makes them one word.
    /// A chunk with nothing spoken (a lone dash, say) is appended to the word before it.
    /// </summary>
    public static WordTimingsFile Build(Sample sample, SynthesisResult result, string audioPath, string? contentKey = null)
    {
        string text = sample.Text;
        double duration = Math.Round(result.Duration, 3);
        var tokens = result.Tokens
            .Where(t => t.CharStart is int a && t.CharEnd is int b && a >= 0 && b <= text.Length && b > a)
            .OrderBy(t => t.CharStart)
            .ToList();
        var words = new List<WordTiming>();
        int i = 0;
        while (i < tokens.Count)
        {
            var (a, b) = ChunkAround(text, tokens[i].CharStart!.Value);
            var group = new List<TokenTiming>();
            while (i < tokens.Count && tokens[i].CharStart < b)
            {
                // A pronunciation over several words is one token: it takes in the rest of its last word's chunk too.
                int end = tokens[i].CharEnd!.Value;
                if (end > b) b = Math.Max(end, ChunkAround(text, end - 1).End);
                group.Add(tokens[i++]);
            }
            var spoken = group.Where(t => t.Source != "punct" && t.Start is not null && t.End is not null).ToList();
            int line = (spoken.Count > 0 ? spoken[0] : group[0]).Line ?? 0;
            string chunk = text[a..b];
            if (spoken.Count > 0)
            {
                words.Add(new WordTiming
                {
                    Text = chunk, Line = line, CharStart = a, CharEnd = b,
                    Start = spoken.Min(t => t.Start!.Value), End = spoken.Max(t => t.End!.Value),
                });
            }
            else if (words.Count > 0 && words[^1].Line == line)
            {
                var w = words[^1];
                w.Text += (a > w.CharEnd ? " " : "") + chunk;
                w.CharEnd = b;
            }
        }

        // Ordered, non-overlapping and inside the audio, whatever the soft alignments said.
        for (int k = 0; k < words.Count; k++)
        {
            var w = words[k];
            w.Start = Math.Round(Math.Clamp(w.Start, k > 0 ? words[k - 1].End : 0, duration), 3);
            w.End = Math.Round(Math.Clamp(w.End, w.Start, duration), 3);
            if (k + 1 < words.Count && words[k + 1].Start < w.End) w.End = Math.Round(Math.Max(w.Start, words[k + 1].Start), 3);
        }

        var lines = new List<LineTiming>();
        int lineCount = words.Count == 0 ? 0 : words.Max(w => w.Line) + 1;
        for (int l = 0; l < lineCount; l++)
        {
            var on = words.Where(w => w.Line == l).ToList();
            double prev = lines.Count > 0 ? lines[^1].End : 0;
            lines.Add(on.Count > 0 ? new LineTiming { Start = on[0].Start, End = on[^1].End } : new LineTiming { Start = prev, End = prev });
        }

        return new WordTimingsFile
        {
            Sample = sample.Name,
            Audio = Path.GetFileName(audioPath),
            Duration = duration,
            Words = words,
            Lines = lines,
            Cues = Cues(sample, words),
            ContentKey = contentKey,
        };
    }

    /// <summary>The whitespace-separated chunk of text around a position; dashes also end a chunk, so "this—that" is two words.</summary>
    private static (int Start, int End) ChunkAround(string text, int pos)
    {
        int a = pos, b = pos;
        while (a > 0 && !char.IsWhiteSpace(text[a - 1]) && !IsDash(text[a - 1])) a--;
        while (b < text.Length && !char.IsWhiteSpace(text[b]) && !IsDash(text[b])) b++;
        while (b < text.Length && IsDash(text[b])) b++; // the dash stays with the word before it
        return (a, b);
    }

    private static bool IsDash(char c) => c is '—' or '–';

    private static Dictionary<string, double> Cues(Sample sample, List<WordTiming> words)
    {
        var cues = new Dictionary<string, double>();
        foreach (var r in sample.Regions.Where(r => !string.IsNullOrWhiteSpace(r.Cue)).OrderBy(r => r.Start).ThenBy(r => r.End))
        {
            var word = words.FirstOrDefault(w => w.CharEnd > r.Start);
            if (word is null) continue;
            string name = r.Cue!.Trim(), key = name;
            for (int n = 2; cues.ContainsKey(key); n++) key = $"{name}#{n}";
            cues[key] = word.Start;
        }
        return cues;
    }

    [GeneratedRegex(@"^(.*?)\s*#(\d+)$")]
    private static partial Regex Occurrence();

    /// <summary>
    /// When a phrase is spoken: the first occurrence, or the n-th with "phrase#n". Matching ignores
    /// case and punctuation. "#name" looks up a cue instead.
    /// </summary>
    public static PhraseTime Find(WordTimingsFile file, string phrase)
    {
        string p = phrase.Trim();
        if (p.StartsWith('#'))
        {
            string cue = p[1..];
            return file.Cues.TryGetValue(cue, out double t)
                ? new PhraseTime(phrase, t, null)
                : new PhraseTime(phrase, null, null, Error: file.Cues.Count == 0 ? "The sample has no cues." : $"No cue '{cue}'. Cues: {string.Join(", ", file.Cues.Keys)}");
        }
        int nth = 1;
        if (Occurrence().Match(p) is { Success: true } m)
        {
            p = m.Groups[1].Value;
            nth = Math.Max(1, int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
        }
        var want = Normalize(p);
        if (want.Count == 0) return new PhraseTime(phrase, null, null, Error: "The phrase has no words.");
        // A written word may hold more than one normalised word ("e.g." or "this/that").
        var flat = file.Words.SelectMany((w, i) => Normalize(w.Text).Select(n => (Word: n, Index: i))).ToList();
        int found = 0;
        for (int k = 0; k + want.Count <= flat.Count; k++)
        {
            if (!want.Select((x, j) => flat[k + j].Word == x).All(ok => ok)) continue;
            if (++found < nth) continue;
            var first = file.Words[flat[k].Index];
            var last = file.Words[flat[k + want.Count - 1].Index];
            string said = string.Join(" ", file.Words.Skip(flat[k].Index).Take(flat[k + want.Count - 1].Index - flat[k].Index + 1).Select(w => w.Text));
            return new PhraseTime(phrase, first.Start, last.End, said);
        }
        return new PhraseTime(phrase, null, null,
            Error: found == 0 ? $"'{p}' is not in the sample's text." : $"'{p}' occurs {found} time(s), not {nth}.");
    }

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonWord();

    /// <summary>Lower-case words with punctuation removed; apostrophes and hyphens join rather than split.</summary>
    internal static List<string> Normalize(string s) =>
        NonWord().Split(s.ToLowerInvariant().Replace("'", "").Replace("’", "").Replace("-", ""))
            .Where(w => w.Length > 0).ToList();
}
