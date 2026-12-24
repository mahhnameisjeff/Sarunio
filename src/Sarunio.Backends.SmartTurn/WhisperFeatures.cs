using System.Numerics.Tensors;
using Sarunio.Core.Speech;

namespace Sarunio.Backends.SmartTurn;

/// <summary>
/// The loudness of 80 pitch bands every 10 ms, computed like WhisperFeatureExtractor(chunk_length=8) with do_normalize
/// in Hugging Face Transformers, because the model was trained on exactly that.
/// </summary>
internal static class WhisperFeatures
{
    public const int Bands = 80;
    public const int Frames = Length / Hop;

    private const int Length = 8 * SpeechFormat.SampleRate;
    private const int Window = 400;
    private const int Hop = 160;
    private const int Frequencies = (Window / 2) + 1;

    /// <summary>Rows of cosines and sines with the Hann window already applied, so each frequency is two dot products.</summary>
    private static readonly float[][] Cosines = CreateWaves(Math.Cos);
    private static readonly float[][] Sines = CreateWaves(Math.Sin);
    private static readonly float[][] MelFilters = CreateMelFilters();

    /// <param name="sound">Only the last 8 seconds count. Shorter sound gets silence in front.</param>
    /// <returns>All frames of the first band, then of the second, and so on.</returns>
    public static float[] Compute(ReadOnlySpan<float> sound)
    {
        // Half a window on both sides, so the frames are centred.
        var padded = new float[Length + Window];
        var samples = padded.AsSpan(Window / 2, Length);
        var used = sound[Math.Max(0, sound.Length - Length)..];
        used.CopyTo(samples[(Length - used.Length)..]);
        Normalize(samples);
        for (var i = 1; i <= Window / 2; i++)
        {
            padded[(Window / 2) - i] = samples[i];
            padded[(Window / 2) + Length - 1 + i] = samples[Length - 1 - i];
        }

        var features = new float[Bands * Frames];
        Parallel.For(0, Frames, new ParallelOptions { MaxDegreeOfParallelism = 4 }, frame =>
        {
            var window = padded.AsSpan(frame * Hop, Window);
            Span<float> power = stackalloc float[Frequencies];
            for (var f = 0; f < Frequencies; f++)
            {
                var (re, im) = (TensorPrimitives.Dot(window, Cosines[f]), TensorPrimitives.Dot(window, Sines[f]));
                power[f] = (re * re) + (im * im);
            }

            for (var band = 0; band < Bands; band++)
            {
                features[(band * Frames) + frame] = MathF.Log10(Math.Max(1e-10f, TensorPrimitives.Dot(power, MelFilters[band])));
            }
        });

        var floor = TensorPrimitives.Max<float>(features) - 8;
        for (var i = 0; i < features.Length; i++)
        {
            features[i] = (Math.Max(features[i], floor) + 4) / 4;
        }

        return features;
    }

    private static void Normalize(Span<float> samples)
    {
        double sum = 0;
        foreach (var sample in samples)
        {
            sum += sample;
        }

        var mean = sum / samples.Length;
        double squares = 0;
        foreach (var sample in samples)
        {
            squares += (sample - mean) * (sample - mean);
        }

        var scale = 1 / Math.Sqrt((squares / samples.Length) + 1e-7);
        foreach (ref var sample in samples)
        {
            sample = (float)((sample - mean) * scale);
        }
    }

    private static float[][] CreateWaves(Func<double, double> wave) =>
    [
        .. Enumerable.Range(0, Frequencies).Select(f => Enumerable.Range(0, Window)
            .Select(i => (float)(wave(Math.Tau * f * i / Window) * 0.5 * (1 - Math.Cos(Math.Tau * i / Window)))).ToArray()),
    ];

    /// <summary>Triangles on the Slaney mel scale, each with the same area.</summary>
    private static float[][] CreateMelFilters()
    {
        const double LinearTo = 1000;
        const double MelsPerHertz = 3.0 / 200;
        const double LinearMels = LinearTo * MelsPerHertz;
        var logStep = Math.Log(6.4) / 27;
        var highest = LinearMels + (Math.Log(SpeechFormat.SampleRate / 2 / LinearTo) / logStep);
        double ToHertz(double mel) => mel < LinearMels ? mel / MelsPerHertz : LinearTo * Math.Exp(logStep * (mel - LinearMels));
        double[] edges = [.. Enumerable.Range(0, Bands + 2).Select(i => ToHertz(highest * i / (Bands + 1)))];
        return
        [
            .. Enumerable.Range(0, Bands).Select(band => Enumerable.Range(0, Frequencies).Select(f =>
            {
                var hertz = (double)f * SpeechFormat.SampleRate / Window;
                var (low, centre, high) = (edges[band], edges[band + 1], edges[band + 2]);
                var height = Math.Min((hertz - low) / (centre - low), (high - hertz) / (high - centre));
                return (float)(Math.Max(0, height) * 2 / (high - low));
            }).ToArray()),
        ];
    }
}
