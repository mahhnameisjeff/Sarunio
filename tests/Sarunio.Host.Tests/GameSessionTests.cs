using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text;
using Sarunio.App.Tests;
using Sarunio.Bridge;
using Sarunio.Core;
using Sarunio.Core.Audio;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;
using Sarunio.Core.Tests;
using Sarunio.Core.Voice;

// Every test has the app's folder to itself, and there is only one of those at a time.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace Sarunio.Host.Tests;

/// <summary>A real pipe and a real conversation, with engines that do what a test wants.</summary>
public sealed class GameSessionTests : IAsyncLifetime
{
    /// <summary>Only for what never happens. On a slow PC with other tests beside it, the first test alone takes longer than 10 seconds.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);

    private readonly TestModelFiles _files = new();
    private readonly FakeEngine _engine = new();
    private readonly Microphone _microphone = new();
    private readonly FakeSpeakers _speakers = new();
    private readonly CancellationTokenSource _stop = new(Patience);
    private readonly List<HostMessage> _heard = [];
    private readonly List<Task> _sessions = [];
    private readonly List<IAsyncDisposable> _connections = [];

    public async ValueTask InitializeAsync()
    {
        AppFolders.UseRoot(_files.Folder);
        await new CharacterStore(AppFolders.Data).SaveAsync(new Character { Id = "tom", Name = "Tom", Greeting = "Good day." });
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, Registry());
        await library.AddAsync(_files.WriteChatModel("chat.gguf", words: 50_000_000));
        await library.AddAsync(_files.WriteWhisper("ears.bin"));
        await library.AddAsync(_files.WriteOnnx("voice.onnx", "tokens", "style", "speed"), ModelRole.Tts);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var connection in _connections)
        {
            await connection.DisposeAsync();
        }

        await Task.WhenAll(_sessions).WaitAsync(Patience);
        _files.Dispose();
        _stop.Dispose();
    }

    [Fact]
    public async Task Game_HoldsAConversation_AndHearsEverythingInOrder()
    {
        var game = await StartAsync("tom");
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });

        Assert.Equal([new Ready("Tom", true)], _heard.OfType<Ready>());
        Assert.IsType<Loading>(_heard[0]);
        Assert.Equal("Good day.", _heard.OfType<Words>().Last().Text);
        Assert.Equal([TalkState.Thinking, TalkState.Speaking, TalkState.Idle], _heard.OfType<StateChanged>().Select(s => s.State));
        var sentence = Assert.Single(_heard.OfType<Sentence>());
        Assert.Equal("Good day.", sentence.Text);
        Assert.Contains(1f, sentence.Loudness);

        _heard.Clear();
        await game.SendAsync(new Say("Hello\nthere, Mārtiņ"), _stop.Token);
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        var words = _heard.OfType<Words>().Where(w => w.IsComplete).ToList();
        Assert.Equal([(true, "Hello\nthere, Mārtiņ"), (false, "You said Hello\nthere, Mārtiņ.")], words.Select(w => (w.IsPlayer, w.Text)));
    }

    [Fact]
    public async Task TalkButton_LetsTheMicrophoneIn_AndNothingElseDoes()
    {
        var game = await StartAsync("tom");
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });

        // Somebody speaks, and then it is quiet, but nobody has pressed the button. Whatever came of it would be answered first.
        _microphone.HearVoice(seconds: 2);
        await _microphone.UntilQuietAsync(_stop.Token);
        await game.SendAsync(new Say("Hello"), _stop.Token);
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        Assert.Equal(["Hello"], _heard.OfType<Words>().Where(w => w.IsPlayer).Select(w => w.Text));

        await game.SendAsync(new PressTalk(), _stop.Token);
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Listening });
        _microphone.HearVoice(seconds: 2);
        await _microphone.UntilQuietAsync(_stop.Token);
        await game.SendAsync(new ReleaseTalk(), _stop.Token);
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        Assert.Equal(["Hello", "heard"], _heard.OfType<Words>().Where(w => w.IsPlayer).Select(w => w.Text));
        Assert.Equal("You said heard.", _heard.OfType<Words>().Last().Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interrupting_StopsTheAnswer(bool byTalking)
    {
        var game = await StartAsync("tom");
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        _engine.HoldsVoice = true;
        await game.SendAsync(new Say("Tell me a story"), _stop.Token);
        await UntilAsync(game, m => m is Words { IsPlayer: false, Text: "You said Tell me a story." });

        await game.SendAsync(byTalking ? new PressTalk() : new Interrupt(), _stop.Token);

        // Nobody heard a word of it.
        await UntilAsync(game, m => m is WordsRemoved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GameThatGoesAway_EndsEverything_AlsoWhileLoading(bool whileLoading)
    {
        var loading = new TaskCompletionSource<bool>();
        _engine.ChatLoading = whileLoading ? loading : null;
        var game = await StartAsync("tom");
        await UntilAsync(game, m => whileLoading ? m is Loading { Text: "Waking up Tom…" } : m is StateChanged { State: TalkState.Idle });
        if (!whileLoading)
        {
            await game.SendAsync(new Say("Remember me"), _stop.Token);
            await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        }

        await game.DisposeAsync();
        loading.TrySetResult(true);
        await _sessions[0].WaitAsync(_stop.Token);

        // The app can be opened again, and knows what was said.
        using var app = new SingleInstance();
        Assert.True(app.IsFirst);
        var saved = await new ChatHistoryStore(AppFolders.Data).FindAsync("tom", _stop.Token);
        Assert.Equal(!whileLoading, saved?.Messages.Any(m => m.Text == "Remember me") == true);
    }

    /// <summary>The voice here cannot follow a mood, but a game shows it in the face.</summary>
    [Fact]
    public async Task Mood_ComesWithEachSentence_AndNowhereElse()
    {
        var game = await StartAsync("tom");
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        Assert.Null(_heard.OfType<Sentence>().Single().Mood);
        _heard.Clear();
        _engine.Reply = "[grumpy, tired] Not you again. [warm] Well, come in.";
        await game.SendAsync(new Say("Hello"), _stop.Token);
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });

        Assert.Contains("square brackets", _engine.Instructions);
        Assert.Equal([("Not you again.", "grumpy, tired"), ("Well, come in.", "warm")], _heard.OfType<Sentence>().Select(s => (s.Text, s.Mood)));
        Assert.All(_heard.OfType<Sentence>(), s => Assert.False(s.IsNarration));
        Assert.DoesNotContain(_heard.OfType<Words>(), w => w.Text.Contains('['));
    }

    [Fact]
    public async Task Character_ActsInTheGame_AndKnowsWhatIsThere()
    {
        var game = await StartAsync("tom", new Abilities([new("p1", "go to the pond"), new("near", "come to {{user}}")]), new Surroundings("You stand at the bench. {{user}} is far away."));
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        Assert.Empty(_heard.OfType<Act>());

        _engine.Json = """{"wants":"near","does":"come to Friend"}""";
        await game.SendAsync(new Say("Come here"), _stop.Token);
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        Assert.Equal("near", Assert.Single(_heard.OfType<Act>()).Action);
        Assert.Contains("- go to the pond\n- come to Friend\n", _engine.Instructions);
        Assert.StartsWith("(What you see and do right now: You stand at the bench. Friend is far away.)", _engine.Asked);

        // What happens becomes a part of the conversation, and the game is not told what it said itself.
        _heard.Clear();
        _engine.Json = """{"wants":"nothing","does":"only talk"}""";
        await game.SendAsync(new Surroundings("You stand next to {{user}}."), _stop.Token);
        await game.SendAsync(new Happened("{{char}} arrives."), _stop.Token);
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        Assert.Contains("Tom arrives.", _engine.Asked);
        Assert.StartsWith("(What you see and do right now: You stand next to Friend.)", _engine.Asked);
        Assert.All(_heard.OfType<Words>(), w => Assert.False(w.IsPlayer));
        Assert.NotEmpty(_heard.OfType<Sentence>());
        Assert.Empty(_heard.OfType<Act>());
        await game.DisposeAsync();
        await _sessions[0].WaitAsync(_stop.Token);
        var saved = await new ChatHistoryStore(AppFolders.Data).FindAsync("tom", _stop.Token);
        Assert.Contains("*Tom arrives.*", saved!.Messages.Select(m => m.Text));
    }

    [Fact]
    public async Task Game_CanWantShortAnswers_WithoutChangingTheSettings()
    {
        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { AnswerLength = AnswerLength.Long }, _stop.Token);
        var (game, _) = await ConnectAsync();
        await game.SendAsync(new Start("tom", BridgeConnection.Version, IsShort: true), _stop.Token);
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        await game.SendAsync(new Say("Hello"), _stop.Token);
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        Assert.Contains("at most 2 sentences", _engine.Instructions);
        Assert.Equal(AnswerLength.Long, (await AppSettings.LoadAsync(AppFolders.Data, _stop.Token)).AnswerLength);
    }

    [Fact]
    public async Task Player_TurnsToSomebodyElse_AndBack()
    {
        await new CharacterStore(AppFolders.Data).SaveAsync(new Character { Id = "ann", Name = "Ann", Greeting = "Hello, you." }, _stop.Token);
        var game = await StartAsync("tom", new Abilities([new("pond", "go to the pond")]), new Surroundings("You stand at the bench."));
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        await game.SendAsync(new Say("I like fish."), _stop.Token);
        await UntilAsync(game, m => m is Words { IsPlayer: false, IsComplete: true });

        _heard.Clear();
        await game.SendAsync(new Start("ann", BridgeConnection.Version), _stop.Token);
        await UntilAsync(game, m => m is Ready);
        Assert.Equal(new Ready("Ann", true), _heard[^1]);
        _heard.Clear();
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        Assert.Equal("Hello, you.", _heard.OfType<Words>().Last().Text);

        // She knows nothing of what he can do, sees, or was told.
        await game.SendAsync(new Say("Who are you?"), _stop.Token);
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        Assert.DoesNotContain("pond", _engine.Instructions);
        Assert.Equal("Who are you?", _engine.Asked);

        // He remembers, and nothing had to be loaded again.
        await game.SendAsync(new Start("tom", BridgeConnection.Version), _stop.Token);
        await UntilAsync(game, m => m is Ready);
        Assert.Equal(new Ready("Tom", false), _heard[^1]);
        Assert.Equal(1, _engine.Count("load chat chat"));
        Assert.Equal(1, _engine.Count("load voice voice"));
        await game.DisposeAsync();
        await _sessions[0].WaitAsync(_stop.Token);
        var store = new ChatHistoryStore(AppFolders.Data);
        Assert.Contains("I like fish.", (await store.FindAsync("tom", _stop.Token))!.Messages.Select(m => m.Text));
        Assert.Equal(["Hello, you.", "Who are you?", "You said Who are you?."], (await store.FindAsync("ann", _stop.Token))!.Messages.Select(m => m.Text));
    }

    /// <summary>Only the last one wakes up, and whoever spoke meanwhile stops.</summary>
    [Fact]
    public async Task Player_WhoTurnsQuickly_EndsWithTheLastOne()
    {
        await new CharacterStore(AppFolders.Data).SaveAsync(new Character { Id = "ann", Name = "Ann" }, _stop.Token);
        _engine.ChatLoading = new TaskCompletionSource<bool>();
        var turns = Enumerable.Range(0, 9).Select(i => new Start(i % 2 == 0 ? "ann" : "tom", BridgeConnection.Version));
        var game = await StartAsync("tom", [.. turns, new Surroundings("You stand at the well."), new Say("Hello")]);
        _engine.ChatLoading.SetResult(true);
        await UntilAsync(game, m => m is Words { IsPlayer: false, IsComplete: true });
        Assert.Equal("Ann", Assert.Single(_heard.OfType<Ready>()).Name);
        Assert.Contains("You stand at the well.", _engine.Asked);

        // In the middle of a thought, and to somebody who is not there.
        _engine.Thinking = new TaskCompletionSource();
        await game.SendAsync(new Say("Think about it."), _stop.Token);
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Thinking });
        await game.SendAsync(new Start("tom", BridgeConnection.Version), _stop.Token);
        await UntilAsync(game, m => m is Ready { Name: "Tom" });
        await game.SendAsync(new Start("nobody", BridgeConnection.Version), _stop.Token);
        await UntilAsync(game, m => m is Problem);
        Assert.StartsWith("There is no character \"nobody\"", _heard.OfType<Problem>().Single().Text);
        await _sessions[0].WaitAsync(_stop.Token);
    }

    [Fact]
    public async Task Game_SaysFromWhereTheVoiceComes()
    {
        var game = await StartAsync("tom", new VoicePlace(0.5, -1));
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        Assert.Equal(new SoundPlace.Ears(0.5f, 0.15f), _speakers.Place!.Heard);

        // Also while nobody speaks, and it goes on for whoever is next.
        await game.SendAsync(new VoicePlace(1), _stop.Token);
        await game.SendAsync(new Start("tom", BridgeConnection.Version), _stop.Token);
        await UntilAsync(game, m => m is Ready);
        await game.SendAsync(new Say("Hello"), _stop.Token);
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        Assert.Equal(new SoundPlace.Ears(1, 1), _speakers.Place.Heard);
    }

    public static TheoryData<int> TooMuch => [0, 1, 2, 3, 4, 5, 6];

    [Theory]
    [MemberData(nameof(TooMuch))]
    public async Task GameThatSaysTooMuch_IsToldSo(int which)
    {
        GameMessage[] wrong =
        [
            new Abilities([new("a", "wave"), new("A", "jump")]),
            new Abilities([new("a", " ")]),
            new Abilities([new(new string('x', GameAction.LongestId + 1), "wave")]),
            new Abilities([new("a", new string('x', GameAction.LongestText + 1))]),
            new Abilities([.. Enumerable.Range(0, Abilities.MostActions + 1).Select(i => new GameAction($"{i}", $"wave {i} times"))]),
            new Surroundings(new string('x', Surroundings.LongestText + 1)),
            new Happened(new string('x', Happened.LongestText + 1)),
        ];
        await UntilAsync(await StartAsync("tom", wrong[which]), m => m is Problem);
        Assert.StartsWith(which < 5 ? "The game says wrongly what the character can do." : "The game tells the character too much at once:", _heard.OfType<Problem>().Single().Text);
    }

    [Fact]
    public async Task ConversationGoesOn_WhereItEndedLastTime()
    {
        var game = await StartAsync("tom");
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        await game.DisposeAsync();
        await _sessions[0].WaitAsync(_stop.Token);

        _heard.Clear();
        await UntilAsync(await StartAsync("tom"), m => m is Ready);
        Assert.False(_heard.OfType<Ready>().Single().SpeaksFirst);
    }

    [Fact]
    public async Task EveryReasonAgainstAConversation_IsToldToTheGame()
    {
        Assert.Equal("There is no character \"anna\" in Sarunio. There are: tom.", await FindProblemAsync(new Start("anna", BridgeConnection.Version)));
        Assert.Equal("There is no character \"..\" in Sarunio. There are: tom.", await FindProblemAsync(new Start("..", BridgeConnection.Version)));
        Assert.Equal("This game was made for another version of Sarunio.", await FindProblemAsync(new Start("tom", BridgeConnection.Version + 1)));
        Assert.Equal("This game was made for another version of Sarunio.", await FindProblemAsync(new Say("Hello")));
        using (new SingleInstance())
        {
            Assert.StartsWith("Sarunio is open.", await FindProblemAsync(new Start("tom", BridgeConnection.Version)));
        }

        using (var other = new SingleInstance(isForGame: true))
        {
            Assert.True(other.IsUsedByGame);
            Assert.StartsWith("Another game talks", await FindProblemAsync(new Start("tom", BridgeConnection.Version)));
        }

        // None of them is in the way of the next one.
        await UntilAsync(await StartAsync("tom"), m => m is Ready);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("""{"type":"dance"}""")]
    [InlineData("null")]
    public async Task MessageNobodyKnows_EndsTheConversation_WithAReason(string line)
    {
        var (game, pipe) = await ConnectAsync();
        await game.SendAsync(new Start("tom", BridgeConnection.Version), _stop.Token);
        await UntilAsync(game, m => m is Ready);
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), _stop.Token);
        await UntilAsync(game, m => m is Problem);
        Assert.Equal("The game said something that this version of Sarunio does not understand.", _heard.OfType<Problem>().Single().Text);
    }

    [Fact]
    public async Task EngineThatFails_IsToldToTheGame()
    {
        var game = await StartAsync("tom");
        await UntilAsync(game, m => m is StateChanged { State: TalkState.Idle });
        _engine.ReplyFailure = new EngineException("The graphics card is gone.");
        await game.SendAsync(new Say("Hello"), _stop.Token);
        await UntilAsync(game, m => m is Problem);
        Assert.Equal("The graphics card is gone.", _heard.OfType<Problem>().Single().Text);
        await _sessions[0].WaitAsync(_stop.Token);
    }

    /// <summary>A game cannot show the terms and their limits, so it gets the usual model even when the user has accepted them.</summary>
    [Fact]
    public async Task UncensoredModel_NeverTalksInAGame()
    {
        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { AcceptedTerms = Core.Content.UsageTerms.Version }, _stop.Token);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, Registry(), _stop.Token);
        var uncensored = await library.AddAsync(_files.WriteChatModel("chat-abliterated.gguf", words: 50_000_000), ct: _stop.Token);
        await new CharacterStore(AppFolders.Data).SaveAsync(new Character { Id = "tom", Name = "Tom", Persona = "Tom is 40.", ModelOverrides = new() { Chat = uncensored.Id } }, _stop.Token);

        await UntilAsync(await StartAsync("tom"), m => m is Ready);
        Assert.Equal(1, _engine.Count("load chat chat"));
        Assert.Equal(0, _engine.Count("load chat chat-abliterated"));
    }

    /// <summary>Whoever plays does not want to read which models were checked together, also when they chose them in the app.</summary>
    [Fact]
    public async Task AdviceAboutModels_StaysOutOfAGame()
    {
        await AppSettings.UpdateAsync(AppFolders.Data, s => s with { ChoosesModels = true }, _stop.Token);
        await UntilAsync(await StartAsync("tom"), m => m is StateChanged { State: TalkState.Idle });
        Assert.DoesNotContain(_heard.OfType<Note>(), n => n.Text.Contains("unverified"));
    }

    [Fact]
    public async Task Pipe_IsOnlyForThisUser_AndHasOneOwner()
    {
        var name = NewName();
        await using var pipe = GamePipe.Create(name);
        var rules = pipe.GetAccessControl().GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)).Cast<PipeAccessRule>()
            .Select(r => (r.AccessControlType.ToString(), r.IdentityReference.Value));
        using var user = System.Security.Principal.WindowsIdentity.GetCurrent();

        // S-1-5-2 is everybody who comes over the network.
        Assert.Equal([("Deny", "S-1-5-2"), ("Allow", user.User!.Value)], rules);

        // For an administrator that is another one than the user, and a game would not connect to a pipe of the user then.
        Assert.Equal(user.Owner, pipe.GetAccessControl().GetOwner(typeof(System.Security.Principal.SecurityIdentifier)));
        Assert.ThrowsAny<Exception>(() => GamePipe.Create(name).Dispose());
    }

    [Fact]
    public void StatesOfAConversation_HaveTheSameNamesForAGame() =>
        Assert.Equal(Enum.GetValues<ConversationState>().Select(s => s.ToString()), Enum.GetValues<ConversationState>().Select(s => ((TalkState)s).ToString()));

    [Fact]
    public void Loudness_GoesUpToOne_HoweverQuietTheVoiceIs()
    {
        // A third of a second each of silence, half and full loudness.
        float[] samples = [.. new[] { 0f, 0.01f, 0.02f }.SelectMany(l => Enumerable.Range(0, 8000).Select(i => i % 2 == 0 ? l : -l))];
        var values = Loudness.Measure(new SpeechAudio(samples, 24000));
        Assert.Equal(30, values.Length);
        Assert.Equal([0f, 0.5f, 1f], [values[5], values[15], values[25]]);
        Assert.All(Loudness.Measure(new SpeechAudio(new float[100], 24000)), v => Assert.Equal(0, v));
        Assert.Empty(Loudness.Measure(new SpeechAudio([], 24000)));
    }

    /// <summary>Games use it as it is, whatever engine they are made with.</summary>
    [Fact]
    public void Bridge_NeedsNothingButDotNet() =>
        Assert.All(typeof(BridgeConnection).Assembly.GetReferencedAssemblies(), a => Assert.Matches(@"^(System|Microsoft\.Win32)\.", a.Name));

    private static string NewName() => $"sarunio-tests-{Guid.NewGuid():N}";

    private BackendRegistry Registry()
    {
        var registry = new BackendRegistry();
        foreach (var role in Enum.GetValues<ModelRole>())
        {
            registry.Register(new FakeBackend(role, _engine));
        }

        return registry;
    }

    private async Task<(BridgeConnection Game, NamedPipeClientStream Pipe)> ConnectAsync()
    {
        const ulong gb = 1UL << 30;
        var name = NewName();
        var server = GamePipe.Create(name);
        _sessions.Add(Task.Run(async () =>
        {
            await using var _ = server;
            await server.WaitForConnectionAsync(_stop.Token);
            var hardware = new HardwareInfo("CPU", 8, 32 * gb, 16 * gb, [new GpuInfo("Card", 1, new Version(1, 3), null, 12 * gb, 10 * gb)]);
            await new GameSession(new BridgeConnection(server), () => new SharedEngines(Task.FromResult(Registry()), Task.FromResult(hardware)),
                engines => new ConversationStarter(engines, _ => _microphone, (_, _) => _speakers) { CharactersSpeakFirst = false, AlwaysGivesMoods = true }).RunAsync(_stop.Token);
        }));
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(_stop.Token);
        var game = new BridgeConnection(pipe);
        _connections.Add(game);
        return (game, pipe);
    }

    private async Task<BridgeConnection> StartAsync(string character, params GameMessage[] next)
    {
        var (game, _) = await ConnectAsync();
        foreach (var message in next.Prepend(new Start(character, BridgeConnection.Version)))
        {
            await game.SendAsync(message, _stop.Token);
        }

        return game;
    }

    /// <summary>What the game is told when it begins like this. It reads late, when the host may be gone already.</summary>
    private async Task<string> FindProblemAsync(GameMessage first)
    {
        var (game, _) = await ConnectAsync();
        await game.SendAsync(first, _stop.Token);
        await _sessions[^1].WaitAsync(_stop.Token);
        var problem = Assert.IsType<Problem>(await game.ReadFromHostAsync(_stop.Token));
        Assert.Null(await game.ReadFromHostAsync(_stop.Token));
        return problem.Text;
    }

    /// <summary>Hears a voice when a test wants it. Like a real one it never stops, so in between it hears silence, only faster.</summary>
    private sealed class Microphone : IAudioInput
    {
        private const int BlocksPerSecond = 10;

        private int _voice;
        private int _silence;

        public void HearVoice(int seconds)
        {
            Volatile.Write(ref _silence, 0);
            Volatile.Write(ref _voice, seconds * BlocksPerSecond);
        }

        /// <summary>The voice is over, and so is any pause that could end a turn.</summary>
        public async Task UntilQuietAsync(CancellationToken ct)
        {
            while (Volatile.Read(ref _voice) > 0 || Volatile.Read(ref _silence) < 5 * BlocksPerSecond)
            {
                await Task.Delay(5, ct);
            }
        }

        public async IAsyncEnumerable<float[]> CaptureAsync([EnumeratorCancellation] CancellationToken ct)
        {
            while (true)
            {
                var isVoice = Volatile.Read(ref _voice) > 0;
                yield return [.. Enumerable.Repeat(isVoice ? 0.5f : 0, SpeechFormat.SampleRate / BlocksPerSecond)];
                _ = isVoice ? Interlocked.Decrement(ref _voice) : Interlocked.Increment(ref _silence);
                await Task.Delay(1, ct);
            }
        }
    }

    private async Task UntilAsync(BridgeConnection game, Func<HostMessage, bool> isIt)
    {
        while (true)
        {
            var message = await game.ReadFromHostAsync(_stop.Token);
            Assert.True(message is not null, $"The host has ended. Before that: {string.Join(" | ", _heard)}");
            _heard.Add(message);
            if (isIt(message))
            {
                return;
            }

            Assert.False(message is Problem, message.ToString());
        }
    }
}
