using CommunityToolkit.Mvvm.ComponentModel;
using NarrationFoundry.Core.Model;

namespace NarrationFoundry.Core.Engine;

public enum EngineState { Stopped, Installing, Starting, Ready, Failed }

/// <summary>
/// Owns the engines for a process: installs the runtime if needed, starts each worker on first use
/// and restarts it if it dies. Kokoro is the main engine, whose state the UI shows; the Qwen worker
/// is started lazily, the first time a Qwen voice is rendered. Observable so the UI can show the state and log.
/// </summary>
public sealed partial class EngineService(RuntimeManager runtime) : ObservableObject, IAsyncDisposable
{
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private readonly SemaphoreSlim _qwenLock = new(1, 1);
    private EngineClient? _client;
    private EngineClient? _qwen;
    private string? _qwenSize;
    private readonly List<string> _log = [];

    public RuntimeManager Runtime { get; } = runtime;

    /// <summary>
    /// Whether <see cref="GetAsync"/> may download the runtime and model itself. The app turns this off
    /// and asks the user first (see <see cref="RuntimeManager.PlanAsync"/>); the MCP server leaves it on.
    /// </summary>
    public bool InstallOnDemand { get; init; } = true;

    /// <summary>Appends to the engine log, e.g. from a setup run outside <see cref="GetAsync"/>.</summary>
    public IProgress<string> Log => new Progress(this);

    [ObservableProperty] public partial EngineState State { get; private set; }
    [ObservableProperty] public partial string StatusText { get; private set; } = "Engine not started";

    /// <summary>Raised for every log line (from any thread).</summary>
    public event Action<string>? LogLine;

    public IReadOnlyList<string> LogLines
    {
        get { lock (_log) return _log.ToList(); }
    }

    /// <summary>The Kokoro worker's hello, once it has started.</summary>
    public EngineInfo? Info => _client?.Info;

    /// <summary>The Qwen worker's hello, once it has started.</summary>
    public EngineInfo? QwenInfo => _qwen?.Info;

    /// <summary>A Qwen worker of this size is running, so a render need not wait for the model to load.</summary>
    public bool IsQwenRunning(string size) => _qwen is { HasExited: false } && _qwenSize == SpeechEngines.NormalizeQwenModelSize(size);

    /// <summary>Renders a request on the engine that speaks its voice, starting that engine if necessary.</summary>
    public async Task<SynthesisResult> SynthesizeAsync(SynthesisRequest request, CancellationToken ct = default)
    {
        var client = request.Engine == SpeechEngines.Qwen
            ? await GetQwenAsync(request.ModelSize, request.QwenModels, ct)
            : await GetAsync(ct);
        var result = await client.SynthesizeAsync(request, ct);
        result.Warnings.InsertRange(0, request.Notes);
        return result;
    }

    /// <summary>
    /// Speaks <paramref name="text"/> in a new voice made from <paramref name="description"/> (Qwen's 1.7B
    /// VoiceDesign model) and writes it to <paramref name="output"/>: the clip a designed voice is cloned from.
    /// Another <paramref name="take"/> gives another voice for the same description.
    /// </summary>
    public async Task<DesignResult> DesignVoiceAsync(string description, string text, string output, int take, string? modelSize,
                                                     CancellationToken ct = default)
    {
        if (!SpeechEngines.LargeQwenEnabled)
            throw new InvalidOperationException("Designing a voice needs the Qwen 1.7B model, which is not enabled on this machine (Settings).");
        var client = await GetQwenAsync(modelSize, QwenModels.VoiceDesign, ct);
        return await client.DesignVoiceAsync(description, text, output, take, ct);
    }

    /// <summary>
    /// Dictionary pronunciation of plain text, from Kokoro (the only engine with phonemes). A voice of
    /// another engine is looked up with the default Kokoro voice.
    /// </summary>
    public async Task<PhonemizeResult> PhonemizeAsync(string text, string voice, IDictionary<string, string>? lexicon = null,
                                                      CancellationToken ct = default)
    {
        var client = await GetAsync(ct);
        return await client.PhonemizeAsync(text, SpeechEngines.For(voice) == SpeechEngines.Kokoro ? voice : Voices.Default, lexicon, ct);
    }

