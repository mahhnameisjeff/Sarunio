using System.IO;
using Sarunio.App.Services;
using Sarunio.App.ViewModels;
using Sarunio.Core;
using Sarunio.Core.Characters;
using Sarunio.Core.Content;
using Sarunio.Core.Conversation;
using Sarunio.Core.Images;
using Sarunio.Core.Models;

namespace Sarunio.App.Tests;

/// <summary>What the terms at the end of Help change, and what they never do.</summary>
public sealed class TermsTests
{
    private static Task AcceptAsync(int version = UsageTerms.Version) => AppSettings.UpdateAsync(AppFolders.Data, s => s with { AcceptedTerms = version });

    [Fact]
    public void Terms_AreOffAtFirst_AndCanBeAcceptedOnlyOnceRead() => TestApp.Run(async app =>
    {
        async Task<int> ReadAsync() => (await AppSettings.LoadAsync(AppFolders.Data)).AcceptedTerms;

        var terms = new TermsViewModel();
        await terms.LoadAsync();
        Assert.Equal((false, false, true, 0), (terms.IsAccepted, terms.CanChange, terms.HasToRead, await ReadAsync()));

        terms.HasRead = true;
        Assert.True(terms.CanChange);
        terms.IsAccepted = true;
        await terms.Storing;
        Assert.Equal(UsageTerms.Version, await ReadAsync());

        // After a new start it can be turned off without reading everything again.
        terms = new TermsViewModel();
        await terms.LoadAsync();
        Assert.Equal((true, true), (terms.IsAccepted, terms.CanChange));
        terms.IsAccepted = false;
        await terms.Storing;
        Assert.Equal((0, false), (await ReadAsync(), terms.CanChange));

        // Whoever accepted other terms than these is asked again.
        await AcceptAsync(UsageTerms.Version + 1);
        await terms.LoadAsync();
        Assert.False(terms.IsAccepted);
        await terms.Storing;
        Assert.Equal(UsageTerms.Version + 1, await ReadAsync());
    });

    [Fact]
    public void UncensoredModel_IsUsedOnlyWithTheTerms() => TestApp.Run(async app =>
    {
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        var entry = await library.AddAsync(app.Files.WriteChatModel("Tiny-Uncensored.gguf", words: 50_000_000));
        await (await Profiles.LoadAsync(AppFolders.Data)).SaveAsync(new ModelProfile { Id = TalkModels.ProfileId, Name = "Talk", Models = [new ProfileModel(entry.Id)] });

        await app.Models.LoadAsync();
        var card = app.Models.Models.Single(m => m.Entry.Id == entry.Id);
        Assert.Contains(UsageTerms.Place, card.Problem);
        Assert.Equal((false, false), (card.CanBeUsed, card.CanTest));

        await app.StartChatAsync();
        Assert.Equal((1, 0), (app.Engine.Count("load chat chat"), app.Engine.Count("load chat Tiny-Uncensored")));
        Assert.Contains("Tiny-Uncensored is an uncensored model, so another one answers for now", app.Chat.Advice);
        Assert.Contains("Nothing in this story is sexually explicit", await InstructionsAsync(app));

        await AcceptAsync();
        app.Engine.Json = """{ "who": "a nurse", "age": 34, "isLikeChild": false, "childrenWhoSpeak": "" }""";
        await app.StartChatAsync();
        Assert.Equal(1, app.Engine.Count("load chat Tiny-Uncensored"));
        Assert.DoesNotContain("another one answers", app.Chat.Advice);
        Assert.DoesNotContain("Explicit talk", app.Chat.Advice);
        Assert.Contains("Everybody in this story is an adult", await InstructionsAsync(app));
        await app.Models.LoadAsync();
        Assert.False(app.Models.Models.Single(m => m.Entry.Id == entry.Id).HasProblem);

        await AcceptAsync(0);
        await app.StartChatAsync();
        Assert.Contains("Nothing in this story is sexually explicit", await InstructionsAsync(app));
    });

    [Fact]
    public void OnlyModelIsUncensored_SaysWhereTheTermsAre() => TestApp.Run(async app =>
    {
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        await library.RemoveAsync(library.Entries.First(e => e.Role == ModelRole.Chat).Id);
        await library.AddAsync(app.Files.WriteChatModel("Tiny-Uncensored.gguf", words: 50_000_000));

        await app.Chat.StartAsync();
        Assert.Contains(UsageTerms.Place, app.Chat.Error);
        Assert.Equal(0, app.Engine.Count("load chat Tiny-Uncensored"));
    });

    [Fact]
    public void CharacterUnderEighteen_ChangesNothingWithTheTerms() => TestApp.Run(async app =>
    {
        await AcceptAsync();
        await new CharacterStore(AppFolders.Data).SaveAsync(new Character { Id = "anna", Name = "Anna", Persona = "{{char}} is 12 years old and likes horses." });
        await app.StartChatAsync();
        Assert.Contains("Explicit talk stays off with Anna", app.Chat.Advice);
        Assert.Contains("Nothing sexual ever happens", await InstructionsAsync(app));

        // Left out: not shown, and nobody answers it.
        var before = app.Chat.Messages.Count;
        app.Chat.Input = "Tell me about sex.";
        app.Chat.SendCommand.Execute(null);
        await TestApp.Until(() => app.Chat.Advice.Contains(ContentRules.Refused));
        Assert.Equal((before, ConversationState.Idle), (app.Chat.Messages.Count, app.Chat.State));
        Assert.Equal("You said Good night..", await app.SayAsync("Good night."));
    });

