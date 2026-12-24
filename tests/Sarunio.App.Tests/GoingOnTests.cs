using Sarunio.App.ViewModels;
using Sarunio.Core;
using Sarunio.Core.Conversation;

namespace Sarunio.App.Tests;

/// <summary>The button that lets a character go on, and the setting that lets it happen by itself.</summary>
public sealed class GoingOnTests
{
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(20);

    private static Task UntilQuietWith(TestApp app, int messages) =>
        TestApp.Until(() => app.Chat.Messages.Count == messages && app.Chat.State == ConversationState.Idle, $"{messages} messages");

    [Fact]
    public void Button_LetsTheCharacterGoOn_AndNothingHappensByItself() => TestApp.Run(async app =>
    {
        Assert.False(app.Chat.GoOnCommand.CanExecute(null));
        await app.StartChatAsync();
        Assert.Equal("Go on", app.Chat.GoOnText);
        await app.SayAsync("Hello");
        app.Engine.Reply = "And another thing.";
        app.Chat.GoOnCommand.Execute(null);
        await UntilQuietWith(app, 3);
        Assert.Equal((false, "And another thing."), (app.Chat.Messages[2].IsUser, app.Chat.Messages[2].Text));
        app.Time.Advance(TimeSpan.FromHours(1));
        await app.SayAsync("Go on");
        Assert.Equal(5, app.Chat.Messages.Count);
    });

    [Fact]
    public void AfterASilence_TheCharacterGoesOn_ButNotWhileTheUserIsBusy() => TestApp.Run(async app =>
    {
        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { SilenceSeconds = 20 });
        await app.StartChatAsync();
        await app.SayAsync("Hello");
        app.Time.Advance(Silence);
        await UntilQuietWith(app, 3);

        // A message is being typed, a box is open, or the user looks at another screen.
        foreach (var (begin, end) in new (Action, Action)[]
        {
            (() => app.Chat.Input = "Well", () => app.Chat.Input = ""),
            (() => app.Chat.TellsNext = true, () => app.Chat.TellsNext = false),
            (() => app.Chat.DirectsNext = true, () => app.Chat.DirectsNext = false),
            (() => app.Chat.RememberCommand.Execute(app.Chat.Messages[0]), app.Chat.CancelRemember),
            (() => app.Chat.IsOnScreen = false, () => app.Chat.IsOnScreen = true),
        })
        {
            begin();
            app.Time.Advance(TimeSpan.FromHours(1));
            end();
        }

        await app.SayAsync("I am here");
        Assert.Equal("I am here", app.Chat.Messages[3].Text);

        // Turned off again, without a new start.
        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { SilenceSeconds = 0 });
        var details = app.Chat.Details;
        await app.Chat.StartAsync();
        Assert.Equal(details, app.Chat.Details);
        app.Time.Advance(TimeSpan.FromHours(1));
        await app.SayAsync("Quiet now");
        Assert.Equal(("Quiet now", 7), (app.Chat.Messages[5].Text, app.Chat.Messages.Count));
    });

    [Fact]
    public void Setting_IsKept_AlsoATimeThatIsNotInTheList() => TestApp.Run(async app =>
    {
        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { SilenceSeconds = 45 });
        var settings = new SettingsViewModel(app.Services);
        await settings.LoadAsync();
        Assert.Equal(45, settings.SilenceSeconds);
        Assert.Equal([0, 10, 20, 30, 45, 60], settings.Silences.Select(s => s.Seconds));
        settings.SilenceSeconds = 10;
        await TestApp.Until(() => AppSettings.LoadAsync(AppFolders.Data).Result.SilenceSeconds == 10);
    });
}
