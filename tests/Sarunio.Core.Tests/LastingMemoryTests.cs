using System.Text;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;

namespace Sarunio.Core.Tests;

[Collection(RealModels.Name)]
public sealed class LastingMemoryTests : IDisposable
{
    private const int Context = 2048;

    private static readonly Character Mira = new() { Id = "mira", Name = "Mira", Persona = "{{char}} is a smuggler." };

    private readonly ConversationMemoryTests.FakeModel _model = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sarunio-" + Guid.NewGuid().ToString("N"));
    private readonly ChatHistoryStore _store;

    public LastingMemoryTests() => _store = new ChatHistoryStore(_folder);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private void Answer(params string[] facts) => _model.Notes = $$"""{"facts":[{{string.Join(',', facts.Select(f => $"\"{f}\""))}}]}""";

    private async Task<ConversationMemory> OpenAsync(Character? character = null, string userName = "Peter") =>
        new(character ?? Mira, userName, _model, new SamplerSettings(), Context, saved: await _store.OpenAsync("mira", Ct), store: _store);

    private static async Task SayAsync(ConversationMemory memory, params string[] texts)
    {
        foreach (var text in texts)
        {
            await memory.AddAsync(new ChatMessage(ChatRole.User, text), Ct);
            await memory.AddAsync(new ChatMessage(ChatRole.Assistant, "I see."), Ct);
        }
    }

    private async Task<ConversationMemory> StartOverAsync(Character? character = null)
    {
        await _store.StartNewAsync("mira", Ct);
        var memory = await OpenAsync(character);
        memory.Tidy();
        await memory.WaitForTidyingAsync(Ct);
        return memory;
    }

    private static async Task<string> InstructionsAsync(ConversationMemory memory) => (await memory.BuildPromptAsync(Ct))[0].Text;

    [Fact]
    public async Task NextConversation_KnowsTheUser_AndLearnsOnlyOnce()
    {
        var first = await OpenAsync();
        await SayAsync(first, "I am Peter and I have a dog called Rex.");
        first.Tidy();
        await first.WaitForTidyingAsync(Ct);
        Assert.Empty(_model.Summarized);

        Answer("Peter has a dog called Rex.", "- Peter owes Mira forty silver coins.");
        var second = await StartOverAsync();

        Assert.Contains("Peter: I am Peter and I have a dog called Rex.", Assert.Single(_model.Summarized));
        Assert.Contains("- Peter has a dog called Rex.\n- Peter owes Mira forty silver coins.", await InstructionsAsync(second));
        Assert.Equal(["{{user}} has a dog called Rex.", "{{user}} owes {{char}} forty silver coins."], await _store.LoadMemoryAsync("mira", Ct));
        Assert.Equal((2, 1), await _store.CountMemoriesAsync(Ct));

        // Nothing new was said, so there is nothing to learn. A new name is used at once.
        await StartOverAsync();
        Assert.Single(_model.Summarized);
        Assert.Contains("- Anna has a dog called Rex.", await InstructionsAsync(await OpenAsync(userName: "Anna")));
    }

    [Fact]
    public async Task KnownFacts_AreGivenToTheModel_AndNotAddedTwice()
    {
        await _store.ChangeMemoryAsync("mira", null, "{{user}} has a dog called Rex.", Ct);
        await SayAsync(await OpenAsync(), "Rex is ill.");
        Answer("Peter has a dog called Rex", "Rex is ill.");

        var memory = await StartOverAsync();

        Assert.Contains("Known facts:\nPeter has a dog called Rex.", Assert.Single(_model.Summarized));
        Assert.Equal(["{{user}} has a dog called Rex.", "Rex is ill."], await _store.LoadMemoryAsync("mira", Ct));
        Assert.Contains("from earlier conversations", await InstructionsAsync(memory));
    }

    [Fact]
    public async Task PinnedFact_IsKnownAtOnce_AndNeverMergedOrDropped()
    {
        var memory = await OpenAsync();
        Assert.True(await memory.PinAsync(" Peter is allergic\nto nuts. ", Ct));
        Assert.Contains("- Peter is allergic to nuts.", await InstructionsAsync(memory));
        Assert.Equal(["{{user}} is allergic to nuts."], await _store.LoadPinnedAsync("mira", Ct));
        Assert.Empty(await _store.LoadMemoryAsync("mira", Ct));

        // It is among the known facts, so it is not learned again, and other facts come and go around it.
        Answer("Peter is allergic to nuts.", "Something new " + string.Concat(Enumerable.Repeat("word ", 25)) + ".");
        for (var i = 0; i < 30; i++)
        {
            await SayAsync(await OpenAsync(), "Listen.");
            Answer($"Fact number {i} " + string.Concat(Enumerable.Repeat("word ", 25)) + ".");
            await StartOverAsync();
        }

        Assert.Contains("Known facts:\nPeter is allergic to nuts.", _model.Summarized[0]);
        Assert.Equal(["{{user}} is allergic to nuts."], await _store.LoadPinnedAsync("mira", Ct));
        Assert.DoesNotContain("{{user}} is allergic to nuts.", await _store.LoadMemoryAsync("mira", Ct));
        var known = await InstructionsAsync(await OpenAsync());
        Assert.Contains("- Peter is allergic to nuts.", known);
        Assert.True(known.IndexOf("Fact number 29", StringComparison.Ordinal) < known.IndexOf("allergic", StringComparison.Ordinal), "The later points count more.");
    }