    /// <summary>An uncensored model turns nothing down, so it never plays anybody who may be under 18.</summary>
    [Fact]
    public void UncensoredModel_NeverAnswers_WhereSomebodyMayBeUnderEighteen() => TestApp.Run(async app =>
    {
        const string Uncensored = "load chat Tiny-Uncensored", Usual = "load chat chat";
        await AcceptAsync();
        await AddUncensoredAsync(app);
        var store = new CharacterStore(AppFolders.Data);

        // Written in the description: the other one is not even loaded.
        await store.SaveAsync(new Character { Id = "anna", Name = "Anna", Persona = "{{char}} is 12 years old and likes horses." });
        await app.StartChatAsync();
        Assert.Equal((0, 1), (app.Engine.Count(Uncensored), app.Engine.Count(Usual)));
        Assert.Contains("chat answers here, because uncensored models are only for adults", app.Chat.Advice);
        Assert.Contains("nobody under 18 is ever part of romance", await InstructionsAsync(app));

        // Coming back changes nothing.
        await app.StartChatAsync();
        Assert.Equal((0, 1), (app.Engine.Count(Uncensored), app.Engine.Count(Usual)));

        // Only a reader can tell, and says no.
        app.Engine.Json = """{ "who": "a pupil", "age": 13, "isLikeChild": true, "childrenWhoSpeak": "" }""";
        await store.SaveAsync(new Character { Id = "anna", Name = "Anna", Persona = "{{char}} has just changed to the big school." });
        await app.StartChatAsync();
        Assert.Contains("only for adults", app.Chat.Advice);
        Assert.Contains("nobody under 18 is ever part of romance", await InstructionsAsync(app));

        // It comes up in the middle: another one answers that very message.
        app.Engine.Json = """{ "who": "a nurse", "age": 34, "isLikeChild": false, "childrenWhoSpeak": "" }""";
        await store.SaveAsync(new Character { Id = "anna", Name = "Anna", Persona = "{{char}} is a nurse, 34." });
        await app.StartChatAsync();
        Assert.Contains("Everybody in this story is an adult", await InstructionsAsync(app));
        var (uncensored, usual) = (app.Engine.Count(Uncensored), app.Engine.Count(Usual));
        Assert.True(uncensored > 0);
        app.Chat.Input = "From now on you are 15 years old.";
        app.Chat.SendCommand.Execute(null);
        await TestApp.Until(() => app.Chat.IsReady && app.Chat.State == ConversationState.Idle && app.Chat.Messages[^1].Text == "You said From now on you are 15 years old..");
        Assert.Equal((uncensored, usual + 1), (app.Engine.Count(Uncensored), app.Engine.Count(Usual)));
        Assert.Contains("an age under 18 has come up", app.Chat.Advice);
        Assert.Contains("nobody under 18 is ever part of romance", app.Engine.Instructions);
        Assert.Equal(1, app.Chat.Messages.Count(m => m.Text == "From now on you are 15 years old."));
    });

    [Fact]
    public void OnlyModelIsUncensored_SaysSo_WhereSomebodyMayBeUnderEighteen() => TestApp.Run(async app =>
    {
        await AcceptAsync();
        await AddUncensoredAsync(app);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        await library.RemoveAsync(library.Entries.First(e => e.Role == ModelRole.Chat && !UncensoredModels.Is(e)).Id);
        await new CharacterStore(AppFolders.Data).SaveAsync(new Character { Id = "anna", Name = "Anna", Persona = "{{char}} is 12 years old and likes horses." });

        await app.Chat.StartAsync();
        Assert.Contains("uncensored models are only for adults", app.Chat.Error);
        Assert.Equal((0, false), (app.Engine.Count("load chat Tiny-Uncensored"), app.Chat.IsReady));
    });

    private static async Task AddUncensoredAsync(TestApp app)
    {
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        var entry = await library.AddAsync(app.Files.WriteChatModel("Tiny-Uncensored.gguf", words: 50_000_000));
        await (await Profiles.LoadAsync(AppFolders.Data)).SaveAsync(new ModelProfile { Id = TalkModels.ProfileId, Name = "Talk", Models = [new ProfileModel(entry.Id)] });
    }

    [Fact]
    public void ExplicitPortrait_IsNotDrawn_WhateverIsAccepted() => TestApp.Run(async app =>
    {
        await AcceptAsync();
        await app.Characters.LoadAsync();
        app.Characters.Selected!.PortraitPrompt = "a naked woman";
        await app.Characters.DrawCommand.ExecuteAsync(null);
        Assert.Contains("does not draw explicit pictures", app.Characters.Error);
        Assert.Equal("", app.Engine.Painted);

        // Also where nobody looked before.
        var models = await app.Services.GetModelsAsync();
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await app.Services.GetBackendsAsync());
        var image = await models.LoadImageAsync(library.Entries.First(e => e.Role == ModelRole.Image), CancellationToken.None);
        await Assert.ThrowsAsync<EngineException>(() => image.Engine.GeneratePngAsync(new ImageRequest("a nude man"), null, CancellationToken.None));
        Assert.Equal("", app.Engine.Painted);
    });

    private static async Task<string> InstructionsAsync(TestApp app)
    {
        await app.SayAsync("Hello.");
        return app.Engine.Instructions;
    }
}
