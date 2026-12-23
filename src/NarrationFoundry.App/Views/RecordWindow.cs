using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using NarrationFoundry.App.Services;
using NarrationFoundry.Core.Engine;

namespace NarrationFoundry.App.Views;

/// <summary>
/// Records someone reading a sample's text: shows the text, a microphone picker with a level meter,
/// record/stop, and playback of the take before it is kept. Given the sample's synthesis settings, it
/// also plays the voice following the take, with sliders for how closely it follows the timing and the pitch. Space records or stops,
/// Enter keeps the take, Esc cancels. Saves to <see cref="Output"/> only when the take is kept.
/// </summary>
public sealed class RecordWindow : Window
{
    private static readonly string TempFolder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "NarrationFoundry");

    private readonly VoiceRecorder _recorder = new();
    private readonly MediaPlayer _player = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly string _take = System.IO.Path.Combine(TempFolder, $"take-{Guid.NewGuid():N}.wav");
    private readonly string _voiceStem = System.IO.Path.Combine(TempFolder, $"voice-{Guid.NewGuid():N}");
    private readonly SynthesisRequest? _voice;
    private readonly EngineService? _engine;

    private readonly ComboBox _devices = new() { MinWidth = 260 };
    private readonly Border _meter = new() { Height = 8, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    private readonly Border _meterTrack = new() { Height = 8, CornerRadius = new CornerRadius(4) };
    private readonly Button _record = new() { Width = 76, Height = 76, Padding = new Thickness(0) };
    private readonly Ellipse _recordDot = new() { Width = 26, Height = 26, Fill = Brushes.White };
    private readonly Rectangle _stopSquare = new() { Width = 22, Height = 22, RadiusX = 4, RadiusY = 4, Fill = Brushes.White, Visibility = Visibility.Collapsed };
    private readonly TextBlock _clock = new() { Text = "0:00.0", FontSize = 26, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 4, 0, 0), MinHeight = 36 };
    private readonly Button _play = new();
    private readonly TextBlock _playLabel = new() { Text = "Play take", Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _use = new() { Content = "Use recording", MinWidth = 120, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _playVoice = new();
    private readonly TextBlock _playVoiceLabel = new() { Text = "Play voice", Margin = new Thickness(8, 0, 0, 0) };
    private readonly Slider _timing = StrengthSlider();
    private readonly Slider _pitch = StrengthSlider();

    private volatile float _peak;
    private float _shownLevel;
    private float _takePeak;
    private bool _hasTake, _rendering, _closed;
    private TextBlock? _playingLabel; // the label of the button whose audio is playing
    private int _takeNumber;
    private (int Take, double Timing, double Pitch, string File)? _rendered; // the last voice render, reused while nothing changes

    /// <summary>Where the take is saved when the user keeps it.</summary>
    public string Output { get; }

    /// <summary>Length of the kept take.</summary>
    public double Seconds { get; private set; }

    /// <summary>How closely the voice should follow the take's timing (0..1), as last set on the slider.</summary>
    public double ReferenceTiming => _timing.Value;

    /// <summary>How closely the voice should follow the take's pitch (0..1), as last set on the slider.</summary>
    public double ReferencePitch => _pitch.Value;

    /// <param name="standalone">Opened on its own (by a coding agent through the MCP server) rather than from the app.</param>
    /// <param name="voice">The sample's synthesis settings; with <paramref name="engine"/>, enables playing the voice following the take.</param>
    /// <param name="intro">What to tell the reader, instead of explaining that the voice follows the reading.</param>
    public RecordWindow(string text, string? title, string output, bool standalone = false,
                        SynthesisRequest? voice = null, EngineService? engine = null, string? intro = null)
    {
        Output = output;
        if (voice is not null && engine is not null) (_voice, _engine) = (voice, engine);
        Title = "Record a reading — Narration Foundry";
        Width = 680;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = standalone;
        Topmost = standalone; // started from a coding agent: make sure the user sees it
        WindowStartupLocation = standalone ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        FontFamily = (FontFamily)FindResource("UiFont");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "PanelBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        TitleBar.Apply(this);

        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        panel.Children.Add(new TextBlock { Text = "Record a reading", Style = (Style)FindResource("TitleText") });
        panel.Children.Add(Dim((title is null ? "" : $"“{title}”. ") +
                               (intro ?? "Read the text aloud the way you'd like it to sound: the voice will follow your timing and intonation."), 0, 6));

        // The text to read.
        var script = new TextBlock { Text = text, FontSize = 22, TextWrapping = TextWrapping.Wrap, LineHeight = 33 };
        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20, 16, 20, 16),
            Margin = new Thickness(0, 14, 0, 0),
            BorderThickness = new Thickness(1),
            Child = new ScrollViewer { Content = script, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        card.SetResourceReference(Border.BackgroundProperty, "BgBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        panel.Children.Add(card);

        // Microphone and level.
        var mic = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        var micLabel = new TextBlock { Text = "Microphone", VerticalAlignment = VerticalAlignment.Center, Width = 90 };
        mic.Children.Add(micLabel);
        _devices.DisplayMemberPath = nameof(Microphone.Name);
        mic.Children.Add(_devices);
        panel.Children.Add(mic);
        _meterTrack.SetResourceReference(Border.BackgroundProperty, "ControlBrush");
        var meter = new Grid { Margin = new Thickness(90, 8, 0, 0) };
        meter.Children.Add(_meterTrack);
        meter.Children.Add(_meter);
        panel.Children.Add(meter);

        // Record / stop.
        var face = new Grid { Width = 64, Height = 64 };
        var circle = new Ellipse();
        circle.SetResourceReference(Shape.FillProperty, "DangerBrush");
        face.Children.Add(circle);
        face.Children.Add(_recordDot);
        face.Children.Add(_stopSquare);
        _record.Content = face;
        _record.Style = (Style)FindResource("SubtleButton");
        _record.HorizontalAlignment = HorizontalAlignment.Center;
        _record.Margin = new Thickness(0, 18, 0, 0);
        _record.ToolTip = "Record or stop (Space)";
        _record.Click += (_, _) => ToggleRecording();
        panel.Children.Add(_record);
        panel.Children.Add(_clock);
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
        panel.Children.Add(_status);

        // The voice following the take, as closely as chosen.
        if (_voice is not null)
        {
            var voiceRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
            _playVoice.VerticalAlignment = VerticalAlignment.Center;
            _playVoice.Style = (Style)FindResource("SubtleButton");
            _playVoice.Margin = new Thickness(-8, 0, 0, 0);
            _playVoice.MinWidth = 120;
            _playVoice.HorizontalContentAlignment = HorizontalAlignment.Left;
            _playVoice.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Glyph("\uE768"), _playVoiceLabel } };
            _playVoice.ToolTip = "Play the voice following this take, as it will sound in the project";
            _playVoice.Click += (_, _) => TogglePlayVoice();
            _playVoice.IsEnabled = false;
            voiceRow.Children.Add(_playVoice);
            var sliders = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
            sliders.Children.Add(StrengthRow("Follow timing", _timing, _voice.ReferenceTiming,
                "How closely the voice follows your timing: 0% keeps its own rhythm, 100% copies the length of every sound and pause"));
            sliders.Children.Add(StrengthRow("Follow pitch", _pitch, _voice.ReferencePitch,
                "How closely the voice follows your intonation: 0% keeps its own melody, 100% copies yours"));
            voiceRow.Children.Add(sliders);
            panel.Children.Add(voiceRow);
        }

        // Take controls.
        var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
        _play.Style = (Style)FindResource("SubtleButton");
        _play.Margin = new Thickness(-8, 0, 0, 0);
        _play.MinWidth = 120;
        _play.HorizontalContentAlignment = HorizontalAlignment.Left;
        _play.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Glyph("\uE768"), _playLabel } };
        _play.Click += (_, _) => TogglePlayTake();
        _play.IsEnabled = false;
        DockPanel.SetDock(_play, Dock.Left);
        row.Children.Add(_play);
        _use.Style = (Style)FindResource("AccentButton");
        _use.IsEnabled = false;
        _use.Click += (_, _) => Keep();
        DockPanel.SetDock(_use, Dock.Right);
        row.Children.Add(_use);
        var cancel = new Button { Content = "Cancel", MinWidth = 88, IsCancel = true };
        DockPanel.SetDock(cancel, Dock.Right);
        row.Children.Add(cancel);
        panel.Children.Add(row);
        Content = panel;

        _recorder.Level += level => _peak = Math.Max(_peak, level);
        _recorder.Failed += e => Dispatcher.BeginInvoke(() => OnFailed(e));
        _player.MediaEnded += (_, _) => StopPlayback();
        _tick.Tick += (_, _) => OnTick();
        _devices.SelectionChanged += (_, _) => OpenDevice();
        PreviewKeyDown += OnKey;
        Loaded += (_, _) =>
        {
            LoadDevices();
            WarmUpEngine();
        };
        Closed += (_, _) => CleanUp();
    }

    private static Slider StrengthSlider() => new()
    {
        Minimum = 0, Maximum = 1, TickFrequency = 0.05, IsSnapToTickEnabled = true, SmallChange = 0.05, LargeChange = 0.25,
        Width = 180, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0), Focusable = false,
    };

    /// <summary>A labelled slider with its value as a percentage, starting at <paramref name="start"/>.</summary>
    private static StackPanel StrengthRow(string label, Slider slider, double start, string tip)
    {
        var value = new TextBlock { Width = 40, VerticalAlignment = VerticalAlignment.Center };
        slider.ToolTip = tip;
        slider.Value = Math.Clamp(start, 0, 1);
        slider.ValueChanged += (_, _) => value.Text = $"{slider.Value:0%}";
        value.Text = $"{slider.Value:0%}";
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2),
            Children = { new TextBlock { Text = label, Width = 95, VerticalAlignment = VerticalAlignment.Center }, slider, value },
        };
    }

    private TextBlock Dim(string text, double top, double bottom)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, bottom) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
        return t;
    }

    private TextBlock Glyph(string glyph) => new() { Text = glyph, Style = (Style)FindResource("Icon") };

    private void SetStatus(string text, bool warning = false)
    {
        _status.Text = text;
        _status.SetResourceReference(TextBlock.ForegroundProperty, warning ? "WarningBrush" : "TextDimBrush");
    }

    // ------------------------------------------------------------------ microphone

    private void LoadDevices()
    {
        try
        {
            var devices = VoiceRecorder.Devices();
            if (devices.Count == 0)
            {
                _record.IsEnabled = false;
                SetStatus("No microphone found. Connect one, then open the recorder again.", warning: true);
                return;
            }
            _devices.ItemsSource = devices;
            string? id = VoiceRecorder.DefaultDeviceId();
            _devices.SelectedItem = devices.FirstOrDefault(d => d.Id == id) ?? devices[0]; // opens it
            _tick.Start();
            _record.Focus();
        }
        catch (COMException e)
        {
            _record.IsEnabled = false;
            SetStatus("Windows audio is not available: " + e.Message, warning: true);
        }
    }

    private void OpenDevice()
    {
        if (_devices.SelectedItem is not Microphone d || _recorder.IsRecording) return;
        try
        {
            _recorder.Open(d.Id);
            _record.IsEnabled = true;
            SetStatus(_hasTake ? TakeSummary() : "Press Record (or Space) and read the text. Watch the meter: speak loud enough to fill most of it.");
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or ArgumentException)
        {
            _record.IsEnabled = false;
            SetStatus($"Couldn't use this microphone ({e.Message}). If apps aren't allowed to use the microphone, " +
                      "turn it on in Windows Settings › Privacy & security › Microphone.", warning: true);
        }
    }

    private void OnFailed(Exception? e)
    {
        if (_recorder.IsRecording) StopRecording();
        _record.IsEnabled = false;
        SetStatus("The microphone stopped" + (e is null ? "." : $": {e.Message}") + " Choose it again, or another one.", warning: true);
    }

    private void OnTick()
    {
        float peak = _peak;
        _peak = 0;
        if (_recorder.IsRecording) _takePeak = Math.Max(_takePeak, peak);
        _shownLevel = Math.Max(peak, _shownLevel * 0.85f);
        double width = _meterTrack.ActualWidth * Math.Min(1, Math.Sqrt(_shownLevel)); // sqrt: quiet speech still shows
        _meter.Width = Math.Max(0, width);
        _meter.SetResourceReference(Border.BackgroundProperty, _shownLevel > 0.97f ? "DangerBrush" : _shownLevel > 0.7f ? "WarningBrush" : "SuccessBrush");
        if (_recorder.IsRecording) _clock.Text = Clock(_recorder.Recorded.TotalSeconds);
    }

    private static string Clock(double s) => $"{(int)s / 60}:{s % 60:00.0}";

    // ------------------------------------------------------------------ recording and playback

    private void ToggleRecording()
    {
        if (_recorder.IsRecording) StopRecording();
        else StartRecording();
    }

    private void StartRecording()
    {
        if (!_record.IsEnabled) return;
        if (_rendering)
        {
            SetStatus("The voice is still rendering from this take; record again when it has finished.");
            return;
        }
        StopPlayback();
        _player.Close(); // release the previous take
        try
        {
            _recorder.BeginRecording(_take);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStatus("Couldn't start recording: " + e.Message, warning: true);
            return;
        }
        _takePeak = 0;
        _recordDot.Visibility = Visibility.Collapsed;
        _stopSquare.Visibility = Visibility.Visible;
        _devices.IsEnabled = _play.IsEnabled = _playVoice.IsEnabled = _use.IsEnabled = false;
        SetStatus("Recording… press Stop (or Space) when you've finished.");
    }

    private void StopRecording()
    {
        Seconds = _recorder.Recorded.TotalSeconds;
        _recorder.EndRecording();
        _recordDot.Visibility = Visibility.Visible;
        _stopSquare.Visibility = Visibility.Collapsed;
        _devices.IsEnabled = true;
        _clock.Text = Clock(Seconds);
        _hasTake = Seconds >= 0.3;
        _takeNumber++;
        _play.IsEnabled = _playVoice.IsEnabled = _use.IsEnabled = _hasTake;
        if (!_hasTake) SetStatus("That was too short to use. Press Record to try again.", warning: true);
        else if (_takePeak < 0.02) SetStatus("This take is almost silent. Check the microphone isn't muted, then record again.", warning: true);
        else SetStatus(TakeSummary());
        if (_hasTake) _use.Focus();
    }

    private string TakeSummary() => _voice is null
        ? $"Take: {Seconds:0.0} s. Play it back, record again, or use it (Enter)."
        : $"Take: {Seconds:0.0} s. Play it back or hear the voice follow it, record again, or use it (Enter).";

    private void TogglePlayTake()
    {
        if (_playingLabel == _playLabel) StopPlayback();
        else if (_hasTake && File.Exists(_take)) Play(_take, _playLabel);
    }

    private void Play(string file, TextBlock label)
    {
        StopPlayback();
        _player.Open(new Uri(file));
        _player.Play();
        _playingLabel = label;
        label.Text = "Stop";
    }

    private void StopPlayback()
    {
        if (_playingLabel is null) return;
        _player.Stop();
        _playingLabel = null;
        _playLabel.Text = "Play take";
        _playVoiceLabel.Text = "Play voice";
    }

    // ------------------------------------------------------------------ the voice following the take

    /// <summary>Starts the speech engine while the user records, so the first "Play voice" is quick.</summary>
    private async void WarmUpEngine()
    {
        if (_engine is null || _engine.State == EngineState.Ready || !_engine.Runtime.IsSetUp) return; // setup is offered on "Play voice"
        try
        {
            await _engine.GetAsync();
        }
        catch (Exception e) when (IsEngineFailure(e))
        {
            // Reported if the user asks for the voice.
        }
    }

    /// <summary>Downloads or updates what the engine is missing, after asking; returns whether it is now set up.</summary>
    private async Task<bool> SetUpEngineAsync()
    {
        SetStatus("Checking what the speech engine needs to download…");
        var plan = await Task.Run(() => _engine!.Runtime.PlanAsync());
        if (_closed) return false;
        if (!plan.IsComplete) SetStatus("Setting up the speech engine…");
        bool ready = await SetupWindow.RunAsync(this, _engine!, plan);
        if (ready && !_closed) SetStatus("Starting the speech engine, then rendering the voice following your take…");
        return ready;
    }

    private static bool IsEngineFailure(Exception e) =>
        e is EngineException or InvalidOperationException or IOException or System.Net.Http.HttpRequestException;

    /// <summary>Renders the sample following the current take as the sliders say (unless already rendered), then plays it.</summary>
    private async void TogglePlayVoice()
    {
        if (_playingLabel == _playVoiceLabel)
        {
            StopPlayback();
            return;
        }
        if (_voice is null || _engine is null || !_hasTake || _rendering || _recorder.IsRecording) return;
        double timing = _timing.Value, pitch = _pitch.Value;
        int take = _takeNumber;
        if (_rendered is { } done && done.Take == take && done.Timing == timing && done.Pitch == pitch && File.Exists(done.File))
        {
            Play(done.File, _playVoiceLabel);
            return;
        }

        StopPlayback();
        _rendering = true;
        _playVoice.IsEnabled = false;
        _playVoiceLabel.Text = "Rendering…";
        SetStatus(_engine.State == EngineState.Ready
            ? "Rendering the voice following your take…"
            : "Starting the speech engine, then rendering the voice following your take…");
        var request = new SynthesisRequest
        {
            Text = _voice.Text, Regions = _voice.Regions, Voice = _voice.Voice, Speed = _voice.Speed, Pitch = _voice.Pitch,
            PitchRange = _voice.PitchRange, Lexicon = _voice.Lexicon, Take = _voice.Take, Respellings = _voice.Respellings,
            ModelSize = _voice.ModelSize, Device = _voice.Device,
            ReferenceAudio = _take, ReferenceTiming = timing, ReferencePitch = pitch,
            Output = $"{_voiceStem}-{take}-{timing * 100:0}-{pitch * 100:0}.wav",
        };
        SynthesisResult result;
        try
        {
            if (!_engine.Runtime.IsSetUp && !await SetUpEngineAsync())
            {
                if (!_closed) SetStatus("The voice needs the speech engine, which isn't set up. Press Play voice to set it up.", warning: true);
                return;
            }
            result = await _engine.SynthesizeAsync(request);
        }
        catch (Exception e) when (IsEngineFailure(e))
        {
            if (!_closed) SetStatus("Couldn't render the voice: " + e.Message, warning: true);
            return;
        }
        finally
        {
            _rendering = false;
            if (!_closed)
            {
                _playVoiceLabel.Text = "Play voice";
                _playVoice.IsEnabled = _hasTake && !_recorder.IsRecording;
            }
        }
        if (_closed) return;
        _rendered = (take, timing, pitch, result.Output);
        string following = $"timing {timing:0%}, pitch {pitch:0%}";
        SetStatus(result.Warnings.Count > 0
            ? $"The voice ({following}): {result.Duration:0.0} s, with a warning: {result.Warnings[0]}"
            : $"The voice following your take ({following}): {result.Duration:0.0} s. Move the sliders and play it again to compare.");
        Play(result.Output, _playVoiceLabel);
    }

    private void Keep()
    {
        if (!_hasTake || _recorder.IsRecording) return;
        StopPlayback();
        _player.Close();
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Output))!);
            File.Copy(_take, Output, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SetStatus("Couldn't save the recording: " + e.Message, warning: true);
            return;
        }
        DialogResult = true;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && !_devices.IsDropDownOpen)
        {
            ToggleRecording();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _use.IsEnabled)
        {
            Keep();
            e.Handled = true;
        }
    }

    private void CleanUp()
    {
        _closed = true;
        _tick.Stop();
        _recorder.Dispose();
        _player.Close();
        try
        {
            if (File.Exists(_take)) File.Delete(_take);
            foreach (string voice in Directory.EnumerateFiles(TempFolder, System.IO.Path.GetFileName(_voiceStem) + "-*.wav"))
                File.Delete(voice);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
