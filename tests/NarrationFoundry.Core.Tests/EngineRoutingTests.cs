using System.Text.Json;
using NarrationFoundry.Core;
using NarrationFoundry.Core.Engine;
using NarrationFoundry.Core.Model;

namespace NarrationFoundry.Core.Tests;

public class EngineRoutingTests
{
    private static (Project, Sample) Make(string? voice)
    {
        var p = new Project();
        var s = new Sample { Text = "Cholmondeley said hello.", Voice = voice };
        p.Samples.Add(s);
        p.Lexicon.Add(new LexiconEntry { Word = "Cholmondeley", Phonemes = "ʧˈʌmli", SayAs = "Chumley" });
        return (p, s);
    }

    [Theory]
    [InlineData("af_heart", "kokoro")]
    [InlineData("bm_george", "kokoro")]
    [InlineData("qwen:ryan", "qwen")]
    [InlineData("qwen-design:abc", "qwen")]
    [InlineData("qwen-clone:abc", "qwen")]
    [InlineData("qwenish", "kokoro")]
    [InlineData(null, "kokoro")]
    public void Voice_ids_pick_the_engine(string? voice, string engine) => Assert.Equal(engine, SpeechEngines.For(voice));

    [Fact]
    public void Catalogue_knows_qwen_voices_before_any_engine_starts()
    {
        Assert.True(Voices.IsKnown("qwen:ryan"));
        var ryan = Voices.Describe("qwen:ryan");
        Assert.Equal(("Ryan", "qwen", "English", "Male"), (ryan.Name, ryan.Engine, ryan.Accent, ryan.Gender));
        Assert.Equal("Heart (American female)", Voices.Describe("af_heart").Display);
        Assert.Equal("af_heart", Voices.All[0].Id); // Kokoro first
    }

    [Fact]
    public void Kokoro_requests_carry_no_qwen_fields_so_their_content_keys_are_unchanged()
    {
        var (p, s) = Make("af_heart");
        s.Take = 3;
        p.QwenModelSize = "1.7b";
        var request = SynthesisRequest.For(p, s, "a.wav");
        string json = JsonSerializer.Serialize(request, ProjectFile.JsonOptions);
        foreach (string field in new[] { "take", "respellings", "modelSize", "device", "engine", "sayAs" })
            Assert.DoesNotContain($"\"{field}\"", json);
        Assert.Equal("kokoro", request.Engine);
    }

    [Fact]
    public void Qwen_requests_carry_size_device_take_and_respellings()
    {
        var (p, s) = Make("qwen:ryan");
        s.Take = 2;
        var request = SynthesisRequest.For(p, s, "a.wav");
        Assert.Equal(("qwen", "0.6b", 2), (request.Engine, request.ModelSize, request.Take));
        Assert.Contains(request.Device, new[] { "cpu", "cuda" });
        Assert.Equal("Chumley", request.Respellings!["cholmondeley"]);
    }

    [Fact]
    public void Qwen_content_key_tracks_model_size_take_and_respellings()
    {
        SpeechEngines.LargeQwenOverride = true;
        try { ContentKeyTracksQwenSettings(); }
        finally { SpeechEngines.LargeQwenOverride = null; }
    }

    private static void ContentKeyTracksQwenSettings()
    {
        var (p, s) = Make("qwen:ryan");
        string key = SynthesisRequest.For(p, s, "a.wav").ContentKey();

        p.QwenModelSize = "1.7b";
        Assert.NotEqual(key, SynthesisRequest.For(p, s, "a.wav").ContentKey());
        p.QwenModelSize = "0.6b";
        Assert.Equal(key, SynthesisRequest.For(p, s, "a.wav").ContentKey());

        s.Take = 1;
        Assert.NotEqual(key, SynthesisRequest.For(p, s, "a.wav").ContentKey());
        s.Take = 0;

        p.Lexicon[0].SayAs = "Chumly";
        Assert.NotEqual(key, SynthesisRequest.For(p, s, "a.wav").ContentKey());
        p.Lexicon[0].SayAs = "Chumley";

        var request = SynthesisRequest.For(p, s, "a.wav");
        request.Device = request.Device == "cpu" ? "cuda" : "cpu";
        Assert.NotEqual(key, request.ContentKey());
    }

