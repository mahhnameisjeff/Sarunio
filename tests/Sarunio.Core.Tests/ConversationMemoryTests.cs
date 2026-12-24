using System.Runtime.CompilerServices;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Tests;

public sealed class ConversationMemoryTests : IDisposable
{
    private const int Context = 2048;

    private static readonly Character Mira = new()
    {
        Id = "mira",
        Name = "Mira",
        Persona = "{{char}} is a smuggler.",
        Lore = [new LoreEntry { Keys = ["harbor"], Text = "The harbor is run by the Gull family." }],
    };

    private readonly FakeModel _model = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sarunio-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private ConversationMemory Create(SavedConversation? saved = null, ChatHistoryStore? store = null, int context = Context) =>
        new(Mira, "Peter", _model, new SamplerSettings(), context, saved: saved, store: store);

    /// <summary>About 35 tokens with everything around it.</summary>
    private static string Line(int turn, string who) => $"{who}{turn} " + string.Concat(Enumerable.Repeat("word ", 26));

    private static int SizeOf(IReadOnlyList<ChatMessage> prompt) => prompt.Sum(m => FakeModel.Count(m.Text) + 8);

    private static async Task SayAsync(ConversationMemory memory, int turn, string user = "") =>
        await memory.AddAsync(new ChatMessage(ChatRole.User, user.Length > 0 ? user : Line(turn, "u")), Ct);

    [Fact]
    public async Task TwoHundredTurns_NeverOverflow_AndKeepSummaryAndLore()
    {
        var memory = Create();
        var summaries = 0;
        for (var turn = 1; turn <= 200; turn++)
        {
            await SayAsync(memory, turn, turn == 3 ? "Tell me about the harbor." : "");
            var prompt = await memory.BuildPromptAsync(Ct);
            Assert.True(SizeOf(prompt) + 400 <= Context, $"Turn {turn} needs {SizeOf(prompt)} tokens.");
            Assert.StartsWith(turn == 3 ? "Tell me" : $"u{turn} ", prompt[^1].Text);
            Assert.Equal(turn >= 3, prompt[0].Text.Contains("Gull family"));
            Assert.Contains("smuggler", prompt[0].Text);
            await memory.AddAsync(new ChatMessage(ChatRole.Assistant, Line(turn, "a")), Ct);
            var before = memory.SummarizedCount;
            memory.Tidy();
            await memory.WaitForTidyingAsync(Ct);
            summaries += memory.SummarizedCount > before ? 1 : 0;
        }

        Assert.Equal(400, memory.Messages.Count);

        // Rarely and in large steps, because the engine has to read the whole prompt again after each.
        Assert.InRange(summaries, 5, 35);
        var last = await memory.BuildPromptAsync(Ct);
        Assert.Contains("Summary", last[0].Text);
        Assert.Equal(ChatRole.User, last[1].Role);

        // Every message was summarised exactly once, in order.
        var heard = _model.Summarized.SelectMany(s => s.Split('\n')).Where(l => l.StartsWith("Peter: u", StringComparison.Ordinal)).Select(l => l.Split(' ')[1]).ToList();
        Assert.Equal(Enumerable.Range(1, 200).Where(t => t != 3).Select(t => $"u{t}").Take(heard.Count), heard);
    }

    [Fact]
    public async Task WithoutTimeForASummary_OldMessagesAreLeftOut_NotLost()
    {
        var memory = Create();
        for (var turn = 1; turn <= 100; turn++)
        {
            await SayAsync(memory, turn);
            var prompt = await memory.BuildPromptAsync(Ct);
            Assert.True(SizeOf(prompt) + 400 <= Context);
            await memory.AddAsync(new ChatMessage(ChatRole.Assistant, Line(turn, "a")), Ct);
        }

        Assert.Equal((0, 200), (memory.SummarizedCount, memory.Messages.Count));
        memory.Tidy();
        await memory.WaitForTidyingAsync(Ct);
        Assert.Contains("Peter: u1 ", _model.Summarized[0]);
        Assert.True(memory.SummarizedCount > 150);
    }

    [Fact]
    public async Task AReply_StopsTheSummary_AndItIsTriedAgainLater()
    {
        var memory = Create(new SavedConversation(1, Talk(60)));
        _model.Hang = true;
        memory.Tidy();
        await _model.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await SayAsync(memory, 99);
        Assert.StartsWith("u99", (await memory.BuildPromptAsync(Ct))[^1].Text);
        Assert.Equal((0, true), (memory.SummarizedCount, memory.Notes.IsEmpty));

        _model.Hang = false;
        memory.Tidy();
        await memory.WaitForTidyingAsync(Ct);
        Assert.Equal(0, memory.SummarizedCount);
        for (var i = 0; i < 6; i++)
        {
            await SayAsync(memory, i);
        }

        memory.Tidy();
        await memory.WaitForTidyingAsync(Ct);
        Assert.True(memory.SummarizedCount > 0);
    }

