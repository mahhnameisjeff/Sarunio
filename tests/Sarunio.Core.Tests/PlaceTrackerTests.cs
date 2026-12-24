using System.Runtime.CompilerServices;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Tests;

public class PlaceTrackerTests
{
    private const string Sofa = "{{char}} is on the couch in the living room, TV on.";
    private const string Told = "(Where Emma and Peter are now: at the beach.)\n\n";

    private static readonly Character Emma = new() { Id = "emma", Name = "Emma", Persona = "{{char}} studies.", Scenario = Sofa };

    private readonly Guide _model = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ConversationMemory Create(Character? character = null, SavedConversation? saved = null, bool tracks = true, int context = 8192) =>
        new(character ?? Emma, "Peter", _model, new SamplerSettings { Temperature = 0.8, Dry = 0.5 }, context, saved: saved) { TracksPlace = tracks };

    private static ChatMessage User(string text) => new(ChatRole.User, text);

    private static ChatMessage Reply(string text) => new(ChatRole.Assistant, text);

    private static async Task TalkAsync(ConversationMemory memory, string user, string reply)
    {
        await memory.AddAsync(User(user), Ct);
        await memory.AddAsync(Reply(reply), Ct);
        memory.NotePlace();
        await memory.WaitForTidyingAsync(Ct);
    }

    private static async Task<IReadOnlyList<ChatMessage>> AskAsync(ConversationMemory memory, string user)
    {
        await memory.AddAsync(User(user), Ct);
        return await memory.BuildPromptAsync(Ct);
    }

    [Fact]
    public async Task AfterAMove_ThePlaceStandsRightBeforeTheLatestWords_AndIsNotKept()
    {
        var memory = Create();
        await TalkAsync(memory, "Let's drive to the beach.", "Here we are!");
        Assert.Equal(Told + "What do you see?", (await AskAsync(memory, "What do you see?"))[^1].Text);

        await memory.AddAsync(Reply("Water."), Ct);
        memory.NotePlace();
        await memory.WaitForTidyingAsync(Ct);
        var next = await AskAsync(memory, "And now?");
        Assert.Equal(["Let's drive to the beach.", "Here we are!", "What do you see?", "Water.", Told + "And now?"], next.Skip(1).Select(m => m.Text));
        Assert.DoesNotContain(memory.Messages, m => m.Text.Contains("Where Emma"));

        // The start of the prompt stays as it is, or the engine would have to read everything again.
        Assert.Contains("Scene:\nEmma is on the couch", next[0].Text);
    }

    [Fact]
    public async Task ACharacterThatGoesOnByItself_KnowsThePlaceToo_AndIsAskedAboutAfterwards()
    {
        var memory = Create();
        await TalkAsync(memory, "Let's drive to the beach.", "Here we are!");
        Assert.StartsWith(Told + PromptBuilder.Silence("Peter"), (await memory.BuildGoingOnAsync(Ct))[^1].Text);

        await memory.AddAsync(Reply("Come, the water is warm."), Ct);
        memory.NotePlace();
        await memory.WaitForTidyingAsync(Ct);
        Assert.Equal(2, _model.Asked.Count);
        Assert.Contains("Then they said:\nEmma: Come, the water is warm.\n", _model.Asked[^1][^1].Text);
        Assert.Equal(Told + "Wait!", (await AskAsync(memory, "Wait!"))[^1].Text);
    }

    [Theory]
    [InlineData("the living room")]
    [InlineData("Emma and Peter are still on the couch")]
    public async Task WhoeverStays_GetsTheSamePromptAsWithoutTracking(string place)
    {
        _model.Place = _ => place;
        var (tracked, plain) = (Create(), Create(tracks: false));
        foreach (var memory in new[] { tracked, plain })
        {
            await TalkAsync(memory, "How were your exams?", "Awful.");
        }

        Assert.Equal(await AskAsync(plain, "Why?"), await AskAsync(tracked, "Why?"));
        Assert.Single(_model.Asked);
    }

    [Fact]
    public async Task TheQuestionsOnlyGrow_SoTheEngineReadsOnlyWhatIsNew()
    {
        var memory = Create();
        await memory.AddAsync(Reply("Hey you!"), Ct);
        await TalkAsync(memory, "How are you?", "Fine.");
        await TalkAsync(memory, "Let's drive to the beach.", "Here we are!");
        await TalkAsync(memory, "*It starts to rain.*", "Oh no!");

        Assert.Equal(
            "Where they were: Emma is on the couch in the living room, TV on.\n\nThen they said:\nEmma: Hey you!\nPeter: How are you?\nEmma: Fine.\n\nWhere are Emma and Peter now?",
            _model.Asked[0][^1].Text);
        Assert.StartsWith("Then they said:\nPeter: Let's drive to the beach.\nEmma: Here we are!\n\n", _model.Asked[1][^1].Text);
        Assert.Contains("It starts to rain.", _model.Asked[2][^1].Text);
        foreach (var (before, after) in _model.Asked.Zip(_model.Asked.Skip(1)))
        {
            Assert.Equal(before, after.Take(before.Count));
            Assert.Equal(before.Count + 2, after.Count);
        }

        Assert.Equal("""{"place":"at the beach"}""", _model.Asked[2][^2].Text);
        Assert.DoesNotContain("{", _model.Asked[0][0].Text);
        Assert.All(_model.Samplers, s => Assert.Equal((0, 0), (s.Temperature, s.Dry)));
    }

