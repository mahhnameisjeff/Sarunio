using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;

namespace Sarunio.Core.Audio;

/// <summary>
/// Keeps time going when a microphone delivers nothing. Windows does not say when that happens, for example with a
/// Bluetooth headset, and a turn only ends after some more sound: the conversation would go on listening for as long as it
/// lasts. So silence takes the place of what is missing, and the microphone is opened again.
/// </summary>
internal sealed class SteadyInput(IAudioInput input, TimeProvider? time = null) : IAudioInput
{
    private const string Area = "Microphone";

    /// <summary>A microphone that works delivers something every few hundredths of a second, also in a silent room.</summary>
    internal static readonly TimeSpan LongestGap = TimeSpan.FromMilliseconds(500);

    /// <summary>Without sound for so long, the microphone is opened again.</summary>
    internal static readonly TimeSpan ReopenAfter = TimeSpan.FromSeconds(2);

    /// <summary>A Bluetooth headset takes a few seconds to start. Doubled each time it was not enough, because some devices never deliver.</summary>
    internal static readonly TimeSpan StartTime = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan LongestStartTime = TimeSpan.FromMinutes(1);

    /// <summary>Opening again may fail while a headset reconnects. After that, the microphone counts as gone.</summary>
    internal static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(100);

    /// <summary>More makes no difference to a turn, and after the PC has slept it would be hours.</summary>
    private static readonly TimeSpan MostSilence = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async IAsyncEnumerable<float[]> CaptureAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var recording = new Recording(input, _time, ct);
        try
        {
            var openedAt = _time.GetTimestamp();
            var (lastSound, filledUntil) = (openedAt, openedAt);
            var patience = StartTime;
            var (hasSound, isReopened) = (false, false);
            long? failingSince = null;
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                // What was recorded always comes first, also when whoever listens was busy for a while.
                if (recording.Blocks.TryRead(out var block))
                {
                    if (filledUntil != lastSound)
                    {
                        NoteGap(_time.GetElapsedTime(lastSound));
                    }

                    lastSound = filledUntil = _time.GetTimestamp();
                    (hasSound, isReopened, failingSince, patience) = (true, false, null, ReopenAfter);
                    yield return block;
                    continue;
                }

                if (recording.Blocks.Completion is { IsCompleted: true } end)
                {
                    failingSince ??= _time.GetTimestamp();
                    if (!end.IsFaulted || !isReopened || _time.GetElapsedTime(failingSince.Value) >= GiveUpAfter)
                    {
                        ct.ThrowIfCancellationRequested();

                        // Its own error, which says what the user can do.
                        await end.ConfigureAwait(false);
                        yield break;
                    }

                    DebugLog.Write(Area, "It could not be opened again yet", end.Exception.InnerException?.Message ?? "");
                    await Task.Delay(RetryAfter, _time, ct).ConfigureAwait(false);
                    recording = new Recording(input, _time, ct);
                    openedAt = _time.GetTimestamp();
                }

                if (_time.GetElapsedTime(lastSound) >= (hasSound ? LongestGap : StartTime))
                {
                    var missing = TimeSpan.FromTicks(Math.Min(_time.GetElapsedTime(filledUntil).Ticks, MostSilence.Ticks));
                    filledUntil = _time.GetTimestamp();
                    yield return new float[(int)(missing.TotalSeconds * SpeechFormat.SampleRate)];
                }

                if (_time.GetElapsedTime(Math.Max(lastSound, openedAt)) >= patience)
                {
                    DebugLog.Write(Area, string.Create(CultureInfo.InvariantCulture, $"No sound for {_time.GetElapsedTime(lastSound).TotalSeconds:F1} s, so it is opened again"));
                    if (!isReopened)
                    {
                        RunNotes.AddWait("The microphone delivered nothing, so it was opened again");
                    }

                    // Not waited for: a driver that is stuck may never let go of it.
                    _ = recording.CloseAsync();
                    recording = new Recording(input, _time, ct);
                    (openedAt, isReopened) = (_time.GetTimestamp(), true);
                    patience = patience == ReopenAfter ? StartTime : TimeSpan.FromTicks(Math.Min(patience.Ticks * 2, LongestStartTime.Ticks));
                }

                await recording.WaitAsync(Step, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            await recording.CloseAsync().ConfigureAwait(false);
        }
    }

    private static void NoteGap(TimeSpan gap)
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"The microphone delivered nothing for {gap.TotalSeconds:F1} s");
        DebugLog.Write(Area, text);
        RunNotes.AddWait(text);
    }

    /// <summary>The microphone, opened once.</summary>
    private sealed class Recording
    {
        private static readonly TimeSpan ClosingTime = TimeSpan.FromSeconds(3);

        private readonly Channel<float[]> _blocks = Channel.CreateUnbounded<float[]>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        private readonly CancellationTokenSource _stop;
        private readonly TimeProvider _time;
        private readonly Task _recording;
        private Task<bool>? _more;

        public Recording(IAudioInput input, TimeProvider time, CancellationToken ct)
        {
            _time = time;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _recording = Task.Run(() => RecordAsync(input, _stop.Token), CancellationToken.None);
        }

        public ChannelReader<float[]> Blocks => _blocks.Reader;

        /// <summary>Until there is something to read, it has ended, or the time is up.</summary>
        public async Task WaitAsync(TimeSpan longest, CancellationToken ct)
        {
            _more ??= _blocks.Reader.WaitToReadAsync(CancellationToken.None).AsTask();
            await ((Task)_more.WaitAsync(longest, _time, ct)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _more = _more.IsCompleted ? null : _more;
        }

        public async Task CloseAsync()
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            await _recording.WaitAsync(ClosingTime, _time).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (_recording.IsCompleted)
            {
                _stop.Dispose();
            }
        }

        private async Task RecordAsync(IAudioInput input, CancellationToken ct)
        {
            try
            {
                await foreach (var block in input.CaptureAsync(ct).ConfigureAwait(false))
                {
                    _blocks.Writer.TryWrite(block);
                }

                _blocks.Writer.TryComplete();
            }
            catch (Exception e)
            {
                // Closed on purpose, so nobody looks at the error any more.
                _blocks.Writer.TryComplete(ct.IsCancellationRequested ? null : e);
            }
        }
    }
}
