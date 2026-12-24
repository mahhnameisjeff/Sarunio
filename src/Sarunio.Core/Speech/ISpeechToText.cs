using Sarunio.Core.Models;

namespace Sarunio.Core.Speech;

/// <summary>The audio format every speech engine here takes: one channel, samples from -1 to 1.</summary>
public static class SpeechFormat
{
    public const int SampleRate = 16_000;
}

/// <param name="Text">What was said; empty when nothing was understood.</param>
/// <param name="Language">Two-letter code of the language that was recognised.</param>
public sealed record Transcript(string Text, string Language);

/// <summary>Turns recorded speech into text. Failures are reported as <see cref="EngineException"/>.</summary>
public interface ISpeechToText : IAsyncDisposable
{
    /// <summary>Loads the model and gets it ready, so the first sentence is not slower than the others.</summary>
    Task LoadAsync(string modelPath, bool useGpu, CancellationToken ct);

    /// <param name="language">Two-letter code, for example "lv".</param>
    bool Understands(string language) => true;

    /// <param name="language">Two-letter code such as "en", or "auto". A fixed language is faster and more reliable.</param>
    Task<Transcript> TranscribeAsync(ReadOnlyMemory<float> pcm16kMono, string language, CancellationToken ct);
}

/// <summary>Tells speech from other sounds, one short frame at a time. Keeps a memory of the frames before.</summary>
public interface IVoiceActivityDetector : IAsyncDisposable
{
    /// <summary>Samples per frame, at <see cref="SpeechFormat.SampleRate"/>.</summary>
    int FrameSize { get; }

    Task LoadAsync(string modelPath, CancellationToken ct);

    /// <returns>How likely the frame is speech, from 0 to 1.</returns>
    float GetSpeechProbability(ReadOnlySpan<float> frame);

    /// <summary>Forgets the frames before, for a new recording.</summary>
    void Reset();
}

/// <summary>Hears from the melody and the words whether someone has finished, or only pauses to think.</summary>
public interface ITurnEndDetector : IAsyncDisposable
{
    Task LoadAsync(string modelPath, CancellationToken ct);

    /// <param name="language">Two-letter code, or "auto".</param>
    bool Understands(string language);

    /// <param name="turn">What was said so far, at <see cref="SpeechFormat.SampleRate"/>, with a short silence at the end.</param>
    /// <returns>How likely the turn is finished, from 0 to 1.</returns>
    float GetEndProbability(ReadOnlySpan<float> turn);
}

public interface ISttBackendFactory : IBackendFactory
{
    ISpeechToText CreateEngine();
}

public interface IVadBackendFactory : IBackendFactory
{
    /// <summary>The detector that ships with the app, used when the library has none.</summary>
    string BuiltInModelPath { get; }

    IVoiceActivityDetector CreateEngine();
}

public interface ITurnEndBackendFactory : IBackendFactory
{
    /// <summary>The model that ships with the app.</summary>
    string BuiltInModelPath { get; }

    ITurnEndDetector CreateEngine();
}
