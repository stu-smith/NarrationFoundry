using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NarrationFoundry.App.Services;
using NarrationFoundry.App.ViewModels;
using NarrationFoundry.Core;
using NarrationFoundry.Core.Engine;
using NarrationFoundry.Core.Model;
using WhiteLightRising.Foundry;
using WindowPlacement = NarrationFoundry.App.Services.WindowPlacement;

namespace NarrationFoundry.App.Views;

public partial class MainWindow : Window
{
    private static readonly (string Symbol, string Hint)[] PhonemeKeys =
    [
        ("ˈ", "primary stress (before the vowel)"), ("ˌ", "secondary stress"),
        ("A", "eɪ as in day"), ("I", "aɪ as in bite"), ("O", "oʊ as in go (US)"), ("Q", "əʊ as in go (UK)"),
        ("W", "aʊ as in now"), ("Y", "ɔɪ as in boy"), ("æ", "cat"), ("ɑ", "father"), ("ɔ", "thought"),
        ("ə", "about"), ("ɛ", "bed"), ("ɜ", "bird"), ("ɪ", "sit"), ("i", "see"), ("ʊ", "put"), ("u", "blue"),
        ("ʌ", "cup"), ("ŋ", "sing"), ("θ", "thin"), ("ð", "this"), ("ʃ", "she"), ("ʒ", "vision"),
        ("ʧ", "church"), ("ʤ", "judge"), ("ɹ", "red"), ("ɡ", "go"), ("T", "flap t, as in water (US)"), ("ᵊ", "weak schwa"),
    ];

    private readonly MainViewModel _vm;
    private readonly AppSettings _settings;
    private readonly EngineService _engine;
    private Sample? _editing;
    private bool _syncingEditor;

    /// <param name="engine">The window disposes of it when it closes.</param>
    public MainWindow(AppSettings settings, EngineService engine)
    {
        _settings = settings;
        _engine = engine;
        InitializeComponent();
        WindowFrame.Apply(this);
        _vm = new MainViewModel(this, _engine, _settings);
        DataContext = _vm;

        if (_settings.Window is { } bounds) SourceInitialized += (_, _) => WindowPlacement.Set(this, bounds);
        if (_settings.PitchViewHeight is > 0 and var pitch) PitchRow.Height = new GridLength(pitch);
        if (_settings.SamplesListHeight is > 0 and var samples) SamplesRow.Height = new GridLength(samples);
        if (_settings.LeftPaneWidth is > 0 and var left) LeftColumn.Width = new GridLength(left);
        if (_settings.RightPaneWidth is > 0 and var right) RightColumn.Width = new GridLength(right);

        BuildPhonemePalette();
        _vm.PropertyChanged += OnViewModelChanged;
        Designer.KeyDown += OnDesignerKeyDown;
        TextEditor.PreviewKeyDown += OnEditorKeyDown;
        AllowDrop = true;
        Drop += OnDrop;

        Loaded += (_, _) =>
        {
            FitPitchView();
            FitSamplesList();
        };
    }