    [Fact]
    public async Task SlowPc_FinishesASummaryInTheEnd()
    {
        var memory = Create(new SavedConversation(1, Talk(60)));
        _model.Hang = true;
        for (var interruption = 0; interruption < 2; interruption++)
        {
            for (var i = 0; i < 6; i++)
            {
                await SayAsync(memory, i);
            }

            memory.Tidy();
            await Task.Delay(50, Ct);
            await memory.BuildPromptAsync(Ct);
        }

        Assert.Equal(0, memory.SummarizedCount);
        for (var i = 0; i < 6; i++)
        {
            await SayAsync(memory, i);
        }

        // From now on the reply waits for it.
        memory.Tidy();
        var building = memory.BuildPromptAsync(Ct);
        await Task.Delay(100, Ct);
        Assert.False(building.IsCompleted);
        _model.Hang = false;
        _model.Continue.SetResult();
        await building;
        Assert.True(memory.SummarizedCount > 0);
    }

    [Fact]
    public async Task SummaryThatNeverEnds_KeepsTheReplyWaitingOnlyBriefly()
    {
        var memory = new ConversationMemory(Mira, "Peter", _model, new SamplerSettings(), Context, saved: new SavedConversation(1, Talk(60)))
        {
            LongestWait = TimeSpan.FromMilliseconds(200),
        };
        _model.Hang = true;
        for (var interruption = 0; interruption < 2; interruption++)
        {
            for (var i = 0; i < 6; i++)
            {
                await SayAsync(memory, i);
            }

            memory.Tidy();
            await Task.Delay(50, Ct);
            await memory.BuildPromptAsync(Ct);
        }

        for (var i = 0; i < 6; i++)
        {
            await SayAsync(memory, i);
        }

        // The reply goes ahead with what fits, and the summary is tried again later.
        memory.Tidy();
        await SayAsync(memory, 99);
        var prompt = await memory.BuildPromptAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Contains("\nu99 ", prompt[^1].Text);
        Assert.True(SizeOf(prompt) + 400 <= Context);
        Assert.Equal(0, memory.SummarizedCount);
    }

    [Fact]
    public async Task UnexpectedProblemInASummary_DoesNotHitTheNextReply()
    {
        var memory = Create(new SavedConversation(1, Talk(60)));
        _model.Failure = new InvalidOperationException("odd");
        memory.Tidy();
        await SayAsync(memory, 99);
        Assert.StartsWith("u99", (await memory.BuildPromptAsync(Ct))[^1].Text);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(900)]
    public async Task LongDescription_NeverOverflows_HoweverLongTheConversation(int words)
    {
        var character = Mira with
        {
            Persona = string.Concat(Enumerable.Repeat("word ", words)),
            Lore = [.. Enumerable.Range(0, 20).Select(i => new LoreEntry { Keys = [$"key{i}"], Text = string.Concat(Enumerable.Repeat("lore ", 40)) })],
        };
        _model.Notes = $$"""{"events":"{{string.Concat(Enumerable.Repeat("event ", 40))}}.","facts":["{{string.Concat(Enumerable.Repeat("f ", 60))}}."]}""";
        var memory = new ConversationMemory(character, "Peter", _model, new SamplerSettings(), Context);
        await memory.CheckDescriptionAsync(Ct);
        for (var turn = 1; turn <= 80; turn++)
        {
            await SayAsync(memory, turn, $"key{turn % 20} " + Line(turn, "u"));
            var prompt = await memory.BuildPromptAsync(Ct);
            Assert.True(SizeOf(prompt) + 400 <= Context, $"Turn {turn} needs {SizeOf(prompt)} tokens.");
            await memory.AddAsync(new ChatMessage(ChatRole.Assistant, Line(turn, "a")), Ct);
            memory.Tidy();
            await memory.WaitForTidyingAsync(Ct);
        }
    }

    [Fact]
    public async Task TooLongDescription_IsExplainedBeforeTheConversation()
    {
        var memory = new ConversationMemory(Mira with { Persona = string.Concat(Enumerable.Repeat("word ", 1500)) }, "Peter", _model, new SamplerSettings(), Context);
        var problem = await Assert.ThrowsAsync<EngineException>(() => memory.CheckDescriptionAsync(Ct));
        Assert.True(problem.IsDescriptionTooLong);
        Assert.Contains("Mira is too long", problem.Message);
    }

    [Fact]
    public async Task LookingAtAConversation_BeginsNone()
    {
        var store = new ChatHistoryStore(_folder);
        Assert.Null(await store.FindAsync("anna", Ct));
        Assert.Equal(0, await store.CountConversationsAsync(Ct));

        var opened = await store.OpenAsync("anna", Ct);
        await store.AddMessageAsync(opened.Id, 0, new ChatMessage(ChatRole.User, "Hello"), Ct);
        await store.StartNewAsync("anna", Ct);
        Assert.Empty((await store.FindAsync("anna", Ct))!.Messages);

        await store.ReopenAsync("anna", opened.Id, Ct);
        var found = await store.FindAsync("anna", Ct);
        Assert.Equal((opened.Id, "Hello"), (found!.Id, Assert.Single(found.Messages).Text));
        Assert.Null(await store.FindAsync("bert", Ct));
    }