    [Fact]
    public async Task NothingIsAsked_WithoutASceneOrBeforeTheUserHasSpokenOrWhenItIsOff()
    {
        var greeted = Create();
        await greeted.AddAsync(Reply("Hey you!"), Ct);
        greeted.NotePlace();
        await greeted.WaitForTidyingAsync(Ct);

        // Whether the character comes along is still open.
        await greeted.AddAsync(User("Let's drive to the beach."), Ct);
        greeted.NotePlace();
        await greeted.WaitForTidyingAsync(Ct);

        await TalkAsync(Create(Emma with { Scenario = " " }), "Let's drive to the beach.", "Here we are!");
        await TalkAsync(Create(tracks: false), "Let's drive to the beach.", "Here we are!");
        Assert.Empty(_model.Asked);
    }

    [Fact]
    public async Task APlaceThatMayBeOutOfDate_IsNotTold_AndTheNextQuestionIsAboutAllThatWasMissed()
    {
        var memory = Create();
        await TalkAsync(memory, "Let's drive to the beach.", "Here we are!");
        await memory.AddAsync(User("Let's go home."), Ct);
        await memory.AddAsync(Reply("Home at last."), Ct);
        _model.Hangs = true;
        memory.NotePlace();
        Assert.Equal("What do you see?", (await AskAsync(memory, "What do you see?"))[^1].Text);

        _model.Hangs = false;
        await memory.AddAsync(Reply("The TV."), Ct);
        memory.NotePlace();
        await memory.WaitForTidyingAsync(Ct);
        Assert.StartsWith("Then they said:\nPeter: Let's go home.\nEmma: Home at last.\nPeter: What do you see?\nEmma: The TV.\n", _model.Asked[^1][^1].Text);
    }

    [Fact]
    public async Task WhatWasTakenBack_AndAnotherScenario_AreForgotten()
    {
        _model.Place = asked => asked.Contains("pizza") ? "in a pizzeria" : "at the beach";
        var memory = Create();
        await TalkAsync(memory, "Let's drive to the beach.", "Here we are!");
        await TalkAsync(memory, "I want pizza.", "After you!");
        Assert.Contains("now: in a pizzeria.", (await AskAsync(memory, "And now?"))[^1].Text);

        await memory.TakeBackAsync();
        await memory.TakeBackAsync();
        Assert.Equal(Told + "And now?", (await AskAsync(memory, "And now?"))[^1].Text);

        await memory.ChangeCharacterAsync(Emma with { Changes = ["{{char}} has blonde hair."] });
        Assert.Equal(Told + "And now?", (await memory.BuildPromptAsync(Ct))[^1].Text);
        await memory.ChangeCharacterAsync(Emma with { Scenario = "{{char}} is on the moon." });
        Assert.Equal("And now?", (await memory.BuildPromptAsync(Ct))[^1].Text);
    }

    [Fact]
    public async Task ALongConversation_IsReadInSteps_ThatNeverGetTooLong()
    {
        var talk = Enumerable.Range(1, 200).SelectMany(i => new[] { User($"Question {i} " + new string('x', 60)), Reply($"Answer {i} " + new string('y', 90)) }).ToList();
        talk[20] = User("Now we drive to the beach.");
        talk.Add(User("A very long story: " + new string('z', 20_000)));
        talk.Add(Reply("Oh."));
        _model.Place = asked => asked.Contains("to the beach") || asked.Contains("were: at the beach") || _model.Asked[^1].Any(m => m.Text.Contains("\"at the beach\"")) ? "at the beach" : "living room";
        var memory = Create(saved: new SavedConversation(1, talk));
        memory.NotePlace();
        await memory.WaitForTidyingAsync(Ct);

        Assert.All(_model.Asked, a => Assert.InRange(a.Where(m => m.Role == ChatRole.User).Sum(m => m.Text.Length), 1, 9000));
        Assert.Contains(_model.Asked, a => a[1].Text.StartsWith("Where they were: at the beach\n"));
        for (var i = 1; i <= 200; i++)
        {
            Assert.Single(_model.Asked, a => i == 11 ? a[^1].Text.Contains("Answer 11 ") : a[^1].Text.Contains($"Question {i} "));
        }

        Assert.StartsWith(Told, (await AskAsync(memory, "And now?"))[^1].Text);
    }

