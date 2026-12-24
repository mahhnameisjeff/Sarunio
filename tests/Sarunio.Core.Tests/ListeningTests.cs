using Sarunio.Core.Audio;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

[Collection(RealModels.Name)]
public class ListeningTests
{
    /// <summary>10 ms per frame keeps the numbers readable.</summary>
    private const int FrameSize = 160;

    private static readonly ListeningSettings Settings = new()
    {
        EndOfSpeechDelay = TimeSpan.FromMilliseconds(500),
        PreRoll = TimeSpan.FromMilliseconds(300),
        MinSpeech = TimeSpan.FromMilliseconds(50),
        ReleaseTail = TimeSpan.FromMilliseconds(100),
    };

    private TurnDetector _detector = new(Settings, FrameSize);
    private readonly List<(TurnEvent Event, int Time)> _events = [];
    private int _time;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Feeds frames whose samples hold their own time, so a turn shows exactly what it contains.</summary>
    private void Feed(int milliseconds, float probability)
    {
        for (var end = _time + milliseconds; _time < end; _time += 10)
        {
            var result = _detector.Add([.. Enumerable.Repeat((float)_time, FrameSize)], probability);
            if (result != TurnEvent.None)
            {
                _events.Add((result, _time));
            }
        }
    }

    private void Speak(int milliseconds) => Feed(milliseconds, 0.9f);

    private void Pause(int milliseconds) => Feed(milliseconds, 0.1f);

    [Fact]
    public void HandsFree_KeepsTheSoundBeforeSpeechWasNoticed()
    {
        Pause(1000);
        Speak(600);
        Pause(800);

        Assert.Equal([TurnEvent.Started, TurnEvent.Finished], _events.Select(e => e.Event));
        Assert.Equal(700, _detector.Turn[0]);
        Assert.InRange(_detector.Turn[^1], 1600, 1900);
    }

    [Theory]
    [InlineData(500, 1)]
    [InlineData(520, 2)]
    public void HandsFree_OnlyALongerPauseThanConfiguredEndsTheTurn(int pause, int turns)
    {
        Speak(400);
        Pause(pause);
        Speak(400);
        Pause(800);

        Assert.Equal(turns, _events.Count(e => e.Event == TurnEvent.Finished));
    }

    /// <summary>The end may come after 500 ms, or after 2500 ms when the turn sounds unfinished.</summary>
    [Theory]
    [InlineData(true, 1000, 2)]
    [InlineData(false, 1000, 1)]
    [InlineData(false, 2500, 1)]
    [InlineData(false, 2520, 2)]
    public void HandsFree_WaitsLongerWhenTheTurnSoundsUnfinished(bool isFinished, int pause, int turns)
    {
        var asked = new List<float[]>();
        _detector = new(Settings, FrameSize, turn =>
        {
            asked.Add(turn);
            return isFinished;
        });
        Speak(400);
        Pause(pause);
        Speak(400);
        Pause(3000);

        Assert.Equal(turns, _events.Count(e => e.Event == TurnEvent.Finished));

        // Once per pause, with everything said so far and a short silence.
        Assert.Equal(2, asked.Count);
        Assert.Equal((0, 490), ((int)asked[0][0], (int)asked[0][^1]));
    }

    [Fact]
    public void ClicksAndTheTalkButton_NeverAskWhetherTheTurnIsFinished()
    {
        _detector = new(Settings, FrameSize, _ => throw new InvalidOperationException("Nobody should ask."));
        Speak(30);
        Pause(1000);
        Assert.Empty(_events);

        _detector.IsButtonDown = true;
        Speak(300);
        Pause(1000);
        _detector.IsButtonDown = false;
        Pause(500);
        Assert.Single(_events, e => e.Event == TurnEvent.Finished);
    }

    [Fact]
    public void HandsFree_QuietWordEndingsAreNotAPause()
    {
        Speak(300);
        Feed(1000, 0.4f);
        Speak(300);
        Pause(800);

        Assert.Single(_events, e => e.Event == TurnEvent.Finished);
    }

    [Fact]
    public void HandsFree_IgnoresClicks_AndKeepsTheStartOfWhatFollows()
    {
        Pause(500);
        Speak(30);
        Pause(1000);
        Assert.Empty(_events);

        Speak(400);
        Pause(800);
        Assert.Equal(1230, _detector.Turn[0]);
    }

