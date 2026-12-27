using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using NarrationFoundry.App.Controls;
using NarrationFoundry.App.Services;
using NarrationFoundry.App.Views;
using NarrationFoundry.Core;
using NarrationFoundry.Core.Engine;
using NarrationFoundry.Core.Model;
using WhiteLightRising.Foundry;

namespace NarrationFoundry.App.ViewModels;

/// <summary>A voice in the voice lists: its name, then a flag, a gender symbol and what it is.</summary>
public sealed record VoiceOption(string Id, string Name, string Description, string? Country = null, string Gender = "")
{
    public ImageSource? Flag => Flags.For(Country);
    public string GenderSymbol => Gender switch { "Female" => "♀", "Male" => "♂", _ => "" };

    /// <summary>What screen readers say for the item.</summary>
    public override string ToString() => Name;

    public static VoiceOption From(VoiceInfo v, string? id = null, string? name = null) =>
        new(id ?? v.Id, name ?? v.Name, Describe(v), v.Country, v.Gender);

    private static string Describe(VoiceInfo v) => (v.Engine, v.Kind) switch
    {
        (SpeechEngines.Kokoro, _) => $"{v.Accent} English · Kokoro",
        (_, ProjectVoice.Designed) => $"Designed: {v.Description ?? "from a description"} · Qwen",
        (_, ProjectVoice.Cloned) => "Cloned from a recording · Qwen",
        _ => string.Join(" · ", new[] { v.Description, v.Accent, SpeechEngines.DisplayName(v.Engine) }.Where(x => !string.IsNullOrEmpty(x))),
    };
}

public sealed record ModelSizeOption(string Size, string Display);

public sealed partial class MainViewModel : ObservableObject
{
    private const string FileFilter = "Narration Foundry project (*.ttsproj)|*.ttsproj|All files (*.*)|*.*";

    private readonly Window _window;
    private readonly ModelWatcher _watcher = new();
    private readonly UndoStack _undo = new();
    private readonly DispatcherTimer _snapshotTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _renderTimer = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private readonly DispatcherTimer _reloadTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly Dictionary<string, RenderEntry> _renders = [];
    private readonly Dictionary<(string Key, bool Baseline), Task<SynthesisResult>> _running = [];
    private readonly string _renderDir = Path.Combine(Path.GetTempPath(), "NarrationFoundry", "render");
    private FileSystemWatcher? _fileWatcher;
    private string _savedSnapshot = "";
    private string? _diskText;
    private bool _restoring;
    private int _renderSeq;

    private sealed record RenderEntry(string Key, string Text, SynthesisResult Result);

