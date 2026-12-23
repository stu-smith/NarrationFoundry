using NarrationFoundry.Core;
using NarrationFoundry.Core.Engine;
using NarrationFoundry.Core.Model;

namespace NarrationFoundry.Core.Tests;

public class ProjectVoiceTests
{
    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "nf-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void A_project_voice_is_cloned_from_its_clip_with_the_base_model()
    {
        string dir = TempDir();
        string projectPath = Path.Combine(dir, "p.ttsproj");
        File.WriteAllBytes(Path.Combine(dir, "voice.wav"), [1, 2, 3]);
        var p = new Project();
        var v = new ProjectVoice { Name = "Narrator", Kind = ProjectVoice.Designed, Audio = "voice.wav", Transcript = " Hello. " };
        p.Voices.Add(v);
        var s = new Sample { Text = "Hi.", Voice = v.VoiceId };
        p.Samples.Add(s);

        Assert.StartsWith("qwen-design:", v.VoiceId);
        Assert.True(p.IsKnownVoice(v.VoiceId));
        Assert.Equal("Narrator", p.AllVoices()[0].Name);
        var req = SynthesisRequest.For(p, s, "a.wav", projectPath: projectPath);
        Assert.Equal((v.VoiceId, "qwen", QwenModels.Base), (req.Voice, req.Engine, req.QwenModels));
        Assert.Equal((Path.Combine(dir, "voice.wav"), "Hello."), (req.VoiceClone!.Audio, req.VoiceClone.Text));
        Assert.Equal(QwenModels.CustomVoice, SynthesisRequest.For(p, new Sample { Text = "x", Voice = "qwen:ryan" }, "").QwenModels);
        Assert.Null(SynthesisRequest.For(p, new Sample { Text = "x" }, "").VoiceClone);

        string key = req.ContentKey();
        v.Transcript = "Hello there.";
        Assert.NotEqual(key, SynthesisRequest.For(p, s, "a.wav", projectPath: projectPath).ContentKey());
        v.Transcript = " Hello. ";
        File.WriteAllBytes(Path.Combine(dir, "voice.wav"), [1, 2, 3, 4]); // a new clip at the same path
        Assert.NotEqual(key, SynthesisRequest.For(p, s, "a.wav", projectPath: projectPath).ContentKey());

        p.Voices.Clear(); // a removed voice: the sample falls back to the project default
        Assert.Equal(p.DefaultVoice, SynthesisRequest.For(p, s, "a.wav").Voice);
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void Project_voices_round_trip_and_move_with_the_project()
    {
        var p = new Project();
        p.Voices.Add(new ProjectVoice { Name = "A", Kind = "weird", Audio = "voices/a.wav", DesignTake = -3 });
        p.Voices.Add(new ProjectVoice { Name = "B", Kind = ProjectVoice.Designed, Description = "deep" });
        p.Voices[1].Id = p.Voices[0].Id; // duplicate ids get repaired
        var back = ProjectFile.Parse(ProjectFile.Serialize(p));
        Assert.Equal((ProjectVoice.Cloned, 0), (back.Voices[0].Kind, back.Voices[0].DesignTake));
        Assert.NotEqual(back.Voices[0].Id, back.Voices[1].Id);
        Assert.Equal("deep", back.Voices[1].Description);

        ReferenceRecordings.Rebase(back, @"C:\old\p.ttsproj", @"C:\new\deeper\p.ttsproj");
        Assert.Equal(Path.Combine("..", "..", "old", "voices", "a.wav"), back.Voices[0].Audio);
    }

    [Fact]
    public void Clone_paths_are_kept_in_the_voices_folder_and_numbered()
    {
        string dir = TempDir();
        string projectPath = Path.Combine(dir, "p.ttsproj");
        string first = ProjectVoice.NewClipPath(projectPath, "My: voice");
        Assert.Equal(Path.Combine(dir, "voices", "My_ voice.wav"), first);
        Directory.CreateDirectory(Path.GetDirectoryName(first)!);
        File.WriteAllBytes(first, []);
        Assert.Equal(Path.Combine(dir, "voices", "My_ voice (2).wav"), ProjectVoice.NewClipPath(projectPath, "My: voice"));
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void Qwen_models_pick_their_repos()
    {
        Assert.Equal(["Qwen/Qwen3-TTS-12Hz-0.6B-Base", RuntimeManager.QwenVoiceDesignRepo, RuntimeManager.QwenAlignerRepo],
            RuntimeManager.QwenModelRepos("0.6b", QwenModels.Base | QwenModels.VoiceDesign));
        Assert.Equal(["Qwen/Qwen3-TTS-12Hz-1.7B-CustomVoice", RuntimeManager.QwenAlignerRepo], RuntimeManager.QwenModelRepos("1.7b"));
    }

    [Fact]
    public void The_speech_tokenizer_is_fetched_once_and_reused_from_any_model_on_disk()
    {
        string root = TempDir();
        var runtime = new RuntimeManager(root, root);
        // Nothing on disk: the tokenizer comes first, then the models.
        Assert.Equal([RuntimeManager.QwenTokenizerRepo, "Qwen/Qwen3-TTS-12Hz-0.6B-Base", RuntimeManager.QwenAlignerRepo],
            runtime.MissingRepos("0.6b", QwenModels.Base));

        // A complete CustomVoice repo (fetched before sharing) has its own copy, which the next model can use.
        string repo = Path.Combine(root, "hf", "hub", "models--Qwen--Qwen3-TTS-12Hz-0.6B-CustomVoice");
        string tokenizer = Path.Combine(repo, "snapshots", "abc", "speech_tokenizer");
        Directory.CreateDirectory(tokenizer);
        File.WriteAllText(Path.Combine(tokenizer, "model.safetensors"), "");
        File.WriteAllText(Path.Combine(tokenizer, "config.json"), "{}");
        Assert.Equal([RuntimeManager.QwenTokenizerRepo, "Qwen/Qwen3-TTS-12Hz-0.6B-Base", RuntimeManager.QwenAlignerRepo],
            runtime.MissingRepos("0.6b", QwenModels.Base)); // not complete yet: no marker
        File.WriteAllText(Path.Combine(repo, ".narration-foundry-complete"), "");
        Assert.Equal(["Qwen/Qwen3-TTS-12Hz-0.6B-Base", RuntimeManager.QwenAlignerRepo], runtime.MissingRepos("0.6b", QwenModels.Base));

        // The aligner alone needs no tokenizer.
        Directory.Delete(repo, recursive: true);
        Assert.Equal([RuntimeManager.QwenAlignerRepo], runtime.MissingRepos("0.6b", QwenModels.None));
        Directory.Delete(root, recursive: true);
    }
}
