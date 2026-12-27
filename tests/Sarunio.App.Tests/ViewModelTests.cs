using System.Runtime.CompilerServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using System.Windows.Data;
using Sarunio.App.Services;
using Sarunio.App.ViewModels;
using Sarunio.Core;
using Sarunio.Core.Characters;
using Sarunio.Core.Content;
using Sarunio.Core.Conversation;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Privacy;
using Sarunio.Core.Setup;
using Sarunio.Core.Tests;
using Sarunio.Core.Voice;
using ControlAppearance = Wpf.Ui.Controls.ControlAppearance;

namespace Sarunio.App.Tests;

/// <summary>
/// Each test is a problem that was fixed and must not come back. All in one class on purpose: xUnit then runs them one
/// after another, and they share the folder of the app.
/// </summary>
public sealed class ViewModelTests
{
    /// <summary>Image models draw on the graphics card in any case; what does not fit there waits in RAM.</summary>
    [Theory]
    [InlineData(FitLevel.Green, true, true, "Fits on your GPU")]
    [InlineData(FitLevel.Yellow, true, true, "Partly in RAM, slower")]
    [InlineData(FitLevel.Red, true, true, "Too big for this PC")]
    [InlineData(FitLevel.Yellow, true, false, "On the processor, slower")]
    [InlineData(FitLevel.Green, false, false, "Runs on the processor")]
    public void ModelCard_SaysWhereAModelRuns(FitLevel level, bool usesGpu, bool draws, string expected) =>
        Assert.Equal(expected, ModelItemViewModel.Describe(new FitEstimate(level, 0, 1), usesGpu, draws));

