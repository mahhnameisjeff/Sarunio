using Sarunio.Core.Voice;

namespace Sarunio.Core.Audio;

/// <summary>Somewhere to play speech: the PC's speakers, or a stand-in for tests.</summary>
public interface IAudioOutput
{
    /// <param name="place">From where it is heard; null plays it as it is.</param>
    /// <exception cref="EngineException">There is no usable audio device.</exception>
    Task<IAudioSession> OpenAsync(int sampleRate, CancellationToken ct, SoundPlace? place = null);
}

/// <summary>An open audio device. Disposing it closes the device and drops what was not played yet.</summary>
public interface IAudioSession : IAsyncDisposable
{
    /// <summary>Plays audio after everything queued before it.</summary>
    /// <param name="started">Called when the first sample goes to the device.</param>
    /// <returns>Completes when the audio has been heard; cancelled when it was cleared.</returns>
    Task Enqueue(SpeechAudio audio, Action? started = null);

    /// <summary>Goes silent at once and forgets everything queued.</summary>
    void Clear();
}
