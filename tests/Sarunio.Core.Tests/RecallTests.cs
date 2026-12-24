using System.Diagnostics;
using Sarunio.Backends.LlamaServer;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Recall;

namespace Sarunio.Core.Tests;

/// <summary>With the real models, because the real embedding model must not compete with a chat model for the processor while it is timed.</summary>
[Collection(RealModels.Name)]
public sealed class RecallTests : IDisposable
{
    private const string Model = "fake-embedding.gguf";

    private static readonly Character Mira = new()
    {
        Id = "mira",
        Name = "Mira",
        Persona = "{{char}} keeps the harbor tavern.",
        Lore =
        [
            new LoreEntry { Keys = ["Gull"], Text = "The harbor master keeps a pet seal named Biscuit." },
            new LoreEntry { Text = "The tavern is called the Salty Anchor." },
        ],
    };

    private readonly string _folder = Directory.CreateTempSubdirectory("sarunio-recall-").FullName;
    private readonly FakeEmbedding _engine = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private ChatHistoryStore Store => new(_folder);

    private RecallIndex CreateIndex(long conversationId, Character? character = null, FakeEmbedding? engine = null, string model = Model) =>
        new(engine ?? _engine, model, character ?? Mira, "Peter", conversationId, Store);

    /// <summary>Stores a conversation, then starts a new one, which is the one that goes on.</summary>
    private async Task<long> TalkAsync(params string[] lines)
    {
        var conversation = await Store.OpenAsync(Mira.Id, Ct);
        for (var i = 0; i < lines.Length; i++)
        {
            await Store.AddMessageAsync(conversation.Id, i, new ChatMessage(i % 2 == 0 ? ChatRole.User : ChatRole.Assistant, lines[i]), Ct);
        }

        await Store.StartNewAsync(Mira.Id, Ct);
        return conversation.Id;
    }

    private Task<long> TalkAboutTheCatAsync() => TalkAsync(
        "Good evening. Long day at the docks.", "Sit down, the stew is warm.",
        "I have a little cat called Pepper at home.", "[warm] A sailor with a cat? She must keep the rats away.",
        "Mostly she sleeps on my boots.", "Ha. Wise animal.");

    private Task<long> TalkAboutTheWeatherAsync() => TalkAsync(
        "The storm last night was terrible.", "The wind tore two sails in the harbor.",
        "Will the rain stop by morning?", "The fishermen say it will clear up by noon.");

    private async Task<RecallIndex> IndexAsync(long currentId, IReadOnlyList<ChatMessage>? messages = null, IReadOnlyList<string>? facts = null)
    {
        var index = CreateIndex(currentId);
        await index.IndexAsync(messages ?? [], facts ?? [], Ct);
        return index;
    }

    private static Task<IReadOnlyList<RecallHit>> FindAsync(RecallIndex index, string words, int sentFrom = 0, IReadOnlyList<string>? facts = null,
        IReadOnlyCollection<string>? shownFacts = null) =>
        index.FindAsync(words, null, sentFrom, facts ?? [], shownFacts ?? [], [], DateTimeOffset.Now, Ct);

    [Fact]
    public void Passages_EndBeforeTheUsersWords_AndStayWhenTheConversationGoesOn()
    {
        var talk = Enumerable.Range(0, 12).Select(i => new ChatMessage(i % 2 == 0 ? ChatRole.User : ChatRole.Assistant,
            $"Message {i}: " + string.Concat(Enumerable.Repeat("something about the sea ", 6)))).ToList();

        var all = Passages.Cut(talk, "Peter", "Mira", includeOpen: true);
        var earlier = Passages.Cut(talk[..7], "Peter", "Mira", includeOpen: false);

        Assert.All(all, p => Assert.Equal(ChatRole.User, talk[p.FirstMessage].Role));
        Assert.All(all, p => Assert.InRange(p.Text.Length, 1, Passages.LongestPassage));
        Assert.Equal(all.Take(earlier.Count), earlier);
        Assert.Equal(talk.Count, all[^1].End);
        Assert.StartsWith("Peter: Message 0", all[0].Text);
        Assert.Contains("\nMira: Message 1", all[0].Text);
    }

