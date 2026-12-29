using Sarunio.Core.Voice;

namespace Sarunio.Backends.AudioCpp;

/// <summary>What some models want written into the text: for a mood in front of it, and for a sound where it is made.</summary>
internal static class VoiceMarks
{
    /// <summary>
    /// The marks of Higgs Audio for a whole sentence, each with the beginnings of the words that chat models use for it.
    /// Of each group it gets one at most.
    /// </summary>
    private static readonly (string Mark, string[] Words)[][] Higgs =
    [
        [
            ("emotion:anger", ["angr", "anger", "furious", "fury", "annoy", "irritat", "impatien", "sharp", "stern", "threat", "hostil", "harsh", "snapping", "outrage", "frustrat", "gritted"]),
            ("emotion:fear", ["fear", "afraid", "scare", "fright", "terrif", "panic", "nervous", "anxious", "tense", "worr", "uneas", "alarm", "alert"]),
            ("emotion:sadness", ["sad", "sorrow", "melanchol", "griev", "grief", "mourn", "somber", "sombre", "heavy", "tear", "crying", "sob", "lonely", "heartbr", "disappoint"]),
            ("emotion:surprise", ["surpris", "shock", "startl", "stunned", "astonish", "incredul", "disbelie"]),
            ("emotion:awe", ["awe", "amaz", "wonder", "reveren"]),
            ("emotion:amusement", ["amus", "teas", "playful", "wry", "sarcas", "ironic", "mocking", "joking", "witty", "mischiev", "grin", "laugh", "smirk"]),
            ("emotion:relief", ["reliev", "relief"]),
            ("emotion:enthusiasm", ["excit", "enthusias", "eager", "thrill", "cheer", "bright", "encourag", "lively", "energetic"]),
            ("emotion:elation", ["happy", "happi", "joy", "delight", "elat", "ecsta"]),
            ("emotion:pride", ["proud", "pride", "smug", "triumph"]),
            ("emotion:affection", ["warm", "tender", "affection", "gentl", "lov", "soft", "kind", "caring", "sweet", "fond", "sympath", "empath", "compassion", "support", "reassur", "comforting", "flirt"]),
            ("emotion:disgust", ["disgust", "contempt", "disdain", "revolt"]),
            ("emotion:bitterness", ["bitter", "resent"]),
            ("emotion:shame", ["asham", "embarrass", "sheepish", "guilt", "shy", "flustered"]),
            ("emotion:helplessness", ["helpless", "despair", "hopeless", "desperat", "defeated"]),
            ("emotion:longing", ["longing", "nostalg", "wistful", "yearn"]),
            ("emotion:confusion", ["confus", "puzzl", "unsure", "uncertain", "hesita", "skeptic", "sceptic", "doubt", "suspicio"]),
            ("emotion:determination", ["determin", "firm", "resolut", "confiden", "steady", "serious", "command"]),
            ("emotion:contemplation", ["thoughtful", "pensive", "reflect", "contempl", "curious", "ponder", "solemn"]),
            ("emotion:contentment", ["content", "calm", "relax", "satisf", "peaceful", "cozy", "comfortable", "even"]),
        ],
        [
            ("style:whispering", ["whisper", "hushed"]),
            ("style:shouting", ["shout", "yell", "scream", "loud"]),
            ("style:singing", ["singing", "sings"]),
        ],
        [
            ("prosody:expressive_low", ["dry", "deadpan", "flat", "monoton", "cold", "bored", "tired", "weary", "quiet"]),
            ("prosody:expressive_high", ["dramatic", "passionate", "intense", "animated"]),
        ],
        [
            ("prosody:speed_slow", ["slow", "drawl", "unhurried"]),
            ("prosody:speed_fast", ["fast", "quick", "hurried", "rushed", "breathless", "frantic", "urgent"]),
        ],
    ];

    /// <summary>
    /// What each family writes for a sound. Higgs wants to read the sound as well. It knows more of them, but says "sniff"
    /// as a word and sobs like somebody who cheers.
    /// </summary>
    private static readonly Dictionary<string, IReadOnlyDictionary<VoiceSound, string>> SoundsByFamily = new(StringComparer.Ordinal)
    {
        ["higgs_audio_tts"] = new Dictionary<VoiceSound, string>
        {
            [VoiceSound.Laugh] = "<|sfx:laughter|>Haha", [VoiceSound.Sigh] = "<|sfx:sigh|>Haah", [VoiceSound.Cough] = "<|sfx:cough|>Ahem",
            [VoiceSound.ClearThroat] = "<|sfx:cough|>Ahem",
        },
        ["breeze_tts"] = new Dictionary<VoiceSound, string>
        {
            [VoiceSound.Laugh] = "(laugh)", [VoiceSound.Sigh] = "(sigh)", [VoiceSound.Cough] = "(cough)", [VoiceSound.ClearThroat] = "(clears throat)",
        },
    };

    /// <summary>The sounds a family can make; none for most.</summary>
    public static IReadOnlyList<VoiceSound> SoundsOf(string family) => SoundsByFamily.TryGetValue(family, out var known) ? [.. known.Keys] : [];

    /// <summary>The text with every sound as the family wants it.</summary>
    public static string WriteSounds(string family, string text) => !SoundsByFamily.TryGetValue(family, out var known) ? text
        : VoiceSounds.Replace(text, (sound, goesOn) => known.GetValueOrDefault(sound) is not { } mark ? ""
            : mark.StartsWith('(') ? mark + (goesOn ? " " : "") : mark + (goesOn ? ", " : "."));

    /// <summary>
    /// The marks for a mood, to stand in front of the sentence. The tone of the moment comes last in it, after the
    /// character's lasting way of speaking, and counts more.
    /// </summary>
    /// <param name="mood">For example "Slow and gravelly. Warm, teasing."</param>
    /// <returns>Empty when nothing in it is known.</returns>
    public static string WriteMood(string mood)
    {
        var words = mood.Split('.').Reverse().SelectMany(part => part.Split([' ', ',', '-', ';'], StringSplitOptions.RemoveEmptyEntries)).ToList();
        return string.Concat(Higgs
            .Select(group => words.Select(word => group.FirstOrDefault(m => m.Words.Any(w => word.StartsWith(w, StringComparison.OrdinalIgnoreCase))).Mark).FirstOrDefault(mark => mark is not null))
            .OfType<string>().Select(mark => $"<|{mark}|>"));
    }
}
