using System.Globalization;
using NarrationFoundry.Core.Model;

namespace NarrationFoundry.Core;

/// <summary>
/// A sample-wide speaking style. Applying one writes explicit values into the sample (and its
/// emphasis regions), so the project stays deterministic and every value can still be edited.
/// </summary>
public sealed record DeliveryPreset(
    string Key, string Name, string Hint,
    double Speed, double PitchRange, double Pitch,
    double SentencePauseMs, double LineGapMs,
    double EmphasisPitch, double? KeyPhrasePauseMs = null);

public static class DeliveryPresets
{
    public static IReadOnlyList<DeliveryPreset> All { get; } =
    [
        new("calm", "Calm explainer", "Unhurried and even, with longer pauses between sentences",
            Speed: 0.95, PitchRange: 0.9, Pitch: 0, SentencePauseMs: 250, LineGapMs: 400, EmphasisPitch: Markup.EmphasisPitch),
        new("excited", "Excited launch", "Quicker and animated, with stronger emphasis",
            Speed: 1.08, PitchRange: 1.5, Pitch: 0, SentencePauseMs: 0, LineGapMs: 200, EmphasisPitch: 3),
        new("trailer", "Trailer", "Slow and low, with long pauses before key (emphasised) phrases",
            Speed: 0.85, PitchRange: 1.2, Pitch: -2, SentencePauseMs: 400, LineGapMs: 600, EmphasisPitch: Markup.EmphasisPitch,
            KeyPhrasePauseMs: 500),
        new("conversational", "Conversational", "Natural speed and melody, with short gaps between lines",
            Speed: 1.0, PitchRange: 1.2, Pitch: 0, SentencePauseMs: 0, LineGapMs: 100, EmphasisPitch: Markup.EmphasisPitch),
    ];

    public static DeliveryPreset? Find(string key) =>
        All.FirstOrDefault(p => string.Equals(p.Key, key.Trim(), StringComparison.OrdinalIgnoreCase)
                                || string.Equals(p.Name, key.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Sets the sample's speed, pitch, pitch range, sentence pause and line gap; sets the pitch of its
    /// emphasis regions (label "emphasis"); and, for presets with key-phrase pauses, puts a pause before
    /// each emphasis region that has none.
    /// </summary>
    public static void Apply(Sample s, DeliveryPreset p)
    {
        s.Speed = p.Speed;
        s.PitchRange = p.PitchRange;
        s.Pitch = p.Pitch;
        s.SentencePauseMs = p.SentencePauseMs > 0 ? p.SentencePauseMs : null;
        s.LineGapMs = p.LineGapMs;
        s.Delivery = p.Key;
        foreach (var r in s.Regions.Where(IsEmphasis))
        {
            r.Pitch = p.EmphasisPitch;
            if (p.KeyPhrasePauseMs is double ms) r.PauseBeforeMs ??= ms;
        }
    }

    private static bool IsEmphasis(Region r) => string.Equals(r.Label?.Trim(), "emphasis", StringComparison.OrdinalIgnoreCase);

    /// <summary>The presets as a table, for the guide.</summary>
    public static string Table => string.Join(Environment.NewLine, All.Select(p =>
        Invariant($"  {p.Key,-15} speed {p.Speed:0.##}, pitch range {p.PitchRange:0.##}") +
        (p.Pitch != 0 ? Invariant($", pitch {p.Pitch:+0.#;-0.#}") : "") +
        Invariant($", sentence pause {p.SentencePauseMs:0} ms, line gap {p.LineGapMs:0} ms, emphasis pitch +{p.EmphasisPitch:0.#}") +
        (p.KeyPhrasePauseMs is double k ? Invariant($", {k:0} ms pause before emphasised phrases") : "") +
        $": {p.Hint}"));

    private static string Invariant(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