    [Fact]
    public void Passages_LeaveOutMoods_ShortenLongMessages_AndKeepPositions()
    {
        ChatMessage[] talk =
        [
            new(ChatRole.User, "Hello."),
            new(ChatRole.Assistant, "[tense, whispering] Not so loud."),
            new(ChatRole.User, string.Concat(Enumerable.Repeat("very long story ", 100))),
        ];

        var passages = Passages.Cut(talk, "Peter", "Mira", includeOpen: true, offset: 10);

        Assert.Equal("Peter: Hello.\nMira: Not so loud.", passages[0].Text);
        Assert.StartsWith("Peter: very long story very long", passages[1].Text);
        Assert.Equal([(10, 2), (12, 1)], passages.Select(p => (p.FirstMessage, p.MessageCount)));
        Assert.InRange(passages[1].Text.Length, Passages.LongestPassage / 2, Passages.LongestPassage);
        Assert.StartsWith(passages[1].Text["Peter: ".Length..] + " ", talk[2].Text);
    }

    [Fact]
    public async Task Finds_ADetailFromAnEarlierConversation_SaidInOtherWords()
    {
        var cat = await TalkAboutTheCatAsync();
        await TalkAboutTheWeatherAsync();
        var current = (await Store.OpenAsync(Mira.Id, Ct)).Id;
        var index = await IndexAsync(current);

        var hits = await FindAsync(index, "What was the name of my kitten again?");

        var best = Assert.Single(hits);
        Assert.Equal((RecallKind.Passage, cat), (best.Kind, best.ConversationId));
        Assert.Contains("Pepper", best.Text);
        Assert.DoesNotContain("[warm]", best.Text);
        Assert.Contains($"conversation {cat}, messages 1 to 6", best.Origin);
        Assert.Equal("earlier today", RecallIndex.DescribeAge(best.SaidAt, DateTimeOffset.Now));
        Assert.Empty(await FindAsync(index, "Do you sell bread?"));
    }

    [Fact]
    public async Task Vectors_AreMadeOnce_AndAgainOnlyForAnotherModel()
    {
        await TalkAboutTheCatAsync();
        var current = (await Store.OpenAsync(Mira.Id, Ct)).Id;
        await Store.ChangeMemoryAsync(Mira.Id, null, "Peter is a sailor.", Ct);
        await IndexAsync(current, facts: ["Peter is a sailor."]);
        var made = _engine.Texts.Count;
        Assert.True(made >= 3, "Each passage, fact and lore with keys needs a vector.");
        Assert.DoesNotContain("The tavern is called the Salty Anchor.", _engine.Texts);

        var again = new FakeEmbedding();
        Assert.Equal(0, await CreateIndex(current, engine: again).IndexAsync([], ["Peter is a sailor."], Ct));
        Assert.Empty(again.Texts);
        var loaded = CreateIndex(current, engine: again);
        await loaded.LoadAsync(Ct);
        Assert.Contains("Pepper", (await FindAsync(loaded, "my kitten")).Single().Text);

        await Store.ChangeMemoryAsync(Mira.Id, null, "Peter owes Mira money.", Ct);
        Assert.Equal(1, await CreateIndex(current, engine: again).IndexAsync([], ["Peter is a sailor.", "Peter owes Mira money."], Ct));
        Assert.Equal(made + 1, await CreateIndex(current, engine: again, model: "other.gguf").IndexAsync([], ["Peter is a sailor.", "Peter owes Mira money."], Ct));
    }

    [Fact]
    public async Task DeletingAConversation_DeletesItsVectors()
    {
        var cat = await TalkAboutTheCatAsync();
        await TalkAboutTheWeatherAsync();
        var current = (await Store.OpenAsync(Mira.Id, Ct)).Id;
        await IndexAsync(current);
        var (before, _) = await Store.CountVectorsAsync(Ct);

        Assert.True(await Store.DeleteAsync(Mira.Id, cat, Ct));

        Assert.InRange((await Store.CountVectorsAsync(Ct)).Passages, 1, before - 1);
        var index = CreateIndex(current, engine: new FakeEmbedding());
        await index.LoadAsync(Ct);
        Assert.Empty(await FindAsync(index, "my kitten"));
    }

