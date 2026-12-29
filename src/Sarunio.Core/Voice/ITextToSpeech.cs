using Sarunio.Core.Models;

namespace Sarunio.Core.Voice;

/// <param name="Id">What characters store, for example "af_heart".</param>
/// <param name="Language">Language tag such as "en-US" or "lv-LV"; empty for a voice that has none of its own and speaks all of its model.</param>
/// <param name="Gender">Null when the engine does not say.</param>
public sealed record VoiceInfo(string Id, string Name, string Language, VoiceGender? Gender = null)
{
    /// <summary>It also speaks the other languages of its model, with an accent. False for a voice that reads every text as its own language.</summary>
    public bool SpeaksOthers { get; init; }
}

/// <summary>What a voice model can do, as its files say.</summary>
public sealed record VoiceModelInfo(IReadOnlyList<VoiceInfo> Voices)
{
    /// <inheritdoc cref="ITextToSpeech.FollowsManner"/>
    public bool FollowsManner { get; init; }

    /// <inheritdoc cref="ITextToSpeech.Sounds"/>
    public IReadOnlyList<VoiceSound> Sounds { get; init; } = [];

    /// <inheritdoc cref="ITextToSpeech.CopiesVoices"/>
    public bool CopiesVoices { get; init; }

    /// <inheritdoc cref="ITextToSpeech.DesignsVoices"/>
    public bool DesignsVoices { get; init; }
}

public enum VoiceGender
{
    Female,
    Male,
}

/// <summary>Spoken audio with one channel and samples from -1 to 1.</summary>
public sealed record SpeechAudio(float[] Samples, int SampleRate)
{
    public TimeSpan Duration => TimeSpan.FromSeconds((double)Samples.Length / SampleRate);
}

/// <summary>
/// Turns text into audio; <see cref="Speaker"/> plays it. Only <see cref="ModelManager"/> loads and disposes one.
/// Failures are reported as <see cref="EngineException"/>.
/// </summary>
public interface ITextToSpeech : IAsyncDisposable
{
    /// <summary>The voices of the loaded model.</summary>
    IReadOnlyList<VoiceInfo> Voices { get; }

    int SampleRate { get; }

    /// <summary>Loads the model and gets it ready, so the first sentence is not slower than the others.</summary>
    Task LoadAsync(string modelPath, CancellationToken ct);

    /// <param name="text">One sentence, or a part of one.</param>
    /// <param name="speed">1 is the voice's normal speed, 2 twice as fast.</param>
    Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, CancellationToken ct);

    /// <param name="language">Two-letter code, for example "lv".</param>
    bool Speaks(string language) => Voices.Any(v => v.Language.StartsWith(language, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether the voice can be told how to speak, for example "warm, teasing".</summary>
    bool FollowsManner => false;

    /// <summary>What the voice can do besides speaking, where the text has the mark for it; see <see cref="VoiceSounds.MarkOf"/>. Other voices would read the mark out.</summary>
    IReadOnlyList<VoiceSound> Sounds => [];

    /// <summary>
    /// Says what is spoken from now on, for models that pronounce a text by the rules of the language they are told. The
    /// others find out by themselves.
    /// </summary>
    /// <param name="language">Two-letter code; null when it is not known.</param>
    void UseLanguage(string? language)
    {
    }

    /// <summary>Whether the engine can speak with the voice of a sample; see <see cref="AddVoice"/>.</summary>
    bool CopiesVoices => false;

    /// <summary>Whether the engine can make a new voice from a description, and then copy it; see <see cref="DesignVoiceAsync"/>.</summary>
    bool DesignsVoices => false;

    /// <summary>Makes a new voice, once. Keep the sample and give it to <see cref="AddVoice"/> to speak with that voice.</summary>
    /// <param name="description">For example "a young woman, warm and slightly raspy".</param>
    /// <param name="text">What the sample says.</param>
    Task<SpeechAudio> DesignVoiceAsync(string description, string text, CancellationToken ct) => throw new NotSupportedException("This voice engine cannot make voices.");

    /// <summary>Lets the engine speak with a voice made earlier. It joins <see cref="Voices"/>; adding the same id again replaces it.</summary>
    /// <param name="sampleText">What the sample says, word for word.</param>
    void AddVoice(VoiceInfo voice, SpeechAudio sample, string sampleText) => throw new NotSupportedException("This voice engine cannot take voices.");

    /// <param name="manner">How to speak, in words; null for the voice's own way. Voices that do not <see cref="FollowsManner"/> ignore it.</param>
    Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, string? manner, CancellationToken ct) =>
        SynthesizeAsync(text, voiceId, speed, ct);
}

/// <summary>A backend whose engine is a voice.</summary>
public interface ITtsBackendFactory : IBackendFactory
{
    ITextToSpeech CreateEngine();

    /// <summary>The voices of a model and what it can do, without loading it. Looks at files, so not for the UI thread.</summary>
    /// <returns>The same as the loaded model says.</returns>
    VoiceModelInfo Describe(string modelPath);
}