    [Fact]
    public void Reading_ComesFromTheSettings_AndMessagesKnowWhenTheyWereSaid() => TestApp.Run(async app =>
    {
        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { TextSize = TextSize.Large, IsCompact = true, ShowsTimes = true });
        try
        {
            await app.StartChatAsync();
            Assert.Equal((16d, 23d, true, true, 40d), (app.Chat.MessageFontSize, app.Chat.MessageLineHeight, app.Chat.IsCompact, app.Chat.ShowsTimes, app.Chat.PortraitSize));
            Assert.Equal(69, app.Chat.LatestReplyHeight);

            await app.SayAsync("Hello");
            Assert.All(app.Chat.Messages, m => Assert.True(m.HasTime));
            // Said today, so the time alone, without a date.
            Assert.All(app.Chat.Messages, m => Assert.DoesNotContain(",", m.Time, StringComparison.Ordinal));
        }
        finally
        {
            await AppSettings.UpdateAsync(AppFolders.Data, s => s with { TextSize = TextSize.Normal, IsCompact = false, ShowsTimes = false });
        }
    });

    [Fact]
    public void Files_AreProtected_WhileAConversationGoesOn_AndPlainAgain() => TestApp.Run(async app =>
    {
        bool IsReadable(string word) => Directory.EnumerateFiles(AppFolders.Data, "*", SearchOption.AllDirectories)
            .Any(f => System.Text.Encoding.UTF8.GetString(ReadAll(f)).Contains(word, StringComparison.Ordinal));
        await app.StartChatAsync();
        await app.SayAsync("The key is under the flowerpot");
        Assert.True(IsReadable("flowerpot"));

        var protection = new ProtectionViewModel { Confirm = (_, _) => Task.FromResult(true) };
        await protection.LoadCommand.ExecuteAsync(null);
        Assert.Equal((false, false, ""), (protection.IsOn, protection.CanShowKey, protection.Error));
        protection.IsOn = true;
        await TestApp.Until(() => protection.ShowsRecoveryKey);
        Assert.Equal((true, true, "", true), (protection.IsOn, protection.IsIdle, protection.Error, protection.HasUnprotectedCopy));
        Assert.NotNull(DataKey.FromRecoveryKey(protection.RecoveryKey));
        await protection.DeleteUnprotectedCopyCommand.ExecuteAsync(null);
        Assert.False(protection.HasUnprotectedCopy);
        Assert.False(IsReadable("flowerpot"));
        Assert.False(IsReadable("Anna"));

        // The same conversation, without a new start.
        await app.SayAsync("And the balcony is open");
        Assert.False(IsReadable("balcony"));
        Assert.Equal(4, (await new ChatHistoryStore(AppFolders.Data).OpenAsync("anna")).Messages.Count);

        // Leaving the screen takes the key off it; it can be shown again.
        await protection.LoadCommand.ExecuteAsync(null);
        Assert.Equal((false, true), (protection.ShowsRecoveryKey, protection.CanShowKey));
        Assert.True((await AppSettings.LoadAsync(AppFolders.Data)).HasSeenRecoveryKey);

        var parent = Directory.CreateDirectory(Path.Combine(app.Files.Folder, "out")).FullName;
        await protection.ExportAsync(parent);
        Assert.Equal("", protection.Error);
        Assert.Contains("flowerpot", await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(Path.Combine(protection.ExportFolder, "conversations", "anna")))));

        protection.IsOn = false;
        await TestApp.Until(() => !File.Exists(Path.Combine(AppFolders.Data, Vault.FileName)) && protection.IsIdle);
        Assert.Equal((false, ""), (protection.IsOn, protection.Error));
        Assert.True(IsReadable("flowerpot"));
        await app.SayAsync("Goodbye");
        Assert.Equal(6, (await new ChatHistoryStore(AppFolders.Data).OpenAsync("anna")).Messages.Count);

        byte[] ReadAll(string path)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var content = new byte[file.Length];
            file.ReadExactly(content);
            return content;
        }
    });

    [Fact]
    public void ProtectedPictures_AreShown_AndSavedWhereTheUserWants() => TestApp.Run(async app =>
    {
        var store = new CharacterStore(AppFolders.Data);
        await FileProtection.TurnOnAsync(AppFolders.Data, DataKey.Create());
        await store.SavePortraitAsync("anna", Pictures.ToPng(CreatePicture()));
        await app.StartChatAsync();
        Assert.NotNull(app.Chat.Portrait);
        await app.Chat.OpenPortraitCommand.ExecuteAsync(null);
        Assert.NotNull(app.Chat.Viewer.Picture);
        Assert.StartsWith("Anna 2", app.Chat.Viewer.SuggestFile());

        var target = Path.Combine(app.Files.Folder, "saved.png");
        await app.Chat.Viewer.SaveAsync(target);
        Assert.Equal("PNG", System.Text.Encoding.ASCII.GetString(await File.ReadAllBytesAsync(target), 1, 3));
        Assert.True(DataKey.IsSealed(await File.ReadAllBytesAsync(store.FindPortrait("anna")!)));

        // A damaged picture is left out, and nothing else.
        await File.WriteAllBytesAsync(store.FindPortrait("anna")!, (await File.ReadAllBytesAsync(store.FindPortrait("anna")!))[..^1]);
        Assert.Null(Pictures.Load(store.FindPortrait("anna")));
    });

    [Fact]
    public void AnInstalledApp_ProtectsFromTheFirstStart_AndRemindsOfTheKey() => TestApp.Run(async app =>
    {
        var folder = app.Files.Folder;
        try
        {
            // Not the first start: the user has decided already.
            AppFolders.UseRoot(folder, Path.Combine(folder, "program"));
            await ProtectionViewModel.StartProtectedAsync();
            Assert.False(Vault.Of(AppFolders.Data).IsOn);

            AppFolders.UseRoot(Path.Combine(folder, "new"));
            await ProtectionViewModel.StartProtectedAsync();
            Assert.False(Vault.Of(AppFolders.Data).IsOn);

            AppFolders.UseRoot(Path.Combine(folder, "new"), Path.Combine(folder, "program"));
            await ProtectionViewModel.StartProtectedAsync();
            Assert.True(Vault.Of(AppFolders.Data).IsOn);
        }
        finally
        {
            AppFolders.UseRoot(folder);
        }

        await FileProtection.TurnOnAsync(AppFolders.Data, DataKey.Create());
        await app.StartChatAsync();
        Assert.True(app.Chat.HasKeyNote);

        // The button of the note opens Settings with the key, and that was all it asked for.
        var protection = new ProtectionViewModel { Confirm = (_, _) => Task.FromResult(true) };
        await protection.LoadCommand.ExecuteAsync(null);
        Assert.False(protection.ShowsRecoveryKey);
        protection.AskForKey();
        await protection.LoadCommand.ExecuteAsync(null);
        Assert.True(protection.ShowsRecoveryKey);
        await protection.LoadCommand.ExecuteAsync(null);
        Assert.False(protection.ShowsRecoveryKey);
        await app.StartChatAsync();
        Assert.False(app.Chat.HasKeyNote);
        await app.Chat.PauseAsync();
        await app.StartChatAsync();
        Assert.False(app.Chat.HasKeyNote);

        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { HasSeenRecoveryKey = false });
        await app.Chat.PauseAsync();
        await app.StartChatAsync();
        app.Chat.CloseKeyNoteCommand.Execute(null);
        Assert.False(app.Chat.HasKeyNote);
    });

    private static byte[] CreatePicture()
    {
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(
            4, 4, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, new byte[64], 16)));
        using var png = new MemoryStream();
        encoder.Save(png);
        return png.ToArray();
    }

    [Fact]
    public void PronunciationList_CountsAtOnce_EvenInARunningConversation() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        var settings = new SettingsViewModel();
        await settings.LoadAsync();
        try
        {
            settings.PronunciationText = "Myra = Mee-ra\nnonsense";
            for (var i = 0; (await AppSettings.LoadAsync(AppFolders.Data)).Pronunciations.Count != 1; i++)
            {
                Assert.True(i < 200, "The list was not stored.");
                await Task.Delay(25);
            }

            await app.StartChatAsync();

            await app.SayAsync("I am Myra");
            Assert.Contains("You said I am Mee-ra.", app.Engine.Spoken);
            Assert.Equal("You said I am Myra.", app.Chat.Messages[^1].Text);
        }
        finally
        {
            await AppSettings.UpdateAsync(AppFolders.Data, s => s with { Pronunciations = [] });
        }
    });

    [Fact]
    public void Message_CanBeRememberedForGood_InOtherWords() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        await app.SayAsync("I cannot eat nuts");
        var (said, answered) = (app.Chat.Messages[^2], app.Chat.Messages[^1]);
        Assert.True(said.CanRemember && answered.CanRemember);

        app.Chat.RememberCommand.Execute(answered);
        Assert.Equal("Anna said: \"You said I cannot eat nuts.\"", app.Chat.ToRemember);
        app.Chat.RememberCommand.Execute(said);
        Assert.Equal((true, "Friend said: \"I cannot eat nuts\""), (app.Chat.IsRemembering, app.Chat.ToRemember));
        app.Chat.ToRemember = " ";
        Assert.False(app.Chat.KeepInMindCommand.CanExecute(null));
        app.Chat.ToRemember = "Friend is allergic to nuts.";
        await app.Chat.KeepInMindCommand.ExecuteAsync(null);
        Assert.Equal((false, "Anna will remember this", false), (app.Chat.IsRemembering, said.RememberedText, answered.IsRemembered));
        await app.SayAsync("Hello");
        Assert.Contains("- Friend is allergic to nuts.", app.Engine.Instructions);

        // It is pinned on the Characters screen, where it can be let go.
        await app.Characters.LoadAsync();
        var anna = app.Characters.Characters.Single(c => c.Name == "Anna");
        await TestApp.Until(() => anna.Memory.Count == 1);
        Assert.Equal(("Friend is allergic to nuts.", true, false), (anna.Memory[0].Text, anna.Memory[0].IsPinned, anna.HasNotes));
        anna.Memory[0].IsPinned = false;
        await app.Characters.WaitForStoringAsync();
        Assert.Equal(["{{user}} is allergic to nuts."], await new ChatHistoryStore(AppFolders.Data).LoadMemoryAsync("anna"));

        // Somebody who does not remember says so instead.
        anna.RemembersUser = false;
        await app.Characters.WaitForStoringAsync();
        await app.StartChatAsync();
        app.Chat.RememberCommand.Execute(app.Chat.Messages[0]);
        Assert.StartsWith("Anna does not remember you between conversations.", app.Chat.RememberHint);
        Assert.False(app.Chat.KeepInMindCommand.CanExecute(null));
    });

    [Fact]
    public void Notes_CanBeCorrected_AndTheChatGoesOnWithThat() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        await app.SayAsync("Hello");
        await app.SayAsync("How are you?");
        var store = new ChatHistoryStore(AppFolders.Data);
        var id = (await store.OpenAsync("anna")).Id;
        await store.SaveNotesAsync(id, new ConversationNotes(), new ConversationNotes { Facts = ["Friend has a cat.", "Friend is late."], Events = ["They met."], Place = "They are at the lake." }, 2);

        await app.Characters.LoadAsync();
        var anna = app.Characters.Characters.Single(c => c.Name == "Anna");
        await TestApp.Until(() => anna.HasNotes);
        Assert.Equal(["They met.", "They are at the lake.", "Friend has a cat.", "Friend is late."], anna.Notes.Select(n => n.Text));
        anna.Notes[1].Text = "They are in the garden.";
        anna.Notes[2].Text = "Friend has a dog.";
        await anna.Notes[3].RemoveCommand.ExecuteAsync(null);
        await app.Characters.WaitForStoringAsync();

        await app.StartChatAsync();
        await app.SayAsync("What do I have?");
        Assert.Contains("- Friend has a dog.", app.Engine.Instructions);
        Assert.Contains("Scene:\nThey are in the garden.", app.Engine.Instructions);
        Assert.DoesNotContain("has a cat", app.Engine.Instructions);
        Assert.DoesNotContain("is late", app.Engine.Instructions);
    });

    [Fact]
    public void AboutTheUser_IsWrittenOnce_AndLeftOutForACharacterThatIsNotToKnow() => TestApp.Run(async app =>
    {
        var settings = new SettingsViewModel();
        await settings.LoadAsync();
        settings.AboutUser = "I am a nurse. ";
        await settings.WaitForStoringAsync();
        await app.StartChatAsync();
        await app.SayAsync("Hello");
        Assert.Contains("\"I am a nurse.\"", app.Engine.Instructions);

        // The switch belongs to the character: others still know it.
        await app.Characters.LoadAsync();
        var anna = app.Characters.Characters.Single(c => c.Name == "Anna");
        Assert.True(anna.KnowsAboutUser);
        anna.KnowsAboutUser = false;
        await app.Characters.WaitForStoringAsync();
        await app.StartChatAsync();
        await app.SayAsync("Hello");
        Assert.DoesNotContain("nurse", app.Engine.Instructions);
        Assert.True((await new CharacterStore(AppFolders.Data).LoadAsync("bert"))!.KnowsAboutUser);
    });

    [Fact]
    public void WhatHappens_IsToldWithTheButton_ForOneMessage_AndCanBeTakenBack() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        var hint = app.Chat.InputHint;
        app.Chat.TellsNext = true;
        Assert.NotEqual(hint, app.Chat.InputHint);
        await app.SayAsync("I spill my drink");
        Assert.Equal((false, hint), (app.Chat.TellsNext, app.Chat.InputHint));
        Assert.Equal(("*I spill my drink*", true), (app.Chat.Messages[0].Text, app.Chat.Messages[0].IsHappening));
        Assert.False(app.Chat.Messages[1].IsHappening);

        await app.SayAsync("Sorry!");
        Assert.False(app.Chat.Messages[2].IsHappening);

        // Changing it keeps what it is, and so does taking it back.
        app.Chat.EditCommand.Execute(app.Chat.Messages[0]);
        Assert.Equal(("I spill my drink", true), (app.Chat.Input, app.Chat.TellsNext));
        app.Chat.CancelEdit();
        Assert.Equal(("", false), (app.Chat.Input, app.Chat.TellsNext));
        app.Chat.TakeBackCommand.Execute(null);
        await TestApp.Until(() => app.Chat.Input == "Sorry!");
        Assert.False(app.Chat.TellsNext);
        app.Chat.TakeBackCommand.Execute(null);
        await TestApp.Until(() => app.Chat.Input == "I spill my drink");
        Assert.True(app.Chat.TellsNext);
    });

    [Fact]
    public void EarlierMessage_CanBeChanged_AndTheCharacterAnswersAgainFromThere() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        await app.SayAsync("My name is Myra");
        await app.SayAsync("Tea?");
        var asked = new List<string>();
        app.Chat.Confirm = (title, question) =>
        {
            asked.Add(question);
            return Task.FromResult(true);
        };

        var first = app.Chat.Messages.First(m => m.IsUser);
        app.Chat.EditCommand.Execute(first);
        Assert.Equal((true, "My name is Myra"), (app.Chat.IsEditing, app.Chat.Input));
        app.Chat.Input = "My name is Mira";
        app.Chat.SendCommand.Execute(null);
        await TestApp.Until(() => app.Chat.Messages.Count == 2 && app.Chat.Messages[^1].Text == "You said My name is Mira."
            && app.Chat.State == Core.Conversation.ConversationState.Idle);

        Assert.Contains("The 3 messages and pictures after it", Assert.Single(asked));
        Assert.False(app.Chat.IsEditing);
        Assert.Equal(["My name is Mira", "You said My name is Mira."], app.Chat.Messages.Select(m => m.Text));
        Assert.Equal(["My name is Mira", "You said My name is Mira."],
            (await new ChatHistoryStore(AppFolders.Data).OpenAsync("anna")).Messages.Select(m => m.Text));

        // Up in the empty box picks the last thing said; Esc, or keeping it, changes nothing.
        app.Chat.EditLast();
        Assert.Equal("My name is Mira", app.Chat.Input);
        app.Chat.CancelEdit();
        Assert.Equal((false, ""), (app.Chat.IsEditing, app.Chat.Input));
        Assert.Equal(2, app.Chat.Messages.Count);
    });

    [Fact]
    public void UnexpectedError_IsShownAndLogged_AndHitsNobodyElse() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        app.Engine.ReplyFailure = new InvalidCastException("strange");

        var shown = await app.SayAsync("Hello");

        Assert.Contains("unexpected", shown);
        Assert.Contains("strange", await File.ReadAllTextAsync(CrashLog.PathIn(AppFolders.Data)));
        await TestApp.Until(() => !app.Chat.IsReady);

        // Other screens pause the chat, and must not get its old error.
        await app.Chat.PauseAsync();
        app.Engine.ReplyFailure = null;
        await app.StartChatAsync();
        // The question that got no answer is answered as well.
        Assert.Equal("You said Hello\nagain.", await app.SayAsync("again"));
    });

    [Fact]
    public void DeadChatEngine_IsLoadedAgain() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        app.Engine.IsDead = true;
        Assert.Equal("The engine is gone.", await app.SayAsync("Hello"));
        await TestApp.Until(() => !app.Chat.IsReady);

        await app.StartChatAsync();

        Assert.Equal(2, app.Engine.Count("load chat chat"));
        // The question that got no answer is answered as well.
        Assert.Equal("You said Hello\nagain.", await app.SayAsync("again"));
    });

    [Fact]
    public void Chat_WaitsUntilThePortraitIsDrawn() => TestApp.Run(async app =>
    {
        await app.Characters.LoadAsync();
        var drawing = app.Characters.DrawCommand.ExecuteAsync(null);
        await TestApp.Until(() => app.Engine.Count("load art") == 1);

        var starting = app.Chat.StartAsync();
        await TestApp.Until(() => app.Chat.Status.Contains("portrait"));
        await Task.Delay(100);
        Assert.Equal(0, app.Engine.Count("unload art"));

        app.Engine.Drawing.SetResult();
        await drawing;
        await starting;

        // The first picture is the portrait at once, in the list and in the chat that waited for it.
        Assert.Equal("", app.Characters.Error);
        Assert.False(app.Characters.Selected!.HasDrawing);
        Assert.NotNull(app.Characters.Selected.Portrait);
        Assert.NotNull(app.Chat.Portrait);
        Assert.True(app.Chat.IsReady);
    });

    private const string SceneJson = """{"shot":"wide shot","person":"a woman","action":"reading","others":"","place":"library","style":"photo"}""";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PictureOfAMoment_IsKnownToTheCharacter_OnlyWhenTheBoxIsTicked(bool isNoticed) => TestApp.Run(async app =>
    {
        app.Engine.Json = SceneJson;
        app.Engine.Drawing.SetResult();
        await app.StartChatAsync();
        await app.SayAsync("Hello");

        app.Chat.ComposePictureCommand.Execute(null);
        Assert.False(app.Chat.PictureIsNoticed);
        app.Chat.PictureIsNoticed = isNoticed;
        await app.Chat.DrawPictureCommand.ExecuteAsync(null);
        Assert.Equal((false, true), (app.Chat.HasPictureProblem, app.Chat.Messages[^1].IsPicture));
        Assert.Equal(3, app.Chat.Messages.Count);

        await app.SayAsync("Smile");
        Assert.Equal(isNoticed, app.Engine.Asked.StartsWith("(Friend has just taken a picture", StringComparison.Ordinal));
        Assert.DoesNotContain("reading", app.Engine.Asked);
        Assert.EndsWith("Smile", app.Engine.Asked);

        // What is in it, only when it is shown.
        Assert.Equal(isNoticed, app.Chat.Messages[2].IsUnseen);
        await app.Chat.ShowToCharacterCommand.ExecuteAsync(app.Chat.Messages[2]);
        await app.SayAsync("Look");
        Assert.Equal(isNoticed, app.Engine.Asked.Contains("It shows: Anna (a woman), reading, library)", StringComparison.Ordinal));
        Assert.EndsWith("Look", app.Engine.Asked);
        Assert.Equal("Look", app.Chat.Messages[^2].Text);

        // Also after the conversation was closed and opened again, and the words after the picture were taken back.
        await app.Chat.PauseAsync();
        await app.StartChatAsync();
        app.Chat.TakeBackCommand.Execute(null);
        await TestApp.Until(() => app.Chat.Input == "Look");
        await TestApp.Until(() => app.Chat.Messages[2].IsUnseen == isNoticed);
        await app.Chat.ShowToCharacterCommand.ExecuteAsync(app.Chat.Messages[2]);
        await app.SayAsync("See?");
        Assert.Equal(isNoticed, app.Engine.Asked.Contains("It shows: Anna (a woman), reading, library)", StringComparison.Ordinal));
        Assert.EndsWith("See?", app.Engine.Asked);

        // The next picture is asked about again.
        app.Chat.ComposePictureCommand.Execute(null);
        Assert.False(app.Chat.PictureIsNoticed);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PictureOfSomethingElse_NeedsAFewWords_AndIsKnownOnceItIsShown(bool usesExactWords) => TestApp.Run(async app =>
    {
        app.Engine.Json = """{"person":"a woman","style":"photo","subject":"a ship","kind":"old photo","shot":"wide shot","hasCharacter":false,"action":"sinking","place":"sea"}""";
        app.Engine.Drawing.SetResult();
        await app.StartChatAsync();
        await app.SayAsync("Hello");

        app.Chat.ComposePictureCommand.Execute(null);
        Assert.Equal((true, false), (app.Chat.PictureIsOfMoment, app.Chat.PictureIsOther));
        Assert.True(app.Chat.DrawPictureCommand.CanExecute(null));
        app.Chat.PictureIsNoticed = true;
        app.Chat.PictureIsOther = true;
        app.Chat.PictureUsesExactWords = usesExactWords;
        Assert.False(app.Chat.PictureIsOfMoment);
        Assert.False(app.Chat.DrawPictureCommand.CanExecute(null));
        app.Chat.PictureWishes = " old ship ";
        Assert.True(app.Chat.DrawPictureCommand.CanExecute(null));
        await app.Chat.DrawPictureCommand.ExecuteAsync(null);

        Assert.Equal((false, true, true), (app.Chat.HasPictureProblem, app.Chat.Messages[^1].IsPicture, app.Chat.Messages[^1].IsUnseen));
        Assert.Contains(usesExactWords ? "old ship" : "old photo, wide shot, a ship, sinking, sea", app.Engine.Painted);
        Assert.Equal(usesExactWords, !app.Engine.Painted.Contains("sinking", StringComparison.Ordinal));

        await app.SayAsync("Wait");
        Assert.Equal("Wait", app.Engine.Asked);
        await app.Chat.ShowToCharacterCommand.ExecuteAsync(app.Chat.Messages[2]);
        await app.SayAsync("Look");
        Assert.StartsWith("(Friend shows you a picture. It was not made now, but at another time. You see on it: old ", app.Engine.Asked);

        // The next one is of the moment again.
        app.Chat.ComposePictureCommand.Execute(null);
        Assert.Equal((true, false, ""), (app.Chat.PictureIsOfMoment, app.Chat.PictureUsesExactWords, app.Chat.PictureWishes));
    });

    [Fact]
    public void Character_SendsAPicture_WhenTheUserAskedForOne() => TestApp.Run(async app =>
    {
        const string scene = """{"shot":"selfie","person":"a woman","action":"waving","others":"","place":"library","style":"photo",""";
        app.Engine.Drawing.SetResult();
        await app.StartChatAsync();
        Assert.True(app.Chat.IsReady);
        app.Engine.Reply = "[picture] Here I am.";

        // Set by the model without being asked, so there is none, and nobody sees or hears the mark.
        app.Engine.Json = scene + "\"asks\":false}";
        await app.SayAsync("Hello");
        Assert.Contains(PictureRequest.Mark, app.Engine.Instructions);
        Assert.Equal("Here I am.", app.Chat.Messages[^1].Text);
        Assert.Equal(["Here I am."], app.Engine.Spoken);
        await Task.Delay(300);
        Assert.Equal((2, false), (app.Chat.Messages.Count, app.Chat.IsDrawing));

        app.Engine.Json = scene + "\"asks\":true}";
        await app.SayAsync("Send me a selfie!");
        await TestApp.Until(() => app.Chat.Messages[^1].IsPicture && !app.Chat.IsDrawing);
        Assert.Equal((5, false, ""), (app.Chat.Messages.Count, app.Chat.Messages[^1].IsUnseen, app.Chat.PictureProblem));
        await TestApp.Until(() => app.Chat.IsReady);

        // It knows what it sent, also after a restart.
        app.Engine.Reply = null;
        await app.Chat.PauseAsync();
        await app.StartChatAsync();
        await app.SayAsync("Nice!");
        Assert.Equal("(Friend now has the picture you sent. It shows: Anna (a woman), waving, library)\n\nNice!", app.Engine.Asked);
        Assert.True(Assert.Single((await new ChatHistoryStore(AppFolders.Data).OpenAsync("anna")).Pictures) is { Position: 4, SentWith: 3 });

        // Switched off, nobody sends any.
        var settings = new SettingsViewModel();
        await settings.LoadAsync();
        Assert.True(settings.CharactersSendPictures);
        settings.CharactersSendPictures = false;
        await settings.WaitForStoringAsync();
        app.Engine.Reply = "[picture] Here I am.";
        await app.StartChatAsync();
        await app.SayAsync("Another one!");
        Assert.DoesNotContain(PictureRequest.Mark, app.Engine.Instructions);
        Assert.Equal("Here I am.", app.Chat.Messages[^1].Text);
        await Task.Delay(300);
        Assert.False(app.Chat.IsDrawing);
        Assert.Single(app.Chat.Messages, m => m.IsPicture);
    });

    [Fact]
    public void MicrophoneTest_SaysWhetherItIsGoodEnough_AndWhatWasUnderstood() => TestApp.Run(async app =>
    {
        static float[] Level(double seconds, float level) => [.. Enumerable.Repeat(level, (int)(seconds * 16000))];
        var settings = new SettingsViewModel(app.Services, _ => app.Microphone);

        // Samples above zero are speech here. First the noise, then the user.
        app.Microphone.Sound = [.. Level(3, -0.001f), .. Level(2, 0.1f), .. Level(2, -0.001f)];
        await settings.TestMicrophoneCommand.ExecuteAsync(null);
        Assert.Equal((true, "Your microphone is good", false, ""), (settings.Verdict!.IsGood, settings.Verdict.Title, settings.IsTesting, settings.Error));
        Assert.Contains("Understood: “heard”", settings.Verdict.Text);
        Assert.Contains("40 dB above the noise", settings.Verdict.Text);

        app.Microphone.Sound = [.. Level(3, -0.08f), .. Level(2, 0.1f), .. Level(2, -0.08f)];
        await settings.TestMicrophoneCommand.ExecuteAsync(null);
        Assert.Equal((false, "Too much noise"), (settings.Verdict!.IsGood, settings.Verdict.Title));

        // Stopped, it says nothing. Pressing the button again stops it.
        app.Microphone.Sound = [];
        var running = settings.TestMicrophoneCommand.ExecuteAsync(null);
        await TestApp.Until(() => settings.IsTesting);
        Assert.Equal((false, "Stop"), (settings.HasVerdict, settings.TestText));
        await settings.TestMicrophoneCommand.ExecuteAsync(null);
        await running;
        Assert.Equal((false, false, "", "Test"), (settings.HasVerdict, settings.IsTesting, settings.TestStep, settings.TestText));

        app.Microphone.IsMissing = true;
        await settings.TestMicrophoneCommand.ExecuteAsync(null);
        Assert.Equal((false, "Nothing is plugged in."), (settings.HasVerdict, settings.Error));
    });

    /// <summary>The whole way: a conversation, a drawing and a failure, and then what others would get to read.</summary>
    [Fact]
    public void Report_HoldsNothingThatWasSaid_AndNoNames() => TestApp.Run(async app =>
    {
        var settings = new SettingsViewModel(app.Services);
        await settings.CreateReportCommand.ExecuteAsync(null);
        Assert.Equal((true, ""), (settings.HasReport, settings.Error));

        await app.StartChatAsync();
        await app.SayAsync("The key is under the flowerpot");
        app.Engine.Json = SceneJson;
        app.Engine.Drawing.TrySetResult();
        await app.Chat.DrawPictureCommand.ExecuteAsync(null);
        Assert.Equal("", app.Chat.PictureProblem);
        Assert.Single(app.Chat.Messages, m => m.IsPicture);
        app.Engine.ReplyFailure = new EngineException("Lost the flowerpot.");
        await app.SayAsync("Hello again");
        await settings.CreateReportCommand.ExecuteAsync(null);

        Assert.Contains("Card, used for models", settings.Report);
        Assert.Contains("Chat: llama", settings.Report);
        Assert.Contains("first word after", settings.Report);
        Assert.Contains("a picture in", settings.Report);
        Assert.All(new[] { "flowerpot", "Anna", "Bert", "Hello", "a woman", "reading", "wide shot", "chat.gguf", "voice1", "ears.bin", app.Files.Folder, Environment.UserName, Environment.MachineName },
            word => Assert.DoesNotContain(word, settings.Report, StringComparison.OrdinalIgnoreCase));

        settings.CloseReportCommand.Execute(null);
        Assert.False(settings.HasReport);
    });

    [Fact]
    public void NoiseInTheChat_IsExplainedOnce() => TestApp.Run(async app =>
    {
        static float[] Level(double seconds, float level) => [.. Enumerable.Repeat(level, (int)(seconds * 16000))];
        app.Microphone.Sound = [.. Level(2, -0.08f), .. Level(1, 0.1f), .. Level(4, -0.08f), .. Level(1, 0.1f), .. Level(4, -0.08f)];
        await app.StartChatAsync();
        app.Chat.IsHandsFree = true;

        await TestApp.Until(() => app.Chat.Advice.Contains("Test your microphone in Settings"));
        Assert.Equal(2, app.Chat.Advice.Split("Test your microphone").Length);
    });

    [Fact]
    public void NoticedPicture_CanBeShownWithAButton_UntilTheCharacterHasSeenIt() => TestApp.Run(async app =>
    {
        app.Engine.Json = SceneJson;
        app.Engine.Drawing.SetResult();
        await app.StartChatAsync();
        await app.SayAsync("Hello");
        await DrawAsync(isNoticed: false);
        Assert.False(app.Chat.Messages[^1].IsUnseen);
        await DrawAsync(isNoticed: true);
        var picture = app.Chat.Messages[^1];
        Assert.True(picture.IsUnseen);

        await app.SayAsync("Nu?");
        Assert.True(picture.IsUnseen);
        Assert.DoesNotContain("reading", app.Engine.Asked);
        await app.Chat.ShowToCharacterCommand.ExecuteAsync(picture);
        Assert.False(picture.IsUnseen);
        await app.SayAsync("Nu?");
        Assert.Contains("It shows: Anna (a woman), reading, library)", app.Engine.Asked);

        // The words that showed it are taken back, so it can be shown again.
        app.Chat.TakeBackCommand.Execute(null);
        await TestApp.Until(() => app.Chat.Input == "Nu?");
        await TestApp.Until(() => picture.IsUnseen);

        async Task DrawAsync(bool isNoticed)
        {
            app.Chat.ComposePictureCommand.Execute(null);
            app.Chat.PictureIsNoticed = isNoticed;
            await app.Chat.DrawPictureCommand.ExecuteAsync(null);
            await TestApp.Until(() => app.Chat.IsReady);
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PictureThatFailsOrIsStopped_IsNeverNoticed(bool isStopped) => TestApp.Run(async app =>
    {
        app.Engine.Json = SceneJson;
        await app.StartChatAsync();
        await app.SayAsync("Hello");
        app.Chat.ComposePictureCommand.Execute(null);
        app.Chat.PictureIsNoticed = true;
        var drawing = app.Chat.DrawPictureCommand.ExecuteAsync(null);
        await TestApp.Until(() => app.Engine.Count("load art") == 1);
        if (isStopped)
        {
            app.Chat.CancelPictureCommand.Execute(null);
        }
        else
        {
            app.Engine.Drawing.SetException(new EngineException("No paint."));
        }

        await drawing;
        Assert.Equal(isStopped ? "" : "No paint.", app.Chat.PictureProblem);
        await app.SayAsync("Look");

        Assert.Equal("Look", app.Engine.Asked);
        Assert.Empty((await new ChatHistoryStore(AppFolders.Data).OpenAsync("anna")).Pictures);
    });

    [Fact]
    public void NewPicture_ReplacesAPortrait_OnlyWhenItIsWanted() => TestApp.Run(async app =>
    {
        await new CharacterStore(AppFolders.Data).SavePortraitAsync("anna", PngEncoder.Encode(new byte[12], 2, 2));
        await app.Characters.LoadAsync();
        var before = app.Characters.Selected!.Portrait;
        app.Engine.Drawing.SetResult();

        await app.Characters.DrawCommand.ExecuteAsync(null);
        Assert.True(app.Characters.Selected.HasDrawing);
        Assert.Same(before, app.Characters.Selected.Portrait);

        await app.Characters.KeepDrawingCommand.ExecuteAsync(null);
        Assert.False(app.Characters.Selected.HasDrawing);
        Assert.NotSame(before, app.Characters.Selected.Portrait);
    });

    [Fact]
    public void Chat_ShowsANewPortrait_BeforeTheModelsAreLoaded_AndWhenItGoesOn() => TestApp.Run(async app =>
    {
        var store = new CharacterStore(AppFolders.Data);
        await store.SavePortraitAsync("anna", PngEncoder.Encode(new byte[12], 2, 2));
        app.Engine.ChatLoading = new TaskCompletionSource<bool>();
        var starting = app.Chat.StartAsync();
        await TestApp.Until(() => app.Engine.Count("load chat chat") == 1);
        var first = app.Chat.Portrait;
        Assert.NotNull(first);
        app.Engine.ChatLoading.SetResult(true);
        await starting;
        Assert.Same(first, app.Chat.Portrait);

        await store.SavePortraitAsync("anna", PngEncoder.Encode(new byte[27], 3, 3));
        await app.StartChatAsync();
        Assert.Equal(1, app.Engine.Count("load chat chat"));
        Assert.NotSame(first, app.Chat.Portrait);
    });

    [Fact]
    public void NewCharacter_BeforeTheScreenWasOpen_ShowsTheOthersToo() => TestApp.Run(async app =>
    {
        await app.Characters.NewAsync();

        Assert.Equal(["Anna", "Bert", "New character"], app.Characters.Characters.Select(c => c.Name));
        app.Characters.Form.Description = "someone";
        await app.Characters.GenerateCommand.ExecuteAsync(null);

        // The fake model writes nonsense, which has to end in a message and not in a crash.
        Assert.Contains("name or personality", app.Characters.Error);
    });

    [Fact]
    public void Drawing_SurvivesALookAtAnotherScreen() => TestApp.Run(async app =>
    {
        await app.Characters.LoadAsync();
        app.Characters.Selected!.DrawingPng = PngEncoder.Encode(new byte[12], 2, 2);

        await app.Characters.LoadAsync();

        Assert.True(app.Characters.Characters.Single(c => c.Character.Id == "anna").HasDrawing);
    });

    [Fact]
    public void OpeningTheScreenAgain_WhileAChangeIsStored_LosesNothing() => TestApp.Run(async app =>
    {
        await app.Characters.LoadAsync();
        for (var i = 0; i < 40; i++)
        {
            app.Characters.Selected!.Name = $"Anna {i}";
            await app.Characters.LoadAsync();

            Assert.Equal("", app.Characters.Error);
            Assert.Equal([$"Anna {i}", "Bert"], app.Characters.Characters.Select(c => c.Name));
        }
    });

    [Fact]
    public void ChangeInSettings_WhileTheScreenStillLoads_IsKept() => TestApp.Run(async app =>
    {
        var settings = new SettingsViewModel(app.Services);
        await settings.LoadAsync();
        async Task<(bool Shown, bool Stored)> ReadAsync()
        {
            await settings.WaitForStoringAsync();
            return (settings.IsCompact, (await AppSettings.LoadAsync(AppFolders.Data)).IsCompact);
        }

        // The second visit: what the screen shows is still read while the user already changes something.
        app.Engine.VoiceReading = new TaskCompletionSource();
        var reads = app.Engine.Count("read voice voice1");
        var loading = settings.LoadAsync();
        await TestApp.Until(() => app.Engine.Count("read voice voice1") > reads);
        settings.IsCompact = true;
        app.Engine.VoiceReading.SetResult();
        await loading;
        Assert.Equal((true, true), await ReadAsync());

        // There and back again: two visits load at the same time. When the first ends, the second is about to show what it
        // has read, and a change at that very moment counts too. It has to be tried often, because it is so short.
        app.Engine.VoiceReading = null;
        for (var i = 0; i < 60; i++)
        {
            var (first, second) = (settings.LoadAsync(), settings.LoadAsync());
            await Task.WhenAny(first, second);
            var wanted = settings.IsCompact = !settings.IsCompact;
            await Task.WhenAll(first, second);
            Assert.Equal((wanted, wanted), await ReadAsync());
        }
    });

    [Fact]
    public void AnswerInSetup_WhileTheScreenIsReadAgain_IsKept() => TestApp.Run(async app =>
    {
        var setup = new FirstRunViewModel(app.Services);
        await setup.LoadAsync();
        for (var i = 0; i < 20; i++)
        {
            var loading = setup.LoadAsync();
            setup.UserName = $"Peter {i}";
            await loading;
            Assert.Equal($"Peter {i}", setup.UserName);
        }
    });

    [Fact]
    public void ChangeOnAModel_WhileTheScreenIsReadAgain_StaysOnTheScreen() => TestApp.Run(async app =>
    {
        await app.Models.LoadAsync();
        var loading = app.Models.LoadAsync();

        // A card that is still shown takes changes, and is replaced a moment later.
        app.Models.Models.FirstOrDefault(m => m.IsChat)?.Temperature = 0.3;
        await loading;
        await app.Models.WaitForStoringAsync();

        var stored = (await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync())).Entries.Single(e => e.Role == ModelRole.Chat).Sampler?.Temperature;
        var shown = app.Models.Models.Single(m => m.IsChat).Temperature;
        Assert.Equal(stored ?? shown, shown);
    });

    [Fact]
    public void LookingAtACharacter_WritesNothing_AndAVoiceThatIsAwayComesBack() => TestApp.Run(async app =>
    {
        var store = new CharacterStore(AppFolders.Data);
        await store.SaveAsync(new Character { Id = "bert", Name = "Bert", Voice = new CharacterVoice { ModelId = "voice2", Engine = "fake-tts", VoiceId = "w", Speed = 1.1 } });
        async Task<CharacterItemViewModel> LookAtAsync(string name)
        {
            await app.Characters.LoadAsync();
            var item = app.Characters.Selected = app.Characters.Characters.Single(c => c.Name == name);
            await TestApp.Until(() => app.Characters.Voices.Count == 2 && item.VoiceId is { Length: > 0 });
            await Task.Delay(50);
            await app.Characters.WaitForStoringAsync();
            return item;
        }

        // Nobody chose a voice for Anna, so she goes on with the one everybody has, whichever that is later.
        Assert.Equal("v", (await LookAtAsync("Anna")).VoiceId);
        Assert.Null((await store.LoadAsync("anna"))!.Voice);

        // Bert's voice model is away, for example on a drive that is not connected. Another one stands in.
        var file = Path.Combine(app.Files.Folder, "voice2.onnx");
        File.Move(file, file + ".away");
        var bert = await LookAtAsync("Bert");
        Assert.Equal("voice1", bert.VoiceModel);
        bert.Persona = "Loud.";
        await app.Characters.WaitForStoringAsync();
        var stored = (await store.LoadAsync("bert"))!;
        Assert.Equal(("Loud.", "voice2", "w", 1.1), (stored.Persona, stored.Voice!.ModelId, stored.Voice.VoiceId, stored.Voice.Speed));

        File.Move(file + ".away", file);
        bert = await LookAtAsync("Bert");
        Assert.Equal(("voice2", "w"), (bert.VoiceModel, bert.VoiceId));

        // What the user chooses is stored, with the voice that came with the model.
        bert.VoiceModel = "voice1";
        await TestApp.Until(() => bert.Character.Voice?.ModelId == "voice1");
        await app.Characters.WaitForStoringAsync();
        Assert.Equal(("voice1", "w"), ((await store.LoadAsync("bert"))!.Voice!.ModelId, (await store.LoadAsync("bert"))!.Voice!.VoiceId));
    });

    [Fact]
    public void VoicesThatComeLate_DoNotReplaceThoseOfWhoIsShownNow() => TestApp.Run(async app =>
    {
        await new CharacterStore(AppFolders.Data).SaveAsync(new Character { Id = "bert", Name = "Bert", Voice = new CharacterVoice { ModelId = "voice2", VoiceId = "late" } });
        await app.Characters.LoadAsync();
        var (anna, bert) = (app.Characters.Characters.Single(c => c.Name == "Anna"), app.Characters.Characters.Single(c => c.Name == "Bert"));
        Assert.Equal(["v", "w"], app.Characters.Voices.Select(v => v.Id));

        // The files of Bert's voice model are slow to read, and meanwhile the user goes back to Anna.
        app.Engine.VoiceReading = new TaskCompletionSource();
        app.Characters.Selected = bert;
        await TestApp.Until(() => app.Engine.Count("read voice voice2") == 1);
        app.Characters.Selected = anna;
        app.Engine.VoiceReading.SetResult();
        await Task.Delay(200);
        Assert.Equal(["v", "w"], app.Characters.Voices.Select(v => v.Id));

        app.Characters.Selected = bert;
        await TestApp.Until(() => app.Characters.Voices.Count == 3);
        Assert.Equal("late", bert.VoiceId);
        Assert.Equal((1, 0), (app.Engine.Count("read voice voice2"), app.Engine.Count("load voice voice2")));
    });

    [Fact]
    public void LookingAtCharacters_LoadsNoModel_AndStopsNoConversation() => TestApp.Run(async app =>
    {
        app.Engine.DesignsVoices = true;
        await new CharacterStore(AppFolders.Data).SaveAsync(new Character { Id = "bert", Name = "Bert", Voice = new CharacterVoice { ModelId = "voice2", VoiceId = "w" } });
        await app.Characters.LoadAsync();
        Assert.Equal(("Anna", 2, true), (app.Characters.Selected!.Name, app.Characters.Voices.Count, app.Characters.CanDesignVoice));
        Assert.DoesNotContain(app.Engine.Events, e => e.StartsWith("load", StringComparison.Ordinal));

        // Bert speaks with another voice model than Anna, who is talking.
        await app.StartChatAsync();
        app.Chat.IsOnScreen = false;
        await app.Characters.LoadAsync();
        var bert = app.Characters.Selected = app.Characters.Characters.Single(c => c.Name == "Bert");
        await TestApp.Until(() => app.Engine.Count("read voice voice2") > 0 && app.Characters.Voices.Count == 2);
        Assert.Equal(("w", true, 0), (bert.VoiceId, app.Chat.IsLiveElsewhere, app.Engine.Count("load voice voice2")));
    });

    [Fact]
    public void Talk_DuringAPreview_OpensTheChosenCharacter() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        Assert.Equal("Anna", app.Chat.CharacterName);
        await app.Characters.LoadAsync();
        app.Characters.Selected = app.Characters.Characters.Single(c => c.Name == "Bert");
        app.Engine.HoldsVoice = true;
        var preview = app.Characters.PreviewCommand.ExecuteAsync(null);
        Assert.True(app.Characters.IsSpeaking);
        Assert.Equal("Stop", app.Characters.ListenText);

        Assert.True(await app.Characters.ChooseForChatAsync());
        await preview;
        app.Engine.HoldsVoice = false;
        await app.StartChatAsync();

        Assert.Equal("Bert", app.Chat.CharacterName);
    });

    /// <summary>Something said to a character before the app was opened.</summary>
    private static async Task SaidBeforeAsync(string characterId, params string[] texts)
    {
        var store = new ChatHistoryStore(AppFolders.Data);
        var id = (await store.OpenAsync(characterId)).Id;
        for (var i = 0; i < texts.Length; i++)
        {
            await store.AddMessageAsync(id, i, new ChatMessage(i % 2 == 0 ? ChatRole.User : ChatRole.Assistant, texts[i]));
        }
    }

    private static int CountLoads(TestApp app) => app.Engine.Count("load chat chat");

    [Fact]
    public void OpeningTheApp_ShowsTheLastConversation_AndLoadsNothing_UntilTheUserBegins() => TestApp.Run(async app =>
    {
        await SaidBeforeAsync("anna", "Hello", "Good evening.");
        await app.Chat.OpenAsync();

        Assert.Equal(("Anna", true, false, false), (app.Chat.CharacterName, app.Chat.IsResting, app.Chat.IsLoading, app.Chat.IsReady));
        Assert.Equal(["Hello", "Good evening."], app.Chat.Messages.Select(m => m.Text));
        Assert.Equal(("Talk to Anna", "Talk to Anna", ""), (app.Chat.StartText, app.Chat.TalkButtonName, app.Chat.Error));

        // Nothing of it can be changed before somebody is there to answer.
        Assert.False(app.Chat.EditCommand.CanExecute(app.Chat.Messages[0]) || app.Chat.RememberCommand.CanExecute(app.Chat.Messages[0]) || app.Chat.GoOnCommand.CanExecute(null));

        // Another visit changes nothing, and neither do other models or the key that talks from other apps while another screen is open.
        await app.Chat.OpenAsync();
        await app.Chat.UseNewModelsAsync();
        app.Chat.IsOnScreen = false;
        app.Chat.StartTalking();
        app.Chat.IsOnScreen = true;
        Assert.Equal((true, false, 0, 2), (app.Chat.IsResting, app.Chat.IsOpen, CountLoads(app), app.Chat.Messages.Count));

        app.Chat.StartTalking();
        Assert.Equal((false, true), (app.Chat.IsResting, app.Chat.IsLoading));
        await TestApp.Until(() => app.Chat.IsReady && !app.Chat.IsLoading);
        Assert.Equal(("Hold to talk", 1), (app.Chat.TalkButtonName, CountLoads(app)));
        Assert.Equal(["Hello", "Good evening."], app.Chat.Messages.Select(m => m.Text));
        Assert.Equal("You said again.", await app.SayAsync("again"));
        Assert.Equal(4, (await new ChatHistoryStore(AppFolders.Data).OpenAsync("anna")).Messages.Count);

        // From now on the chat goes on by itself after a visit elsewhere.
        await app.Chat.PauseAsync();
        await app.Chat.OpenAsync();
        Assert.Equal((true, false), (app.Chat.IsReady, app.Chat.IsResting));
    });

    [Fact]
    public void WritingToACharacterWhoRests_WakesThem_AndIsSentThen() => TestApp.Run(async app =>
    {
        await app.Chat.OpenAsync();
        Assert.Equal((true, "Type a message"), (app.Chat.IsResting, app.Chat.InputHint));
        Assert.False(app.Chat.SendCommand.CanExecute(null));
        app.Engine.ChatLoading = new TaskCompletionSource<bool>();
        app.Chat.Input = "Good morning";
        app.Chat.SendCommand.Execute(null);

        await TestApp.Until(() => CountLoads(app) == 1);
        Assert.Equal((true, "Then your message is sent: “Good morning”", "Good morning"), (app.Chat.IsLoading, app.Chat.WaitingText, app.Chat.Input));
        Assert.Empty(app.Chat.Messages);

        app.Engine.ChatLoading.SetResult(true);
        await TestApp.Until(() => app.Chat.Messages.Count == 2 && app.Chat.State == ConversationState.Idle);
        Assert.Equal(["Good morning", "You said Good morning."], app.Chat.Messages.Select(m => m.Text));
        Assert.Equal(("", "", true), (app.Chat.Input, app.Chat.WaitingText, app.Chat.IsReady));
    });

    [Fact]
    public void ChoosingSomeoneElse_WhileACharacterRests_OnlyShowsThem() => TestApp.Run(async app =>
    {
        await SaidBeforeAsync("anna", "Hello", "Good evening.");
        await SaidBeforeAsync("bert", "Hi Bert");
        await app.Chat.OpenAsync();

        app.Chat.CharacterId = "bert";
        await TestApp.Until(() => app.Chat.Messages.Count == 1);
        await TestApp.Until(() => app.Chat.CharacterName == "Bert" && app.Chat.IsResting);
        Assert.Equal(("Hi Bert", "Talk to Bert", 0), (app.Chat.Messages[0].Text, app.Chat.StartText, CountLoads(app)));

        // An earlier conversation is shown as well, until the user says on that screen that it goes on.
        await app.Past.LoadAsync();
        await app.Past.Conversations[0].DeleteCommand.ExecuteAsync(null);
        await app.Chat.OpenAsync();
        Assert.Equal((0, true, 0), (app.Chat.Messages.Count, app.Chat.IsResting, CountLoads(app)));

        // "Talk" on the Characters screen: the visit that follows starts it.
        app.Chat.IsWanted = true;
        await app.Chat.OpenAsync();
        Assert.Equal((true, "Bert", 1), (app.Chat.IsReady, app.Chat.CharacterName, CountLoads(app)));
    });

    [Fact]
    public void SceneRests_LikeACharacter_AndANewOneStartsAtOnce() => TestApp.Run(async app =>
    {
        await app.Chat.OpenAsync();
        await app.Chat.NewSceneCommand.ExecuteAsync(null);
        app.Chat.SceneMembers.Single(m => m.Id == "bert").IsThere = true;
        Assert.Equal((true, 0), (app.Chat.IsResting, CountLoads(app)));
        await app.Chat.SaveSceneCommand.ExecuteAsync(null);
        Assert.Equal((true, true, 1), (app.Chat.IsScene, app.Chat.IsReady, CountLoads(app)));
        app.Engine.Reply = "Anna: Sit here.";
        await app.SayAsync("Hello");

        // As after the next start of the app.
        await app.Chat.PauseAsync();
        app.Chat.IsWanted = false;
        app.Chat.UseNewMemory();
        await app.Chat.OpenAsync();
        Assert.Equal((true, "Start the scene", 2), (app.Chat.IsResting, app.Chat.StartText, app.Chat.Speakers.Count));
        Assert.Equal([null, "Anna"], app.Chat.Messages.Select(m => m.Speaker?.Name));

        // One that cannot begin says so at once, with the way to change it.
        await new CharacterStore(AppFolders.Data).SaveAsync(new Character { Id = "carl", Name = "Carl" });
        new CharacterStore(AppFolders.Data).Delete("bert");
        await app.Chat.OpenAsync();
        Assert.Equal((false, true, true, 1), (app.Chat.IsResting, app.Chat.HasError, app.Chat.NeedsScene, CountLoads(app)));
    });

    [Fact]
    public void WordsForSomeone_AreNotSentToSomebodyElse_WhoIsChosenMeanwhile() => TestApp.Run(async app =>
    {
        await app.Chat.OpenAsync();
        app.Engine.ChatLoading = new TaskCompletionSource<bool>();
        app.Chat.Input = "Good morning, Anna";
        app.Chat.SendCommand.Execute(null);
        await TestApp.Until(() => CountLoads(app) == 1);

        app.Chat.CharacterId = "bert";
        app.Engine.ChatLoading.SetResult(true);
        await TestApp.Until(() => !app.Chat.IsLoading && app.Chat.CharacterName == "Bert" && app.Chat.IsReady);

        Assert.Equal(("Good morning, Anna", ""), (app.Chat.Input, app.Chat.WaitingText));
        Assert.Empty(app.Chat.Messages);
    });

    [Fact]
    public void CharacterWhoCannotWakeUp_SaysWhy_AndNothingWrittenIsLost() => TestApp.Run(async app =>
    {
        await app.Chat.OpenAsync();
        app.Engine.ChatLoading = new TaskCompletionSource<bool>();
        app.Chat.Input = "Good morning";
        app.Chat.SendCommand.Execute(null);
        await TestApp.Until(() => CountLoads(app) == 1);
        app.Engine.ChatLoading.SetException(new EngineException("Not enough memory."));
        await TestApp.Until(() => app.Chat.HasError && !app.Chat.IsLoading);

        Assert.Equal(("Not ready to talk yet", false, false, "Good morning", ""),
            (app.Chat.ErrorTitle, app.Chat.IsResting, app.Chat.IsReady, app.Chat.Input, app.Chat.WaitingText));
        app.Engine.ChatLoading = null;
        await app.StartChatAsync();
        Assert.Empty(app.Chat.Messages);
        Assert.True(app.Chat.SendCommand.CanExecute(null));
    });

    [Fact]
    public void ChoosingSomeoneElse_WhileTheChatLoads_EndsWithThem() => TestApp.Run(async app =>
    {
        app.Engine.ChatLoading = new TaskCompletionSource<bool>();
        var starting = app.Chat.StartAsync();
        await TestApp.Until(() => app.Engine.Count("load chat chat") == 1);

        app.Chat.CharacterId = "bert";
        await Task.Delay(100);
        app.Engine.ChatLoading.SetResult(true);
        await starting;

        // On a slow PC the choice is stored only after that, and the chat then starts once more.
        await TestApp.Until(() => !app.Chat.IsLoading && app.Chat.CharacterName == "Bert");

        Assert.Equal(("Bert", "bert", true), (app.Chat.CharacterName, app.Chat.CharacterId, app.Chat.IsReady));
    });

    [Fact]
    public void WithoutAMicrophone_TypingWorks_AndTheLastWordsCanBeCorrected() => TestApp.Run(async app =>
    {
        app.Microphone.IsMissing = true;
        await app.StartChatAsync();
        await TestApp.Until(() => !app.Chat.HasMicrophone);
        Assert.Contains("you can type", app.Chat.Hint);
        Assert.False(app.Chat.SendCommand.CanExecute(null));

        Assert.Equal("You said My name is Myra.", await app.SayAsync("My name is Myra"));
        app.Chat.TakeBackCommand.Execute(null);
        await TestApp.Until(() => app.Chat.Input.Length > 0);

        Assert.Equal("My name is Myra", app.Chat.Input);
        Assert.Empty(app.Chat.Messages);
        Assert.Equal("You said My name is Mira.", await app.SayAsync("My name is Mira"));
        Assert.Equal(2, (await new ChatHistoryStore(AppFolders.Data).OpenAsync("anna")).Messages.Count);

        // Plugged in again: the next visit to the chat finds it.
        app.Microphone.IsMissing = false;
        await app.StartChatAsync();
        await Task.Delay(50);
        Assert.True(app.Chat.HasMicrophone);
    });

    [Fact]
    public void PastConversation_GoesOn_WhereItWasLeft() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        await app.SayAsync("ships");
        await app.Chat.StartOverCommand.ExecuteAsync(null);
        Assert.Empty(app.Chat.Messages);
        await app.SayAsync("rain");

        await app.Past.LoadAsync();
        Assert.Equal(("Past conversations with Anna", false), (app.Past.Title, app.Past.IsEmpty));
        Assert.Equal([("rain", true), ("ships", false)], app.Past.Conversations.Select(c => (c.Title, c.Conversation.IsCurrent)));
        var opened = 0;
        app.Past.Opened += () => opened++;
        await app.Past.Conversations[1].OpenCommand.ExecuteAsync(null);
        await app.StartChatAsync();

        Assert.Equal((1, ""), (opened, app.Past.Error));
        Assert.Equal(["ships", "You said ships."], app.Chat.Messages.Select(m => m.Text));
        await app.SayAsync("sails");
        await app.Past.LoadAsync();
        Assert.Equal([("ships", 4, true), ("rain", 2, false)],
            app.Past.Conversations.Select(c => (c.Title, c.Conversation.MessageCount, c.Conversation.IsCurrent)));
    });

    [Fact]
    public void Relationship_IsLearned_ShownAndCorrectedInTheEditor() => TestApp.Run(async app =>
    {
        app.Engine.Json = """{"facts":[],"feeling":"Anna is grateful to Friend for the help.","change":"warmer"}""";
        await app.StartChatAsync();
        await app.SayAsync("Let me carry that for you.");
        await app.Chat.StartOverCommand.ExecuteAsync(null);
        await app.SayAsync("Hello");
        Assert.Contains("Anna is friendly with Friend. Anna is grateful to Friend for the help.", app.Engine.Instructions);

        await app.Characters.LoadAsync();
        var anna = app.Characters.Selected!;
        await TestApp.Until(() => anna.Feeling.Length > 0);
        Assert.Equal(("Friendly", "Anna is grateful to Friend for the help.", true),
            (CharacterItemViewModel.RelationshipLevels[anna.RelationshipLevel], anna.Feeling, anna.HasMemory));
        anna.RelationshipLevel = 1;
        anna.Feeling = "Anna does not trust Friend since the lie about the letter.";
        await app.Characters.WaitForStoringAsync();
        Assert.Equal(new Relationship(-2, "{{char}} does not trust {{user}} since the lie about the letter."),
            await new ChatHistoryStore(AppFolders.Data).LoadRelationshipAsync("anna"));

        await app.StartChatAsync();
        await app.SayAsync("And now?");
        Assert.Contains("Anna distrusts Friend. Anna does not trust Friend since the lie about the letter.", app.Engine.Instructions);
    });

    [Fact]
    public void Memory_CanBeSeenAndCorrected_AndClearedInTheSettings() => TestApp.Run(async app =>
    {
        app.Engine.Json = """{"facts":["Friend has a dog called Rex.","Friend lives in Riga."]}""";
        await app.StartChatAsync();
        await app.SayAsync("My dog is called Rex.");
        await app.Chat.StartOverCommand.ExecuteAsync(null);
        await app.SayAsync("Hello");
        Assert.Contains("- Friend has a dog called Rex.", app.Engine.Instructions);

        await app.Characters.LoadAsync();
        var anna = app.Characters.Selected!;
        await TestApp.Until(() => anna.Memory.Count == 2);
        anna.Memory[0].Text = "Friend has a cat called Rex.";
        await anna.Memory[1].RemoveCommand.ExecuteAsync(null);
        anna.AddMemoryCommand.Execute(null);
        anna.Memory[^1].Text = "Friend likes tea.";
        await app.Characters.WaitForStoringAsync();
        Assert.Equal(["{{user}} has a cat called Rex."], await new ChatHistoryStore(AppFolders.Data).LoadMemoryAsync("anna"));

        // What the user writes down by hand is not to be merged or dropped.
        Assert.Equal(["{{user}} likes tea."], await new ChatHistoryStore(AppFolders.Data).LoadPinnedAsync("anna"));

        // The running conversation takes it over, and goes on where it was.
        await app.StartChatAsync();
        Assert.Equal(["Hello", "You said Hello."], app.Chat.Messages.Select(m => m.Text));
        await app.SayAsync("And now?");
        Assert.Contains("has a cat called Rex", app.Engine.Instructions);
        Assert.DoesNotContain("Riga", app.Engine.Instructions);

        var cleared = 0;
        var settings = new SettingsViewModel { MemoryCleared = () => { cleared++; app.Chat.UseNewMemory(); } };
        await settings.LoadAsync();
        Assert.Equal(("2 things about you, remembered by 1 character", true), (settings.MemoryText, settings.ClearMemoryCommand.CanExecute(null)));
        settings.Confirm = (_, _) => Task.FromResult(false);
        await settings.ClearMemoryCommand.ExecuteAsync(null);
        Assert.True(settings.HasMemory);
        settings.Confirm = (_, _) => Task.FromResult(true);
        await settings.ClearMemoryCommand.ExecuteAsync(null);
        Assert.Equal((1, false, false), (cleared, settings.HasMemory, settings.ClearMemoryCommand.CanExecute(null)));

        // Neither from here nor from the old conversations does it come back.
        await app.StartChatAsync();
        await app.Chat.StartOverCommand.ExecuteAsync(null);
        await app.SayAsync("Who am I?");
        Assert.DoesNotContain("Rex", app.Engine.Instructions);
    });

    [Fact]
    public void HugePicture_IsRefusedBeforeItIsUnpacked() => TestApp.Run(_ =>
    {
        // Twenty thousand pixels each way: a few kilobytes on the disk, over a gigabyte in memory.
        const int side = 20_000;
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(
            side, side, 96, 96, System.Windows.Media.PixelFormats.BlackWhite, null, new byte[side / 8 * side], side / 8)));
        using var file = new MemoryStream();
        encoder.Save(file);
        Assert.InRange(file.Length, 1, 1_000_000);

        Assert.Contains("too large", Assert.Throws<InvalidDataException>(() => Services.Pictures.ToPng(file.ToArray())).Message);
        Assert.NotEmpty(Services.Pictures.ToPng(PngEncoder.Encode(new byte[12], 2, 2)));
        return Task.CompletedTask;
    });

    [Fact]
    public void Settings_DeleteAllConversations_AlsoTheOpenOne() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        await app.SayAsync("My secret.");
        var settings = new SettingsViewModel { DeleteAllConversations = app.Chat.DeleteAllConversationsAsync };
        await settings.LoadAsync();
        Assert.Equal((true, "1 is saved, on this PC only."), (settings.HasConversations, settings.ConversationsText));

        settings.Confirm = (_, _) => Task.FromResult(false);
        await settings.DeleteConversationsCommand.ExecuteAsync(null);
        Assert.True(settings.HasConversations);
        settings.Confirm = (_, _) => Task.FromResult(true);
        await settings.DeleteConversationsCommand.ExecuteAsync(null);
        Assert.Equal(("", false), (settings.Error, settings.HasConversations));

        await app.StartChatAsync();
        Assert.Empty(app.Chat.Messages);
        Assert.Equal("You said Hello.", await app.SayAsync("Hello"));
    });

    [Fact]
    public void TalkKey_IsChosenByPressingIt_AndStored() => TestApp.Run(async app =>
    {
        var chosen = new List<string?>();
        var settings = new SettingsViewModel { TalkKeyChosen = (key, taps) => chosen.Add($"{key ?? "none"} {(taps ? "tap" : "hold")}") };
        await settings.LoadAsync();
        Assert.Equal(("Choose a key…", false), (settings.TalkKeyText, settings.HasTalkKey));

        settings.ChooseTalkKeyCommand.Execute(null);
        Assert.Equal("Press a key or mouse side button…", settings.TalkKeyText);
        settings.FinishChoosingTalkKey(Core.Input.TalkKey.Of(0x7C, Core.Input.KeyModifiers.Ctrl));
        settings.TalkKeyWay = 1;
        await settings.WaitForStoringAsync();
        Assert.Equal(("Ctrl+F13", true), (settings.TalkKeyText, settings.HasTalkKey));
        var stored = await AppSettings.LoadAsync(AppFolders.Data);
        Assert.Equal(("Ctrl+F13", true), (stored.TalkKey, stored.TalkKeyTaps));

        // Esc while choosing keeps the key, and the key works again meanwhile.
        settings.ChooseTalkKeyCommand.Execute(null);
        settings.FinishChoosingTalkKey(null);
        settings.TurnOffTalkKeyCommand.Execute(null);
        await settings.WaitForStoringAsync();
        Assert.Equal(["none hold", "Ctrl+F13 hold", "Ctrl+F13 tap", "none tap", "Ctrl+F13 tap", "none tap"], chosen);
        Assert.Null((await AppSettings.LoadAsync(AppFolders.Data)).TalkKey);
    });

    [Theory]
    [InlineData("[warm] *She smiles.* Come in, the tea is ready.", "Come in, the tea is ready.")]
    [InlineData("*She only nods.*", "She only nods.")]
    public void SmallWindow_ShowsTheSpokenWords(string reply, string shown) => Assert.Equal(shown, Views.SmallWindow.Shorten(reply));

    [Fact]
    public void SmallWindow_ShowsTheEndOfALongReply()
    {
        var shown = Views.SmallWindow.Shorten(string.Join(' ', Enumerable.Range(1, 100).Select(i => $"word{i}")));
        Assert.StartsWith("…word", shown);
        Assert.EndsWith("word100", shown);
        Assert.InRange(shown.Length, 100, 181);
    }

    [Fact]
    public void DebugLog_ShowsWhatTheModelGotAndAnswered() => TestApp.Run(async app =>
    {
        var settings = new SettingsViewModel();
        await settings.LoadAsync();
        Assert.False(settings.KeepsDebugLog);
        settings.KeepsDebugLog = true;
        await settings.WaitForStoringAsync();
        Assert.True((await AppSettings.LoadAsync(AppFolders.Data)).KeepsDebugLog);
        var log = new DebugViewModel(System.Windows.Threading.Dispatcher.CurrentDispatcher);
        log.Open();
        await app.StartChatAsync();
        await app.SayAsync("Good morning.");
        await TestApp.Until(() => log.Entries.Any(e => e.Text.Contains("You said Good morning..") && e.Text.Contains("PROMPT")));

        var path = Path.Combine(AppFolders.Data, "log.txt");
        await log.SaveAsync(path);
        Assert.Contains("Good morning.", await File.ReadAllTextAsync(path));
        log.ClearCommand.Execute(null);
        Assert.True(log.IsEmpty);
        log.Close();
        settings.KeepsDebugLog = false;
        await settings.WaitForStoringAsync();
        Assert.False(DebugLog.IsOn);
    });

    [Fact]
    public void Facts_AreOneLineEach_AndKeepTheKeysOfImportedOnes() => TestApp.Run(async app =>
    {
        var store = new CharacterStore(AppFolders.Data);
        await store.SaveAsync((await store.LoadAsync("anna"))! with { Greeting = "Hi!", Lore = [new() { Keys = ["sea"], Text = "The sea\nis cold." }, new() { Text = "Old fact." }] });
        app.Characters.Wanted = "anna";
        await app.Characters.LoadAsync();
        var anna = app.Characters.Selected!;
        Assert.Equal("[sea] The sea is cold.\nOld fact.", anna.Facts);

        anna.Facts = "[sea] The sea is cold.\r\n\r\n New fact. \r\n[boat] It leaks.";
        await app.Characters.WaitForStoringAsync();

        var saved = (await store.LoadAsync("anna"))!;
        Assert.Equal([("sea", "The sea\nis cold."), ("", "New fact."), ("boat", "It leaks.")], saved.Lore.Select(l => (string.Concat(l.Keys), l.Text)));
        Assert.Equal("Hi!", saved.Greeting);
    });

    [Fact]
    public void Import_SaysWhatTheCardHadBeside() => TestApp.Run(async app =>
    {
        await app.Characters.LoadAsync();
        string Card(string name, string more) => app.Files.Write(name + ".json", System.Text.Encoding.UTF8.GetBytes($$"""{ "data": { "name": "{{name}}"{{more}} } }"""));

        await app.Characters.ImportAsync([Card("Cleo", "")]);
        Assert.False(app.Characters.HasImportNote);

        await app.Characters.ImportAsync([Card("Dora", """, "system_prompt": "x", "alternate_greetings": ["a", "b"] """)]);
        Assert.StartsWith("Dora was imported without its system prompt and 2 other greetings.", app.Characters.ImportNote);
        app.Characters.CloseImportNoteCommand.Execute(null);
        Assert.False(app.Characters.HasImportNote);
    });

    [Fact]
    public void Export_AndImportAgain_MakesASecondCharacter() => TestApp.Run(async app =>
    {
        await new ChatHistoryStore(AppFolders.Data).ChangeMemoryAsync("bert", null, "{{user}} likes tea.");
        app.Characters.Wanted = "bert";
        await app.Characters.LoadAsync();
        Assert.Equal(("Bert", "Bert.json"), (app.Characters.Selected!.Name, app.Characters.SuggestExport(CharacterFileKind.Card)));
        await new CharacterStore(AppFolders.Data).SavePortraitAsync("bert", PngEncoder.Encode(new byte[12], 2, 2));
        await app.Characters.LoadAsync();
        Assert.Equal(("Bert.png", "Bert.zip"), (app.Characters.SuggestExport(CharacterFileKind.Card), app.Characters.SuggestExport(CharacterFileKind.Whole)));

        var path = Path.Combine(AppFolders.Data, "Bert.png");
        await app.Characters.ExportAsync(path, CharacterFileKind.Card);
        await app.Characters.ImportAsync([path]);

        Assert.Equal(("", "bert-2", "Bert"), (app.Characters.Error, app.Characters.Selected!.Character.Id, app.Characters.Selected.Name));
        Assert.NotNull(app.Characters.Selected.Portrait);
        Assert.Empty(await new ChatHistoryStore(AppFolders.Data).LoadMemoryAsync("bert-2"));
    });

    [Fact]
    public void WholeCharacter_ComesBackWithItsPicturesAndVoice() => TestApp.Run(async app =>
    {
        app.Engine.DesignsVoices = true;
        var store = new CharacterStore(AppFolders.Data);
        await store.SaveAsync(new Character
        {
            Id = "cleo", Name = "Cleo", Changes = ["Be more suspicious."], ModelOverrides = new() { Chat = "only-there" },
            Voice = new CharacterVoice { ModelId = "voice2", VoiceId = OwnVoice.Id, SampleText = "Hello there." },
        });
        await store.SavePortraitAsync("cleo", PngEncoder.Encode(new byte[12], 2, 2));
        await store.AddPictureAsync("cleo", PngEncoder.Encode(new byte[27], 3, 3));
        await WavFile.WriteAsync(OwnVoice.PathOf(store.FolderOf("cleo")), new SpeechAudio(new float[24_000], 24_000));
        app.Characters.Wanted = "cleo";
        await app.Characters.LoadAsync();
        var path = Path.Combine(AppFolders.Data, "Cleo.zip");
        await app.Characters.ExportAsync(path, CharacterFileKind.Whole);
        var broken = app.Files.Write("broken.zip", [.. "PK\u0003\u0004"u8, 1, 2, 3]);

        // One that is broken does not stop the other, and a chat model that is not here is not asked for.
        await app.Characters.ImportAsync([broken, path]);

        var copy = app.Characters.Selected!;
        Assert.StartsWith("broken.zip: This character file is damaged.", app.Characters.Error);
        Assert.Equal(("cleo-2", 2, OwnVoice.Id, "voice2", ""), (copy.Character.Id, copy.Gallery.Count, copy.VoiceId, copy.VoiceModel, copy.ChatModel));
        Assert.Equal(("Be more suspicious.", false), (Assert.Single(copy.Character.Changes), app.Characters.HasImportNote));
        Assert.NotNull(copy.Portrait);
        Assert.Null((await store.LoadAsync("cleo-2"))!.ModelOverrides.Chat);

        // Where no voice model copies voices, the app says why they sound different.
        app.Engine.DesignsVoices = false;
        await app.Characters.LoadAsync();
        await app.Characters.ImportAsync([path]);
        Assert.Equal(("", "cleo-3"), (app.Characters.Error, app.Characters.Selected!.Character.Id));
        Assert.StartsWith("Cleo's own voice came along", app.Characters.ImportNote);
    });

    [Fact]
    public void WholeCharacterWithConversations_AsksFirst_AndGoesOnWhereItStopped() => TestApp.Run(async app =>
    {
        var history = new ChatHistoryStore(AppFolders.Data);
        await history.AddMessageAsync((await history.OpenAsync("bert")).Id, 0, new ChatMessage(ChatRole.User, "The key is under the flowerpot."));
        await history.ChangeMemoryAsync("bert", null, "{{user}} likes tea.");
        app.Characters.Wanted = "bert";
        await app.Characters.LoadAsync();
        Assert.Equal("Bert with conversations.zip", app.Characters.SuggestExport(CharacterFileKind.WithConversations));

        // Only this kind asks, and says what is in the file.
        var questions = new List<string>();
        app.Characters.Confirm = (title, question) =>
        {
            questions.Add($"{title}: {question}");
            return Task.FromResult(false);
        };
        Assert.True(await app.Characters.AllowsExportAsync(CharacterFileKind.Card));
        Assert.True(await app.Characters.AllowsExportAsync(CharacterFileKind.Whole));
        Assert.Empty(questions);
        Assert.False(await app.Characters.AllowsExportAsync(CharacterFileKind.WithConversations));
        Assert.StartsWith("Export with conversations: The file will hold everything you and Bert said", Assert.Single(questions));

        var (whole, withConversations) = (Path.Combine(AppFolders.Data, "Bert.zip"), Path.Combine(AppFolders.Data, "Bert with conversations.zip"));
        await app.Characters.ExportAsync(whole, CharacterFileKind.Whole);
        await app.Characters.ExportAsync(withConversations, CharacterFileKind.WithConversations);
        await app.Characters.ImportAsync([whole]);
        Assert.Equal(("", "bert-2", ""), (app.Characters.Error, app.Characters.Selected!.Character.Id, app.Characters.ImportNote));
        Assert.Null(await history.FindAsync("bert-2"));

        await app.Characters.ImportAsync([withConversations]);
        Assert.Equal(("", "bert-3"), (app.Characters.Error, app.Characters.Selected!.Character.Id));
        Assert.Equal("Bert came with a conversation. Press Talk to go on where you stopped.", app.Characters.ImportNote);
        Assert.Equal("The key is under the flowerpot.", Assert.Single((await history.FindAsync("bert-3"))!.Messages).Text);
        Assert.Equal(["{{user}} likes tea."], await history.LoadMemoryAsync("bert-3"));
    });

    [Fact]
    public void Portrait_OpensLarge_WhenThereIsOne() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        Assert.False(app.Chat.OpenPortraitCommand.CanExecute(null));
        await app.Chat.PauseAsync();
        await new CharacterStore(AppFolders.Data).SavePortraitAsync("anna", PngEncoder.Encode(new byte[400 * 300 * 3], 400, 300));
        await app.StartChatAsync();

        await app.Chat.OpenPortraitCommand.ExecuteAsync(null);
        Assert.True(app.Chat.Viewer.IsOpen);
        Assert.Equal(400, ((System.Windows.Media.Imaging.BitmapSource)app.Chat.Viewer.Picture!).PixelWidth);
        app.Chat.Viewer.Close();
        Assert.False(app.Chat.Viewer.IsOpen);
    });

    [Fact]
    public void Pictures_AreShown_ForACharacterChosenInTheList() => TestApp.Run(async app =>
    {
        var store = new CharacterStore(AppFolders.Data);
        await store.SavePortraitAsync("bert", CreatePicture());
        await app.Characters.LoadAsync();
        Assert.Equal("anna", app.Characters.Selected!.Character.Id);

        app.Characters.Selected = app.Characters.Characters.Single(c => c.Character.Id == "bert");
        await TestApp.Until(() => app.Characters.Selected.HasGallery);
        Assert.True(Assert.Single(app.Characters.Selected.Gallery).IsPortrait);
    });

    [Fact]
    public void Pictures_OpenLarge_InTheEditor_WithSmallOnesToChooseFrom() => TestApp.Run(async app =>
    {
        // Newest first: 30, 20 and 10 pixels wide. The oldest is the portrait.
        var store = new CharacterStore(AppFolders.Data);
        await store.SavePortraitAsync("anna", CreateWide(10));
        await store.AddPictureAsync("anna", CreateWide(20));
        await store.AddPictureAsync("anna", CreateWide(30));
        await app.Characters.LoadAsync();
        var item = app.Characters.Selected!;
        await TestApp.Until(() => item.Gallery.Count == 3);

        // The one that was clicked, not the portrait. Looking at it changes nothing.
        var viewer = app.Characters.Viewer;
        await app.Characters.OpenPictureCommand.ExecuteAsync(item.Gallery[1]);
        Assert.Equal((true, 20, "2 of 3", true), (viewer.IsOpen, WidthOf(viewer), viewer.Caption, item.Gallery[2].IsPortrait));
        await TestApp.Until(() => viewer.Items.All(i => i.Thumbnail is not null));

        // A click on a small one, and past the end to the first.
        viewer.Selected = viewer.Items[2];
        await TestApp.Until(() => WidthOf(viewer) == 10);
        Assert.Equal("3 of 3 · portrait", viewer.Caption);
        Assert.False(viewer.UseAsPortraitCommand.CanExecute(null));
        await viewer.NextCommand.ExecuteAsync(null);
        Assert.Equal((30, "1 of 3"), (WidthOf(viewer), viewer.Caption));

        // The editor behind it shows the new portrait too.
        await viewer.UseAsPortraitCommand.ExecuteAsync(null);
        Assert.Equal(("1 of 3 · portrait", true, false), (viewer.Caption, item.Gallery[0].IsPortrait, item.Gallery[2].IsPortrait));

        // Without the portrait, the newest other one takes its place and is shown.
        await viewer.DeleteCommand.ExecuteAsync(null);
        Assert.Equal((true, 20, "1 of 2 · portrait", 2), (viewer.IsOpen, WidthOf(viewer), viewer.Caption, item.Gallery.Count));

        // Closing it while the next one is still being read does not bring it back.
        var next = viewer.NextCommand.ExecuteAsync(null);
        viewer.Close();
        await next;
        Assert.Equal((false, true, 0), (viewer.IsOpen, viewer.Picture is null, viewer.Items.Count));

        // Without one, it starts with the portrait. The last picture closes it.
        await app.Characters.OpenPictureCommand.ExecuteAsync(null);
        Assert.Equal("1 of 2 · portrait", viewer.Caption);
        await viewer.DeleteCommand.ExecuteAsync(null);
        Assert.Equal((true, false), (viewer.IsOpen, viewer.CanBrowse));
        await viewer.DeleteCommand.ExecuteAsync(null);
        Assert.Equal((false, false, true, ""), (viewer.IsOpen, item.HasGallery, item.Portrait is null, app.Characters.Error));

        static byte[] CreateWide(int width) => PngEncoder.Encode(new byte[width * 10 * 3], width, 10);
        static int WidthOf(PictureViewerViewModel viewer) => ((System.Windows.Media.Imaging.BitmapSource)viewer.Picture!).PixelWidth;
    });

    [Fact]
    public void PictureDeletedInTheViewer_LeavesTheChatToo() => TestApp.Run(async app =>
    {
        var store = new CharacterStore(AppFolders.Data);
        await store.SavePortraitAsync("anna", CreatePicture());
        await app.StartChatAsync();
        var path = Assert.Single(store.ListPictures("anna"));
        app.Chat.Messages.Add(new MessageViewModel(1000, isUser: false) { PicturePath = path });

        await app.Chat.OpenPictureCommand.ExecuteAsync(app.Chat.Messages[^1]);
        Assert.True(app.Chat.Viewer.IsOpen);
        await app.Chat.Viewer.DeleteCommand.ExecuteAsync(null);
        Assert.Equal((false, true, false), (app.Chat.Viewer.IsOpen, app.Chat.Portrait is null, app.Chat.Messages.Any(m => m.IsPicture)));
    });

    [Fact]
    public void Direction_IsGivenWithTheButton_ForOneMessage_AndHoldsInThisConversation() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        await app.SayAsync("Hello");
        var hint = app.Chat.InputHint;
        app.Chat.TellsNext = true;
        app.Chat.DirectsNext = true;
        Assert.Equal((false, "Direct Anna, for example: be more suspicious"), (app.Chat.TellsNext, app.Chat.InputHint));
        app.Chat.TellsNext = true;
        Assert.False(app.Chat.DirectsNext);

        // A message that is being changed stays what it was.
        app.Chat.EditCommand.Execute(app.Chat.Messages[0]);
        app.Chat.DirectsNext = true;
        Assert.Equal((false, "", true), (app.Chat.IsEditing, app.Chat.Input, app.Chat.DirectsNext));
        app.Engine.Json = """{"change":"Anna is very polite.","answer":"She will be polite."}""";
        Assert.Equal("She will be polite.", await app.SayAsync("be polite"));
        Assert.Equal((false, hint), (app.Chat.DirectsNext, app.Chat.InputHint));
        Assert.Equal(("Direction: be polite", true), (app.Chat.Messages[^2].Text, app.Chat.Messages[^2].IsAside));
        Assert.Equal("Anna is very polite.", Assert.Single(app.Chat.Directions).Text);
        await app.SayAsync("Tea?");
        Assert.Contains("- Anna is very polite.", app.Engine.Instructions);
        Assert.Empty((await new CharacterStore(AppFolders.Data).LoadAsync("anna"))!.Changes);

        // It is still there when the conversation is loaded again, but another character has nothing to do with it.
        await ConversationService.ChooseCharacterAsync("bert");
        await app.StartChatAsync();
        Assert.False(app.Chat.HasDirections);
        await ConversationService.ChooseCharacterAsync("anna");
        await app.StartChatAsync();
        await app.SayAsync("Me again");
        Assert.Equal("Anna is very polite.", Assert.Single(app.Chat.Directions).Text);
        Assert.Contains("- Anna is very polite.", app.Engine.Instructions);

        // Removed, or left behind with the conversation.
        await app.Chat.RemoveDirectionCommand.ExecuteAsync(app.Chat.Directions[0]);
        Assert.False(app.Chat.HasDirections);
        await app.SayAsync("And now?");
        Assert.DoesNotContain("polite", app.Engine.Instructions);
        await app.SayAsync("OOC be polite");
        Assert.True(app.Chat.HasDirections);
        app.Engine.Json = """{"change":"Anna whispers.","answer":"She will whisper."}""";
        await app.SayAsync("Direction: whisper");
        Assert.Equal(["Anna whispers.", "Anna is very polite."], app.Chat.Directions.Select(d => d.Text));
        app.Chat.DirectsNext = true;
        await app.Chat.StartOverCommand.ExecuteAsync(null);
        Assert.Equal((false, false), (app.Chat.HasDirections, app.Chat.DirectsNext));
        await app.SayAsync("Hello");
        Assert.DoesNotContain("polite", app.Engine.Instructions);
    });

    [Fact]
    public void Direction_KeptForGood_IsStoredWithTheCharacter_AndCanBeRemoved() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        await app.SayAsync("Hello");
        app.Engine.Json = """{"change":"Anna is very polite.","answer":"She will be polite."}""";
        Assert.Equal("She will be polite.", await app.SayAsync("Out of character: be polite"));
        Assert.True(app.Chat.Messages[^1].IsAside);
        await app.Chat.KeepDirectionCommand.ExecuteAsync(app.Chat.Directions[0]);
        Assert.Equal((false, ""), (app.Chat.HasDirections, app.Chat.Error));
        await app.SayAsync("Tea?");
        Assert.Single(app.Engine.Instructions.Split('\n'), l => l.Trim() == "- Anna is very polite.");

        // Nothing starts again because of it, and correcting the last words still finds them.
        var loop = app.Engine.Count("load chat chat");
        await app.StartChatAsync();
        Assert.Equal((loop, 6), (app.Engine.Count("load chat chat"), app.Chat.Messages.Count));
        app.Chat.TakeBackCommand.Execute(null);
        await TestApp.Until(() => app.Chat.Input == "Tea?");
        app.Chat.TakeBackCommand.Execute(null);
        await TestApp.Until(() => app.Chat.Input == "Hello");
        Assert.Empty(app.Chat.Messages);

        app.Characters.Wanted = "anna";
        await app.Characters.LoadAsync();
        var change = Assert.Single(app.Characters.Selected!.Changes);
        Assert.Equal("Anna is very polite.", change.Text);
        change.RemoveCommand.Execute(null);
        await app.Characters.WaitForStoringAsync();
        Assert.Empty((await new CharacterStore(AppFolders.Data).LoadAsync("anna"))!.Changes);
        await app.StartChatAsync();
        await app.SayAsync("And now?");
        Assert.DoesNotContain("polite", app.Engine.Instructions);
    });

    [Fact]
    public void Narration_IsStored_UsedInTheChat_AndShownInItalics() => TestApp.Run(async app =>
    {
        await app.Characters.LoadAsync();
        Assert.Equal(NarrationAmount.None, app.Characters.Selected!.Narration);
        app.Characters.Selected.Narration = NarrationAmount.Always;
        await app.Characters.WaitForStoringAsync();
        Assert.True((await new CharacterStore(AppFolders.Data).LoadAsync("anna"))!.Narrates);
        await app.StartChatAsync();
        await app.SayAsync("Hello");
        Assert.Contains("looks up from the book.*", app.Engine.Instructions);

        var message = new Controls.MessageText { Text = "*Looks" };
        message.Text = "*Looks up.* Hello.";
        Assert.Equal([("Looks up.", true), ("Hello.", false)], message.Children.Cast<System.Windows.Controls.TextBlock>()
            .Select(b => (string.Concat(b.Inlines.Cast<System.Windows.Documents.Run>().Select(r => r.Text)), b.Inlines.FirstInline.FontStyle == System.Windows.FontStyles.Italic)));
        Assert.Equal("Looks up. Hello.", System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(message).GetName());
    });

    [Fact]
    public void NewCharacters_TalkAsInSettings_AndCanBeChanged() => TestApp.Run(async app =>
    {
        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { Narration = NarrationAmount.Sometimes });
        await app.Characters.LoadAsync();
        Assert.Equal((NarrationAmount.None, NarrationAmount.Sometimes), (app.Characters.Selected!.Narration, app.Characters.Form.Narration));

        await app.Characters.NewAsync();
        var item = app.Characters.Selected!;
        Assert.Equal(("New character", NarrationAmount.Sometimes), (item.Name, item.Narration));

        item.Narration = NarrationAmount.Always;
        await app.Characters.WaitForStoringAsync();
        var stored = (await new CharacterStore(AppFolders.Data).LoadAsync(item.Character.Id))!;
        Assert.Equal((true, false), (stored.Narrates, stored.NarratesSometimes));

        // What was chosen for the next one survives a look at another screen.
        app.Characters.IsGenerating = true;
        app.Characters.Form.Narration = NarrationAmount.None;
        await app.Characters.LoadAsync();
        Assert.Equal(NarrationAmount.None, app.Characters.Form.Narration);

        app.Engine.Json = """{"name":"Lucia","gender":"female","persona":"{{char}} teaches.","scenario":"A school.","greeting":"Hola.","speech":"Slowly.","lore":["She has a cat.","She lives in Madrid."]}""";
        (app.Characters.Form.Description, app.Characters.Form.Narration) = ("a teacher", NarrationAmount.Always);
        await app.Characters.GenerateCommand.ExecuteAsync(null);
        Assert.Equal(("", "Lucia", NarrationAmount.Always), (app.Characters.Error, app.Characters.Selected!.Name, app.Characters.Selected.Narration));

        // It stays for another try, until the form is cleared.
        await app.Characters.LoadAsync();
        Assert.Equal((false, "a teacher", NarrationAmount.Always), (app.Characters.IsGenerating, app.Characters.Form.Description, app.Characters.Form.Narration));
        await app.Characters.ClearFormCommand.ExecuteAsync(null);
        Assert.Equal((false, "", NarrationAmount.Sometimes), (app.Characters.Form.IsFilled, app.Characters.Form.Description, app.Characters.Form.Narration));
        Assert.False(app.Characters.GenerateCommand.CanExecute(null));
    });

    [Fact]
    public void Form_StartsWithAFeeling_AndMakesRoomForTheCharacter() => TestApp.Run(async app =>
    {
        await app.Characters.LoadAsync();
        app.Engine.Json = """{"persona":"{{char}} teaches.","scenario":"A school.","greeting":"Hola.","speech":"Slowly.","lore":["She has a cat."]}""";
        var form = app.Characters.Form;
        app.Characters.IsGenerating = true;
        Assert.Equal((false, false, false), (app.Characters.IsEditing, app.Characters.CanExport, form.IsFilled));

        // Only the description is needed.
        (form.Name, form.Voice) = ("Lucia", NewVoiceOption.All[1]);
        Assert.Equal((true, false), (form.IsFilled, app.Characters.GenerateCommand.CanExecute(null)));
        (form.Description, form.RelationshipLevel) = ("a teacher", CharacterItemViewModel.RelationshipLevels.ToList().IndexOf("Distrustful"));
        await app.Characters.GenerateCommand.ExecuteAsync(null);

        var lucia = app.Characters.Selected!;
        Assert.Equal(("", "Lucia", true, true), (app.Characters.Error, lucia.Name, app.Characters.IsEditing, app.Characters.CanExport));
        Assert.Equal(new Relationship(-2, ""), await new ChatHistoryStore(AppFolders.Data).LoadRelationshipAsync(lucia.Character.Id));
        await TestApp.Until(() => lucia.RelationshipLevel == form.RelationshipLevel);

        // A new character, or one the chat asks for, is not hidden behind the form.
        app.Characters.IsGenerating = true;
        await app.Characters.NewAsync();
        Assert.True(app.Characters.IsEditing);
        (app.Characters.IsGenerating, app.Characters.Wanted) = (true, "anna");
        await app.Characters.LoadAsync();
        Assert.Equal((true, "anna", "a teacher"), (app.Characters.IsEditing, app.Characters.Selected!.Character.Id, form.Description));
    });

    [Fact]
    public void NarrationSwitchInTheChat_WorksFromTheNextReplyOn_WithoutANewStart() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        await app.SayAsync("Hello");
        Assert.DoesNotContain("looks up from the book.*", app.Engine.Instructions);
        var store = new CharacterStore(AppFolders.Data);

        app.Chat.Narrates = true;
        await TestApp.Until(() => app.Chat.Narrates && store.LoadAsync("anna").Result!.Narrates);
        await app.SayAsync("And now?");
        Assert.Contains("looks up from the book.*", app.Engine.Instructions);
        await app.StartChatAsync();
        Assert.Equal((1, 4), (app.Engine.Count("load voice voice1"), app.Chat.Messages.Count));

        // Someone else has a setting of their own.
        app.Chat.CharacterId = "bert";
        await TestApp.Until(() => app.Chat is { CharacterName: "Bert", IsReady: true });
        Assert.False(app.Chat.Narrates);
        Assert.True((await store.LoadAsync("anna"))!.Narrates);
    });

    [Fact]
    public void ScreenHistory_GoesBackAndForward_LikeABrowser()
    {
        var history = new Services.ScreenHistory();
        Assert.Null(history.GoBack());
        history.Visit(typeof(int));
        history.Visit(typeof(int));
        Assert.Null(history.GoBack());
        history.Visit(typeof(string));
        history.Visit(typeof(bool));

        // Opening the screen it went to must not count as a new visit.
        Assert.Equal(typeof(string), history.GoBack());
        history.Visit(typeof(string));
        Assert.Equal(typeof(int), history.GoBack());
        Assert.Null(history.GoBack());
        Assert.Equal(typeof(string), history.GoForward());

        history.Visit(typeof(char));
        Assert.Null(history.GoForward());
        Assert.Equal(typeof(string), history.GoBack());
        for (var i = 0; i < 200; i++)
        {
            history.Visit(i % 2 == 0 ? typeof(int) : typeof(bool));
        }

        var steps = 0;
        while (history.GoBack() is not null)
        {
            steps++;
        }

        Assert.Equal(49, steps);
    }

    [Fact]
    public void ForgetfulCharacter_IsStored_AndForgetsOnlyForItself() => TestApp.Run(async app =>
    {
        var store = new ChatHistoryStore(AppFolders.Data);
        await store.ChangeMemoryAsync("anna", null, "{{user}} likes tea.");
        await store.ChangeMemoryAsync("bert", null, "{{user}} likes tea.");
        await app.Characters.LoadAsync();
        var anna = app.Characters.Selected!;
        await TestApp.Until(() => anna.HasMemory);

        await app.Characters.ForgetUserCommand.ExecuteAsync(null);
        Assert.False(anna.HasMemory);
        Assert.Single(await store.LoadMemoryAsync("bert"));

        Assert.True(anna.RemembersUser);
        anna.RemembersUser = false;
        await app.Characters.WaitForStoringAsync();
        Assert.False((await new CharacterStore(AppFolders.Data).LoadAsync("anna"))!.RemembersUser);
    });

    [Fact]
    public void DeletingConversations_AsksFirst_AndEndsTheOpenOne() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        await app.SayAsync("ships");
        await app.Chat.StartOverCommand.ExecuteAsync(null);
        await app.SayAsync("rain");
        await app.Past.LoadAsync();

        app.Past.Confirm = (_, _) => Task.FromResult(false);
        await app.Past.Conversations[1].DeleteCommand.ExecuteAsync(null);
        Assert.Equal(2, app.Past.Conversations.Count);

        app.Past.Confirm = (_, _) => Task.FromResult(true);
        await app.Past.Conversations[1].DeleteCommand.ExecuteAsync(null);
        Assert.Equal(("rain", true), (Assert.Single(app.Past.Conversations).Title, app.Chat.IsReady));

        await app.Past.Conversations[0].DeleteCommand.ExecuteAsync(null);
        Assert.True(app.Past.IsEmpty);
        await app.StartChatAsync();
        Assert.Empty(app.Chat.Messages);
        Assert.Equal("You said again.", await app.SayAsync("again"));
    });

    [Fact]
    public void GoingBack_WhileTheChatLoads_EndsWithThatConversation() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        await app.SayAsync("ships");
        await app.Chat.StartOverCommand.ExecuteAsync(null);
        await app.Chat.PauseAsync();
        app.Engine.IsDead = true;
        app.Engine.ChatLoading = new TaskCompletionSource<bool>();
        var starting = app.Chat.StartAsync();
        await TestApp.Until(() => app.Engine.Count("load chat chat") == 2);

        await app.Past.LoadAsync();
        await app.Past.Conversations[0].OpenCommand.ExecuteAsync(null);
        var visiting = app.Chat.StartAsync();
        app.Engine.ChatLoading.SetResult(true);
        await Task.WhenAll(starting, visiting);

        Assert.Equal(["ships", "You said ships."], app.Chat.Messages.Select(m => m.Text));
        Assert.True(app.Chat.IsReady);
    });

    [Fact]
    public void LoadedChat_SaysOnOtherScreens_ThatItIsLive() => TestApp.Run(async app =>
    {
        // Nothing to say before it is loaded, also when the user leaves meanwhile.
        app.Chat.IsOnScreen = false;
        Assert.False(app.Chat.IsLiveElsewhere);
        await app.StartChatAsync();
        Assert.Equal((true, "Anna does not hear you on this screen."), (app.Chat.IsLiveElsewhere, app.Chat.LiveText));

        var changed = new List<string?>();
        app.Chat.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        app.Chat.IsOnScreen = true;
        Assert.False(app.Chat.IsLiveElsewhere);
        Assert.Contains(nameof(app.Chat.IsLiveElsewhere), changed);

        // The answer goes on behind the other screen, and nothing is loaded again for the way back.
        app.Engine.HoldsVoice = true;
        app.Chat.Input = "Hello";
        app.Chat.SendCommand.Execute(null);
        await TestApp.Until(() => !app.Engine.Spoken.IsEmpty);
        app.Chat.IsOnScreen = false;
        await TestApp.Until(() => app.Chat.LiveText is "Anna is thinking." or "Anna is speaking.");
        Assert.True(app.Chat.IsLiveElsewhere);
        app.Chat.Interrupt();
        app.Engine.HoldsVoice = false;
        await TestApp.Until(() => app.Chat.LiveText == "Anna does not hear you on this screen.");
        Assert.Contains(nameof(app.Chat.LiveText), changed);
        app.Chat.IsOnScreen = true;
        await app.Chat.StartAsync();
        Assert.Equal(1, app.Engine.Count("load chat chat"));

        // Something else needs its models: then it is not live any more.
        app.Chat.IsOnScreen = false;
        changed.Clear();
        await app.Chat.PauseAsync();
        Assert.False(app.Chat.IsLiveElsewhere);
        Assert.Contains(nameof(app.Chat.IsLiveElsewhere), changed);
    });

    /// <summary>A second chat model, and the editor with Anna in it while the chat with her goes on behind.</summary>
    private static async Task<CharacterItemViewModel> OpenEditorBesideTheChatAsync(TestApp app)
    {
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        await library.AddAsync(app.Files.WriteChatModel("better.gguf"));
        await app.StartChatAsync();
        app.Chat.IsOnScreen = false;
        await app.Characters.LoadAsync();
        await TestApp.Until(() => app.Characters.Voices.Count == 2);
        Assert.True(app.Chat.IsLiveElsewhere);
        return app.Characters.Characters.Single(c => c.Name == "Anna");
    }

    [Fact]
    public void AnotherChatModel_IsLoadedAtOnce_AndTheConversationGoesOn() => TestApp.Run(async app =>
    {
        var anna = await OpenEditorBesideTheChatAsync(app);
        await app.SayAsync("Hello");
        var before = app.Chat.Messages.Select(m => m.Text).ToList();

        app.Engine.ChatLoading = new TaskCompletionSource<bool>();
        anna.ChatModel = "better";
        await TestApp.Until(() => app.Engine.Count("load chat better") == 1);
        Assert.Equal((true, "Loading the new model…"), (app.Chat.IsLiveElsewhere, app.Chat.LiveText));
        app.Engine.ChatLoading.SetResult(true);
        await TestApp.Until(() => app.Chat is { IsReady: true, IsChangingModel: false });

        // Still on the other screen, with everything that was said.
        Assert.Equal((true, "Anna does not hear you on this screen."), (app.Chat.IsLiveElsewhere, app.Chat.LiveText));
        Assert.StartsWith("better ·", app.Chat.Details);
        Assert.Equal(before, app.Chat.Messages.Select(m => m.Text));

        // The way back loads nothing again.
        app.Chat.IsOnScreen = true;
        await app.Chat.StartAsync();
        Assert.Equal("You said And now?.", await app.SayAsync("And now?"));
        Assert.Equal((1, 1), (app.Engine.Count("load chat chat"), app.Engine.Count("load chat better")));
        Assert.Equal([.. before, "And now?", "You said And now?."], app.Chat.Messages.Select(m => m.Text));

        // And back to the one everybody uses.
        anna.ChatModel = "";
        await TestApp.Until(() => app.Engine.Count("load chat chat") == 2 && app.Chat.IsReady);
        Assert.StartsWith("chat ·", app.Chat.Details);
    });

    [Fact]
    public void AnotherChatModel_AnswersWhatTheOldOneWasStillThinkingAbout() => TestApp.Run(async app =>
    {
        var anna = await OpenEditorBesideTheChatAsync(app);
        app.Engine.Thinking = new TaskCompletionSource();
        app.Chat.Input = "Hello";
        app.Chat.SendCommand.Execute(null);
        await TestApp.Until(() => app.Chat.State == Core.Conversation.ConversationState.Thinking && app.Chat.Messages.Count > 0);

        anna.ChatModel = "better";
        await TestApp.Until(() => app.Engine.Count("load chat better") == 1);
        app.Engine.Thinking.SetResult();
        await TestApp.Until(() => app.Chat.Messages.Count == 2 && app.Chat.State == Core.Conversation.ConversationState.Idle && app.Chat.IsReady);

        Assert.Equal(["Hello", "You said Hello."], app.Chat.Messages.Select(m => m.Text));
    });

    [Fact]
    public void AnotherChatModel_OfSomeoneElse_LeavesTheConversationAlone() => TestApp.Run(async app =>
    {
        await OpenEditorBesideTheChatAsync(app);
        app.Characters.Characters.Single(c => c.Name == "Bert").ChatModel = "better";
        await app.Characters.WaitForStoringAsync();
        await Task.Delay(200);
        Assert.Equal((true, 0), (app.Chat.IsReady, app.Engine.Count("load chat better")));

        // Nor does it start a conversation that is not running.
        await app.Chat.PauseAsync();
        app.Characters.Characters.Single(c => c.Name == "Anna").ChatModel = "better";
        await app.Characters.WaitForStoringAsync();
        await Task.Delay(200);
        Assert.Equal((false, 0), (app.Chat.IsReady, app.Engine.Count("load chat better")));

        // The next visit does.
        await app.StartChatAsync();
        Assert.Equal(1, app.Engine.Count("load chat better"));
    });

    [Fact]
    public void ChatModelThatCannotBeLoaded_IsSaidInTheEditor_AndTheOldOneCanBeChosenAgain() => TestApp.Run(async app =>
    {
        var anna = await OpenEditorBesideTheChatAsync(app);
        await app.SayAsync("Hello");
        app.Engine.ChatLoading = new TaskCompletionSource<bool>();
        app.Engine.ChatLoading.SetException(new EngineException("It does not start."));
        anna.ChatModel = "better";
        await TestApp.Until(() => app.Characters.HasError);
        Assert.Contains("It does not start.", app.Characters.Error);
        Assert.False(app.Chat.IsLiveElsewhere);

        app.Engine.ChatLoading = null;
        anna.ChatModel = "";

        // The chat is ready a moment before the editor takes its message back.
        await TestApp.Until(() => app.Chat.IsReady && !app.Characters.HasError);
        Assert.Equal(("", 2), (app.Characters.Error, app.Chat.Messages.Count));
    });

    [Fact]
    public void AnotherVoiceModel_IsLoadedAtOnce_AndTheConversationGoesOn() => TestApp.Run(async app =>
    {
        var anna = await OpenEditorBesideTheChatAsync(app);
        await app.SayAsync("Hello");

        anna.VoiceModel = "voice2";
        await TestApp.Until(() => app.Chat.IsReady && app.Chat.Details.Contains("voice2", StringComparison.Ordinal));

        Assert.True(app.Chat.IsLiveElsewhere);
        Assert.Equal((2, 1), (app.Chat.Messages.Count, app.Engine.Count("load chat chat")));
    });

    [Fact]
    public void ModelForEveryone_IsLoadedAtOnce_AndTheConversationGoesOn() => TestApp.Run(async app =>
    {
        await OpenEditorBesideTheChatAsync(app);
        await app.SayAsync("Hello");
        await app.Models.LoadAsync();

        await app.Models.Models.Single(m => m.Title == "better").UseCommand.ExecuteAsync(null);
        Assert.Equal(("", true), (app.Models.Error, app.Chat.IsLiveElsewhere));
        Assert.StartsWith("better ·", app.Chat.Details);

        // The same in the profile that is in use, but not in another one.
        app.Models.ProfileItems.Single(p => p.IsActive).Chat = "chat";
        await TestApp.Until(() => app.Chat.IsReady && app.Chat.Details.StartsWith("chat ·", StringComparison.Ordinal));
        await app.Models.AddProfileCommand.ExecuteAsync(null);
        app.Models.ProfileItems.Single(p => !p.IsActive).Chat = "better";
        await app.Models.WaitForStoringAsync();
        await Task.Delay(200);
        Assert.StartsWith("chat ·", app.Chat.Details);
        Assert.Equal((2, 1, 2), (app.Engine.Count("load chat chat"), app.Engine.Count("load chat better"), app.Chat.Messages.Count));
    });

    [Fact]
    public void VoiceMadeAgain_FromTheSameWords_IsHeardInTheRunningConversation() => TestApp.Run(async app =>
    {
        app.Engine.DesignsVoices = true;
        await app.Characters.LoadAsync();
        await TestApp.Until(() => app.Characters.Voices.Count == 2);
        app.Characters.Selected!.VoiceDescription = "a calm old man";
        await app.Characters.CreateVoiceCommand.ExecuteAsync(null);
        await app.Characters.WaitForStoringAsync();
        Assert.Equal("", app.Characters.Error);
        await app.StartChatAsync();
        await app.SayAsync("Hello");
        Assert.Equal("own:anna", app.Engine.SpokeWith);
        var before = app.Engine.Count("add voice own:anna");

        await app.Characters.CreateVoiceCommand.ExecuteAsync(null);

        Assert.Equal(("", before + 1), (app.Characters.Error, app.Engine.Count("add voice own:anna")));
        Assert.True(app.Chat.IsReady);
    });

    [Fact]
    public void DeletedCharacter_StopsTalking_AndTheNextVisitIsWithSomebodyElse() => TestApp.Run(async app =>
    {
        var anna = await OpenEditorBesideTheChatAsync(app);
        app.Characters.Selected = app.Characters.Characters.Single(c => c.Name == "Bert");
        await app.Characters.DeleteCommand.ExecuteAsync(null);
        Assert.True(app.Chat.IsLiveElsewhere);

        await app.Characters.NewCommand.ExecuteAsync(null);
        app.Characters.Selected = anna;
        await app.Characters.DeleteCommand.ExecuteAsync(null);
        Assert.False(app.Chat.IsLiveElsewhere);

        app.Chat.IsOnScreen = true;
        await app.StartChatAsync();
        Assert.Equal("New character", app.Chat.CharacterName);
    });

    [Fact]
    public void DeletingACharacter_SaysWhatIsGoneForGood_AndLeavesNothing() => TestApp.Run(async app =>
    {
        var history = new ChatHistoryStore(AppFolders.Data);
        var questions = new List<string>();
        var allows = false;
        app.Characters.Confirm = (_, question) =>
        {
            questions.Add(question);
            return Task.FromResult(allows);
        };
        app.Characters.Wanted = "bert";
        await app.Characters.LoadAsync();
        await app.Characters.DeleteCommand.ExecuteAsync(null);
        Assert.Equal("Delete Bert? What Bert remembers about you is deleted for good. The texts, pictures and voice go to the recycle bin.", questions[^1]);

        await history.AddMessageAsync((await history.OpenAsync("bert")).Id, 0, new ChatMessage(ChatRole.User, "The key is under the flowerpot."));
        await app.Characters.DeleteCommand.ExecuteAsync(null);
        Assert.StartsWith("Delete Bert? Your conversation with Bert and what Bert remembers about you are deleted for good. To keep them, first export Bert with conversations.", questions[^1]);

        await history.AddMessageAsync((await history.StartNewAsync("bert")).Id, 0, new ChatMessage(ChatRole.User, "Good evening."));
        await history.ChangeMemoryAsync("bert", null, "{{user}} likes tea.");
        await history.SaveSceneAsync(new Scene { Id = "scene:1", CharacterIds = ["anna", "bert"] });
        await app.Characters.DeleteCommand.ExecuteAsync(null);
        Assert.StartsWith("Delete Bert? All 2 conversations with Bert", questions[^1]);
        Assert.EndsWith("What was said in scenes with others stays.", questions[^1]);

        // Until now the user did not want it.
        Assert.Equal(2, (await history.ListAsync("bert")).Count);
        Assert.Equal(["anna", "bert"], new CharacterStore(AppFolders.Data).ListIds());

        allows = true;
        var bert = app.Characters.Selected!;
        await app.Characters.DeleteCommand.ExecuteAsync(null);

        // A change that was on its way, for example from a box that loses the keyboard, comes too late.
        await app.Characters.ChangeMemoryAsync(bert, null, "{{user}} likes coffee.");
        await app.Characters.PinMemoryAsync(bert, "{{user}} is a baker.", isPinned: true);
        await app.Characters.ChangeRelationshipAsync(bert, new Relationship(2, ""));
        Assert.Equal("", app.Characters.Error);
        Assert.Equal(["anna"], new CharacterStore(AppFolders.Data).ListIds());
        Assert.Null(await history.FindAsync("bert"));
        Assert.Empty(await history.LoadMemoryAsync("bert"));
        Assert.Empty(await history.LoadPinnedAsync("bert"));
        Assert.True((await history.LoadRelationshipAsync("bert")).IsNone);
    });

    /// <summary>A picture takes minutes, and is kept once it is there. It must not bring the folder of a deleted character back.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeletedCharacter_GetsNoPictureThatWasStillBeingDrawn(bool isDone) => TestApp.Run(async app =>
    {
        app.Engine.Json = SceneJson;
        await app.StartChatAsync();
        await app.SayAsync("Hello");
        app.Chat.ComposePictureCommand.Execute(null);
        var drawing = app.Chat.DrawPictureCommand.ExecuteAsync(null);
        await TestApp.Until(() => app.Engine.Count("load art") == 1);
        app.Chat.IsOnScreen = false;
        app.Characters.Wanted = "anna";
        await app.Characters.LoadAsync();
        if (isDone)
        {
            // It is ready in the moment in which the user deletes the character.
            app.Characters.Confirm = (_, _) =>
            {
                app.Engine.Drawing.SetResult();
                return Task.FromResult(true);
            };
        }

        await app.Characters.DeleteCommand.ExecuteAsync(null);
        app.Engine.Drawing.TrySetResult();
        await drawing;

        Assert.Equal(("", "", false), (app.Characters.Error, app.Chat.PictureProblem, app.Chat.IsDrawing));
        Assert.False(Directory.Exists(new CharacterStore(AppFolders.Data).FolderOf("anna")));
        Assert.Null(await new ChatHistoryStore(AppFolders.Data).FindAsync("anna"));
    });

    /// <summary>Choosing a character is enough for a change: its voices are listed, and one of them becomes its own.</summary>
    [Fact]
    public void DeletedCharacter_IsNotBroughtBack_ByChangesStillOnTheirWay() => TestApp.Run(async app =>
    {
        await app.Characters.LoadAsync();
        var bert = app.Characters.Characters.Single(c => c.Name == "Bert");
        app.Characters.Selected = bert;
        for (var i = 0; i < 20; i++)
        {
            bert.Persona = $"Version {i}";
        }

        await app.Characters.DeleteCommand.ExecuteAsync(null);
        bert.Persona = "Too late";
        await app.Characters.WaitForStoringAsync();
        Assert.Equal("", app.Characters.Error);
        Assert.Equal(["anna"], new CharacterStore(AppFolders.Data).ListIds());
    });

    /// <summary>Everything else that is changed on another screen counts from the next visit on, without a word being lost.</summary>
    [Fact]
    public void OtherChanges_CountFromTheNextVisitOn() => TestApp.Run(async app =>
    {
        var anna = await OpenEditorBesideTheChatAsync(app);
        await app.SayAsync("Hello");
        await app.Models.LoadAsync();
        (string What, Func<Task> Change, Func<bool> IsUsed)[] changes =
        [
            ("description", () => Edit(() => anna.Persona = "Anna is a sailor."), () => app.Engine.Instructions.Contains("sailor", StringComparison.Ordinal)),
            ("facts", () => Edit(() => anna.Facts = "The harbour is closed."), () => app.Engine.Instructions.Contains("harbour is closed", StringComparison.Ordinal)),
            ("voice", () => Edit(() => anna.VoiceId = "w"), () => app.Engine.SpokeWith == "w"),
            ("name of the user", () => Store(s => s with { UserName = "Zed" }), () => app.Engine.Instructions.Contains("Zed", StringComparison.Ordinal)),
            ("about the user", () => Store(s => s with { AboutUser = "I am a nurse." }), () => app.Engine.Instructions.Contains("nurse", StringComparison.Ordinal)),
            ("context of the model", async () =>
            {
                app.Models.Models.Single(m => m.Title == "chat").ContextSize = 4096;
                await app.Models.WaitForStoringAsync();
            }, () => app.Engine.Count("load chat chat") == 2),
        ];
        foreach (var (what, change, isUsed) in changes)
        {
            app.Chat.IsOnScreen = false;
            await change();
            Assert.True(app.Chat.IsLiveElsewhere, what);
            app.Chat.IsOnScreen = true;
            await app.StartChatAsync();
            var messages = app.Chat.Messages.Count;
            await app.SayAsync("And now?");
            Assert.True(isUsed(), what);
            Assert.True(app.Chat.Messages.Count == messages + 2, what);
        }

        async Task Edit(Action change)
        {
            change();
            await app.Characters.WaitForStoringAsync();
        }

        static Task Store(Func<AppSettings, AppSettings> change) => AppSettings.UpdateAsync(AppFolders.Data, change);
    });

    [Fact]
    public void Scene_IsMade_Played_ChangedAndDeleted() => TestApp.Run(async app =>
    {
        await app.StartChatAsync();
        Assert.Equal((false, true, true, 0), (app.Chat.IsScene, app.Chat.CanMakeScene, app.Chat.CanDrawHere, app.Chat.Speakers.Count));
        await app.SayAsync("Hello");
        Assert.All(app.Chat.Messages, m => Assert.False(m.HasSpeaker));

        // Whoever the chat is with is there from the start; one is not enough.
        await app.Chat.NewSceneCommand.ExecuteAsync(null);
        Assert.Equal((true, false, "anna"), (app.Chat.IsEditingScene, app.Chat.SaveSceneCommand.CanExecute(null), app.Chat.SceneMembers.Single(m => m.IsThere).Id));
        app.Chat.SceneMembers.Single(m => m.Id == "bert").IsThere = true;
        app.Chat.SceneSetting = " A long train ride. ";
        await app.Chat.SaveSceneCommand.ExecuteAsync(null);
        Assert.Equal(("", "", true, false), (app.Chat.Error, app.Chat.SceneProblem, app.Chat.IsReady, app.Chat.IsEditingScene));
        Assert.Equal((true, false, "Anna, Bert"), (app.Chat.IsScene, app.Chat.CanDrawHere, app.Chat.CharacterName));
        Assert.Equal("They do not hear you on this screen.", app.Chat.LiveText);
        Assert.Equal(["Anna", "Bert"], app.Chat.Speakers.Select(s => s.Name));
        Assert.Equal(["Anna", "Bert", "Anna, Bert"], app.Chat.Characters.Select(c => c.Name));
        Assert.True(Scene.IsScene(app.Chat.CharacterId));
        Assert.Empty(app.Chat.Messages);

        // Everybody has a bubble and a voice of their own.
        app.Engine.Spoken.Clear();
        app.Engine.Reply = "Anna: Sit here.\nBert: Or there.";
        app.Chat.Input = "Is this seat taken?";
        app.Chat.SendCommand.Execute(null);
        await TestApp.Until(() => app.Chat.Messages.Count == 3 && app.Chat.State == Core.Conversation.ConversationState.Idle);
        Assert.Equal([null, "Anna", "Bert"], app.Chat.Messages.Select(m => m.Speaker?.Name));
        Assert.Equal(["Is this seat taken?", "Sit here.", "Or there."], app.Chat.Messages.Select(m => m.Text));
        Assert.Equal(["Sit here.", "Or there."], app.Engine.Spoken);
        Assert.Contains("A long train ride.", app.Engine.Instructions);
        Assert.Equal("w", app.Engine.SpokeWith);

        app.Engine.Reply = "Anna: He snores.\nBert: I do not.";
        app.Chat.GoOnCommand.Execute(null);
        await TestApp.Until(() => app.Chat.Messages.Count == 5 && app.Chat.State == Core.Conversation.ConversationState.Idle);

        // The narration switch belongs to the scene, and works without a new start.
        var loads = app.Engine.Count("load chat chat");
        app.Chat.Narrates = true;
        await TestApp.Until(() => new ChatHistoryStore(AppFolders.Data).LoadSceneAsync(app.Chat.CharacterId!).Result!.Narrates);
        app.Chat.GoOnCommand.Execute(null);
        await TestApp.Until(() => app.Engine.Instructions.Contains("narrator", StringComparison.Ordinal) && app.Chat.Messages.Count == 7 && app.Chat.State == Core.Conversation.ConversationState.Idle);
        Assert.False((await new CharacterStore(AppFolders.Data).LoadAsync("anna"))!.Narrates);

        // Changing it keeps what was said.
        await app.Chat.EditSceneCommand.ExecuteAsync(null);
        Assert.Equal((true, "Save", "A long train ride."), (app.Chat.IsKnownScene, app.Chat.SceneButton, app.Chat.SceneSetting));
        app.Chat.SceneName = "Night train";
        await app.Chat.SaveSceneCommand.ExecuteAsync(null);
        Assert.Equal(("Night train", 7, true), (app.Chat.CharacterName, app.Chat.Messages.Count, app.Chat.IsReady));
        Assert.Equal(loads, app.Engine.Count("load chat chat"));

        // Somebody else, and back again: the right people said the right things.
        app.Chat.CharacterId = "anna";
        await TestApp.Until(() => app.Chat is { IsReady: true, IsScene: false, CharacterName: "Anna", Messages.Count: 2 });
        app.Chat.CharacterId = app.Chat.Characters[^1].Id;
        await TestApp.Until(() => app.Chat is { IsReady: true, IsScene: true, Messages.Count: 7 });
        Assert.Equal([null, "Anna", "Bert", "Anna", "Bert", "Anna", "Bert"], app.Chat.Messages.Select(m => m.Speaker?.Name));
        await app.Past.LoadAsync();
        Assert.Equal(("Past conversations in this scene", "Is this seat taken?"), (app.Past.Title, Assert.Single(app.Past.Conversations).Title));

        // Nobody is asked for a name of their own when two would be called the same.
        var store = new CharacterStore(AppFolders.Data);
        await store.SaveAsync(new Character { Id = "anna-2", Name = "Anna" });
        await app.Chat.EditSceneCommand.ExecuteAsync(null);
        app.Chat.SceneMembers.Single(m => m.Id == "anna-2").IsThere = true;
        await app.Chat.SaveSceneCommand.ExecuteAsync(null);
        Assert.Contains("called Anna", app.Chat.SceneProblem);
        app.Chat.CancelScene();

        // Without Bert the scene says what is missing, and can be changed or deleted.
        store.Delete("bert");
        await app.Chat.StartAsync();
        Assert.Contains("Only Anna is left", app.Chat.Error);
        Assert.Equal((true, false), (app.Chat.NeedsScene, app.Chat.NeedsModels));
        await app.Chat.EditSceneCommand.ExecuteAsync(null);
        app.Chat.Confirm = (_, _) => Task.FromResult(true);
        await app.Chat.DeleteSceneCommand.ExecuteAsync(null);
        Assert.Equal(("Anna", false, "", 2), (app.Chat.CharacterName, app.Chat.IsScene, app.Chat.Error, app.Chat.Messages.Count));
        Assert.DoesNotContain(app.Chat.Characters, c => Scene.IsScene(c.Id));
    });

    [Fact]
    public void SecondVoiceOfTheSameEngine_IsUsedInTheChat() => TestApp.Run(async app =>
    {
        await app.Characters.LoadAsync();
        app.Characters.Selected!.VoiceModel = "voice2";
        await app.Characters.WaitForStoringAsync();

        await app.StartChatAsync();

        Assert.Equal("load voice voice2", app.Engine.Events.Last(e => e.StartsWith("load voice", StringComparison.Ordinal)));
    });

    [Fact]
    public void ChosenVoice_IsUsedForListeningAndInTheChat() => TestApp.Run(async app =>
    {
        await app.Characters.LoadAsync();
        await TestApp.Until(() => app.Characters.Voices.Count == 2);
        app.Characters.Selected!.VoiceId = "w";
        await app.Characters.WaitForStoringAsync();
        await app.Characters.PreviewCommand.ExecuteAsync(null);
        Assert.Equal(("", "w"), (app.Characters.Error, app.Engine.SpokeWith));

        await app.StartChatAsync();
        await app.SayAsync("Hello");
        Assert.Equal("w", app.Engine.SpokeWith);
    });

    [Fact]
    public void Editor_ReplacesAMissingVoice_WithOneOfTheSameGender() => TestApp.Run(async app =>
    {
        var store = new CharacterStore(AppFolders.Data);
        await app.Characters.LoadAsync();
        var character = app.Characters.Selected!.Character;
        await store.SaveAsync(character with { Voice = new CharacterVoice { Engine = "gone", VoiceId = "gone", Gender = VoiceGender.Female } }, CancellationToken.None);

        await app.Characters.LoadAsync();
        await TestApp.Until(() => app.Characters.Voices.Count == 2);
        await app.Characters.WaitForStoringAsync();

        Assert.Equal("w", app.Characters.Selected!.VoiceId);
    });

    [Fact]
    public void Models_ShowWhatIsUsed_AndTakeOver() => TestApp.Run(async app =>
    {
        await app.Models.LoadAsync();
        await app.Models.AddFilesAsync([app.Files.WriteChatModel("better.gguf")]);
        var better = app.Models.Models.Single(m => m.Title == "better");
        Assert.True(better.CanBeUsed);
        Assert.Equal(["art", "chat", "ears", "voice1"], app.Models.Models.Where(m => m.IsInUse).Select(m => m.Title).Order());

        await better.UseCommand.ExecuteAsync(null);

        Assert.True(better.IsInUse);
        await app.StartChatAsync();
        Assert.Equal(1, app.Engine.Count("load chat better"));
        Assert.Contains("load voice voice1", app.Engine.Events);
    });

    [Fact]
    public void ChatModels_AreMeasuredBesideSpeechAndVoice() => TestApp.Run(async app =>
    {
        await app.Models.LoadAsync();
        var (chat, ears, art) = (Model("chat"), Model("ears"), Model("art"));

        // The speech model is about 1 GB, and the voice does not use the graphics card here.
        Assert.Equal(ears.Fit!.GpuBytes, chat.OthersGpuBytes);
        Assert.True(chat.OthersGpuBytes > 100 << 20);
        Assert.Equal(art.UsableGpuBytes - chat.OthersGpuBytes, chat.UsableGpuBytes);
        Assert.Contains("to the speech recognition and voice in use", chat.FitDetails);
        Assert.DoesNotContain("speech recognition", ears.FitDetails + art.FitDetails);

        // Without a profile that needs them, the chat model has everything.
        await ears.RemoveCommand.ExecuteAsync(null);
        Assert.Equal(0, Model("chat").OthersGpuBytes);

        ModelItemViewModel Model(string title) => app.Models.Models.Single(m => m.Title == title);
    });

    [Fact]
    public void AdvancedSettings_AreStored_AndAnEmptyBoxLeavesItToTheEngine() => TestApp.Run(async app =>
    {
        await app.Models.LoadAsync();
        var chat = app.Models.Models.Single(m => m.Title == "chat");
        Assert.Equal((null, null, null, ""), (chat.MinP, chat.TopP, chat.TopK, chat.EngineArguments));

        (chat.MinP, chat.TopP, chat.TopK, chat.EngineArguments) = (0.05, 0.9, 40, " --batch-size 256 ");
        await app.Models.WaitForStoringAsync();
        var saved = await LoadAsync();
        Assert.Equal((0.05, 0.9, 40, "--batch-size 256"), (saved.Sampler!.MinP, saved.Sampler!.TopP, saved.Sampler!.TopK, saved.Settings.EngineArguments));

        (chat.MinP, chat.TopP, chat.TopK, chat.EngineArguments) = (null, null, null, " ");
        await app.Models.WaitForStoringAsync();
        saved = await LoadAsync();
        Assert.Equal((null, null, null, null), (saved.Sampler!.MinP, saved.Sampler!.TopP, saved.Sampler!.TopK, saved.Settings.EngineArguments));

        async Task<ModelEntry> LoadAsync() =>
            (await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync())).Entries.Single(e => e.Id == chat.Entry.Id);
    });

    [Fact]
    public void FilesOfAnImageModel_AreChosenOnItsCard_AndTheProblemGoesAway() => TestApp.Run(async app =>
    {
        app.Engine.ChecksImageFiles = true;
        await app.Models.LoadAsync();
        await app.Models.AddFilesAsync([app.Files.WriteGguf("part.gguf", new Dictionary<string, object>(), ("model.diffusion_model.input_blocks.0.0.weight", [4], 16))]);
        var part = app.Models.Models.Single(m => m.Title == "part");
        Assert.Contains("only a part of an image model", part.Problem);
        Assert.Equal((false, null), (part.CanBeUsed, part.Fit));
        Assert.StartsWith("part was added, but it does not work yet.", app.Models.AddedNote);

        // What it cannot do without is on the open card, not under Advanced.
        Assert.Equal((true, true, false, false), (part.IsOpen, part.NeedsFiles, part.HasOptionalFiles, part.HasProblemInHeader));
        Assert.Equal(part.ImageFiles, part.RequiredFiles);
        Assert.DoesNotContain("Advanced", part.Problem);

        var file = app.Files.PathOf("art.gguf");
        foreach (var companion in part.ImageFiles)
        {
            Assert.Equal("Not chosen", companion.Text);
            await companion.ChooseAsync(file);
        }

        Assert.Equal(("", true), (part.Problem, part.CanBeUsed));
        Assert.NotNull(part.Fit);
        Assert.Equal("part was added. Your characters still use art.", app.Models.AddedNote);
        Assert.Equal("art.gguf", part.ImageFiles[0].Text);

        await app.Models.LoadAsync();
        part = app.Models.Models.Single(m => m.Title == "part");
        Assert.All(part.ImageFiles, f => Assert.Equal(file, f.FilePath));
        Assert.False(part.IsOpen);
        await part.ImageFiles[0].ClearCommand.ExecuteAsync(null);
        Assert.Contains("needs", part.Problem);
        Assert.True(part.IsOpen);
        part.IsOpen = false;
        await part.ImageFiles[1].ClearCommand.ExecuteAsync(null);
        Assert.Equal((false, true), (part.IsOpen, part.HasProblemInHeader));
    });

    [Fact]
    public void AnImageModel_SaysWhatItDrawsAs_AndTheUserKnowsBetter() => TestApp.Run(async app =>
    {
        await app.Models.LoadAsync();
        await app.Models.AddFilesAsync([app.Files.WriteGguf("mix_Q4.gguf", new Dictionary<string, object>(),
            ("double_blocks.0.img_attn.qkv.weight", [4], 16), ("guidance_in.in_layer.weight", [4], 16))]);
        var mix = Find();
        Assert.Contains("FLUX.1 dev", mix.Details);
        Assert.Equal(("Auto: 20", "Auto: 3.5", "Auto: 1024"), (mix.AutomaticSteps, mix.AutomaticGuidance, mix.AutomaticSize));
        Assert.Contains("Euler", mix.SamplerHint);
        Assert.Contains("change nothing", mix.UnwantedHint);
        Assert.Equal((true, true, false, "Recognised: FLUX.1 dev"), (mix.HasVersions, mix.CanEdit, mix.ImageEdits, mix.Versions[0].Name));

        // Another version brings its own settings, and says itself whether it edits.
        mix.ImageVersion = "flux1-kontext";
        Assert.Contains("FLUX.1 Kontext", mix.Details);
        Assert.Equal(("Auto: 2.5", true), (mix.AutomaticGuidance, mix.ImageEdits));
        await app.Models.LoadAsync();
        mix = Find();
        Assert.Equal(("flux1-kontext", true), (mix.ImageVersion, mix.ImageEdits));

        // The user can say so too, and only what differs is written down.
        mix.ImageEdits = false;
        Assert.Equal(System.Text.Json.JsonValueKind.False, mix.Entry.Settings.EngineSettings!["edits"].ValueKind);
        mix.ImageEdits = true;
        Assert.False(mix.Entry.Settings.EngineSettings!.ContainsKey("edits"));
        mix.ImageVersion = "";
        Assert.Equal((false, null), (mix.ImageEdits, mix.Entry.Settings.EngineSettings));

        (mix.ImageSampler, mix.ImageSchedule, mix.ImageWords, mix.ImageUnwanted) = ("dpm++2m", "karras", " best quality ", "blurry");
        await app.Models.LoadAsync();
        mix = Find();
        Assert.Equal(new ImageSettings { Sampler = "dpm++2m", Schedule = "karras", Words = "best quality", Unwanted = "blurry" }, mix.Entry.Image);
        Assert.Equal(("dpm++2m", "best quality"), (mix.ImageSampler, mix.ImageWords));
        (mix.ImageSampler, mix.ImageSchedule, mix.ImageWords, mix.ImageUnwanted) = ("", "", "", "");
        Assert.Null(mix.Entry.Image);

        // A LoRA for another family is refused, and one for few steps changes what automatic means.
        await mix.AddAddOnAsync(WriteLora("sdxl.safetensors", "lora_unet_input_blocks_4_1_transformer_blocks_0_attn2_to_k.lora_down.weight", 2048));
        Assert.Contains("made for SDXL", mix.AddOnProblem);
        await mix.AddAddOnAsync(app.Files.PathOf("nowhere.safetensors"));
        Assert.True(mix.HasAddOnProblem);
        Assert.Empty(mix.AddOns);
        await mix.AddAddOnAsync(WriteLora("flux_turbo.safetensors", "lora_unet_single_blocks_0_linear2.lora_down.weight", 15360));
        Assert.Equal((false, "Auto: 8"), (mix.HasAddOnProblem, mix.AutomaticSteps));
        (mix.AddOns[0].Strength, mix.AddOns[0].Words) = (0.7, "ink");
        await app.Models.LoadAsync();
        mix = Find();
        Assert.Equal(("flux_turbo", 0.7, "ink"), (mix.AddOns[0].Name, mix.AddOns[0].Strength, mix.AddOns[0].Words));

        // Other changes keep it, and it can be taken away.
        mix.ImageSteps = 12;
        Assert.Single(mix.Entry.Settings.AddOns!);
        await mix.AddOns[0].RemoveCommand.ExecuteAsync(null);
        Assert.Equal((null, "Auto: 20"), (mix.Entry.Settings.AddOns, mix.AutomaticSteps));

        string WriteLora(string name, string tensor, int width) => app.Files.WriteSafetensors(name,
            "{\"" + tensor + "\":{\"dtype\":\"F16\",\"shape\":[4," + width + "],\"data_offsets\":[0,16]}}", 16);

        ModelItemViewModel Find() => app.Models.Models.Single(m => m.Title == "mix_Q4");
    });

    /// <summary>MOSS-Image draws from words, and changes pictures only with an add-on for it. It also needs a file that is no model.</summary>
    [Fact]
    public void AnImageModel_ThatEditsWithALora_SaysSoOnItsCard() => TestApp.Run(async app =>
    {
        app.Engine.ChecksImageFiles = true;
        await app.Models.LoadAsync();
        await app.Models.AddFilesAsync([app.Files.WriteGguf("moss.gguf", new Dictionary<string, object>(),
            ("video_embedder.weight", [4], 16), ("shared_block_modulation.weight", [4], 16))]);
        var moss = app.Models.Models.Single(m => m.Title == "moss");
        Assert.Contains("MOSS-Image", moss.Details);
        Assert.Equal(["VAE of FLUX.2", "Text encoder Qwen3.5 9B", "Word list of the text encoder (tokenizer.json)"], moss.RequiredFiles.Select(f => f.Name));
        Assert.Equal((true, false), (moss.CanEdit, moss.ImageEdits));

        // The card says that a sampler may spoil the pictures, before one is drawn.
        Assert.False(moss.HasRiskySampler);
        moss.ImageSampler = "dpm++2m_sde";
        Assert.True(moss.HasRiskySampler);
        Assert.Contains("made for Euler.", moss.RiskySamplerHint);
        moss.ImageSampler = "";
        Assert.False(moss.HasRiskySampler);

        await moss.AddAddOnAsync(app.Files.WriteSafetensors("moss-edit.safetensors", """{"layers.0.proj.ffn_down.lora_A":{"dtype":"F16","shape":[4,8],"data_offsets":[0,16]}}""", 16));
        Assert.Equal(("", true), (moss.AddOnProblem, moss.ImageEdits));
        moss.AddOns[0].Strength = 0;
        Assert.False(moss.ImageEdits);
        moss.AddOns[0].Strength = 1;

        // Somebody who switched it off is not overruled, and nothing is written down that is so anyway.
        moss.ImageEdits = false;
        Assert.True(moss.Entry.Settings.EngineSettings!.ContainsKey("edits"));
        moss.ImageEdits = true;
        Assert.False(moss.Entry.Settings.EngineSettings?.ContainsKey("edits") ?? false);
        await moss.AddOns[0].RemoveCommand.ExecuteAsync(null);
        Assert.False(moss.ImageEdits);

        // Switched on without one, the card says what that does to the pictures.
        Assert.False(moss.LacksEditAddOn);
        moss.ImageEdits = true;
        Assert.True(moss.LacksEditAddOn);
        await moss.AddAddOnAsync(app.Files.WriteSafetensors("any.safetensors", """{"layers.0.proj.ffn_down.lora_A":{"dtype":"F16","shape":[4,8],"data_offsets":[0,16]}}""", 16));
        Assert.False(moss.LacksEditAddOn);
    });

    [Fact]
    public void AddingAModel_SaysThatItIsNotUsedYet() => TestApp.Run(async app =>
    {
        await app.Models.LoadAsync();
        Assert.False(app.Models.HasAddedNote);
        await app.Models.AddFilesAsync([app.Files.WriteChatModel("better.gguf")]);
        var better = app.Models.Models.Single(m => m.Title == "better");
        Assert.True(better.IsJustAdded);
        Assert.Equal(("better was added. Your characters still use chat.", "Use this one"), (app.Models.AddedNote, app.Models.AddedButton));
        Assert.Equal("Takes the place of chat, and a running conversation goes on with it", better.UseHint);

        await app.Models.UseAddedAsync();

        Assert.True(better.IsInUse);
        Assert.Equal(("better was added, and your characters use it.", ""), (app.Models.AddedNote, app.Models.AddedButton));
        Assert.Equal("Takes the place of better in the profile Talk, and a running conversation goes on with it", app.Models.Models.Single(m => m.Title == "chat").UseHint);
        app.Models.CloseAddedNoteCommand.Execute(null);
        Assert.False(app.Models.HasAddedNote);

        await app.Models.AddFilesAsync([app.Files.WriteChatModel("third.gguf"), app.Files.WriteChatModel("fourth.gguf")]);
        Assert.StartsWith("2 models were added. Your characters do not use all", app.Models.AddedNote);
        Assert.Equal("", app.Models.AddedButton);
        await app.Models.Models.Single(m => m.Title == "third").RemoveCommand.ExecuteAsync(null);
        Assert.Equal("fourth was added. Your characters still use better.", app.Models.AddedNote);
        await app.Models.LoadAsync();
        Assert.False(app.Models.HasAddedNote);
    });

    [Fact]
    public void ChangedProfile_KeepsTheModelForRemembering() => TestApp.Run(async app =>
    {
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        await library.AddAsync(app.Files.WriteOnnx("memory.onnx", "words"), ModelRole.Embedding);
        await app.Models.LoadAsync();
        await app.Models.Models.Single(m => m.Title == "memory").UseCommand.ExecuteAsync(null);

        app.Models.ProfileItems.Single().Name = "Evening";
        await app.Models.WaitForStoringAsync();
        app.Models.ProfileItems.Single().Voice = "voice2";
        await app.Models.WaitForStoringAsync();

        var profile = (await Profiles.LoadAsync(AppFolders.Data)).Active!;
        Assert.Equal(("Evening", "art,chat,ears,memory,voice2"), (profile.Name, string.Join(',', profile.Models.Select(m => m.Id).Order())));
    });

    [Fact]
    public void NewProfile_StartsAsTheOneInUse() => TestApp.Run(async app =>
    {
        await app.Models.LoadAsync();
        await app.Models.Models.Single(m => m.Title == "voice2").UseCommand.ExecuteAsync(null);
        app.Models.ProfileItems.Single().ContextSize = 3000;
        await app.Models.WaitForStoringAsync();

        await app.Models.AddProfileCommand.ExecuteAsync(null);

        var (used, added) = (app.Models.ProfileItems[0], app.Models.ProfileItems[1]);
        Assert.Equal((true, false, "Profile 1"), (used.IsActive, added.IsActive, added.Name));
        Assert.Equal(("chat", "ears", "voice2", "art", 3000.0), (added.Chat, added.SpeechToText, added.Voice, added.Image, added.ContextSize));

        // One that does not work any more is not copied.
        File.Delete(app.Files.PathOf("voice2.onnx"));
        await app.Models.LoadAsync();
        await app.Models.AddProfileCommand.ExecuteAsync(null);
        Assert.Equal("voice1", app.Models.ProfileItems[2].Voice);
    });

    [Fact]
    public void MissingModel_IsWhatHasToBeSolvedFirst() => TestApp.Run(async app =>
    {
        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { ChoosesModels = false });
        Mode.Current.ChoosesModels = false;
        var library = Path.Combine(AppFolders.Data, "models.json");
        File.Move(library, library + ".away");
        await app.Chat.StartAsync();

        Assert.StartsWith("Setup is not finished", app.Chat.Error);
        Assert.Equal((true, true, "Finish setup"), (app.Chat.NeedsModels, app.Chat.IsModelMissing, app.Chat.SetupButton));
        Assert.Equal((ControlAppearance.Primary, ControlAppearance.Secondary), (app.Chat.ModelsButtonLook, app.Chat.TryAgainLook));

        // Other problems may be gone the next time.
        File.Move(library + ".away", library);
        app.Engine.ChatLoading = new();
        app.Engine.ChatLoading.SetException(new EngineException("The engine has stopped."));
        await app.Chat.StartAsync();
        Assert.Equal((true, false, "Check this PC"), (app.Chat.NeedsModels, app.Chat.IsModelMissing, app.Chat.SetupButton));
        Assert.Equal(ControlAppearance.Primary, app.Chat.TryAgainLook);
    });

    [Fact]
    public void Models_AreGroupedByType_AlsoAfterAddingAndRemoving() => TestApp.Run(async app =>
    {
        IEnumerable<string> Groups() => app.Models.ModelsByType.Groups.Cast<CollectionViewGroup>()
            .Select(g => $"{g.Name}: {string.Join(", ", g.Items.Cast<ModelItemViewModel>().Select(m => m.Title))}");
        Assert.Empty(app.Models.ModelsByType.Groups);
        await app.Models.LoadAsync();
        var before = Groups().ToList();
        Assert.Equal(before.OrderBy(g => Enum.Parse<ModelRole>(g.Split(':')[0])), before);
        Assert.Contains("Chat: chat", before);

        await app.Models.AddFilesAsync([app.Files.WriteChatModel("better.gguf")]);

        Assert.Equal("Chat: chat, better", Groups().First());
        Assert.Equal(before.Count, Groups().Count());

        await app.Models.Models.Single(m => m.Title == "better").RemoveCommand.ExecuteAsync(null);
        Assert.Equal(before, Groups());
    });

    [Fact]
    public void MovedModelFile_IsFoundAgain_WithItsSettings() => TestApp.Run(async app =>
    {
        await app.Models.LoadAsync();
        app.Models.Models.Single(m => m.Title == "chat").ContextSize = 2048;
        await app.Models.WaitForStoringAsync();
        File.Move(app.Files.PathOf("chat.gguf"), app.Files.PathOf("elsewhere.gguf"));
        await app.Models.LoadAsync();
        var lost = app.Models.Models.Single(m => m.Entry.Id == "chat");
        Assert.True(lost.IsLost);

        await lost.RelocateAsync(app.Files.PathOf("ears.bin"));
        Assert.Contains("cannot be used", app.Models.Error);
        app.Models.Error = "";
        await lost.RelocateAsync(app.Files.PathOf("elsewhere.gguf"));

        var found = app.Models.Models.Single(m => m.Entry.Id == "chat");
        Assert.Equal(("elsewhere", 2048, false), (found.Title, found.Entry.Settings.ContextSize, found.HasProblem));
    });

    [Fact]
    public void SeveralUnclearFiles_AreAllAskedAbout() => TestApp.Run(async app =>
    {
        await app.Models.LoadAsync();
        await app.Models.AddFilesAsync([app.Files.WriteOnnx("one.onnx", "x"), app.Files.WriteOnnx("two.onnx", "x")]);

        Assert.Contains("one.onnx", app.Models.FileQuestion.Text);
        Assert.Contains(app.Models.FileQuestion.Choices, c => c.Name.StartsWith("Voice", StringComparison.Ordinal));
        await app.Models.FileQuestion.ChooseCommand.ExecuteAsync(null);
        Assert.Contains("two.onnx", app.Models.FileQuestion.Text);
        await app.Models.FileQuestion.ChooseCommand.ExecuteAsync(app.Models.FileQuestion.Choices.Single(c => c.Backend.Role == ModelRole.Tts));

        Assert.False(app.Models.FileQuestion.IsOpen);
        Assert.Contains(app.Models.Models, m => m.Title == "two");
        Assert.DoesNotContain(app.Models.Models, m => m.Title == "one");
    });

    [Fact]
    public void FarTooLongDescription_IsNamedAsTheProblem() => TestApp.Run(async app =>
    {
        var store = new CharacterStore(AppFolders.Data);
        await store.SaveAsync((await store.LoadAsync("anna"))! with { Persona = new string('x', 40_000) });

        await app.Chat.StartAsync();

        Assert.Contains("Anna is too long", app.Chat.Error);
        Assert.True(app.Chat.NeedsCharacters);
    });

    [Fact]
    public void FirstStart_ChecksChoosesDownloads_AndPartsCanBeRemovedAgain() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var setup = new FirstRunViewModel(app.Services, () => new ModelDownloader(server)) { IsOnScreen = true };
        Assert.True(await setup.IsNeededAsync());

        await setup.OpenAsync();
        Assert.Equal(("Step 1 of 3", 5), (setup.StepText, setup.Checks.Count));
        setup.ContinueCommand.Execute(null);
        setup.SpokenLanguage = "en";
        setup.ChoosesModels = true;
        Assert.True(setup.IsChoosing && setup.CanDownload);
        var part = Assert.Single(setup.Parts);
        Assert.Equal((true, false), (part.CanAdd, part.IsChosen));
        part.IsChosen = true;
        await setup.LoadAsync();
        Assert.True(setup.Parts[0].IsChosen);

        await setup.DownloadCommand.ExecuteAsync(null);

        Assert.Equal("", setup.Error);
        Assert.Equal(SetupStep.Done, setup.Step);
        Assert.Equal(["chat", "stt", "tts", "extra", "Thing"], setup.Items.Select(i => i.Name));
        Assert.All(setup.Items, i => Assert.True(i.IsDone));
        Assert.True(File.Exists(Path.Combine(AppFolders.Tools, "thing", "thing.exe")));
        var finished = false;
        setup.Finished += () => finished = true;
        setup.FinishCommand.Execute(null);
        Assert.True(finished);
        Assert.False(await setup.IsNeededAsync());
        await app.StartChatAsync();

        // The Settings screen knows it, and takes it out again with the voice that came with it.
        var question = "";
        var parts = new PartsViewModel(app.Services, app.Chat, setup, () => new ModelDownloader(server))
        {
            Confirm = (_, q) =>
            {
                question = q;
                return Task.FromResult(true);
            },
        };
        await parts.LoadAsync();
        Assert.True(Assert.Single(parts.Items).IsInstalled);
        await parts.RemoveCommand.ExecuteAsync(parts.Items[0]);
        Assert.Equal("", parts.Error);
        Assert.Equal("Remove \"Thing\"? This deletes the folder tools\\thing, extra-voice.onnx, extra-words.bin and extra-notes.json. You can add it again at any time, with a new download.", question);
        Assert.False(File.Exists(Path.Combine(AppFolders.Models, "extra-words.bin")) || File.Exists(Path.Combine(AppFolders.Models, "extra-notes.json")));
        Assert.True(File.Exists(Path.Combine(AppFolders.Models, "new-voice.onnx")));
        Assert.True(parts.Items[0].CanAdd);
        Assert.False(File.Exists(Path.Combine(AppFolders.Models, "extra-voice.onnx")) || Directory.Exists(Path.Combine(AppFolders.Tools, "thing")));
        await parts.AddCommand.ExecuteAsync(parts.Items[0]);
        Assert.True(parts.Items[0].IsInstalled);
    });

    [Fact]
    public void ChatModel_IsAddedFromTheList_OfferedForUse_AndRemovedOnlyWhenNobodyUsesIt() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var more = await File.ReadAllBytesAsync(app.Files.WriteChatModel("more-chat.gguf", layers: 5));
        var catalog = Path.Combine(AppFolders.Starter, "starter-models.json");
        var content = JsonNode.Parse(await File.ReadAllTextAsync(catalog))!;
        content["models"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "more", ["role"] = "chat", ["name"] = "More", ["plain"] = "Another one", ["isUntried"] = true, ["url"] = server.Add("more-chat.gguf", more).ToString(), ["sizeBytes"] = more.Length, ["sha256"] = Hash(more),
        });
        await File.WriteAllTextAsync(catalog, content.ToJsonString());
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        await library.AddAsync(app.Files.PathOf("chat.gguf"));
        await app.Models.LoadAsync();
        var (question, added) = ("", new List<StarterModel>());
        var parts = new PartsViewModel(app.Services, app.Chat, new FirstRunViewModel(app.Services), () => new ModelDownloader(server))
        {
            Confirm = (title, q) =>
            {
                question = $"{title}: {q}";
                return Task.FromResult(true);
            },
        };
        parts.ModelAdded += added.Add;
        await parts.LoadAsync();
        Assert.Equal("Thing", Assert.Single(parts.Items).Name);
        PartItemViewModel More() => parts.MoreModels.Single(m => m.Name == "More");
        Assert.Equal([("chat", "Conversation"), ("More", ""), ("stt", "Understanding what you say")], parts.MoreModels.Select(m => (m.Name, m.Heading)));
        Assert.Equal([("tts", "Voices for one language"), ("extra", "")], parts.MoreVoices.Select(m => (m.Name, m.Heading)));
        Assert.True(More().CanAdd);
        Assert.StartsWith("Another one. ", More().Description);
        Assert.EndsWith(" Not tried with Sarunio yet.", More().Description);

        await parts.AddCommand.ExecuteAsync(More());

        Assert.Equal(("", "More", true), (parts.Error, Assert.Single(added).Name, More().IsInstalled));
        await app.Models.ShowDownloadedAsync(added[0]);
        Assert.Contains("was added. Your characters still use", app.Models.AddedNote);
        await app.Models.UseAddedAsync();
        Assert.Contains("your characters use it", app.Models.AddedNote);

        await parts.RemoveCommand.ExecuteAsync(More());
        Assert.Matches("^More is used by the profile .+ Choose another model there first.$", parts.Error);
        Assert.Equal(("", true), (question, More().IsInstalled));

        await app.Models.UseForConversationAsync(app.Models.Models.First(m => m.IsChat && !m.IsInUse));
        await parts.RemoveCommand.ExecuteAsync(More());
        Assert.Equal(("", "Remove model: Remove \"More\"? This deletes more-chat.gguf. You can add it again at any time, with a new download."), (parts.Error, question));
        Assert.Equal((true, false), (More().CanAdd, File.Exists(Path.Combine(AppFolders.Models, "more-chat.gguf"))));
    });

    /// <summary>Only who has accepted the terms sees them. One that is here can be removed all the same.</summary>
    [Fact]
    public void UncensoredModels_AreInTheList_OnlyWithTheTermsOrWhenHere() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var catalog = Path.Combine(AppFolders.Starter, "starter-models.json");
        var content = JsonNode.Parse(await File.ReadAllTextAsync(catalog))!;
        foreach (var name in new[] { "one-abliterated", "two-abliterated" })
        {
            var file = await File.ReadAllBytesAsync(app.Files.WriteChatModel($"{name}.gguf", layers: name.Length + (name[0] == 'o' ? 1 : 2)));
            content["models"]!.AsArray().Add(new JsonObject
            {
                ["id"] = name, ["role"] = "chat", ["name"] = name, ["plain"] = "Another one", ["url"] = server.Add($"{name}.gguf", file).ToString(), ["sizeBytes"] = file.Length, ["sha256"] = Hash(file),
            });
        }

        await File.WriteAllTextAsync(catalog, content.ToJsonString());
        await app.Models.LoadAsync();
        var parts = new PartsViewModel(app.Services, app.Chat, new FirstRunViewModel(app.Services), () => new ModelDownloader(server)) { Confirm = (_, _) => Task.FromResult(true) };
        Task AcceptAsync(int version) => AppSettings.UpdateAsync(AppFolders.Data, s => s with { AcceptedTerms = version });
        IEnumerable<string> Shown() => parts.MoreModels.Select(m => m.Name);

        await parts.LoadAsync();
        Assert.Equal(["chat", "stt"], Shown());
        Assert.DoesNotContain(parts.MoreModels, m => m.Heading.Contains("ncensored"));

        await AcceptAsync(UsageTerms.Version);
        await parts.LoadAsync();
        Assert.Equal(["chat", "one-abliterated", "two-abliterated", "stt"], Shown().Order(Comparer<string>.Create((a, b) => Rank(a) - Rank(b))));
        Assert.Contains(parts.MoreModels, m => m.Heading == "Uncensored conversation, only for adults");
        await parts.AddCommand.ExecuteAsync(parts.MoreModels.Single(m => m.Name == "one-abliterated"));
        Assert.Equal("", parts.Error);

        await AcceptAsync(0);
        await parts.LoadAsync();
        Assert.Equal(["chat", "one-abliterated", "stt"], Shown());
        await parts.RemoveCommand.ExecuteAsync(parts.MoreModels.Single(m => m.Name == "one-abliterated"));
        Assert.Equal(("", false), (parts.Error, File.Exists(Path.Combine(AppFolders.Models, "one-abliterated.gguf"))));

        static int Rank(string name) => name[0] switch { 'c' => 0, 'o' => 1, 't' => 2, _ => 3 };
    });

    /// <summary>A voice brings the program that runs it, and whoever removes that hears what stops working.</summary>
    [Fact]
    public void Voice_IsAddedFromTheList_WithTheEngineItNeeds() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var catalog = Path.Combine(AppFolders.Starter, "starter-models.json");
        var content = JsonNode.Parse(await File.ReadAllTextAsync(catalog))!;
        content["parts"]![0]!.AsObject().Remove("models");
        content["models"]!.AsArray().Single(m => (string?)m!["id"] == "extra")!["engine"] = "thing";
        await File.WriteAllTextAsync(catalog, content.ToJsonString());
        var (question, added) = ("", new List<StarterModel>());
        var parts = new PartsViewModel(app.Services, app.Chat, new FirstRunViewModel(app.Services), () => new ModelDownloader(server))
        {
            Confirm = (_, q) =>
            {
                question = q;
                return Task.FromResult(true);
            },
        };
        parts.ModelAdded += added.Add;
        await parts.LoadAsync();
        PartItemViewModel Extra() => parts.MoreVoices.Single(m => m.Name == "extra");
        Assert.Equal("thing", Assert.Single(Extra().MissingParts).Id);
        Assert.True(Extra().CanAdd);

        await parts.AddCommand.ExecuteAsync(Extra());

        Assert.Equal(("", true, true), (parts.Error, Extra().IsInstalled, parts.Items[0].IsInstalled));
        var voice = Assert.Single(added);
        Assert.Equal("extra", voice.Name);
        Assert.True(File.Exists(Path.Combine(AppFolders.Tools, "thing", "thing.exe")));

        await parts.RemoveCommand.ExecuteAsync(parts.Items[0]);

        Assert.Equal("Remove \"Thing\"? This deletes the folder tools\\thing. extra needs it, and will not work without it. You can add it again at any time, with a new download.", question);
        Assert.Equal((true, 0), (Extra().CanAdd, Extra().MissingModels.Count));
        Assert.EndsWith("You have a model for it already, so only the engine is downloaded.", Extra().Description);
        added.Clear();
        await parts.AddCommand.ExecuteAsync(Extra());
        Assert.True(Extra().IsInstalled);
        Assert.Empty(added);

        // Taken out of the library, but its file and its engine are still there: nothing is downloaded, so no size is shown.
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        await library.RemoveAsync(library.Entries.Single(e => Path.GetFileName(e.Source.Path) == voice.FileName).Id);
        await parts.LoadAsync();
        Assert.Equal((true, "Add", "Add extra"), (Extra().CanAdd, Extra().AddText, Extra().AddName));
    });

    [Fact]
    public void Setup_SaysHowToDrawFaces_WhenItBroughtWhatDrawsThem() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var art = await File.ReadAllBytesAsync(app.Files.PathOf("art.gguf"));
        var catalog = Path.Combine(AppFolders.Starter, "starter-models.json");
        var content = JsonNode.Parse(await File.ReadAllTextAsync(catalog))!;
        content["parts"]![0]!["models"]!.AsArray().Add("art");
        content["models"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "art", ["role"] = "image", ["name"] = "art", ["url"] = server.Add("new-art.gguf", art).ToString(), ["sizeBytes"] = art.Length, ["sha256"] = Hash(art),
        });
        await File.WriteAllTextAsync(catalog, content.ToJsonString());
        await new CharacterStore(AppFolders.Data).SavePortraitAsync("anna", CreatePicture());
        var setup = new FirstRunViewModel(app.Services, () => new ModelDownloader(server)) { IsOnScreen = true };
        await setup.OpenAsync();
        setup.ChoosesModels = true;
        setup.ContinueCommand.Execute(null);
        Assert.Single(setup.Parts).IsChosen = true;

        await setup.DownloadCommand.ExecuteAsync(null);

        Assert.Equal(("", SetupStep.Done), (setup.Error, setup.Step));
        Assert.Contains(Directory.GetFiles(AppFolders.Models), f => f.EndsWith("new-art.gguf", StringComparison.Ordinal));
        Assert.Equal("To give Bert a face, open Characters and press Draw portrait.", setup.FaceHint);
    });

    [Fact]
    public void Setup_NamesTheFilesThatAreThere_AndPromisesNothingAboutAMixedSet() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        ModelFingerprint Print(string file) => new(file, new FileInfo(app.Files.PathOf(file)).Length);
        await VerifiedSets.RecordAsync(AppFolders.Starter,
            new() { Name = "Only", Chat = Print("new-chat.gguf"), SpeechToText = Print("new-ears.bin"), Voice = Print("new-voice.onnx"), VerifiedOn = "2026-01-01", Gpu = "Card" });
        var setup = new FirstRunViewModel(app.Services, () => new ModelDownloader(server)) { IsOnScreen = true };
        await setup.OpenAsync();
        Assert.False(setup.HasOwn);
        Assert.Contains(setup.Sets, s => s.Verification == "Verified together on Card.");

        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        await library.AddAsync(app.Files.PathOf("chat.gguf"));
        await setup.OpenAsync();

        Assert.StartsWith("Already there, so not downloaded. The files stay where they are and are not copied.\n", setup.Own);
        Assert.Contains("chat.gguf (", setup.Own);
        Assert.All(setup.Sets, s => Assert.False(s.HasVerification));
    });

    [Fact]
    public void Part_SaysThatOnlyTheEngineIsDownloaded_WhenItsModelIsThere() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var parts = new PartsViewModel(app.Services, app.Chat, new FirstRunViewModel(app.Services), () => new ModelDownloader(server));
        await parts.LoadAsync();
        Assert.Equal("Because.", parts.Items[0].Use);

        await parts.AddCommand.ExecuteAsync(parts.Items[0]);
        Assert.Equal((true, "Because."), (parts.Items[0].IsInstalled, parts.Items[0].Use));
        Directory.Delete(Path.Combine(AppFolders.Root, "tools", "thing"), recursive: true);
        await parts.LoadAsync();

        Assert.Equal((false, "Because. You have a model for it already, so only the engine is downloaded."), (parts.Items[0].IsInstalled, parts.Items[0].Use));
    });

    /// <summary>Settings leaves voices that are not here to the tab "More voices", but not a program that a model here waits for.</summary>
    [Fact]
    public void PartWithVoices_IsLeftToMoreVoices_UnlessItIsHereOrNeeded() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var parts = new PartsViewModel(app.Services, app.Chat, new FirstRunViewModel(app.Services), () => new ModelDownloader(server));
        await parts.LoadAsync();
        Assert.Equal((true, true), (parts.Items[0].CanAdd, parts.Items[0].IsUnderMoreVoices));
        Assert.All(parts.MoreVoices, v => Assert.False(v.IsUnderMoreVoices));

        await parts.AddCommand.ExecuteAsync(parts.Items[0]);
        Assert.Equal((true, false), (parts.Items[0].IsInstalled, parts.Items[0].IsUnderMoreVoices));

        // The voice is still here, but the program of the part is gone, and without it the voice cannot run.
        Directory.Delete(Path.Combine(AppFolders.Tools, "thing"), recursive: true);
        await parts.LoadAsync();
        Assert.True(parts.Items[0].IsUnderMoreVoices);
        app.Engine.MissingVoicePart = "Thing";
        await parts.LoadAsync();
        Assert.Equal((true, false), (parts.Items[0].CanAdd, parts.Items[0].IsUnderMoreVoices));
    });

    [Fact]
    public void GraphicsCard_ThatIsGone_IsStillShown_SoTheChoiceCanBeTakenBack() => TestApp.Run(async app =>
    {
        var settings = new SettingsViewModel(app.Services, _ => app.Microphone);
        await settings.LoadAsync();
        Assert.Equal(("", false), (settings.GraphicsCard, settings.ShowsGraphicsCards));

        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { GraphicsCard = "Sold card" });
        settings = new SettingsViewModel(app.Services, _ => app.Microphone);
        await settings.LoadAsync();
        Assert.Equal(("Sold card", true, "Sold card (not found)"), (settings.GraphicsCard, settings.ShowsGraphicsCards, settings.GraphicsCards[^1].Name));

        settings.GraphicsCard = "";
        await settings.WaitForStoringAsync();
        Assert.Null((await AppSettings.LoadAsync(AppFolders.Data)).GraphicsCard);
    });

    /// <summary>As after an installer: whoever uses the PC may not change the folder of the program.</summary>
    [Fact]
    public void Installed_EverythingWorksWithAProgramFolderThatIsOnlyRead() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var (program, own) = (Directory.CreateDirectory(app.Files.PathOf("program")).FullName, app.Files.PathOf(@"user\Sarunio"));
        Directory.Move(AppFolders.Starter, Path.Combine(program, "starter"));
        AppFolders.UseRoot(own, program);
        using var protection = new WriteProtection(program);
        Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(Path.Combine(program, "probe"), ""));
        Assert.False(Directory.Exists(own));

        var setup = new FirstRunViewModel(app.Services, () => new ModelDownloader(server)) { IsOnScreen = true };
        Assert.True(await setup.IsNeededAsync());
        await setup.OpenAsync();
        Assert.Equal(CheckLevel.Good, setup.Checks.Single(c => c.Title == "Folder of the app").Level);
        setup.ContinueCommand.Execute(null);
        setup.SpokenLanguage = "lv";
        Assert.Equal(Path.Combine(own, "models"), setup.Folder.Location);
        await setup.Folder.ChooseAsync(program);
        Assert.Contains("The program itself", setup.Folder.Error);

        await setup.DownloadCommand.ExecuteAsync(null);

        Assert.Equal(("", SetupStep.Done), (setup.Error, setup.Step));
        Assert.StartsWith($"This was added to {own}. ", setup.DoneText);
        Assert.False(setup.HasFaceHint);
        Assert.True(File.Exists(Path.Combine(own, "tools", "thing", "thing.exe")) && File.Exists(Path.Combine(own, "models", "new-chat.gguf")));
        Assert.False(Directory.Exists(AppFolders.Downloads));
        await new CharacterStore(AppFolders.Data).SaveAsync(new Character { Id = "anna", Name = "Anna" });
        await app.StartChatAsync();
        Assert.StartsWith("You said", await app.SayAsync("Hello"));

        var parts = new PartsViewModel(app.Services, app.Chat, setup, () => new ModelDownloader(server));
        await parts.LoadAsync();
        await parts.RemoveCommand.ExecuteAsync(parts.Items[0]);
        Assert.Equal(("", false), (parts.Error, Directory.Exists(Path.Combine(own, "tools", "thing"))));
        await parts.AddCommand.ExecuteAsync(parts.Items[0]);
        Assert.Equal(("", true), (parts.Error, parts.Items[0].IsInstalled));

        // Everything can be found again after a new start, and the program is as it was.
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        Assert.All(library.Entries, e => Assert.StartsWith(own, e.Source.Path));
        Assert.Equal([Path.Combine(program, "starter"), Path.Combine(program, "starter", "starter-models.json")], Directory.GetFileSystemEntries(program, "*", SearchOption.AllDirectories));
    });

    [Fact]
    public void StartingAgain_WakesTheFirst_AndCountsWhileItCloses() => TestApp.Run(async _ =>
    {
        var woken = 0;
        var first = new SingleInstance();
        first.WhenWoken(() => Interlocked.Increment(ref woken));
        StartAnother();
        await TestApp.Until(() => Volatile.Read(ref woken) == 1);

        // Its window is gone, so nobody would see that it was woken.
        first.StartClosing();
        StartAnother();
        Assert.True(first.End());
        Assert.Equal(1, woken);

        // Waking it before it was closed is no reason to start it again.
        first = new SingleInstance();
        Assert.True(first.IsFirst);
        first.WhenWoken(() => Interlocked.Increment(ref woken));
        StartAnother();
        await TestApp.Until(() => Volatile.Read(ref woken) == 2);
        first.StartClosing();
        Assert.False(first.End());

        static void StartAnother()
        {
            using var other = new SingleInstance();
            Assert.False(other.IsFirst);
            other.WakeFirst();
        }
    });

    /// <summary>The uninstaller would otherwise delete the program, and perhaps the data, while they are in use.</summary>
    [Fact]
    public void OnlyTheInstalledApp_HoldsUpTheInstaller_WhileItRuns() => TestApp.Run(app =>
    {
        Assert.SkipWhen(IsHeldUp(), "An installed Sarunio is running on this PC.");
        using (var fromZip = new SingleInstance())
        {
            Assert.True(fromZip.IsFirst);
            Assert.False(IsHeldUp());
        }

        AppFolders.UseRoot(app.Files.PathOf(@"user\Sarunio"), app.Files.PathOf("program"));
        using (new SingleInstance())
        {
            Assert.True(IsHeldUp());
        }

        Assert.False(IsHeldUp());
        Assert.Contains($"\nAppMutex={SingleInstance.InstalledName}\n", File.ReadAllText(PathOfInstallerScript()).ReplaceLineEndings("\n"));
        return Task.CompletedTask;

        static bool IsHeldUp()
        {
            var isHeld = Mutex.TryOpenExisting(SingleInstance.InstalledName, out var mutex);
            mutex?.Dispose();
            return isHeld;
        }

        static string PathOfInstallerScript([CallerFilePath] string thisFile = "") =>
            Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "scripts", "installer.iss");
    });

    [Fact]
    public void RemovingAPart_NamesEveryFile_AndKeepsWhatIsSharedOrNotItsOwn() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var (question, isSure) = ("", false);
        var parts = new PartsViewModel(app.Services, app.Chat, new FirstRunViewModel(app.Services), () => new ModelDownloader(server))
        {
            Confirm = (_, q) =>
            {
                question = q;
                return Task.FromResult(isSure);
            },
        };
        string[] files = [.. new[] { "extra-voice.onnx", "extra-words.bin", "extra-notes.json" }.Select(n => Path.Combine(AppFolders.Models, n))];
        await parts.LoadAsync();
        await parts.AddCommand.ExecuteAsync(parts.Items[0]);
        Assert.Equal(("", true), (parts.Error, parts.Items[0].IsInstalled));

        // Another model uses one of the files, and the user has replaced another one.
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        var mine = await library.AddAsync(app.Files.WriteOnnx("mine.onnx", "tokens", "style", "speed"), ModelRole.Tts);
        await library.UpdateAsync(mine with { Settings = mine.Settings with { EngineSettings = new() { ["words"] = System.Text.Json.JsonSerializer.SerializeToElement(files[1]) } } });
        await File.WriteAllTextAsync(files[2], "mine");

        // Asked and answered with no, so nothing happens.
        await parts.RemoveCommand.ExecuteAsync(parts.Items[0]);
        Assert.Equal("Remove \"Thing\"? This deletes the folder tools\\thing and extra-voice.onnx. extra-words.bin stays, because another model uses it. "
            + "Sarunio only deletes files it knows it has downloaded itself. extra-notes.json is not on its list, because you put it there or an earlier version downloaded it, so it stays in the models folder. "
            + "You can add it again at any time, with a new download.", question);
        Assert.All(files, f => Assert.True(File.Exists(f)));
        Assert.True(parts.Items[0].IsInstalled);

        isSure = true;
        await parts.RemoveCommand.ExecuteAsync(parts.Items[0]);
        Assert.Equal("", parts.Error);
        Assert.Equal([false, true, true], files.Select(File.Exists));
        Assert.True(parts.Items[0].CanAdd);
    });

    /// <summary>A copy of the app from before there was a list of downloads.</summary>
    [Fact]
    public void RemovingAPart_DeletesNoModel_WhenNobodyKnowsWhoDownloadedIt() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var question = "";
        var parts = new PartsViewModel(app.Services, app.Chat, new FirstRunViewModel(app.Services), () => new ModelDownloader(server))
        {
            Confirm = (_, q) =>
            {
                question = q;
                return Task.FromResult(true);
            },
        };
        await parts.LoadAsync();
        await parts.AddCommand.ExecuteAsync(parts.Items[0]);
        File.Delete(Path.Combine(AppFolders.Data, "downloaded.json"));
        var before = Directory.GetFiles(AppFolders.Models);
        Assert.Equal(3, before.Length);

        await parts.RemoveCommand.ExecuteAsync(parts.Items[0]);

        Assert.Equal("", parts.Error);
        Assert.Contains("extra-voice.onnx, extra-words.bin and extra-notes.json are not on its list", question);
        Assert.Contains("so they stay in the models folder", question);
        Assert.Equal(before, Directory.GetFiles(AppFolders.Models));
        Assert.True(parts.Items[0].CanAdd);
        Assert.False(Directory.Exists(Path.Combine(AppFolders.Tools, "thing")));
    });

    [Fact]
    public void DeletingUnfinishedDownloads_LeavesFilesOfOtherProgramsAlone() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        string Leave(string folder, string name, int bytes)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, name), new byte[bytes]);
            return Path.Combine(folder, name);
        }

        string[] foreign = [Leave(AppFolders.Models, "holiday.mp4.part", 5 << 20), Leave(AppFolders.Downloads, "mine.zip", 10)];
        var setup = new FirstRunViewModel(app.Services, () => new ModelDownloader(server)) { IsOnScreen = true };
        await setup.OpenAsync();
        Assert.False(setup.HasUnfinished);

        string[] own = [Leave(AppFolders.Models, "new-chat.gguf.part", 3 << 20), Leave(AppFolders.Models, "new-chat.gguf.part.done", 1), Leave(AppFolders.Downloads, "thing.zip.part", 1 << 20)];
        await setup.LoadAsync();
        Assert.StartsWith("4 MB", setup.Unfinished);

        await setup.DeleteUnfinishedCommand.ExecuteAsync(null);

        Assert.Equal(("", false), (setup.Error, setup.HasUnfinished));
        Assert.DoesNotContain(own, File.Exists);
        Assert.All(foreign, f => Assert.True(File.Exists(f)));
    });

    [Fact]
    public void ModelsFolder_CanBeChosenBeforeTheFirstDownload_AndChangedLater() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var (first, second) = (Directory.CreateDirectory(app.Files.PathOf("large drive")).FullName, Directory.CreateDirectory(app.Files.PathOf("other drive")).FullName);
        Directory.CreateDirectory(AppFolders.Models);
        await File.WriteAllBytesAsync(Path.Combine(AppFolders.Models, "new-chat.gguf.part"), new byte[3 << 20]);
        var setup = new FirstRunViewModel(app.Services, () => new ModelDownloader(server)) { IsOnScreen = true };
        await setup.OpenAsync();
        setup.ContinueCommand.Execute(null);
        setup.SpokenLanguage = "lv";
        Assert.Equal((AppFolders.Models, false, false), (setup.Folder.Location, setup.Folder.IsChosen, setup.Folder.IsMissing));
        Assert.Contains("free on drive", setup.Folder.Note);
        Assert.Contains("goes on from there", setup.Unfinished);

        // One the app cannot use changes nothing.
        await setup.Folder.ChooseAsync(AppFolders.Data);
        Assert.Contains("own files", setup.Folder.Error);
        Assert.Equal((AppFolders.Models, true), (setup.Folder.Location, setup.CanDownload));

        await setup.Folder.ChooseAsync(first);
        Assert.Equal((first, true, false, "lv"), (setup.Folder.Location, setup.Folder.IsChosen, setup.Folder.HasError, setup.SpokenLanguage));
        Assert.Equal($"3 MB of a stopped download are left in {AppFolders.Models}, where it does not go on any more.", setup.Unfinished);
        await setup.DeleteUnfinishedCommand.ExecuteAsync(null);
        Assert.Empty(Directory.GetFiles(AppFolders.Models));
        Assert.StartsWith("This needs", setup.Total);
        Assert.Contains("on drive", setup.Total);

        await setup.DownloadCommand.ExecuteAsync(null);
        Assert.Equal(("", SetupStep.Done), (setup.Error, setup.Step));
        Assert.Contains(first, setup.DoneText);
        string[] all = ["extra-notes.json", "extra-voice.onnx", "extra-words.bin", "new-chat.gguf", "new-ears.bin"];
        Assert.Equal(all, Directory.GetFiles(first).Select(Path.GetFileName).Order());
        Assert.Empty(Directory.GetFiles(AppFolders.Models));
        Assert.False(await setup.IsNeededAsync());

        // Changed on the Settings screen. What is there keeps working, and its part can still be removed.
        var parts = new PartsViewModel(app.Services, app.Chat, setup, () => new ModelDownloader(server));
        await parts.LoadAsync();
        Assert.Equal(first, parts.Folder.Location);
        await parts.Folder.ChooseAsync(second);
        Assert.Equal((second, true), (parts.Folder.Location, parts.Items[0].IsInstalled));
        await app.StartChatAsync();
        Assert.Contains("load chat new-chat", app.Engine.Events);
        await parts.RemoveCommand.ExecuteAsync(parts.Items[0]);
        Assert.Equal("", parts.Error);
        Assert.Equal(["new-chat.gguf", "new-ears.bin"], Directory.GetFiles(first).Select(Path.GetFileName).Order());

        // Added again, it goes to the new folder.
        await parts.AddCommand.ExecuteAsync(parts.Items[0]);
        Assert.Equal(("", true), (parts.Error, parts.Items[0].IsInstalled));
        Assert.Equal(all[..3], Directory.GetFiles(second).Select(Path.GetFileName).Order());
        await parts.Folder.UseDefaultCommand.ExecuteAsync(null);
        Assert.Equal((AppFolders.Models, false), (parts.Folder.Location, parts.Folder.IsChosen));
    });

    [Fact]
    public void ModelsFolderThatIsAway_IsOneSentence_AndNothingChangesUntilItIsBack() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var drive = Directory.CreateDirectory(app.Files.PathOf("drive")).FullName;
        var setup = new FirstRunViewModel(app.Services, () => new ModelDownloader(server)) { IsOnScreen = true };
        await setup.OpenAsync();
        setup.SpokenLanguage = "en";
        await setup.Folder.ChooseAsync(drive);
        await setup.DownloadCommand.ExecuteAsync(null);
        Assert.Equal(("", SetupStep.Done), (setup.Error, setup.Step));
        Assert.False(await setup.IsNeededAsync());
        var parts = new PartsViewModel(app.Services, app.Chat, setup, () => new ModelDownloader(server));
        await parts.LoadAsync();
        string[] stored = [.. new[] { "settings.json", "models.json", "profiles.json", "downloaded.json" }.Select(f => Path.Combine(AppFolders.Data, f))];
        var before = stored.Select(File.ReadAllText).ToList();

        Directory.Move(drive, drive + "-away");
        var sentence = $"The folder for models, {drive}, cannot be found, so connect its drive or choose another folder.";
        var again = new FirstRunViewModel(app.Services, () => new ModelDownloader(server)) { IsOnScreen = true };
        Assert.True(await again.IsNeededAsync());
        await again.OpenAsync();
        Assert.Equal((SetupStep.Choose, sentence, sentence), (again.Step, again.Intro, again.Folder.Note));
        Assert.Equal((true, false, false, "", ""), (again.Folder.IsMissing, again.HasLost, again.CanDownload, again.Total, again.Error));
        Assert.Contains(again.Checks, c => c.Detail == sentence);
        await parts.AddCommand.ExecuteAsync(parts.Items[0]);
        Assert.Equal((sentence, true), (parts.Error, parts.Folder.IsMissing));
        Assert.False(Directory.Exists(drive) || Directory.Exists(AppFolders.Models));
        Assert.Equal(before, stored.Select(File.ReadAllText));

        // Talking goes on with the user's own models, and the chat says it until it is closed.
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        await library.AddAsync(app.Files.PathOf("chat.gguf"));
        await library.AddAsync(app.Files.PathOf("ears.bin"));
        await library.AddAsync(app.Files.PathOf("voice1.onnx"), ModelRole.Tts);
        var profile = await File.ReadAllTextAsync(stored[2]);
        await app.StartChatAsync();
        Assert.Equal((sentence, "Open Setup"), (app.Chat.News?.Text, app.Chat.NewsButton));
        app.Chat.CloseNewsCommand.Execute(null);
        await app.StartChatAsync();
        Assert.False(app.Chat.HasNews);
        Assert.Equal(profile, await File.ReadAllTextAsync(stored[2]));

        // Back again: found with one click, and in use at the next visit to the chat.
        Directory.Move(drive + "-away", drive);
        await again.Folder.CheckAgainCommand.ExecuteAsync(null);
        Assert.Equal((false, false), (again.Folder.IsMissing, again.NeedsModels));
        Assert.DoesNotContain(sentence, again.Intro);
        await app.StartChatAsync();
        Assert.Contains("load chat new-chat", app.Engine.Events);

        // The next time it is news again, and it goes by itself when it is solved.
        Directory.Move(drive, drive + "-away");
        await app.StartChatAsync();
        Assert.True(app.Chat.HasNews);
        Directory.Move(drive + "-away", drive);
        await app.StartChatAsync();
        Assert.False(app.Chat.HasNews);
    });

    private static readonly string[] Downloaded = ["extra-notes.json", "extra-voice.onnx", "extra-words.bin", "new-chat.gguf", "new-ears.bin"];

    private static IEnumerable<string?> NamesIn(string folder) => Directory.GetFiles(folder).Select(Path.GetFileName).Order();

    /// <summary>Everything was downloaded to the folder of the app, and then the user has chosen another one on the Settings screen.</summary>
    private static async Task<(FirstRunViewModel Setup, PartsViewModel Parts, string Folder)> ChooseFolderAfterDownloadAsync(TestApp app, FileServer server)
    {
        var setup = new FirstRunViewModel(app.Services, () => new ModelDownloader(server)) { IsOnScreen = true, PauseChat = app.Chat.PauseAsync };
        await setup.OpenAsync();
        setup.SpokenLanguage = "lv";
        await setup.DownloadCommand.ExecuteAsync(null);
        Assert.Equal(("", SetupStep.Done), (setup.Error, setup.Step));
        var parts = new PartsViewModel(app.Services, app.Chat, setup, () => new ModelDownloader(server)) { Confirm = (_, _) => Task.FromResult(true) };
        await parts.LoadAsync();
        Assert.Same(setup.Folder, parts.Folder);
        Assert.Equal((false, ""), (parts.Folder.CanMove, parts.Folder.Elsewhere));

        var folder = Directory.CreateDirectory(app.Files.PathOf("large drive")).FullName;
        await parts.Folder.ChooseAsync(folder);
        Assert.True(parts.Folder.CanMove);
        Assert.StartsWith("3 models (", parts.Folder.Elsewhere);
        Assert.EndsWith($") are still in {AppFolders.Models}.", parts.Folder.Elsewhere);
        Assert.Equal(Downloaded, NamesIn(AppFolders.Models));
        return (setup, parts, folder);
    }

    [Fact]
    public void MovingModels_BringsThemToTheChosenFolder_AndEveryScreenGoesOn() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var (_, parts, folder) = await ChooseFolderAfterDownloadAsync(app, server);
        await app.StartChatAsync();
        await app.Models.LoadAsync();

        await parts.Folder.MoveCommand.ExecuteAsync(null);
        Assert.False(app.Chat.IsReady);

        Assert.Equal(("", "", false, false), (parts.Folder.Error, parts.Folder.Elsewhere, parts.Folder.CanMove, parts.Folder.IsMoving));
        Assert.Equal(Downloaded, NamesIn(folder));
        Assert.Empty(NamesIn(AppFolders.Models));
        Assert.True(parts.Items[0].IsInstalled);
        await app.StartChatAsync();
        Assert.Equal(2, app.Engine.Count("load chat new-chat"));

        // This screen was open all the time, so it still has the old places.
        var chat = app.Models.Models.First(m => m.Entry.Role == ModelRole.Chat);
        Assert.StartsWith(AppFolders.Models, chat.Entry.Source.Path);
        await app.Models.TestAsync(chat, CancellationToken.None);
        Assert.Equal((false, true), (chat.TestFailed, chat.TestResult.StartsWith("It works", StringComparison.Ordinal)));
        await app.Models.StoreAsync(chat);
        await app.Models.WaitForStoringAsync();
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        Assert.All(library.Entries, e => Assert.StartsWith(folder, e.Source.Path));

        // The app still knows that it has downloaded them.
        await parts.RemoveCommand.ExecuteAsync(parts.Items[0]);
        Assert.Equal("", parts.Error);
        Assert.Equal(Downloaded[3..], NamesIn(folder));
    });

    [Fact]
    public void MovingModels_WaitsItsTurn_KeepsDownloadsAway_AndStopsAtOnce() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var (setup, parts, _) = await ChooseFolderAfterDownloadAsync(app, server);
        var folder = parts.Folder;
        using (await app.Services.UseModelsAsync("the portrait is drawn"))
        {
            var moving = folder.MoveCommand.ExecuteAsync(null);
            Assert.Equal((true, false, false, "Waiting until the portrait is drawn…"), (folder.IsMoving, folder.IsIdle, folder.CanMove, folder.ProgressText));
            await parts.RemoveCommand.ExecuteAsync(parts.Items[0]);
            Assert.Equal((ModelsFolderViewModel.WaitForMove, false), (parts.Error, parts.IsBusy));
            await setup.DownloadCommand.ExecuteAsync(null);
            Assert.Equal((ModelsFolderViewModel.WaitForMove, false), (setup.Error, setup.IsDownloading));
            await folder.ChooseAsync(null);
            Assert.Equal((ModelsFolderViewModel.WaitForMove, true), (folder.Error, folder.IsChosen));

            folder.StopCommand.Execute(null);
            await moving;
            Assert.Equal((false, true, ""), (folder.IsMoving, folder.CanMove, folder.Error));

            // The app is closed in the middle of it.
            moving = folder.MoveCommand.ExecuteAsync(null);
            await folder.StopAsync();
            await moving;
            Assert.False(folder.IsMoving);
            Assert.Equal(Downloaded, NamesIn(AppFolders.Models));
        }

        // And the other way round: nothing moves while something is removed.
        var answer = new TaskCompletionSource<bool>();
        parts.Confirm = (_, _) => answer.Task;
        var removing = parts.RemoveCommand.ExecuteAsync(parts.Items[0]);
        await folder.MoveCommand.ExecuteAsync(null);
        Assert.StartsWith("Something is being downloaded or removed", folder.Error);
        answer.SetResult(false);
        await removing;
        Assert.Equal(Downloaded, NamesIn(AppFolders.Models));
    });

    [Fact]
    public void ChatOpenedWhileModelsMove_StartsOnceWithTheNewPlaces() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var (_, parts, folder) = await ChooseFolderAfterDownloadAsync(app, server);
        Task moving, starting;
        using (await app.Services.UseModelsAsync("the portrait is drawn"))
        {
            moving = parts.Folder.MoveCommand.ExecuteAsync(null);
            starting = app.Chat.StartAsync();
            await TestApp.Until(() => app.Chat.Status.StartsWith("Waiting until", StringComparison.Ordinal));
        }

        await moving;
        await starting;
        Assert.Equal(Downloaded, NamesIn(folder));

        // It has what it needs, so the next visit does not begin again.
        var restarts = 0;
        app.Chat.PropertyChanged += (_, e) => restarts += e.PropertyName == nameof(ChatViewModel.IsReady) ? 1 : 0;
        await app.StartChatAsync();
        Assert.Equal(0, restarts);
        Assert.Equal(1, app.Engine.Count("load chat new-chat"));
        Assert.Equal("You said Hello.", await app.SayAsync("Hello"));
    });

    [Fact]
    public void WhatCannotBeMoved_IsExplained_AndCleanedUpAtTheNextStart() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var (_, parts, folder) = await ChooseFolderAfterDownloadAsync(app, server);
        var old = Path.Combine(AppFolders.Models, "new-chat.gguf");
        await File.WriteAllTextAsync(Path.Combine(folder, "new-ears.bin"), "a recording");
        using (new FileStream(old, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await parts.Folder.MoveCommand.ExecuteAsync(null);
        }

        Assert.Contains("another file called new-ears.bin, so that model stays", parts.Folder.Error);
        Assert.Contains($"still uses {old}", parts.Folder.Error);
        Assert.StartsWith("1 model (", parts.Folder.Elsewhere);
        Assert.EndsWith($") is still in {AppFolders.Models}.", parts.Folder.Elsewhere);
        Assert.Equal(["new-chat.gguf", "new-ears.bin"], NamesIn(AppFolders.Models));
        Assert.Equal("a recording", await File.ReadAllTextAsync(Path.Combine(folder, "new-ears.bin")));

        await new ModelsFolderViewModel(app.Services, () => Task.CompletedTask).FinishMoveAsync();
        Assert.Equal(["new-ears.bin"], NamesIn(AppFolders.Models));
        Assert.False(File.Exists(Path.Combine(AppFolders.Data, "moving.json")));
        await app.StartChatAsync();
    });

    [Fact]
    public void Questions_BringAVoiceForTheLanguage_WithoutNamingAModel() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var setup = new FirstRunViewModel(app.Services, () => new ModelDownloader(server)) { IsOnScreen = true };
        await setup.OpenAsync();
        setup.ContinueCommand.Execute(null);

        Assert.True(setup.IsGuided && !setup.CanAddFiles);
        setup.SpokenLanguage = "en";
        Assert.Equal(("Voice", "Speaks English."), (setup.Plan[2].Title, setup.Plan[2].Text));
        setup.SpokenLanguage = "de";
        Assert.Contains("no voice for German", setup.VoiceProblem);
        setup.SpokenLanguage = "lv";
        Assert.False(setup.HasVoiceProblem);
        Assert.Equal(["Conversation", "Hearing", "Voice"], setup.Plan.Select(p => p.Title));
        Assert.Equal(["chat", "stt", "extra", "Thing"], setup.Sources.Select(p => p.Name));
        Assert.Equal((false, false, true), (setup.Pictures.CanChoose, setup.Pictures.IsWanted, setup.Pictures.HasNote));

        // Copied into the folder by hand, so only the rest is downloaded.
        Directory.CreateDirectory(AppFolders.Models);
        File.Copy(app.Files.PathOf("new-chat.gguf"), Path.Combine(AppFolders.Models, "new-chat.gguf"));
        await setup.LoadAsync();
        Assert.Equal("Already on this PC", setup.Plan[0].Size);
        Assert.StartsWith("Download ", setup.DownloadText);

        await setup.DownloadCommand.ExecuteAsync(null);

        Assert.Equal(("", SetupStep.Done), (setup.Error, setup.Step));
        Assert.Equal(["Conversation", "Hearing", "Voice"], setup.Items.Select(i => i.Name));
        Assert.All(setup.Items, i => Assert.True(i.IsDone));
        Assert.True(File.Exists(Path.Combine(AppFolders.Tools, "thing", "thing.exe")));
        Assert.True(File.Exists(Path.Combine(AppFolders.Models, "extra-voice.onnx")));
        Assert.False(File.Exists(Path.Combine(AppFolders.Models, "new-voice.onnx")));
        Assert.Equal("lv", (await AppSettings.LoadAsync(AppFolders.Data)).Language);

        await setup.OpenAsync();
        Assert.Empty(setup.Plan);
        Assert.False(setup.CanDownload);
    });

    [Fact]
    public void LostVoice_IsReplaced_AndSaidOnceInTheChat() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var setup = new FirstRunViewModel(app.Services, () => new ModelDownloader(server)) { IsOnScreen = true };
        await setup.OpenAsync();
        setup.ContinueCommand.Execute(null);
        setup.SpokenLanguage = "en";
        await setup.DownloadCommand.ExecuteAsync(null);
        Assert.Equal(["new-chat", "new-ears", "new-voice"], await UsedAsync());
        await app.StartChatAsync();
        Assert.False(app.Chat.HasNews);
        await app.Chat.PauseAsync();

        // Someone deletes the voice, and there is one of the user's own.
        File.Delete(Path.Combine(AppFolders.Models, "new-voice.onnx"));
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        await library.AddAsync(app.Files.WriteOnnx("mine.onnx", "tokens", "style", "speed"), ModelRole.Tts);
        await app.StartChatAsync();
        Assert.Equal((true, ""), (app.Chat.HasNews, app.Chat.NewsButton));
        Assert.Contains("voice", app.Chat.News!.Text);
        Assert.Single(app.Chat.News.Text, '.');
        Assert.StartsWith("You said", await app.SayAsync("Hello"));

        // Closed, it does not come back, and nothing was downloaded.
        app.Chat.CloseNewsCommand.Execute(null);
        await app.Chat.PauseAsync();
        await app.StartChatAsync();
        Assert.False(app.Chat.HasNews);
        Assert.False(File.Exists(Path.Combine(AppFolders.Models, "new-voice.onnx")));

        static async Task<IEnumerable<string>> UsedAsync() => (await Profiles.LoadAsync(AppFolders.Data)).Find(Core.Conversation.TalkModels.ProfileId)!.Models.Select(m => m.Id);
    });

    [Fact]
    public void LostHearing_OpensSetupAtTheQuestions_WithTheAnswersFromBefore() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var setup = new FirstRunViewModel(app.Services, () => new ModelDownloader(server)) { IsOnScreen = true };
        await setup.OpenAsync();
        setup.ContinueCommand.Execute(null);
        setup.SpokenLanguage = "lv";
        await setup.DownloadCommand.ExecuteAsync(null);
        Assert.False(await setup.IsNeededAsync());

        File.Delete(Path.Combine(AppFolders.Models, "new-ears.bin"));
        var again = new FirstRunViewModel(app.Services, () => new ModelDownloader(server)) { IsOnScreen = true };
        Assert.True(await again.IsNeededAsync());
        await again.OpenAsync();
        Assert.Equal((SetupStep.Choose, "lv"), (again.Step, again.SpokenLanguage));
        Assert.Equal(["stt"], again.Sources.Select(s => s.Name));
        Assert.False(File.Exists(Path.Combine(AppFolders.Models, "new-ears.bin")));

        await again.DownloadCommand.ExecuteAsync(null);
        Assert.Equal(("", SetupStep.Done), (again.Error, again.Step));
        await app.StartChatAsync();
        Assert.False(app.Chat.HasNews);
    });

    [Fact]
    public void WhoeverDoesNotChooseModels_ReadsWhatTheyDo_AndTheSwitchBringsEverythingBack() => TestApp.Run(async app =>
    {
        var library = Path.Combine(AppFolders.Data, "models.json");
        var own = await File.ReadAllTextAsync(library);
        await UseSmallCatalogAsync(app);
        await File.WriteAllTextAsync(library, own);
        app.Engine.ReplyFailure = new EngineException("Raise the model's context size.") { Plain = "The conversation is too long." };
        var settings = new SettingsViewModel();
        await settings.LoadAsync();
        Assert.True(settings.ChoosesModels && settings.ShowsDebugLog);
        settings.ShowsDetails = true;
        await app.Models.LoadAsync();
        Assert.Equal((5, 0), (app.Models.Models.Count, app.Models.InUse.Count));
        await app.StartChatAsync();
        Assert.Equal(("Raise the model's context size.", true), (await app.SayAsync("Hello"), app.Chat.ShowsDetails));

        settings.ChoosesModels = false;
        await TestApp.Until(() => !AppSettings.LoadAsync(AppFolders.Data).GetAwaiter().GetResult().ChoosesModels);
        Assert.True(Mode.Current.IsSimple);
        Assert.False(settings.ShowsDebugLog);
        await app.Models.LoadAsync();
        Assert.Equal(["Conversation", "Hearing", "Voice", "Pictures"], app.Models.InUse.Select(m => m.Model.Title));
        Assert.Equal("Added by you: chat.", app.Models.InUse[0].Model.Text);
        await app.Chat.PauseAsync();
        await app.StartChatAsync();
        Assert.Equal(("The conversation is too long.", false), (await app.SayAsync("Hello"), app.Chat.ShowsDetails));
        await app.Characters.LoadAsync();
        Assert.Contains("Added by you: voice1", app.Characters.VoiceModels.Select(v => v.Name));

        // What was set before is still there, and so is whatever a log that is on needs to be turned off.
        settings.KeepsDebugLog = true;
        Assert.True(settings.ShowsDebugLog);
        settings.KeepsDebugLog = false;
        settings.ChoosesModels = true;
        await TestApp.Until(() => AppSettings.LoadAsync(AppFolders.Data).GetAwaiter().GetResult().ChoosesModels);
        await app.Chat.PauseAsync();
        await app.StartChatAsync();
        Assert.Equal(("Raise the model's context size.", true), (await app.SayAsync("Hello"), app.Chat.ShowsDetails));
    });

    [Fact]
    public void OwnFileThatDoesNotSayWhatItIs_IsAskedAboutRightThere() => TestApp.Run(async app =>
    {
        var server = await UseSmallCatalogAsync(app);
        var setup = new FirstRunViewModel(app.Services, () => new ModelDownloader(server)) { IsOnScreen = true };
        var finished = false;
        setup.Finished += () => finished = true;
        await setup.OpenAsync();
        setup.ContinueCommand.Execute(null);
        setup.ChoosesModels = true;
        Assert.True(setup.CanAddFiles);

        await setup.AddFilesAsync([app.Files.WriteChatModel("mine.gguf"), app.Files.WriteWhisper("my-ears.bin"), app.Files.WriteOnnx("unclear.onnx", "x")]);
        Assert.Contains("unclear.onnx", setup.FileQuestion.Text);
        Assert.False(finished);
        await setup.FileQuestion.ChooseCommand.ExecuteAsync(setup.FileQuestion.Choices.Single(c => c.Backend.Role == ModelRole.Tts));

        Assert.Equal((false, "", true), (setup.FileQuestion.IsOpen, setup.Error, finished));
    });

    /// <summary>A fresh copy: no models yet, and a small catalog on a server of its own.</summary>
    private static async Task<FileServer> UseSmallCatalogAsync(TestApp app)
    {
        File.Delete(Path.Combine(AppFolders.Data, "models.json"));
        var server = new FileServer();
        var zip = app.Files.WriteZip("thing.exe", "program");
        string Entry(string id, string role, string path, string more = "")
        {
            var content = File.ReadAllBytes(path);
            return $$"""{"id":"{{id}}","role":"{{role}}","name":"{{id}}","url":"{{server.Add(Path.GetFileName(path), content)}}","sizeBytes":{{content.Length}},"sha256":"{{Hash(content)}}"{{more}}}""";
        }

        string Companion(string name, string text, string setting)
        {
            var content = System.Text.Encoding.UTF8.GetBytes(text);
            return $$"""{"url":"{{server.Add(name, content)}}","sizeBytes":{{content.Length}},"sha256":"{{Hash(content)}}","setting":"{{setting}}"}""";
        }

        Directory.CreateDirectory(AppFolders.Starter);
        await File.WriteAllTextAsync(Path.Combine(AppFolders.Starter, "starter-models.json"), $$"""
            {
              "models": [
                {{Entry("chat", "chat", app.Files.WriteChatModel("new-chat.gguf"))}},
                {{Entry("stt", "stt", app.Files.WriteWhisper("new-ears.bin"))}},
                {{Entry("tts", "tts", app.Files.WriteOnnx("new-voice.onnx", "tokens", "style", "speed"), ",\"languages\":[\"en\"]")}},
                {{Entry("extra", "tts", app.Files.WriteOnnx("extra-voice.onnx", "scales"), $",\"languages\":[\"lv\"],\"companions\":[{Companion("extra-words.bin", "many words", "words")},{Companion("extra-notes.json", "{}", "")}]")}}
              ],
              "sets": [{ "id": "only", "name": "Only", "models": ["chat", "stt", "tts"] }],
              "parts": [{ "id": "thing", "name": "Thing", "what": "A thing.", "why": "Because.", "folder": "tools/thing", "proof": "thing.exe", "license": "MIT",
                "page": "https://example.test/page", "models": ["extra"],
                "archives": [{ "url": "{{server.Add("thing.zip", zip)}}", "sizeBytes": {{zip.Length}}, "sha256": "{{Hash(zip)}}", "take": ["*.exe"] }] }]
            }
            """);
        return server;
    }

    private static string Hash(byte[] content) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content));

    /// <summary>Nobody running these tests may change anything in a folder, until this is disposed.</summary>
    private sealed class WriteProtection : IDisposable
    {
        private const FileSystemRights Changes = FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles;

        private readonly DirectoryInfo _folder;
        private readonly FileSystemAccessRule _rule = new(new SecurityIdentifier(WellKnownSidType.WorldSid, null), Changes,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Deny);

        public WriteProtection(string folder)
        {
            _folder = new DirectoryInfo(folder);
            Change((security, rule) => security.AddAccessRule(rule));
        }

        public void Dispose() => Change((security, rule) => security.RemoveAccessRule(rule));

        private void Change(Action<DirectorySecurity, FileSystemAccessRule> change)
        {
            var security = _folder.GetAccessControl();
            change(security, _rule);
            _folder.SetAccessControl(security);
        }
    }
}
