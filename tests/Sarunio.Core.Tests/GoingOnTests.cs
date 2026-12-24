using System.Runtime.CompilerServices;
using Microsoft.Extensions.Time.Testing;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

/// <summary>A character that goes on without the user: when it is asked to, and by itself after a silence.</summary>
[Collection(DebugLogTests.Shared)]
public sealed class GoingOnTests : IAsyncLifetime
{
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(20);
    private static readonly Character Mira = new() { Id = "mira", Name = "Mira" };

    private readonly ConversationTests.FakeMic _mic = new();
    private readonly ConversationTests.FakeEngines _engines = new() { Reply = ["Well."] };
    private readonly ConversationTests.FakeOutput _output = new();
    private readonly FakeTimeProvider _time = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<IReadOnlyList<ChatMessage>> _offered = [];
    private ConversationMemory _memory = null!;
    private ConversationLoop _loop = null!;
    private Task _running = Task.CompletedTask;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ChatMessage User(string text) => new(ChatRole.User, text);

    private static ChatMessage Assistant(string text) => new(ChatRole.Assistant, text);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _stop.Dispose();
    }

    private void Start(TimeSpan? goesOnAfter, string greeting = "", bool opensItself = false, bool sendsPictures = false, Cast? cast = null, bool isQuick = false, params ChatMessage[] history)
    {
        var saved = new SavedConversation(1, history);
        var character = Mira with { Greeting = greeting };
        _memory = cast is null
            ? new ConversationMemory(character, "Peter", _engines, new(), 8192, saved: saved) { SendsPictures = sendsPictures, TracksPlace = isQuick }
            : new ConversationMemory(cast, "Peter", _engines, new(), 8192, saved: saved) { Language = "en" };
        _loop = new ConversationLoop(new ConversationParts
        {
            Character = _memory.Character,
            Cast = cast,
            UserName = "Peter",
            Listener = new Listener(_mic, _engines, new ListeningSettings { EndOfSpeechDelay = TimeSpan.FromMilliseconds(200) }),
            SpeechToText = _engines,
            Language = "en",
            Chat = _engines,
            Sampler = new(),
            Voice = _engines,
            VoiceId = "v",
            Speaker = new Speaker(_output),
            Memory = _memory,
            OpensItself = opensItself,
            Time = _time,
        })
        { GoesOnAfter = goesOnAfter };
        _loop.PictureOffered += _offered.Add;
        _running = _loop.RunAsync(_stop.Token);
    }

    private async Task Until(Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string what = "")
    {
        for (var i = 0; !condition(); i++)
        {
            Assert.False(_running.IsFaulted, _running.Exception?.ToString());
            Assert.True(i < 2000, $"Never happened: {what}. State {_loop.State}, {_memory.Messages.Count} messages");
            await Task.Delay(5, Ct);
        }
    }

    private Task UntilQuietWith(int messages) => Until(() => _memory.Messages.Count == messages && _loop.State == ConversationState.Idle, $"{messages} messages");

    /// <summary>What the loop was given before is dealt with once it has answered this.</summary>
    private async Task StaysAtAsync(int messages)
    {
        _loop.Say("Still there?");
        await UntilQuietWith(messages + 2);
        Assert.Equal("Still there?", _memory.Messages[messages].Text);
    }

    [Fact]
    public async Task Character_GoesOn_WhenItIsTold_AndSeesThatTheUserWasQuiet()
    {
        Start(goesOnAfter: null);
        _loop.Say("Hello.");
        await UntilQuietWith(2);
        _loop.GoOn();
        await UntilQuietWith(3);
        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.Assistant], _memory.Messages.Select(m => m.Role));
        Assert.Equal(["Hello.", "Well.", $"{PromptBuilder.Silence("Peter")}\n\n{PromptBuilder.GoesOn(Mira, "Peter")}"], _engines.Prompts[^1].Skip(1).Select(m => m.Text));

        // Later the silence stands there in the same words, and without the request.
        _loop.Say("Go on.");
        await UntilQuietWith(5);
        Assert.Equal(["Hello.", "Well.", PromptBuilder.Silence("Peter"), "Well.", "Go on."], _engines.Prompts[^1].Skip(1).Select(m => m.Text));
        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.User, ChatRole.Assistant, ChatRole.User], _engines.Prompts[^1].Skip(1).Select(m => m.Role));

        // Without a time in the settings nothing happens by itself.
        _time.Advance(TimeSpan.FromHours(1));
        await StaysAtAsync(5);
    }

    private static readonly CharacterAction Well = new("well", "go to the well");

    /// <summary>What the loop tells about actions and states, in order.</summary>
    private List<string> Follow()
    {
        var told = new List<string>();
        void Add(string what)
        {
            lock (told)
            {
                told.Add(what);
            }
        }

        _loop.ActionChosen += a => Add(a.Id);
        _loop.StateChanged += s => Add(s.ToString());
        return told;
    }

    [Fact]
    public async Task Action_ComesWithTheAnswer_BeforeItIsQuiet()
    {
        Start(goesOnAfter: null, greeting: "Hello.");
        var told = Follow();
        await UntilQuietWith(1);

        // The engine here fails when it is asked anything: it is not asked before the user has said something, nor without actions.
        _loop.Say("Good day.");
        await UntilQuietWith(3);
        Assert.DoesNotContain("well", told);

        (_memory.Actions, _engines.Json) = ([Well], """{"does":"go to the well"}""");
        told.Clear();
        _loop.Say("Go to the well.");
        await UntilQuietWith(5);
        Assert.Equal(["Idle"], told.Skip(told.IndexOf("well") + 1).Where(t => t != "Speaking"));
        Assert.Single(told, "well");

        _engines.Json = """{"does":"only talk"}""";
        _loop.Say("How deep is it?");
        await UntilQuietWith(7);
        Assert.Single(told, "well");
    }

    [Fact]
    public async Task Wish_IsDoneAtOnce_AndTheAnswerFits()
    {
        Start(goesOnAfter: null, isQuick: true);
        var told = Follow();
        var asked = 0;
        _loop.ActionChosen += _ => asked = _engines.Prompts.Count;
        (_memory.Actions, _engines.Json) = ([Well, new("come", "come here")], """{"wants":"well","does":"come here"}""");
        _loop.Say("Go to the well.");
        await UntilQuietWith(2);

        // Before it answers, and only once.
        Assert.Equal(["Thinking", "well"], told.Take(2));
        Assert.Equal(_engines.Prompts.Count - 1, asked);
        Assert.DoesNotContain("come", told);
        Assert.EndsWith(PromptBuilder.DoesIt(Mira, "Peter", "go to the well"), _engines.Prompts[^1][^1].Text);

        // Nothing was asked for, but it says that it does something.
        told.Clear();
        _engines.Json = """{"wants":"nothing","does":"come here"}""";
        _loop.Say("How are you?");
        await UntilQuietWith(4);
        Assert.Single(told, "come");

        // After the answer is written. Whether the voice has begun by then depends on the PC.
        Assert.Equal(_engines.Prompts.Count, asked);
        Assert.EndsWith(PromptBuilder.MayDo(Mira, "Peter"), _engines.Prompts[^1][^1].Text);
    }

    [Fact]
    public async Task WhatHappensInAGame_IsAnswered_ButNotForEver()
    {
        Start(goesOnAfter: null, history: [User("Hello."), Assistant("Hello.")]);
        var heard = new List<ConversationMessage>();
        _loop.MessageChanged += heard.Add;

        // Whoever opens an old conversation has not said anything yet.
        _loop.Notice("A bell rings.");
        await UntilQuietWith(3);
        _loop.Say("What was that?");
        await UntilQuietWith(5);
        Assert.Equal("What was that?", _memory.Messages[3].Text);

        for (var i = 0; i < 3; i++)
        {
            _loop.Notice("{{char}} hears a bell. Narration: not the user's.");
            await UntilQuietWith(7 + (2 * i));
        }

        _loop.Notice("It is quiet again.");
        await UntilQuietWith(12);
        await StaysAtAsync(12);
        Assert.Equal("*Mira hears a bell. Narration: not the user's.*", _memory.Messages[5].Text);
        Assert.Equal(["*A bell rings.*", "What was that?", "*It is quiet again.*"], heard.Where(m => m.Role == ChatRole.User && !m.Text.StartsWith("*Mira") && m.Text != "Still there?").Select(m => m.Text));
        Assert.All(heard, m => Assert.Equal(m.Role == ChatRole.User && m.Text.StartsWith('*'), m.IsNotice));
    }

    [Fact]
    public async Task WhereNothingWasSaid_TheCharacterBegins()
    {
        Start(goesOnAfter: null);
        _loop.GoOn();
        await UntilQuietWith(1);
        Assert.Contains("Speak first", _engines.Prompts[^1][^1].Text);
    }

    [Fact]
    public async Task QuestionThatStillWaits_IsAnswered()
    {
        Start(goesOnAfter: null, history: [User("Are you there?")]);
        _loop.GoOn();
        await UntilQuietWith(2);
        Assert.Equal("Are you there?", _engines.Prompts[^1][^1].Text);
    }

    [Fact]
    public async Task AfterASilence_TheCharacterGoesOn_ThreeTimes_ThenItWaitsForTheUser()
    {
        Start(Silence, greeting: "Hi.");
        await UntilQuietWith(1);
        _time.Advance(Silence - TimeSpan.FromSeconds(1));
        Assert.Equal(ConversationState.Idle, _loop.State);
        for (var messages = 2; messages <= 4; messages++)
        {
            _time.Advance(Silence);
            await UntilQuietWith(messages);
        }

        _time.Advance(TimeSpan.FromHours(1));
        await StaysAtAsync(4);

        // The user is back.
        _time.Advance(Silence);
        await UntilQuietWith(7);
    }

    /// <summary>Whoever opens an old conversation may only want to read it.</summary>
    [Fact]
    public async Task OldConversation_StaysQuiet_UntilSomethingIsSaid()
    {
        Start(Silence, history: [User("Hello."), Assistant("Hi.")]);
        _time.Advance(TimeSpan.FromHours(1));
        await StaysAtAsync(2);
        _time.Advance(Silence);
        await UntilQuietWith(5);
    }

    [Fact]
    public async Task WhileTheUserIsBusy_NothingHappens_AndTheSilenceBeginsAnewAfterwards()
    {
        Start(Silence, greeting: "Hi.");
        await UntilQuietWith(1);
        _loop.KeepsQuiet = true;
        _time.Advance(TimeSpan.FromHours(1));
        _loop.KeepsQuiet = false;
        _time.Advance(Silence - TimeSpan.FromSeconds(1));
        await StaysAtAsync(1);

        // The same while the talk button is held, and while the user speaks.
        _loop.StartTalking();
        _time.Advance(TimeSpan.FromHours(1));
        _loop.StopTalking();
        await StaysAtAsync(3);
        _mic.StartSaying(4);
        await Until(() => _loop.State == ConversationState.Listening);
        _time.Advance(TimeSpan.FromHours(1));
        _mic.Finish();
        await UntilQuietWith(7);
        Assert.Equal("said 4", _memory.Messages[5].Text);
    }

    [Fact]
    public async Task WhoeverStopsTheCharacter_WantsQuiet_UntilTheySaySomething()
    {
        Start(Silence);
        _output.Hold = true;
        _loop.Say("Hello.");
        await Until(() => _loop.State == ConversationState.Speaking);
        _loop.Interrupt();
        await UntilQuietWith(2);
        _output.Hold = false;
        _time.Advance(TimeSpan.FromHours(1));
        await StaysAtAsync(2);
        _time.Advance(Silence);
        await UntilQuietWith(5);
    }

    [Fact]
    public async Task Setting_CountsAtOnce_InTheRunningConversation()
    {
        Start(goesOnAfter: null, greeting: "Hi.");
        await UntilQuietWith(1);
        _loop.GoesOnAfter = Silence;
        _time.Advance(Silence);
        await UntilQuietWith(2);
        _loop.GoesOnAfter = null;
        _time.Advance(TimeSpan.FromHours(1));
        await StaysAtAsync(2);
    }

    [Fact]
    public async Task InAScene_TheyGoOnAmongThemselves()
    {
        _engines.Reply = ["Emma: Tea?\nMira: Yes."];
        var emma = new Character { Id = "emma", Name = "Emma" };
        Start(Silence, cast: Cast.Of(new Scene { Id = Scene.CreateId(), CharacterIds = ["emma", "mira"] }, [emma, Mira]));
        _loop.Say("Hello.");
        await UntilQuietWith(3);
        _time.Advance(Silence);
        await UntilQuietWith(5);
        Assert.Contains(PromptBuilder.SceneGoesOn("Peter", isOpening: false), _engines.Prompts[^1][^1].Text);

        // Two of them in one turn are no silence.
        Assert.DoesNotContain(_engines.Prompts[^1], m => m.Text.Contains(PromptBuilder.Silence("Peter"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task PictureNobodyAskedFor_IsNotSent()
    {
        _engines.Reply = [PictureRequest.Mark, " Look."];
        Start(goesOnAfter: null, sendsPictures: true);
        _loop.Say("Send me a photo.");
        await UntilQuietWith(2);
        await Until(() => _offered.Count == 1);
        _loop.GoOn();
        await UntilQuietWith(3);
        await StaysAtAsync(3);
        Assert.Equal(2, _offered.Count);
    }

    /// <summary>With real tokens, so the engine never gets more than fits, however often the character went on.</summary>
    [Fact]
    public async Task LongMonologue_StaysWithinTheContext()
    {
        var memory = new ConversationMemory(Mira, "Peter", new ConversationMemoryTests.FakeModel(), new SamplerSettings(), 1024);
        await memory.AddAsync(User("Tell me a story."), Ct);
        for (var i = 0; i < 60; i++)
        {
            await memory.AddAsync(Assistant($"Part {i} of the story, which is long and goes on and on."), Ct);
            var prompt = await memory.BuildGoingOnAsync(Ct);
            Assert.True(memory.PromptTokens < 1024, $"{memory.PromptTokens} tokens after {i} parts");
            Assert.EndsWith(PromptBuilder.GoesOn(Mira, "Peter"), prompt[^1].Text);
            Assert.All(prompt.Skip(1).Select((m, n) => (m.Role, n)), m => Assert.Equal(m.n % 2 == 0 ? ChatRole.User : ChatRole.Assistant, m.Role));
        }
    }

    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_GoesOn_WithSomethingNew()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        var sampler = (entry.Sampler ?? new SamplerSettings()) with { Temperature = 0 };
        var mira = Mira with { Persona = "{{char}} is a friendly bartender who used to be a sailor.", Scenario = "A quiet bar in the evening. {{user}} sits at the counter." };
        var memory = new ConversationMemory(mira, "Peter", engine, sampler, 8192) { AnswerSentences = 4 };
        async Task<string> ReplyAsync(IReadOnlyList<ChatMessage> prompt)
        {
            var reply = string.Concat(await engine.StreamReplyAsync(prompt, sampler, Ct).ToListAsync(Ct)).Trim();
            await memory.AddAsync(Assistant(reply), Ct);
            TestContext.Current.TestOutputHelper!.WriteLine(reply);
            return reply;
        }

        await memory.AddAsync(User("Hello. Quiet night, isn't it?"), Ct);
        var said = new List<string> { await ReplyAsync(await memory.BuildPromptAsync(Ct)) };
        for (var i = 0; i < 3; i++)
        {
            said.Add(await ReplyAsync(await memory.BuildGoingOnAsync(Ct)));
        }

        Assert.Equal(said.Count, said.Distinct().Count());
        Assert.All(said, s => Assert.True(s.Length > 5 && !s.Contains("says nothing", StringComparison.OrdinalIgnoreCase) && !s.StartsWith('('), s));
    }
}