    [Fact]
    public void TalkButton_IncludesTheMomentBeforeAndAfter_AndNeverCutsAPause()
    {
        _detector.HandsFree = false;
        Speak(1000);
        Assert.Empty(_events);

        _detector.IsButtonDown = true;
        Speak(300);
        Pause(3000);
        Speak(300);
        _detector.IsButtonDown = false;
        Speak(400);

        Assert.Equal([TurnEvent.Started, TurnEvent.Finished], _events.Select(e => e.Event));
        Assert.Equal(700, _detector.Turn[0]);
        Assert.InRange(_detector.Turn[^1], 4690, 4710);
    }

    [Fact]
    public void TalkButton_WithoutSpeech_GivesNothing()
    {
        _detector.IsButtonDown = true;
        Pause(1000);
        _detector.IsButtonDown = false;
        Pause(1000);

        Assert.Empty(_events);
    }

    [Theory]
    [InlineData(" Hello there. ", "Hello there.")]
    [InlineData("(bubble popping)", "")]
    [InlineData("[BLANK_AUDIO]", "")]
    [InlineData("*sighs* I see. (door closes)", "I see.")]
    [InlineData("♪ la la la ♪", "")]
    [InlineData(" . . .", "")]
    [InlineData("", "")]
    public void Transcripts_KeepOnlyWords(string text, string expected) => Assert.Equal(expected, TranscriptCleaner.Clean(text));

    [Fact]
    public async Task Listener_RegroupsBlocks_ReportsLevelAndSpeech()
    {
        // Loud samples count as speech. The block size does not match the frame size on purpose.
        float[] sound = [.. new float[16000], .. Enumerable.Repeat(0.8f, 16000), .. new float[16000]];
        var listener = new Listener(new Recording(sound.Chunk(700)), new LoudnessDetector(), Settings);
        var started = 0;
        var loudest = 0f;
        listener.SpeechStarted += () => started++;
        listener.LevelChanged += level => loudest = Math.Max(loudest, level);

        var turns = new List<float[]>();
        await foreach (var turn in listener.ListenAsync(Ct))
        {
            turns.Add(turn);
        }

        Assert.Equal((1, 0.8f), (started, loudest));
        Assert.Equal(16000, Assert.Single(turns).Count(s => s == 0.8f));
    }

    [Fact]
    public async Task Listener_IgnoresEverythingWhilePaused()
    {
        float[] sound = [.. Enumerable.Repeat(0.8f, 16000), .. new float[16000]];
        var listener = new Listener(new Recording(sound.Chunk(512)), new LoudnessDetector(), Settings) { IsPaused = true };

        await foreach (var _ in listener.ListenAsync(Ct))
        {
            Assert.Fail("Nothing should be heard.");
        }
    }

    /// <summary>Says sentences with the real voice, and checks that the real detector and recogniser hear them completely.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealSpeech_WithPauses_IsHeardCompletely()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        var stt = library.Entries.Where(e => e.Role == ModelRole.Stt && File.Exists(e.Source.Path)).MinBy(e => new FileInfo(e.Source.Path!).Length);
        var tts = VoiceSelection.FindModel(new() { Engine = "kokoro" }, library.Entries);
        Assert.SkipWhen(stt is null || tts?.Backend != "kokoro", "The library needs a whisper and a Kokoro model.");
        await using var models = new ModelManager(backends);
        Assert.SkipWhen(!File.Exists(backends.ForRole(ModelRole.Vad).OfType<IVadBackendFactory>().Single().BuiltInModelPath), "Silero is not installed.");
        var voice = (await models.LoadVoiceAsync(tts, Ct)).Engine;

        async Task<float[]> Say(string text)
        {
            var audio = Speaker.SetPauses(await voice.SynthesizeAsync(text, "af_heart", 1, Ct), "");
            var speech = audio.Samples.AsSpan(0, audio.Samples.Length - (audio.SampleRate / 4)).ToArray();

            // 24 kHz to 16 kHz by linear interpolation is good enough for speech.
            return [.. Enumerable.Range(0, speech.Length * 2 / 3).Select(i => i * 1.5).Select(p =>
                speech[(int)p] + ((float)(p - (int)p) * (speech[Math.Min((int)p + 1, speech.Length - 1)] - speech[(int)p])))];
        }

