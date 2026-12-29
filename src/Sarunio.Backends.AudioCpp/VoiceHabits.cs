using Sarunio.Core.Models;

namespace Sarunio.Backends.AudioCpp;

/// <summary>How a model is told in which mood to speak.</summary>
internal enum MoodWay
{
    /// <summary>It cannot be told.</summary>
    None,

    /// <summary>In words, in a setting of its own.</summary>
    Setting,

    /// <summary>With one of a few words it knows, in a setting of its own.</summary>
    Word,

    /// <summary>"(warm, teasing)Hello there."</summary>
    Brackets,

    /// <summary>"[warm, teasing] Hello there."</summary>
    Tag,

    /// <summary>With marks of its own in front of the text; see <see cref="VoiceMarks"/>.</summary>
    Marks,
}

/// <summary>How a model makes a voice from a description.</summary>
internal enum DesignWay
{
    None,

    /// <summary>"(a young woman, warm)Hello there."</summary>
    Brackets,

    /// <summary>In the setting "instruct", as a task of its own.</summary>
    Setting,
}

/// <summary>
/// How to tell a model what it should do. Most of it is in the description that comes with each model; only what is
/// missing there, or misleading, is in the table here.
/// </summary>
internal sealed record VoiceHabits
{
    private const string Instruct = "instruct";

    /// <summary>What the documentation of audio.cpp says about each family, beyond the description in the file.</summary>
    private static readonly Dictionary<string, VoiceHabits> Known = new(StringComparer.Ordinal)
    {
        ["voxcpm2"] = new() { Mood = MoodWay.Brackets, Design = DesignWay.Brackets, SampleText = "reference_text" },
        ["cosyvoice3"] = new() { Mood = MoodWay.Setting, WithMood = [("template_name", "instruct")], OtherLanguage = [("template_name", "cross_lingual")] },

        // It goes through the sample again for every sentence. 3 of its 6 to 10 seconds sound as much like the voice, and
        // on an RX 6700 XT the first sound comes after 1.5 instead of 1.9 s.
        ["chatterbox"] = new() { Setup = [("decoder_condition_samples", "72000"), ("t3_speech_cond_prompt_len", "75")] },
        ["index_tts2"] = new() { Mood = MoodWay.Setting, MoodSetting = "emotion_text", WithMood = [("use_emotion_text", "true"), ("emotion_alpha", "0.6")] },
        ["moss_ttsd"] = new() { Mood = MoodWay.Setting },
        ["fish_audio"] = new() { Mood = MoodWay.Tag },
        ["fish_drama3"] = new() { Mood = MoodWay.Tag },
        ["higgs_audio_tts"] = new() { Mood = MoodWay.Marks },
        ["neutts"] = new() { Mood = MoodWay.Word, MoodSetting = "emotion" },
        ["libra_tts"] = new()
        {
            Mood = MoodWay.Word, MoodSetting = "style",
            MoodWords = ["warm", "cheerful", "excited", "sad", "frightened", "calm", "serious", "wry", "tender", "whispering", "dramatic"],
        },

        // Every sentence describes the voice again, and the mood with it.
        ["maya1"] = new() { Mood = MoodWay.Setting, IsAlwaysDescribed = true },

        // Their instructions describe the voice or are for changing a recording, or only some of their files follow them.
        ["auk"] = new(),
        ["dots_tts"] = new(),
        ["m5_tts"] = new(),
        ["moss_tts_v15"] = new(),
        ["omnivoice"] = new(),
        ["firered_audio"] = new() { Design = DesignWay.Setting },
        ["fireredtts3"] = new() { Design = DesignWay.Setting },
        ["irodori_tts"] = new() { Design = DesignWay.Setting },
        ["ming3_tts"] = new() { Design = DesignWay.Setting },
    };

    public MoodWay Mood { get; private init; }

    public string MoodSetting { get; private init; } = Instruct;

    /// <summary>The words it knows, when the description in the file does not list them.</summary>
    public IReadOnlyList<string> MoodWords { get; private init; } = [];

    /// <summary>Other settings that go with a mood.</summary>
    public IReadOnlyList<(string Name, string Value)> WithMood { get; private init; } = [];

    /// <summary>Settings for speaking another language than the voice sample.</summary>
    public IReadOnlyList<(string Name, string Value)> OtherLanguage { get; private init; } = [];

