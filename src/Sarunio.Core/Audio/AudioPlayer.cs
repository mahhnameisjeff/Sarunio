using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Audio;

/// <summary>Plays speech on the Windows default device, or on one the user chose.</summary>
public sealed class AudioPlayer : IAudioOutput
{
    /// <summary>Short enough to go silent well within 100 ms, long enough not to stutter on a busy PC.</summary>
    private static readonly TimeSpan Latency = TimeSpan.FromMilliseconds(50);

    /// <summary>Volume of this app only, from 0 to 1. Used for the next time the device is opened.</summary>
    public float Volume { get; init; } = 1;

    /// <summary>Part of the name of the speakers or headphones; null for the Windows default.</summary>
    public string? Device { get; init; }

    /// <summary>Told about everything that is played, so a microphone can tell it from the user.</summary>
    public EchoGuard? Echo { get; init; }

    public async Task<IAudioSession> OpenAsync(int sampleRate, CancellationToken ct, SoundPlace? place = null)
    {
        var queue = new AudioQueue(sampleRate, Latency, Echo, place);
        try
        {
            return await Task.Run(() => new Session(queue, Open(queue)), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            throw Unavailable(e);
        }
    }

    private WasapiPlayer Open(AudioQueue queue)
    {
        using var enumerator = new MMDeviceEnumerator();
        var builder = new WasapiPlayerBuilder().WithSharedMode().WithEventSync().WithLatency((int)Latency.TotalMilliseconds);
        var id = Device is null ? null : AudioDevices.FindId(AudioDevices.ListSpeakers(), Device, "speaker");
        var player = (id is null ? builder : builder.WithDevice(enumerator.GetDevice(id))).Build();
        try
        {
            player.PlaybackStopped += (_, e) => queue.Fail(Unavailable(e.Exception));
            player.Init(queue);
            player.Volume = Volume;
            player.Play();
            return player;
        }
        catch
        {
            player.Dispose();
            throw;
        }
    }

    private static EngineException Unavailable(Exception? inner) =>
        new("Windows cannot play sound right now. Check that speakers or headphones are connected.", inner) { IsSoundProblem = true };

    private sealed class Session(AudioQueue queue, WasapiPlayer player) : IAudioSession
    {
        public Task Enqueue(SpeechAudio audio, Action? started = null) => queue.Enqueue(audio, started);

        public void Clear() => queue.Clear();

        public async ValueTask DisposeAsync()
        {
            queue.Clear();
            await player.DisposeAsync().ConfigureAwait(false);
        }
    }
}