        float[] sound =
        [
            .. new float[16000], .. await Say("Seven guards stood at the gate"), .. new float[16000 * 6 / 10], .. await Say("and nobody saw the thief."),
            .. new float[16000 * 2], .. await Say("Give me the silver key."), .. new float[16000 * 2],
        ];
        var detector = await models.LoadDetectorAsync(Ct);
        var engine = (await models.LoadSpeechToTextAsync(stt, Ct)).Engine;
        var heard = new List<string>();
        await foreach (var turn in new Listener(new Recording(sound.Chunk(640)), detector, new()).ListenAsync(Ct))
        {
            heard.Add((await engine.TranscribeAsync(turn, "en", Ct)).Text);
        }

        Assert.Equal(2, heard.Count);
        Assert.Matches("(?i)^(seven|7) guards.*thief", heard[0]);
        Assert.Matches("(?i)^give me.*key", heard[1]);

        // Some models write "Thank you." for silence.
        var silence = (await engine.TranscribeAsync(new float[16000], "en", Ct)).Text;
        Assert.True(silence.Length == 0 || TranscriptCleaner.IsOnlyThanks(silence), silence);
    }

    /// <summary>
    /// The character speaks through loudspeakers in a room with echo, and the microphone hears it. It must not
    /// interrupt itself, but a person talking over it must.
    /// </summary>
    [Theory]
    [Trait("Category", "Gpu")]
    [InlineData(0.15f)]
    [InlineData(0.35f)]
    public async Task RealVoices_ThroughLoudspeakers_OnlyTheUserInterrupts(float echoLoudness)
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        var tts = library.Entries.FirstOrDefault(e => e.Backend == "kokoro" && File.Exists(e.Source.Path));
        Assert.SkipWhen(tts is null, "The library needs a Kokoro model.");
        await using var models = new ModelManager(backends);
        var voice = (await models.LoadVoiceAsync(tts, Ct)).Engine;
        async Task<float[]> Say(string text, string who)
        {
            var samples = (await voice.SynthesizeAsync(text, who, 1, Ct)).Samples;
            return [.. Enumerable.Range(0, samples.Length * 2 / 3).Select(i => samples[i * 3 / 2])];
        }

        var character = await Say("The docks belong to the Gull family. They own the water, the ships, and the men who keep the gate. "
            + "If you want to get through, you pay them first, and you never ask where the crates come from.", "af_heart");
        var user = await Say("Wait, stop. I need to tell you something.", "am_michael");
        var userStart = 16000 * 7;
        var heard = new float[character.Length];
        for (var i = 0; i < heard.Length; i++)
        {
            // 80 ms of device and air, then three reflections from the walls.
            foreach (var (delay, loudness) in new[] { (1280, 1f), (1800, 0.5f), (2900, 0.3f), (4600, 0.15f) })
            {
                heard[i] += i >= delay ? character[i - delay] * loudness * echoLoudness : 0;
            }

            heard[i] += i >= userStart && i - userStart < user.Length ? user[i - userStart] : 0;
        }

        Assert.True(heard.Length > userStart + user.Length, "The character has to speak longer than the user.");
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var guard = new EchoGuard(time);
        var position = 0;
        IEnumerable<float[]> Play()
        {
            foreach (var block in heard.Chunk(160))
            {
                guard.AddPlayed(character.AsSpan(position, block.Length));
                position += block.Length;
                time.Advance(TimeSpan.FromMilliseconds(10));
                yield return block;
            }
        }

        var starts = new List<double>();
        var listener = new Listener(new Recording(Play()), await models.LoadDetectorAsync(Ct), new(), guard);
        listener.SpeechStarted += () => starts.Add((position - userStart) / 16000.0);
        await foreach (var _ in listener.ListenAsync(Ct))
        {
            // Only the moments when speech is noticed matter here.
        }

        Assert.True(starts.Count > 0 && starts[0] is > 0 and < 1.2, $"Noticed {string.Join(", ", starts.Select(s => $"{s:F2}"))} s after the user started");
    }

    internal sealed class Recording(IEnumerable<float[]> blocks) : IAudioInput
    {
        public async IAsyncEnumerable<float[]> CaptureAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var block in blocks)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return block;
            }
        }
    }

    private sealed class LoudnessDetector : IVoiceActivityDetector
    {
        public int FrameSize => 512;

        public Task LoadAsync(string modelPath, CancellationToken ct) => Task.CompletedTask;

        public float GetSpeechProbability(ReadOnlySpan<float> frame) => frame[^1];

        public void Reset()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
