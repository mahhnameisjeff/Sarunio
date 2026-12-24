using Sarunio.Core.Voice;

namespace Sarunio.Core.Audio;

/// <summary>A short friendly sound to try the speakers with, without needing a voice model.</summary>
public static class Chime
{
    private const int SampleRate = 24_000;

    public static async Task PlayAsync(IAudioOutput output, CancellationToken ct)
    {
        await using var session = await output.OpenAsync(SampleRate, ct).ConfigureAwait(false);
        await session.Enqueue(Create()).WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Two notes, a fifth apart, that fade out.</summary>
    internal static SpeechAudio Create()
    {
        var samples = new float[SampleRate];
        foreach (var (start, pitch) in new[] { (0, 523.25), (SampleRate / 5, 783.99) })
        {
            for (var i = start; i < samples.Length; i++)
            {
                var time = (double)(i - start) / SampleRate;

                // A soft start, or the first sample would click.
                var loudness = 0.3 * Math.Min(1, time / 0.01) * Math.Exp(-5 * time);
                samples[i] += (float)(loudness * Math.Sin(2 * Math.PI * pitch * time));
            }
        }

        return new SpeechAudio(samples, SampleRate);
    }
}
