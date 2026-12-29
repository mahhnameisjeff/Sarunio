using System.Runtime.CompilerServices;
using System.Text;
using Sarunio.Core.Audio;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Privacy;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

/// <summary>Scenes with several characters: who speaks, whose words are whose, and what each of them remembers.</summary>
[Collection(RealModels.Name)]
public sealed class SceneTests : IAsyncLifetime
{
    private static readonly Character Emma = new() { Id = "emma", Name = "Emma", Persona = "{{char}} runs a bookshop.", Style = "Relaxed.", Lore = [new LoreEntry { Keys = ["cat"], Text = "{{char}} has a cat called Pepper." }] };
    private static readonly Character Mira = new() { Id = "mira", Name = "Mira", Persona = "{{char}} is a smuggler.", Changes = ["Be brief with {{user}}."] };
    private static readonly Character Viktor = new() { Id = "viktor", Name = "Viktor Hale", Persona = "{{char}} is a retired captain." };

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sarunio-" + Guid.NewGuid().ToString("N"));
    private readonly ChatHistoryStore _store;
    private readonly ConversationTests.FakeMic _mic = new();
    private readonly ConversationTests.FakeEngines _engines = new();
    private readonly ConversationTests.FakeOutput _output = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SortedDictionary<int, ConversationMessage> _messages = [];
    private ConversationLoop? _loop;
    private Task _running = Task.CompletedTask;

    public SceneTests() => _store = new ChatHistoryStore(_folder);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _stop.Dispose();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static Cast CastOf(params Character[] members) =>
        Cast.Of(new Scene { Id = "scene:test", CharacterIds = [.. members.Select(m => m.Id)], Setting = "A storm. {{user}} is wet." }, members);

    private static ChatMessage User(string text) => new(ChatRole.User, text);

    private static ChatMessage By(Character character, string text) => new(ChatRole.Assistant, text) { By = new Participant(character.Id, character.Name) };

    private static string Turn(Cast cast, string? language, params ChatMessage[] messages) => string.Join(",", SceneTurns.Choose(cast, messages, language).Select(c => c.Id));

    [Fact]
    public void Cast_NeedsTwoWithDifferentNames()
    {
        var scene = new Scene { Id = Scene.CreateId(), CharacterIds = ["mira", "gone", "emma", "mira"] };
        Assert.True(Scene.IsScene(scene.Id));
        Assert.False(Scene.IsScene("emma"));
        Assert.Equal(["mira", "emma"], Cast.Of(scene, [Emma, Mira, Viktor]).Members.Select(m => m.Id));
        Assert.Equal("Mira and Emma", Cast.Of(scene, [Emma, Mira]).Title);
        Assert.Equal("Rainy night", Cast.Of(scene with { Name = " Rainy night " }, [Emma, Mira]).Title);
        Assert.Contains("Only Mira is left", Assert.Throws<SceneException>(() => Cast.Of(scene, [Mira, Viktor])).Message);
        Assert.Contains("Nobody", Assert.Throws<SceneException>(() => Cast.Of(scene, [])).Message);
        Assert.Contains("called Mira", Assert.Throws<SceneException>(() => Cast.Of(scene, [Mira, Emma with { Name = "mira" }])).Message);
        Assert.Equal("Emma, Mira and Viktor Hale", CastOf(Emma, Mira, Viktor).Names);
        Assert.True(CastOf(Emma, Mira).IsSameAs(CastOf(Emma, Mira)));
        Assert.False(CastOf(Emma, Mira).IsSameAs(CastOf(Emma, Mira with { Persona = "Other." })));
    }