    /// <summary>Settings from the start, instead of the model's own.</summary>
    private IReadOnlyList<(string Name, string Value)> Setup { get; init; } = [];

    public DesignWay Design { get; private init; }

    /// <summary>It has no lasting voice: each sentence needs the description of one.</summary>
    public bool IsAlwaysDescribed { get; private init; }

    /// <summary>It speaks with the voice of a sample.</summary>
    public bool Copies { get; private init; }

    /// <summary>The setting for what the voice sample says; null when the model does not want to know.</summary>
    public string? SampleText { get; private init; }

    /// <summary>The voices it was made with, by their ids.</summary>
    public IReadOnlyList<string> Voices { get; private init; } = [];

    /// <inheritdoc cref="Setup"/>
    public static IReadOnlyList<(string Name, string Value)> ListSetup(AudioModelShape shape) => Known.GetValueOrDefault(shape.Family)?.Setup ?? [];

    public static VoiceHabits Of(AudioModelShape shape)
    {
        var takesInstructions = shape.Request.ContainsKey(Instruct);
        var habits = Known.GetValueOrDefault(shape.Family) ?? new VoiceHabits
        {
            Mood = takesInstructions && shape.Abilities.Contains("style_control") ? MoodWay.Setting : MoodWay.None,
            Design = takesInstructions && shape.Tasks.Contains("design") ? DesignWay.Setting : DesignWay.None,
        };
        habits = habits with
        {
            Copies = shape.Tasks.Contains("clone") || shape.Abilities.Contains(AudioModelShape.SampleAbility),
            SampleText = habits.SampleText ?? (shape.Request.ContainsKey("reference_text") ? "reference_text" : null),
            Voices = shape.Voices,
            MoodWords = habits is { Mood: MoodWay.Word, MoodWords.Count: 0 } && shape.Request.TryGetValue(habits.MoodSetting, out var words) ? words.Values : habits.MoodWords,
        };

        // Models of this family do different things, though their files describe them the same way.
        return shape.Family != "qwen3_tts" ? habits : shape.Kind switch
        {
            "base" => habits with { Mood = MoodWay.None, Design = DesignWay.None, Voices = [] },
            "voice_design" => habits with { Mood = MoodWay.Setting, Design = DesignWay.None, IsAlwaysDescribed = true, Copies = false, Voices = [] },
            _ => habits with { Mood = MoodWay.Setting, Design = DesignWay.None, Copies = false },
        };
    }

    /// <summary>Words for moods as chat models write them, in groups that mean about the same.</summary>
    private static readonly string[][] Moods =
    [
        ["whisper", "hushed", "quiet"],
        ["angry", "furious", "annoyed", "irritated", "cold", "stern", "threatening"],
        ["disgust", "contempt"],
        ["fearful", "frightened", "scared", "afraid", "nervous", "anxious", "tense", "worried"],
        ["sad", "melancholy", "sorrow", "grieving", "disappointed", "tired", "lonely"],
        ["surprise", "shocked", "astonished", "amazed"],
        ["tender", "warm", "gentle", "soft", "loving", "kind", "caring", "affectionate"],
        ["wry", "teasing", "dry", "sarcastic", "ironic", "amused", "mocking"],
        ["excited", "happy", "cheerful", "joyful", "playful", "laughing", "delighted", "proud"],
        ["dramatic", "intense", "passionate"],
        ["serious", "firm", "solemn", "determined"],
        ["calm", "neutral", "relaxed", "thoughtful", "even"],
    ];

    /// <returns>The word this model knows that is closest to the mood; null when there is none.</returns>
    public string? FindMoodWord(string mood)
    {
        // Short words such as "a" would be the beginning of many others.
        foreach (var word in mood.Split([' ', ',', '.', '-'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2))
        {
            bool Means(string one, string other) => one.StartsWith(other, StringComparison.OrdinalIgnoreCase) || other.StartsWith(one, StringComparison.OrdinalIgnoreCase);
            if (MoodWords.FirstOrDefault(known => Means(known, word)) is { } same)
            {
                return same;
            }

            if (Moods.FirstOrDefault(group => group.Any(m => Means(m, word))) is { } group && MoodWords.FirstOrDefault(known => group.Any(m => Means(m, known))) is { } close)
            {
                return close;
            }
        }

        return null;
    }
}
