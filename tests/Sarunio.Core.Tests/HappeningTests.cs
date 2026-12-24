using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;

namespace Sarunio.Core.Tests;

public sealed class HappeningTests
{
    private static readonly Character Mira = new() { Id = "mira", Name = "Mira" };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ChatMessage User(string text) => new(ChatRole.User, text);

    private static ChatMessage Assistant(string text) => new(ChatRole.Assistant, text);

    [Theory]
    [InlineData("Narration: I spill my drink.", "I spill my drink.")]
    [InlineData("narration, I spill my drink", "I spill my drink")]
    [InlineData("Narration. The lights go out.", "The lights go out.")]
    [InlineData("Narration I spill my drink.", "I spill my drink.")]
    [InlineData("(Action: a dog barks)", "a dog barks")]
    [InlineData("Narrator: a dog barks", "a dog barks")]
    [InlineData("Something happens: a dog barks", "a dog barks")]
    [InlineData("*I spill my drink.*", "I spill my drink.")]
    [InlineData(" *Narration: I spill\nmy *best* drink* ", "I spill my best drink")]
    [InlineData("Narration.", "")]
    [InlineData("Action films are fun.", null)]
    [InlineData("Narrators talk too much.", null)]
    [InlineData("Something happens every day.", null)]
    [InlineData("I like the narration: it is calm.", null)]
    [InlineData("*sits down* Hello.", null)]
    [InlineData("**Stop**", null)]
    [InlineData("**", null)]
    [InlineData("", null)]
    public void CountsOnlyAtTheStart_OrAllInAsterisks(string text, string? what) =>
        Assert.Equal((what is not null, what ?? ""), (Happening.TryRead(text, out var read), read));

    [Fact]
    public void IsKeptInAsterisks_AndFoundAgain()
    {
        Assert.Equal("*I spill my best drink.*", Happening.Write(" I spill\r\nmy *best* drink. "));
        Assert.Equal("I spill my drink.", Happening.Find(User("*I spill my drink.*")));

        // What a character does is its own message, not something the user told.
        Assert.Null(Happening.Find(Assistant("*Mira looks up.*")));
        Assert.Null(Happening.Find(User("*sits down* Hello.")));
    }

    [Fact]
    public void NotesAndPictures_DoNotTakeItForSomethingSaid()
    {
        Assert.Equal("Peter: Hello.", Happening.ToLine("Peter", User("Hello.")));
        var line = Happening.ToLine("Peter", User("*The lights go out.*"));
        Assert.DoesNotContain("Peter: ", line);
        Assert.Contains("The lights go out.", line);
    }

    [Fact]
    public async Task Character_IsToldInANote_AndMayDoSomething_OnlyThen()
    {
        var memory = new ConversationMemory(Mira, "Peter", new ConversationMemoryTests.FakeModel(), new SamplerSettings(), 4096);
        await memory.AddAsync(User("*I spill my drink.*"), Ct);
        var told = PromptBuilder.Happens("I spill my drink.", "Peter");
        Assert.Equal($"{told}\n\n{PromptBuilder.Reaction(Mira)}", (await memory.BuildPromptAsync(Ct))[^1].Text);

        // Later it stands there in the same words, and without the request to react. What the character did stays too,
        // but not what it did in an ordinary answer, because it does not narrate.
        await memory.AddAsync(Assistant("*grabs a towel* Oh no."), Ct);
        await memory.AddAsync(User("Thank you."), Ct);
        await memory.AddAsync(Assistant("*smiles warmly* Sure."), Ct);
        await memory.AddAsync(User("Another one?"), Ct);
        Assert.Equal([told, "*grabs a towel* Oh no.", "Thank you.", "Sure.", "Another one?"], (await memory.BuildPromptAsync(Ct)).Skip(1).Select(m => m.Text));

        // It can be taken back like anything the user said.
        Assert.Equal((0, "*I spill my drink.*"), await memory.TakeBackFromAsync(0));
    }

    [Fact]
    public async Task InAScene_SomebodyReacts_AndNobodyAnswersTheUser()
    {
        var emma = new Character { Id = "emma", Name = "Emma" };
        var cast = Cast.Of(new Scene { Id = Scene.CreateId(), CharacterIds = ["mira", "emma"] }, [Mira, emma]);
        var memory = new ConversationMemory(cast, "Peter", new ConversationMemoryTests.FakeModel(), new SamplerSettings(), 4096);
        await memory.AddAsync(User("*Emma's chair breaks.*"), Ct);
        var (prompt, speakers) = await memory.BuildSceneTurnAsync(Ct);
        Assert.Equal("Emma", speakers[0].Name);
        Assert.Contains("Emma reacts to what just happened", prompt[^1].Text);
        Assert.DoesNotContain("answers Peter", prompt[^1].Text);
        Assert.DoesNotContain(PromptBuilder.Reaction(memory.Character), prompt[^1].Text);
    }

    /// <summary>The example from the first request for this feature. The character notices, and goes on talking as before.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_ReactsToWhatHappens()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        var sampler = (entry.Sampler ?? new SamplerSettings()) with { Temperature = 0 };
        var mira = Mira with { Persona = "{{char}} is a friendly bartender.", Scenario = "A bar in the evening. {{char}} and {{user}} sit at a table with their drinks." };
        var memory = new ConversationMemory(mira, "Peter", engine, sampler, 8192);
        async Task<string> TellAsync(string text)
        {
            await memory.AddAsync(User(text), Ct);
            var reply = string.Concat(await engine.StreamReplyAsync(await memory.BuildPromptAsync(Ct), sampler, Ct).ToListAsync(Ct)).Trim();
            await memory.AddAsync(Assistant(reply), Ct);
            TestContext.Current.TestOutputHelper!.WriteLine($"{text}\n  {reply}");
            return reply;
        }

        await TellAsync("Nice place you have here.");
        Assert.Matches("(?i)spill|glass|drink|towel|napkin|cloth|table|wipe|mess|rag", await TellAsync("*I accidentally spill my drink.*"));
        Assert.DoesNotContain("*", await TellAsync("So, how long have you worked here?"));
    }
}
