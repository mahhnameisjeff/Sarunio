using Sarunio.Bridge;
using Sarunio.Core.Voice;

namespace Sarunio.Host;

/// <summary>How loud a sentence is over time, for a game to move a mouth or a beard.</summary>
internal static class Loudness
{
    /// <returns>Values from 0 to 1, the loudest moment, whatever the volume of the voice; see <see cref="Sentence.LoudnessPerSecond"/>.</returns>
    public static float[] Measure(SpeechAudio audio)
    {
        var samples = audio.Samples;
        var length = Math.Max(1, audio.SampleRate / Sentence.LoudnessPerSecond);
        var values = new float[(samples.Length + length - 1) / length];
        for (var i = 0; i < values.Length; i++)
        {
            var part = samples.AsSpan(i * length, Math.Min(length, samples.Length - (i * length)));
            var sum = 0f;
            foreach (var sample in part)
            {
                sum += sample * sample;
            }

            values[i] = MathF.Sqrt(sum / part.Length);
        }

        var loudest = values.DefaultIfEmpty().Max();
        return loudest > 0 ? [.. values.Select(v => MathF.Round(v / loudest, 2))] : values;
    }
}