    [Fact]
    public async Task Forgetting_DeletesTheVectors_AndOldConversationsAreNeverRecalledAgain()
    {
        await TalkAboutTheCatAsync();
        var current = (await Store.OpenAsync(Mira.Id, Ct)).Id;
        await Store.ChangeMemoryAsync(Mira.Id, null, "Peter is a sailor.", Ct);
        await IndexAsync(current, facts: ["Peter is a sailor."]);

        await Store.ClearMemoryAsync(Mira.Id, Ct);

        var (passages, others) = await Store.CountVectorsAsync(Ct);
        Assert.Equal((0, 1), (passages, others));
        var index = CreateIndex(current, engine: new FakeEmbedding());
        Assert.Equal(0, await index.IndexAsync([], [], Ct));
        Assert.Empty(await FindAsync(index, "my kitten"));
    }

    [Fact]
    public async Task ChangingAFact_DeletesItsVector()
    {
        var current = (await Store.OpenAsync(Mira.Id, Ct)).Id;
        await Store.ChangeMemoryAsync(Mira.Id, null, "Peter has a cat called Pepper.", Ct);
        await IndexAsync(current, facts: ["Peter has a cat called Pepper."]);

        await Store.ChangeMemoryAsync(Mira.Id, "Peter has a cat called Pepper.", "Peter has a dog.", Ct);

        Assert.Equal((0, 1), await Store.CountVectorsAsync(Ct));
    }

    [Fact]
    public async Task TakingBackMessages_DeletesTheVectorsOfWhatChanges()
    {
        var conversation = await Store.OpenAsync(Mira.Id, Ct);
        ChatMessage[] talk =
        [
            new(ChatRole.User, "I have a cat called Pepper. " + new string('x', 300)), new(ChatRole.Assistant, "Nice."),
            new(ChatRole.User, "The storm was bad. " + new string('y', 300)), new(ChatRole.Assistant, "It was."),
            new(ChatRole.User, "Bye."),
        ];
        for (var i = 0; i < talk.Length; i++)
        {
            await Store.AddMessageAsync(conversation.Id, i, talk[i], Ct);
        }

        await IndexAsync(conversation.Id, talk);
        Assert.Equal(2, (await Store.CountVectorsAsync(Ct)).Passages);

        // Where the first passage ends depends on the message after it.
        await Store.DeleteFromAsync(conversation.Id, 2, Ct);

        Assert.Equal(0, (await Store.CountVectorsAsync(Ct)).Passages);
    }

    [Fact]
    public async Task WhatIsInThePrompt_AndFactsThatAreShown_AreNotRecalled()
    {
        var current = (await Store.OpenAsync(Mira.Id, Ct)).Id;
        ChatMessage[] talk =
        [
            new(ChatRole.User, "I have a cat called Pepper. " + new string('x', 300)), new(ChatRole.Assistant, "Nice."),
            new(ChatRole.User, "The storm was bad."), new(ChatRole.Assistant, "It was."),
        ];
        var facts = new[] { "Peter has a kitten." };
        var index = await IndexAsync(current, talk, facts);

        Assert.Equal([RecallKind.Passage, RecallKind.Fact], (await FindAsync(index, "my kitten", sentFrom: 2, facts)).Select(h => h.Kind).Order());
        Assert.Equal([RecallKind.Fact], (await FindAsync(index, "my kitten", sentFrom: 1, facts)).Select(h => h.Kind));
        Assert.Empty(await FindAsync(index, "my kitten", sentFrom: 1, facts, shownFacts: facts));
    }

    [Fact]
    public async Task ACharacterThatDoesNotRemember_RecallsOnlyLore()
    {
        await TalkAboutTheCatAsync();
        var current = (await Store.OpenAsync(Mira.Id, Ct)).Id;
        var index = CreateIndex(current, Mira with { RemembersUser = false });
        await index.IndexAsync([], ["Peter has a kitten."], Ct);

        var hits = await index.FindAsync("Is there any pet animal around here? My kitten would like company.", null, 0, ["Peter has a kitten."], [], [], DateTimeOffset.Now, Ct);

        Assert.Equal(RecallKind.Lore, Assert.Single(hits).Kind);
    }

