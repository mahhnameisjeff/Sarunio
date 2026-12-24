using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;
using Sarunio.Core.Audio;
using Sarunio.Core.Characters;
using Sarunio.Core.Content;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

[Collection(DebugLogTests.Shared)]
public sealed class ConversationTests : IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly FakeMic _mic = new();
    private readonly FakeEngines _engines = new();
    private readonly FakeOutput _output = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<int, ConversationMessage> _messages = [];
    private readonly List<ConversationState> _states = [];
    private readonly List<ReplyTimings> _timings = [];
    private ConversationLoop _loop = null!;
    private ConversationMemory _memory = null!;
    private Task _running = Task.CompletedTask;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _stop.Dispose();
    }

    private void Start(string greeting = "", IReadOnlyList<ChatMessage>? history = null, bool opensItself = false, string? manner = null, string? narrator = null, bool narrates = false, int? sentences = null, IAudioInput? input = null, string scenario = "", string? written = null, bool isOnlyForAdults = false)
    {
        var settings = new ListeningSettings { EndOfSpeechDelay = TimeSpan.FromMilliseconds(200) };
        var character = new Character { Id = "mira", Name = "Mira", Greeting = greeting, Narrates = narrates, Scenario = scenario, Voice = new CharacterVoice { Manner = manner } };
        _memory = new ConversationMemory(character, "Peter", _engines, new(), 8192, saved: new SavedConversation(1, history ?? [])) { GivesMoods = _engines.FollowsManner, AnswerSentences = sentences, TracksPlace = scenario.Length > 0 };
        _loop = new ConversationLoop(new ConversationParts
        {
            Character = character,
            UserName = "Peter",
            Listener = new Listener(input ?? _mic, _engines, settings),
            SpeechToText = _engines,
            Language = "en",
            Chat = _engines,
            Sampler = new(),
            IsOnlyForAdults = isOnlyForAdults,
            Voice = _engines,
            VoiceId = "v",
            NarratorId = narrator,
            Speaker = new Speaker(_output),
            Memory = _memory,
            OpensItself = opensItself,
            LastMessageId = history?.Count ?? 0,
        });
        _loop.MessageChanged += m => Locked(() => _messages[m.Id] = m);
        _loop.MessageRemoved += id => Locked(() => _messages.Remove(id));
        _loop.StateChanged += s => Locked(() => _states.Add(s));
        _loop.TimingsChanged += t => Locked(() => _timings.Add(t));
        if (written is not null)
        {
            _loop.Say(written);
        }

        _running = _loop.RunAsync(_stop.Token);
    }

    private void Locked(Action action)
    {
        lock (_messages)
        {
            action();
        }
    }

    private string Transcript()
    {
        lock (_messages)
        {
            return string.Join(" | ", _messages.OrderBy(m => m.Key).Select(m => $"{(m.Value.Role == ChatRole.User ? "U" : "A")}:{m.Value.Text}"));
        }
    }

    private async Task Until(Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string what = "")
    {
        for (var waited = TimeSpan.Zero; !condition(); waited += TimeSpan.FromMilliseconds(5))
        {
            Assert.False(_running.IsFaulted, _running.Exception?.ToString());
            Assert.True(waited < Patience, $"Never happened: {what}. State {_loop.State}, transcript {Transcript()}");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private Task UntilIdleWith(string transcript) => Until(() => _loop.State == ConversationState.Idle && Transcript() == transcript, transcript);

    /// <summary>Neither the user's words nor an answer that crosses the line is shown, spoken or remembered.</summary>
    [Fact]
    public async Task WhatCrossesTheLine_IsLeftOut_AndTheConversationGoesOn()
    {
        var refused = 0;
        Start();
        _memory.Rules = new ContentRules { AllowsExplicit = true };
        _loop.ContentRefused += () => Interlocked.Increment(ref refused);
        _loop.Say("She is 15. They have sex.");
        await Until(() => refused == 1);
        Assert.Equal((ConversationState.Idle, "", 0, 0), (_loop.State, Transcript(), _memory.Messages.Count, _engines.Prompts.Count));

        // The age counts from now on, although the message is gone.
        Assert.Equal(new ContentRules { HasMinor = true }, _memory.Rules);

        _engines.Reply = ["Gladly. ", "They have ", "se", "x."];
        _loop.Say("Tell me something.");
        await Until(() => refused == 2);
        await UntilIdleWith("U:Tell me something.");
        Assert.Equal("Tell me something.", Assert.Single(_memory.Messages).Text);

        _engines.Reply = ["It rains."];
        _loop.Say("Something else, please.");
        await UntilIdleWith("U:Tell me something. | U:Something else, please. | A:It rains.");
        Assert.Equal(2, refused);
        Assert.DoesNotContain(_engines.Spoken, s => s.Contains("sex", StringComparison.Ordinal));
    }

    /// <summary>The model that turns nothing down says nothing any more once an age under 18 comes up.</summary>
    [Fact]
    public async Task ModelOnlyForAdults_StopsAnswering_WhenAnAgeUnderEighteenComesUp()
    {
        var needed = 0;
        Start(isOnlyForAdults: true);
        _memory.Rules = new ContentRules { AllowsExplicit = true };
        _loop.UsualModelNeeded += () => Interlocked.Increment(ref needed);
        _loop.Say("Good evening.");
        await UntilIdleWith("U:Good evening. | A:Answer evening..");
        Assert.Equal(0, needed);

        _loop.Say("You are 15 now.");
        await Until(() => needed == 1);
        _loop.Say("Say something.");
        _loop.GoOn();
        await UntilIdleWith("U:Good evening. | A:Answer evening.. | U:You are 15 now. | U:Say something.");
        Assert.Equal((1, 1), (needed, _engines.Prompts.Count));
    }

    /// <summary>A conversation can stop between a question and its answer, for example to change the model.</summary>
    [Fact]
    public async Task WhatStillWaits_IsAnsweredOnce_WhenTheConversationGoesOn()
    {
        Start(history: [new(ChatRole.User, "Hi."), new(ChatRole.Assistant, "Hello."), new(ChatRole.User, "said 1")]);
        _loop.AnswerWhatWaits();
        await UntilIdleWith("A:Answer 1.");
        Assert.Equal("said 1", _engines.Prompts[0][^1].Text);

        // There is an answer now, so nothing waits any more.
        _loop.AnswerWhatWaits();
        _loop.Say("said 2");
        await UntilIdleWith("A:Answer 1. | U:said 2 | A:Answer 2.");
        Assert.Equal(2, _engines.Prompts.Count);
    }

    /// <summary>The question about the place comes after the reply has become a part of the conversation, which happens once it is spoken.</summary>
    [Fact]
    public async Task AfterAReply_TheNextOneKnowsWhereTheyAre()
    {
        _engines.Json = """{"place":"at the beach"}""";
        Start(scenario: "{{char}} is at home.");
        _loop.Say("said 1");
        await UntilIdleWith("U:said 1 | A:Answer 1.");
        await _memory.WaitForTidyingAsync(TestContext.Current.CancellationToken);
        _loop.Say("said 2");
        await UntilIdleWith("U:said 1 | A:Answer 1. | U:said 2 | A:Answer 2.");
        Assert.Equal(["said 1", "(Where Mira and Peter are now: at the beach.)\n\nsaid 2"], _engines.Prompts.Select(p => p[^1].Text));
    }

    /// <summary>Speech recognition writes "Thank you." for noise and for pieces of words. Said clearly, it is what the user said.</summary>
    [Fact]
    public async Task ThanksNobodySaid_AreLeftOut()
    {
        var warnings = new List<bool>();
        _engines.Heard = "Thank you.";
        Start();
        _loop.HardToHear += isLost => Locked(() => warnings.Add(isLost));

        _mic.MakeNoise(0.0001f);
        _mic.StartSaying(1);
        _mic.Say(1);
        await UntilIdleWith("U:Thank you. | A:Answer you..");

        // A third of a second is too short for that. Once is no reason to say anything.
        _mic.Say(1);
        await Until(() => _states.Count(s => s == ConversationState.Transcribing) == 2);
        await UntilIdleWith("U:Thank you. | A:Answer you..");
        Assert.Empty(warnings);

        // The noise has to last longer than half of what is remembered of it.
        _mic.MakeNoise(0.04f);
        _mic.MakeNoise(0.04f);
        _mic.StartSaying(4);
        _mic.StartSaying(4);
        _mic.MakeNoise(0.04f);
        await Until(() => warnings.Count == 1);
        await UntilIdleWith("U:Thank you. | A:Answer you..");
        Assert.Equal(2, _memory.Messages.Count);

        // Other words stay, whatever the noise.
        _engines.Heard = null;
        for (var number = 4; number <= 6; number++)
        {
            _mic.StartSaying(number);
            _mic.MakeNoise(0.04f);
            var expected = $"U:said {number} | A:Answer {number}.";
            await Until(() => _loop.State == ConversationState.Idle && Transcript().EndsWith(expected));
        }

        Assert.Equal([true], warnings);
    }

    [Fact]
    public async Task NoiseThatGoesOn_IsMentionedOnce()
    {
        var warnings = new List<bool>();
        Start();
        _loop.HardToHear += isLost => Locked(() => warnings.Add(isLost));
        for (var number = 4; number <= 7; number++)
        {
            _mic.MakeNoise(0.04f);
            _mic.StartSaying(number);
            _mic.MakeNoise(0.04f);
            var expected = $"U:said {number} | A:Answer {number}.";
            await Until(() => _loop.State == ConversationState.Idle && Transcript().EndsWith(expected));
            Assert.Equal(number == 4 ? [] : [false], warnings);
        }
    }

    [Fact]
    public async Task TwentyTurns_AlternateAndAreAllRemembered()
    {
        Start("Sit down.");
        await UntilIdleWith("A:Sit down.");
        for (var turn = 1; turn <= 20; turn++)
        {
            _mic.Say(turn);
            var expected = turn;
            await Until(() => _loop.State == ConversationState.Idle && Transcript().EndsWith($"U:said {expected} | A:Answer {expected}."));
        }

        Assert.Equal(41, _messages.Count);
        Assert.All(_messages.Values, m => Assert.True(m.IsComplete));

        // Instructions, the opening turn, the greeting, then 19 exchanges and the last question.
        Assert.Equal(3 + 39, _engines.Prompts[^1].Count);
        Assert.Equal(
            [ConversationState.Listening, ConversationState.Transcribing, ConversationState.Thinking, ConversationState.Speaking, ConversationState.Idle],
            _states.TakeLast(5));
        Assert.True(_timings[^1] is { Transcribed: not null, FirstWord: not null, FirstSound: not null });
    }

    [Fact]
    public async Task Character_OpensInItsOwnWords_ButOnlyANewConversation()
    {
        _engines.Reply = ["Back ", "again?"];
        Start("Sit down.", opensItself: true);
        await UntilIdleWith("A:Back again?");
        Assert.Contains("in your own new words: Sit down.", _engines.Prompts[0][^1].Text);

        // What asked for the opening is not part of the conversation.
        _engines.Reply = null;
        _mic.Say(1);
        await UntilIdleWith("A:Back again? | U:said 1 | A:Answer 1.");
        Assert.DoesNotContain(_engines.Prompts[^1], m => m.Text.Contains("own new words"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UserWhoWroteBeforeItBegan_BeginsTheConversation(bool opensItself)
    {
        Start("Sit down.", opensItself: opensItself, written: "Good morning");
        await UntilIdleWith("U:Good morning | A:Answer morning.");
        Assert.Single(_engines.Prompts);
    }

    [Fact]
    public async Task OutOfCharacter_DirectsTheCharacter_AndIsNoPartOfTheConversation()
    {
        Start();
        _engines.Json = """{"change":"Mira uses long words.","answer":"She will use long words now."}""";
        var changes = 0;
        _loop.DirectionsChanged += () => changes++;

        _loop.Say("Out of character: lets make you more smarter");
        await UntilIdleWith("U:Out of character: lets make you more smarter | A:She will use long words now.");

        // Only this conversation knows of it, not the character that is stored.
        Assert.Equal((1, "{{char}} uses long words."), (changes, Assert.Single(_memory.Directions)));
        Assert.Empty(_memory.Character.Changes);
        Assert.Equal(_memory.Directions, _memory.Directed.Changes);
        Assert.All(_messages.Values, m => Assert.True(m.IsAside));
        Assert.Empty(_memory.Messages);

        // While the answer is spoken, the engine reads the prompt with the new rule, so the next reply need not.
        await Until(() => _engines.Prompts.Count == 1);
        Assert.Contains("- Mira uses long words.", _engines.Prompts[0][0].Text);
        Assert.Equal(1, _engines.Samplers[0].MaxReplyTokens);
        _mic.Say(1);
        await Until(() => _loop.State == ConversationState.Idle && Transcript().EndsWith("U:said 1 | A:Answer 1."));
        Assert.Contains("count more than everything above", _engines.Prompts[^1][0].Text);
        Assert.Contains("- Mira uses long words.", _engines.Prompts[^1][0].Text);
        Assert.Equal(2, _memory.Messages.Count);

        // A question changes nothing.
        _engines.Json = """{"change":"","answer":"You can change anything."}""";
        _loop.Say("OOC what can I do?");
        await Until(() => _loop.State == ConversationState.Idle && Transcript().EndsWith("A:You can change anything."));
        Assert.Equal(1, changes);

        // Without it, the character is as before.
        await _memory.RemoveDirectionAsync("{{char}} uses long words.");
        _mic.Say(1);
        await Until(() => _loop.State == ConversationState.Idle && _memory.Messages.Count == 4);
        Assert.DoesNotContain("long words", _engines.Prompts[^1][0].Text);
    }

    [Fact]
    public async Task Direction_CanBeSpoken_AfterTheWordAlone_OrTheButton_ButOnlyOnce()
    {
        Start();
        _engines.Json = """{"change":"Mira whispers.","answer":"She will whisper."}""";
        var changes = new List<bool>();
        _loop.DirectsNextChanged += directs => Locked(() => changes.Add(directs));

        // Whoever pauses after the word is asked for the rest, and that is the direction.
        _engines.Heard = "Direction.";
        _mic.Say(1);
        await Until(() => _loop.DirectsNext && _loop.State == ConversationState.Idle && Transcript() == "U:Direction. | A:What should be different?");
        _engines.Heard = "Whisper from now on.";
        _mic.Say(1);
        await Until(() => _loop.State == ConversationState.Idle && Transcript().EndsWith("U:Direction: Whisper from now on. | A:She will whisper."));
        Assert.Equal(["{{char}} whispers."], _memory.Directions);
        Assert.Empty(_memory.Messages);

        _mic.Say(1);
        await Until(() => _loop.State == ConversationState.Idle && _memory.Messages.Count == 2);
        Assert.Equal("Whisper from now on.", _memory.Messages[0].Text);
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public async Task WhatHappens_IsPartOfTheConversation_AndAnActionAloneIsAReaction()
    {
        _engines.FollowsManner = true;
        Start(narrates: false);
        var warned = false;
        _loop.MoodsForgotten += () => warned = true;
        _engines.Reply = ["*catches ", "the glass*"];
        for (var i = 1; i <= 4; i++)
        {
            _loop.Say("Narration: I spill my drink.");
            await Until(() => _loop.State == ConversationState.Idle && _memory.Messages.Count == i * 2);
        }

        Assert.StartsWith("U:*I spill my drink.* | A:*catches the glass*", Transcript());
        Assert.All(_messages.Values, m => Assert.True(m is { IsAside: false, Position: not null }));
        Assert.Equal(["*I spill my drink.*", "*catches the glass*"], _memory.Messages.Take(2).Select(m => m.Text));

        // Nothing was said, so there is nothing to speak and no tone of voice to miss.
        Assert.Empty(_engines.Spoken);
        Assert.False(warned);
    }

    [Fact]
    public async Task Reaction_IsReadByTheNarrator_WhenWanted()
    {
        Start(narrator: "n", narrates: false);
        _engines.Reply = ["*catches the glass* Careful."];
        _loop.Say("*I spill my drink.*");
        await UntilIdleWith("U:*I spill my drink.* | A:*catches the glass* Careful.");
        Assert.Equal(["n", "v"], _engines.VoicesUsed);
    }

    [Fact]
    public async Task WhatHappens_CanBeSpoken_AfterTheWordAlone_OrTheButton_ButOnlyOnce()
    {
        Start();
        var changes = new List<bool>();
        _loop.TellsNextChanged += tells => Locked(() => changes.Add(tells));

        // Whoever pauses after the word has ended the turn. It is not answered: the rest is still to come.
        _engines.Heard = "Narration.";
        _mic.Say(1);
        await Until(() => _loop.TellsNext && _loop.State == ConversationState.Idle);
        Assert.Empty(_memory.Messages);
        _engines.Heard = "The lights go out.";
        _mic.Say(1);
        await Until(() => _loop.State == ConversationState.Idle && _memory.Messages.Count == 2);
        _mic.Say(1);
        await Until(() => _loop.State == ConversationState.Idle && _memory.Messages.Count == 4);
        Assert.Equal(["*The lights go out.*", "The lights go out."], _memory.Messages.Where(m => m.Role == ChatRole.User).Select(m => m.Text));
        Assert.Equal([true, false], changes);

        // Typed words come from a box that says itself what they are.
        _loop.TellsNext = true;
        _loop.Say("Hello.");
        await Until(() => _loop.State == ConversationState.Idle && _memory.Messages.Count == 6);
        Assert.Equal("Hello.", _memory.Messages[^2].Text);
        Assert.True(_loop.TellsNext);
    }

    [Theory]
    [InlineData("Out of character: be smarter.", "be smarter.")]
    [InlineData("out-of-character, be smarter", "be smarter")]
    [InlineData("Out of character. Let's make you smarter.", "Let's make you smarter.")]
    [InlineData("(OOC: be smarter)", "be smarter")]
    [InlineData("ooc be smarter", "be smarter")]
    [InlineData(" Out of character ", "")]
    [InlineData("Direction: be smarter.", "be smarter.")]
    [InlineData("Direction. Be smarter.", "Be smarter.")]
    [InlineData("direction, be smarter", "be smarter")]
    [InlineData("Direction.", "")]
    [InlineData("Direction matters more than speed.", null)]
    [InlineData("Directions, please!", null)]
    [InlineData("That was out of character for you.", null)]
    [InlineData("Oocytes are cells.", null)]
    [InlineData("", null)]
    public void OutOfCharacter_CountsOnlyAtTheStart(string text, string? wish) =>
        Assert.Equal((wish is not null, wish ?? ""), (OutOfCharacter.TryRead(text, out var read), read));

    [Theory]
    [InlineData(" be smarter ", "Direction: be smarter")]
    [InlineData("OOC: be smarter", "OOC: be smarter")]
    public void Direction_FromTheButton_IsShownWithTheWordForIt_ButNotTwice(string typed, string shown)
    {
        Assert.Equal(shown, OutOfCharacter.Write(typed));
        Assert.Equal((true, "be smarter"), (OutOfCharacter.TryRead(shown, out var wish), wish));
    }

    [Fact]
    public async Task OutOfCharacter_KeepsTheUsersWordsWhenTheModelWritesNonsense_AndNeverTooManyRules()
    {
        var mira = new Character { Id = "mira", Name = "Mira" };
        _engines.Json = "nonsense";
        Assert.Equal(("be kind", "Done."), await OutOfCharacter.AskAsync(_engines, new(), mira, "be kind", TestContext.Current.CancellationToken));
        Assert.Equal("", (await OutOfCharacter.AskAsync(_engines, new(), mira, "", TestContext.Current.CancellationToken)).Change);

        for (var i = 0; i < 30; i++)
        {
            mira = OutOfCharacter.Add(mira, $"Rule {i}");
        }

        mira = OutOfCharacter.Add(mira, "rule 15");
        Assert.Equal((20, "Rule 10", "rule 15"), (mira.Changes.Count, mira.Changes[0], mira.Changes[^1]));
    }

    [Fact]
    public async Task Narration_IsShownAndRemembered_ButNotSpoken()
    {
        Start();
        _engines.Reply = ["*She looks", " up.* You are ", "late. *The fire crackles.*"];
        _mic.Say(1);
        await UntilIdleWith("U:said 1 | A:*She looks up.* You are late. *The fire crackles.*");
        Assert.Equal(["You are late."], _engines.Spoken);
        Assert.Equal("*She looks up.* You are late. *The fire crackles.*", _memory.Messages[^1].Text);

        // Nothing to say is no reason to get stuck.
        _engines.Reply = ["*She only nods.*"];
        _mic.Say(2);
        await Until(() => _loop.State == ConversationState.Idle && Transcript().EndsWith("A:*She only nods.*"));
        Assert.Single(_engines.Spoken);
    }

    [Fact]
    public async Task Mood_OnlyReachesTheVoice()
    {
        _engines.FollowsManner = true;
        Start(manner: "Slow and gravelly");
        _engines.Reply = ["[warm, ", "teasing] You are ", "late. Sit."];
        _mic.Say(1);
        await UntilIdleWith("U:said 1 | A:You are late. Sit.");
        Assert.Equal(["You are late.", "Sit."], _engines.Spoken);
        Assert.Equal(["Slow and gravelly. Warm, teasing.", "Slow and gravelly. Warm, teasing."], _engines.Manners);
        Assert.Equal("[warm, teasing] You are late. Sit.", _memory.Messages[^1].Text);
        Assert.Contains("square brackets", _engines.Prompts[^1][0].Text);

        // A new mood in the middle counts from the next sentence; a model that forgets the mood is still heard.
        _engines.Reply = ["Fine. [", "scared] Who is ", "there?"];
        _mic.Say(2);
        await UntilIdleWith("U:said 1 | A:You are late. Sit. | U:said 2 | A:Fine. Who is there?");
        Assert.Equal(["Slow and gravelly.", "Slow and gravelly. Scared."], _engines.Manners[^2..]);

        // A reply with nothing to say is no reply.
        _engines.Reply = ["[bored]"];
        _mic.Say(3);
        await Until(() => _loop.State == ConversationState.Idle && Transcript().EndsWith("U:said 3"));

        // Three of the last four replies without a mood: the user hears why the voice sounds flat, once.
        var warnings = 0;
        _loop.MoodsForgotten += () => Interlocked.Increment(ref warnings);
        foreach (var number in new[] { 4, 5, 6 })
        {
            _engines.Reply = ["Hm."];
            _mic.Say(number);
            await Until(() => _loop.State == ConversationState.Idle && Transcript().EndsWith($"U:said {number} | A:Hm."));
        }

        Assert.Equal(1, warnings);
    }

    [Fact]
    public async Task VoicesWithoutMoods_GetTheReplyAsItIs()
    {
        Start(manner: "Slow and gravelly");
        _engines.Reply = ["[warm] Hello."];
        _mic.Say(1);
        await UntilIdleWith("U:said 1 | A:Hello.");
        Assert.Equal(["Hello."], _engines.Spoken);
        Assert.DoesNotContain("square brackets", _engines.Prompts[^1][0].Text);

        // Moods from a voice used before are not shown to the model again.
        _mic.Say(2);
        await UntilIdleWith("U:said 1 | A:Hello. | U:said 2 | A:[warm] Hello.".Replace("[warm] ", ""));
        Assert.Equal("Hello.", _engines.Prompts[^1][^2].Text);
        Assert.All(_engines.Manners, m => Assert.Null(m));
    }

    [Fact]
    public async Task Narration_IsReadByTheNarrator_InOrder_WhenWanted()
    {
        _engines.FollowsManner = true;
        Start(narrator: "n", narrates: true);
        _engines.Reply = ["[warm] *Mira looks", " up from the book.* You are ", "late. I *never* wait. *The fire crackles.*"];
        _mic.Say(1);
        await UntilIdleWith("U:said 1 | A:*Mira looks up from the book.* You are late. I *never* wait. *The fire crackles.*");
        Assert.Equal(["Mira looks up from the book.", "You are late.", "I never wait.", "The fire crackles."], _engines.Spoken);
        Assert.Equal(["n", "v", "v", "n"], _engines.VoicesUsed);
        Assert.Equal([ReadAloud.NarratorManner, "Warm.", "Warm.", ReadAloud.NarratorManner], _engines.Manners);
    }

    [Fact]
    public async Task Narration_StaysSilent_WithoutANarrator_OrWhenTheCharacterDoesNotNarrate()
    {
        Start(narrator: "n", narrates: false);
        _engines.Reply = ["*Mira looks up.* You are late."];
        _mic.Say(1);
        await UntilIdleWith("U:said 1 | A:*Mira looks up.* You are late.");
        Assert.Equal(["You are late."], _engines.Spoken);
        Assert.Equal(["v"], _engines.VoicesUsed);
    }

    [Fact]
    public async Task RunawayReplies_AreEnded_AndRememberedAsShown()
    {
        Start(sentences: 2);
        _engines.Reply = ["One. Two. ", "Three. Four. Five. ", "Six."];
        _mic.Say(1);
        await UntilIdleWith("U:said 1 | A:One. Two. Three. Four.");
        Assert.Equal(["One.", "Two.", "Three.", "Four."], _engines.Spoken);
        Assert.Equal("One. Two. Three. Four.", _memory.Messages[^1].Text);
        Assert.Contains("at most 2 sentences", _engines.Prompts[^1][0].Text);

        _engines.Reply = ["Sit.\nPeter: ", "Thanks!"];
        _mic.Say(2);
        await UntilIdleWith("U:said 1 | A:One. Two. Three. Four. | U:said 2 | A:Sit.");
    }

    [Fact]
    public async Task OldConversation_GoesOnWithoutAnOpening()
    {
        Start("Sit down.", [new(ChatRole.User, "Hi."), new(ChatRole.Assistant, "Hello.")], opensItself: true);
        _mic.Say(1);
        await UntilIdleWith("U:said 1 | A:Answer 1.");
    }

    [Fact]
    public async Task SpeakingOverTheCharacter_StopsIt_AndItRemembersOnlyWhatWasHeard()
    {
        Start();
        _engines.Reply = ["First part. ", "Second part. ", "Third part."];
        _output.Hold = true;
        _mic.Say(1);
        await Until(() => _loop.State == ConversationState.Speaking);

        _mic.StartSaying(2);
        await Until(() => _output.Cleared && _loop.State == ConversationState.Listening);
        _output.Hold = false;
        _engines.Reply = null;
        _mic.Finish();

        await UntilIdleWith("U:said 1 | A:First part… | U:said 2 | A:Answer 2.");
        Assert.Equal("First part…", _engines.Prompts[^1][^2].Text);
    }

    [Fact]
    public async Task GoingOnBeforeTheAnswer_GetsOneAnswerToBoth()
    {
        Start();
        _engines.ThinkForever = true;
        _mic.Say(1);
        await Until(() => _loop.State == ConversationState.Thinking);

        _mic.StartSaying(2);
        await Until(() => _loop.State == ConversationState.Listening);
        _engines.ThinkForever = false;
        _mic.Finish();

        await UntilIdleWith("U:said 1 | U:said 2 | A:Answer 2.");
        Assert.Equal("said 1\nsaid 2", _engines.Prompts[^1][^1].Text);
    }

    [Fact]
    public async Task TalkButton_StopsTheCharacterAtOnce_AndAnswersWaitingWordsWhenNothingIsSaid()
    {
        Start();
        _engines.ThinkForever = true;
        _loop.Say("typed");
        await Until(() => _loop.State == ConversationState.Thinking);

        _loop.StartTalking();
        Assert.Equal(ConversationState.Listening, _loop.State);
        _engines.ThinkForever = false;
        _loop.StopTalking();

        await UntilIdleWith("U:typed | A:Answer typed.");
    }

    /// <summary>A Bluetooth headset can stop delivering at any moment, and Windows does not say so.</summary>
    [Fact]
    public async Task MicrophoneGoesQuiet_WhenTheButtonIsReleased_TheUserStillGetsAnAnswer()
    {
        Start(input: new SteadyInput(_mic));
        _loop.StartTalking();
        _mic.StartSaying(1);
        await Until(() => _engines.HeardFrames >= 10);
        _loop.StopTalking();

        await UntilIdleWith("U:said 1 | A:Answer 1.");
    }

    /// <summary>Whoever reads the log finds out which step was slow.</summary>
    [Fact]
    public async Task DebugLog_TellsWhereTheTimeWent()
    {
        DebugLog.IsOn = true;
        try
        {
            Start();
            _loop.StartTalking();
            _mic.StartSaying(1);
            await Until(() => _engines.HeardFrames >= 10);
            _loop.StopTalking();
            _mic.Finish();
            await UntilIdleWith("U:said 1 | A:Answer 1.");

            Assert.Contains(DebugLog.Read(), e => e.Area == "Talk button" && e.Title.StartsWith("Let go after ", StringComparison.Ordinal));
            Assert.Contains(DebugLog.Read(), e => e.Area == "Reply"
                && System.Text.RegularExpressions.Regex.IsMatch(e.Title, @"^First sound after [\d.]+ s \(last sound from the microphone [\d.]+, waiting for the reply before [\d.]+, writing down [\d.]+, prompt [\d.]+, first word [\d.]+, voice [\d.]+\)$"));
        }
        finally
        {
            DebugLog.IsOn = false;
        }
    }

    [Fact]
    public async Task Interrupt_WithoutAWordSpoken_LeavesNoEmptyMessage()
    {
        Start();
        _engines.ThinkForever = true;
        _loop.Say("typed");
        await Until(() => _loop.State == ConversationState.Thinking);

        _loop.Interrupt();

        await UntilIdleWith("U:typed");
    }

    [Fact]
    public async Task ChangedModels_GoOnWithTheSameConversation()
    {
        Start("Sit down.", [new(ChatRole.Assistant, "Sit down."), new(ChatRole.User, "Why?"), new(ChatRole.Assistant, "Because.")]);
        _loop.Say("typed");

        await UntilIdleWith("U:typed | A:Answer typed.");

        Assert.Equal([4, 5], _messages.Keys.Order());
        Assert.Equal("Because.", _engines.Prompts[^1][^2].Text);
        Assert.Equal(5, _memory.Messages.Count);
    }

    [Fact]
    public async Task SoundWithoutWords_IsNotAnswered()
    {
        Start("Hello.");
        await UntilIdleWith("A:Hello.");
        _mic.Say(0);
        await Until(() => _states.Contains(ConversationState.Transcribing));

        await UntilIdleWith("A:Hello.");
        Assert.Empty(_engines.Prompts);
    }

    [Fact]
    public async Task BrokenEngineOrMicrophone_EndsTheConversationWithItsMessage()
    {
        Start();
        _engines.Failure = new EngineException("engine gone");
        _loop.Say("typed");
        Assert.Equal("engine gone", (await Assert.ThrowsAsync<EngineException>(() => _running.WaitAsync(Patience, TestContext.Current.CancellationToken))).Message);

        Start();
        _mic.Fail(new EngineException("unplugged"));
        Assert.Equal("unplugged", (await Assert.ThrowsAsync<EngineException>(() => _running.WaitAsync(Patience, TestContext.Current.CancellationToken))).Message);
    }

    /// <summary>Plays the character for 3 s at some loudness, then adds the user on top.</summary>
    [Theory]
    [InlineData(0.3f, 0.1f, true)]
    [InlineData(0.3f, 0.01f, false)]
    [InlineData(0.0f, 0.02f, true)]
    [InlineData(1.0f, 0.3f, true)]
    public void EchoGuard_HearsTheUserOverTheCharacter(float echo, float user, bool heard)
    {
        var time = new FakeTimeProvider();
        var guard = new EchoGuard(time);
        var random = new Random(1);
        var falseAlarms = 0;
        var heardFrames = 0;
        for (var i = 0; i < 110; i++)
        {
            // Speech gets louder and quieter all the time.
            var level = 0.1f * (0.3f + (0.7f * (float)random.NextDouble()));
            guard.AddPlayed(Enumerable.Repeat(level, 100).ToArray());
            var isUserTalking = i >= 94;
            var isEcho = guard.IsEcho(Enumerable.Repeat((level * echo) + (isUserTalking ? user : 0.0005f), 512).ToArray());
            falseAlarms += !isUserTalking && !isEcho ? 1 : 0;
            heardFrames += isUserTalking && !isEcho ? 1 : 0;
            time.Advance(TimeSpan.FromMilliseconds(32));
        }

        Assert.InRange(falseAlarms, 0, 2);
        Assert.Equal(heard, heardFrames >= 4);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(guard.IsEcho(new float[512]));
    }

    [Fact]
    public async Task TalkModels_FollowCharacterThenProfileThenLibrary()
    {
        using var files = new TestModelFiles();
        var ct = TestContext.Current.CancellationToken;
        var data = files.PathOf("data");
        var library = await ModelLibrary.LoadAsync(data, BackendRegistry.Discover(AppContext.BaseDirectory), ct);
        var profiles = await Profiles.LoadAsync(data, ct);
        var mira = new Character { Id = "mira", Name = "Mira" };
        var problem = Assert.Throws<ModelLibraryException>(() => TalkModels.Choose(mira, library, profiles));
        Assert.Contains("chat model", problem.Message);
        Assert.True(problem.IsMissing);
        foreach (var name in new[] { "chat1.gguf", "chat2.gguf", "chat3.gguf" })
        {
            await library.AddAsync(files.WriteChatModel(name), ct: ct);
        }

        await library.AddAsync(files.WriteWhisper("stt1.bin"), ct: ct);
        await library.AddAsync(files.WriteWhisper("stt2.bin"), ct: ct);
        await library.AddAsync(files.WriteOnnx("voice.onnx", "tokens", "style", "speed"), ct: ct);

        Assert.Equal(("chat1", "stt1"), Ids(mira));
        await profiles.SaveAsync(new ModelProfile { Id = "talk", Name = "Talk", Models = [new("chat2", 4096), new("stt2")] }, ct);
        Assert.Equal(("chat2", "stt2"), Ids(mira));
        Assert.Equal(4096, TalkModels.Choose(mira, library, profiles).Chat.Settings.ContextSize);
        await profiles.SaveAsync(new ModelProfile { Id = "other", Name = "Other", Models = [new("stt1")] }, ct);
        await profiles.SetActiveAsync("other", ct);
        Assert.Equal(("chat1", "stt1"), Ids(mira));
        await profiles.SetActiveAsync("talk", ct);
        Assert.True(TalkModels.Choose(mira, library, profiles).IsSameAs(TalkModels.Choose(mira, library, profiles)));
        Assert.Equal(("chat3", "stt2"), Ids(mira with { ModelOverrides = new() { Chat = "chat3" } }));

        (string, string) Ids(Character character)
        {
            var models = TalkModels.Choose(character, library, profiles);
            return (models.Chat.Id, models.SpeechToText.Id);
        }
    }

    /// <summary>The loudness of a turn is its number, so the fake recogniser can tell turns apart.</summary>
    internal sealed class FakeMic : IAudioInput
    {
        private readonly Channel<float[]> _blocks = Channel.CreateUnbounded<float[]>();

        public void Say(int number)
        {
            StartSaying(number);
            Finish();
        }

        public void StartSaying(int number) => _blocks.Writer.TryWrite([.. Enumerable.Repeat((number + 1) / 100f, 512 * 10)]);

        /// <summary>Negative samples are no speech for the detector here.</summary>
        public void MakeNoise(float loudness) => _blocks.Writer.TryWrite([.. Enumerable.Repeat(-loudness, 512 * 40)]);

        public void Finish() => _blocks.Writer.TryWrite(new float[512 * 12]);

        public void Fail(Exception error) => _blocks.Writer.TryComplete(error);

        public IAsyncEnumerable<float[]> CaptureAsync(CancellationToken ct) => _blocks.Reader.ReadAllAsync(ct);
    }

    internal sealed class FakeEngines : IVoiceActivityDetector, ISpeechToText, ILlmEngine, ITextToSpeech
    {
        public List<IReadOnlyList<ChatMessage>> Prompts { get; } = [];

        public List<SamplerSettings> Samplers { get; } = [];

        public string[]? Reply { get; set; }

        public volatile bool ThinkForever;

        public Exception? Failure { get; set; }

        public int FrameSize => 512;

        public IReadOnlyList<VoiceInfo> Voices => [new("v", "V", "en-US")];

        public int SampleRate => 1000;

        public volatile int HeardFrames;

        public float GetSpeechProbability(ReadOnlySpan<float> frame)
        {
            HeardFrames++;
            return frame[0] > 0 ? 1 : 0;
        }

        public void Reset()
        {
        }

        public Task<Transcript> TranscribeAsync(ReadOnlyMemory<float> pcm16kMono, string language, CancellationToken ct)
        {
            var number = (int)Math.Round(pcm16kMono.ToArray().Max() * 100) - 1;
            return Task.FromResult(new Transcript(Heard ?? (number == 0 ? "" : $"said {number}"), language));
        }

        /// <summary>What speech recognition writes down, instead of what was said.</summary>
        public string? Heard { get; set; }

        public async IAsyncEnumerable<string> StreamReplyAsync(
            IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, [EnumeratorCancellation] CancellationToken ct)
        {
            Prompts.Add(messages);
            Samplers.Add(sampler);
            await Task.Yield();
            if (Failure is { } failure)
            {
                throw failure;
            }

            if (ThinkForever)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            foreach (var piece in Reply ?? ["Answer ", messages[^1].Text.Split(' ', '\n')[^1], "."])
            {
                yield return piece;
            }
        }

        public List<string> Spoken { get; } = [];

        public bool FollowsManner { get; set; }

        public List<string?> Manners { get; } = [];

        public List<string> VoicesUsed { get; } = [];

        public Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, string? manner, CancellationToken ct)
        {
            Manners.Add(manner);
            return SynthesizeAsync(text, voiceId, speed, ct);
        }

        public Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, CancellationToken ct)
        {
            Spoken.Add(text);
            VoicesUsed.Add(voiceId);
            return Task.FromResult(new SpeechAudio([0.5f], SampleRate));
        }

        public Task<string> WriteJsonAsync(IReadOnlyList<ChatMessage> messages, string schema, SamplerSettings sampler, CancellationToken ct) =>
            Json is { } json ? Task.FromResult(json) : throw new NotSupportedException();

        public string? Json { get; set; }

        public Task<int> CountTokensAsync(string text, CancellationToken ct) => Task.FromResult(1);

        public Task LoadAsync(string modelPath, CancellationToken ct) => Task.CompletedTask;

        public Task LoadAsync(string modelPath, bool useGpu, CancellationToken ct) => Task.CompletedTask;

        public Task LoadAsync(LlmOptions options, CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    internal sealed class FakeOutput : IAudioOutput, IAudioSession
    {
        private readonly List<TaskCompletionSource> _playing = [];

        public volatile bool Hold;

        public volatile bool Cleared;

        public Task<IAudioSession> OpenAsync(int sampleRate, CancellationToken ct, SoundPlace? place = null) => Task.FromResult<IAudioSession>(this);

        public Task Enqueue(SpeechAudio audio, Action? started = null)
        {
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_playing)
            {
                // Like a real device: a sentence starts when the one before it is over.
                if (!Hold || _playing.All(p => p.Task.IsCompleted))
                {
                    started?.Invoke();
                }

                _playing.Add(finished);
            }

            if (!Hold)
            {
                finished.SetResult();
            }

            return finished.Task;
        }

        public void Clear()
        {
            Cleared = true;
            lock (_playing)
            {
                _playing.ForEach(p => p.TrySetCanceled());
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
