namespace NarrationFoundry.Core;

/// <summary>Reference text for people and agents: phoneme key, region properties, workflow.</summary>
public static class Guide
{
    public const string PhonemeKey = """
        Kokoro uses misaki's phoneme set: mostly IPA, plus single letters for diphthongs.
          A = eɪ (day)   I = aɪ (bite)   O = oʊ (go, US)   Q = əʊ (go, UK)
          W = aʊ (now)   Y = ɔɪ (boy)    T = flap t (water, US)   ᵊ = weak schwa
        Stress marks go immediately before the stressed vowel: ˈ primary, ˌ secondary.
        Common symbols: æ (cat) ɑ (father) ɔ (thought) ə (about) ɛ (bed) ɜ (bird) ɪ (sit)
          i (see) ʊ (put) u (blue) ʌ (cup) ŋ (sing) θ (thin) ð (this) ʃ (she) ʒ (vision)
          ʧ (church) ʤ (judge) ɹ (red) ɡ (go) j (yes)
        Examples: Nguyen = wˈɪn, Loughborough = lˈʌfbəɹə, IOSS = ˈIɑs, wind (verb) = wˈInd
        Tip: phonemize a similar-sounding word to see how the dictionary spells it.
        """;

    public const string Properties = """
        Region properties (all optional; regions may overlap and prosody effects add up):
          pronunciation     phonemes for the covered word(s); applies to whole words
          stress            -2 remove, -1 lower, +1 raise, +2 force primary (ignored if pronunciation set)
          sayAs             a respelling said instead of the covered word(s), for Qwen voices (which take
                            text, not phonemes), e.g. "Chumley" for Cholmondeley; Kokoro uses pronunciation
          pitch             semitones, e.g. +2.5 for emphasis, -2 for a lower aside        (-12..12)
          contour           "rise" or "fall": a pitch glide across the region (questions: rise)
          contourSemitones  size of the glide, default 4                                    (0..12)
          pitchRange        expressiveness: 0 monotone, 1 natural, 2 very animated          (0..2)
          rate              speaking rate, >1 faster, e.g. 0.8 to slow a phrase down        (0.3..3)
          volume            dB, e.g. +1.5 for emphasis                                      (-20..12)
          energy            experimental push on the model's energy curve                   (-3..3)
          pauseBeforeMs / pauseAfterMs   silence inserted before / after the region
          cue               a name, e.g. "reveal": the time the region's first word is spoken is
                            exported as that cue (changes nothing in the speech)
        Emphasis preset: pitch +2.5, rate 0.85, volume +1.5 (label "emphasis").
        Sample-wide settings: voice, speed, pitch (semitones), pitchRange, sentencePauseMs (extra
        silence between sentences in a line), lineGapMs (silence between lines, default 200),
        breaths (off, subtle, natural: quiet in-breaths before sentences and lines; a pause is
        lengthened where a breath needs more room), delivery (a preset, below) and take (Qwen
        voices only: another number gives another reading of the same text).
        Lines are synthesised separately with a short gap; regions are clipped at line breaks.
        Human reading: a sample may have a referenceAudio recording of someone reading its text
        (single-line samples only). The speech then follows the recording's timing (sound lengths
        and pauses) by referenceTiming and its melody by referencePitch (each 0 ignores it, 1
        follows it fully; referenceStrength sets both), and regions apply on top.
        record_reading opens a recorder on the user's screen so they can record that reading.
        """;

    public const string Engines = """
        Engines: a voice belongs to one engine (list_voices). Kokoro voices (ids like af_heart) are
        precise: everything above works. Qwen voices (ids like qwen:ryan) sound more natural and
        less controlled; they need a one-off setup in the Narration Foundry app (several GB, best
        on an NVIDIA GPU), and the project's qwenModelSize (0.6b, or 1.7b once enabled on the
        machine) picks the model. What each engine honours (the rest is kept but ignored, and
        render_sample warns about it; get_sample lists it per region as "ignored"):
                                         Kokoro   Qwen
          pronunciation, stress            yes     no (use sayAs, or a lexicon entry's sayAs)
          sayAs                            no      yes
          pitch, contour, pitchRange       yes     no
          rate                             yes     no
          energy                           yes     no
          pauses, volume, cue              yes     yes
          sample speed, pitch, pitchRange  yes     no
          referenceAudio                   yes     no
          word timings                     exact   measured from the audio (forced aligner)
          take                             no      yes (each take is a different reading)
        Qwen samples its speech, so a take can occasionally stall or garble; takes that look broken
        are retried automatically, and render_sample warns if every retry looked flawed. Change the
        sample's take for another reading.
        A project can have voices of its own, which samples use like any voice (list_voices with the
        project path shows them): design_voice makes one from a description (qwen-design:<id>; needs
        1.7B enabled), add_cloned_voice clones one from a recording of a real voice (qwen-clone:<id>;
        only with its owner's permission), or from a sample's human reading (fromSample). Both are
        spoken by cloning a short clip kept in the project's voices folder, so they sound the same in
        every sample and work at either model size. design_voice with replace and another take tries
        another voice for the same description.
        """;

    public static string Timings => """
        Word timings: exports write <sample>.words.json beside each audio file (project setting
        exportWordTimings, on by default): every written word with its start and end in seconds
        (pauses and line gaps included), its line and character range, each line's start and end,
        and "cues": { name: seconds } for regions with a cue. get_word_timings returns the same
        (rendering first if the sample changed), and find_word_times gives the start of phrases
        ("phrase", "phrase#2" for the second occurrence, "#cue" for a cue), for timing pictures
        to the narration. Subtitles: export_all(subtitles: srt, vtt or both) or the project
        setting exportSubtitles write <sample>.srt / .vtt from the same timings.
        """;

    public static string Full => $"""
        Narration Foundry projects (.ttsproj) hold text-to-speech samples. Each sample is plain text plus
        regions: character ranges [start, end) with pronunciation and prosody properties. Audio is
        rendered locally, by Kokoro-82M or (for Qwen voices) Qwen3-TTS.

        {Properties}

        {Engines}

        Delivery presets (update_sample delivery=...): each writes explicit values into the sample,
        which stay editable afterwards; emphasis regions get the preset's emphasis pitch.
        {DeliveryPresets.Table}

        {Timings}

        {PhonemeKey}

        Markup (accepted by add_sample / update_sample as a quick way to create text + regions):
        {Markup.Reference}

        Workflow: add or edit samples, render_sample to check the result (its token list shows the
        phonemes used for each word; source "guessed" marks words not in the dictionary, which are
        the usual mispronunciations), fix with a pronunciation region or a project lexicon entry,
        then export_all. With a Qwen voice there are no phonemes to check: read the warnings and the
        word timings instead, and fix mispronunciations with sayAs. For a video, put cues on the words pictures should change on and read
        the cue times from get_word_timings or find_word_times.
        """;
}