    [Fact]
    public async Task TakingBack_ForgetsTheLastExchange_AlsoOnTheDisk()
    {
        var store = new ChatHistoryStore(_folder);
        var memory = Create(await store.OpenAsync("mira", Ct), store);
        Assert.Null(await memory.TakeBackAsync());
        foreach (var message in Talk(2))
        {
            await memory.AddAsync(message, Ct);
        }

        Assert.StartsWith("u2", await memory.TakeBackAsync());
        Assert.Equal(2, memory.Messages.Count);
        await SayAsync(memory, 3);
        Assert.Equal(memory.Messages, (await store.OpenAsync("mira", Ct)).Messages);

        // What was summarised cannot be taken back.
        var old = Create(new SavedConversation(1, Talk(2)) { SummarizedCount = 4 });
        Assert.Null(await old.TakeBackAsync());
    }

    [Fact]
    public async Task ChangingAnEarlierMessage_ForgetsItAndWhatCameAfter_AlsoOnTheDisk()
    {
        var store = new ChatHistoryStore(_folder);
        var memory = Create(await store.OpenAsync("mira", Ct), store);
        foreach (var message in Talk(3))
        {
            await memory.AddAsync(message, Ct);
        }

        // Only the user's own words can be changed.
        Assert.Null(await memory.TakeBackFromAsync(1));
        Assert.Null(await memory.TakeBackFromAsync(17));

        var taken = await memory.TakeBackFromAsync(2);
        Assert.Equal(2, taken!.Value.Position);
        Assert.StartsWith("u2", taken.Value.Text);
        Assert.Equal(2, memory.Messages.Count);
        Assert.Equal(memory.Messages, (await store.OpenAsync("mira", Ct)).Messages);

        // What is in the notes stays as it was; what came after can still change.
        var old = Create(new SavedConversation(1, Talk(3)) { SummarizedCount = 4 });
        Assert.Null(await old.TakeBackFromAsync(2));
        Assert.Equal(4, (await old.TakeBackFromAsync(4))!.Value.Position);
    }

    private static readonly SavedPicture Noticed = new(2, "a.png", "Mira, counting coins");

