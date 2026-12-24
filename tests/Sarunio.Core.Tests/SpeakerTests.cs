using System.Runtime.InteropServices;
using System.Threading.Channels;
using Sarunio.Core.Audio;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

public class SpeakerTests
{
    private const int Rate = 1000;

    private readonly FakeOutput _output = new();
    private readonly FakeVoice _voice = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async IAsyncEnumerable<string> Sentences(params string[] sentences)
    {
        foreach (var sentence in sentences)
        {
            await Task.Yield();
            yield return sentence;
        }
    }

    [Fact]
    public async Task Speak_PlaysEverySentenceInOrder_AndClosesTheDevice()
    {
        var started = new List<string>();

        Assert.True(await new Speaker(_output).SpeakAsync(_voice, Sentences("One.", "Two.", "Three."), "v", 1, started.Add, Ct));

        Assert.Equal(["One.", "Two.", "Three."], started);
        Assert.Equal(3, _output.Played);
        Assert.True(_output.Closed);
    }

    [Fact]
    public async Task Voice_GetsSpeakableWords_WhileTheTextShownStaysAsWritten()
    {
        var started = new List<string>();
        var speaker = new Speaker(_output) { Speakable = new Speakable([new("Ys", "Eess")]) };

        Assert.True(await speaker.SpeakAsync(_voice, Sentences("W-hen?", "To Ys."), "v", 1, started.Add, Ct));

        Assert.Equal(["When?", "To Eess."], _voice.Texts);
        Assert.Equal(["W-hen?", "To Ys."], started);
    }

    [Fact]
    public async Task Manner_IsAskedForEachSentence()
    {
        var manner = "calm";
        var heard = new List<string?>();
        _voice.Heard = heard;
        var speaking = new Speaker(_output).SpeakAsync(_voice, Sentences("One.", "Two."), "v", 1, s => manner = "scared", Ct, () => manner);

        Assert.True(await speaking);
        Assert.Equal("calm", heard[0]);
    }