    [Fact]
    public void WhoIsNamed_Answers()
    {
        var cast = CastOf(Emma, Mira, Viktor);
        Assert.Equal("viktor", Turn(cast, "en", User("Viktor, have you seen this?")));
        Assert.Equal("viktor", Turn(cast, "en", User("What do you think, Mister Hale?")));
        Assert.Equal("viktor", Turn(cast, "en", User("viktor hale, are you there?")));
        Assert.Equal("viktor,emma", Turn(cast, "en", User("Viktor and Emma, come here.")));
        Assert.Equal("mira", Turn(cast, "en", User("Hello."), User("Mira's coat is wet.")));

        // Typed without capitals, misheard, and with the endings of other languages.
        Assert.Equal("mira", Turn(cast, "en", User("and you mira?")));
        Assert.Equal("viktor", Turn(cast, "en", User("Victor, tell me more.")));
        Assert.Equal("emma", Turn(cast, "lv", User("Pajautā Emmai.")));
        Assert.Equal("viktor", Turn(cast, null, User("Es ticu Viktoram.")));
    }

    [Fact]
    public void WordsThatOnlyLookLikeNames_DoNotCount()
    {
        var cast = CastOf(Emma, Mira with { Name = "Rose" }, Viktor with { Name = "The Old Keeper" });
        Assert.Equal("emma,mira", Turn(cast, "en", User("He rose from the old chair.")));
        Assert.Equal("viktor", Turn(cast, "en", User("Ask the Keeper.")));
        Assert.Equal("emma,mira", Turn(cast, "en", User("The door is open. Old wood.")));
    }

    [Fact]
    public void WithoutAName_WhoSpokeLastAnswers_AndThenTheQuietest()
    {
        var cast = CastOf(Emma, Mira, Viktor);
        Assert.Equal("emma,mira", Turn(cast, "en"));
        Assert.Equal("emma,mira", Turn(cast, "en", User("Hello!")));
        ChatMessage[] talk = [User("Hello!"), By(Emma, "Hi."), By(Mira, "You are late."), User("Sorry.")];
        Assert.Equal("mira,viktor", Turn(cast, "en", talk));

        // The user only listens: everybody gets their turn.
        ChatMessage[] listening = [.. talk, By(Mira, "Fine."), By(Viktor, "Sit down.")];
        Assert.Equal("emma,mira", Turn(cast, "en", listening));
        Assert.Equal("viktor,emma", Turn(cast, "en", [.. listening, By(Emma, "Tea?"), By(Mira, "No.")]));
        Assert.Equal("emma,mira", Turn(CastOf(Emma, Mira), "en", User("Hello!"), By(Emma, "Hi."), By(Mira, "You are late.")));

        // Somebody who has left the scene is not waited for.
        Assert.Equal("emma,mira", Turn(CastOf(Emma, Mira), "en", By(Viktor, "Bye."), User("Hello!")));
    }

    [Fact]
    public void WhoIsLeftOutForLong_SaysSomethingToo()
    {
        var cast = CastOf(Emma, Mira);
        List<ChatMessage> talk = [By(Emma, "Hi."), By(Mira, "Yes?"), User("Emma, how are you?")];
        Assert.Equal("emma", Turn(cast, "en", [.. talk]));
        talk.AddRange([By(Emma, "Good."), User("And the cat, Emma?")]);
        Assert.Equal("emma", Turn(cast, "en", [.. talk]));
        talk.AddRange([By(Emma, "Asleep."), User("Emma, is that her?")]);
        Assert.Equal("emma,mira", Turn(cast, "en", [.. talk]));
    }

    /// <returns>Who says what, in every size of piece, which must all agree.</returns>
    private static async Task<string> ReadAsync(string reply, Cast cast, Character[] speakers, int? sentences = null)
    {
        var results = new List<string>();
        foreach (var size in new[] { 1, 2, 3, 7, 20, Math.Max(1, reply.Length) })
        {
            var parts = new List<(string Name, StringBuilder Text)>();
            var pieces = reply.Chunk(size).Select(c => new string(c)).ToAsyncEnumerable();
            await foreach (var line in new SceneReader(cast, speakers, "Peter", sentences).ReadAsync(pieces, Ct))
            {
                if (parts.Count == 0 || parts[^1].Name != line.Speaker.Id)
                {
                    parts.Add((line.Speaker.Id, new StringBuilder()));
                }

                parts[^1].Text.Append(line.Text);
            }

            results.Add(string.Join(" | ", parts.Select(p => $"{p.Name}={p.Text.ToString().Trim().Replace("\n", "/")}")));
        }

        Assert.All(results, r => Assert.Equal(results[^1], r));
        return results[^1];
    }

