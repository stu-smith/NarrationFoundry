using System.IO;
using System.Windows;
using System.Windows.Threading;
using NarrationFoundry.App.Services;
using NarrationFoundry.App.Views;
using NarrationFoundry.Core;
using NarrationFoundry.Core.Engine;
using WhiteLightRising.Foundry;

namespace NarrationFoundry.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is [RecordingRequest.Switch, var request, ..])
        {
            DispatcherUnhandledException += OnUnhandled;
            LoadSettings();
            RunRecorder(request);
            return;
        }

        MainWindow window = null!;
        var engine = new EngineService(new RuntimeManager()) { InstallOnDemand = false };
        try
        {
            var settings = LoadSettings();
            await FoundryStartup.RunAsync(FoundryApp.Narration, typeof(App).Assembly.GetName().Version!.ToString(3),
            [
                new StartupStep("Checking the speech engine…", _ => StartEngineIfSetUp(engine)),
                new StartupStep("Opening the editor…", () => window = new MainWindow(settings, engine), 3),
            ]);
            MainWindow = window;
            window.Show();
            window.Activate();
        }
        catch (Exception ex)
        {
            // Without a window there is nothing to carry on with, and the process would stay, unseen.
            MessageBox.Show($"Narration Foundry could not start.\n\n{ex.Message}", "Narration Foundry", MessageBoxButton.OK, MessageBoxImage.Error);
            await engine.DisposeAsync();
            Shutdown(1);
            return;
        }

        DispatcherUnhandledException += OnUnhandled;
        await window.StartAsync(e.Args.FirstOrDefault());
    }

    /// <summary>Reads the settings and puts the theme in place, which every window needs first.</summary>
    private AppSettings LoadSettings()
    {
        var settings = AppSettings.Load();
        FoundryTheme.Initialize(FoundryApp.Narration, settings.Theme, dark => Themes(dark ? "Dark" : "Light"));
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = Themes("Theme") });
        return settings;
    }

    private static Uri Themes(string name) => new($"pack://application:,,,/Themes/{name}.xaml");

    /// <summary>
    /// Gives the engine a head start, without waiting for it: loading the model takes a while, and the toolbar
    /// shows how it is getting on. An engine that is not set up is left for the main window, which asks first.
    /// </summary>
    private static async Task StartEngineIfSetUp(EngineService engine)
    {
        if (!await Task.Run(() => engine.Runtime.IsSetUp)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await engine.GetAsync();
            }
            catch (Exception)
            {
                // The engine's state and log say what went wrong, and the main window tries again.
            }
        });
    }

    /// <summary>
    /// Recorder-only mode, used by the MCP server's record_reading tool: shows just the recorder for
    /// the request's text, writes the outcome next to the request and exits (0 saved, 2 cancelled, 1 error).
    /// When the request carries the sample's voice settings, the recorder runs its own speech engine to
    /// play the voice following a take.
    /// </summary>
    private void RunRecorder(string requestPath)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var result = new RecordingResult();
        EngineService? engine = null;
        try
        {
            var req = RecordingRequest.Load(requestPath);
            if (req.Voice is not null) engine = new EngineService(new RuntimeManager()) { InstallOnDemand = false };
            var window = new RecordWindow(req.Text, req.Title, req.Output, standalone: true, req.Voice, engine);
            MainWindow = window;
            if (window.ShowDialog() == true)
                result = new RecordingResult
                {
                    Outcome = "saved", Output = window.Output, Seconds = Math.Round(window.Seconds, 2),
                    ReferenceTiming = req.Voice is null ? null : Math.Round(window.ReferenceTiming, 2),
                    ReferencePitch = req.Voice is null ? null : Math.Round(window.ReferencePitch, 2),
                };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            result = new RecordingResult { Outcome = "error", Error = ex.Message };
        }
        finally
        {
            // Off the UI thread: the engine's shutdown must not wait on this dispatcher.
            if (engine is not null) Task.Run(() => engine.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(5));
        }
        try
        {
            result.Save(RecordingRequest.ResultPath(requestPath));
        }
        catch (IOException)
        {
        }
        Shutdown(result.Outcome switch { "saved" => 0, "cancelled" => 2, _ => 1 });
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageDialog.ShowError(MainWindow, "Something went wrong", e.Exception.Message);
        e.Handled = true;
    }
}
