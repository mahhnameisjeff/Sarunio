namespace Sarunio.Core.Voice;

/// <summary>
/// Makes speech faster or slower without changing its pitch (WSOLA: overlapping pieces, each placed where it continues
/// the one before best). For engines that cannot change their own speed.
/// </summary>
public static class TimeStretch
{
    /// <summary>Speeds this close to 1 are left alone.</summary>
    private const double Tolerance = 0.02;

    /// <summary>The comparison runs on every fourth sample, which is plenty for finding where speech lines up.</summary>
    private const int Coarse = 4;

    /// <param name="speed">2 is twice as fast, 0.5 half as fast.</param>
    public static SpeechAudio Apply(SpeechAudio audio, double speed)
    {
        if (Math.Abs(speed - 1) < Tolerance || audio.Samples.Length == 0)
        {
            return audio;
        }

        var input = audio.Samples;
        var frame = audio.SampleRate / 25;
        var hop = frame / 2;
        var search = audio.SampleRate / 100;
        var window = Enumerable.Range(0, frame).Select(i => (float)(0.5 - (0.5 * Math.Cos(2 * Math.PI * i / frame)))).ToArray();
        var length = (int)(input.Length / speed);
        var output = new float[length + frame];
        var weight = new float[length + frame];
        var previous = 0;
        for (var at = 0; at < length; at += hop)
        {
            var nominal = (int)(at * speed);
            var position = at == 0 ? 0 : BestMatch(input, previous + hop, nominal, search, frame);
            for (var i = 0; i < frame && position + i < input.Length && at + i < output.Length; i++)
            {
                output[at + i] += input[position + i] * window[i];
                weight[at + i] += window[i];
            }

            previous = position;
        }

        var result = new float[length];
        for (var i = 0; i < length; i++)
        {
            result[i] = weight[i] > 1e-3f ? output[i] / weight[i] : 0;
        }

        return audio with { Samples = result };
    }

    /// <returns>The start near <paramref name="nominal"/> that sounds most like <paramref name="natural"/>, the natural continuation.</returns>
    private static int BestMatch(float[] input, int natural, int nominal, int search, int frame)
    {
        var (best, bestScore) = (Math.Clamp(nominal, 0, Math.Max(0, input.Length - 1)), double.MinValue);
        for (var candidate = Math.Max(0, nominal - search); candidate <= nominal + search; candidate += Coarse / 2)
        {
            if (candidate + frame >= input.Length || natural + frame >= input.Length)
            {
                break;
            }

            double score = 0;
            for (var i = 0; i < frame; i += Coarse)
            {
                score += input[candidate + i] * input[natural + i];
            }

            if (score > bestScore)
            {
                (best, bestScore) = (candidate, score);
            }
        }

        return best;
    }
}