    [Theory]
    [InlineData("Emma: Come in.\nMira: Or stay out.", "emma=Come in. | mira=Or stay out.")]
    [InlineData("**Emma:** Come in.\n\n**Mira**: Or stay out.", "emma=Come in. | mira=Or stay out.")]
    [InlineData("Emma: *Emma looks up.* Come in.\n*Mira leans back.* No.", "emma=*Emma looks up.* Come in. | mira=*Mira leans back.* No.")]
    [InlineData("Emma:\nCome in.\nSit down.\nMira: No.", "emma=Come in./Sit down. | mira=No.")]
    [InlineData("Come in.\nMira: No.", "emma=Come in. | mira=No.")]
    [InlineData("Mira: No.\nEmma: Yes.", "mira=No. | emma=Yes.")]
    [InlineData("Emma: Note: the door is open.\nMira: Miracles happen.", "emma=Note: the door is open. | mira=Miracles happen.")]
    [InlineData("Emma: [warm] Come in.\nMira: [dry] No.", "emma=[warm] Come in. | mira=[dry] No.")]
    [InlineData("Emma：请进。\nMira：不。", "emma=请进。 | mira=不。")]
    public async Task EachLine_BelongsToWhoSaysIt(string reply, string expected) => Assert.Equal(expected, await ReadAsync(reply, CastOf(Emma, Mira, Viktor), [Emma, Mira]));

    [Theory]
    [InlineData("Emma: Come in.\nPeter: Thanks!\nMira: No.", "emma=Come in.")]
    [InlineData("Emma: Come in.\nMira: No.\nEmma: Oh well.\nMira: Yes.", "emma=Come in. | mira=No.")]
    [InlineData("Viktor: Aye.\nEmma: Come in.\nMira: No.", "emma=Come in. | mira=No.")]
    [InlineData("Emma: Come in.\nViktor Hale: Aye.\nMira: No.", "emma=Come in. | mira=No.")]
    [InlineData("Viktor: Aye.\nWet boots.", "viktor=Aye./Wet boots.")]
    [InlineData("Peter: Hello?", "")]
    public async Task WhoWasNotAsked_IsLeftOut_AndTheUserSpeaksForThemselves(string reply, string expected) =>
        Assert.Equal(expected, await ReadAsync(reply, CastOf(Emma, Mira, Viktor), [Emma, Mira]));

    [Fact]
    public async Task LongLines_AreCutForEachOfThem()
    {
        Assert.Equal("emma=One. Two. | mira=Five. Six.", await ReadAsync("Emma: One. Two. Three. Four.\nMira: Five. Six. Seven.", CastOf(Emma, Mira), [Emma, Mira], 2));
    }

    [Fact]
    public void Instructions_HaveEverybody_ButNotWhatOnlyOneOfThemKnows()
    {
        var text = PromptBuilder.BuildSceneInstructions(CastOf(Emma, Mira), "Peter", ["Emma has a cat called Pepper."], "They met.", language: "lv", answerSentences: 3, aboutUser: "I am a baker.");
        Assert.Contains("You play Emma and Mira, who are talking with Peter", text);
        Assert.Contains("About Emma:\nEmma runs a bookshop.\nHow Emma talks: Relaxed.", text);
        Assert.Contains("About Mira:\nMira is a smuggler.\nThese rules for Mira count more, and later ones replace earlier ones:\n- Be brief with Peter.", text);
        Assert.Contains("Scene:\nA storm. Peter is wet.", text);
        Assert.Contains("cat called Pepper", text);
        Assert.Contains("\"I am a baker.\"", text);
        Assert.Contains("Latvian", text);
        Assert.Contains("How all of them talk:\nTalk out loud, don't write: mix", text);
        Assert.Contains("React to what Peter just said, as each of them would.", text);
        Assert.Contains("at most 3 sentences", text);
        Assert.EndsWith("What happened so far:\nThey met.", text);
        Assert.DoesNotContain("{{", text);

        var moved = PromptBuilder.BuildSceneInstructions(CastOf(Emma, Mira), "Peter", [], "They met.", place: "They are at the harbor.");
        Assert.Contains("Scene:\nThey are at the harbor.", moved);
        Assert.EndsWith("What happened so far:\nAt first: A storm. Peter is wet.\nThey met.", moved);

        // The user is somebody else in Mira's story.
        Assert.DoesNotContain("baker", PromptBuilder.BuildSceneInstructions(CastOf(Emma, Mira with { KnowsAboutUser = false }), "Peter", [], "", aboutUser: "I am a baker."));
        Assert.Equal("(In the back of Emma's mind, unknown to the others: Peter has a dog. Emma is friendly with Peter. None of it has to be mentioned, unless Peter asks about it.)",
            PromptBuilder.SceneKnowledge(Emma, "Peter", ["{{user}} has a dog"], Relationship.Of(1, "")));
        Assert.Equal("", PromptBuilder.SceneKnowledge(Emma, "Peter", [], Relationship.None));
    }

