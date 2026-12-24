using System.Runtime.InteropServices;
using NAudio.Wave;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Audio;

/// <summary>Feeds queued speech to an audio device, and silence while there is none.</summary>
/// <param name="deviceDelay">How long samples stay in the device's buffer before they are heard.</param>
/// <param name="echo">Told about everything that is played.</param>
internal sealed class AudioQueue(int sampleRate, TimeSpan deviceDelay, EchoGuard? echo = null) : IWaveProvider
{
    private readonly Lock _lock = new();
    private readonly Queue<Clip> _clips = new();
    private readonly int _fadeLength = sampleRate / 200;
    private float[] _fade = [];
    private int _fadePosition;
    private Exception? _failure;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1);

    public Task Enqueue(SpeechAudio audio, Action? started)
    {
        if (audio.SampleRate != sampleRate)
        {
            throw new EngineException($"The voice has {audio.SampleRate} samples per second, but said it would have {sampleRate}.");
        }

        var clip = new Clip(audio.Samples, started);
        lock (_lock)
        {
            if (_failure is { } failure)
            {
                return Task.FromException(failure);
            }

            _clips.Enqueue(clip);
        }

        return clip.Finished.Task;
    }

    /// <summary>Drops everything. The current sound fades out over 5 ms, because a hard cut is heard as a click.</summary>
    public void Clear() => Drop(clip => clip.Finished.TrySetCanceled());

    /// <summary>Reports a broken device to everyone who waits, now and later.</summary>
    public void Fail(Exception failure)
    {
        lock (_lock)
        {
            _failure = failure;
        }

        Drop(clip => clip.Finished.TrySetException(failure));
    }

    public int Read(Span<byte> buffer)
    {
        var samples = MemoryMarshal.Cast<byte, float>(buffer);
        samples.Clear();
        lock (_lock)
        {
            var filled = 0;
            while (_fadePosition < _fade.Length && filled < samples.Length)
            {
                samples[filled++] = _fade[_fadePosition++];
            }

            while (filled < samples.Length && _clips.TryPeek(out var clip))
            {
                if (clip.Position == 0 && clip.Started is { } started)
                {
                    // Never run other people's code on the audio thread: a slow one would cause dropouts.
                    _ = Task.Run(started);
                }

                var count = Math.Min(samples.Length - filled, clip.Samples.Length - clip.Position);
                clip.Samples.AsSpan(clip.Position, count).CopyTo(samples[filled..]);
                clip.Position += count;
                filled += count;
                if (clip.Position == clip.Samples.Length)
                {
                    _clips.Dequeue();
                    _ = FinishAsync(clip);
                }
            }
        }

        echo?.AddPlayed(samples);

        // Always a full buffer: returning less would end playback.
        return buffer.Length;
    }

    private async Task FinishAsync(Clip clip)
    {
        await Task.Delay(deviceDelay).ConfigureAwait(false);
        clip.Finished.TrySetResult();
    }

    private void Drop(Action<Clip> finish)
    {
        Clip[] dropped;
        lock (_lock)
        {
            if (_clips.TryPeek(out var current) && current.Position > 0)
            {
                var rest = current.Samples.AsSpan(current.Position, Math.Min(_fadeLength, current.Samples.Length - current.Position));
                _fade = rest.ToArray();
                for (var i = 0; i < _fade.Length; i++)
                {
                    _fade[i] *= 1 - ((float)(i + 1) / _fade.Length);
                }

                _fadePosition = 0;
            }

            dropped = [.. _clips];
            _clips.Clear();
        }

        Array.ForEach(dropped, finish);
    }

    private sealed class Clip(float[] samples, Action? started)
    {
        public float[] Samples => samples;

        public Action? Started => started;

        public int Position { get; set; }

        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
