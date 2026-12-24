using Microsoft.Extensions.Time.Testing;
using Sarunio.Core.Conversation;
using Sarunio.Core.Models;

namespace Sarunio.Core.Tests;

public class TurnClockTests
{
    private readonly FakeTimeProvider _time = new();

    private static int CountNotes(string text) => RunNotes.Read().Waits.Count(w => w.What == text);

    private void Pass(double seconds) => _time.Advance(TimeSpan.FromSeconds(seconds));

    [Fact]
    public void LongTurn_IsNotedWithEachStep_Once()
    {
        var clock = new TurnClock(_time.GetTimestamp(), _time);
        Pass(4.3);
        var arrived = _time.GetTimestamp();
        Pass(0.2);
        clock.Mark("sound", arrived);
        clock.Mark("before");
        Pass(0.9);
        clock.Mark("writing down");
        Pass(1.1);
        clock.Heard();
        Pass(20);
        clock.Mark("late");
        clock.Stop();

        Assert.Equal(1, CountNotes("First sound after 6.5 s (sound 4.3, before 0.2, writing down 0.9, voice 1.1)"));
        Assert.DoesNotContain(RunNotes.Read().Waits, w => w.What.Contains("late"));
    }

    [Fact]
    public void UserWhoGivesUp_IsNotedToo()
    {
        var clock = new TurnClock(_time.GetTimestamp(), _time);
        Pass(0.7);
        clock.Mark("prompt");
        Pass(7.6);
        clock.Stop();

        Assert.Equal(1, CountNotes("No sound; it ended after 8.3 s (prompt 0.7, then nothing for 7.6)"));
    }

    [Fact]
    public void QuickTurn_IsNoNews()
    {
        var clock = new TurnClock(_time.GetTimestamp(), _time);
        Pass(4.9);
        clock.Heard();

        Assert.Equal(0, CountNotes("First sound after 4.9 s (voice 4.9)"));
    }
}