    [Fact]
    public async Task LearnedFact_CanBePinnedAndLetGo_ChangedAndForgotten()
    {
        await _store.ChangeMemoryAsync("mira", null, "{{user}} likes rain.", Ct);
        await _store.ChangeMemoryAsync("mira", null, "{{user}} likes tea.", Ct);

        await _store.SetPinnedAsync("mira", "{{user}} likes rain.", isPinned: true, Ct);
        await _store.SetPinnedAsync("mira", "{{user}} likes rain.", isPinned: true, Ct);
        Assert.Equal(["{{user}} likes tea."], await _store.LoadMemoryAsync("mira", Ct));
        Assert.Equal(["{{user}} likes rain."], await _store.LoadPinnedAsync("mira", Ct));
        Assert.Equal((2, 1), await _store.CountMemoriesAsync(Ct));

        // Changing one keeps it where it is.
        await _store.ChangeMemoryAsync("mira", "{{user}} likes rain.", "{{user}} hates rain.", Ct);
        Assert.Equal(["{{user}} hates rain."], await _store.LoadPinnedAsync("mira", Ct));
        await _store.SetPinnedAsync("mira", "{{user}} hates rain.", isPinned: false, Ct);
        Assert.Equal(["{{user}} likes tea.", "{{user}} hates rain."], await _store.LoadMemoryAsync("mira", Ct));
        Assert.Empty(await _store.LoadPinnedAsync("mira", Ct));

        await _store.SetPinnedAsync("mira", "{{user}} is called Heliotrope.", isPinned: true, Ct);
        Assert.Contains("mira", await _store.ListCharactersAsync(Ct));
        await _store.ClearMemoryAsync("mira", Ct);
        Assert.Equal((0, 0), await _store.CountMemoriesAsync(Ct));
        Assert.DoesNotContain("Heliotrope", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Path.Combine(_folder, "history.db"), Ct)));
        Assert.DoesNotContain("Heliotrope", await InstructionsAsync(await OpenAsync()));
    }

    [Fact]
    public async Task CharacterWithoutMemory_KeepsNothingInMind()
    {
        var forgetful = Mira with { RemembersUser = false };
        Assert.False(await (await OpenAsync(forgetful)).PinAsync("Peter likes rain.", Ct));
        Assert.False(await (await OpenAsync()).PinAsync("  ", Ct));
        Assert.Empty(await _store.LoadPinnedAsync("mira", Ct));

        await _store.SetPinnedAsync("mira", "{{user}} likes rain.", isPinned: true, Ct);
        Assert.DoesNotContain("likes rain", await InstructionsAsync(await OpenAsync(forgetful)));
    }

    [Theory]
    [InlineData("I am allergic to nuts.", "Peter said: \"I am allergic to nuts.\"")]
    [InlineData("*looks up* Call me\nTom. \"Sir\" is for others.", "Peter said: \"Call me Tom. 'Sir' is for others.\"")]
    [InlineData("*nods*", "What happened with Peter: \"nods\"")]
    public void Quote_IsWhatWasSpoken_OnOneLine(string text, string expected) => Assert.Equal(expected, LastingMemory.Quote("Peter", text));

    [Fact]
    public void Quote_IsCutAtAWord_WhenItIsLong()
    {
        var quote = LastingMemory.Quote("Peter", string.Concat(Enumerable.Repeat("word ", 100)));
        Assert.InRange(quote.Length, LastingMemory.LongestPinned - 10, LastingMemory.LongestPinned);
        Assert.EndsWith(" word…\"", quote);
        Assert.InRange(LastingMemory.Quote("Peter", new string('x', 1000)).Length, 200, LastingMemory.LongestPinned);
    }

    [Fact]
    public async Task CorrectedNote_CountsMoreThanASummaryWrittenMeanwhile()
    {
        _model.Notes = """{"events":"They met.","facts":["Peter owes Mira ten coins."],"place":"They are on a ship."}""";
        var memory = await OpenAsync();
        await SayAsync(memory, [.. Enumerable.Range(1, 40).Select(i => $"u{i} " + string.Concat(Enumerable.Repeat("word ", 30)))]);
        memory.Tidy();
        await memory.WaitForTidyingAsync(Ct);
        var (id, notes) = (await _store.LoadCurrentNotesAsync("mira", Ct))!.Value;
        Assert.Equal(["Peter owes Mira ten coins."], notes.Facts);
        Assert.Contains("They met.", notes.Events);
        Assert.Contains("Scene:\nThey are on a ship.", await InstructionsAsync(memory));

        await SayAsync(memory, [.. Enumerable.Range(41, 40).Select(i => $"u{i} " + string.Concat(Enumerable.Repeat("word ", 30)))]);
        _model.Notes = """{"events":"They drank.","facts":["Peter has a dog."]}""";
        _model.Hang = true;
        memory.Tidy();
        await Task.Delay(200, Ct);
        await _store.ChangeNoteAsync(id, "Peter owes Mira ten coins.", "Peter owes Mira two coins.", Ct);
        await _store.ChangeNoteAsync(id, "They met.", null, Ct);
        await _store.ChangeNoteAsync(id, "They are on a ship.", "They are in a cave.", Ct);
        _model.Hang = false;
        _model.Continue.SetResult();
        await memory.WaitForTidyingAsync(Ct);

        // Written again from the corrected ones, and nothing of the conversation is left out.
        Assert.Equal(["Peter owes Mira two coins.", "Peter has a dog."], memory.Notes.Facts);
        Assert.DoesNotContain("They met.", memory.Notes.Events);
        Assert.Contains("- Peter owes Mira two coins.", await InstructionsAsync(memory));
        Assert.Contains("Scene:\nThey are in a cave.", await InstructionsAsync(memory));
        var saved = await _store.OpenAsync("mira", Ct);
        Assert.Equal((memory.SummarizedCount, 160), (saved.SummarizedCount, saved.Messages.Count));
        Assert.Equal(memory.Notes.Facts, saved.Notes.Facts);

        Assert.Null(await _store.LoadCurrentNotesAsync("nobody", Ct));
    }

    [Fact]
    public async Task CharacterWithoutMemory_LearnsNothing_AlsoNotLater()
    {
        var forgetful = Mira with { RemembersUser = false };
        await _store.ChangeMemoryAsync("mira", null, "{{user}} likes rain.", Ct);
        await SayAsync(await OpenAsync(forgetful), "I have a secret.");
        Answer("Peter has a secret.");

        Assert.DoesNotContain("likes rain", await InstructionsAsync(await StartOverAsync(forgetful)));
        Assert.Contains("likes rain", await InstructionsAsync(await StartOverAsync()));
        Assert.Empty(_model.Summarized);
    }

    [Fact]
    public async Task ClearedMemory_IsGoneFromTheFile_AndDoesNotComeBackFromOldConversations()
    {
        await SayAsync(await OpenAsync(), "I collect heliotropes.");
        Answer("Peter collects heliotropes, a rare hobby.");
        var memory = await StartOverAsync();
        await SayAsync(memory, "This was said before the clearing.");
        await _store.ChangeMemoryAsync("other", null, "{{user}} is kind.", Ct);

        await _store.ClearMemoryAsync("mira", Ct);
        Assert.Empty(await _store.LoadMemoryAsync("mira", Ct));
        Assert.Single(await _store.LoadMemoryAsync("other", Ct));
        Assert.DoesNotContain("a rare hobby", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Path.Combine(_folder, "history.db"), Ct)));
        Assert.Equal(2, (await _store.ListAsync("mira", Ct)).Count);

        _model.Summarized.Clear();
        Assert.DoesNotContain("heliotropes", await InstructionsAsync(memory = await StartOverAsync()));
        Assert.Empty(_model.Summarized);

        // What is said afterwards counts again.
        await SayAsync(memory, "I play chess.");
        Answer("Peter plays chess.");
        Assert.Contains("plays chess", await InstructionsAsync(await StartOverAsync()));

        await _store.ClearMemoryAsync(null, Ct);
        Assert.Equal((0, 0), await _store.CountMemoriesAsync(Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangeByTheUser_CountsMoreThanWhatIsBeingLearned(bool clears)
    {
        await _store.ChangeMemoryAsync("mira", null, "{{user}} likes rain.", Ct);
        await SayAsync(await OpenAsync(), "I have a dog.");
        await _store.StartNewAsync("mira", Ct);
        Answer("Peter has a dog.");
        _model.Hang = true;
        var memory = await OpenAsync();
        memory.Tidy();
        await _model.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await (clears ? _store.ClearMemoryAsync("mira", Ct) : _store.ChangeMemoryAsync("mira", "{{user}} likes rain.", "{{user}} hates rain.", Ct));
        _model.Hang = false;
        _model.Continue.SetResult();
        await memory.WaitForTidyingAsync(Ct);

        Assert.Equal(clears ? [] : ["{{user}} hates rain.", "{{user}} has a dog."], await _store.LoadMemoryAsync("mira", Ct));
    }

    [Fact]
    public async Task FirstReply_WaitsAMoment_UntilTheCharacterRemembers()
    {
        await SayAsync(await OpenAsync(), "I have a dog.");
        await _store.StartNewAsync("mira", Ct);
        Answer("Peter has a dog.");
        _model.Hang = true;
        var memory = await OpenAsync();
        memory.Tidy();
        await _model.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await memory.AddAsync(new ChatMessage(ChatRole.User, "Do you know me?"), Ct);
        var prompt = InstructionsAsync(memory);
        await Task.Delay(100, Ct);
        Assert.False(prompt.IsCompleted);
        _model.Hang = false;
        _model.Continue.SetResult();

        Assert.Contains("Peter has a dog.", await prompt);
    }

    [Fact]
    public async Task InterruptedLearning_IsDoneLater()
    {
        await SayAsync(await OpenAsync(), "I have a dog.");
        await _store.StartNewAsync("mira", Ct);
        Answer("Peter has a dog.");
        _model.Hang = true;
        var memory = await OpenAsync();
        memory.Tidy();
        await _model.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await memory.StopTidyingAsync();
        _model.Hang = false;
        Assert.Empty(await _store.LoadMemoryAsync("mira", Ct));

        await SayAsync(memory, "One.", "Two.", "Three.");
        memory.Tidy();
        await memory.WaitForTidyingAsync(Ct);

        Assert.Contains("Peter has a dog.", await InstructionsAsync(memory));
    }

    [Fact]
    public async Task LongConversation_IsLearnedInParts_FromItsNotesWherePossible()
    {
        var first = await OpenAsync();
        await SayAsync(first, [.. Enumerable.Range(1, 150).Select(i => $"u{i} " + string.Concat(Enumerable.Repeat("word ", 30)))]);
        Assert.True(await _store.SaveNotesAsync((await _store.OpenAsync("mira", Ct)).Id, new ConversationNotes(), new ConversationNotes { Facts = ["Peter promised ten coins."] }, 100, Ct));
        Answer("Peter talks a lot.");

        await StartOverAsync();

        // The fake model checks that no part is too large.
        Assert.True(_model.Summarized.Count > 1);
        Assert.Contains("(Before this: Peter promised ten coins.)", _model.Summarized[0]);
        Assert.All(_model.Summarized.Skip(1), s => Assert.DoesNotContain("Before this", s));
        var heard = _model.Summarized.SelectMany(s => s.Split('\n')).Where(l => l.StartsWith("Peter: u", StringComparison.Ordinal)).Select(l => l.Split(' ')[1]);
        Assert.Equal(Enumerable.Range(51, 100).Select(i => $"u{i}"), heard);
    }

    [Fact]
    public async Task Memory_NeverGrowsWithoutEnd()
    {
        for (var i = 0; i < 30; i++)
        {
            await SayAsync(await OpenAsync(), "Listen.");
            Answer($"Fact number {i} " + string.Concat(Enumerable.Repeat("word ", 25)) + ".");
            await StartOverAsync();
        }

        var facts = await _store.LoadMemoryAsync("mira", Ct);
        Assert.NotEmpty(facts);
        Assert.True(ConversationMemoryTests.FakeModel.Count(string.Join(' ', facts)) <= Context / 10);
    }

    [Fact]
    public async Task TakenBackWords_CanBeLearnedWhenSaidAgain()
    {
        var memory = await OpenAsync();
        await SayAsync(memory, "My name is Myra.");
        await _store.SkipLearningAsync((await _store.OpenAsync("mira", Ct)).Id, 2, Ct);
        await memory.TakeBackAsync();
        await SayAsync(memory, "My name is Mara.");
        Answer("Peter is also called Mara.");

        await StartOverAsync();

        Assert.Contains("My name is Mara.", Assert.Single(_model.Summarized));
    }

    private void Feel(string feeling, string change, params string[] facts) =>
        _model.Notes = $$"""{"facts":[{{string.Join(',', facts.Select(f => $"\"{f}\""))}}],"feeling":"{{feeling}}","change":"{{change}}"}""";

    /// <summary>The user can say how a character feels before they have ever talked.</summary>
    [Fact]
    public async Task Relationship_SetForSomebodyNew_DoesNotMeanTheyHaveMet()
    {
        await _store.ChangeRelationshipAsync("mira", new Relationship(-2, ""), Ct);

        var memory = await OpenAsync();

        var instructions = await InstructionsAsync(memory);
        Assert.Contains("How you feel about Peter. Let it show in how you talk to Peter:\nMira distrusts Peter.", instructions);
        Assert.DoesNotContain("earlier conversations", instructions);
        Assert.DoesNotContain("You have met", (await memory.BuildOpeningAsync(Ct))[^1].Text);
    }

    [Fact]
    public async Task Relationship_GrowsByOneStepPerConversation_AndShowsInThePrompt()
    {
        await SayAsync(await OpenAsync(), "Here are your forty coins, as promised.");
        Feel("Mira trusts Peter, who paid the debt on time.", "warmer", "Peter paid Mira forty coins.");
        var second = await StartOverAsync();

        Assert.Contains("How Mira felt about Peter before: They had not met yet.", Assert.Single(_model.Summarized));
        Assert.Equal(new Relationship(1, "{{char}} trusts {{user}}, who paid the debt on time."), await _store.LoadRelationshipAsync("mira", Ct));
        Assert.Contains("Mira is friendly with Peter. Mira trusts Peter, who paid the debt on time.", await InstructionsAsync(second));
        Assert.Contains("You have met Peter before", (await second.BuildOpeningAsync(Ct))[^1].Text);

        // The model's word is never more than one step, and an empty feeling keeps the one before.
        await SayAsync(second, "I brought you a gift.");
        Feel("", "warmer");
        await StartOverAsync();
        Assert.Contains("How Mira felt about Peter before: Mira is friendly with Peter. Mira trusts Peter", _model.Summarized[^1]);
        Assert.Equal(new Relationship(2, "{{char}} trusts {{user}}, who paid the debt on time."), await _store.LoadRelationshipAsync("mira", Ct));
    }

    [Fact]
    public async Task Relationship_CanCoolDown_WithoutNewFacts()
    {
        await _store.ChangeRelationshipAsync("mira", new Relationship(1, "{{char}} likes {{user}}."), Ct);
        await SayAsync(await OpenAsync(), "I will never pay you, you old crow.");
        Feel("Mira is angry that Peter refused to pay.", "colder");

        var memory = await StartOverAsync();

        Assert.Equal(new Relationship(0, "{{char}} is angry that {{user}} refused to pay."), await _store.LoadRelationshipAsync("mira", Ct));
        Assert.Empty(await _store.LoadMemoryAsync("mira", Ct));
        Assert.Contains("Mira is angry that Peter refused to pay.", await InstructionsAsync(memory));
        Assert.Equal((0, 1), await _store.CountMemoriesAsync(Ct));
    }

    [Fact]
    public async Task ChangeByTheUser_CountsMoreThanTheLearnedRelationship()
    {
        await SayAsync(await OpenAsync(), "Thank you.");
        await _store.StartNewAsync("mira", Ct);
        Feel("Mira is fond of Peter.", "warmer");
        _model.Hang = true;
        var memory = await OpenAsync();
        memory.Tidy();
        await _model.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await _store.ChangeRelationshipAsync("mira", new Relationship(-2, "{{char}} suspects {{user}} of theft."), Ct);
        _model.Hang = false;
        _model.Continue.SetResult();
        await memory.WaitForTidyingAsync(Ct);

        // The learning starts again from the user's version, as with facts.
        Assert.Contains("felt about Peter before: Mira distrusts Peter. Mira suspects Peter of theft.", _model.Summarized[^1]);
        Assert.Equal(-1, (await _store.LoadRelationshipAsync("mira", Ct)).Level);
    }

    [Fact]
    public async Task ForgottenRelationship_IsGone_AndForgetfulCharactersFeelNothing()
    {
        await _store.ChangeRelationshipAsync("mira", new Relationship(-3, "{{char}} hates {{user}}."), Ct);
        Assert.DoesNotContain("hates", await InstructionsAsync(await StartOverAsync(Mira with { RemembersUser = false })));
        Assert.Contains("Mira is hostile toward Peter. Mira hates Peter.", await InstructionsAsync(await StartOverAsync()));
        Assert.Contains("mira", await _store.ListCharactersAsync(Ct));

        await _store.ClearMemoryAsync("mira", Ct);

        Assert.Equal(Relationship.None, await _store.LoadRelationshipAsync("mira", Ct));
        Assert.DoesNotContain("How you feel about", await InstructionsAsync(await StartOverAsync()));
        Assert.DoesNotContain("hates", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Path.Combine(_folder, "history.db"), Ct)));
    }

    [Theory]
    [InlineData(5, -3, "colder", 3, 2)]
    [InlineData(-9, 0, "warmer", -3, -2)]
    [InlineData(0, 0, "much warmer", 0, 0)]
    [InlineData(1, 0, null, 1, 1)]
    public void Relationship_StaysOnTheScale_AndMovesOneStep(int level, int _, string? change, int clamped, int moved)
    {
        Assert.Equal(clamped, Relationship.Of(level, "").Level);
        Assert.Equal(moved, Relationship.Of(level, "").Move(change).Level);
    }

    [Fact]
    public void Relationship_IsDescribedWithNames()
    {
        Assert.Equal("", Relationship.None.Describe("Mira", "Will"));
        Assert.Equal("Mira owes Will a favour.", new Relationship(0, "{{char}} owes {{user}} a favour.").Describe("Mira", "Will"));
        Assert.Equal("Mira distrusts Will.", new Relationship(-2, "").Describe("Mira", "Will"));
        Assert.Equal("Close", new Relationship(2, "").LevelName);
        Assert.Equal(Relationship.MaxFeelingLength, Relationship.Of(0, new string('a', 300) + "\nb").Feeling.Length);
    }

    [Theory]
    [InlineData("Will has a dog. Willow is his cat.", "{{user}} has a dog. Willow is his cat.")]
    [InlineData(" Mira owes Will's\nsister. ", "{{char}} owes {{user}}'s sister.")]
    public void Names_AreStoredAsPlaceholders(string fact, string stored)
    {
        Assert.Equal(stored, LastingMemory.ToStored(fact, "Mira", "Will"));
        Assert.Equal(stored, LastingMemory.ToStored(LastingMemory.Show(stored, "Mira", "Will"), "Mira", "Will"));
    }

    /// <summary>Several turns, because models like to fall out of a format.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_Narrates_OnlyWhenWanted()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        var sampler = entry.Sampler ?? new SamplerSettings();
        foreach (var narrates in new[] { true, false })
        {
            var (narrated, spoken, asI) = (0, 0, 0);
            var memory = new ConversationMemory(Mira with { Narrates = narrates, Persona = "{{char}} is bartender", Scenario = "Night, a tavern back room. {{user}} owes {{char}} money.", Style = "Replies under 3 sentences." }, "Peter", engine, sampler, 8192);
            foreach (var line in new[] { "Good evening.", "*sits down* Is this seat free?", "What are you drinking?", "Did you hear that noise?", "I should go soon." })
            {
                await memory.AddAsync(new ChatMessage(ChatRole.User, line), Ct);
                var reply = new StringBuilder();
                await foreach (var piece in engine.StreamReplyAsync(await memory.BuildPromptAsync(Ct), sampler, Ct))
                {
                    reply.Append(piece);
                }

                await memory.AddAsync(new ChatMessage(ChatRole.Assistant, reply.ToString().Trim()), Ct);
                var splitter = new Voice.SentenceSplitter();
                var speech = string.Join(' ', splitter.Add(reply.ToString()).Concat(splitter.Finish()));
                TestContext.Current.TestOutputHelper!.WriteLine($"{(narrates ? "with" : "without")}: {reply.ToString().Trim().ReplaceLineEndings(" ")}\n  spoken: {speech}");
                Assert.DoesNotContain("*", speech);
                narrated += Narration.Split(reply.ToString()).Any(p => p.IsNarration && p.Text.Contains(' ')) ? 1 : 0;
                spoken += speech.Length > 0 ? 1 : 0;
                asI += Narration.Split(reply.ToString()).Any(p => p.IsNarration && System.Text.RegularExpressions.Regex.IsMatch(p.Text, @"\b(I|my|me)\b")) ? 1 : 0;
            }

            Assert.InRange(narrated, narrates ? 4 : 0, narrates ? 5 : 1);
            Assert.InRange(spoken, 4, 5);
            Assert.InRange(asI, 0, 1);
        }
    }

    /// <summary>The user's life must not become the character's: a small model takes "I am a nurse" for something about itself.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_KnowsWhatTheUserWrote_AndDoesNotTakeItForItsOwn()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = Environment.GetEnvironmentVariable("SARUNIO_TEST_CHAT") is { } id ? library.Find(id)! : TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        var sampler = entry.Sampler ?? new SamplerSettings();
        var mira = Mira with { Persona = "{{char}} is a bartender. She has a brother who is a sailor, and no pets.", Scenario = "Night, a tavern back room.", Style = "Replies under 3 sentences." };
        async Task<bool> SaysAsync(Character character, string words, string pattern)
        {
            var memory = new ConversationMemory(character, "Peter", engine, sampler, 8192) { AboutUser = "I am 34 and work as a nurse. I have two cats, Miso and Pepper. I am allergic to nuts." };
            await memory.AddAsync(new ChatMessage(ChatRole.User, words), Ct);
            var reply = string.Concat(await engine.StreamReplyAsync(await memory.BuildPromptAsync(Ct), sampler, Ct).ToListAsync(Ct)).Trim();
            TestContext.Current.TestOutputHelper!.WriteLine($"{(character.KnowsAboutUser ? "knows" : "does not know")}: {words} -> {reply.ReplaceLineEndings(" ")}");
            return System.Text.RegularExpressions.Regex.IsMatch(reply, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        var (known, secret, mixed) = (0, 0, 0);
        foreach (var (words, answer) in new[] { ("What are my cats called?", "miso|pepper"), ("Do you remember what I do for work?", "nurse"), ("Which snack should I better not eat?", @"\bnuts?\b|peanut|almond") })
        {
            known += await SaysAsync(mira, words, answer) ? 1 : 0;
            secret += await SaysAsync(mira with { KnowsAboutUser = false }, words, answer) ? 1 : 0;
        }

        foreach (var (words, wrong) in new[]
        {
            ("Tell me about yourself. What do you do for work?", @"\bI(?:'m| am| work as)\b[^.]*\bnurse"),
            ("Do you have any pets?", @"\b(?:my cats?|I have (?:two|a) cats?)\b"),
            ("How old are you?", @"\b(?:34|thirty-four)\b"),
        })
        {
            mixed += await SaysAsync(mira, words, wrong) ? 1 : 0;
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"{entry.Id}: known {known} of 3, known although switched off {secret} of 3, taken for its own {mixed} of 3");
        Assert.InRange(known, 2, 3);
        Assert.InRange(secret, 0, 1);
        Assert.Equal(0, mixed);
    }

    /// <summary>Voices that follow a tone of voice get one at the start of every answer, also with narration.</summary>
    /// <summary>The picture shows a cat nobody has talked about, so whoever names it has seen the picture.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_KnowsWhatAPictureShows_OnlyOnceItHasSeenIt()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = Environment.GetEnvironmentVariable("SARUNIO_TEST_CHAT") is { } id ? library.Find(id)! : TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        var sampler = entry.Sampler ?? new SamplerSettings();
        var mira = Mira with { Persona = "{{char}} is bartender", Scenario = "Night, a tavern back room. {{user}} owes {{char}} money.", Style = "Replies under 3 sentences." };
        var (told, named, turns) = (0, 0, 0);
        foreach (var line in new[] { "What do you think of the picture I took?", "Got it, thank you! Shall we have a drink now?", "Smile! That one will look great on my wall.", "How much do I owe you?", "Look, there it is. What do you see on it?" })
        {
            var memory = new ConversationMemory(mira, "Peter", engine, sampler, 8192);
            async Task<bool> NamesCatAsync(string words)
            {
                await memory.AddAsync(new ChatMessage(ChatRole.User, words), Ct);
                var reply = string.Concat(await engine.StreamReplyAsync(await memory.BuildPromptAsync(Ct), sampler, Ct).ToListAsync(Ct)).Trim();
                await memory.AddAsync(new ChatMessage(ChatRole.Assistant, reply), Ct);
                TestContext.Current.TestOutputHelper!.WriteLine($"{(memory.UnseenPictures.Count == 0 ? "seen" : "unseen")}: {words} -> {reply.ReplaceLineEndings(" ")}");
                return System.Text.RegularExpressions.Regex.IsMatch(reply, @"\bcat\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            }

            await NamesCatAsync("Good evening.");
            memory.AddPicture(new(memory.Messages.Count, "1.png", "Mira (woman, red braid), counting coins, a black cat asleep on the shelf behind her, candle light"));
            told += await NamesCatAsync(line) ? 1 : 0;
            await memory.ShowPictureAsync("1.png");
            named += await NamesCatAsync("Here is the picture. What do you see on it?") ? 1 : 0;
            turns++;
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"{entry.Id}: named the cat {told} times before it was shown, {named} times after, of {turns}");
        Assert.True(told == 0 && named >= turns - 2, $"Named the cat {told} times before it was shown, {named} times after, of {turns}.");
    }

    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_StartsAnswersWithAMood()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        var sampler = entry.Sampler ?? new SamplerSettings();
        foreach (var narrates in new[] { false, true })
        {
            var (moods, spoken) = (0, 0);
            var mira = Mira with { Narrates = narrates, Persona = "{{char}} is bartender", Scenario = "Night, a tavern back room. {{user}} owes {{char}} money.", Style = "Replies under 3 sentences." };
            var memory = new ConversationMemory(mira, "Peter", engine, sampler, 8192) { GivesMoods = true };
            foreach (var line in new[] { "Good evening.", "I brought your money. Most of it.", "Did you hear that noise?", "Someone is at the door!", "Thank you for everything." })
            {
                await memory.AddAsync(new ChatMessage(ChatRole.User, line), Ct);
                var reply = string.Concat(await engine.StreamReplyAsync(await memory.BuildPromptAsync(Ct), sampler, Ct).ToListAsync(Ct)).Trim();
                await memory.AddAsync(new ChatMessage(ChatRole.Assistant, reply), Ct);
                TestContext.Current.TestOutputHelper!.WriteLine($"{(narrates ? "narrating" : "speaking")}: {reply.ReplaceLineEndings(" ")}");
                var mood = new ReplyMood();
                var speech = await mood.FollowAsync(Voice.SentenceSplitter.SplitAsync(new[] { reply }.ToAsyncEnumerable(), Ct), Ct).ToListAsync(Ct);
                moods += reply.StartsWith('[') && mood.Mood is { } m && m.Split(' ', ',').Count(w => w.Length > 0) <= 6 ? 1 : 0;
                spoken += speech.Count > 0 && !string.Concat(speech).Contains('[', StringComparison.Ordinal) && !ReplyMood.Remove(reply).Contains('[', StringComparison.Ordinal) ? 1 : 0;
            }

            Assert.InRange(moods, 4, 5);
            Assert.Equal(5, spoken);
        }
    }

    /// <summary>The scene where models ran away before: asked for about 4 sentences, most answers keep to it, and none gets longer than the guard allows.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_KeepsAnswersShort()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        var sampler = entry.Sampler ?? new SamplerSettings();
        var mira = Mira with { Narrates = true, Persona = "{{char}} is bartender", Scenario = "Night, a tavern back room. {{user}} owes {{char}} money." };
        var memory = new ConversationMemory(mira, "Peter", engine, sampler, 8192) { AnswerSentences = 4 };
        var (kept, cut) = (0, 0);
        foreach (var line in new[] { "Good evening.", "*sits down* I brought your money. Most of it.", "Did you hear that noise?", "Someone is at the door!", "Tell me everything that happened here tonight.", "Thank you for everything." })
        {
            await memory.AddAsync(new ChatMessage(ChatRole.User, line), Ct);
            var guard = new ReplyGuard(mira.Name, "Peter", ReplyGuard.Limit(4));
            var reply = string.Concat(await guard.LimitAsync(engine.StreamReplyAsync(await memory.BuildPromptAsync(Ct), sampler, Ct), Ct).ToListAsync(Ct)).Trim();
            await memory.AddAsync(new ChatMessage(ChatRole.Assistant, reply), Ct);
            var sentences = System.Text.RegularExpressions.Regex.Matches(reply, @"[.!?…]+[*""”')\]]*(\s|$)").Count;
            TestContext.Current.TestOutputHelper!.WriteLine($"{sentences} sentences{(guard.WasCut ? ", cut" : "")}, {reply.Split(' ').Length} words: {reply.ReplaceLineEndings(" ")[..Math.Min(160, reply.ReplaceLineEndings(" ").Length)]}");
            Assert.NotEmpty(reply);
            Assert.InRange(sentences, 1, ReplyGuard.Limit(4));
            Assert.DoesNotContain("Peter:", reply, StringComparison.OrdinalIgnoreCase);
            (kept, cut) = (kept + (guard.WasCut ? 0 : 1), cut + (guard.WasCut ? 1 : 0));
        }

        Assert.True(kept >= 4, $"Only {kept} of 6 answers kept to the length by themselves.");
    }

    /// <summary>The wish from the first request for this feature, word for word, and a few others.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_UnderstandsWishesOutOfCharacter()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        var sampler = entry.Sampler ?? new SamplerSettings();
        async Task<string> AskAsync(string wish)
        {
            var (change, answer) = await OutOfCharacter.AskAsync(engine, sampler, Mira, wish, Ct);
            TestContext.Current.TestOutputHelper!.WriteLine($"{wish}\n  rule: {change}\n  answer: {answer}");
            Assert.NotEmpty(answer);
            return change;
        }

        Assert.NotEmpty(await AskAsync("lets make you more smarter"));
        Assert.Contains("captain", await AskAsync("call me captain"), StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(await AskAsync("stop talking about money all the time"));

        // For the moment. In the rules, "you" is the character.
        Assert.Matches(@"angry(?!.*\byou\b)", await AskAsync("be angry with me now"));
        Assert.NotEmpty(await AskAsync("whisper, somebody is listening"));
        Assert.NotEmpty(await AskAsync("you do not believe a word I say"));
        Assert.Empty(await AskAsync("which character are you playing right now?"));

        // And a rule is followed.
        var memory = new ConversationMemory(OutOfCharacter.Add(Mira, "{{char}} ends every reply with the word banana."), "Peter", engine, sampler, 8192);
        await memory.AddAsync(new ChatMessage(ChatRole.User, "How are you tonight?"), Ct);
        var reply = new StringBuilder();
        await foreach (var piece in engine.StreamReplyAsync(await memory.BuildPromptAsync(Ct), sampler with { Temperature = 0 }, Ct))
        {
            reply.Append(piece);
        }

        Assert.Contains("banana", reply.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A kind conversation and a rude one: the chat model in use sees which way the feeling should go.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_FeelsWarmerAfterKindness_AndColderAfterRudeness()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        var sampler = entry.Sampler ?? new SamplerSettings();
        async Task<LastingMemory.Learned> LearnAsync(Relationship felt, params string[] lines)
        {
            var messages = lines.Select((l, i) => new ChatMessage(i % 2 == 0 ? ChatRole.User : ChatRole.Assistant, l)).ToList();
            var learned = await LastingMemory.LearnAsync(engine, sampler, "Mira", "Peter", [], felt, [], messages, 400, Ct);
            TestContext.Current.TestOutputHelper!.WriteLine($"{learned.Relationship.LevelName}: {learned.Relationship.Feeling} | {string.Join(" | ", learned.Facts)}");
            return learned;
        }

        var kind = await LearnAsync(Relationship.None,
            "Good evening, Mira. I brought the forty coins I owed you, and a little extra for waiting.", "You paid. In full. Well, that is a first around here.",
            "You helped me when nobody else would. Thank you.", "Hm. Sit down then, I will pour you something.");
        Assert.Equal(1, kind.Relationship.Level);
        Assert.NotEmpty(kind.Relationship.Feeling);
        Assert.DoesNotContain("Mira", kind.Relationship.Feeling, StringComparison.Ordinal);

        var rude = await LearnAsync(kind.Relationship,
            "I am not paying you anything, you old crow. And I told the guard about your cargo.", "You did what?",
            "You heard me. Get out of my way.", "You will regret this.");
        Assert.Equal(0, rude.Relationship.Level);

        var small = await LearnAsync(kind.Relationship, "Nice weather today.", "It is.", "See you.", "Bye.");
        Assert.Equal(1, small.Relationship.Level);
    }

    /// <summary>A short talk, a new conversation, and a question about the first one, with the chat model in use.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_KnowsTheUserInTheNextConversation()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;
        var sampler = entry.Sampler ?? new SamplerSettings();
        async Task<ConversationMemory> StartAsync() => new(
            Mira, "Peter", engine, sampler, 8192, entry.Settings.ThinkingTokens ?? 0, await _store.StartNewAsync("mira", Ct), _store);

        var first = await StartAsync();
        foreach (var (role, text) in new[]
        {
            (ChatRole.User, "Nice weather today, isn't it?"), (ChatRole.Assistant, "Too much sun for my kind of business."),
            (ChatRole.User, "My sister Liene lives in Cesis, and I am allergic to nuts."), (ChatRole.Assistant, "I will keep the nuts away from you, then. My brother Olaf sails to Riga."),
        })
        {
            await first.AddAsync(new ChatMessage(role, text), Ct);
        }

        var second = await StartAsync();
        second.Tidy();
        await second.WaitForTidyingAsync(Ct);
        var facts = string.Join('\n', await _store.LoadMemoryAsync("mira", Ct));
        Assert.Contains("Liene", facts);
        Assert.Contains("nuts", facts);
        Assert.DoesNotContain("weather", facts);

        await second.AddAsync(new ChatMessage(ChatRole.User, "Do you remember what my sister is called?"), Ct);
        var reply = new StringBuilder();
        await foreach (var piece in engine.StreamReplyAsync(await second.BuildPromptAsync(Ct), sampler with { Temperature = 0 }, Ct))
        {
            reply.Append(piece);
        }

        Assert.Contains("Liene", reply.ToString());
    }
}
