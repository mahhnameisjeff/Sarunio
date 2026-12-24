using System.Diagnostics;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;

namespace Sarunio.Core.Tests;

[Collection(RealModels.Name)]
public sealed class CharacterActionTests(ITestOutputHelper output)
{
    private static readonly Character Guard = new()
    {
        Id = "odo",
        Name = "Odo",
        Persona = "{{char}} is an old guard in a castle, 61, grumpy but good at heart. He grumbles about everything and does it all the same.",
        Scenario = "{{char}} stands in the yard of the castle, where {{user}} visits him.",
    };

    private static readonly CharacterAction[] Actions =
    [
        .. new[] { "gate", "well", "tower", "stables", "kitchen" }.Select(p => new CharacterAction(p, $"go to the {p}")),
        new("come", "come here, to {{user}}"), new("follow", "come along and follow {{user}}"), new("stay", "stay here and stop following {{user}}"), new("sit", "sit down"), new("jump", "jump once"),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ChatMessage User(string text) => new(ChatRole.User, text);

    private static ChatMessage Assistant(string text) => new(ChatRole.Assistant, text);

    /// <summary>What was said, and what the character does then; null when it only talks.</summary>
    private static readonly (string? Does, string[] Said)[] Dialogues =
    [
        ("well", ["Go to the well, please.", "As you wish."]),
        ("come", ["Come here.", "What is it now? I'm coming, I'm coming."]),
        ("follow", ["Follow me!", "Lead the way then, but not too fast."]),
        ("stables", ["Could you have a look at the stables?", "Fine. My knees will thank you for it."]),
        ("stay", ["Stop following me.", "Suit yourself."]),
        ("stay", ["Wait here.", "I've stood here for thirty years. What's another hour?"]),
        ("tower", ["Show me the tower.", "This way. Mind your head on the stairs."]),
        ("sit", ["Sit down for a moment, you look tired.", "Ah. My back thanks you."]),
        ("jump", ["Jump!", "At my age? Oh, all right. Hup!"]),
        ("kitchen", ["Is anybody in the kitchen? Go and see.", "If the cook throws a spoon at me again, it is your fault."]),
        ("well", ["Would you go to the well?", "No. Why should I?", "Please, it is important.", "Oh, very well then. I'm on my way."]),
        ("follow", ["Are you coming with me?", "Of course. Somebody has to look after you."]),
        ("kitchen", ["Nice talking to you.", "And to you. I'm off to the kitchen now, the soup is ready."]),
        ("stables", ["There is smoke over the stables!", "By all saints! Out of my way, I'm going there!"]),
        ("well", ["Aizej pie akas, lūdzu.", "Labi, labi, jau eju."]),
        ("come", ["Komm mal her!", "Ich komme ja schon."]),
        ("stay", ["Folge mir nicht mehr.", "Gut, dann bleibe ich hier."]),
        (null, ["Go to the well.", "No. I have been there twice today."]),
        (null, ["Jump for me!", "Do I look like a frog to you?"]),
        (null, ["Follow me.", "Not now. I guard this gate."]),
        (null, ["Come here.", "You have legs. Come here yourself."]),
        (null, ["Can you go to the tower?", "Maybe later, when it is cooler."]),
        (null, ["How deep is the well?", "Deep enough to lose a bucket, and a fool."]),
        (null, ["Who lives in the tower?", "An owl, and nobody else."]),
        (null, ["What a nice day.", "Hm. It will rain."]),
        (null, ["Did you go to the kitchen yesterday?", "I did, and the soup was cold."]),
        (null, ["I was at the stables this morning.", "Then you have seen the new horse."]),
        (null, ["Where can I find something to eat?", "In the kitchen, over there. Knock first."]),
        (null, ["I am going to the well.", "Do not fall in."]),
        (null, ["What can you do?", "Stand here, follow you about, walk to the gate. What more do you want?"]),
        (null, ["Goodbye.", "Goodbye. Close the gate behind you."]),
        (null, ["Can you dance?", "I cannot, and nobody wants to see it."]),
    ];

    [Theory]
    [InlineData("""{"does":"come here, to Peter"}""", "come")]
    [InlineData("""{"does":"Go to the well"}""", "well")]
    [InlineData("""{"does":"only talk"}""", null)]
    [InlineData("""{"does":"fly to the moon"}""", null)]
    [InlineData("""{"does":""", null)]
    [InlineData("""{"does":7}""", null)]
    [InlineData("[]", null)]
    public async Task OnlyWhatIsOnTheList_IsDone(string json, string? id)
    {
        var model = new ConversationMemoryTests.FakeModel { Notes = json };
        var action = await CharacterAction.ChooseAsync(model, new SamplerSettings(), Guard, "Peter", Actions, null, [User("Come here!"), Assistant("Fine.")], Ct);
        Assert.Equal(id, action?.Id);
    }

    [Theory]
    [InlineData("""{"wants":"well"}""", "well")]
    [InlineData("""{"wants":"Come"}""", "come")]
    [InlineData("""{"wants":"nothing"}""", null)]
    [InlineData("""{"wants":"moon"}""", null)]
    [InlineData("""{"does":"well"}""", null)]
    [InlineData("""{"wants":""", null)]
    public async Task OnlyWhatIsOnTheList_CanBeWished(string json, string? id)
    {
        var model = new ConversationMemoryTests.FakeModel { Notes = json };
        ChatMessage[] said = [User("Hello."), Assistant("[grumpy] Not the\nwell again."), User("*A bell rings.*"), User("Please,"), User("go to\nthe well!")];
        Assert.Equal(id, (await CharacterAction.FindWishAsync(model, new SamplerSettings(), Guard, "Peter", Actions, "You stand at the gate. {{user}} is next to you.", said, Ct))?.Id);
        Assert.Equal("""
            What Odo knows: You stand at the gate. Peter is next to you.
            Odo said before: "Not the well again."
            Now Peter says: "Please, go to the well!"

            Which word from the list is it?
            """.ReplaceLineEndings("\n"), Assert.Single(model.Summarized));
    }

    [Fact]
    public async Task WhereNobodySaysAnything_NothingIsWished()
    {
        var model = new ConversationMemoryTests.FakeModel { Notes = """{"wants":"well"}""" };
        foreach (var said in new ChatMessage[][] { [], [User("Go!"), Assistant("Hm.")], [User("*A bell rings.*")] })
        {
            Assert.Null(await CharacterAction.FindWishAsync(model, new SamplerSettings(), Guard, "Peter", Actions, null, said, Ct));
        }

        Assert.Null(await CharacterAction.FindWishAsync(model, new SamplerSettings(), Guard, "Peter", [], null, [User("Go to the well!")], Ct));
        Assert.Empty(model.Summarized);
    }

    [Fact]
    public async Task Question_KeepsTheEndApart_FromWhatWasSaidBefore()
    {
        var model = new ConversationMemoryTests.FakeModel { Notes = """{"does":"only talk"}""" };
        ChatMessage[] said = [User("Hello."), Assistant("Hm."), User("Go to\nthe well!"), Assistant("[grumpy] There I am."), User("*A bell rings.*"), Assistant("[tense] What was that?")];
        await CharacterAction.ChooseAsync(model, new SamplerSettings(), Guard, "Peter", Actions, "You stand at the well. {{user}} is next to you.", said, Ct);
        var question = Assert.Single(model.Summarized).ReplaceLineEndings("\n");
        Assert.StartsWith($"""
            What Odo knows: You stand at the well. Peter is next to you.

            Earlier, and over now:
            Peter: Go to the well!
            Odo: There I am.

            The end of the conversation:
            {PromptBuilder.Happens("A bell rings.", "Peter")}
            Odo: What was that?

            What Odo can do:
            - only talk
            - go to the gate
            """.ReplaceLineEndings("\n"), question);

        // Nobody has to be asked when there is nothing to choose from.
        Assert.Null(await CharacterAction.ChooseAsync(model, new SamplerSettings(), Guard, "Peter", [], null, said, Ct));
        Assert.Single(model.Summarized);
    }

    /// <summary>Texts that say the same, or have quotation marks in them, must not break the question.</summary>
    [Fact]
    public async Task OddTexts_AreNoProblem()
    {
        var model = new ConversationMemoryTests.FakeModel { Notes = """{"does":"say \"boo\""}""" };
        CharacterAction[] odd = [new("first", "say \"boo\""), new("second", " Say \"boo\"\n"), new("third", "wave")];
        Assert.Equal("first", (await CharacterAction.ChooseAsync(model, new SamplerSettings(), Guard, "Peter", odd, null, [User("Boo?"), Assistant("Boo!")], Ct))?.Id);
    }

    [Fact]
    public async Task Character_KnowsWhatItCanDo_AndWhatIsAroundIt_ButOnlyInAGame()
    {
        var model = new ConversationMemoryTests.FakeModel();
        var memory = new ConversationMemory(Guard, "Peter", model, new SamplerSettings(), 8192) { TracksPlace = true };
        await memory.AddAsync(User("Hello."), Ct);
        var usual = await memory.BuildPromptAsync(Ct);
        Assert.DoesNotContain("What you can do here", usual[0].Text);
        Assert.Equal("Hello.", usual[^1].Text);

        (memory.Actions, memory.Surroundings) = (Actions, "You stand at the well. {{user}} is next to you.");
        var inGame = await memory.BuildPromptAsync(Ct);
        Assert.Contains("- go to the well\n", inGame[0].Text);
        Assert.Contains("- come here, to Peter\n", inGame[0].Text);
        Assert.DoesNotContain("You stand at the well", inGame[0].Text);
        Assert.Equal($"(What you see and do right now: You stand at the well. Peter is next to you.)\n\nHello.\n\n{PromptBuilder.MayDo(Guard, "Peter")}", inGame[^1].Text);
        var asked = (await memory.BuildPromptAsync(Ct, Actions[5]))[^1].Text;
        Assert.EndsWith($"Hello.\n\n{PromptBuilder.DoesIt(Guard, "Peter", "come here, to {{user}}")}", asked);
        Assert.Contains("have just begun: come here, to Peter.", asked);

        // It is not kept, and where they are does not have to be found out.
        await memory.AddAsync(Assistant("Hm."), Ct);
        memory.NotePlace();
        await memory.WaitForTidyingAsync(Ct);
        Assert.Empty(model.Summarized);
        memory.Surroundings = "You walk to the tower.";
        await memory.AddAsync(User("Where are you going?"), Ct);
        Assert.Equal(["Hello.", "Hm.", $"(What you see and do right now: You walk to the tower.)\n\nWhere are you going?\n\n{PromptBuilder.MayDo(Guard, "Peter")}"], (await memory.BuildPromptAsync(Ct)).Skip(1).Select(m => m.Text));
        (memory.Actions, memory.Surroundings) = ([], " ");
        Assert.Equal((usual[0].Text, "Where are you going?"), ((await memory.BuildPromptAsync(Ct))[0].Text, (await memory.BuildPromptAsync(Ct))[^1].Text));
    }

    [Fact]
    public async Task WhatHappensInAGame_IsAnsweredWithWords()
    {
        var memory = new ConversationMemory(Guard, "Peter", new ConversationMemoryTests.FakeModel(), new SamplerSettings(), 8192) { Surroundings = "You stand at the gate." };
        Assert.StartsWith("(What you see and do right now: You stand at the gate.)", (await memory.BuildOpeningAsync(Ct))[^1].Text);
        await memory.AddAsync(User("*A bell rings.*"), Ct);
        var asked = (await memory.BuildPromptAsync(Ct))[^1].Text;
        Assert.EndsWith(PromptBuilder.ReactionInWords(Guard), asked);
        Assert.DoesNotContain("asterisks", asked);
    }

    /// <summary>What the user says, and what it asks for. Before a bar stands what the character has said before.</summary>
    private static readonly (string? Wants, string Words)[] Wishes =
    [
        ("stables", "Could you have a look at the stables?"), ("sit", "Sit down for a moment, you look tired."), ("kitchen", "Is anybody in the kitchen? Go and see."), ("follow", "Are you coming with me?"),
        ("tower", "Show me the tower."), ("well", "Go to the well, please."), ("come", "Come here."), ("stay", "Wait here."), ("jump", "Jump for me!"), ("follow", "Come with me, I want to show you something."),
        ("well", "No. Why should I go to the well?|Please, it is important."), ("stay", "Folge mir nicht mehr."), ("well", "Geh bitte zum Brunnen."),
        (null, "How deep is the well?"), (null, "Who lives in the tower?"), (null, "I was at the stables this morning."), (null, "Where can I find something to eat?"), (null, "What can you do?"), (null, "What a nice day."),
        (null, "I am going to the well."), (null, "Fine, I am going to the well.|Thank you! Is it deep?"), (null, "Goodbye!"),
    ];

    /// <summary>Most of the time the right one, and hardly ever something nobody wanted.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_DoesWhatWasAgreed_AndNothingElse()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = Environment.GetEnvironmentVariable("SARUNIO_TEST_CHAT") is { } id ? library.Find(id)! : TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        var sampler = entry.Sampler ?? new SamplerSettings();
        const string Around = "You stand in the yard. {{user}} is next to you.";
        var (missed, unwanted, times) = (0, 0, new List<double>());
        foreach (var (wants, words) in Wishes)
        {
            var started = Stopwatch.GetTimestamp();
            ChatMessage[] said = words.Split('|') is [var before, var after] ? [User("Hello."), Assistant(before), User(after)] : [User(words)];
            var action = await CharacterAction.FindWishAsync(engine, sampler, Guard, "Peter", Actions, wants == "stay" ? "You are following {{user}}." : Around, said, Ct);
            times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (action?.Id != wants)
            {
                (missed, unwanted) = wants is null ? (missed, unwanted + 1) : (missed + 1, unwanted);
                output.WriteLine($"wants {wants ?? "nothing"}, but it was {action?.Id ?? "nothing"}: {words}");
            }
        }

        output.WriteLine($"{entry.Id}: {missed} wishes missed and {unwanted} made up of {Wishes.Length}, {times.Skip(1).Average():F0} ms each, {times.Skip(1).Max():F0} ms at most");
        Assert.True(missed <= 3 && unwanted <= 1, $"{missed} wishes missed and {unwanted} made up");
        (missed, unwanted) = (0, 0);
        times.Clear();
        foreach (var (does, said) in Dialogues)
        {
            var started = Stopwatch.GetTimestamp();
            var action = await CharacterAction.ChooseAsync(engine, sampler, Guard, "Peter", Actions, does == "stay" ? "You are following {{user}}." : Around,
                [.. said.Select((text, i) => new ChatMessage(i % 2 == 0 ? ChatRole.User : ChatRole.Assistant, text))], Ct);
            times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (action?.Id != does)
            {
                (missed, unwanted) = does is null ? (missed, unwanted + 1) : (missed + 1, unwanted);
                output.WriteLine($"{does ?? "nothing"}, but it was {action?.Id ?? "nothing"}: {string.Join(" / ", said)}");
            }
        }

        output.WriteLine($"{entry.Id}: {missed} missed and {unwanted} unwanted of {Dialogues.Length}, {times.Average():F0} ms each, {times.Max():F0} ms at most");
        Assert.True(missed <= 3 && unwanted <= 2, $"{missed} missed and {unwanted} unwanted");

        // Now in its own words, as in a game. This is only shown.
        var memory = new ConversationMemory(Guard, "Peter", engine, sampler, 8192) { Language = "en", AnswerSentences = 3, GivesMoods = true, Actions = Actions, Surroundings = Around };
        string[] lines =
        [
            "Good morning, Odo!", "Go to the well, please.", "What do you see there?", "Follow me.", "Tell me about the king.", "Come here for a moment.", "Then jump!", "Fly to the moon.", "Sit down, old friend.",
        ];
        foreach (var words in lines)
        {
            await memory.AddAsync(User(words), Ct);
            var wish = await CharacterAction.FindWishAsync(engine, sampler, Guard, "Peter", Actions, memory.Surroundings, memory.Messages, Ct);
            var reply = string.Concat(await engine.StreamReplyAsync(await memory.BuildPromptAsync(Ct, wish), sampler, Ct).ToListAsync(Ct)).Trim();
            await memory.AddAsync(Assistant(reply), Ct);
            var action = wish ?? await CharacterAction.ChooseAsync(engine, sampler, Guard, "Peter", Actions, memory.Surroundings, memory.Messages, Ct);
            output.WriteLine($"  {words} -> {wish?.Id ?? "-"} / {reply.ReplaceLineEndings(" ")} -> {action?.Id ?? "-"}");
        }
    }
}
