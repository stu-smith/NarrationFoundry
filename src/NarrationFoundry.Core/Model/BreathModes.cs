namespace NarrationFoundry.Core.Model;

/// <summary>Values of <see cref="Sample.Breaths"/>: quiet in-breaths in the pauses before sentences and lines.</summary>
public static class BreathModes
{
    public const string Off = "off", Subtle = "subtle", Natural = "natural";

    public static IReadOnlyList<string> All { get; } = [Off, Subtle, Natural];

    public static bool IsOn(string? mode) => mode?.Trim().ToLowerInvariant() is Subtle or Natural;
}
