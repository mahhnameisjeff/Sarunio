using Sarunio.Core.Speech;

namespace Sarunio.Core.Tests;

public class MicrophoneTests
{
    private const int FrameSize = 512;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Samples that alternate between plus and minus, so their loudness is exactly this.</summary>
    private static float[] Tone(double seconds, double decibels) =>
        [.. Enumerable.Range(0, (int)(seconds * SpeechFormat.SampleRate)).Select(i => (float)Math.Pow(10, decibels / 20) * (i % 2 == 0 ? 1 : -1))];

    [Theory]
    [InlineData(-25, -65, SoundProblem.None)]
    [InlineData(-25, -34, SoundProblem.None)]
    [InlineData(-25, -31, SoundProblem.Noisy)]
    [InlineData(-25, -25, SoundProblem.Noisy)]
    [InlineData(-60, -85, SoundProblem.Quiet)]
    [InlineData(0, -50, SoundProblem.TooLoud)]
    [InlineData(0, -5, SoundProblem.Noisy)]
    public void Meter_ComparesTheVoiceWithTheNoise(double voice, double noise, SoundProblem expected)
    {
        var meter = new SoundMeter();
        Array.ForEach([.. Tone(1, noise).Chunk(FrameSize)], frame => meter.Add(frame, 0));
        Array.ForEach([.. Tone(1, voice).Chunk(FrameSize)], frame => meter.Add(frame, 1));

        var sound = meter.Review();

        Assert.Equal(expected, sound.Problem);
        Assert.Equal(noise, sound.Noise!.Value, 0.1);
    }

    [Fact]
    public void Meter_KeepsTheNoiseForTheNextTurn_AndForgetsTheVoice()
    {
        var meter = new SoundMeter();
        Array.ForEach([.. Tone(1, -60).Chunk(FrameSize)], frame => meter.Add(frame, 0));
        Array.ForEach([.. Tone(1, -20).Chunk(FrameSize)], frame => meter.Add(frame, 1));
        meter.StartAgain();

        Assert.Equal((null, SoundProblem.NoVoice), (meter.Review().Voice, meter.Review().Problem));

        // One door that slams changes nothing.
        Array.ForEach([.. Tone(0.2, -10).Chunk(FrameSize)], frame => meter.Add(frame, 0));
        Array.ForEach([.. Tone(1, -20).Chunk(FrameSize)], frame => meter.Add(frame, 1));
        Assert.Equal(40, meter.Review().Distance!.Value, 0.1);
    }

    /// <summary>Straight after the start nobody knows yet how noisy it is, and that is no reason to complain.</summary>
    [Fact]
    public void Meter_WithoutAnyNoiseHeard_DoesNotGuess()
    {
        var meter = new SoundMeter();
        Array.ForEach([.. Tone(1, -20).Chunk(FrameSize)], frame => meter.Add(frame, 1));

        Assert.Equal((null, SoundProblem.None), (meter.Review().Distance, meter.Review().Problem));
    }

    [Theory]
    [InlineData(-60d, -20d, SoundProblem.None)]
    [InlineData(-22d, -20d, SoundProblem.Noisy)]
    [InlineData(-60d, null, SoundProblem.NoVoice)]
    [InlineData(null, null, SoundProblem.NoSound)]
    public async Task Test_ListensToTheNoiseFirst_ThenToTheUser(double? noise, double? voice, SoundProblem expected)
    {
        // The detector takes positive samples at the start of a frame for speech, so noise begins with a negative one.
        float[] Noise(double seconds) => noise is { } level ? [.. Tone(seconds, level).Select(s => -s)] : new float[(int)(seconds * SpeechFormat.SampleRate)];
        float[] sound = [.. Noise(3), .. voice is { } loudness ? Tone(2, loudness) : Noise(2), .. Noise(30)];
        var (asked, frames) = (new List<int>(), 0);

        var result = await MicrophoneTest.RunAsync(new ListeningTests.Recording(sound.Chunk(700)), new ConversationTests.FakeEngines(), () => asked.Add(frames), _ => frames++, Ct);

        Assert.Equal(expected, result.Sound.Problem);
        Assert.InRange(Assert.Single(asked) * FrameSize / 16000.0, 2.2, 2.5);

        // It ends soon after the last word, or after twelve seconds when nobody speaks.
        Assert.InRange(frames * FrameSize / 16000.0, voice is null ? 14 : 6, voice is null ? 14.6 : 6.4);
        Assert.Equal(voice is null, result.Speech.Length == 0);
    }

    [Fact]
    public async Task Test_SomebodyWhoSpeaksTooEarly_IsNotTakenForNoise()
    {
        float[] sound = [.. Tone(1, -60).Select(s => -s), .. Tone(1, -20), .. Tone(1, -60).Select(s => -s), .. Tone(1.5, -20), .. Tone(3, -60).Select(s => -s)];

        var result = await MicrophoneTest.RunAsync(new ListeningTests.Recording(sound.Chunk(512)), new ConversationTests.FakeEngines(), ct: Ct);

        Assert.Equal(40, result.Sound.Distance!.Value, 0.5);
    }

    [Theory]
    [InlineData(-20d, -60d, "Hello there.", true, "Your microphone is good")]
    [InlineData(-20d, -60d, null, true, "Your microphone is good")]
    [InlineData(-20d, -60d, "", false, "Your voice arrives, but not the words")]
    [InlineData(-60d, -85d, "Hello there.", true, "Good enough")]
    [InlineData(-20d, -22d, "Thank you.", false, "Too much noise")]
    [InlineData(null, -60d, null, false, "Nobody was heard")]
    [InlineData(null, -100d, null, false, "The microphone is silent")]
    public void Verdict_SaysWhatIsWrong(double? voice, double? noise, string? understood, bool isGood, string title)
    {
        var verdict = MicrophoneTest.Describe(new SoundReview(voice, noise, 0), understood);

        Assert.Equal((isGood, title), (verdict.IsGood, verdict.Title));
        Assert.Equal(understood is { Length: > 0 }, verdict.Text.Contains($"Understood: “{understood}”"));
        Assert.Equal(voice is not null, verdict.Text.Contains(" dB above the noise."));
    }

    [Theory]
    [InlineData("Thank you.", true)]
    [InlineData("- Thank you.", true)]
    [InlineData("Thank you very much. Thank you.", true)]
    [InlineData("Thanks for watching!", true)]
    [InlineData("Paldies!", true)]
    [InlineData("Paldies! Paldies!", true)]
    [InlineData("Thank you, Emma.", false)]
    [InlineData("Yes, thank you.", false)]
    [InlineData("Thankyou notes", false)]
    [InlineData("Tackle it.", false)]
    [InlineData("", false)]
    public void Transcripts_KnowWhatIsWrittenForNoise(string text, bool expected) => Assert.Equal(expected, TranscriptCleaner.IsOnlyThanks(text));
}