    [Fact]
    public void Project_files_round_trip_and_repair_the_qwen_settings()
    {
        var (p, s) = Make("qwen:aiden");
        s.Take = 4;
        s.Regions.Add(new Region { Start = 0, End = 12, SayAs = "Chumley" });
        var back = ProjectFile.Parse(ProjectFile.Serialize(p));
        Assert.Equal(("0.6b", 4, "Chumley"), (back.QwenModelSize, back.Samples[0].Take, back.Samples[0].Regions[0].SayAs));
        Assert.Equal("Chumley", back.Lexicon[0].SayAs);

        string json = ProjectFile.Serialize(p).Replace("\"qwenModelSize\": \"0.6b\"", "\"qwenModelSize\": \"9b\"").Replace("\"take\": 4", "\"take\": -1");
        var repaired = ProjectFile.Parse(json);
        Assert.Equal(("0.6b", 0), (repaired.QwenModelSize, repaired.Samples[0].Take));
    }

    [Fact]
    public void Say_as_shows_in_region_summaries() =>
        Assert.Equal("say “Chumley” · pitch +1", new Region { SayAs = "Chumley", Pitch = 1 }.Summary);

    [Fact]
    public void A_hello_replaces_only_its_own_engines_voices()
    {
        var before = Voices.All.Where(v => v.Engine == "qwen")
            .Select(v => new EngineVoice { Id = v.Id, Name = v.Name, Language = v.Language, Gender = v.Gender.ToLowerInvariant(), Kind = v.Kind })
            .ToList();
        Voices.Update(new EngineInfo { Engine = "qwen", Voices = [new EngineVoice { Id = "qwen:ryan", Name = "Ryan", Language = "en", Gender = "male" }] });
        try
        {
            Assert.True(Voices.IsKnown("qwen:ryan"));
            Assert.False(Voices.IsKnown("qwen:sohee"));
            Assert.True(Voices.IsKnown("af_heart"));
        }
        finally
        {
            Voices.Update(new EngineInfo { Engine = "qwen", Voices = before });
        }
        Assert.True(Voices.IsKnown("qwen:sohee"));
    }

    [Fact]
    public async Task Qwen_engine_that_is_not_installed_fails_with_a_clear_message()
    {
        if (Environment.GetEnvironmentVariable("NARRATION_FOUNDRY_QWEN_PYTHON") is { Length: > 0 }) return;
        string root = Path.Combine(Path.GetTempPath(), "nf-test-" + Guid.NewGuid().ToString("N"));
        await using var engine = new EngineService(new RuntimeManager(root, root));
        var (p, s) = Make("qwen:ryan");
        var e = await Assert.ThrowsAsync<QwenNotSetUpException>(() => engine.SynthesizeAsync(SynthesisRequest.For(p, s, "a.wav"), TestContext.Current.CancellationToken));
        Assert.Contains("not set up", e.Message);
        Assert.Equal("0.6b", e.ModelSize);
        Assert.Equal(EngineState.Stopped, engine.State); // Kokoro's state is untouched
    }

    [Fact]
    public void A_project_set_to_17b_renders_with_06b_until_17b_is_enabled()
    {
        var (p, s) = Make("qwen:ryan");
        p.QwenModelSize = "1.7b";
        try
        {
            SpeechEngines.LargeQwenOverride = false;
            var off = SynthesisRequest.For(p, s, "a.wav");
            Assert.Equal("0.6b", off.ModelSize);
            Assert.Contains("not enabled", Assert.Single(off.Notes));
            9
            SpeechEngines.LargeQwenOverride = true;
            var on = SynthesisRequest.For(p, s, "a.wav");
            Assert.Equal("1.7b", on.ModelSize);
            Assert.Empty(on.Notes);
            Assert.NotEqual(off.ContentKey(), on.ContentKey()); // enabling it re-renders
        }
        finally
        {
            SpeechEngines.LargeQwenOverride = null;
        }
    }