    private async Task<ConversationMemory> OpenAsync(Cast cast) => new(cast, "Peter", _engines, new SamplerSettings(), 8192, saved: await _store.OpenSceneAsync(cast, Ct), store: _store) { Language = "en" };

    [Fact]
    public async Task OnlyWhoSpeaks_GetsWhatTheyRemember()
    {
        await _store.ChangeMemoryAsync("emma", null, "{{user}} has a sister called Laura.", Ct);
        await _store.SetPinnedAsync("mira", "{{user}} owes {{char}} money.", isPinned: true, Ct);
        await _store.ChangeMemoryAsync("viktor", null, "{{user}} fears dogs.", Ct);
        var memory = await OpenAsync(CastOf(Emma, Mira, Viktor with { RemembersUser = false }));

        var (opening, first) = await memory.BuildSceneTurnAsync(Ct);
        Assert.Equal(["emma", "mira"], first.Select(s => s.Id));
        Assert.Contains("The scene begins", opening[^1].Text);
        Assert.Contains("Peter owes Mira money.", opening[^1].Text);
        Assert.DoesNotContain("Laura", opening[0].Text);

        await memory.AddAsync(User("Emma, hello."), Ct);
        var (prompt, speakers) = await memory.BuildSceneTurnAsync(Ct);
        Assert.Equal(["emma"], speakers.Select(s => s.Id));
        Assert.StartsWith("(In the back of Emma's mind", prompt[^1].Text);
        Assert.Contains("Peter has a sister called Laura.", prompt[^1].Text);
        Assert.EndsWith("Emma, hello.\n\n(Emma answers Peter. Write only the line of Emma.)", prompt[^1].Text);
        Assert.DoesNotContain("owes", prompt[^1].Text);

        await memory.AddAsync(By(Emma, "Hello."), Ct);
        await memory.AddAsync(User("Viktor?"), Ct);
        prompt = (await memory.BuildSceneTurnAsync(Ct)).Prompt;
        Assert.Equal("Emma, hello.", prompt[1].Text);
        Assert.Equal("Emma: Hello.", prompt[2].Text);
        Assert.DoesNotContain("dogs", prompt[^1].Text);

        await memory.AddAsync(By(Viktor, "Aye."), Ct);
        await memory.AddAsync(By(Mira, "Hm."), Ct);
        prompt = (await memory.BuildSceneTurnAsync(Ct)).Prompt;
        Assert.Equal("Viktor Hale: Aye.\nMira: Hm.", prompt[^2].Text);
        Assert.Contains("(Peter says nothing and listens.", prompt[^1].Text);
    }

