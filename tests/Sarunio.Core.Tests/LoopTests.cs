using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;

namespace Sarunio.Core.Tests;

/// <summary>What keeps a conversation from getting stuck, and narration from standing in every answer.</summary>
[Collection(RealModels.Name)]
public sealed class LoopTests
{
    private const string Wipes = "*Mira leans on the counter and wipes a glass.*";
    private const string Asks = "So tell me, what brings you to my little tavern tonight?";

    private static readonly Character Mira = new() { Id = "mira", Name = "Mira" };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ChatMessage User(string text) => new(ChatRole.User, text);

    private static ChatMessage Assistant(string text) => new(ChatRole.Assistant, text);

    [Fact]
    public void Names_AreFoundInsideSentences_TheKnownOnesFirst()
    {
        var names = KnownNames.Find(
            ["The rain falls. Elias Thornbury-Vance left the Heron. Quiet now, says I.", "Later she met Wilhelmina and Tom. And Wilhelmina laughed."], "Old Tom Bērziņš", "Peter");

        Assert.Equal(["Old", "Tom", "Bērziņš", "Peter", "Wilhelmina", "Elias", "Heron", "Thornbury", "Vance"], names);
    }

    [Fact]
    public void Names_InALanguageThatWritesEveryNounLarge_AreOnlyTheKnownOnes_AndNeverTooMany()
    {
        Assert.Equal(["Mira"], KnownNames.Find(["Der alte Mann stellt den Krug auf den Tisch, nimmt das Tuch und wischt die Gläser neben dem Ofen und der Lampe."], "Mira"));
        var many = string.Join(' ', Enumerable.Range(0, 60).Select(i => $"then we all went on to see the town of X{new string((char)('a' + (i % 26)), 2 + (i / 26))} again"));
        Assert.Equal(KnownNames.Most, KnownNames.Find([many], "Mira").Count);
    }

    [Fact]
    public void Names_AreNotLookedFor_WithoutDry_AndNeverStored()
    {
        Assert.Empty(KnownNames.Protect(new SamplerSettings { Dry = 0 }, [User("We met Elias there.")], "Mira").Names);
        var sampler = KnownNames.Protect(new SamplerSettings(), [User("We met Elias there.")], "Mira");
        Assert.Equal(["Mira", "Elias"], sampler.Names);
        Assert.DoesNotContain("Elias", JsonStore.Serialize(sampler));
    }

    [Fact]
    public void Passages_AreLeftOutFromTheThirdTimeOn()
    {
        ChatMessage[] messages =
        [
            User("Hi."), Assistant($"{Wipes} Quiet nights are the best ones here. {Asks}"),
            User("Hm."), Assistant($"{Wipes} You do not say very much, do you? {Asks}"),

            // Almost the same words count as the same.
            User("Okay."), Assistant($"*Mira leans on the counter and wipes the glass.* Yes, of course. The harbour sleeps early on such days. {Asks}"),
            User("Right."), Assistant($"{Wipes} {Asks}"),
            User("And now?"),
        ];

        var sent = RepeatedPassages.LeaveOut(messages, 0);

        Assert.Equal(messages[..5], sent.Take(5));
        Assert.Equal("Yes, of course. The harbour sleeps early on such days.", sent[5].Text);
        Assert.Equal(("Right.", "", "And now?"), (sent[6].Text, sent[7].Text, sent[8].Text));

        // The engine has read the earlier ones already, so nothing that comes later may change them.
        for (var count = 1; count < messages.Length; count++)
        {
            Assert.Equal(sent.Take(count), RepeatedPassages.LeaveOut(messages[..count], 0));
            Assert.Equal(sent.Skip(count), RepeatedPassages.LeaveOut(messages, count));
        }
    }

    [Fact]
    public void ShortSentences_AndWhatTheUserSays_MayComeAgain()
    {
        ChatMessage[] messages = [.. Enumerable.Range(0, 6).SelectMany(_ => new[] { User("Tell me what you see out there now."), Assistant("Yes, of course. *smiles*") })];
        Assert.Equal(messages, RepeatedPassages.LeaveOut(messages, 0));
    }

    [Fact]
    public async Task Prompt_LeavesThemOut_ButTheConversationKeepsThem()
    {
        var memory = new ConversationMemory(Mira with { Narrates = true }, "Peter", new ConversationMemoryTests.FakeModel(), new SamplerSettings(), 4096);
        for (var i = 0; i < 4; i++)
        {
            await memory.AddAsync(User($"Line {i}"), Ct);
            await memory.AddAsync(Assistant($"{Wipes} Answer {i}."), Ct);
        }

        await memory.AddAsync(User("Well?"), Ct);
        var prompt = await memory.BuildPromptAsync(Ct);

        Assert.Equal([$"{Wipes} Answer 0.", $"{Wipes} Answer 1.", "Answer 2.", "Answer 3."], prompt.Where(m => m.Role == ChatRole.Assistant).Select(m => m.Text));
        Assert.Equal(4, memory.Messages.Count(m => m.Text.Contains(Wipes, StringComparison.Ordinal)));
        Assert.Equal(["Mira", "Peter"], memory.Names);
    }

