using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NarrationFoundry.App.Services;
using NarrationFoundry.Core.Model;

namespace NarrationFoundry.App.Views;

/// <summary>
/// Clones a voice from a recording, made here with the recorder or chosen from a file, with what is said in it.
/// <see cref="Result"/> is the kept voice, its clip copied into the voices folder beside the project.
/// </summary>
public sealed class VoiceCloneWindow : Window
{
    private readonly AudioPlayer _player;
    private readonly string _projectPath;
    private readonly TextBox _name, _transcript;
    private readonly TextBlock _source;
    private readonly CheckBox _consent;
    private readonly Button _play, _keep;
    private string? _clip;

    public ProjectVoice? Result { get; private set; }

    /// <param name="audio">A recording to start from (e.g. a sample's human reading), or null.</param>
    /// <param name="transcript">What is said in <paramref name="audio"/>.</param>
    public VoiceCloneWindow(AudioPlayer player, string projectPath, string? audio, string? transcript, string? name)
    {
        (_player, _projectPath, _clip) = (player, projectPath, audio);
        Title = "Clone a voice";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = (FontFamily)FindResource("UiFont");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "PanelBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        TitleBar.Apply(this);

        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        panel.Children.Add(new TextBlock { Text = Title, Style = (Style)FindResource("TitleText") });
        panel.Children.Add(Dim("Qwen speaks every sample in the voice of a short recording: 5 to 20 seconds of one person speaking " +
                               "clearly, with no music or other voices."));

        var notice = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 10, 0, 0), BorderThickness = new Thickness(1) };
        notice.SetResourceReference(Border.BorderBrushProperty, "WarningBrush");
        notice.SetResourceReference(Border.BackgroundProperty, "BgBrush");
        notice.Child = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, LineHeight = 19,
            Text = "Only clone your own voice, or the voice of someone who has agreed to it. A cloned voice can be mistaken for " +
                   "the real person, so don't use one to deceive anyone or to put words in their mouth.",
        };
        panel.Children.Add(notice);

        panel.Children.Add(Label("Name"));
        panel.Children.Add(_name = new TextBox { Text = name ?? "My voice" });

        panel.Children.Add(Label("Recording"));
        var row = new DockPanel();
        var record = new Button { Content = "Record…", MinWidth = 88 };
        record.Click += (_, _) => Record();
        var choose = new Button { Content = "Choose a file…", MinWidth = 110, Margin = new Thickness(8, 0, 0, 0) };
        choose.Click += (_, _) => Choose();
        _play = new Button { Content = "Play", MinWidth = 70, Margin = new Thickness(8, 0, 0, 0) };
        _play.Click += (_, _) => { if (_clip is not null) _player.Play(_clip); };
        DockPanel.SetDock(record, Dock.Left);
        DockPanel.SetDock(choose, Dock.Left);
        DockPanel.SetDock(_play, Dock.Left);
        row.Children.Add(record);
        row.Children.Add(choose);
        row.Children.Add(_play);
        row.Children.Add(_source = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(row);

        panel.Children.Add(Label("What is said in it"));
        panel.Children.Add(_transcript = new TextBox
        {
            Text = transcript ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 54, VerticalContentAlignment = VerticalAlignment.Top,
            ToolTip = "The words of the recording, as spoken. Leave empty to clone from the sound of the voice alone, which is less close.",
        });

        panel.Children.Add(_consent = new CheckBox { Content = "This is my voice, or I have permission to clone it", Margin = new Thickness(0, 14, 0, 0) });
        _consent.Click += (_, _) => Update();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        buttons.Children.Add(_keep = new Button { Content = "Keep voice", MinWidth = 100, IsDefault = true, Style = (Style)FindResource("AccentButton") });
        _keep.Click += (_, _) => Keep();
        buttons.Children.Add(new Button { Content = "Cancel", MinWidth = 88, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) });
        panel.Children.Add(buttons);
        Content = panel;
        Update();
    }

    private void Update()
    {
        _source.Text = _clip is null ? "No recording yet" : Path.GetFileName(_clip);
        _source.SetResourceReference(TextBlock.ForegroundProperty, _clip is null ? "TextDimBrush" : "TextBrush");
        _play.IsEnabled = _clip is not null;
        _keep.IsEnabled = _clip is not null && _consent.IsChecked == true;
    }

    private void Record()
    {
        _player.Stop();
        string text = _transcript.Text.Trim() is { Length: > 0 } t ? t : ProjectVoice.DefaultCloneLine;
        string output = Path.Combine(Path.GetTempPath(), "NarrationFoundry", "clone", $"{Guid.NewGuid():N}.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var recorder = new RecordWindow(text, null, output,
            intro: "Read the text aloud in your normal voice, clearly and at an even pace. The voice is cloned from this recording.") { Owner = this };
        if (recorder.ShowDialog() != true) return;
        _clip = recorder.Output;
        _transcript.Text = text;
        Update();
    }

    private void Choose()
    {
        var dlg = new OpenFileDialog { Title = "Choose a recording of the voice", Filter = RecordingImport.Filter };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _clip = RecordingImport.Prepare(dlg.FileName);
            Update();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
                                       or System.Runtime.InteropServices.COMException)
        {
            Dialog.ShowError(this, "Could not use the recording", e.Message);
        }
    }

    private void Keep()
    {
        if (_clip is null || _consent.IsChecked != true) return;
        string name = _name.Text.Trim() is { Length: > 0 } n ? n : "Cloned voice";
        string clip = Path.ChangeExtension(ProjectVoice.NewClipPath(_projectPath, name), Path.GetExtension(_clip));
        Directory.CreateDirectory(Path.GetDirectoryName(clip)!);
        _player.Stop();
        File.Copy(_clip, clip, overwrite: true);
        Result = new ProjectVoice
        {
            Name = name, Kind = ProjectVoice.Cloned, Audio = ReferenceRecordings.Store(clip, _projectPath),
            Transcript = _transcript.Text.Trim() is { Length: > 0 } t ? t : null,
        };
        DialogResult = true;
    }

    private TextBlock Label(string text) => new() { Text = text, Style = (Style)FindResource("LabelText") };

    private TextBlock Dim(string text) => new()
    {
        Text = text, Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4), LineHeight = 19,
    };
}