    [Fact]
    public async Task Memory_PutsWhatIsRecalledBeforeTheUsersWords_ForThisReplyOnly()
    {
        await TalkAboutTheCatAsync();
        var saved = await Store.OpenAsync(Mira.Id, Ct);
        var memory = new ConversationMemory(Mira, "Peter", new ConversationMemoryTests.FakeModel(), new SamplerSettings(), 4096, saved: saved, store: Store)
        {
            Recall = CreateIndex(saved.Id),
        };
        await memory.AddAsync(new ChatMessage(ChatRole.Assistant, "Back again? What will it be?"), Ct);
        memory.Tidy();
        await memory.WaitForIndexingAsync(Ct);

        await memory.AddAsync(new ChatMessage(ChatRole.User, "What was the name of my kitten again?"), Ct);
        var prompt = await memory.BuildPromptAsync(Ct);

        Assert.StartsWith("(Something you remember that may matter now.", prompt[^1].Text);
        Assert.Contains("- earlier today: Peter: Good evening.", prompt[^1].Text);
        Assert.Contains("Peter: I have a little cat called Pepper at home. Mira: A sailor with a cat?", prompt[^1].Text);
        Assert.EndsWith(")\n\nWhat was the name of my kitten again?", prompt[^1].Text);
        Assert.DoesNotContain("Pepper", prompt[0].Text);
        Assert.Equal(RecallKind.Passage, Assert.Single(memory.LastRecall).Kind);

        await memory.AddAsync(new ChatMessage(ChatRole.Assistant, "Pepper, of course."), Ct);
        await memory.AddAsync(new ChatMessage(ChatRole.User, "Do you sell bread?"), Ct);
        var next = await memory.BuildPromptAsync(Ct);

        Assert.Equal(prompt[0], next[0]);
        Assert.Equal("What was the name of my kitten again?", next[^3].Text);
        Assert.Equal("Do you sell bread?", next[^1].Text);
        Assert.Empty(memory.LastRecall);
    }

    [Fact]
    public async Task Memory_BringsUpLoreThatWasTalkedAboutInOtherWords()
    {
        var saved = await Store.OpenAsync(Mira.Id, Ct);
        var memory = new ConversationMemory(Mira, "Peter", new ConversationMemoryTests.FakeModel(), new SamplerSettings(), 4096, saved: saved, store: Store)
        {
            Recall = CreateIndex(saved.Id),
        };
        await memory.AddAsync(new ChatMessage(ChatRole.User, "Hello."), Ct);
        Assert.DoesNotContain("Biscuit", (await memory.BuildPromptAsync(Ct))[0].Text);
        memory.Tidy();
        await memory.WaitForIndexingAsync(Ct);
        await memory.AddAsync(new ChatMessage(ChatRole.Assistant, "Evening."), Ct);

        await memory.AddAsync(new ChatMessage(ChatRole.User, "Does anybody here keep a pet animal?"), Ct);
        var prompt = await memory.BuildPromptAsync(Ct);

        Assert.Contains("pet seal named Biscuit", prompt[0].Text);
        Assert.Equal("Does anybody here keep a pet animal?", prompt[^1].Text);
        Assert.Equal(RecallKind.Lore, Assert.Single(memory.LastRecall).Kind);
    }

    [Fact]
    public async Task Memory_KeepsWhatIsRecalledWithinItsShareOfTheContext()
    {
        for (var i = 0; i < 8; i++)
        {
            await TalkAsync($"My cat number {i} likes fish. " + string.Concat(Enumerable.Repeat("cat ", 60)), "Cats do.");
        }

        var saved = await Store.OpenAsync(Mira.Id, Ct);
        const int context = 2048;
        var memory = new ConversationMemory(Mira, "Peter", new ConversationMemoryTests.FakeModel(), new SamplerSettings(), context, saved: saved, store: Store)
        {
            Recall = CreateIndex(saved.Id),
        };
        memory.Tidy();
        await memory.WaitForIndexingAsync(Ct);

        await memory.AddAsync(new ChatMessage(ChatRole.User, "Tell me about my cat."), Ct);
        var prompt = await memory.BuildPromptAsync(Ct);

        var recalled = prompt[^1].Text[..prompt[^1].Text.IndexOf(")\n\n", StringComparison.Ordinal)];
        Assert.InRange(recalled.Split('\n').Length - 1, 1, 3);
        Assert.True(recalled.Length <= (context / 10 * 3) + 200, $"{recalled.Length} characters were recalled.");
    }