    public MainViewModel(Window window, EngineService engine, AppSettings settings)
    {
        _window = window;
        Engine = engine;
        Settings = settings;
        AutoRender = settings.AutoRender;
        SnapToWords = settings.SnapToWords;
        _watcher.Changed += OnModelChanged;
        _snapshotTimer.Tick += (_, _) => FlushSnapshot();
        _renderTimer.Tick += async (_, _) =>
        {
            _renderTimer.Stop();
            if (SelectedSample is { } s) await RenderAsync(s, play: false, quiet: true);
        };
        _reloadTimer.Tick += (_, _) =>
        {
            _reloadTimer.Stop();
            CheckDiskChange();
        };
        Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AudioPlayer.IsPlaying)) PlayCommand.NotifyCanExecuteChanged();
            if (e.PropertyName is nameof(AudioPlayer.Position) or nameof(AudioPlayer.CurrentFile)) OnPropertyChanged(nameof(PlaybackTime));
        };
        Engine.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EngineService.State))
                _window.Dispatcher.BeginInvoke(() =>
                {
                    OnPropertyChanged(nameof(EngineBusy));
                    if (Engine.State == EngineState.Ready) ScheduleRender();
                });
        };
        Directory.CreateDirectory(_renderDir);
        CleanRenderCache();
        Project = new Project();
    }

    // ------------------------------------------------------------------ state

    public EngineService Engine { get; }
    public AudioPlayer Player { get; } = new();
    public AppSettings Settings { get; }
    /// <summary>Every voice the project can use: its own (designed and cloned) first, then the engines'.</summary>
    [ObservableProperty] public partial IReadOnlyList<VoiceOption> VoiceList { get; private set; } = [];
    public IReadOnlyList<string> Formats => Exporter.Formats;
    public IReadOnlyList<PresetInfo> PresetList => Presets.All;
    public IReadOnlyList<DeliveryPreset> DeliveryList => DeliveryPresets.All;
    public IReadOnlyList<string> BreathOptions => BreathModes.All;
    public IReadOnlyList<string> SubtitleOptions => Subtitles.Options;

    [ObservableProperty] public partial Project Project { get; private set; }
    [ObservableProperty] public partial string? ProjectPath { get; private set; }
    [ObservableProperty] public partial bool IsDirty { get; private set; }
    [ObservableProperty] public partial Sample? SelectedSample { get; set; }
    [ObservableProperty] public partial Region? SelectedRegion { get; set; }
    [ObservableProperty] public partial int SelectionStart { get; set; }
    [ObservableProperty] public partial int SelectionEnd { get; set; }
    [ObservableProperty] public partial SynthesisResult? Result { get; private set; }
    [ObservableProperty] public partial IList<TokenTiming>? Tokens { get; private set; }
    [ObservableProperty] public partial bool IsResultStale { get; private set; }
    [ObservableProperty] public partial bool IsRendering { get; private set; }
    [ObservableProperty] public partial string Status { get; set; } = "Ready";
    [ObservableProperty] public partial string? HoverInfo { get; set; }
    [ObservableProperty] public partial bool AutoRender { get; set; }
    [ObservableProperty] public partial bool SnapToWords { get; set; }
    [ObservableProperty] public partial bool IsEditingText { get; set; }
    [ObservableProperty] public partial IReadOnlyList<VoiceOption> SampleVoiceOptions { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ModelSizeOption> QwenModelOptions { get; private set; } = [];

    /// <summary>The project's name, and its file's if that is different.</summary>
    public string Title => $"{(IsDirty ? "● " : "")}{Project.Name}{FileLabel} — Narration Foundry";
    private string FileLabel => ProjectPath is null || Path.GetFileNameWithoutExtension(ProjectPath) == Project.Name ? "" : $" ({Path.GetFileName(ProjectPath)})";
    public bool HasSelection => SelectionEnd > SelectionStart && SelectedSample is not null;
    public string SelectionText => HasSelection ? Quote(SelectedSample!.Text[Math.Min(SelectionStart, SelectedSample.Text.Length)..Math.Min(SelectionEnd, SelectedSample.Text.Length)]) : "";
    public bool ShowRegionPanel => SelectedRegion is not null;
    public bool ShowSelectionPanel => SelectedRegion is null && HasSelection;
    public bool ShowSamplePanel => SelectedRegion is null && SelectedSample is not null;

    /// <summary>
    /// Seconds into the selected sample's audio while it (or its baseline) plays, for the playhead and word highlight;
    /// -1 otherwise, so other audio (a voice being tried out, a clip, a recording) doesn't animate the sample.
    /// </summary>
    public double PlaybackTime =>
        Result is { } r && Player.CurrentFile is { } file && (file == r.Output || file == r.Baseline?.Output) ? Player.Position : -1;

    /// <summary>What the selected sample's engine can do; controls for what it can't are disabled (their values are kept).</summary>
    public EngineCapabilities SampleCaps => SpeechEngines.CapabilitiesFor(SampleVoice);

    public bool IsQwenSample => SpeechEngines.For(SampleVoice) == SpeechEngines.Qwen;

    /// <summary>The voice the selected sample is spoken with (its own, or the project default).</summary>
    private string SampleVoice => Project.IsKnownVoice(SelectedSample?.Voice) ? SelectedSample!.Voice! : Project.DefaultVoice;

    public string TakeText => $"Take {(SelectedSample?.Take ?? 0) + 1}";

    private void NotifyEngine()
    {
        OnPropertyChanged(nameof(SampleCaps));
        OnPropertyChanged(nameof(IsQwenSample));
        OnPropertyChanged(nameof(TakeText));
        PreviousTakeCommand.NotifyCanExecuteChanged();
        NextTakeCommand.NotifyCanExecuteChanged();
        LookupPronunciationCommand.NotifyCanExecuteChanged();
    }

    private bool CanChangeTake() => SelectedSample is not null && SampleCaps.Takes;

    /// <summary>Another reading of the same text (Qwen samples its speech; each take number is a different seed).</summary>
    [RelayCommand(CanExecute = nameof(CanChangeTake))]
    private void NextTake()
    {
        if (SelectedSample is { } s) s.Take++;
    }

    private bool CanGoBackATake() => CanChangeTake() && SelectedSample!.Take > 0;

    [RelayCommand(CanExecute = nameof(CanGoBackATake))]
    private void PreviousTake()
    {
        if (SelectedSample is { Take: > 0 } s) s.Take--;
    }
    public bool EngineBusy => Engine.State is EngineState.Installing or EngineState.Starting;

    /// <summary>Full path of the selected sample's reference recording, if it has one.</summary>
    public string? ReferencePath => ReferenceRecordings.Resolve(SelectedSample?.ReferenceAudio, ProjectPath);
    public bool HasReference => ReferencePath is not null;
    public string ReferenceName => ReferencePath is { } p ? Path.GetFileName(p) : "";
    public bool ReferenceMissing => ReferencePath is { } p && !File.Exists(p);
    public string ResultSummary => Result is null ? "" :
        $"{Result.Duration:0.00} s of audio · rendered in {Result.SynthSeconds:0.00} s on CPU ({(Result.SynthSeconds > 0 ? Result.Duration / Result.SynthSeconds : 0):0.#}× real time)";

    private static string Quote(string s)
    {
        s = s.Replace('\n', ' ');
        return $"“{(s.Length > 60 ? s[..57] + "…" : s)}”";
    }

    partial void OnProjectChanged(Project value)
    {
        _watcher.Watch(value);
        UpdateVoiceOptions();
        UpdateQwenModelOptions();
        OnPropertyChanged(nameof(Title));
    }

    partial void OnProjectPathChanged(string? value)
    {
        OnPropertyChanged(nameof(Title));
        NotifyReference();
        WatchFile(value);
    }

    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(Title));

    partial void OnSelectedSampleChanged(Sample? value)
    {
        SelectedRegion = null;
        SelectionStart = SelectionEnd = 0;
        Player.Stop();
        IsEditingText = value is not null && string.IsNullOrEmpty(value.Text);
        ShowCachedResult();
        ScheduleRender();
        NotifyPanels();
        NotifyReference();
        NotifyEngine();
        RenderCommandsChanged();
    }

    partial void OnSelectedRegionChanged(Region? value)
    {
        if (value is not null) SelectionStart = SelectionEnd = 0;
        NotifyPanels();
        DeleteRegionCommand.NotifyCanExecuteChanged();
        PlayRegionCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectionStartChanged(int value) => NotifyPanels();
    partial void OnSelectionEndChanged(int value) => NotifyPanels();
    partial void OnAutoRenderChanged(bool value)
    {
        Settings.AutoRender = value;
        if (value) ScheduleRender();
    }

    partial void OnSnapToWordsChanged(bool value) => Settings.SnapToWords = value;
    partial void OnResultChanged(SynthesisResult? value)
    {
        OnPropertyChanged(nameof(ResultSummary));
        OnPropertyChanged(nameof(PlaybackTime));
    }

    private void NotifyPanels()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(ShowRegionPanel));
        OnPropertyChanged(nameof(ShowSelectionPanel));
        OnPropertyChanged(nameof(ShowSamplePanel));
        AddRegionCommand.NotifyCanExecuteChanged();
        ApplyPresetCommand.NotifyCanExecuteChanged();
    }

    private void UpdateVoiceOptions()
    {
        var def = Project.DescribeVoice(Project.DefaultVoice);
        VoiceList = Project.AllVoices().Select(v => VoiceOption.From(v)).ToList();
        SampleVoiceOptions = [VoiceOption.From(def, id: "", name: $"Project default ({def.Name})"), .. VoiceList];
    }

    // ------------------------------------------------------------------ change tracking, undo

    private void OnModelChanged(object source, string? property)
    {
        if (_restoring) return;
        if (property is nameof(Region.Summary) or nameof(Region.Kind)) return;
        IsDirty = true;
        _snapshotTimer.Stop();
        _snapshotTimer.Start();
        if (source == Project && property == nameof(Project.Name)) OnPropertyChanged(nameof(Title));
        if (source == Project && property == nameof(Project.DefaultVoice)) UpdateVoiceOptions();
        if (source == Project && property == nameof(Project.QwenModelSize)) UpdateQwenModelOptions();
        if (source == Project.Voices || (source is ProjectVoice && property is nameof(ProjectVoice.Name) or nameof(ProjectVoice.Kind)))
        {
            UpdateVoiceOptions();
            NotifyEngine();
        }
        if ((source == Project && property == nameof(Project.DefaultVoice))
            || (source == SelectedSample && property is nameof(Sample.Voice) or nameof(Sample.Take)))
            NotifyEngine();
        if ((source == Project && property is nameof(Project.DefaultVoice) or nameof(Project.QwenModelSize))
            || (source == SelectedSample && property == nameof(Sample.Voice)))
            OfferQwenSetup();
        if (SelectedSample is { } s)
        {
            UpdateResultValidity(s);
            if (source is Sample && source != s) return;
            ScheduleRender();
        }
        if (source == SelectedSample && property == nameof(Sample.Text)) NotifyPanels();
        if (source == SelectedSample && property == nameof(Sample.ReferenceAudio)) NotifyReference();
    }

    private void NotifyReference()
    {
        OnPropertyChanged(nameof(ReferencePath));
        OnPropertyChanged(nameof(HasReference));
        OnPropertyChanged(nameof(ReferenceName));
        OnPropertyChanged(nameof(ReferenceMissing));
        AttachReferenceCommand.NotifyCanExecuteChanged();
        RecordReferenceCommand.NotifyCanExecuteChanged();
        PlayReferenceCommand.NotifyCanExecuteChanged();
        RemoveReferenceCommand.NotifyCanExecuteChanged();
    }

    private void FlushSnapshot()
    {
        _snapshotTimer.Stop();
        string snap = ProjectFile.Serialize(Project);
        _undo.Record(snap);
        IsDirty = snap != _savedSnapshot;
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    private bool CanUndo() => _undo.CanUndo || _snapshotTimer.IsEnabled;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (_snapshotTimer.IsEnabled) FlushSnapshot();
        if (_undo.Undo() is { } snap) Restore(snap, "Undo");
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (_undo.Redo() is { } snap) Restore(snap, "Redo");
    }

    private bool CanRedo() => _undo.CanRedo;

    /// <summary>Replaces the project with a snapshot, keeping the selected sample and region if they still exist.</summary>
    private void Restore(string json, string what)
    {
        string? sampleId = SelectedSample?.Id, regionId = SelectedRegion?.Id;
        bool editing = IsEditingText;
        _restoring = true;
        try
        {
            Project = ProjectFile.Parse(json);
            var sample = (sampleId is null ? null : Project.FindSample(sampleId)) ?? Project.Samples.FirstOrDefault();
            SelectedSample = sample;
            IsEditingText = editing && sample is not null;
            SelectedRegion = sample?.Regions.FirstOrDefault(r => r.Id == regionId);
        }
        finally
        {
            _restoring = false;
        }
        IsDirty = json != _savedSnapshot;
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        Status = what;
        ShowCachedResult();
        ScheduleRender();
    }

    // ------------------------------------------------------------------ project files

    /// <summary>Opens the project at <paramref name="path"/>; without one, or if it will not load, asks how to start.</summary>
    public void Start(string? path)
    {
        if (path is not null && TryLoad(path)) return;
        LaunchDialog.Run(_window, FoundryApp.Narration, () => new LaunchOptions(
            Blank: "One empty sample, ready for your script.",
            Example: "Short samples that show what regions can do.",
            Extension: ProjectFile.Extension,
            Agent: "Let Claude Code or Claude Desktop direct the voice.",
            Recent: Settings.RecentFiles), OpenChoice);
    }

    /// <summary>Acts on a choice from the launch screen; false to ask again.</summary>
    private bool OpenChoice(LaunchChoice choice)
    {
        switch (choice.Action)
        {
            case LaunchAction.ExampleProject:
                SetExampleProject();
                return true;
            case LaunchAction.OpenProject:
                return PickProject() is { } picked && TryLoad(picked);
            case LaunchAction.RecentProject:
                return choice.Path is { } recent && TryLoad(recent);
            case LaunchAction.ConnectAgent:
                ShowMcpSetup();
                return false;
            default:
                SetBlankProject();
                return true;
        }
    }

    private void SetProject(Project project, string? path)
    {
        _restoring = true;
        try
        {
            Player.Stop();
            _renders.Clear();
            Project = project;
            ProjectPath = path;
            SelectedSample = project.Samples.FirstOrDefault();
        }
        finally
        {
            _restoring = false;
        }
        _savedSnapshot = ProjectFile.Serialize(project);
        _undo.Reset(_savedSnapshot);
        IsDirty = false;
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        RenderCommandsChanged();
    }

    private bool TryLoad(string path)
    {
        try
        {
            string text = File.ReadAllText(path);
            var project = ProjectFile.Parse(text);
            SetProject(project, Path.GetFullPath(path));
            _diskText = text;
            RecentProjects.Add(Settings.RecentFiles, path);
            Settings.Save();
            Status = $"Opened {Path.GetFileName(path)}";
            return true;
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageDialog.ShowError(_window, "Could not open the project", $"{path}\n\n{e.Message}");
            return false;
        }
    }

    /// <summary>Asks to save unsaved changes. Returns false if the user cancelled.</summary>
    public bool ConfirmDiscard()
    {
        if (_snapshotTimer.IsEnabled) FlushSnapshot();
        if (!IsDirty) return true;
        return MessageDialog.AskToSave(_window, Project.Name) switch
        {
            SaveAnswer.Save => Save(),
            SaveAnswer.DontSave => true,
            _ => false,
        };
    }

    [RelayCommand]
    private void New()
    {
        if (ConfirmDiscard()) SetBlankProject();
    }

    [RelayCommand]
    private void OpenExample()
    {
        if (ConfirmDiscard()) SetExampleProject();
    }

    private void SetExampleProject()
    {
        SetProject(DemoProject.Create(), null);
        Status = "Welcome! This example project shows what regions can do; press F5 to hear a sample.";
    }

    private void SetBlankProject()
    {
        var p = new Project();
        p.Samples.Add(new Sample { Name = "Sample 1" });
        SetProject(p, null);
        IsEditingText = true;
        Status = "New project";
    }

    [RelayCommand]
    private void Open()
    {
        if (ConfirmDiscard() && PickProject() is { } path) TryLoad(path);
    }

    /// <summary>Asks for a project file; null if cancelled.</summary>
    private string? PickProject()
    {
        var dlg = new OpenFileDialog { Filter = FileFilter, Title = "Open project" };
        return dlg.ShowDialog(_window) == true ? dlg.FileName : null;
    }

    public void OpenPath(string path)
    {
        if (ConfirmDiscard()) TryLoad(path);
    }

    [RelayCommand]
    private void SaveProject() => Save();

    [RelayCommand]
    private void SaveAs() => Save(forceDialog: true);

    public bool Save(bool forceDialog = false)
    {
        string? path = ProjectPath;
        if (path is null || forceDialog)
        {
            var dlg = new SaveFileDialog
            {
                Filter = FileFilter,
                Title = "Save project",
                FileName = Exporter.SafeFileName(Project.Name) + ProjectFile.Extension,
                DefaultExt = ProjectFile.Extension,
            };
            if (dlg.ShowDialog(_window) != true) return false;
            path = dlg.FileName;
        }
        try
        {
            // Relative recording paths follow the project to its new location.
            if (!string.Equals(Path.GetFullPath(path), ProjectPath, StringComparison.OrdinalIgnoreCase))
                ReferenceRecordings.Rebase(Project, ProjectPath, path);
            if (_snapshotTimer.IsEnabled) FlushSnapshot();
            if (ProjectPath is null && Project.Name == "Untitled") Project.Name = Path.GetFileNameWithoutExtension(path);
            ProjectFile.Save(Project, path);
            _diskText = File.ReadAllText(path);
            _savedSnapshot = ProjectFile.Serialize(Project);
            _undo.Record(_savedSnapshot);
            ProjectPath = Path.GetFullPath(path);
            IsDirty = false;
            RecentProjects.Add(Settings.RecentFiles, path);
            Settings.Save();
            Status = $"Saved {Path.GetFileName(path)}";
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageDialog.ShowError(_window, "Could not save the project", e.Message);
            return false;
        }
    }

    // External edits (e.g. a coding agent using the MCP server) are picked up automatically.
    private void WatchFile(string? path)
    {
        _fileWatcher?.Dispose();
        _fileWatcher = null;
        if (path is null) return;
        _fileWatcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        void Poke(object? s, FileSystemEventArgs e) => _window.Dispatcher.BeginInvoke(() => { _reloadTimer.Stop(); _reloadTimer.Start(); });
        _fileWatcher.Changed += Poke;
        _fileWatcher.Created += Poke;
        _fileWatcher.Renamed += (s, e) => Poke(s, e);
    }

    private void CheckDiskChange()
    {
        if (ProjectPath is null || !File.Exists(ProjectPath)) return;
        string text;
        try
        {
            text = File.ReadAllText(ProjectPath);
        }
        catch (IOException)
        {
            _reloadTimer.Start(); // still being written; try again shortly
            return;
        }
        if (text == _diskText) return;
        Project fresh;
        try
        {
            fresh = ProjectFile.Parse(text);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            Status = $"The project file changed on disk but could not be read: {e.Message}";
            return;
        }
        _diskText = text;
        if (_snapshotTimer.IsEnabled) FlushSnapshot();
        if (IsDirty && MessageDialog.Show(_window, "Project changed on disk",
                "Another program (perhaps a coding agent) changed this project file. Reload it and lose your unsaved changes?",
                "Reload", "Keep mine") != 0)
            return;
        string json = ProjectFile.Serialize(fresh);
        _savedSnapshot = json;
        _undo.Record(json);
        Restore(json, "Reloaded: the project file was changed by another program");
        IsDirty = false;
    }

    // ------------------------------------------------------------------ samples

    [RelayCommand]
    private void AddSample()
    {
        var s = new Sample { Name = $"Sample {Project.Samples.Count + 1}" };
        int at = SelectedSample is null ? Project.Samples.Count : Project.Samples.IndexOf(SelectedSample) + 1;
        Project.Samples.Insert(at, s);
        SelectedSample = s;
        IsEditingText = true;
    }

    [RelayCommand]
    private void ImportMarkup()
    {
        string? markup = MessageDialog.Prompt(_window, "New sample from markup",
            """
            Type or paste annotated text; it becomes a sample with regions you can refine.

            *word* — emphasis
            [word](/IPA/) — pronunciation
            [word](+1) or [word](-1) — more or less stress
            {pause 400} or {pause 1.2s} — silence
            {some words | p=+3 r=0.8} — pitch, rate and other properties
            {#reveal} — a cue point on the next word

            Help > Speech reference has the full list.
            """,
            "I didn't say *she* stole the money. Generate an [IOSS](/ˈIɑs/) return?", multiline: true);
        if (markup is null) return;
        try
        {
            var (text, regions) = Markup.Parse(markup);
            var s = new Sample { Name = $"Sample {Project.Samples.Count + 1}", Text = text };
            foreach (var r in regions) s.Regions.Add(r);
            int at = SelectedSample is null ? Project.Samples.Count : Project.Samples.IndexOf(SelectedSample) + 1;
            Project.Samples.Insert(at, s);
            SelectedSample = s;
        }
        catch (MarkupException e)
        {
            MessageDialog.ShowError(_window, "Markup error", e.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSample))]
    private void DuplicateSample()
    {
        if (SelectedSample is not { } src) return;
        var copy = JsonSerializer.Deserialize<Sample>(JsonSerializer.Serialize(src, ProjectFile.JsonOptions), ProjectFile.JsonOptions)!;
        copy.Id = Guid.NewGuid().ToString("N")[..8];
        copy.Name = src.Name + " (copy)";
        if (copy.FileName is not null) copy.FileName += " (copy)";
        foreach (var r in copy.Regions) r.Id = Guid.NewGuid().ToString("N")[..8];
        Project.Samples.Insert(Project.Samples.IndexOf(src) + 1, copy);
        SelectedSample = copy;
    }

    [RelayCommand(CanExecute = nameof(HasSample))]
    private void DeleteSample()
    {
        if (SelectedSample is not { } s) return;
        int i = Project.Samples.IndexOf(s);
        Project.Samples.Remove(s);
        SelectedSample = Project.Samples.Count == 0 ? null : Project.Samples[Math.Min(i, Project.Samples.Count - 1)];
        Status = $"Deleted “{s.Name}” (Ctrl+Z to undo)";
    }

    [RelayCommand(CanExecute = nameof(HasSample))]
    private void MoveSample(string direction)
    {
        if (SelectedSample is not { } s) return;
        int i = Project.Samples.IndexOf(s), j = i + (direction == "up" ? -1 : 1);
        if (j < 0 || j >= Project.Samples.Count) return;
        Project.Samples.Move(i, j);
    }

    // ------------------------------------------------------------------ regions

    private bool CanAddRegion() => HasSelection;

    /// <summary>Creates a region over the selected text, optionally with a preset.</summary>
    [RelayCommand(CanExecute = nameof(CanAddRegion))]
    private async Task AddRegion(string? preset)
    {
        if (SelectedSample is not { } s || !HasSelection) return;
        var r = new Region { Start = SelectionStart, End = SelectionEnd };
        if (preset is not null) Presets.Apply(r, preset);
        s.Regions.Add(r);
        SelectedRegion = r;
        if (preset == "pronunciation") await LookupPronunciation();
    }

    /// <summary>Applies a preset to the selected region, or creates a region from the selection.</summary>
    private bool CanApplyPreset() => HasRegion() || HasSelection;

    [RelayCommand(CanExecute = nameof(CanApplyPreset))]
    private async Task ApplyPreset(string preset)
    {
        if (SelectedRegion is { } r)
        {
            if (preset == "pronunciation") await LookupPronunciation();
            else Presets.Apply(r, preset);
        }
        else if (HasSelection) await AddRegion(preset);
    }

    /// <summary>Applies a delivery preset to the selected sample (its values are written into the sample).</summary>
    [RelayCommand]
    private void ApplyDelivery(DeliveryPreset? preset)
    {
        if (SelectedSample is not { } s || preset is null) return;
        DeliveryPresets.Apply(s, preset);
        Status = $"Delivery “{preset.Name}”: speed, pitch, pauses and emphasis set. Adjust any of them below.";
    }

    private bool HasRegion() => SelectedRegion is not null;

    [RelayCommand(CanExecute = nameof(HasRegion))]
    private void DeleteRegion()
    {
        if (SelectedSample is null || SelectedRegion is not { } r) return;
        SelectedSample.Regions.Remove(r);
        SelectedRegion = null;
    }

    [RelayCommand]
    private void ClearRegionProperties()
    {
        if (SelectedRegion is not { } r) return;
        r.CopyPropertiesFrom(new Region { Label = r.Label });
    }

    [RelayCommand]
    private void SelectRegion(Region? r) => SelectedRegion = r;

    [RelayCommand]
    private void DeselectRegion()
    {
        SelectedRegion = null;
        SelectionStart = SelectionEnd = 0;
    }

    /// <summary>Fills the region's pronunciation with the dictionary's phonemes as a starting point.</summary>
    [RelayCommand(CanExecute = nameof(CanLookupPronunciation))]
    private async Task LookupPronunciation()
    {
        if (SelectedSample is not { } s || SelectedRegion is not { } r) return;
        string words = s.TextOf(r).Trim();
        if (words.Length == 0) return;
        try
        {
            Status = $"Looking up “{words}”…";
            var voice = Project.IsKnownVoice(s.Voice) ? s.Voice! : Project.DefaultVoice;
            var result = await Engine.PhonemizeAsync(words, voice, Project.LexiconMap());
            r.Pronunciation = result.Tokens.Where(t => t.Source != "punct").Select(t => t.Phonemes).Where(p => p.Length > 0) is var ps && ps.Any()
                ? string.Join(" ", ps) : result.Phonemes;
            Status = $"Dictionary pronunciation of “{words}”: /{r.Pronunciation}/. Edit it to change how it is said.";
        }
        catch (Exception e) when (e is EngineException or InvalidOperationException or IOException)
        {
            Status = "Lookup failed: " + e.Message;
        }
    }

    private bool CanLookupPronunciation() => SampleCaps.Phonemes;

    /// <summary>Copies the region's pronunciation and say-as respelling (whichever are set) into the project lexicon.</summary>
    [RelayCommand]
    private void AddToLexicon()
    {
        if (SelectedSample is not { } s || SelectedRegion is not { } r) return;
        string? ps = string.IsNullOrWhiteSpace(r.Pronunciation) ? null : r.Pronunciation.Trim();
        string? say = string.IsNullOrWhiteSpace(r.SayAs) ? null : r.SayAs.Trim();
        if (ps is null && say is null) return;
        string word = s.TextOf(r).Trim();
        var entry = Project.Lexicon.FirstOrDefault(e => string.Equals(e.Word, word, StringComparison.OrdinalIgnoreCase));
        if (entry is null) Project.Lexicon.Add(entry = new LexiconEntry { Word = word });
        if (ps is not null) entry.Phonemes = ps;
        if (say is not null) entry.SayAs = say;
        string what = ps is not null && say is not null ? $"/{ps}/, said as “{say}”" : ps is not null ? $"/{ps}/" : $"said as “{say}”";
        Status = $"“{word}” = {what} added to the project lexicon; it now applies to every sample.";
    }

    [RelayCommand]
    private void AddLexiconEntry() => Project.Lexicon.Add(new LexiconEntry());

    [RelayCommand]
    private void RemoveLexiconEntry(LexiconEntry? entry)
    {
        if (entry is not null) Project.Lexicon.Remove(entry);
    }

    // ------------------------------------------------------------------ rendering and playback

    private string RenderKey(Sample s) => SynthesisRequest.For(Project, s, "", projectPath: ProjectPath).ContentKey();

    private void ScheduleRender()
    {
        if (_restoring || !AutoRender || SelectedSample is not { Text.Length: > 0 } || Engine.State != EngineState.Ready) return;
        _renderTimer.Stop();
        _renderTimer.Start();
    }

    private void ShowCachedResult()
    {
        if (SelectedSample is { } s && _renders.TryGetValue(s.Id, out var entry))
        {
            Result = entry.Result;
            UpdateResultValidity(s);
        }
        else
        {
            Result = null;
            Tokens = null;
            IsResultStale = false;
        }
    }

    private void UpdateResultValidity(Sample s)
    {
        if (!_renders.TryGetValue(s.Id, out var entry) || s != SelectedSample) return;
        // Word positions are only meaningful while the text is unchanged.
        Tokens = entry.Text == s.Text ? entry.Result.Tokens : null;
        IsResultStale = entry.Key != RenderKey(s);
    }

    private async Task<SynthesisResult?> RenderAsync(Sample s, bool play, bool quiet = false, bool baseline = false)
    {
        if (string.IsNullOrWhiteSpace(s.Text))
        {
            if (!quiet) Status = "Type some text first (F2 edits the text).";
            return null;
        }
        string key = RenderKey(s);
        SynthesisResult result;
        if (_renders.TryGetValue(s.Id, out var cached) && cached.Key == key && File.Exists(cached.Result.Output)
            && (!baseline || (cached.Result.Baseline is { } b && File.Exists(b.Output))))
        {
            result = cached.Result;
        }
        else
        {
            int seq = ++_renderSeq;
            var request = SynthesisRequest.For(Project, s, Path.Combine(_renderDir, key + ".wav"),
                baseline ? Path.Combine(_renderDir, key + ".baseline.wav") : null, ProjectPath);
            string text = s.Text;
            try
            {
                if (!await EnsureQwenAsync([request], ask: !quiet))
                {
                    Status = quiet ? "Qwen voices aren't set up yet. Press Play to set them up." : "Qwen voices aren't set up.";
                    return null;
                }
                IsRendering = true;
                bool qwenLoading = request.Engine == SpeechEngines.Qwen && !Engine.IsQwenRunning(request.ModelSize!);
                if (!quiet || Engine.State != EngineState.Ready || qwenLoading)
                    Status = qwenLoading ? "Loading the Qwen voice model…" : Engine.State == EngineState.Ready ? "Rendering…" : "Starting the speech engine…";
                result = await SynthesizeOnceAsync(key, request, baseline);
            }
            catch (Exception e) when (e is EngineException or InvalidOperationException or IOException or System.Net.Http.HttpRequestException)
            {
                Status = "Render failed: " + e.Message;
                if (!quiet) MessageDialog.ShowError(_window, "Render failed", e.Message);
                return null;
            }
            finally
            {
                if (seq == _renderSeq) IsRendering = false;
            }
            _renders[s.Id] = new RenderEntry(key, text, result);
            if (!quiet || Status.StartsWith("Render", StringComparison.Ordinal) || Status.StartsWith("Starting", StringComparison.Ordinal))
                Status = result.Warnings.Count > 0 ? $"Rendered with {result.Warnings.Count} warning(s): {result.Warnings[0]}" : "Rendered";
        }
        if (s == SelectedSample)
        {
            Result = result;
            UpdateResultValidity(s);
        }
        if (play)
        {
            string? file = baseline ? result.Baseline?.Output : result.Output;
            if (file is not null) Player.Play(file);
        }
        return result;
    }

    /// <summary>
    /// Joins a render of the same thing that is still running. Pressing Play during a live render would otherwise
    /// make the engine write the file a second time, which fails once it is playing.
    /// </summary>
    private async Task<SynthesisResult> SynthesizeOnceAsync(string key, SynthesisRequest request, bool baseline)
    {
        if (_running.TryGetValue((key, true), out var running) || (!baseline && _running.TryGetValue((key, false), out running)))
            return await running;
        var task = Engine.SynthesizeAsync(request);
        _running[(key, baseline)] = task;
        try
        {
            return await task;
        }
        finally
        {
            _running.Remove((key, baseline));
        }
    }

    private void RenderCommandsChanged()
    {
        PlayCommand.NotifyCanExecuteChanged();
        PlayBaselineCommand.NotifyCanExecuteChanged();
        ExportSampleCommand.NotifyCanExecuteChanged();
        DuplicateSampleCommand.NotifyCanExecuteChanged();
        DeleteSampleCommand.NotifyCanExecuteChanged();
        MoveSampleCommand.NotifyCanExecuteChanged();
        ToggleEditTextCommand.NotifyCanExecuteChanged();
    }

    private bool HasSample() => SelectedSample is not null;

    /// <summary>Renders (if needed) and plays the selected sample; stops if it is already playing.</summary>
    [RelayCommand(CanExecute = nameof(HasSample))]
    private async Task Play()
    {
        if (Player.IsPlaying)
        {
            Player.Stop();
            return;
        }
        if (SelectedSample is { } s) await RenderAsync(s, play: true);
    }

    [RelayCommand]
    private void Stop() => Player.Stop();

    /// <summary>Plays the sample with every prosody edit switched off (pronunciations kept), for A/B listening.</summary>
    [RelayCommand(CanExecute = nameof(HasSample))]
    private async Task PlayBaseline()
    {
        Player.Stop();
        if (SelectedSample is { } s && await RenderAsync(s, play: true, baseline: true) is not null)
            Status = "Playing the baseline: same text and pronunciations, no prosody edits.";
    }

    [RelayCommand(CanExecute = nameof(HasRegion))]
    private async Task PlayRegion()
    {
        if (SelectedSample is not { } s || SelectedRegion is not { } r) return;
        var result = await RenderAsync(s, play: false);
        var hit = result?.Tokens.Where(t => t.Start is not null && t.CharStart < r.End && t.CharEnd > r.Start).ToList();
        if (result is null || hit is null || hit.Count == 0) return;
        Player.Play(result.Output, Math.Max(0, hit.Min(t => t.Start!.Value) - 0.05));
        double until = hit.Max(t => t.End!.Value) + 0.15;
        var stopper = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        stopper.Tick += (_, _) =>
        {
            if (!Player.IsPlaying || Player.Position >= until)
            {
                if (Player.IsPlaying) Player.Stop();
                stopper.Stop();
            }
        };
        stopper.Start();
    }

    [RelayCommand]
    private void Seek(double seconds)
    {
        if (Result is { } r && File.Exists(r.Output)) Player.Play(r.Output, seconds);
    }

    [RelayCommand(CanExecute = nameof(HasSample))]
    private async Task ExportSample()
    {
        if (SelectedSample is not { } s) return;
        string fmt = Exporter.NormalizeFormat(Project.ExportFormat);
        var dlg = new SaveFileDialog
        {
            Title = "Export sample audio",
            FileName = Exporter.SafeFileName(s.ExportName) + "." + fmt,
            Filter = "WAV audio (*.wav)|*.wav|FLAC audio (*.flac)|*.flac|Ogg Vorbis (*.ogg)|*.ogg|MP3 audio (*.mp3)|*.mp3",
            FilterIndex = Exporter.Formats.ToList().IndexOf(fmt) + 1,
        };
        if (ProjectPath is not null) dlg.InitialDirectory = Exporter.ExportFolder(Project, ProjectPath) is var f && Directory.Exists(f) ? f : Path.GetDirectoryName(ProjectPath);
        if (dlg.ShowDialog(_window) != true) return;
        try
        {
            if (!await EnsureQwenAsync([SynthesisRequest.For(Project, s, "", projectPath: ProjectPath)]))
            {
                Status = "Not exported: Qwen voices aren't set up.";
                return;
            }
            Status = $"Exporting “{s.Name}”…";
            var result = (await Exporter.ExportSampleAsync(Engine, Project, ProjectPath, s, dlg.FileName)).Result;
            Status = $"Exported {Path.GetFileName(result.Output)} ({result.Duration:0.0} s)";
        }
        catch (Exception e) when (e is EngineException or InvalidOperationException or IOException)
        {
            MessageDialog.ShowError(_window, "Export failed", e.Message);
            Status = "Export failed";
        }
    }

    [RelayCommand]
    private async Task ExportAll()
    {
        if (Project.Samples.Count == 0) return;
        if (ProjectPath is null && !Path.IsPathRooted(Project.ExportFolder))
        {
            if (MessageDialog.Show(_window, "Save the project first",
                    $"Exports go to the “{Project.ExportFolder}” folder next to the project file, so the project needs saving first.",
                    "Save", "Cancel") != 0 || !Save())
                return;
        }
        try
        {
            if (!await EnsureQwenAsync(Project.Samples.Where(x => !string.IsNullOrWhiteSpace(x.Text))
                                                      .Select(x => SynthesisRequest.For(Project, x, "", projectPath: ProjectPath))))
            {
                Status = "Not exported: some samples use Qwen voices, which aren't set up.";
                return;
            }
            var progress = new Progress<(int Done, int Total, Sample Sample)>(p => Status = $"Exporting {p.Done + 1} of {p.Total}: {p.Sample.Name}…");
            var results = await Exporter.ExportAllAsync(Engine, Project, ProjectPath, progress: progress);
            string folder = Exporter.ExportFolder(Project, ProjectPath);
            int warnings = results.Sum(r => r.Result.Warnings.Count);
            Status = $"Exported {results.Count} sample(s) to {folder}";
            if (MessageDialog.Show(_window, "Export complete",
                    $"Exported {results.Count} sample(s) as {Project.ExportFormat.ToUpperInvariant()} to\n{folder}" +
                    (warnings > 0 ? $"\n\n{warnings} pronunciation warning(s); check words underlined in red." : ""),
                    "Open folder", "Close") == 0)
                OpenFolder(folder);
        }
        catch (Exception e) when (e is EngineException or InvalidOperationException or IOException or ArgumentException)
        {
            MessageDialog.ShowError(_window, "Export failed", e.Message);
            Status = "Export failed";
        }
    }

    [RelayCommand]
    private void OpenExportFolder()
    {
        string folder = Exporter.ExportFolder(Project, ProjectPath);
        Directory.CreateDirectory(folder);
        OpenFolder(folder);
    }

    private static void OpenFolder(string folder) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });

    // ------------------------------------------------------------------ reference recording

    /// <summary>Attaches a recording of someone reading the sample, for the speech to follow.</summary>
    [RelayCommand(CanExecute = nameof(HasSample))]
    private void AttachReference()
    {
        if (SelectedSample is not { } s) return;
        var dlg = new OpenFileDialog { Title = "Attach a recording of this text", Filter = RecordingImport.Filter };
        if (ReferencePath is { } current && Directory.Exists(Path.GetDirectoryName(current))) dlg.InitialDirectory = Path.GetDirectoryName(current);
        else if (ProjectPath is not null) dlg.InitialDirectory = Path.GetDirectoryName(ProjectPath);
        if (dlg.ShowDialog(_window) != true) return;
        try
        {
            Status = "Preparing the recording…";
            string file = RecordingImport.Prepare(dlg.FileName);
            s.ReferenceAudio = ReferenceRecordings.Store(file, ProjectPath);
            Status = (file == dlg.FileName ? $"Following {Path.GetFileName(file)}" : $"Converted to {Path.GetFileName(file)} and following it") +
                     (s.Text.Contains('\n') ? ". Note: a recording is only followed on single-line text." : ".");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
                                       or System.Runtime.InteropServices.COMException)
        {
            Status = "Could not use the recording";
            MessageDialog.ShowError(_window, "Could not use the recording", e.Message);
        }
    }

    // ------------------------------------------------------------------ the project's own voices

    private bool EnsureSavedForVoices() =>
        ProjectPath is not null ||
        (MessageDialog.Show(_window, "Save the project first",
             $"Voice clips are kept in a “{ProjectVoice.Folder}” folder next to the project file, so the project needs saving first.",
             "Save", "Cancel") == 0 && Save());

    /// <summary>Makes a voice from a description (Qwen's 1.7B VoiceDesign model) and adds it to the project.</summary>
    [RelayCommand]
    private void DesignVoice()
    {
        if (!Engine.Runtime.IsLargeQwenEnabled)
        {
            MessageDialog.Show(_window, "Voice design needs the 1.7B model",
                "Designing a voice uses Qwen's 1.7B voice design model. Enable the 1.7B model in Settings (it needs an NVIDIA GPU to be quick), then try again.", "OK");
            return;
        }
        if (!EnsureSavedForVoices()) return;
        Player.Stop();
        var dlg = new VoiceDesignWindow(Engine, Player, Project.QwenModelSize, ProjectPath!,
            () => EnsureQwenModelsAsync([(Project.QwenModelSize, QwenModels.VoiceDesign | QwenModels.Base)])) { Owner = _window };
        if (dlg.ShowDialog() != true || dlg.Result is not { } voice) return;
        Project.Voices.Add(voice);
        Status = $"Added the voice “{voice.Name}”. Choose it as a sample's voice (or the project default) to use it.";
    }

    /// <summary>Clones a voice from a recording (made here or imported) and adds it to the project.</summary>
    [RelayCommand]
    private void CloneVoice() => OpenCloneWindow(null, null, null, null);

    /// <summary>Clones the voice of the sample's human reading, and has the sample speak with it.</summary>
    [RelayCommand]
    private void CloneReference()
    {
        if (SelectedSample is not { } s || ReferencePath is not { } path || !File.Exists(path)) return;
        OpenCloneWindow(path, s.Text, $"{s.Name} voice", s);
    }

    private void OpenCloneWindow(string? audio, string? transcript, string? name, Sample? speaker)
    {
        if (!EnsureSavedForVoices()) return;
        Player.Stop();
        var dlg = new VoiceCloneWindow(Player, ProjectPath!, audio, transcript, name) { Owner = _window };
        if (dlg.ShowDialog() != true || dlg.Result is not { } voice) return;
        Project.Voices.Add(voice);
        if (speaker is not null) speaker.Voice = voice.VoiceId;
        Status = speaker is not null
            ? $"Added the voice “{voice.Name}”, and “{speaker.Name}” now speaks with it."
            : $"Added the voice “{voice.Name}”. Choose it as a sample's voice (or the project default) to use it.";
        if (speaker is not null) OfferQwenSetup();
    }

    [RelayCommand]
    private void PlayVoice(ProjectVoice? voice)
    {
        if (voice is not null && ReferenceRecordings.Resolve(voice.Audio, ProjectPath) is { } clip && File.Exists(clip)) Player.Play(clip);
        else Status = "The voice's clip can't be found.";
    }

    /// <summary>What a voice says when it is tried out from a voice list.</summary>
    private const string PreviewLine = "Hello! This is how I sound. I can read your script quietly, brightly, or with a question or two.";

    /// <summary>Renders (once) and plays a short line in a voice, to try it out; "" is the project default. Again stops it.</summary>
    [RelayCommand]
    private async Task PreviewVoice(string? voiceId)
    {
        string voice = string.IsNullOrEmpty(voiceId) ? Project.DefaultVoice : voiceId;
        var request = SynthesisRequest.For(Project, new Sample { Text = PreviewLine, Voice = voice }, "", projectPath: ProjectPath);
        request.Output = Path.Combine(_renderDir, "voice-" + request.ContentKey() + ".wav");
        if (Player.IsPlaying && Player.CurrentFile == request.Output)
        {
            Player.Stop();
            return;
        }
        if (!File.Exists(request.Output))
        {
            string name = Project.DescribeVoice(voice).Name;
            try
            {
                if (!await EnsureQwenAsync([request]))
                {
                    Status = "Qwen voices aren't set up.";
                    return;
                }
                Status = request.Engine == SpeechEngines.Qwen && !Engine.IsQwenRunning(request.ModelSize!) ? "Loading the Qwen voice model…"
                    : Engine.State == EngineState.Ready ? $"Rendering {name}…" : "Starting the speech engine…";
                await Engine.SynthesizeAsync(request);
            }
            catch (Exception e) when (e is EngineException or InvalidOperationException or IOException or System.Net.Http.HttpRequestException)
            {
                Status = $"Couldn't try {name}: {e.Message}";
                return;
            }
            Status = $"Playing {name}.";
        }
        Player.Play(request.Output);
    }

    [RelayCommand]
    private void RemoveVoice(ProjectVoice? voice)
    {
        if (voice is null) return;
        var users = Project.Samples.Where(x => x.Voice == voice.VoiceId).ToList();
        if (users.Count > 0 && MessageDialog.Show(_window, $"Remove “{voice.Name}”?",
                $"{users.Count} sample(s) use this voice; they will go back to the project default voice.", "Remove", "Cancel") != 0)
            return;
        foreach (var x in users) x.Voice = null;
        if (Project.DefaultVoice == voice.VoiceId) Project.DefaultVoice = Voices.Default;
        Project.Voices.Remove(voice);
    }

    /// <summary>Records someone reading the sample (kept in a recordings folder next to the project) and follows it.</summary>
    [RelayCommand(CanExecute = nameof(HasSample))]
    private void RecordReference()
    {
        if (SelectedSample is not { } s) return;
        if (string.IsNullOrWhiteSpace(s.Text))
        {
            Status = "Type the text first (F2 edits the text), then record someone reading it.";
            return;
        }
        if (ProjectPath is null &&
            (MessageDialog.Show(_window, "Save the project first",
                 $"Recordings are kept in a “{ReferenceRecordings.RecordingsFolder}” folder next to the project file, so the project needs saving first.",
                 "Save", "Cancel") != 0 || !Save()))
            return;
        Player.Stop();
        var recorder = new RecordWindow(s.Text, s.Name, ReferenceRecordings.NewRecordingPath(ProjectPath!, s.Name),
                                        voice: SynthesisRequest.For(Project, s, "", projectPath: ProjectPath), engine: Engine) { Owner = _window };
        if (recorder.ShowDialog() != true) return;
        s.ReferenceAudio = ReferenceRecordings.Store(recorder.Output, ProjectPath);
        s.ReferenceTiming = Math.Round(recorder.ReferenceTiming, 2);
        s.ReferencePitch = Math.Round(recorder.ReferencePitch, 2);
        Status = $"Recorded {Path.GetFileName(recorder.Output)} ({recorder.Seconds:0.0} s); the voice now follows its timing at {s.ReferenceTiming:0%} and its pitch at {s.ReferencePitch:0%}" +
                 (s.Text.Contains('\n') ? ". Note: a recording is only followed on single-line text." : ".");
    }

    [RelayCommand(CanExecute = nameof(HasReference))]
    private void RemoveReference()
    {
        if (SelectedSample is { } s) s.ReferenceAudio = null;
    }

    private bool CanPlayReference() => ReferencePath is { } p && File.Exists(p);

    [RelayCommand(CanExecute = nameof(CanPlayReference))]
    private void PlayReference()
    {
        if (ReferencePath is not { } p) return;
        if (Player.IsPlaying && Player.CurrentFile == p) Player.Stop();
        else Player.Play(p);
    }

    [RelayCommand(CanExecute = nameof(HasSample))]
    private void ToggleEditText() => IsEditingText = !IsEditingText && SelectedSample is not null;

    // ------------------------------------------------------------------ engine and help

    /// <summary>Downloads whatever the engine is missing (after asking), then starts it.</summary>
    [RelayCommand]
    private async Task StartEngine()
    {
        try
        {
            await SetUpEngineAsync();
            await Engine.GetAsync(); // if the user declined setup, this fails and the engine status says so
        }
        catch (InvalidOperationException e) when (!Engine.Runtime.IsSetUp)
        {
            Status = e.Message;
        }
        catch (Exception e) when (e is EngineException or InvalidOperationException or IOException or System.Net.Http.HttpRequestException)
        {
            Status = "The speech engine could not start: " + e.Message;
        }
    }

    /// <summary>Offers to download whatever the engine is missing; the user may decline.</summary>
    private async Task SetUpEngineAsync()
    {
        if (Engine.Runtime.IsSetUp) return;
        string previous = Status;
        Status = "Checking what the speech engine needs to download…";
        var plan = await Task.Run(() => Engine.Runtime.PlanAsync());
        Status = previous;
        await SetupWindow.RunAsync(_window, Engine, plan);
    }

    /// <summary>
    /// Makes sure the Qwen engine is set up at every model size the requests need, offering the downloads (one
    /// size at a time) unless <paramref name="ask"/> is false. Returns whether all of them can be rendered.
    /// </summary>
    private async Task<bool> EnsureQwenAsync(IEnumerable<SynthesisRequest> requests, bool ask = true)
    {
        var needs = requests.Where(r => r.Engine == SpeechEngines.Qwen)
                            .GroupBy(r => r.ModelSize!)
                            .Select(g => (Size: g.Key, Models: g.Aggregate(QwenModels.None, (m, r) => m | r.QwenModels)))
                            .ToList();
        return await EnsureQwenModelsAsync(needs, ask);
    }

    /// <summary>Offers the Qwen downloads for each (size, models) not yet set up; returns whether all of them now are.</summary>
    private async Task<bool> EnsureQwenModelsAsync(IReadOnlyList<(string Size, QwenModels Models)> needs, bool ask = true)
    {
        var missing = needs.Where(n => !Engine.Runtime.IsQwenSetUp(n.Size, n.Models)).ToList();
        if (missing.Count == 0) return true;
        if (!ask) return false;
        foreach (var (size, models) in missing)
        {
            string previous = Status;
            Status = "Checking what Qwen voices need to download…";
            RuntimePlan plan;
            try
            {
                plan = await Task.Run(() => Engine.Runtime.PlanQwenAsync(size, models));
            }
            finally
            {
                Status = previous;
            }
            if (!await SetupWindow.RunAsync(_window, Engine, plan)) return false;
        }
        return true;
    }

    private bool _offeringQwenSetup;

    /// <summary>When the selected sample's voice becomes a Qwen voice that isn't set up, offers the setup straight away.</summary>
    private void OfferQwenSetup()
    {
        if (_offeringQwenSetup || SelectedSample is not { } s) return;
        var request = SynthesisRequest.For(Project, s, "", projectPath: ProjectPath);
        if (request.Engine != SpeechEngines.Qwen || Engine.Runtime.IsQwenSetUp(request.ModelSize!, request.QwenModels)) return;
        _offeringQwenSetup = true;
        // After the combo box has finished changing the selection, not inside its binding update.
        _window.Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                if (await EnsureQwenAsync([request])) ScheduleRender();
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or System.Net.Http.HttpRequestException)
            {
                Status = "Qwen setup failed: " + e.Message;
            }
            finally
            {
                _offeringQwenSetup = false;
            }
        });
    }

    /// <summary>The Qwen model sizes a project can choose: 1.7B only once enabled in Settings (or if the project already uses it).</summary>
    private void UpdateQwenModelOptions()
    {
        bool enabled = Engine.Runtime.IsLargeQwenEnabled;
        QwenModelOptions = enabled || Project.QwenModelSize == "1.7b"
            ? [new("0.6b", "0.6B"), new("1.7b", enabled ? "1.7B (needs an NVIDIA GPU)" : "1.7B (not enabled in Settings: renders with 0.6B)")]
            : [new("0.6b", "0.6B")];
    }

    /// <summary>Shows the engine log, or offers setup again if the user declined it.</summary>
    [RelayCommand]
    private async Task ShowEngineLog()
    {
        if (Engine.State is EngineState.Stopped or EngineState.Failed && !Engine.Runtime.IsSetUp)
            await StartEngine();
        else
            new EngineLogWindow(Engine) { Owner = _window }.Show();
    }

    [RelayCommand]
    private void ShowMcpSetup() => ConnectAgent(_window);

    // The server is a program of its own, next to this one, so it takes no switch.
    private static void ConnectAgent(Window owner) => ConnectAgentWindow.Show(owner, new ConnectAgentOptions(
        new McpServerEntry("narration-foundry", Path.Combine(AppContext.BaseDirectory, "NarrationFoundry.Mcp.exe"), [], FormerName: "tts-studio"),
        "An AI agent can write narration with Narration Foundry: create and edit projects, look up pronunciations, and " +
        "render audio.",
        "Use narration-foundry to make a project with a short welcome message, and render it to welcome.wav.",
        LoadsSavedChanges: true));

    [RelayCommand]
    private void ShowSettings()
    {
        List<SettingsFolder> folders = [new("Settings", AppSettings.FolderPath)];
        if (!SamePath(Engine.Runtime.Root, AppSettings.FolderPath)) folders.Add(new("Speech runtime and voice models", Engine.Runtime.Root));
        SettingsWindow.Show(_window, new SettingsOptions(
            ThemeChanged: theme =>
            {
                Settings.Theme = theme;
                Settings.Save();
            },
            ConnectAgent: ConnectAgent,
            Sections: [new SettingsSection("Qwen voices", owner => QwenSettings.Create(owner, Engine.Runtime))],
            Folders: folders));
        UpdateQwenModelOptions();
        if (SelectedSample is { } s) UpdateResultValidity(s); // enabling 1.7B changes what a 1.7B project renders with
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private void ShowGuide() => MessageDialog.ShowText(_window, "Speech reference", "Region properties, the phoneme set and the quick markup.", Guide.Full, height: 480, width: 800);

    private void CleanRenderCache()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_renderDir).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-2)))
                File.Delete(f);
        }
        catch (IOException)
        {
        }
    }

    public void Shutdown()
    {
        Player.Stop();
        _fileWatcher?.Dispose();
        Settings.Save();
    }
}