    /// <summary>Returns the ready Kokoro engine, installing and starting it if necessary.</summary>
    public async Task<EngineClient> GetAsync(CancellationToken ct = default)
    {
        if (_client is { HasExited: false }) return _client;
        await _startLock.WaitAsync(ct);
        try
        {
            if (_client is { HasExited: false }) return _client;
            if (_client is not null) await _client.DisposeAsync();
            _client = null;
            if (!InstallOnDemand && !Runtime.IsSetUp)
            {
                SetState(EngineState.Stopped, "Speech engine not set up (click to download)");
                throw new InvalidOperationException("The speech engine is not set up yet. Click the engine status to download it.");
            }
            try
            {
                if (!Runtime.IsInstalled)
                {
                    SetState(EngineState.Installing, "Setting up the speech engine (first run)...");
                    await Runtime.EnsureInstalledAsync(new Progress(this), ct);
                }
                SetState(EngineState.Starting, "Loading the speech model...");
                _client = await EngineClient.StartAsync(Runtime, log: AddLog, ct: ct);
                Voices.Update(_client.Info!);
                SpeechEngines.UpdateCapabilities(_client.Info!);
                _client.Exited += () => SetState(EngineState.Stopped, "Engine stopped; it restarts on next use");
                SetState(EngineState.Ready, "Engine ready");
                return _client;
            }
            catch (OperationCanceledException)
            {
                SetState(EngineState.Stopped, "Engine start cancelled");
                throw;
            }
            catch (Exception e)
            {
                AddLog("ERROR: " + e.Message);
                SetState(EngineState.Failed, "Engine failed: " + e.Message);
                throw;
            }
        }
        finally
        {
            _startLock.Release();
        }
    }

    /// <summary>
    /// Returns a ready Qwen engine running the given model size, starting it (or restarting it at another
    /// size) if necessary. It does not install anything: the Qwen runtime is set up from the app.
    /// </summary>
    /// <param name="models">The models the caller needs set up (the worker loads each on first use).</param>
    public async Task<EngineClient> GetQwenAsync(string? modelSize, QwenModels models = QwenModels.CustomVoice, CancellationToken ct = default)
    {
        string size = SpeechEngines.NormalizeQwenModelSize(modelSize);
        if (!Runtime.IsQwenSetUp(size, models)) throw new QwenNotSetUpException(size, await DownloadSizeAsync(size, models, ct));
        if (_qwen is { HasExited: false } && _qwenSize == size) return _qwen;
        await _qwenLock.WaitAsync(ct);
        try
        {
            if (_qwen is { HasExited: false } && _qwenSize == size) return _qwen;
            if (_qwen is not null) await _qwen.DisposeAsync(); // exited, or the other size: one Qwen model in memory at a time
            _qwen = null;
            string device = SpeechEngines.QwenDevice;
            AddLog($"Loading Qwen3-TTS {size.ToUpperInvariant()} on {device}...");
            string status = StatusText, loading = $"Loading Qwen3-TTS {size.ToUpperInvariant()}...";
            StatusText = loading;
            try
            {
                _qwen = await EngineClient.StartAsync(Runtime, SpeechEngines.Qwen, size, device, AddLog, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                AddLog("ERROR: Qwen engine: " + e.Message);
                throw;
            }
            finally
            {
                if (StatusText == loading) StatusText = status; // unless Kokoro's state has moved on meanwhile
            }
            _qwenSize = size;
            _qwen.Exited += () => AddLog("Qwen engine stopped; it restarts on next use");
            Voices.Update(_qwen.Info!);
            SpeechEngines.UpdateCapabilities(_qwen.Info!);
            AddLog("Qwen engine ready");
            return _qwen;
        }
        finally
        {
            _qwenLock.Release();
        }
    }

    /// <summary>What setting up the Qwen engine at this size would download, or null if that cannot be found (e.g. offline).</summary>
    private async Task<long?> DownloadSizeAsync(string size, QwenModels models, CancellationToken ct)
    {
        try
        {
            var plan = await Runtime.PlanQwenAsync(size, models, ct);
            return plan.HasUnknownSizes ? null : plan.TotalBytes;
        }
        catch (Exception e) when (e is IOException or HttpRequestException or InvalidOperationException)
        {
            return null;
        }
    }

    private void SetState(EngineState state, string text)
    {
        State = state;
        StatusText = text;
        AddLog(text);
    }

    /// <summary>Log lines are also appended here, for diagnosing first-run problems.</summary>
    public string LogFile => Path.Combine(Runtime.Root, "engine.log");

    private void AddLog(string line)
    {
        lock (_log)
        {
            _log.Add(line);
            if (_log.Count > 2000) _log.RemoveRange(0, 500);
            try
            {
                Directory.CreateDirectory(Runtime.Root);
                File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Environment.ProcessId}] {line}{Environment.NewLine}");
            }
            catch (IOException)
            {
            }
        }
        LogLine?.Invoke(line);
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is not null) await _client.DisposeAsync();
        if (_qwen is not null) await _qwen.DisposeAsync();
        _client = null;
        _qwen = null;
    }

    private sealed class Progress(EngineService owner) : IProgress<string>
    {
        public void Report(string value) => owner.AddLog(value);
    }
}

/// <summary>A Qwen voice was rendered before the Qwen engine (at that model size) was set up.</summary>
public sealed class QwenNotSetUpException(string modelSize, long? downloadBytes) : InvalidOperationException(
    $"The Qwen speech engine ({modelSize.ToUpperInvariant()}) is not set up yet: it needs " +
    (downloadBytes is { } b ? $"about {b / 1e9:0.0} GB" : "several GB") +
    " of downloads. Set it up in the Narration Foundry app by choosing a Qwen voice there, or use a Kokoro voice.")
{
    public string ModelSize { get; } = modelSize;
    public long? DownloadBytes { get; } = downloadBytes;
}
