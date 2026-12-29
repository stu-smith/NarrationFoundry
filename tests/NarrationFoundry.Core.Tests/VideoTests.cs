using NarrationFoundry.Core;
using NarrationFoundry.Core.Engine;
using NarrationFoundry.Core.Model;

namespace NarrationFoundry.Core.Tests;

public class WordTimingTests
{
    private const string Text = "Hello, world! Don't stop—now.\nAsk me — again.";

    /// <summary>Tokens as the engine reports them: words, contraction parts and punctuation, with times.</summary>
    private static SynthesisResult Result(double duration = 3.0)
    {
        int at = 0;
        var tokens = new List<TokenTiming>();
        void Tok(string text, double? start, double? end, int line, string source = "gold")
        {
            int a = Text.IndexOf(text, at, StringComparison.Ordinal);
            at = a + text.Length;
            tokens.Add(new TokenTiming { Text = text, Source = source, Start = start, End = end, CharStart = a, CharEnd = a + text.Length, Line = line });
        }
        Tok("Hello", 0.10, 0.40, 0);
        Tok(",", 0.40, 0.45, 0, "punct");
        Tok("world", 0.50, 0.80, 0);
        Tok("!", 0.80, 0.90, 0, "punct");
        Tok("Do", 1.00, 1.10, 0);
        Tok("n't", 1.10, 1.20, 0, "derived");
        Tok("stop", 1.25, 1.50, 0);
        Tok("—", 1.50, 1.55, 0, "punct");
        Tok("now", 1.52, 1.80, 0); // overlaps "stop": the soft alignments are not exact
        Tok(".", 1.80, 1.90, 0, "punct");
        Tok("Ask", 2.20, 2.40, 1);
        Tok("me", 2.45, 2.55, 1);
        Tok("—", 2.55, 2.60, 1, "punct");
        Tok("again", 2.70, 3.20, 1); // runs past the end of the audio
        Tok(".", 3.20, 3.25, 1, "punct");
        return new SynthesisResult { Duration = duration, Tokens = tokens };
    }

    private static Sample MakeSample()
    {
        var s = new Sample { Name = "intro", Text = Text };
        s.Regions.Add(new Region { Start = Text.IndexOf("now"), End = Text.IndexOf("now") + 3, Cue = "reveal" });
        s.Regions.Add(new Region { Start = Text.IndexOf("again"), End = Text.IndexOf("again") + 5, Cue = "reveal", Pitch = 2 });
        s.Regions.Add(new Region { Start = 0, End = 5, Pitch = 1 });
        return s;
    }

    [Fact]
    public void Tokens_merge_into_written_words_with_punctuation_attached()
    {
        var f = WordTimings.Build(MakeSample(), Result(), @"C:\out\intro.wav", "key1");
        Assert.Equal(["Hello,", "world!", "Don't", "stop—", "now.", "Ask", "me —", "again."], f.Words.Select(w => w.Text));
        Assert.Equal("intro", f.Sample);
        Assert.Equal("intro.wav", f.Audio);
        Assert.Equal("key1", f.ContentKey);
        var dont = f.Words[2];
        Assert.Equal((1.0, 1.2, 0), (dont.Start, dont.End, dont.Line));
        Assert.Equal("Don't", Text[dont.CharStart..dont.CharEnd]);
        Assert.Equal("me —", Text[f.Words[6].CharStart..f.Words[6].CharEnd]);
    }

    [Fact]
    public void Words_are_ordered_non_overlapping_and_within_the_audio()
    {
        var f = WordTimings.Build(MakeSample(), Result(), "intro.wav");
        for (int i = 0; i < f.Words.Count; i++)
        {
            Assert.True(f.Words[i].Start <= f.Words[i].End);
            if (i > 0) Assert.True(f.Words[i - 1].End <= f.Words[i].Start);
        }
        Assert.Equal(1.5, f.Words[3].End); // "stop" cut back to where "now" starts
        Assert.Equal(3.0, f.Words[^1].End);
        Assert.Equal([0, 0, 0, 0, 0, 1, 1, 1], f.Words.Select(w => w.Line));
        Assert.Equal(2, f.Lines.Count);
        Assert.Equal((0.1, 1.8), (f.Lines[0].Start, f.Lines[0].End));
        Assert.Equal((2.2, 3.0), (f.Lines[1].Start, f.Lines[1].End));
    }