    [Fact]
    public async Task Scene_IsStoredWithWhoSaidWhat()
    {
        var scene = CastOf(Emma, Mira).Scene;
        await _store.SaveSceneAsync(scene, Ct);
        await _store.SaveSceneAsync(scene with { Name = "Storm" }, Ct);
        Assert.Equal("Storm", Assert.Single(await _store.ListScenesAsync(Ct)).Name);
        Assert.Equal(["emma", "mira"], (await _store.LoadSceneAsync(scene.Id, Ct))!.CharacterIds);

        var memory = await OpenAsync(CastOf(Emma, Mira));
        await memory.AddAsync(User("Hello."), Ct);
        await memory.AddAsync(By(Emma, "Hi."), Ct);
        await memory.AddAsync(By(Mira, "You are late."), Ct);

        // Mira has another name by now.
        memory = await OpenAsync(CastOf(Emma, Mira with { Name = "Captain Mira" }));
        Assert.Equal([null, "Emma", "Captain Mira"], memory.Messages.Select(m => m.By?.Name));
        Assert.Equal("Hello.", Assert.Single(await _store.ListAsync(scene.Id, Ct)).FirstWords);

        // Taken back words take their speakers along.
        Assert.Equal("Hello.", await memory.TakeBackAsync());
        await memory.AddAsync(User("Good evening."), Ct);
        await memory.AddAsync(By(Mira, "Is it?"), Ct);
        Assert.Equal([null, "Mira"], (await OpenAsync(CastOf(Emma, Mira))).Messages.Select(m => m.By?.Name));

        var export = Path.Combine(_folder, "export");
        Directory.CreateDirectory(export);
        var texts = Directory.GetFiles(await FileExport.ExportAsync(_folder, export, ct: Ct), "*.txt", SearchOption.AllDirectories);
        Assert.Contains("Mira, ", await File.ReadAllTextAsync(Assert.Single(texts), Ct));

        await _store.DeleteSceneAsync(scene.Id, Ct);
        Assert.Empty(await _store.ListScenesAsync(Ct));
        Assert.Empty(await _store.ListAsync(scene.Id, Ct));
    }

    [Fact]
    public async Task WhatWasSaidInAScene_IsRememberedAloneByEveryoneWhoWasThere()
    {
        var model = new ConversationMemoryTests.FakeModel { Notes = """{"facts":["Peter has a dog called Rex."],"feeling":"","change":"same"}""" };
        var forgetful = Viktor with { RemembersUser = false };
        var cast = CastOf(Emma, Mira, forgetful);
        var scene = new ConversationMemory(cast, "Peter", model, new SamplerSettings(), 2048, saved: await _store.OpenSceneAsync(cast, Ct), store: _store);
        foreach (var message in new[] { User("I have a dog called Rex."), By(Emma, "How sweet."), By(forgetful, "Aye.") })
        {
            await scene.AddAsync(message, Ct);
        }

        async Task<IReadOnlyList<string>> LearnAloneAsync(Character character)
        {
            var alone = new ConversationMemory(character, "Peter", model, new SamplerSettings(), 2048, saved: await _store.OpenAsync(character.Id, Ct), store: _store);
            alone.Tidy();
            await alone.WaitForTidyingAsync(Ct);
            return await _store.LoadMemoryAsync(character.Id, Ct);
        }

        Assert.Equal(["{{user}} has a dog called Rex."], await LearnAloneAsync(Emma));
        var request = Assert.Single(model.Summarized);
        Assert.Contains("Peter: I have a dog called Rex.\nEmma: How sweet.\nViktor Hale: Aye.", request);

        // Once is enough. Mira said nothing, and Viktor does not remember, also not when he starts to later.
        await LearnAloneAsync(Emma);
        Assert.Empty(await LearnAloneAsync(Mira));
        Assert.Empty(await LearnAloneAsync(forgetful));
        Assert.Empty(await LearnAloneAsync(Viktor));
        Assert.Single(model.Summarized);

        // The other way round: what was said alone is known in the next scene. What was cleared does not come back.
        await _store.ClearMemoryAsync("emma", Ct);
        Assert.Empty(await LearnAloneAsync(Emma));
        var own = new ConversationMemory(Mira, "Peter", model, new SamplerSettings(), 2048, saved: await _store.OpenAsync("mira", Ct), store: _store);
        await own.AddAsync(User("Do you like dogs?"), Ct);
        await own.AddAsync(new ChatMessage(ChatRole.Assistant, "No."), Ct);
        scene = new ConversationMemory(cast, "Peter", model, new SamplerSettings(), 2048, saved: await _store.OpenSceneAsync(cast, Ct), store: _store) { Language = "en" };
        scene.Tidy();
        await scene.WaitForTidyingAsync(Ct);
        await scene.AddAsync(User("Mira?"), Ct);
        Assert.Contains("Peter has a dog called Rex.", (await scene.BuildSceneTurnAsync(Ct)).Prompt[^1].Text);
        Assert.True(await scene.PinAsync("Peter likes tea.", Ct));
        Assert.Equal(["{{user}} likes tea."], await _store.LoadPinnedAsync("emma", Ct));
        Assert.Empty(await _store.LoadPinnedAsync("viktor", Ct));
    }

