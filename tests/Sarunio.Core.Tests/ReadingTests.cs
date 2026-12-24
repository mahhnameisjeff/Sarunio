using System.Globalization;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Tests;

public sealed class ReadingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("sarunio-reading-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Sizes_GrowWithTheChoice_AndLinesAreWholePixels()
    {
        Assert.Equal([13d, 14, 16, 18], Enum.GetValues<TextSize>().Select(Reading.FontSize));
        Assert.Equal(20, Reading.LineHeight(TextSize.Normal, LineSpacing.Normal));
        Assert.True(Reading.LineHeight(TextSize.Normal, LineSpacing.Compact) < 20 && Reading.LineHeight(TextSize.Normal, LineSpacing.Relaxed) > 20);
        Assert.All(Enum.GetValues<TextSize>().SelectMany(size => Enum.GetValues<LineSpacing>().Select(spacing => Reading.LineHeight(size, spacing))),
            height => Assert.Equal(Math.Round(height), height));
    }

    [Fact]
    public void Time_ShowsTheDateOnlyForEarlierDays_InTheUsersFormat()
    {
        static DateTimeOffset Local(int year, int month, int day, int hour, int minute) =>
            new(DateTime.SpecifyKind(new DateTime(year, month, day, hour, minute, 0), DateTimeKind.Local));
        var now = Local(2026, 12, 21, 18, 0);
        var english = CultureInfo.GetCultureInfo("en-GB");

        Assert.Equal("14:32", Reading.FormatTime(Local(2026, 12, 21, 14, 32), now, english));
        Assert.Equal("20 December, 09:05", Reading.FormatTime(Local(2026, 12, 20, 9, 5), now, english));
        Assert.Equal("31/12/2025, 23:59", Reading.FormatTime(Local(2025, 12, 31, 23, 59), now, english));
        Assert.Equal("2:32 PM", Reading.FormatTime(Local(2026, 12, 21, 14, 32), now, CultureInfo.GetCultureInfo("en-US")));
    }

    [Fact]
    public async Task Settings_AreKept_AndNeedNoNewStartOfTheConversation()
    {
        var settings = new AppSettings();
        var changed = settings with { TextSize = TextSize.Larger, LineSpacing = LineSpacing.Relaxed, IsCompact = true, ShowsTimes = true };
        Assert.True(settings.IsSameForConversation(changed));

        await AppSettings.UpdateAsync(_folder, _ => changed, Ct);
        var loaded = await AppSettings.LoadAsync(_folder, Ct);
        Assert.Equal((TextSize.Larger, LineSpacing.Relaxed, true, true), (loaded.TextSize, loaded.LineSpacing, loaded.IsCompact, loaded.ShowsTimes));
    }

    [Fact]
    public async Task Conversation_KnowsWhenEachMessageWasSaid()
    {
        var store = new ChatHistoryStore(_folder);
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        var conversation = await store.OpenAsync("mira", Ct);
        await store.AddMessageAsync(conversation.Id, 0, new ChatMessage(ChatRole.Assistant, "You're late."), Ct);
        await store.AddMessageAsync(conversation.Id, 1, new ChatMessage(ChatRole.User, "Sorry."), Ct);

        var opened = await store.OpenAsync("mira", Ct);
        Assert.Equal(2, opened.SaidAt.Count);
        Assert.All(opened.SaidAt, said => Assert.InRange(said!.Value, before, DateTimeOffset.UtcNow.AddSeconds(1)));
        Assert.True(opened.SaidAt[0] <= opened.SaidAt[1]);
    }
}
