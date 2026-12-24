using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;
using Sarunio.Core.Audio;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;

namespace Sarunio.Core.Tests;

public sealed class SteadyInputTests : IAsyncDisposable
{
    private readonly FakeTimeProvider _time = new();
    private readonly Mics _mics = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<float> _heard = [];
    private Task _listening = Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await PassAsync(4);
        await _listening.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _stop.Dispose();
    }

    private void Listen() => _listening = Task.Run(async () =>
    {
        await foreach (var block in new SteadyInput(_mics, _time).CaptureAsync(_stop.Token))
        {
            lock (_heard)
            {
                _heard.AddRange(block);
            }
        }
    });

    /// <summary>Lets time go by in small steps, so that whoever waits gets to act in between.</summary>
    private async Task PassAsync(double seconds)
    {
        for (var step = 0; step < seconds * 10; step++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(2, CancellationToken.None);
        }
    }

    private (int Sound, double SecondsOfSilence) Heard()
    {
        lock (_heard)
        {
            return (_heard.Count(s => s != 0), _heard.Count(s => s == 0) / (double)SpeechFormat.SampleRate);
        }
    }

    private Task OpenedAsync(int times) => Until(() => _mics.Opened.Count >= times);

    private static async Task Until(Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string what = "")
    {
        for (var tries = 0; !condition(); tries++)
        {
            Assert.True(tries < 1000, $"Never happened: {what}");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Sound_ComesThroughUnchanged()
    {
        Listen();
        await OpenedAsync(1);

        for (var blocks = 1; blocks <= 50; blocks++)
        {
            // Only then does time go by. On a slow machine it would run ahead of the sound, and that is a gap.
            _mics.Opened[0].Say(1600);
            await Until(() => Heard().Sound == blocks * 1600);
            _time.Advance(TimeSpan.FromMilliseconds(100));
        }

        Assert.Equal((50 * 1600, 0), Heard());
        Assert.Single(_mics.Opened);
    }

    [Fact]
    public async Task MicrophoneThatGoesQuiet_IsReplacedBySilence_AndOpenedAgain()
    {
        Listen();
        await OpenedAsync(1);
        _mics.Opened[0].Say(100);
        await Until(() => Heard().Sound == 100);

        // A turn can end now.
        await PassAsync(1.5);
        Assert.InRange(Heard().SecondsOfSilence, 1, 1.6);
        Assert.Single(_mics.Opened);

        await PassAsync(1);
        await OpenedAsync(2);
        Assert.True(_mics.Opened[0].IsClosed);

        _mics.Opened[1].Say(200);
        await Until(() => Heard().Sound == 300);
        Assert.Contains(RunNotes.Read().Waits, w => w.What == "The microphone delivered nothing, so it was opened again");
        Assert.Contains(RunNotes.Read().Waits, w => w.What.StartsWith("The microphone delivered nothing for 2.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeviceThatNeverDelivers_IsAskedLessAndLess()
    {
        Listen();
        await OpenedAsync(1);
        await PassAsync(4);
        Assert.Equal((0, 0), Heard());

        // After 5, 15 and 35 seconds.
        await PassAsync(36);
        Assert.InRange(_mics.Opened.Count, 3, 4);
        Assert.InRange(Heard().SecondsOfSilence, 32, 40);
    }

    [Fact]
    public async Task FirstFailure_IsReportedAtOnce()
    {
        _mics.Failure = new EngineException("No microphone.") { IsSoundProblem = true };
        Listen();

        Assert.True((await Assert.ThrowsAsync<EngineException>(() => _listening)).IsSoundProblem);
        Assert.Equal(1, _mics.Asked);
    }

    [Fact]
    public async Task UnpluggedMicrophone_IsReportedAtOnce()
    {
        Listen();
        await OpenedAsync(1);
        _mics.Opened[0].Say(100);
        _mics.Opened[0].Fail(new EngineException("Unplugged."));

        Assert.Equal("Unplugged.", (await Assert.ThrowsAsync<EngineException>(() => _listening)).Message);
        Assert.Equal(1, _mics.Asked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeadsetThatReconnects_IsTriedForAWhile(bool comesBack)
    {
        Listen();
        await OpenedAsync(1);
        _mics.Opened[0].Say(100);
        await Until(() => Heard().Sound == 100);
        _mics.Failure = new EngineException("Gone.");
        await PassAsync(6);
        Assert.False(_listening.IsCompleted);
        Assert.True(_mics.Asked > 2);

        if (comesBack)
        {
            _mics.Failure = null;
            await PassAsync(2);
            await OpenedAsync(2);
            _mics.Opened[1].Say(100);
            await Until(() => Heard().Sound == 200);
        }
        else
        {
            await PassAsync(12);
            Assert.Equal("Gone.", (await Assert.ThrowsAsync<EngineException>(() => _listening)).Message);
        }
    }

    [Fact]
    public async Task DriverThatNeverLetsGo_DoesNotKeepTheConversationOpen()
    {
        _mics.IsStuck = true;
        Listen();
        await OpenedAsync(1);
        _mics.Opened[0].Say(100);
        await Until(() => Heard().Sound == 100);

        await _stop.CancelAsync();
        await PassAsync(1);
        Assert.False(_listening.IsCompleted);
        await PassAsync(3);
        await Until(() => _listening.IsCompleted);
    }

    /// <summary>Counts how often it is opened, and gives each time its own stream.</summary>
    private sealed class Mics : IAudioInput
    {
        private readonly List<Opening> _opened = [];
        private int _asked;

        public Exception? Failure { get; set; }

        /// <summary>Closing it takes for ever.</summary>
        public bool IsStuck { get; set; }

        public int Asked => Volatile.Read(ref _asked);

        public IReadOnlyList<Opening> Opened
        {
            get
            {
                lock (_opened)
                {
                    return [.. _opened];
                }
            }
        }

        public async IAsyncEnumerable<float[]> CaptureAsync([EnumeratorCancellation] CancellationToken ct)
        {
            Interlocked.Increment(ref _asked);
            if (Failure is { } failure)
            {
                throw failure;
            }

            var opening = new Opening();
            lock (_opened)
            {
                _opened.Add(opening);
            }

            try
            {
                await foreach (var block in opening.ReadAsync(ct))
                {
                    yield return block;
                }
            }
            finally
            {
                opening.IsClosed = true;
                if (IsStuck)
                {
                    await Task.Delay(Timeout.Infinite, CancellationToken.None);
                }
            }
        }
    }

    private sealed class Opening
    {
        private readonly Channel<float[]> _blocks = Channel.CreateUnbounded<float[]>();

        public volatile bool IsClosed;

        public void Say(int samples) => _blocks.Writer.TryWrite([.. Enumerable.Repeat(0.5f, samples)]);

        public void Fail(Exception error) => _blocks.Writer.TryComplete(error);

        public IAsyncEnumerable<float[]> ReadAsync(CancellationToken ct) => _blocks.Reader.ReadAllAsync(ct);
    }
}