    [Fact]
    public void Large_qwen_flag_is_kept_in_the_runtime_folder()
    {
        string root = Path.Combine(Path.GetTempPath(), "nf-test-" + Guid.NewGuid().ToString("N"));
        var runtime = new RuntimeManager(root, root);
        Assert.False(runtime.IsLargeQwenEnabled);
        runtime.IsLargeQwenEnabled = true;
        Assert.True(new RuntimeManager(root, root).IsLargeQwenEnabled);
        runtime.IsLargeQwenEnabled = false;
        Assert.False(runtime.IsLargeQwenEnabled);
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void A_fresh_runtime_has_no_qwen_setup()
    {
        if (Environment.GetEnvironmentVariable("NARRATION_FOUNDRY_QWEN_PYTHON") is { Length: > 0 }) return;
        string root = Path.Combine(Path.GetTempPath(), "nf-test-" + Guid.NewGuid().ToString("N"));
        var runtime = new RuntimeManager(root, Path.Combine(AppContext.BaseDirectory, "engine"));
        Assert.False(runtime.IsQwenInstalled);
        Assert.False(runtime.IsQwenSetUp("0.6b"));
        Assert.Equal(["Qwen/Qwen3-TTS-12Hz-1.7B-CustomVoice", RuntimeManager.QwenAlignerRepo], RuntimeManager.QwenModelRepos("1.7b"));
    }

    [Fact]
    public void Qwen_ignores_kokoros_controls_but_keeps_them()
    {
        var qwen = SpeechEngines.Capabilities("qwen");
        var r = new Region { Pronunciation = "ʧˈʌmli", Stress = 1, Pitch = 2, Contour = "rise", PitchRange = 1.5, Rate = 0.8,
                             Volume = 3, Energy = 1, PauseAfterMs = 300, SayAs = "Chumley", Cue = "x" };
        Assert.Equal(["pronunciation", "stress", "pitch", "contour", "pitchRange", "rate", "energy"], RegionTools.Ignored(r, qwen));
        Assert.Equal(["sayAs"], RegionTools.Ignored(r, SpeechEngines.Capabilities("kokoro")));

        var s = new Sample { Speed = 1.2, Pitch = 1, PitchRange = 1, ReferenceAudio = "a.wav" };
        Assert.Equal(["speed", "pitch", "referenceAudio"], RegionTools.Ignored(s, qwen));
        Assert.Empty(RegionTools.Ignored(s, SpeechEngines.Capabilities("kokoro")));
    }

    [Fact]
    public void Capabilities_follow_the_voice_and_the_workers_hello()
    {
        Assert.True(SpeechEngines.CapabilitiesFor("af_heart").Phonemes);
        Assert.False(SpeechEngines.CapabilitiesFor("qwen:ryan").Phonemes);
        Assert.True(SpeechEngines.CapabilitiesFor("qwen:ryan").Takes);

        var before = SpeechEngines.Capabilities("qwen");
        try
        {
            SpeechEngines.UpdateCapabilities(new EngineInfo { Engine = "qwen", Capabilities = new EngineCapabilities { VoiceDesign = true } });
            Assert.True(SpeechEngines.Capabilities("qwen").VoiceDesign);
        }
        finally
        {
            SpeechEngines.UpdateCapabilities(new EngineInfo { Engine = "qwen", Capabilities = before });
        }
    }

    [Fact]
    public void Respelling_replaces_whole_words_only()
    {
        var map = new Dictionary<string, string> { ["cholmondeley"] = "Chumley", ["leominster"] = "Lemster" };
        Assert.Equal("Mr Chumley of Lemster, not Cholmondeleys.", RegionTools.Respell("Mr Cholmondeley of Leominster, not Cholmondeleys.", map));
        Assert.Equal("unchanged", RegionTools.Respell("unchanged", new Dictionary<string, string>()));
    }

    [Fact]
    public void The_guide_explains_the_engines() =>
        Assert.Contains("sayAs", Guide.Full + Guide.Engines);
}
