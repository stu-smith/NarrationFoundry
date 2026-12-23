using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NarrationFoundry.App.Services;
using NarrationFoundry.Core.Engine;
using NarrationFoundry.Core.Model;

namespace NarrationFoundry.App.Views;

/// <summary>
/// Makes a voice from a description: Qwen's 1.7B VoiceDesign model speaks a line in it, which the user can play,
/// replace with another take, and keep. <see cref="Result"/> is the kept voice, its clip saved beside the project.
/// </summary>
public sealed class VoiceDesignWindow : Window
{
    private readonly EngineService _engine;
    private readonly AudioPlayer _player;
    private readonly string _modelSize;
    private readonly string _projectPath;
    private readonly Func<Task<bool>> _ensureSetUp;
    private readonly TextBox _name, _description, _line;
    private readonly Button _create, _play, _keep;
    private readonly TextBlock _status;
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "NarrationFoundry", "design");
    private string? _clip;
    private string? _clipDescription, _clipLine;
    private int _take = -1;
    private bool _busy;

    public ProjectVoice? Result { get; private set; }

    /// <param name="ensureSetUp">Offers the Qwen downloads designing needs; returns whether they are there.</param>
    public VoiceDesignWindow(EngineService engine, AudioPlayer player, string modelSize, string projectPath, Func<Task<bool>> ensureSetUp)
    {
        (_engine, _player, _modelSize, _projectPath, _ensureSetUp) = (engine, player, modelSize, projectPath, ensureSetUp);
        Title = "Design a voice";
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
        panel.Children.Add(Dim("Describe a voice and Qwen makes one to match. It speaks the line below once; every sample in the " +
                               "project is then cloned from that clip, so the voice stays the same throughout."));

        panel.Children.Add(Label("Name"));
        panel.Children.Add(_name = new TextBox { Text = "Narrator" });
        panel.Children.Add(Label("Description"));
        panel.Children.Add(_description = new TextBox
        {
            Text = "A warm, middle-aged British man with a low, calm voice, like a documentary narrator.",
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 54, VerticalContentAlignment = VerticalAlignment.Top,
            ToolTip = "Age, gender, accent, pitch, pace and character, in plain words",
        });
        panel.Children.Add(Label("Line it speaks"));
        panel.Children.Add(_line = new TextBox
        {
            Text = ProjectVoice.DefaultDesignLine, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 54,
            VerticalContentAlignment = VerticalAlignment.Top,
            ToolTip = "The voice is cloned from this clip, so a line in the style of your script works best",
        });

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        row.Children.Add(_create = new Button { Content = "Create voice", MinWidth = 110 });
        _create.Click += async (_, _) => await CreateAsync();
        row.Children.Add(_play = new Button { Content = "Play", MinWidth = 70, Margin = new Thickness(8, 0, 0, 0), IsEnabled = false });
        _play.Click += (_, _) => { if (_clip is not null) _player.Play(_clip); };
        panel.Children.Add(row);
        panel.Children.Add(_status = new TextBlock
        {
            Style = (Style)FindResource("DimText"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
            Text = "The first voice takes a minute or so while the model loads.",
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        buttons.Children.Add(_keep = new Button { Content = "Keep voice", MinWidth = 100, IsDefault = true, IsEnabled = false, Style = (Style)FindResource("AccentButton") });
        _keep.Click += (_, _) => Keep();
        buttons.Children.Add(new Button { Content = "Cancel", MinWidth = 88, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) });
        panel.Children.Add(buttons);
        Content = panel;
        Closing += (_, e) => e.Cancel = _busy; // the engine call can't be cancelled midway
    }

    private async Task CreateAsync()
    {
        string description = _description.Text.Trim(), line = _line.Text.Trim();
        if (description.Length == 0 || line.Length == 0)
        {
            _status.Text = "Give a description and a line to speak.";
            return;
        }
        _busy = true;
        _create.IsEnabled = _keep.IsEnabled = false;
        try
        {
            if (!await _ensureSetUp())
            {
                _status.Text = "Designing a voice needs the Qwen downloads.";
                return;
            }
            // The same description and line again: the next take (another voice). Anything changed: start over.
            _take = description == _clipDescription && line == _clipLine ? _take + 1 : 0;
            _status.Text = "Creating the voice…";
            Directory.CreateDirectory(_scratch);
            string output = Path.Combine(_scratch, $"{Guid.NewGuid():N}.wav");
            var result = await _engine.DesignVoiceAsync(description, line, output, _take, _modelSize);
            (_clip, _clipDescription, _clipLine) = (result.Output, description, line);
            _status.Text = $"Voice {_take + 1} ({result.Duration:0.0} s)." +
                           (result.Warnings.Count > 0 ? " " + string.Join(" ", result.Warnings) : "") +
                           " Create again for another voice from the same description.";
            _create.Content = "Try another";
            _player.Play(_clip);
        }
        catch (Exception e) when (e is EngineException or InvalidOperationException or IOException)
        {
            _status.Text = "Couldn't create the voice: " + e.Message;
        }
        finally
        {
            _busy = false;
            _create.IsEnabled = true;
            _play.IsEnabled = _keep.IsEnabled = _clip is not null;
        }
    }

    private void Keep()
    {
        if (_clip is null) return;
        string name = _name.Text.Trim() is { Length: > 0 } n ? n : "Designed voice";
        string clip = ProjectVoice.NewClipPath(_projectPath, name);
        Directory.CreateDirectory(Path.GetDirectoryName(clip)!);
        _player.Stop();
        File.Copy(_clip, clip, overwrite: true);
        Result = new ProjectVoice
        {
            Name = name, Kind = ProjectVoice.Designed, Description = _clipDescription, DesignTake = _take,
            Audio = ReferenceRecordings.Store(clip, _projectPath), Transcript = _clipLine,
        };
        DialogResult = true;
    }

    private TextBlock Label(string text) => new() { Text = text, Style = (Style)FindResource("LabelText") };

    private TextBlock Dim(string text) => new()
    {
        Text = text, Style = (Style)FindResource("DimText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4), LineHeight = 19,
    };
}