    /// <summary>
    /// Opens the project given on the command line, or asks how to start. Call once the window is showing.
    /// The engine comes last, so that its offer to download never competes with the launch screen.
    /// </summary>
    public async Task StartAsync(string? path)
    {
        _vm.Start(path);
        SyncEditor();
        await _vm.StartEngineCommand.ExecuteAsync(null);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.SelectedSample):
            case nameof(MainViewModel.IsEditingText):
                SyncEditor();
                break;
        }
    }

    // ------------------------------------------------------------------ text editor

    /// <summary>Points the plain-text editor at the selected sample and keeps it in step with model changes (e.g. undo).</summary>
    private void SyncEditor()
    {
        if (_editing is not null) _editing.PropertyChanged -= OnEditingSampleChanged;
        _editing = _vm.SelectedSample;
        if (_editing is not null) _editing.PropertyChanged += OnEditingSampleChanged;
        SetEditorText(_editing?.Text ?? "");
        if (_vm.IsEditingText)
        {
            Dispatcher.BeginInvoke(() =>
            {
                TextEditor.Focus();
                TextEditor.CaretIndex = TextEditor.Text.Length;
            });
        }
        else if (IsLoaded)
        {
            Designer.Focus();
        }
    }

    private void OnEditingSampleChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Sample.Text) && _editing is not null && TextEditor.Text != _editing.Text) SetEditorText(_editing.Text);
    }

    private void SetEditorText(string text)
    {
        _syncingEditor = true;
        TextEditor.Text = text;
        _syncingEditor = false;
    }

    private void OnEditorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingEditor || _editing is null || _editing.Text == TextEditor.Text) return;
        var removed = _editing.ReplaceText(TextEditor.Text);
        if (removed.Count > 0) _vm.Status = $"{removed.Count} region(s) removed with the deleted text (Ctrl+Z outside the editor to undo)";
    }

    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _vm.IsEditingText = false;
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ designer keys

    private void OnDesignerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Delete or Key.Back && _vm.DeleteRegionCommand.CanExecute(null))
        {
            _vm.DeleteRegionCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _vm.IsEditingText == false && Keyboard.Modifiers == ModifierKeys.None && _vm.HasSelection)
        {
            _vm.AddRegionCommand.Execute(null);
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ phoneme palette

    private void BuildPhonemePalette()
    {
        foreach (var (symbol, hint) in PhonemeKeys)
        {
            var b = new Button
            {
                Content = symbol,
                ToolTip = hint,
                Style = (Style)FindResource("ChipButton"),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(0, 0, 4, 4),
                MinWidth = 26,
                FontFamily = (System.Windows.Media.FontFamily)FindResource("PhonemeFont"),
                FontSize = 12,
                Focusable = false,
            };
            b.Click += (_, _) => InsertPhoneme(symbol);
            PhonemePalette.Children.Add(b);
        }
    }

    private void InsertPhoneme(string symbol)
    {
        var box = PronunciationBox;
        int caret = box.IsKeyboardFocusWithin || box.SelectionStart > 0 ? box.SelectionStart : box.Text.Length;
        int length = box.IsKeyboardFocusWithin ? box.SelectionLength : 0;
        box.Text = box.Text.Remove(caret, length).Insert(caret, symbol);
        box.Focus();
        box.CaretIndex = caret + symbol.Length;
    }

    // ------------------------------------------------------------------ files and window

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files &&
            files[0].EndsWith(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase) && File.Exists(files[0]))
            _vm.OpenPath(files[0]);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_vm.ConfirmDiscard())
        {
            e.Cancel = true;
            return;
        }
        _settings.Window = WindowPlacement.Get(this) ?? _settings.Window;
        _settings.PitchViewHeight = PitchRow.ActualHeight;
        _settings.SamplesListHeight = SamplesRow.ActualHeight;
        _settings.LeftPaneWidth = LeftColumn.ActualWidth;
        _settings.RightPaneWidth = RightColumn.ActualWidth;
        _vm.Shutdown();
    }

    /// <summary>Shrinks a restored pitch view height that would squeeze the designer below its minimum (e.g. on a smaller screen).</summary>
    private void FitPitchView()
    {
        double room = CentreGrid.ActualHeight - CentreGrid.RowDefinitions[0].MinHeight - CentreGrid.RowDefinitions[1].ActualHeight;
        if (room > 0 && PitchRow.ActualHeight > room) PitchRow.Height = new GridLength(Math.Max(PitchRow.MinHeight, room));
    }

    /// <summary>Shrinks a restored samples list height that would squeeze the project settings below their minimum.</summary>
    private void FitSamplesList()
    {
        double room = LeftGrid.ActualHeight - LeftGrid.RowDefinitions[0].MinHeight - LeftGrid.RowDefinitions[1].ActualHeight;
        if (room > 0 && SamplesRow.ActualHeight > room) SamplesRow.Height = new GridLength(Math.Max(SamplesRow.MinHeight, room));
    }

    protected override async void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        await _engine.DisposeAsync();
    }
}