    [Fact]
    public void Cues_take_the_time_of_their_first_word_and_repeated_names_are_numbered()
    {
        var f = WordTimings.Build(MakeSample(), Result(), "intro.wav");
        Assert.Equal(new Dictionary<string, double> { ["reveal"] = 1.52, ["reveal#2"] = 2.7 }, f.Cues);
    }

    [Fact]
    public void Phrases_are_found_ignoring_case_and_punctuation()
    {
        var f = WordTimings.Build(MakeSample(), Result(), "intro.wav");
        var dont = WordTimings.Find(f, "don't STOP");
        Assert.Equal((1.0, 1.5, "Don't stop—"), (dont.Start, dont.End, dont.Text));
        Assert.Equal(2.2, WordTimings.Find(f, "Ask me again").Start);
        Assert.Equal((1.52, 3.0), (WordTimings.Find(f, "now. Ask me, again").Start!.Value, WordTimings.Find(f, "now. Ask me, again").End!.Value));
        Assert.Equal(2.7, WordTimings.Find(f, "#reveal#2").Start);
        Assert.Equal(1.52, WordTimings.Find(f, "#reveal").Start);
        Assert.Null(WordTimings.Find(f, "stop#2").Start);
        Assert.Contains("occurs 1 time", WordTimings.Find(f, "stop#2").Error);
        Assert.Contains("not in the sample", WordTimings.Find(f, "elephant").Error);
        Assert.Contains("No cue", WordTimings.Find(f, "#nope").Error);
    }

    [Theory]
    [InlineData("Its play button, so", "play button", ",", new[] { "Its", "play button,", "so" })]
    [InlineData("Its play button's so", "play button", "'s", new[] { "Its", "play button's", "so" })]
    [InlineData("Its play button — so", "play button", "—", new[] { "Its", "play button —", "so" })]
    public void Pronunciation_over_two_words_is_one_word_said_once(string text, string phrase, string after, string[] expected)
    {
        TokenTiming Tok(string t, double start, string source = "gold")
        {
            int a = text.IndexOf(t, StringComparison.Ordinal);
            return new() { Text = t, Source = source, Start = start, End = start + 0.2, CharStart = a, CharEnd = a + t.Length };
        }
        var r = new SynthesisResult { Duration = 2, Tokens = [Tok("Its", 0.1), Tok(phrase, 0.4), Tok(after, 0.6, "punct"), Tok("so", 0.9)] };
        var f = WordTimings.Build(new Sample { Name = "s", Text = text }, r, "s.wav");
        Assert.Equal(expected, f.Words.Select(w => w.Text));
        Assert.All(f.Words, w => Assert.Equal(w.Text, text[w.CharStart..w.CharEnd]));
    }

    [Fact]
    public void Nth_occurrence()
    {
        var s = new Sample { Name = "s", Text = "go go go" };
        var r = new SynthesisResult { Duration = 2, Tokens = [
            new() { Text = "go", Source = "gold", Start = 0.1, End = 0.3, CharStart = 0, CharEnd = 2 },
            new() { Text = "go", Source = "gold", Start = 0.5, End = 0.7, CharStart = 3, CharEnd = 5 },
            new() { Text = "go", Source = "gold", Start = 0.9, End = 1.1, CharStart = 6, CharEnd = 8 },
        ] };
        var f = WordTimings.Build(s, r, "s.wav");
        Assert.Equal(0.5, WordTimings.Find(f, "go#2").Start);
        Assert.Equal(0.9, WordTimings.Find(f, "go #3").Start);
        Assert.Equal(0.5, WordTimings.Find(f, "go go#2").Start);
    }