    [Fact]
    public async Task Memory_StopsMakingVectors_WhenTheUserSpeaks()
    {
        await TalkAboutTheCatAsync();
        await TalkAboutTheWeatherAsync();
        var saved = await Store.OpenAsync(Mira.Id, Ct);
        _engine.HangOnPassages = true;
        var memory = new ConversationMemory(Mira, "Peter", new ConversationMemoryTests.FakeModel(), new SamplerSettings(), 4096, saved: saved, store: Store)
        {
            Recall = CreateIndex(saved.Id),
        };
        await memory.AddAsync(new ChatMessage(ChatRole.User, "Hello."), Ct);
        await memory.BuildPromptAsync(Ct);
        memory.Tidy();
        await _engine.Hanging.Task.WaitAsync(Ct);

        await memory.AddAsync(new ChatMessage(ChatRole.Assistant, "Evening."), Ct);
        await memory.AddAsync(new ChatMessage(ChatRole.User, "What was the name of my kitten?"), Ct);
        var clock = Stopwatch.StartNew();
        var prompt = await memory.BuildPromptAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.InRange(clock.ElapsedMilliseconds, 0, 1000);
        Assert.Equal("What was the name of my kitten?", prompt[^1].Text);
        await memory.WaitForIndexingAsync(Ct);
    }

    [Fact]
    public void Lore_CanBeMentionedByItsText()
    {
        var lore = new ActiveLore(Mira);
        lore.Add("Hello.");

        Assert.False(lore.Mention("Something the character does not know."));
        Assert.True(lore.Mention(" The harbor master keeps a pet seal named Biscuit. "));
        Assert.Contains("The harbor master keeps a pet seal named Biscuit.", lore.GetTexts());
    }

    [Fact]
    public void EmbeddingServer_RunsOnTheProcessor_AndStaysPrivate()
    {
        var arguments = ServerCommand.BuildEmbeddingArguments(new EmbeddingOptions("D:/models/e.gguf", 512), 4321).ToList();
        string Value(string name) => arguments[arguments.IndexOf(name) + 1];

        Assert.Contains("--embeddings", arguments);
        Assert.Equal(("none", "0", "127.0.0.1", "4321"), (Value("--device"), Value("--gpu-layers"), Value("--host"), Value("--port")));
        Assert.Equal(Value("--ctx-size"), Value("--ubatch-size"));
        Assert.Empty(new[] { "--no-ui", "--no-slots", "--offline" }.Except(arguments));
    }

    [Fact]
    public void EmbeddingServer_IsToldHowToSumUp_OnlyWhenTheFileIsSilent()
    {
        Assert.DoesNotContain("--pooling", ServerCommand.BuildEmbeddingArguments(new EmbeddingOptions("e.gguf", 512), 1));
        var arguments = ServerCommand.BuildEmbeddingArguments(new EmbeddingOptions("e.gguf", 512, NeedsPooling: true), 1).ToList();
        Assert.Equal(("mean", "512"), (arguments[arguments.IndexOf("--pooling") + 1], arguments[arguments.IndexOf("--ctx-size") + 1]));
    }

