using System.IO;
using System.Windows;
using System.Windows.Threading;
using NarrationFoundry.App.Services;
using NarrationFoundry.App.Views;
using NarrationFoundry.Core;
using NarrationFoundry.Core.Engine;

namespace NarrationFoundry.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        var settings = AppSettings.Load();
        ThemeManager.Apply(settings.Theme);
        if (e.Args is [RecordingRequest.Switch, var request, ..])
        {
            RunRecorder(request);
            return;
        }
        var window = new MainWindow(settings, e.Args.FirstOrDefault());
        MainWindow = window;
        window.Show();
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
        Dialog.ShowError(MainWindow, "Something went wrong", e.Exception.Message);
        e.Handled = true;
    }
}
