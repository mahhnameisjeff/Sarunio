using System.Diagnostics;
using Sarunio.Backends.SmartTurn;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;

namespace Sarunio.Core.Tests;

[Collection(RealModels.Name)]
public class SmartTurnTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A rising tone, and a second one after a second.</summary>
    private static readonly float[] Tones =
    [
        .. Enumerable.Range(0, 48000).Select(i => i / 16000.0).Select(t =>
            (float)((0.3 * Math.Sin(Math.Tau * ((200 * t) + (400 * t * t)))) + (t > 1 ? 0.05 * Math.Sin(Math.Tau * 3000 * t) : 0))),
    ];

    private static readonly float[] Features = WhisperFeatures.Compute(Tones);

    /// <summary>The expected numbers were computed separately with numpy, from the formulas of WhisperFeatureExtractor.</summary>
    [Theory]
    [InlineData(0, 0, -0.2174f)]
    [InlineData(5, 500, 1.6015f)]
    [InlineData(8, 510, 1.5805f)]
    [InlineData(20, 600, 0.3692f)]
    [InlineData(30, 700, -0.2174f)]
    [InlineData(45, 799, 0.5098f)]
    [InlineData(60, 650, -0.2174f)]
    [InlineData(79, 520, -0.2174f)]
    [InlineData(12, 505, -0.0785f)]
    public void Features_AreWhatTheModelWasTrainedOn(int band, int frame, float expected) =>
        Assert.Equal(expected, Features[(band * WhisperFeatures.Frames) + frame], 0.002f);

    [Fact]
    public void Features_UseOnlyTheLastEightSeconds()
    {
        Assert.Equal(-0.1433f, Features.Average(), 0.002f);
        float[] last = [.. Enumerable.Range(0, 8 * 16000).Select(i => MathF.Sin(i * 0.1f))];
        Assert.Equal(WhisperFeatures.Compute(last), WhisperFeatures.Compute([.. new float[30000], .. last]));
    }

    /// <summary>The real voice stops to think for 1.5 seconds in the middle of a sentence, and says whole sentences with the same pause between them.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealSpeech_ThinkingPausesSurvive_AndFinishedSentencesStillEnd()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        var tts = library.Entries.FirstOrDefault(e => e.Backend == "kokoro" && File.Exists(e.Source.Path));
        Assert.SkipWhen(tts is null, "The library needs a Kokoro model.");
        await using var models = new ModelManager(backends);
        var ending = await models.LoadTurnEndDetectorAsync("en", Ct);
        Assert.SkipWhen(ending is null, "Smart Turn is not installed.");
        Assert.Null(await models.LoadTurnEndDetectorAsync("lv", Ct));
        var detector = await models.LoadDetectorAsync(Ct);
        var voice = (await models.LoadVoiceAsync(tts, Ct)).Engine;

        (string Start, string Ending)[] sentences =
        [
            ("I went to the market because", " I needed some bread."), ("Could you tell me where the", " old library is?"),
            ("My favourite thing about the winter is", " the snow."), ("I was thinking that maybe we could", " go to the harbour."),
            ("So yesterday I met a man who", " sold silver keys."), ("If you open that door then", " the guards will hear us."),
            ("Do you know if the", " ship leaves tonight?"), ("I would like to buy a", " new sword, please."),
            ("She told me that her", " brother is a baker."), ("We should leave before", " the sun goes down."),
            ("What do you think about", " my plan?"), ("I have never seen such a", " beautiful place."),
        ];
        var (total, cutBefore, survived, ended) = (0, 0, 0, 0);
        var slowest = TimeSpan.Zero;
        foreach (var who in new[] { "af_heart", "am_michael" })
        {
            foreach (var (start, rest) in sentences)
            {
                var whole = await SayAsync(start + rest);
                var (startLength, restLength) = ((await SayAsync(start)).Length, (await SayAsync(rest)).Length);

                // Cut where it is quietest near the end of the start, so no word is torn apart.
                var guess = (int)((long)whole.Length * startLength / (startLength + restLength));
                var cut = Enumerable.Range(-18, 37).Select(i => guess + (i * 160)).Where(p => p > 400 && p < whole.Length - 400)
                    .MinBy(p => whole.AsSpan(p - 240, 480).ToArray().Sum(s => s * s));
                float[][] thinking = [whole[..cut], whole[cut..]];
                total++;
                cutBefore += await CountTurnsAsync(thinking, null) == 2 ? 1 : 0;
                survived += await CountTurnsAsync(thinking, ending) == 1 ? 1 : 0;
                ended += await CountTurnsAsync([whole, whole], ending) == 2 ? 1 : 0;
                var clock = Stopwatch.StartNew();
                ending.GetEndProbability(whole);
                slowest = TimeSpan.FromMilliseconds(Math.Max(slowest.TotalMilliseconds, clock.Elapsed.TotalMilliseconds));
            }

            async Task<float[]> SayAsync(string text)
            {
                var sound = Resample((await voice.SynthesizeAsync(text, who, 1, Ct)).Samples);
                return sound[Array.FindIndex(sound, s => Math.Abs(s) > 0.01f)..(Array.FindLastIndex(sound, s => Math.Abs(s) > 0.01f) + 1)];
            }
        }

        var result = $"Of {total}: {cutBefore} thinking pauses cut without Smart Turn, {survived} survived with it, {ended} finished sentences ended in time. Slowest {slowest.TotalMilliseconds:F0} ms.";
        TestContext.Current.TestOutputHelper?.WriteLine(result);

        // It is a guess each time and the voice varies, so this only notices when something is wrong.
        Assert.True(cutBefore == total && survived >= total * 0.6 && ended >= total * 0.75, result);

        async Task<int> CountTurnsAsync(float[][] parts, ITurnEndDetector? judge)
        {
            float[] sound = [.. new float[16000], .. parts[0], .. new float[16000 * 3 / 2], .. parts[1], .. new float[16000 * 4]];
            var count = 0;
            await foreach (var _ in new Listener(new ListeningTests.Recording(sound.Chunk(1600)), detector, new(), ending: judge).ListenAsync(Ct))
            {
                count++;
            }

            return count;
        }
    }

    /// <summary>24 kHz to 16 kHz with a low-pass filter: plain skipping adds sounds that change the judgement.</summary>
    private static float[] Resample(float[] sound) =>
    [
        .. Enumerable.Range(0, sound.Length * 2 / 3).Select(i => i * 1.5).Select(p =>
            (float)Enumerable.Range((int)p - 24, 49).Where(k => k >= 0 && k < sound.Length).Sum(k =>
            {
                var distance = p - k;
                var wave = Math.Abs(distance) < 1e-9 ? 0.64 : Math.Sin(Math.PI * 0.64 * distance) / (Math.PI * distance);
                return sound[k] * wave * (0.5 + (0.5 * Math.Cos(Math.PI * distance / 25)));
            })),
    ];
}