    [Fact]
    public async Task AfterTheNotes_TheirPlaceIsWhereItGoesOn()
    {
        var notes = new ConversationNotes { Events = ["They drove off."], Place = "Emma and Peter are at the beach.", PlaceSince = Sofa };
        var memory = Create(saved: new SavedConversation(1, [User("Old words."), Reply("Old answer.")]) { Notes = notes, SummarizedCount = 2 });
        await TalkAsync(memory, "Nice here.", "Very.");
        Assert.StartsWith("Where they were: Emma and Peter are at the beach.\n\nThen they said:\nPeter: Nice here.", _model.Asked[0][^1].Text);

        // The instructions say it already.
        Assert.Equal("And now?", (await AskAsync(memory, "And now?"))[^1].Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("""{"place":"at the be""")]
    [InlineData("""{"place":" "}""")]
    [InlineData("""{"other":"at the beach"}""")]
    public async Task WithoutAUsableAnswer_TheyAreWhereTheyWere(string answer)
    {
        var memory = Create();
        await TalkAsync(memory, "Let's drive to the beach.", "Here we are!");
        _model.Answer = answer;
        await TalkAsync(memory, "Nice here.", "Very.");
        Assert.StartsWith(Told, (await AskAsync(memory, "And now?"))[^1].Text);
    }

    [Fact]
    public async Task AnEngineThatFails_DoesNotEndTheConversation()
    {
        _model.Fails = true;
        var memory = Create();
        await TalkAsync(memory, "Let's drive to the beach.", "Here we are!");
        Assert.Equal("And now?", (await AskAsync(memory, "And now?"))[^1].Text);
    }

    [Fact]
    public async Task InAScene_EverybodyIsNamed()
    {
        var cast = Cast.Of(new Scene { Id = "scene:test", CharacterIds = ["emma", "mira"], Setting = "Everybody is on the couch." }, [Emma, Emma with { Id = "mira", Name = "Mira" }]);
        var memory = new ConversationMemory(cast, "Peter", _model, new SamplerSettings(), 8192) { TracksPlace = true };
        await memory.AddAsync(User("Let's drive to the beach."), Ct);
        await memory.AddAsync(Reply("Here we are!") with { By = new Participant("mira", "Mira") }, Ct);
        memory.NotePlace();
        await memory.WaitForTidyingAsync(Ct);
        Assert.Contains("\nMira: Here we are!\n\nWhere are Emma, Mira and Peter now?", _model.Asked[0][^1].Text);

        await memory.AddAsync(User("What do you see?"), Ct);
        Assert.StartsWith("(Where Emma, Mira and Peter are now: at the beach.)\n\nWhat do you see?\n\n(", (await memory.BuildSceneTurnAsync(Ct)).Prompt[^1].Text);
    }

    [Theory]
    [InlineData("living room", true)]
    [InlineData("Emma's living room", true)]
    [InlineData("The Couch, with the TV on", true)]
    [InlineData("the kitchen", false)]
    [InlineData("a room in a hotel", false)]
    [InlineData("in their car", false)]
    [InlineData("NY", false)]
    public void ThePlaceOfTheScene_IsKnownInOtherWordsToo(string place, bool isIn) =>
        Assert.Equal(isIn, PlaceTracker.IsIn(place, "Emma is on the couch in the living room with a scarf, TV on.", "Emma and Peter"));

    /// <summary>A model that is asked for the place, and for nothing else.</summary>
    private sealed class Guide : ILlmEngine
    {
        public List<IReadOnlyList<ChatMessage>> Asked { get; } = [];

        public List<SamplerSettings> Samplers { get; } = [];

        public Func<string, string> Place { get; set; } = _ => "at the beach";

        /// <summary>Instead of <see cref="Place"/>.</summary>
        public string? Answer { get; set; }

        public volatile bool Hangs;

        public bool Fails { get; set; }

        public async Task<string> WriteJsonAsync(IReadOnlyList<ChatMessage> messages, string schema, SamplerSettings sampler, CancellationToken ct)
        {
            if (Hangs)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            if (Fails)
            {
                throw new EngineException("Broken.");
            }

            Asked.Add(messages);
            Samplers.Add(sampler);
            return Answer ?? $$"""{"place":"{{Place(messages[^1].Text)}}"}""";
        }

        public async IAsyncEnumerable<string> StreamReplyAsync(IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            yield return "Word";
        }

        public Task<int> CountTokensAsync(string text, CancellationToken ct) => Task.FromResult(1);

        public Task LoadAsync(LlmOptions options, CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
