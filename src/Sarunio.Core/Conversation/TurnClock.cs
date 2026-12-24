using System.Globalization;
using Sarunio.Core.Models;

namespace Sarunio.Core.Conversation;

/// <summary>
/// Where the time went between the user's last word and the character's first one, step by step. One line in the debug log
/// for each reply; when it took long, also a note for <see cref="Setup.PcReport"/>.
/// </summary>
/// <param name="started">When the user let go of the button or stopped speaking, as a timestamp.</param>
internal sealed class TurnClock(long started, TimeProvider? time = null)
{
    internal static readonly TimeSpan LongTurn = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private readonly List<string> _steps = [];
    private readonly long _started = started;
    private long _last = started;
    private bool _isDone;

    /// <summary>A step is over, and the next one begins.</summary>
    /// <param name="step">What was done, for example "writing down".</param>
    /// <param name="at">When, as a timestamp; null for now.</param>
    public void Mark(string step, long? at = null)
    {
        lock (_lock)
        {
            if (!_isDone)
            {
                var now = at ?? _time.GetTimestamp();
                var text = string.Create(CultureInfo.InvariantCulture, $"{step} {_time.GetElapsedTime(_last, now).TotalSeconds:F1}");
                _steps.Add(text);
                DetailLog.Write("Reply", $"Step over: {text} s");
                _last = now;
            }
        }
    }

    /// <summary>The first sound plays. Only the first call counts.</summary>
    public void Heard() => Finish("voice", "First sound after");

    /// <summary>The reply is over. If nothing was heard of it, that is told too: it may be the user who gave up waiting.</summary>
    public void Stop() => Finish("then nothing for", "No sound; it ended after");

    private void Finish(string step, string result)
    {
        lock (_lock)
        {
            if (_isDone)
            {
                return;
            }

            Mark(step);
            _isDone = true;
            var total = _time.GetElapsedTime(_started, _last);
            var text = string.Create(CultureInfo.InvariantCulture, $"{result} {total.TotalSeconds:F1} s ({string.Join(", ", _steps)})");
            DebugLog.Write("Reply", text);
            if (total >= LongTurn)
            {
                RunNotes.AddWait(text);
            }
        }
    }
}