    [Fact]
    public async Task Stop_SilencesAtOnce_AndTheSpeakerCanBeUsedAgain()
    {
        _output.Hold = true;
        var speaker = new Speaker(_output);
        var started = new TaskCompletionSource();
        var endless = Channel.CreateUnbounded<string>();
        endless.Writer.TryWrite("One.");
        var speaking = speaker.SpeakAsync(_voice, endless.Reader.ReadAllAsync(Ct), "v", 1, _ => started.TrySetResult(), Ct);
        await started.Task.WaitAsync(Ct);

        speaker.StopSpeaking();

        Assert.True(_output.Cleared);
        Assert.False(await speaking.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        _output.Hold = false;
        Assert.True(await speaker.SpeakAsync(_voice, Sentences("Two."), "v", 1, null, Ct));
        speaker.StopSpeaking();
    }

    [Fact]
    public async Task Stop_DoesNotWaitForASentenceBeingPrepared()
    {
        _voice.Block = new TaskCompletionSource();
        var speaker = new Speaker(_output);
        var speaking = speaker.SpeakAsync(_voice, Sentences("One."), "v", 1, null, Ct);
        await _voice.Asked.Task.WaitAsync(Ct);

        speaker.StopSpeaking();

        Assert.False(await speaking.WaitAsync(TimeSpan.FromSeconds(5), Ct));
    }

    [Fact]
    public async Task Cancelling_ThrowsLikeEverythingElse()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _output.Hold = true;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new Speaker(_output).SpeakAsync(_voice, Sentences("One."), "v", 1, _ => cancel.Cancel(), cancel.Token));
    }

    [Fact]
    public async Task EngineProblems_ReachTheCaller()
    {
        _voice.Failure = new EngineException("no voice");

        Assert.Equal("no voice", (await Assert.ThrowsAsync<EngineException>(() =>
            new Speaker(_output).SpeakAsync(_voice, Sentences("One."), "v", 1, null, Ct))).Message);
        Assert.True(_output.Closed);
    }

    [Theory]
    [InlineData("Stop.", 250)]
    [InlineData("First,", 100)]
    public void SetPauses_ReplacesSilenceAroundTheSpeech(string sentence, int pause)
    {
        var samples = new float[900];
        samples.AsSpan(400, 100).Fill(0.5f);

        var audio = Speaker.SetPauses(new SpeechAudio(samples, Rate), sentence);

        Assert.InRange(audio.Samples.Length, 100 + pause, 145 + pause);
        Assert.Equal(100, audio.Samples.Count(s => s == 0.5f));
        Assert.InRange(Array.IndexOf(audio.Samples, 0.5f), 0, 20);
    }

    private static float[] Read(AudioQueue queue, int count)
    {
        var buffer = new byte[count * sizeof(float)];
        Assert.Equal(buffer.Length, queue.Read(buffer));
        return MemoryMarshal.Cast<byte, float>(buffer).ToArray();
    }

    [Fact]
    public async Task Queue_JoinsClipsWithoutGaps_ThenIsSilent()
    {
        var queue = new AudioQueue(Rate, TimeSpan.Zero);
        var first = queue.Enqueue(new SpeechAudio([1, 1, 1], Rate), null);
        var second = queue.Enqueue(new SpeechAudio([2, 2], Rate), null);

        Assert.Equal([1, 1], Read(queue, 2));
        Assert.False(first.IsCompleted);
        Assert.Equal([1, 2, 2, 0, 0], Read(queue, 5));
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task Queue_ClearFadesOutWithin5Milliseconds()
    {
        var queue = new AudioQueue(Rate, TimeSpan.Zero);
        var playing = queue.Enqueue(new SpeechAudio([.. Enumerable.Repeat(1f, 500)], Rate), null);
        Read(queue, 10);

        queue.Clear();

        var after = Read(queue, 100);
        Assert.True(after[0] is > 0 and < 1);
        Assert.All(after.Skip(5), s => Assert.Equal(0, s));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => playing);
    }

    [Fact]
    public async Task Place_IsWhereTheVoiceIsHeard()
    {
        var speaker = new Speaker(_output);
        await speaker.SpeakAsync(_voice, Sentences("One."), "v", 1, null, Ct);
        Assert.Null(_output.Place);

        speaker.Place = new SoundPlace();
        await speaker.SpeakAsync(_voice, Sentences("Two."), "v", 1, null, Ct);
        Assert.Same(speaker.Place, _output.Place);
    }

    [Theory]
    [InlineData(1, 0, 1, 1)]
    [InlineData(0.5, 0, 0.5, 0.5)]
    [InlineData(1, 1, 0.3, 1)]
    [InlineData(1, -1, 1, 0.3)]
    [InlineData(0.5, 0.5, 0.325, 0.5)]
    [InlineData(0, 1, 0, 0)]
    [InlineData(7, -9, 1, 0.3)]
    [InlineData(-1, 0, 0, 0)]
    public void Place_ReachesBothEars(double volume, double side, float left, float right)
    {
        var place = new SoundPlace();
        place.Move(volume, side);
        Assert.Equal(left, place.Heard.Left, 0.001f);
        Assert.Equal(right, place.Heard.Right, 0.001f);
    }

    [Fact]
    public void Queue_WithAPlace_HasASoundForEachEar()
    {
        var place = new SoundPlace();
        place.Move(1, 1);
        var queue = new AudioQueue(Rate, TimeSpan.Zero, place: place);
        Assert.Equal(1, new AudioQueue(Rate, TimeSpan.Zero).WaveFormat.Channels);
        Assert.Equal(2, queue.WaveFormat.Channels);
        _ = queue.Enqueue(new SpeechAudio([1, 0.5f], Rate), null);

        Assert.Equal([0.3f, 1, 0.15f, 0.5f, 0, 0], Read(queue, 6).Select(s => MathF.Round(s, 3)));
    }

    [Fact]
    public void Queue_FollowsAPlaceThatMoves_WithoutAJump()
    {
        var place = new SoundPlace();
        var queue = new AudioQueue(Rate, TimeSpan.Zero, place: place);
        _ = queue.Enqueue(new SpeechAudio([.. Enumerable.Repeat(1f, 1000)], Rate), null);
        Assert.All(Read(queue, 20), s => Assert.Equal(1, s, 0.001f));

        place.Move(0.2, -1);
        var after = Read(queue, 800);
        var left = after.Where((_, i) => i % 2 == 0).Prepend(1).ToList();
        Assert.All(left.Zip(left.Skip(1)), p => Assert.InRange(p.First - p.Second, 0, 0.05f));
        Assert.Equal(0.2f, after[^2], 0.01f);
        Assert.Equal(0.06f, after[^1], 0.01f);
    }

    [Fact]
    public async Task Queue_BrokenDevice_FailsWaitingAndLaterAudio()
    {
        var queue = new AudioQueue(Rate, TimeSpan.Zero);
        var waiting = queue.Enqueue(new SpeechAudio([1], Rate), null);

        queue.Fail(new EngineException("unplugged"));

        await Assert.ThrowsAsync<EngineException>(() => waiting);
        await Assert.ThrowsAsync<EngineException>(() => queue.Enqueue(new SpeechAudio([1], Rate), null));
    }

    private sealed class FakeVoice : ITextToSpeech
    {
        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource? Block { get; set; }

        public Exception? Failure { get; set; }

        public IReadOnlyList<VoiceInfo> Voices => [new("v", "V", "en-US")];

        public int SampleRate => Rate;

        public Task LoadAsync(string modelPath, CancellationToken ct) => Task.CompletedTask;

        public List<string?>? Heard { get; set; }

        public bool FollowsManner => true;

        public Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, string? manner, CancellationToken ct)
        {
            Heard?.Add(manner);
            return SynthesizeAsync(text, voiceId, speed, ct);
        }

        public List<string> Texts { get; } = [];

        public async Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, CancellationToken ct)
        {
            Texts.Add(text);
            Asked.TrySetResult();
            await (Block?.Task ?? Task.CompletedTask);
            return Failure is { } failure ? throw failure : new SpeechAudio([0.5f, 0.5f], Rate);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeOutput : IAudioOutput, IAudioSession
    {
        private readonly List<TaskCompletionSource> _held = [];

        public bool Hold { get; set; }

        public int Played { get; private set; }

        public bool Cleared { get; private set; }

        public bool Closed { get; private set; }

        public SoundPlace? Place { get; private set; }

        public Task<IAudioSession> OpenAsync(int sampleRate, CancellationToken ct, SoundPlace? place = null)
        {
            Place = place;
            return Task.FromResult<IAudioSession>(this);
        }

        public Task Enqueue(SpeechAudio audio, Action? started = null)
        {
            Played++;
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _held.Add(finished);
            if (!Hold)
            {
                finished.SetResult();
            }

            started?.Invoke();
            return finished.Task;
        }

        public void Clear()
        {
            Cleared = true;
            _held.ForEach(h => h.TrySetCanceled());
        }

        public ValueTask DisposeAsync()
        {
            Closed = true;
            return ValueTask.CompletedTask;
        }
    }
}