    /// <summary>The server here counts every letter as a token.</summary>
    [Theory]
    [InlineData("short", 512, "short", 0)]
    [InlineData("0123456789012345678901234567890123456789", 28, "01234567890123456789", 1)]
    [InlineData("ααααααααααααααααααα", 28, "ααααααααααααααααααα", 1)]
    public async Task EmbeddingServer_GetsOnlyWhatTheModelCanRead(string text, int contextSize, string expected, int requests)
    {
        var handler = new CountingHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") };

        Assert.Equal(expected, await LlamaServerEmbeddingEngine.ShortenAsync(client, text, contextSize, Ct));
        Assert.Equal(requests, handler.Requests);
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            using var sent = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var tokens = string.Join(',', sent.RootElement.GetProperty("content").GetString()!.Select(_ => "1"));
            return new HttpResponseMessage { Content = new StringContent($$"""{"tokens":[{{tokens}}]}""") };
        }
    }

    [Theory]
    [InlineData("Qwen3 Embedding 0.6b", "Instruct: ", "")]
    [InlineData("Embeddinggemma 300m", "task: search result | query: ", "title: none | text: ")]
    [InlineData("nomic-embed-text-v1.5", "search_query: ", "search_document: ")]
    [InlineData("Multilingual E5 Small", "query: ", "passage: ")]
    [InlineData("multilingual-e5-large-instruct", "Instruct: ", "")]
    [InlineData("Bge Small En v1.5", "Represent this sentence", "")]
    [InlineData("snowflake-arctic-embed-l-v2.0", "query: ", "")]
    [InlineData("snowflake-arctic-embed-m-v1.5", "Represent this sentence", "")]
    [InlineData("jina-embeddings-v5-text-small-retrieval", "Query: ", "Document: ")]
    [InlineData("LFM2.5 Embedding 350M", "query: ", "document: ")]
    [InlineData("Bge M3", "", "")]
    [InlineData("All MiniLM L6 v2", "", "")]
    [InlineData(null, "", "")]
    public void SearchWords_FollowTheModel(string? name, string question, string memory)
    {
        var words = SearchWords.For(null, name);

        Assert.StartsWith(question, words.Question);
        Assert.Equal((question.Length == 0, memory), (words.Question.Length == 0, words.Memory));
    }

    /// <summary>What Qwen3-Embedding 0.6B scores, and the same texts with a model that finds everything alike.</summary>
    [Theory]
    [InlineData(0.232, 0.459, 0.357, 0.448)]
    [InlineData(0.849, 0.896, 0.875, 0.894)]
    public void Limits_FollowWhatTheModelScores(double other, double same, double minimum, double highest)
    {
        var limits = RecallLimits.Between(other, same);

        Assert.Equal((minimum, highest), (Math.Round(limits.Minimum, 3), Math.Round(limits.Highest, 3)));
        Assert.Equal(minimum, limits.ThresholdFor(null), 3);
        Assert.Equal(highest, limits.ThresholdFor(other + (0.7 * (same - other))), 3);
        Assert.InRange(limits.ThresholdFor(other + (0.2 * (same - other))), minimum, highest);
        Assert.Equal(0.45, RecallLimits.Usual.ThresholdFor(null), 3);
    }

    [Fact]
    public async Task Limits_AreMeasuredWithTheWordsOfTheModel_AndRefuseOneThatKnowsNothing()
    {
        var words = new SearchWords("question: ", "memory: ");
        var limits = await RecallLimits.MeasureAsync(_engine, words, Ct);

        Assert.InRange(limits!.Typical, 0, limits.Minimum);
        Assert.Equal(8, _engine.Texts.Count(t => t.StartsWith("memory: Peter: ", StringComparison.Ordinal)));
        Assert.Equal(8, _engine.Texts.Count(t => t.StartsWith("question: ", StringComparison.Ordinal)));

        Assert.Null(await RecallLimits.MeasureAsync(new SameForAll(), words, Ct));
    }

    [Fact]
    public async Task Index_PutsTheWordsOfTheModelBeforeEveryText()
    {
        await TalkAboutTheCatAsync();
        var current = (await Store.OpenAsync(Mira.Id, Ct)).Id;
        var index = new RecallIndex(_engine, "e.gguf", Mira, "Peter", current, Store) { Words = new("Q: ", "M: ") };
        await index.IndexAsync([], [], Ct);
        await index.FindAsync("What was the name of my kitten?", null, 0, [], [], [], DateTimeOffset.Now, Ct);

        Assert.Equal(["Q: What was the name of my kitten?"], _engine.Texts.Where(t => t.StartsWith("Q: ", StringComparison.Ordinal)));
        Assert.True(_engine.Texts.Count > 1 && _engine.Texts.All(t => t.StartsWith("Q: ", StringComparison.Ordinal) || t.StartsWith("M: ", StringComparison.Ordinal)));
    }

    private sealed class SameForAll : IEmbeddingEngine
    {
        public Task LoadAsync(EmbeddingOptions options, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct) => Task.FromResult<IReadOnlyList<float[]>>([.. texts.Select(_ => new[] { 1f, 0f })]);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void EmbeddingAnswer_IsReadInTheOrderOfTheTexts()
    {
        using var answer = System.Text.Json.JsonDocument.Parse("""{"data":[{"index":1,"embedding":[0.5,1]},{"index":0,"embedding":[2,3]}]}""");

        var vectors = LlamaServerEmbeddingEngine.ReadVectors(answer.RootElement, 2);

        Assert.Equal([[2f, 3f], [0.5f, 1f]], vectors);
        Assert.Throws<InvalidOperationException>(() => LlamaServerEmbeddingEngine.ReadVectors(answer.RootElement, 3));
    }

    /// <summary>Uses the embedding model of the real library, as the app would before a reply.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_FindsADetailQuickly_AndLeavesNoProcess()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        var entry = library.Entries.FirstOrDefault(e => e.Role == ModelRole.Embedding && File.Exists(e.Source.Path));
        Assert.SkipWhen(entry is null, "The library has no embedding model.");
        var before = Process.GetProcessesByName("llama-server").Select(p => p.Id).ToHashSet();
        var cat = await TalkAboutTheCatAsync();
        await TalkAboutTheWeatherAsync();
        await TalkAsync("Do you know any songs?", "Only the old sea shanties.", "Sing one for me.", "Not before I have had a drink.");
        var current = (await Store.OpenAsync(Mira.Id, Ct)).Id;

        await using (var manager = new ModelManager(backends))
        {
            var index = (await manager.LoadEmbeddingAsync(entry, Ct)).CreateIndex(Mira, "Peter", current, Store);
            index.KeepsAll = true;
            await index.IndexAsync([], [], Ct);
            index.Prepare("Will that be all for tonight?");
            await index.FindAsync("warm up", "Will that be all for tonight?", 0, [], [], [], DateTimeOffset.Now, Ct);

            var clock = Stopwatch.StartNew();
            var hits = await index.FindAsync("What was the name of my kitten again?", "Will that be all for tonight?", 0, [], [], [], DateTimeOffset.Now, Ct);
            var elapsed = clock.ElapsedMilliseconds;

            var scores = string.Join("; ", hits.Select(h => $"{h.Score:F2} {h.Text[..Math.Min(40, h.Text.Length)]}"));
            TestContext.Current.SendDiagnosticMessage($"Finding took {elapsed} ms. {scores}");
            var best = hits[0];
            Assert.True(best.ConversationId == cat && best.Text.Contains("Pepper", StringComparison.Ordinal), scores);
            Assert.True(best.Score >= index.LastThreshold, scores);
            Assert.True(hits.Where(h => !h.Text.Contains("Pepper", StringComparison.Ordinal)).All(h => h.Score < index.LastThreshold), scores);
            Assert.InRange(elapsed, 0, 200);
        }

        Assert.DoesNotContain(Process.GetProcessesByName("llama-server"), p => !before.Contains(p.Id));
    }

    /// <summary>
    /// Words of one meaning share a direction, so "kitten" finds "cat" and "pet animal" finds "seal". Other words of four
    /// letters or more each have their own.
    /// </summary>
    private sealed class FakeEmbedding : IEmbeddingEngine
    {
        // Large enough that two different words practically never share a place.
        private const int Size = 8192;

        private static readonly Dictionary<string, string> Meanings = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cat"] = "cat", ["cats"] = "cat", ["kitten"] = "cat", ["called"] = "name", ["named"] = "name", ["name"] = "name",
            ["pet"] = "animal", ["seal"] = "animal", ["animal"] = "animal",
        };

        public List<string> Texts { get; } = [];

        public bool HangOnPassages { get; set; }

        public TaskCompletionSource Hanging { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task LoadAsync(EmbeddingOptions options, CancellationToken ct) => Task.CompletedTask;

        public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct)
        {
            await Task.Yield();
            if (HangOnPassages && texts.Any(t => t.StartsWith("Peter: ", StringComparison.Ordinal)))
            {
                Hanging.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }

            lock (Texts)
            {
                Texts.AddRange(texts);
            }

            return [.. texts.Select(Vector)];
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        /// <summary>The same in every run, unlike string.GetHashCode.</summary>
        private static int PlaceOf(string word) => (int)(word.Aggregate(2166136261u, (hash, letter) => unchecked((hash ^ letter) * 16777619)) % (Size / 2));

        private static float[] Vector(string text)
        {
            var vector = new float[Size];
            foreach (var word in text.Split([' ', '\n', '.', ',', '?', ':', '!'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (Meanings.TryGetValue(word, out var meaning))
                {
                    vector[PlaceOf(meaning)] += 1;
                }
                else if (word.Length >= 4)
                {
                    vector[(Size / 2) + PlaceOf(word.ToLowerInvariant())] += 0.25f;
                }
            }

            return vector;
        }
    }
}
