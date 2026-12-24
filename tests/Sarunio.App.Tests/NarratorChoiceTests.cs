using Sarunio.App.ViewModels;
using Sarunio.Core;
using Sarunio.Core.Characters;
using Sarunio.Core.Voice;

namespace Sarunio.App.Tests;

public sealed class NarratorChoiceTests
{
    private static string KeyOf(IReadOnlyList<ModelOption> options, string name) => options.Single(o => o.Name.StartsWith(name, StringComparison.Ordinal)).Id;

    [Fact]
    public void Settings_ListTheVoices_StoreTheChoice_AndLetItBeHeard() => TestApp.Run(async app =>
    {
        // Whoever had narration read before still has it, by another voice.
        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { ReadsNarration = true });
        var settings = new SettingsViewModel(app.Services);
        await settings.LoadAsync();
        Assert.Equal(("", true, false), (settings.Error, settings.IsNarrationRead, settings.CanListenToNarrator));
        Assert.Equal(["Nobody, it is only written", "Another voice than the character's", "The voice the character speaks with", "V (en-US, male)", "W (en-US, female)"], settings.Narrators.Select(n => n.Name));
        Assert.Equal(KeyOf(settings.Narrators, "Another"), settings.Narrator);
        Assert.Equal(0, app.Engine.Count("load voice voice"));

        settings.Narrator = KeyOf(settings.Narrators, "W ");
        Assert.True(settings.CanListenToNarrator);
        await settings.ListenToNarratorCommand.ExecuteAsync(null);
        Assert.Equal(("", "w: The lights go out, and something moves in the dark."), (settings.Error, app.Engine.Heard.Last()));
        var stored = await AppSettings.LoadAsync(AppFolders.Data);
        Assert.Equal((true, "w", VoiceGender.Female), (stored.ReadsNarration, stored.Narrator!.VoiceId, stored.Narrator.Gender));

        settings.Narrator = KeyOf(settings.Narrators, "Nobody");
        await settings.WaitForStoringAsync();
        Assert.Equal((false, false), (settings.IsNarrationRead, (await AppSettings.LoadAsync(AppFolders.Data)).ReadsNarration));

        // A voice whose model is gone stays chosen, and in the list.
        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { ReadsNarration = true, Narrator = NarratorVoice.Choose(new VoiceInfo("x", "Xaver", "de-DE", VoiceGender.Male)) });
        await settings.LoadAsync();
        Assert.Equal(KeyOf(settings.Narrators, "Xaver"), settings.Narrator);
        settings.NarratorFollowsMood = true;
        await settings.WaitForStoringAsync();
        stored = await AppSettings.LoadAsync(AppFolders.Data);
        Assert.Equal((true, "x"), (stored.NarratorFollowsMood, stored.Narrator!.VoiceId));
    });

    [Fact]
    public void ACharacter_CanHaveAnotherNarrator_OrNone_InTheChat() => TestApp.Run(async app =>
    {
        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { ReadsNarration = true });
        await app.Characters.LoadAsync();
        var anna = app.Characters.Selected!;
        (anna.VoiceId, anna.Narration) = ("w", NarrationAmount.Always);
        await app.Characters.WaitForStoringAsync();
        Assert.Equal(["As in Settings: another voice", "Nobody, it is only written"], app.Characters.Narrators.Take(2).Select(n => n.Name));
        Assert.Equal((NarratorChoice.AsInSettings, true), (anna.Narrator, anna.IsNarrationRead));

        async Task<string> HearAsync(string narrator)
        {
            await app.Characters.LoadAsync();
            app.Characters.Selected!.Narrator = KeyOf(app.Characters.Narrators, narrator);
            await app.Characters.WaitForStoringAsync();
            app.Engine.Reply = "*She nods.* Yes.";
            await app.StartChatAsync();
            app.Engine.Heard.Clear();
            await app.SayAsync("Hello");
            return string.Join(" ", app.Engine.Heard);
        }

        Assert.Equal("v: She nods. w: Yes.", await HearAsync("As in Settings"));
        Assert.Equal("w: She nods. w: Yes.", await HearAsync("The voice the character"));
        Assert.Equal("w: Yes.", await HearAsync("Nobody"));
        Assert.Equal(NarratorVoice.Nobody, (await new CharacterStore(AppFolders.Data).LoadAsync("anna"))!.Narrator);
        await app.Characters.LoadAsync();
        Assert.False(app.Characters.Selected!.IsNarrationRead);

        // The other way round: only written for everyone, but read for her.
        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { ReadsNarration = false });
        Assert.Equal("v: She nods. w: Yes.", await HearAsync("V "));
        await app.Characters.LoadAsync();
        app.Engine.Heard.Clear();
        await app.Characters.ListenToNarratorCommand.ExecuteAsync(null);
        Assert.Equal(("", "v: Anna looks up and puts the book away."), (app.Characters.Error, app.Engine.Heard.First()));
    });
}
