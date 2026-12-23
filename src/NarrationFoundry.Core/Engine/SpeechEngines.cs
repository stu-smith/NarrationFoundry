namespace NarrationFoundry.Core.Engine;

/// <summary>The speech engines (worker backends), and which one speaks a voice.</summary>
public static class SpeechEngines
{
    /// <summary>Kokoro-82M: precise, phoneme-level control. Its voice ids have no prefix.</summary>
    public const string Kokoro = "kokoro";

    /// <summary>Qwen3-TTS: more natural, less control. Its voice ids start with <see cref="QwenPrefix"/>.</summary>
    public const string Qwen = "qwen";

    public const string QwenPrefix = "qwen:";

    public static IReadOnlyList<string> QwenModelSizes { get; } = ["0.6b", "1.7b"];
    public const string DefaultQwenModelSize = "0.6b";

    /// <summary>The engine that speaks a voice, from its id's prefix (qwen:ryan, qwen-design:..., qwen-clone:...).</summary>
    public static string For(string? voice) =>
        voice is not null && voice.StartsWith(Qwen, StringComparison.Ordinal) && voice.AsSpan(Qwen.Length).IndexOf(':') >= 0
            ? Qwen : Kokoro;

    public static string DisplayName(string engine) => engine switch
    {
        Kokoro => "Kokoro",
        Qwen => "Qwen",
        _ => engine,
    };

    /// <summary>The 1.7B Qwen model may be used on this machine (see <see cref="RuntimeManager.IsLargeQwenEnabled"/>).</summary>
    public static bool LargeQwenEnabled => LargeQwenOverride ?? new RuntimeManager().IsLargeQwenEnabled;

    /// <summary>For tests: overrides <see cref="LargeQwenEnabled"/> when set.</summary>
    internal static bool? LargeQwenOverride { get; set; }

    public static string NormalizeQwenModelSize(string? size)
    {
        string s = (size ?? DefaultQwenModelSize).Trim().ToLowerInvariant();
        return QwenModelSizes.Contains(s) ? s : DefaultQwenModelSize;
    }

    /// <summary>
    /// The device a Qwen worker runs on: cuda when an NVIDIA driver is installed, otherwise cpu
    /// (NARRATION_FOUNDRY_QWEN_DEVICE overrides it). Chosen here rather than by the worker because a
    /// seeded Qwen render is only reproducible on the same kind of device, so it is part of the content key.
    /// </summary>
    public static string QwenDevice => _qwenDevice.Value;

    private static readonly Lazy<string> _qwenDevice = new(() =>
        Environment.GetEnvironmentVariable("NARRATION_FOUNDRY_QWEN_DEVICE") is { Length: > 0 } device ? device.Trim().ToLowerInvariant()
        : HasNvidiaGpu() ? "cuda" : "cpu");

    /// <summary>cpu or cuda: the kind of device (cuda:1 is still cuda).</summary>
    public static string DeviceClass(string device) => device.StartsWith("cuda", StringComparison.Ordinal) ? "cuda" : device;

    /// <summary>nvidia-smi ships with the NVIDIA driver, so its presence means an NVIDIA GPU can run CUDA.</summary>
    private static bool HasNvidiaGpu() =>
        OperatingSystem.IsWindows() && File.Exists(Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"));
}