    [Fact]
    public void Words_file_round_trips_next_to_the_audio()
    {
        string dir = Path.Combine(Path.GetTempPath(), "nf-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            string audio = Path.Combine(dir, "04-soundfx.wav");
            Assert.Equal(Path.Combine(dir, "04-soundfx.words.json"), WordTimings.PathFor(audio));
            var f = WordTimings.Build(MakeSample(), Result(), audio, "abc");
            WordTimings.Save(f, WordTimings.PathFor(audio));
            string json = File.ReadAllText(WordTimings.PathFor(audio));
            Assert.Contains("\"charStart\"", json);
            Assert.Contains("\"cues\"", json);
            var back = WordTimings.Load(WordTimings.PathFor(audio))!;
            Assert.Equal(f.Words.Select(w => (w.Text, w.Start, w.End)), back.Words.Select(w => (w.Text, w.Start, w.End)));
            Assert.Equal(f.Cues, back.Cues);
            Assert.Null(WordTimings.Load(Path.Combine(dir, "missing.words.json")));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}

public class SubtitleTests
{
    private static WordTimingsFile Timings(params (string Text, double Start, double End, int Line)[] words) => new()
    {
        Duration = words.Length == 0 ? 0 : words[^1].End + 1,
        Words = words.Select(w => new WordTiming { Text = w.Text, Start = w.Start, End = w.End, Line = w.Line }).ToList(),
    };

    [Fact]
    public void Breaks_at_sentences_lines_and_pauses()
    {
        var t = Timings(("Hello", 0.1, 0.4, 0), ("there.", 0.5, 0.8, 0), ("Next", 1.0, 1.2, 0), ("bit", 1.3, 1.5, 0),
                        ("after", 2.2, 2.4, 0), ("pause", 2.5, 2.8, 0), ("New", 3.0, 3.2, 1), ("line", 3.3, 3.6, 1));
        var cues = Subtitles.Build(t);
        Assert.Equal(["Hello there.", "Next bit", "after pause", "New line"], cues.Select(c => string.Join(" / ", c.Lines)));
        Assert.Equal(0.1, cues[0].Start);
        Assert.Equal(1.0, cues[0].End); // held on until the next subtitle
        Assert.Equal(1.9, cues[1].End, 3);
    }

    [Fact]
    public void Long_phrases_wrap_to_two_balanced_lines_then_split()
    {
        var words = "The quick brown fox jumps over the lazy dog and keeps running far beyond the hills and over the distant mountains today"
            .Split(' ').Select((w, i) => (w, i * 0.3, i * 0.3 + 0.25, 0)).ToArray();
        var cues = Subtitles.Build(Timings(words));
        Assert.True(cues.Count >= 2);
        Assert.All(cues, c => Assert.All(c.Lines, l => Assert.True(l.Length <= 42, l)));
        Assert.All(cues, c => Assert.InRange(c.Lines.Count, 1, 2));
        Assert.Equal(string.Join(" ", words.Select(w => w.w)), string.Join(" ", cues.SelectMany(c => c.Lines)));
        var two = cues.First(c => c.Lines.Count == 2);
        Assert.True(Math.Abs(two.Lines[0].Length - two.Lines[1].Length) < 12);
    }

    [Fact]
    public void Clause_punctuation_breaks_only_long_phrases()
    {
        var t = Timings(("Yes,", 0, 0.2, 0), ("this", 0.3, 0.5, 0), ("works,", 0.6, 0.8, 0), ("and", 0.9, 1.0, 0),
                        ("then", 1.1, 1.2, 0), ("something", 1.3, 1.5, 0), ("longer,", 1.6, 1.8, 0), ("follows", 1.9, 2.1, 0));
        var cues = Subtitles.Build(t);
        Assert.Equal(["Yes, this works, and then something longer,", "follows"], cues.Select(c => string.Join(" ", c.Lines)));
    }

    [Fact]
    public void Srt_and_vtt_formats()
    {
        var cues = new List<SubtitleCue> { new(1.5, 3.25, ["Ask <me>", "& again"]), new(3661.001, 3662, ["Later."]) };
        Assert.Equal("1\n00:00:01,500 --> 00:00:03,250\nAsk <me>\n& again\n\n2\n01:01:01,001 --> 01:01:02,000\nLater.\n\n", Subtitles.ToSrt(cues));
        Assert.Equal("WEBVTT\n\n00:00:01.500 --> 00:00:03.250\nAsk &lt;me>\n&amp; again\n\n01:01:01.001 --> 01:01:02.000\nLater.\n\n", Subtitles.ToVtt(cues));
    }

    [Fact]
    public void Options()
    {
        Assert.Equal(["srt", "vtt"], Subtitles.Formats("both"));
        Assert.Empty(Subtitles.Formats("none"));
        Assert.Equal("vtt", Subtitles.NormalizeOption(".VTT"));
        Assert.Equal("srt", Subtitles.NormalizeOption(null, "srt"));
        Assert.Throws<ArgumentException>(() => Subtitles.NormalizeOption("ass"));
    }
}

public class CueAndDeliveryTests
{
    [Fact]
    public void Cue_markup_marks_the_next_word_or_the_last()
    {
        var (text, regions) = Markup.Parse("Wait for it... {#reveal} Boom! Done {#end}");
        Assert.Equal("Wait for it... Boom! Done ", text);
        var cues = regions.Where(r => r.Cue is not null).OrderBy(r => r.Start).ToList();
        Assert.Equal([("reveal", "Boom"), ("end", "Done")], cues.Select(r => (r.Cue!, text[r.Start..r.End])));
        Assert.Equal(RegionKind.Cue, RegionTools.Kind(cues[0]));
        Assert.Equal("cue #reveal", RegionTools.Summary(cues[0]));
        Assert.Equal(RegionKind.Inflection, RegionTools.Kind(new Region { Pitch = 1, Cue = "x" }));
    }

    [Fact]
    public void Delivery_presets_write_explicit_values()
    {
        var (text, regions) = Markup.Parse("This is *the* moment. And *this* too.");
        var s = new Sample { Text = text };
        foreach (var r in regions) s.Regions.Add(r);
        s.Regions[1].PauseBeforeMs = 200;

        DeliveryPresets.Apply(s, DeliveryPresets.Find("Trailer")!);
        Assert.Equal((0.85, 1.2, -2.0, 400.0, 600.0, "trailer"), (s.Speed, s.PitchRange, s.Pitch, s.SentencePauseMs, s.LineGapMs, s.Delivery));
        Assert.Equal([500.0, 200.0], s.Regions.Select(r => r.PauseBeforeMs!.Value));

        DeliveryPresets.Apply(s, DeliveryPresets.Find("excited")!);
        Assert.Equal((1.08, 1.5, 0.0, (double?)null), (s.Speed!.Value, s.PitchRange, s.Pitch, s.SentencePauseMs));
        Assert.All(s.Regions, r => Assert.Equal(3, r.Pitch));
        Assert.Contains("calm", DeliveryPresets.Table);
        Assert.Contains("trailer", Guide.Full);
    }

    [Fact]
    public void New_settings_round_trip_and_change_the_render_key()
    {
        var p = new Project();
        var s = new Sample { Text = "Hi. There.", Breaths = "subtle", LineGapMs = 300, SentencePauseMs = 150, Delivery = "calm" };
        s.Regions.Add(new Region { Start = 4, End = 9, Cue = " reveal " });
        p.Samples.Add(s);
        p.ExportSubtitles = "both";
        var back = ProjectFile.Parse(ProjectFile.Serialize(p));
        var b = back.Samples[0];
        Assert.Equal(("subtle", 300.0, 150.0, "calm", "reveal"), (b.Breaths, b.LineGapMs!.Value, b.SentencePauseMs!.Value, b.Delivery, b.Regions[0].Cue));
        Assert.True(back.ExportWordTimings);
        Assert.Equal("both", back.ExportSubtitles);

        string key = SynthesisRequest.For(p, s, "x.wav").ContentKey();
        s.Breaths = "natural";
        Assert.NotEqual(key, SynthesisRequest.For(p, s, "x.wav").ContentKey());
        s.Breaths = "off";
        Assert.Null(SynthesisRequest.For(p, s, "x.wav").Breaths);
    }

    [Fact]
    public void Old_project_files_get_defaults()
    {
        var p = ProjectFile.Parse("""{ "format": "narration-foundry-project", "version": 1, "exportSubtitles": "bogus", "samples": [ { "text": "Hi", "breaths": "loud" } ] }""");
        Assert.True(p.ExportWordTimings);
        Assert.Equal("none", p.ExportSubtitles);
        Assert.Null(p.Samples[0].Breaths);
    }
}