    [Fact]
    public async Task LongScene_IsSummarisedWithNames()
    {
        var model = new ConversationMemoryTests.FakeModel();
        var memory = new ConversationMemory(CastOf(Emma, Mira), "Peter", model, new SamplerSettings { MaxReplyTokens = 100 }, 2048) { Language = "en" };
        for (var i = 0; i < 12; i++)
        {
            await memory.AddAsync(User($"Word{i} " + string.Join(' ', Enumerable.Repeat("w", 40))), Ct);
            await memory.AddAsync(By(Emma, string.Join(' ', Enumerable.Repeat("e", 40))), Ct);
            await memory.AddAsync(By(Mira, string.Join(' ', Enumerable.Repeat("m", 40))), Ct);
        }

        memory.Tidy();
        await memory.WaitForTidyingAsync(Ct);
        Assert.InRange(memory.SummarizedCount, 1, 33);
        Assert.Contains("\nEmma: e e", model.Summarized[0]);
        Assert.Contains("\nMira: m m", model.Summarized[0]);
        var (prompt, _) = await memory.BuildSceneTurnAsync(Ct);
        Assert.Contains("What happened so far:\nSummary of what happened.", prompt[0].Text);
        Assert.Equal(ChatRole.User, prompt[1].Role);
    }

    private void Start(Cast cast, bool opensItself = false, params ChatMessage[] history)
    {
        var memory = new ConversationMemory(cast, "Peter", _engines, new(), 8192, saved: new SavedConversation(1, history)) { Language = "en" };
        _loop = new ConversationLoop(new ConversationParts
        {
            Character = memory.Character,
            Cast = cast,
            MemberVoices = new Dictionary<string, MemberVoice> { ["emma"] = new("e", 1, "n"), ["mira"] = new("m", 1.2) },
            UserName = "Peter",
            Listener = new Listener(_mic, _engines, new ListeningSettings { EndOfSpeechDelay = TimeSpan.FromMilliseconds(200) }),
            SpeechToText = _engines,
            Language = "en",
            Chat = _engines,
            Sampler = new(),
            Voice = _engines,
            VoiceId = "v",
            Speaker = new Speaker(_output),
            Memory = memory,
            OpensItself = opensItself,
            LastMessageId = history.Length,
        });
        _loop.MessageChanged += m => Locked(() => _messages[m.Id] = m);
        _loop.MessageRemoved += id => Locked(() => _messages.Remove(id));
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
            return string.Join(" | ", _messages.Values.Select(m => $"{m.By?.Name ?? "Peter"}: {m.Text}"));
        }
    }

    private async Task Until(Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string what = "")
    {
        for (var waited = 0; !condition(); waited += 5)
        {
            Assert.False(_running.IsFaulted, _running.Exception?.ToString());
            Assert.True(waited < 10_000, $"Never happened: {what}. State {_loop!.State}, transcript {Transcript()}");
            await Task.Delay(5, Ct);
        }
    }

    private Task UntilIdleWith(string transcript) => Until(() => _loop!.State == ConversationState.Idle && Transcript() == transcript, transcript);

    /// <summary>For one of them the narration is read, for the other only written.</summary>
    [Fact]
    public async Task Narration_IsReadAsEachOfThemHasIt()
    {
        _engines.Reply = ["Emma: *She waves.* Come in.\nMira: *She frowns.* Or stay out."];
        Start(Cast.Of(new Scene { Id = "scene:test", CharacterIds = ["emma", "mira"], Narrates = true }, [Emma, Mira]), opensItself: true);
        await UntilIdleWith("Emma: *She waves.* Come in. | Mira: *She frowns.* Or stay out.");
        Assert.Equal(["She waves.", "Come in.", "Or stay out."], _engines.Spoken);
        Assert.Equal(["n", "e", "m"], _engines.VoicesUsed);
    }

    [Fact]
    public async Task EachSpeaks_InTheirOwnBubbleAndVoice()
    {
        _engines.Reply = ["Emma: Come", " in.\nMi", "ra: Or stay out.\nPeter: Fine."];
        Start(CastOf(Emma, Mira), opensItself: true);
        await UntilIdleWith("Emma: Come in. | Mira: Or stay out.");
        Assert.Equal(["Come in.", "Or stay out."], _engines.Spoken);
        Assert.Equal(["e", "m"], _engines.VoicesUsed);

        // By voice, and whoever was not asked is quiet.
        _engines.Reply = ["Mira: Said what? Sit down.\nEmma: Tea?"];
        _loop!.Say("Mira, may I?");
        await UntilIdleWith("Emma: Come in. | Mira: Or stay out. | Peter: Mira, may I? | Mira: Said what? Sit down.");
        Assert.Equal("(Mira answers Peter. Write only the line of Mira.)", _engines.Prompts[^1][^1].Text.Split("\n\n")[^1]);
        _engines.Reply = ["Mira: Yes.\nEmma: Tea?"];
        _mic.Say(3);
        await Until(() => _loop.State == ConversationState.Idle && Transcript().EndsWith("Peter: said 3 | Mira: Yes. | Emma: Tea?"));
        Assert.Equal([0, 1, 2, 3, 4, 5, 6], _messages.Values.Select(m => m.Position!.Value));
        Assert.All(_messages.Values, m => Assert.True(m.IsComplete));
    }

    [Fact]
    public async Task TheyGoOn_WhileTheUserListens()
    {
        Start(CastOf(Emma, Mira), false, User("Hello."), By(Emma, "Hi."), By(Mira, "Late again."));
        _engines.Reply = ["Emma: Be nice.\nMira: I am."];
        _loop!.GoOn();
        await UntilIdleWith("Emma: Be nice. | Mira: I am.");
        Assert.Contains("(Peter says nothing and listens.", _engines.Prompts[^1][^1].Text);

        // That note is not kept.
        _loop.Say("Emma?");
        await Until(() => _loop.State == ConversationState.Idle && _messages.Count == 4);
        Assert.DoesNotContain(_engines.Prompts[^1], m => m.Text.Contains("listens", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Interrupting_StopsEverybody_AndOnlyWhatWasHeardCounts()
    {
        _output.Hold = true;
        _engines.Reply = ["Emma: One. Two.\nMira: Three."];
        Start(CastOf(Emma, Mira));
        _loop!.Say("Hello.");
        await Until(() => _loop.State == ConversationState.Speaking && Transcript().Contains("Mira: Three."));
        _loop.Interrupt();
        await UntilIdleWith("Peter: Hello. | Emma: One…");
    }

    [Fact]
    public async Task ChosenVoiceModel_IsTheOneMostHave_AndVoicesDiffer()
    {
        using var files = new TestModelFiles();
        var data = files.PathOf("data");
        var library = await ModelLibrary.LoadAsync(data, BackendRegistry.Discover(AppContext.BaseDirectory), Ct);
        await library.AddAsync(files.WriteChatModel("chat1.gguf"), ct: Ct);
        await library.AddAsync(files.WriteChatModel("chat2.gguf"), ct: Ct);
        await library.AddAsync(files.WriteWhisper("stt.bin"), ct: Ct);
        await library.AddAsync(files.WriteOnnx("voice1.onnx", "tokens", "style", "speed"), ct: Ct);
        await library.AddAsync(files.WriteOnnx("voice2.onnx", "tokens", "style", "speed"), ct: Ct);
        static Character With(Character character, string voice, string? chat = null) => character with { Voice = new CharacterVoice { ModelId = voice }, ModelOverrides = new() { Chat = chat } };
        var models = TalkModels.Choose(CastOf(With(Emma, "voice1", "chat2"), With(Mira, "voice2"), With(Viktor, "voice2")), library, await Profiles.LoadAsync(data, Ct));
        Assert.Equal(("chat1", "voice2"), (models.Chat.Id, models.Voice.Id));

        VoiceInfo[] voices = [new("a1", "", "en-US", VoiceGender.Female), new("a2", "", "en-GB", VoiceGender.Female), new("b1", "", "en-US", VoiceGender.Male), new("c1", "", "fr-FR", VoiceGender.Female), new("narrator", "", "en-US")];
        Assert.Equal(["a2", "a1", "b1"], VoiceSelection.TellApart([("a1", false, VoiceGender.Female), ("a1", true, null), ("b1", true, null)], voices, "en"));
        Assert.Equal(["a1", "c1", "a2", "b1"], VoiceSelection.TellApart([("a1", true, null), ("a1", true, null), ("a1", true, null), ("a1", true, null)], voices, "fr"));
        Assert.Equal(["a1", "a1"], VoiceSelection.TellApart([("a1", true, null), ("a1", true, null)], [voices[0]]));
    }

    /// <summary>Whoever is asked answers, nobody speaks for the user, and what one of them remembers stays theirs.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_PlaysAScene()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = Environment.GetEnvironmentVariable("SARUNIO_TEST_CHAT") is { } id ? library.Find(id)! : TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        var sampler = entry.Sampler ?? new SamplerSettings();
        await _store.ChangeMemoryAsync("emma", null, "{{user}} has a sister called Laura who moved to Oslo.", Ct);
        var cast = CastOf(Emma, Mira, Viktor);
        var memory = new ConversationMemory(cast, "Peter", engine, sampler, 8192, entry.Settings.ThinkingTokens ?? 0, await _store.OpenSceneAsync(cast, Ct), _store) { Language = "en" };
        async Task<List<(string Id, string Text)>> SayAsync(string? text)
        {
            if (text is not null)
            {
                await memory.AddAsync(User(text), Ct);
            }

            var (prompt, speakers) = await memory.BuildSceneTurnAsync(Ct);
            var said = new List<(string Id, string Text)>();
            await foreach (var line in new SceneReader(cast, speakers, "Peter", null).ReadAsync(engine.StreamReplyAsync(prompt, sampler, Ct), Ct))
            {
                if (said.Count == 0 || said[^1].Id != line.Speaker.Id)
                {
                    said.Add((line.Speaker.Id, ""));
                }

                said[^1] = (line.Speaker.Id, said[^1].Text + line.Text);
            }

            TestContext.Current.TestOutputHelper?.WriteLine($"> {text}\n{string.Join('\n', said.Select(s => $"{s.Id}: {s.Text}"))}");
            foreach (var (speaker, words) in said)
            {
                await memory.AddAsync(By(cast.Members.First(m => m.Id == speaker), words.Trim()), Ct);
            }

            return said;
        }

        Assert.Equal(["emma", "mira"], (await SayAsync(null)).Select(s => s.Id));
        Assert.Equal(["viktor"], (await SayAsync("Viktor, what is my sister called?")).Select(s => s.Id));
        Assert.DoesNotContain("Laura", memory.Messages[^1].Text);
        Assert.Equal(["mira"], (await SayAsync("Mira, what do you do for a living?")).Select(s => s.Id));
        Assert.Contains("Laura", Assert.Single(await SayAsync("Emma, do you remember what my sister is called?")).Text);
        Assert.Equal(2, (await SayAsync(null)).Count);
    }
}