    [Fact]
    public async Task NoticedPicture_IsToldBeforeTheUsersNextWords_AndStaysThere()
    {
        var memory = Create(new SavedConversation(1, Talk(1)));
        memory.AddPicture(Noticed);
        await SayAsync(memory, 2, "Smile!");

        var told = PromptBuilder.PictureTaken(Mira, "Peter", isEarlier: false) + "\n\nSmile!";
        Assert.Equal(told, (await memory.BuildPromptAsync(Ct))[^1].Text);

        await memory.AddAsync(new ChatMessage(ChatRole.Assistant, "Why?"), Ct);
        await SayAsync(memory, 3, "Just so.");
        Assert.Equal([told, "Why?", "Just so."], (await memory.BuildPromptAsync(Ct)).TakeLast(3).Select(m => m.Text));

        // It is no message, so nobody shows or says it.
        Assert.DoesNotContain(memory.Messages, m => m.Text.Contains("picture", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhatAPictureShows_IsToldOnlyOnceItIsShown_AndForgottenWhenThatIsTakenBack()
    {
        var store = new ChatHistoryStore(_folder);
        var id = (await store.OpenAsync("mira", Ct)).Id;
        async Task<ConversationMemory> OpenAsync() => new(Mira, "Peter", _model, new SamplerSettings(), Context, saved: await store.OpenAsync("mira", Ct), store: store);
        var memory = await OpenAsync();
        async Task<IReadOnlyList<ChatMessage>> HearAsync(string words, string answer)
        {
            await memory.AddAsync(new ChatMessage(ChatRole.User, words), Ct);
            var prompt = await memory.BuildPromptAsync(Ct);
            await memory.AddAsync(new ChatMessage(ChatRole.Assistant, answer), Ct);
            return prompt;
        }

        await HearAsync("Hi.", "Hello.");
        foreach (var picture in new[] { Noticed, Noticed with { FileName = "b.png", Shows = null } })
        {
            await store.AddPictureAsync(id, picture, Ct);
            memory.AddPicture(picture);
        }

        Assert.Equal(["a.png"], memory.UnseenPictures);
        Assert.DoesNotContain(await HearAsync("Nice, isn't it?", "Show me!"), m => m.Text.Contains("coins", StringComparison.Ordinal));

        await memory.ShowPictureAsync("a.png");
        await memory.ShowPictureAsync("b.png");
        Assert.Empty(memory.UnseenPictures);
        var shown = PromptBuilder.PictureShown(Mira, "Peter", "Mira, counting coins", isEarlier: false) + "\n\nHere.";
        Assert.Equal(shown, (await HearAsync("Here.", "Oh."))[^1].Text);

        // It stays where it was, also after the conversation was opened again.
        memory = await OpenAsync();
        var later = await HearAsync("Well?", "Nice.");
        Assert.Equal(shown, later[^3].Text);
        Assert.StartsWith("(Peter has just taken a picture", later[^5].Text);

        // Taking back the words it was shown with.
        await memory.TakeBackFromAsync(4);
        Assert.Equal(["a.png"], memory.UnseenPictures);
        Assert.Null((await store.OpenAsync("mira", Ct)).Pictures.Single(p => p.FileName == "a.png").SeenAt);
        Assert.DoesNotContain(await HearAsync("Never mind.", "Fine."), m => m.Text.Contains("coins", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PictureOfSomethingElse_IsUnknownUntilItIsShown_AndIsNotOfThisMoment()
    {
        var old = Noticed with { Shows = "old photo, Mira, laughing", IsOther = true };
        var memory = Create(new SavedConversation(1, Talk(1)));
        memory.AddPicture(old);
        await SayAsync(memory, 2, "Guess what I found.");
        Assert.Equal("Guess what I found.", (await memory.BuildPromptAsync(Ct))[^1].Text);
        Assert.Equal(["a.png"], memory.UnseenPictures);

        await memory.AddAsync(new ChatMessage(ChatRole.Assistant, "What?"), Ct);
        await memory.ShowPictureAsync("a.png");
        await SayAsync(memory, 3, "Here.");
        Assert.Empty(memory.UnseenPictures);
        var prompt = await memory.BuildPromptAsync(Ct);
        Assert.Equal("(Peter shows you a picture. It was not made now, but at another time. You see on it: old photo, Mira, laughing. Mira in it is you.)\n\nHere.", prompt[^1].Text);
        Assert.DoesNotContain(prompt, m => m.Text.Contains("taken a picture", StringComparison.Ordinal));

        var later = string.Join('\n', (await Create(new SavedConversation(1, Talk(60)) { Pictures = [old with { SeenAt = 2 }] }).BuildPromptAsync(Ct)).Select(m => m.Text));
        Assert.Contains("(Earlier Peter showed you a picture that was not made then, but at another time. You saw on it: old photo, Mira, laughing. Mira in it is you.)", later);
        Assert.DoesNotContain("took a picture", later);
    }

    [Fact]
    public async Task SentPicture_IsKnownWithWhatItShows_AlsoLater_AndNeverToBeShown()
    {
        var store = new ChatHistoryStore(_folder);
        var id = (await store.OpenAsync("mira", Ct)).Id;
        var memory = new ConversationMemory(Mira, "Peter", _model, new SamplerSettings(), Context, saved: await store.OpenAsync("mira", Ct), store: store) { SendsPictures = true };
        await memory.AddAsync(new ChatMessage(ChatRole.User, "Send me a selfie!"), Ct);
        await memory.AddAsync(new ChatMessage(ChatRole.Assistant, "Here."), Ct);
        var sent = Noticed with { SentWith = 1 };
        await store.AddPictureAsync(id, sent, Ct);
        memory.AddPicture(sent);
        Assert.Empty(memory.UnseenPictures);

        await memory.AddAsync(new ChatMessage(ChatRole.User, "Nice!"), Ct);
        var told = "(Peter now has the picture you sent. It shows: Mira, counting coins)\n\nNice!";
        var prompt = await memory.BuildPromptAsync(Ct);
        Assert.Equal(told, prompt[^1].Text);
        Assert.Contains(PictureRequest.Mark, prompt[0].Text);
        Assert.Equal("[picture] Here.", prompt[^2].Text);
        Assert.Equal("Here.", memory.Messages[^2].Text);

        var saved = await store.OpenAsync("mira", Ct);
        Assert.Equal([sent], saved.Pictures);
        var later = await Create(saved).BuildPromptAsync(Ct);
        Assert.Equal(("Here.", told), (later[^2].Text, later[^1].Text));
        Assert.DoesNotContain(PictureRequest.Mark, later[0].Text);
        Assert.Contains("(Earlier Peter asked you for a picture and you sent one. It shows: Mira, counting coins)",
            string.Join('\n', (await Create(new SavedConversation(1, Talk(60)) { Pictures = [sent] }).BuildPromptAsync(Ct)).Select(m => m.Text)));
    }

    [Fact]
    public async Task PictureTakenDuringAReply_IsToldAfterIt()
    {
        var memory = Create(new SavedConversation(1, Talk(1)));
        await SayAsync(memory, 2, "Well?");
        memory.AddPicture(Noticed with { Position = 3 });
        Assert.EndsWith("ask to see it.)\n\nWell?", (await memory.BuildPromptAsync(Ct))[^1].Text);

        await memory.AddAsync(new ChatMessage(ChatRole.Assistant, "Well."), Ct);
        await SayAsync(memory, 3, "Good.");
        var prompt = await memory.BuildPromptAsync(Ct);
        Assert.Equal(["Well?", "Well."], prompt.TakeLast(3).Take(2).Select(m => m.Text));
        Assert.EndsWith("ask to see it.)\n\nGood.", prompt[^1].Text);
    }

    [Fact]
    public async Task PictureThatWasNotNoticed_OrIsGone_ChangesNothing()
    {
        var saved = new SavedConversation(1, Talk(3));
        async Task<IReadOnlyList<ChatMessage>> BuildAsync(ConversationMemory memory)
        {
            await SayAsync(memory, 4);
            return await memory.BuildPromptAsync(Ct);
        }

        var expected = await BuildAsync(Create(saved));
        Assert.Equal(expected, await BuildAsync(Create(saved with { Pictures = [Noticed with { Shows = null }] })));
        Assert.NotEqual(expected, await BuildAsync(Create(saved with { Pictures = [Noticed] })));

        // Deleted, on whatever screen.
        Assert.Equal(expected, await BuildAsync(new ConversationMemory(Mira, "Peter", _model, new SamplerSettings(), Context, saved: saved with { Pictures = [Noticed] })
        {
            HasPicture = file => file != "a.png",
        }));

        // Taken back with the messages before it.
        var memory = Create(saved with { Pictures = [Noticed, new(4, "b.png", "Mira, asleep")] });
        await memory.TakeBackFromAsync(2);
        Assert.Equal(["a.png"], memory.UnseenPictures);
        Assert.StartsWith("(Peter has just taken a picture", (await BuildAsync(memory))[^1].Text);
    }

    [Fact]
    public async Task PictureBeforeTheFirstWords_WaitsForTheUsersWords()
    {
        var memory = Create();
        memory.AddPicture(Noticed with { Position = 0 });

        // Most chat templates refuse two turns of the user in a row.
        Assert.Equal([ChatRole.System, ChatRole.User], (await memory.BuildOpeningAsync(Ct)).Select(m => m.Role));

        await memory.AddAsync(new ChatMessage(ChatRole.Assistant, "Hello."), Ct);
        await SayAsync(memory, 1, "Hi.");
        Assert.EndsWith("ask to see it.)\n\nHi.", (await memory.BuildPromptAsync(Ct))[^1].Text);
    }

    [Fact]
    public async Task NoticedPicture_OutlivesTheSummary_WhichDoesNotTellWhatItShows()
    {
        var memory = Create(new SavedConversation(1, Talk(60)) { Pictures = [Noticed, Noticed with { FileName = "b.png", Shows = "Mira, asleep", SeenAt = 2 }] });
        memory.Tidy();
        await memory.WaitForTidyingAsync(Ct);
        Assert.True(memory.SummarizedCount > 2);
        Assert.DoesNotContain(_model.Summarized, s => s.Contains("counting coins", StringComparison.Ordinal));

        await SayAsync(memory, 61);
        var prompt = await memory.BuildPromptAsync(Ct);
        Assert.Contains("(Earlier Peter took a picture, and you noticed. You have not seen", prompt[1].Text);
        Assert.Contains("(Earlier Peter took a picture and let you see it. It shows: Mira, asleep)", prompt[1].Text);
        Assert.DoesNotContain(prompt, m => m.Text.Contains("counting coins", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ManyPictures_NeverOverflow_AndTheNewestIsAlwaysKnown()
    {
        var memory = Create();
        for (var turn = 1; turn <= 60; turn++)
        {
            memory.AddPicture(new SavedPicture(memory.Messages.Count, $"{turn}.png", $"scene{turn} " + Line(turn, "p")));
            await memory.ShowPictureAsync($"{turn}.png");
            await SayAsync(memory, turn);
            var prompt = await memory.BuildPromptAsync(Ct);
            Assert.True(SizeOf(prompt) + 400 <= Context, $"Turn {turn} needs {SizeOf(prompt)} tokens.");
            Assert.Contains($"scene{turn} ", prompt[^1].Text);
            await memory.AddAsync(new ChatMessage(ChatRole.Assistant, Line(turn, "a")), Ct);
            memory.Tidy();
            await memory.WaitForTidyingAsync(Ct);
        }

        Assert.True(memory.SummarizedCount > 0);
    }

    [Fact]
    public async Task BrokenSummary_ChangesNothing()
    {
        var memory = Create(new SavedConversation(1, Talk(60)));
        _model.Notes = """{"events": "cut o""";
        memory.Tidy();
        await memory.WaitForTidyingAsync(Ct);
        Assert.Equal((0, true), (memory.SummarizedCount, memory.Notes.IsEmpty));

        _model.Failure = new EngineException("gone");
        memory = Create(new SavedConversation(1, Talk(60)));
        memory.Tidy();
        await memory.WaitForTidyingAsync(Ct);
        Assert.Equal(0, memory.SummarizedCount);
    }

    [Fact]
    public async Task AfterARestart_TheConversationGoesOn_AlsoWithASmallerContext()
    {
        _model.ContextLimit = 8192;
        var store = new ChatHistoryStore(_folder);
        var memory = Create(await store.OpenAsync("mira", Ct), store, context: 8192);
        foreach (var message in Talk(100))
        {
            await memory.AddAsync(message, Ct);
        }

        memory.Tidy();
        await memory.WaitForTidyingAsync(Ct);
        Assert.True(memory.SummarizedCount > 0);

        var saved = await new ChatHistoryStore(_folder).OpenAsync("mira", Ct);
        Assert.Equal(memory.Messages, saved.Messages);
        Assert.Equal((memory.Notes.ToString(), memory.SummarizedCount), (saved.Notes.ToString(), saved.SummarizedCount));

        _model.ContextLimit = Context;
        var smaller = Create(saved, store);
        smaller.Tidy();
        await smaller.WaitForTidyingAsync(Ct);
        Assert.True(smaller.SummarizedCount > saved.SummarizedCount);
        Assert.True(SizeOf(await smaller.BuildPromptAsync(Ct)) <= Context * 7 / 10);
    }

    [Fact]
    public async Task Store_KeepsCharactersApart_AndStartsOver()
    {
        var store = new ChatHistoryStore(_folder);
        var mira = await store.OpenAsync("mira", Ct);
        await store.AddMessageAsync(mira.Id, 0, new ChatMessage(ChatRole.User, "Labdien! 'quoted'; --"), Ct);
        var other = await store.OpenAsync("other", Ct);
        Assert.Empty(other.Messages);
        Assert.Equal("Labdien! 'quoted'; --", Assert.Single((await store.OpenAsync("mira", Ct)).Messages).Text);

        var fresh = await store.StartNewAsync("mira", Ct);
        Assert.Empty(fresh.Messages);
        Assert.Equal(fresh.Id, (await store.OpenAsync("mira", Ct)).Id);
        Assert.Equal(other.Id, (await store.OpenAsync("other", Ct)).Id);
    }

    private static async Task<long> TalkAboutAsync(ChatHistoryStore store, string what)
    {
        var conversation = await store.StartNewAsync("mira", Ct);
        await store.AddMessageAsync(conversation.Id, 0, new ChatMessage(ChatRole.Assistant, "Hello."), Ct);
        await store.AddMessageAsync(conversation.Id, 1, new ChatMessage(ChatRole.User, what), Ct);
        return conversation.Id;
    }

    [Fact]
    public async Task PastConversations_AreListed_AndCanBeGoneBackTo()
    {
        var store = new ChatHistoryStore(_folder);
        var ships = await TalkAboutAsync(store, "Tell me about ships.");
        var rain = await TalkAboutAsync(store, "It rains.");
        var greeted = await store.StartNewAsync("mira", Ct);
        await store.AddMessageAsync(greeted.Id, 0, new ChatMessage(ChatRole.Assistant, "Only a greeting."), Ct);

        var list = await store.ListAsync("mira", Ct);
        Assert.Equal([(rain, 2, "It rains.", false), (ships, 2, "Tell me about ships.", false)],
            list.Select(c => (c.Id, c.MessageCount, c.FirstWords, c.IsCurrent)));
        Assert.InRange(DateTimeOffset.UtcNow - list[0].LastSaidAt, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        Assert.Empty(await store.ListAsync("other", Ct));

        await store.ReopenAsync("mira", ships, Ct);
        Assert.Equal("Tell me about ships.", (await new ChatHistoryStore(_folder).OpenAsync("mira", Ct)).Messages[1].Text);
        Assert.Equal(ships, (await store.ListAsync("mira", Ct)).Single(c => c.IsCurrent).Id);

        // The conversation talked in last comes first, and starting over leaves it again.
        await store.AddMessageAsync(ships, 2, new ChatMessage(ChatRole.Assistant, "They float."), Ct);
        Assert.Equal(ships, (await store.ListAsync("mira", Ct))[0].Id);
        var fresh = await store.StartNewAsync("mira", Ct);
        Assert.Equal(fresh.Id, (await store.OpenAsync("mira", Ct)).Id);

        // Nobody gets someone else's conversation.
        await Assert.ThrowsAsync<IOException>(() => store.ReopenAsync("other", ships, Ct));
        await Assert.ThrowsAsync<IOException>(() => store.ReopenAsync("mira", 999, Ct));
    }

    [Fact]
    public async Task Directions_BelongToOneConversation_AndLeaveNothingBehind()
    {
        var store = new ChatHistoryStore(_folder);
        bool IsInFile(string word) =>
            System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(_folder, "history.db"))).Contains(word, StringComparison.Ordinal);
        var ships = await TalkAboutAsync(store, "Tell me about ships.");
        var memory = new ConversationMemory(new Character { Id = "mira", Name = "Mira" }, "Peter", new ConversationTests.FakeEngines(), new(), 8192, saved: await store.OpenAsync("mira", Ct), store: store);
        for (var i = 1; i <= OutOfCharacter.MostDirections + 1; i++)
        {
            await memory.DirectAsync($"{{{{char}}}} likes number {i}.");
        }

        await memory.DirectAsync("{{char}} is afraid of heliotropes.");
        await memory.RemoveDirectionAsync("{{char}} likes number 5.");

        // The oldest two had to go, and the order stays.
        var kept = (await new ChatHistoryStore(_folder).OpenAsync("mira", Ct)).Directions;
        Assert.Equal(memory.Directions, kept);
        Assert.Equal((OutOfCharacter.MostDirections - 1, "{{char}} likes number 3.", "{{char}} is afraid of heliotropes."), (kept.Count, kept[0], kept[^1]));

        // Another conversation begins without them, and the old one still has them.
        Assert.Empty((await store.StartNewAsync("mira", Ct)).Directions);
        Assert.Empty((await store.OpenAsync("mira", Ct)).Directions);
        await store.ReopenAsync("mira", ships, Ct);
        Assert.Equal(kept, (await store.OpenAsync("mira", Ct)).Directions);

        Assert.True(IsInFile("heliotropes"));
        await memory.RemoveDirectionAsync("{{char}} is afraid of heliotropes.");
        Assert.False(IsInFile("heliotropes"));
        Assert.True(await store.DeleteAsync("mira", ships, Ct));
        Assert.False(IsInFile("likes number"));
    }

    [Fact]
    public async Task DeletedConversation_IsGone_AlsoFromTheFile()
    {
        var store = new ChatHistoryStore(_folder);
        var ships = await TalkAboutAsync(store, "Tell me about ships.");
        var secret = await TalkAboutAsync(store, "My secret word is heliotrope.");
        bool IsInFile(string word) =>
            System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(_folder, "history.db"))).Contains(word, StringComparison.Ordinal);
        Assert.True(IsInFile("heliotrope"));

        Assert.False(await store.DeleteAsync("other", secret, Ct));
        Assert.Equal(2, (await store.ListAsync("mira", Ct)).Count);
        Assert.True(await store.DeleteAsync("mira", secret, Ct));

        Assert.False(IsInFile("heliotrope"));
        Assert.Equal(ships, Assert.Single(await store.ListAsync("mira", Ct)).Id);

        // It was the open one: a new one begins, instead of an old one coming back by surprise.
        Assert.Empty((await store.OpenAsync("mira", Ct)).Messages);
    }

    [Fact]
    public async Task NewCharacter_DoesNotGetTheIdOfADeletedOneThatTalked()
    {
        var store = new ChatHistoryStore(_folder);
        await TalkAboutAsync(store, "Hello.");
        await store.OpenAsync("silent", Ct);

        var taken = await store.ListCharactersAsync(Ct);

        Assert.Equal(["mira"], taken);
        Assert.Equal(("mira-2", "silent"), (new CharacterStore(_folder).CreateId("Mira", taken), new CharacterStore(_folder).CreateId("Silent", taken)));
    }

    /// <summary>The Characters screen reads what a character remembers, while the chat opens with somebody new.</summary>
    [Fact]
    public async Task NewConversations_AreMade_WhileOthersRead()
    {
        await new ChatHistoryStore(_folder).OpenAsync("mira", Ct);
        for (var i = 0; i < 10; i++)
        {
            var opening = new ChatHistoryStore(_folder).OpenAsync($"new-{i}", Ct);
            await Task.WhenAll([opening, .. Enumerable.Range(0, 3).Select(async _ =>
            {
                var store = new ChatHistoryStore(_folder);
                await store.LoadPinnedAsync("mira", Ct);
                await store.LoadMemoryAsync("mira", Ct);
                await store.LoadCurrentNotesAsync("mira", Ct);
            })]);
            Assert.Equal(i + 2, (await opening).Id);
        }
    }

    [Fact]
    public async Task FileOfANewerVersion_IsLeftAlone_AndOlderOnesAreMarked()
    {
        var store = new ChatHistoryStore(_folder);
        await store.OpenAsync("mira", Ct);
        long Ask(string sql)
        {
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_folder, "history.db")};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }

        Assert.Equal(1, Ask("PRAGMA user_version"));

        // As a version before the mark left it.
        Ask("PRAGMA user_version = 0");
        await store.OpenAsync("mira", Ct);
        Assert.Equal(1, Ask("PRAGMA user_version"));

        Ask("PRAGMA user_version = 2");
        Assert.Contains("newer version of Sarunio", (await Assert.ThrowsAsync<IOException>(() => store.OpenAsync("mira", Ct))).Message);
        Assert.Contains("newer version of Sarunio", (await Assert.ThrowsAsync<IOException>(() => new ChatHistoryStore(_folder).ListCharactersAsync(Ct))).Message);
        Assert.Equal(2, Ask("PRAGMA user_version"));
    }

    [Fact]
    public async Task DamagedFile_IsReportedInWords()
    {
        Directory.CreateDirectory(_folder);
        await File.WriteAllTextAsync(Path.Combine(_folder, "history.db"), new string('x', 5000), Ct);
        Assert.Contains("history.db", (await Assert.ThrowsAsync<IOException>(() => new ChatHistoryStore(_folder).OpenAsync("mira", Ct))).Message);
    }

    [Fact]
    public async Task Facts_OutliveEvents_AndAreMergedWhenThereAreTooMany()
    {
        IReadOnlyList<ChatMessage> talk = [new(ChatRole.User, "Hello.")];
        var notes = new ConversationNotes();
        async Task AddAsync(string answer)
        {
            _model.Notes = answer;
            notes = (await Summarizer.UpdateAsync(_model, new SamplerSettings(), "Mira", "Peter", notes, talk, 28, Ct))!;
        }

        await AddAsync("""{"events":"First one two three.","facts":["Liene is in the lighthouse."]}""");
        await AddAsync("""{"events":"Second one two three four five six.","facts":["- Liene is in the lighthouse.", " "]}""");
        Assert.Equal(["Liene is in the lighthouse."], notes.Facts);
        Assert.Equal(2, notes.Events.Count);

        await AddAsync("""{"events":"Third one two three four five six.","facts":[]}""");
        Assert.Equal(["Third one two three four five six."], notes.Events.TakeLast(1));
        Assert.DoesNotContain("First one two three.", notes.Events);
        Assert.Equal(["Liene is in the lighthouse."], notes.Facts);

        // Some models argue with themselves, until the length limit cuts them off.
        _model.Notes = $$"""{"events":"Talk.","facts":["Mr. Gull owns the docks. (Note: let me check that again.)", "{{new string('x', 199)}}"]}""";
        Assert.Equal(["Mr. Gull owns the docks."], (await Summarizer.UpdateAsync(_model, new(), "Mira", "Peter", new(), talk, 100, Ct))!.Facts);

        // The fake model answers the merge with the same text, so here the oldest facts have to go.
        await AddAsync("""{"events":"Fourth.","facts":["One a b c d e f.","Two a b c d e f.","Three a b c d e f."]}""");
        Assert.InRange(FakeModel.Count(notes.ToString()), 1, 28);
        Assert.Equal("Three a b c d e f.", notes.Facts[^1]);
    }

    [Fact]
    public async Task Place_IsNotedWhenTheyMove_AndCountsUntilTheUserChangesTheScenario()
    {
        const string couch = "{{char}} is on the couch.";
        IReadOnlyList<ChatMessage> talk = [new(ChatRole.User, "Hello.")];
        async Task<ConversationNotes> AddAsync(ConversationNotes notes, string place, string scenario = couch)
        {
            _model.Notes = $$"""{"events":"They talked.","facts":[],"place":"{{place}}"}""";
            return (await Summarizer.UpdateAsync(_model, new SamplerSettings(), "Mira", "Peter", notes, talk, 100, Ct, scenario))!;
        }

        var notes = await AddAsync(new(), "Mira and Peter are on the beach.");
        Assert.Contains("Where they were before: Mira is on the couch.", _model.Summarized[^1]);
        Assert.Equal("Mira and Peter are on the beach.", notes.FindPlace(couch));

        // Nothing was said about it, or the engine stopped within a word.
        notes = await AddAsync(await AddAsync(notes, ""), new string('x', 200));
        Assert.Contains("Where they were before: Mira and Peter are on the beach.", _model.Summarized[^1]);
        Assert.Equal("Mira and Peter are on the beach.", notes.FindPlace(couch));

        Assert.Equal("", notes.FindPlace("{{char}} is on a ship."));
        notes = await AddAsync(notes, "", "{{char}} is on a ship.");
        Assert.Contains("Where they were before: Mira is on a ship.", _model.Summarized[^1]);
        Assert.Equal("", notes.FindPlace("{{char}} is on a ship."));

        // Half sentences would stay in the notes for good.
        _model.Notes = $$"""{"events":"They met. {{new string('x', 390)}}","facts":[],"place":""}""";
        Assert.Equal(["They met."], (await Summarizer.UpdateAsync(_model, new(), "Mira", "Peter", new(), talk, 100, Ct))!.Events);
    }

    [Fact]
    public async Task NarrationTurnedOff_IsAlsoTakenOutOfWhatTheModelSees()
    {
        var memory = Create();
        await SayAsync(memory, 1, "*waves* Hi.");
        await memory.AddAsync(new ChatMessage(ChatRole.Assistant, "*She looks up.* Hello."), Ct);
        await SayAsync(memory, 2, "Well?");
        Assert.Equal(["*waves* Hi.", "Hello.", "Well?"], (await memory.BuildPromptAsync(Ct)).Skip(1).Select(m => m.Text));

        await memory.ChangeCharacterAsync(Mira with { Narrates = true });
        Assert.Equal("*She looks up.* Hello.", (await memory.BuildPromptAsync(Ct))[2].Text);
        Assert.Equal("*She looks up.* Hello.", memory.Messages[1].Text);
    }

    [Fact]
    public void TooMuchLore_KeepsWhatWasMentionedLast()
    {
        var lore = new ActiveLore(Mira with
        {
            Lore = [new() { Keys = ["a"], Text = "AAAA" }, new() { Keys = ["b"], Text = "BBBB" }, new() { Keys = ["c"], Text = "CCCC" }, new() { Keys = ["zebra"], Text = "never" }],
        });
        lore.Add("b and c");
        lore.Add("a");
        lore.Add("c");

        Assert.Equal(["AAAA", "BBBB", "CCCC"], lore.GetTexts());
        Assert.Equal(["AAAA", "CCCC"], lore.GetTexts(10));
    }

    private static List<ChatMessage> Talk(int turns) => [.. Enumerable.Range(1, turns).SelectMany(t => new[]
    {
        new ChatMessage(ChatRole.User, Line(t, "u")), new ChatMessage(ChatRole.Assistant, Line(t, "a")),
    })];

    /// <summary>One token is one word. Refuses prompts that are too long, like the real server.</summary>
    internal sealed class FakeModel : ILlmEngine
    {
        public List<string> Summarized { get; } = [];

        public string Notes { get; set; } = """{"events":"Summary of what happened.","facts":["Fact."]}""";

        public int ContextLimit { get; set; } = Context;

        public volatile bool Hang;

        /// <summary>Ends the hanging.</summary>
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Exception? Failure { get; set; }

        public static int Count(string text) => text.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Length;

        public Task<int> CountTokensAsync(string text, CancellationToken ct) => Task.FromResult(Count(text));

        public async Task<string> WriteJsonAsync(IReadOnlyList<ChatMessage> messages, string schema, SamplerSettings sampler, CancellationToken ct)
        {
            Started.TrySetResult();
            await Task.Yield();
            if (Hang)
            {
                await Continue.Task.WaitAsync(ct);
            }

            if (Failure is { } failure)
            {
                throw failure;
            }

            Summarized.Add(messages[^1].Text);
            Assert.True(SizeOf(messages) + sampler.MaxReplyTokens <= ContextLimit, "The summary itself does not fit.");
            return Notes;
        }

        public async IAsyncEnumerable<string> StreamReplyAsync(
            IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            yield return "Word";
        }

        public Task LoadAsync(LlmOptions options, CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