    [Fact]
    public void NarrationNowAndThen_IsFollowedByTwoAnswersWithout()
    {
        var sometimes = Mira.With(NarrationAmount.Sometimes);
        List<ChatMessage> said = [User("Hi.")];
        bool IsPlain(Character character) => PlainAnswers.IsNext(character, said);
        Assert.False(IsPlain(sometimes));

        said.AddRange([Assistant("[warm] *She hands you a plate.* Here."), User("Thanks.")]);
        Assert.Equal((true, false, false), (IsPlain(sometimes), IsPlain(Mira.With(NarrationAmount.Always)), IsPlain(Mira)));
        said.AddRange([Assistant("You are *very* welcome."), User("Hm.")]);
        Assert.True(IsPlain(sometimes));

        // Something happens, so the character may do something too.
        said[^1] = User(Happening.Write("a glass falls"));
        Assert.False(IsPlain(sometimes));
        said[^1] = User("Hm.");
        said.AddRange([Assistant("Good night."), User("Night.")]);
        Assert.False(IsPlain(sometimes));
    }

    [Theory]
    [InlineData("*She looks up.* Oh, it is you. *The door creaks.* Come in.", "Oh, it is you. Come in.")]
    [InlineData("[warm] *She smiles at you.* Hello there.", "[warm] Hello there.")]
    [InlineData("Come in.\nSit down. *She points at a chair.*", "Come in.\nSit down.")]
    [InlineData("I waited all day.", "I waited all day.")]
    [InlineData("*She only nods.*", "*She only nods.*")]
    [InlineData("[sad] *She only nods.*", "[sad] *She only nods.*")]
    public async Task PlainAnswer_KeepsOnlyWhatIsSaid_HoweverItArrives(string written, string expected)
    {
        for (var size = 1; size <= written.Length; size += 3)
        {
            var pieces = written.Chunk(size).Select(c => new string(c)).ToAsyncEnumerable();
            Assert.Equal(expected, string.Concat(await PlainAnswers.LeaveOutNarrationAsync(pieces, Ct).ToListAsync(Ct)));
        }
    }

    [Fact]
    public async Task Prompt_AsksForAPlainAnswer_OnlyWhenOneIsDue_AndNeverInTheCharactersOwnWords()
    {
        const string Note = "describe nothing";
        var memory = new ConversationMemory(Mira.With(NarrationAmount.Sometimes), "Peter", new ConversationMemoryTests.FakeModel(), new SamplerSettings(), 4096);
        await memory.AddAsync(User("Hi."), Ct);
        var prompt = await memory.BuildPromptAsync(Ct);
        Assert.Contains("Only when something really happens", prompt[0].Text);
        Assert.DoesNotContain(Note, prompt[^1].Text);

        await memory.AddAsync(Assistant("*Mira slides a plate over.* Eat."), Ct);
        Assert.DoesNotContain(await memory.BuildPromptAsync(Ct), m => m.Text.Contains(Note, StringComparison.Ordinal));
        Assert.Contains(Note, (await memory.BuildGoingOnAsync(Ct))[^1].Text);
        await memory.AddAsync(User("Thanks."), Ct);
        Assert.Contains(Note, (await memory.BuildPromptAsync(Ct))[^1].Text);
    }

    /// <summary>Eight times the same answer. Without what this file tests, the 2B copied it in 17 of 17 answers, and the 9B in 5 of 7.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_GetsOutOfALoop()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        var sampler = entry.Sampler ?? new SamplerSettings();
        var mira = Mira with { Narrates = true, Persona = "{{char}} runs a small tavern at the harbour.", Scenario = "A rainy evening. Only a few guests are left." };
        var memory = new ConversationMemory(mira, "Peter", engine, sampler, 8192) { AnswerSentences = 4 };
        string[] middle = ["Quiet nights are the best ones.", "You do not say much, do you?", "I have seen many quiet men come and go.", "The rain keeps the loud ones at home.", "Silence suits this place."];
        foreach (var line in middle)
        {
            await memory.AddAsync(User("Hm."), Ct);
            await memory.AddAsync(Assistant($"{Wipes} {line} {Asks}"), Ct);
        }

        for (var i = 0; i < 4; i++)
        {
            await memory.AddAsync(User("Okay."), Ct);
            var prompt = await memory.BuildPromptAsync(Ct);
            var reply = string.Concat(await engine.StreamReplyAsync(prompt, KnownNames.Protect(sampler, prompt, memory.Names), Ct).ToListAsync(Ct)).Trim();
            await memory.AddAsync(Assistant(reply), Ct);
            TestContext.Current.TestOutputHelper!.WriteLine(reply);
            Assert.False(reply.Contains(Wipes, StringComparison.Ordinal) && reply.Contains(Asks, StringComparison.Ordinal), reply);
        }
    }
}
