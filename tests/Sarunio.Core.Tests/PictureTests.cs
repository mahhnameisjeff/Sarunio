using Microsoft.Data.Sqlite;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Tests;

/// <summary>A character's pictures, the pictures of a conversation, and how a scene is described.</summary>
public sealed class PictureTests : IDisposable
{
    private static readonly Character Mira = new()
    {
        Id = "mira",
        Name = "Mira",
        Persona = "{{char}} is a smuggler.",
        Scenario = "A tavern back room at night.",
        PortraitPrompt = "portrait, head and shoulders, woman in her thirties, red braid, leather coat, digital painting",
    };

    private readonly TestModelFiles _files = new();
    private readonly CharacterStore _store;

    public PictureTests()
    {
        _store = new CharacterStore(_files.Folder);
        Directory.CreateDirectory(_store.FolderOf("mira"));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private string PortraitPath => Path.Combine(_store.FolderOf("mira"), "portrait.png");

    [Fact]
    public async Task Pictures_AreKept_NewestFirst_AndOneIsThePortrait()
    {
        await _store.SavePortraitAsync("mira", [1], Ct);
        var second = await _store.AddPictureAsync("mira", [2], Ct);
        var third = await _store.AddPictureAsync("mira", [3], Ct);

        var pictures = _store.ListPictures("mira");
        Assert.Equal(3, pictures.Count);
        Assert.Equal([third, second], pictures.Take(2));
        Assert.Equal([1], await File.ReadAllBytesAsync(PortraitPath, Ct));
        Assert.True(_store.IsPortrait("mira", pictures[2]));
        Assert.False(_store.IsPortrait("mira", second));

        await _store.UseAsPortraitAsync("mira", second, Ct);
        Assert.Equal([2], await File.ReadAllBytesAsync(PortraitPath, Ct));
        Assert.Equal(second, _store.FindPicture("mira", Path.GetFileName(second)));
    }

    [Fact]
    public void PortraitFromBefore_BecomesTheFirstPicture()
    {
        File.WriteAllBytes(PortraitPath, [7]);

        var picture = Assert.Single(_store.ListPictures("mira"));

        Assert.Equal([7], File.ReadAllBytes(picture));
        Assert.True(_store.IsPortrait("mira", picture));
        Assert.Single(_store.ListPictures("mira"));
    }

    [Fact]
    public async Task DeletingThePortrait_LetsTheNewestOtherTakeItsPlace_AndTheLastLeavesNone()
    {
        await _store.SavePortraitAsync("mira", [1], Ct);
        var other = await _store.AddPictureAsync("mira", [2], Ct);
        var portrait = _store.ListPictures("mira").Single(p => p != other);

        await _store.DeletePictureAsync("mira", portrait, Ct);
        Assert.Equal([other], _store.ListPictures("mira"));
        Assert.Equal([2], await File.ReadAllBytesAsync(PortraitPath, Ct));

        await _store.DeletePictureAsync("mira", other, Ct);
        Assert.Empty(_store.ListPictures("mira"));
        Assert.Null(_store.FindPortrait("mira"));
    }

    [Fact]
    public async Task OnlyTheCharactersOwnPictures_CanBeUsed()
    {
        var elsewhere = _files.PathOf("20240101-000000-000.png");
        await File.WriteAllBytesAsync(elsewhere, [1], Ct);

        Assert.Throws<ArgumentException>(() => _store.IsPortrait("mira", elsewhere));
        await Assert.ThrowsAsync<ArgumentException>(() => _store.UseAsPortraitAsync("mira", Path.Combine(_store.FolderOf("mira"), "character.json"), Ct));
        Assert.Null(_store.FindPicture("mira", "..\\..\\secret.png"));
        Assert.Null(_store.FindPicture("mira", "20240101-000000-000.png"));
    }

    [Fact]
    public async Task ConversationPictures_AreReopenedInPlace_AndTakenBackWithTheirMessages()
    {
        var history = new ChatHistoryStore(_files.Folder);
        var conversation = await history.OpenAsync("mira", Ct);
        for (var i = 0; i < 4; i++)
        {
            await history.AddMessageAsync(conversation.Id, i, new ChatMessage(i % 2 == 0 ? ChatRole.User : ChatRole.Assistant, $"m{i}"), Ct);
        }

        await history.AddPictureAsync(conversation.Id, new SavedPicture(2, "a.png"), Ct);
        await history.AddPictureAsync(conversation.Id, new SavedPicture(4, "b.png"), Ct);
        Assert.Equal([new SavedPicture(2, "a.png"), new SavedPicture(4, "b.png")], (await history.OpenAsync("mira", Ct)).Pictures);

        // Taking back the last exchange also takes back what was drawn after it.
        await history.DeleteFromAsync(conversation.Id, 2, Ct);
        Assert.Equal([new SavedPicture(2, "a.png")], (await history.OpenAsync("mira", Ct)).Pictures);

        // A new conversation starts without pictures.
        Assert.Empty((await history.StartNewAsync("mira", Ct)).Pictures);
    }

    [Fact]
    public async Task NoticedPictures_StayNoticed_AndThoseFromBeforeAreNot()
    {
        void Run(string sql)
        {
            using var connection = new SqliteConnection($"Data Source={_files.PathOf("history.db")};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        var history = new ChatHistoryStore(_files.Folder);
        var id = (await history.OpenAsync("mira", Ct)).Id;
        await history.AddPictureAsync(id, new SavedPicture(0, "old.png"), Ct);

        // As the file was before characters could notice pictures.
        Run("DROP TABLE noticed_pictures");
        Assert.Equal([new SavedPicture(0, "old.png")], (await history.OpenAsync("mira", Ct)).Pictures);

        await history.AddPictureAsync(id, new SavedPicture(2, "a.png", "Mira, counting coins"), Ct);
        await history.AddPictureAsync(id, new SavedPicture(4, "b.png", "Mira, asleep"), Ct);
        Assert.Equal([new("old.png", null), new("a.png", "Mira, counting coins"), new("b.png", "Mira, asleep")],
            (await new ChatHistoryStore(_files.Folder).OpenAsync("mira", Ct)).Pictures.Select(p => new KeyValuePair<string, string?>(p.FileName, p.Shows)));

        // What was taken back leaves nothing behind.
        await history.DeleteFromAsync(id, 2, Ct);
        Assert.Equal(["old.png", "a.png"], (await history.OpenAsync("mira", Ct)).Pictures.Select(p => p.FileName));
        Assert.DoesNotContain("asleep", System.Text.Encoding.UTF8.GetString(await File.ReadAllBytesAsync(_files.PathOf("history.db"), Ct)));
    }

    private const string AtTheHarbor = "Mira and Peter are on a ship in the harbor.";

    private static IReadOnlyList<ChatMessage> Request(Character character, string background = "", string clothes = "", ConversationNotes? notes = null, IReadOnlyList<ChatMessage>? talk = null,
        string wishes = "", string about = "", bool isSent = false, int context = 8192, string marks = "") =>
        ScenePrompter.BuildRequest(character, "Peter", new() { Background = background, Clothes = clothes, Marks = marks }, notes ?? new(), talk ?? [], wishes, context, about, isSent);

    [Fact]
    public void Scene_IsAskedForInTheOrderItHappened_NotAsAPortrait()
    {
        var talk = Enumerable.Range(1, 30).Select(i => new ChatMessage(i % 2 == 1 ? ChatRole.User : ChatRole.Assistant, (i % 2 == 1 ? $"said {i}" : $"[warm] answer {i}") + new string('.', 1000))).ToList();
        var notes = new ConversationNotes { Events = ["They agreed on a price."], Place = AtTheHarbor, PlaceSince = Mira.Scenario };

        var request = Request(Mira with { Changes = ["{{char}} has short hair."] }, "market square", "leather coat", notes, talk, marks: "wet hair");

        var asked = request[^1].Text;
        string[] inOrder = ["How it began, before all messages: A tavern back room", "They agreed on a price.", "Where they were then: " + AtTheHarbor, "Mira has short hair.", "Peter: said 29", "Mira: answer 30", "What Mira wears now: leather coat, wet hair", "Where are they now?"];
        Assert.Equal(inOrder.Select(part => asked.IndexOf(part, StringComparison.Ordinal)).Order(), inOrder.Select(part => asked.IndexOf(part, StringComparison.Ordinal)));
        Assert.All(inOrder, part => Assert.Contains(part, asked));
        Assert.DoesNotContain("said 1.", asked);
        Assert.DoesNotContain("[warm]", asked);
        Assert.DoesNotContain("- wished:", request[0].Text);
        Assert.Contains("not a portrait", request[0].Text);
        Assert.DoesNotContain("{{", request[0].Text + asked);
    }

    [Fact]
    public void Scene_NeverSeesThePlaceOfThePortrait_WhenThereIsAScenario()
    {
        // Small models copied it into every scene, wherever the conversation had gone.
        Assert.DoesNotContain("market square", Request(Mira, "market square")[^1].Text);
        Assert.Contains("How it began, before all messages: market square", Request(Mira with { Scenario = "" }, "market square")[^1].Text);

        // Nor where they were before the user described another scene.
        Assert.DoesNotContain("harbor", Request(Mira, notes: new() { Events = ["They met."], Place = AtTheHarbor, PlaceSince = "Elsewhere." })[^1].Text);
    }

    [Fact]
    public void Scene_IsReadFromAsManyMessagesAsFit_BecauseNotesComeLate()
    {
        ChatMessage[] talk = [new(ChatRole.Assistant, "Here we are, on the ship."), .. Enumerable.Range(1, 40).Select(i => new ChatMessage(i % 2 == 1 ? ChatRole.User : ChatRole.Assistant, new string('x', 200)))];
        Assert.Contains("on the ship", Request(Mira, talk: talk)[^1].Text);
        Assert.DoesNotContain("on the ship", Request(Mira, talk: talk, context: 2048)[^1].Text);
        Assert.InRange(Request(Mira, talk: [.. talk, .. talk, .. talk])[^1].Text.Length, 10_000, 13_000);
    }

    [Fact]
    public void Looks_AreSortedWithoutTheFraming_AndComeFromThePersonaWhenThereAreNone()
    {
        var request = ScenePrompter.BuildLookRequest(Mira, "Peter", Mira.PortraitPrompt);
        Assert.Equal("Looks of Mira: woman in her thirties, red braid, leather coat, digital painting", request[^1].Text);
        Assert.Equal("About Mira: Mira is a smuggler.", ScenePrompter.BuildLookRequest(Mira, "Peter", " ")[^1].Text);
        Assert.EndsWith("Mira has short hair.", ScenePrompter.BuildLookRequest(Mira with { Changes = ["{{char}} has short hair."] }, "Peter", "")[^1].Text);
    }

    [Fact]
    public void Scene_FollowsTheUsersWishes()
    {
        var request = Request(Mira, wishes: "close-up, Peter is there too");

        Assert.Contains("Nothing has been said yet", request[^1].Text);
        Assert.Contains("The user's wishes for the picture: close-up, Peter is there too", request[^1].Text);
        Assert.Contains("count more than everything else", request[0].Text);
    }

    [Fact]
    public void Scene_KnowsTheUsersLooks_UnlessTheCharacterIsNotToKnowThem()
    {
        const string about = "I have short red hair.";
        Assert.Contains("Peter about themselves, only for their looks if they are in the picture: \"I have short red hair.\"",
            Request(Mira, wishes: "Peter is there too", about: about)[^1].Text);
        Assert.DoesNotContain("red hair.", Request(Mira with { KnowsAboutUser = false }, about: about)[^1].Text);
    }

    private const string MiraLook = """{"background":"market square, noon","expression":"slight smile","clothes":"leather coat","person":"woman, red braid, slight smile","style":"digital painting"}""";

    private static Task<KnownLook> FindLookAsync(FakeWriter engine, IReadOnlyList<ChatMessage> talk, KnownLook? known = null, Character? character = null, ConversationNotes? notes = null, int context = 8192) =>
        ScenePrompter.FindLookAsync(engine, new SamplerSettings(), character ?? Mira, "Peter", Mira.PortraitPrompt, notes ?? new(), talk, known, context, Ct);

    private static async Task<SceneDescription> DescribeAsync(FakeWriter engine, string wishes = "", bool isSent = false) =>
        await ScenePrompter.WriteAsync(engine, new SamplerSettings(), Mira, "Peter", await FindLookAsync(engine, []), new(), [], wishes, 8192, Ct, isSent: isSent);

    [Fact]
    public async Task Scene_TakesThePersonFromThePortrait_AndTheMomentFromTheConversation()
    {
        var engine = new FakeWriter(MiraLook, """{"place":"tavern, candle light","action":"counting coins.","clothes":"","others":"none","shot":"wide shot"}""");

        // The character gets to know what can be seen, but nothing about how it is drawn. The smile was the portrait's.
        Assert.Equal(new SceneDescription("wide shot, woman, red braid, leather coat, counting coins, tavern, candle light, digital painting",
            "Mira (woman, red braid, leather coat), counting coins, tavern, candle light", HasCharacter: true, IsCloseUp: false), await DescribeAsync(engine));

        // The portrait's place goes only to the question that sorts it, and nobody is asked for wishes that there are not.
        Assert.Equal(2, engine.Asked.Count);
        Assert.DoesNotContain("market square", engine.Asked[1].Request);
        Assert.DoesNotContain("wished", engine.Asked[1].Schema);

        await Assert.ThrowsAsync<EngineException>(() => DescribeAsync(new FakeWriter(MiraLook, """{"place":"tav""")));
        await Assert.ThrowsAsync<EngineException>(() => DescribeAsync(new FakeWriter("""{"background":"mar""")));
        await Assert.ThrowsAsync<EngineException>(() => DescribeAsync(new FakeWriter("{}", """{"shot":"wide shot"}""")));
    }

    [Fact]
    public async Task Scene_AppliesWhatWasChangedOutOfCharacter_BeforeTheLooksAreSorted()
    {
        var changed = Mira with { Changes = ["{{char}} has short hair."] };
        async Task<FakeWriter> AskAsync(string looks)
        {
            var engine = new FakeWriter($$"""{"looks":"{{looks}}"}""", MiraLook);
            await FindLookAsync(engine, [], character: changed);
            return engine;
        }

        var asked = (await AskAsync("woman, short red hair")).Asked;
        Assert.Contains("leather coat, digital painting\n\nChanged since:\n- Mira has short hair.", asked[0].Request);
        Assert.EndsWith("Looks of Mira: woman, short red hair", asked[1].Request);

        // No answer is no reason to lose the looks.
        Assert.Contains("Looks of Mira: woman in her thirties, red braid", (await AskAsync("")).Asked[1].Request);
    }

    [Fact]
    public async Task Scene_WearsWhatTheConversationSays_AndFallsBackToThePortraitsPlace()
    {
        Assert.Equal("wide shot, woman, red braid, yellow raincoat, jumping into a puddle, market square, noon, digital painting",
            (await DescribeAsync(new FakeWriter(MiraLook, """{"place":"none","action":"jumping into a puddle","clothes":"yellow raincoat","others":"","shot":"wide shot"}"""))).Prompt);
    }

    private static readonly ChatMessage[] Shopping =
        [new(ChatRole.Assistant, "Sit down."), new(ChatRole.User, "*Mira comes back from the market with a red dress and short hair.*"), new(ChatRole.Assistant, "[proud] Don't stare.")];

    private const string InTheDress = """{"changed":"bought a red dress, had the hair cut","later":"wedding dress","person":"woman, short red hair","clothes":"red dress","marks":"none"}""";

    [Fact]
    public async Task Look_FollowsTheStory_AndTheNextPictureOnlyAsksAboutWhatIsNew()
    {
        var engine = new FakeWriter(MiraLook, InTheDress);
        var look = await FindLookAsync(engine, Shopping);

        Assert.Equal((3, "woman, short red hair", "red dress", "", "digital painting"), (look.Count, look.Person, look.Clothes, look.Marks, look.Style));
        Assert.Contains("person: woman, red braid, slight smile\nclothes: leather coat\nmarks: (nothing)\n\nThen this was said:\nMira: Sit down.\n(This happens now.", engine.Asked[1].Request);
        Assert.EndsWith("Mira: Don't stare.\n\nWhat does Mira look like now?", engine.Asked[1].Request);
        Assert.DoesNotContain("{{", engine.Asked[1].Request);

        // Nothing was said since, so nothing is asked, and the clothes stay the same.
        Assert.Same(look, await FindLookAsync(new FakeWriter(), Shopping, look));

        // "Nothing" is no reason to take over words that the model has changed on the way.
        engine = new FakeWriter("""{"changed":"","later":"","person":"woman, ginger hair","clothes":"dress","marks":"mud"}""");
        Assert.Equal(look with { Count = 5 }, await FindLookAsync(engine, [.. Shopping, new(ChatRole.User, "Any news?"), new(ChatRole.Assistant, "None.")], look));
        Assert.Contains("clothes: red dress", engine.Asked[0].Request);
        Assert.DoesNotContain("market", engine.Asked[0].Request);

        // What the answer leaves out is as before.
        engine = new FakeWriter("""{"changed":"fell into the harbour","marks":"wet hair, wet clothes"}""");
        look = await FindLookAsync(engine, [.. Shopping, new(ChatRole.User, "*Mira falls into the harbour.*"), new(ChatRole.Assistant, "Help!")], look);
        Assert.Equal(("woman, short red hair", "red dress", "wet hair, wet clothes"), (look.Person, look.Clothes, look.Marks));
        Assert.Equal("wide shot, woman, short red hair, red dress, wet hair, wet clothes, swimming, harbour, digital painting", (await ScenePrompter.WriteAsync(
            new FakeWriter("""{"place":"harbour","action":"swimming","clothes":"","others":"","shot":"wide shot"}"""), new SamplerSettings(), Mira, "Peter", look, new(), [], "", 8192, Ct)).Prompt);
    }

    [Fact]
    public async Task Look_StartsAnew_WhenTheUserChangedIt_OrTookMessagesBack_AndNotBeforeTheUserSpoke()
    {
        var look = await FindLookAsync(new FakeWriter(MiraLook, InTheDress), Shopping);

        var engine = new FakeWriter("""{"looks":"woman, blue hair"}""", MiraLook, InTheDress);
        Assert.NotEqual(look.Origin, (await FindLookAsync(engine, Shopping, look, Mira with { Changes = ["{{char}} has blue hair."] })).Origin);
        Assert.Equal(3, engine.Asked.Count);

        engine = new FakeWriter(MiraLook);
        Assert.Equal((0, "leather coat"), (await FindLookAsync(engine, Shopping[..1], look)) is var before ? (before.Count, before.Clothes) : default);
        Assert.Single(engine.Asked);
    }

    [Fact]
    public async Task Look_OfALongConversation_IsReadInParts_AndTheOldestComesFromTheNotes()
    {
        ChatMessage[] talk = [.. Enumerable.Range(0, 60).Select(i => new ChatMessage(i % 2 == 0 ? ChatRole.User : ChatRole.Assistant, $"message {i}." + new string('x', 380)))];
        var notes = new ConversationNotes { Events = ["Mira bought a red dress."] };
        const string nothing = """{"changed":""}""";

        var engine = new FakeWriter(MiraLook, nothing, nothing, nothing);
        Assert.Equal(60, (await FindLookAsync(engine, talk, notes: notes, context: 2048)).Count);

        var parts = engine.Asked.Skip(1).Select(a => a.Request).ToList();
        Assert.Equal([true, false, false], parts.Select(p => p.Contains("What happened meanwhile: Mira bought a red dress.")));
        Assert.DoesNotContain(parts, p => p.Contains("message 20."));
        Assert.All(Enumerable.Range(35, 25), i => Assert.Single(parts, p => p.Contains($"message {i}.")));

        // All of it fits here, so the notes would only say it twice.
        engine = new FakeWriter(MiraLook, nothing, nothing, nothing);
        await FindLookAsync(engine, talk, notes: notes);
        Assert.DoesNotContain(engine.Asked, a => a.Request.Contains("red dress"));
        Assert.Contains("message 0.", engine.Asked[1].Request);
    }

    [Fact]
    public async Task Look_StaysWithTheConversation_UntilItsMessagesAreTakenBack()
    {
        var history = new ChatHistoryStore(_files.Folder);
        async Task<ConversationMemory> OpenAsync() =>
            new(Mira, "Peter", new FakeWriter(), new SamplerSettings(), 8192, saved: await history.OpenAsync("mira", Ct), store: history);
        var memory = await OpenAsync();
        Assert.Null(memory.Look);
        foreach (var message in Shopping)
        {
            await memory.AddAsync(message, Ct);
        }

        var look = new KnownLook { Count = 3, Origin = "a", Person = "woman", Clothes = "red dress" };
        await memory.KeepLookAsync(look);

        // A picture of an earlier moment, and one of messages that are gone.
        await memory.KeepLookAsync(look with { Count = 1, Clothes = "coat" });
        await memory.KeepLookAsync(look with { Count = 9, Clothes = "coat" });
        Assert.Equal(look, memory.Look);

        memory = await OpenAsync();
        Assert.Equal(look, memory.Look);
        await memory.TakeBackFromAsync(1);
        Assert.Null(memory.Look);
        Assert.Null((await OpenAsync()).Look);

        await memory.KeepLookAsync(look with { Count = 1 });
        Assert.NotNull((await OpenAsync()).Look);
        Assert.Null((await history.StartNewAsync("mira", Ct)).Look);
    }

    [Theory]
    [InlineData("same as before", "leather coat")]
    [InlineData("The same as at the beginning.", "leather coat")]
    [InlineData("same as before: raincoat, boots", "raincoat, boots")]
    [InlineData("raincoat, same as before", "raincoat")]
    public async Task SameClothesAsBefore_AreNamed(string clothes, string expected) => Assert.StartsWith($"wide shot, woman, red braid, {expected}, waving, tavern",
        (await DescribeAsync(new FakeWriter(MiraLook, $$"""{"place":"tavern","action":"waving","clothes":"{{clothes}}","others":"","shot":"wide shot"}"""))).Prompt);

    [Fact]
    public async Task WhatTheCharacterKnowsOfALongPicture_StillSaysWhereItWas()
    {
        var action = string.Join(", ", Enumerable.Range(0, 11).Select(i => $"counting coin {i:D2}"));
        var person = string.Join(", ", Enumerable.Range(0, 11).Select(i => $"scar number {i:D2}"));
        var scene = await DescribeAsync(new FakeWriter($$"""{"background":"","expression":"","clothes":"leather coat","person":"{{person}}","style":""}""",
            $$"""{"place":"tavern","action":"{{action}}","clothes":"","others":"","shot":"wide shot"}"""));

        Assert.Contains("scar number 10", scene.Prompt);
        Assert.Equal($"Mira (leather coat), {action}, tavern", scene.Shows);
    }

    [Theory]
    [InlineData(", t")]
    [InlineData(". Her posture is ")]
    public async Task Scene_LeavesOutHalfWords_Repetitions_AndWhoIsNotThere(string unfinished)
    {
        // The engine stops at the longest answer, also within a word or right after one.
        var action = "sitting on the edge, ".PadRight(200 - unfinished.Length, 'x');
        var scene = await DescribeAsync(new FakeWriter(MiraLook,
            $$"""{"place":"rooftop, city lights, Digital Painting","action":"{{action + unfinished}}","clothes":"","others":"Nobody else visible, black cat","shot":"wide shot"}"""));

        Assert.Equal($"wide shot, woman, red braid, leather coat, {action}, black cat, rooftop, city lights, Digital Painting", scene.Prompt);
    }

    [Fact]
    public async Task Scene_PutsWhatTheUserWished_RightAfterTheFraming()
    {
        var engine = new FakeWriter(MiraLook,
            """{"wished":"red umbrella, black dog","place":"snowy forest","action":"standing","clothes":"","others":"","shot":"full body","style":"none specified","withoutCharacter":false}""");
        var scene = await DescribeAsync(engine, "full body, a red umbrella and a black dog");

        Assert.StartsWith("full body, red umbrella, black dog, woman", scene.Prompt);
        Assert.EndsWith("snowy forest, digital painting", scene.Prompt);
        Assert.Contains("red umbrella, black dog", scene.Shows);
        Assert.False(scene.IsCloseUp);
        Assert.Contains("wished", engine.Asked[1].Schema);
    }

    [Theory]
    [InlineData("close-up", true)]
    [InlineData("selfie, medium close-up", true)]
    [InlineData("Head and shoulders portrait", true)]
    [InlineData("wide shot", false)]
    [InlineData("medium shot, full body", false)]
    [InlineData("full-length portrait", false)]
    [InlineData("selfie from far away", false)]
    [InlineData("", false)]
    public void CloseUps_AreToldApartFromScenes(string shot, bool expected) => Assert.Equal(expected, ScenePrompter.IsCloseUp(shot));

    [Fact]
    public async Task PictureOfAThing_IsWithoutTheCharacter_SoItsFaceStaysOut()
    {
        var engine = new FakeWriter(MiraLook,
            """{"wished":"","place":"paper on a table","action":"a ship drawn in ink","clothes":"","others":"","shot":"close-up","style":"sketch","withoutCharacter":true}""");
        Assert.Equal(new SceneDescription("close-up, a ship drawn in ink, paper on a table, sketch", "a ship drawn in ink, paper on a table", HasCharacter: false, IsCloseUp: true),
            await DescribeAsync(engine, isSent: true));

        Assert.Contains("a picture that Mira sends to Peter", Request(Mira, isSent: true)[0].Text);
        Assert.DoesNotContain("sends to", Request(Mira)[0].Text);
    }

    private const string OldPhoto = """
        {"subject":"woman, red braid","kind":"old photo, faded edges, scratches","shot":"medium shot","hasCharacter":true,"hasUser":false,"action":"laughing; no coat is visible","character":"young woman, red braid, white summer dress","user":"a man","others":"empty","place":"garden, apple trees","light":"soft sunlight"}
        """;

    private static Task<SceneDescription> FromWordsAsync(FakeWriter engine, string words, string about = "", Character? character = null) =>
        ScenePrompter.WriteFromWordsAsync(engine, new SamplerSettings(), character ?? Mira, "Peter", Mira.PortraitPrompt, words, Ct, about);

    [Fact]
    public async Task FewWords_BecomeAWholePicture_InItsOwnKind()
    {
        var engine = new FakeWriter(MiraLook, """{"period":"age of sail, harbour town"}""", OldPhoto);
        var picture = await FromWordsAsync(engine, " old photo of Mira ");

        // Not a digital painting like the portrait, nobody who was not asked for, and nothing that is said not to be there.
        Assert.Equal(new SceneDescription("old photo, faded edges, scratches, medium shot, woman, red braid, young woman, white summer dress, laughing, garden, apple trees, soft sunlight",
            "old photo, Mira (young woman, white summer dress), laughing, woman, red braid, garden, apple trees", HasCharacter: true, IsCloseUp: false), picture);

        // The scenario only tells the period. Seen by the last question, it became the place of every picture.
        Assert.Contains("A tavern back room at night.\nWhat one sees there: leather coat, market square, noon", engine.Asked[1].Request);
        Assert.DoesNotContain("tavern", engine.Asked[2].Request);
        Assert.Contains("Period: age of sail, harbour town\nLooks of Mira: woman, red braid, slight smile\nLooks of Peter: not known", engine.Asked[2].Request);
        Assert.Contains("The user asks for this picture: \"old photo of Mira\"", engine.Asked[2].Request);
        Assert.DoesNotContain("{{", string.Concat(engine.Asked.Select(a => a.Request)));
    }

    [Fact]
    public async Task FewWordsForAThing_KeepTheStyle_AndLeaveTheCharacterOut()
    {
        var picture = await FromWordsAsync(new FakeWriter(MiraLook, "{}",
            """{"subject":"black cat, green eyes","kind":"","shot":"close-up","hasCharacter":false,"hasUser":false,"action":"no human character visible, stretching","character":"none","user":"","others":"","place":"harbour wall","light":"moonlight"}"""), "a cat");

        Assert.Equal(new SceneDescription("close-up, black cat, green eyes, stretching, harbour wall, moonlight, digital painting", "stretching, black cat, green eyes, harbour wall", HasCharacter: false, IsCloseUp: true), picture);
    }

    [Fact]
    public async Task FewWordsWithTheUser_UseTheirLooks_UnlessTheCharacterIsNotToKnowThem()
    {
        const string both = """{"subject":"two friends","kind":"","shot":"wide shot","hasCharacter":true,"hasUser":true,"action":"dancing","character":"","user":"man, grey beard","others":"","place":"","light":""}""";
        var engine = new FakeWriter(MiraLook, "{}", both);
        var picture = await FromWordsAsync(engine, "us", "I have a grey beard.");

        Assert.Contains("Looks of Peter: \"I have a grey beard.\"", engine.Asked[2].Request);
        Assert.Contains("Period: present day", engine.Asked[2].Request);
        // Without an answer about the character, the looks of the portrait count.
        Assert.StartsWith("wide shot, two friends, woman, red braid, slight smile, dancing, beside a second person: man, grey beard", picture.Prompt);
        Assert.StartsWith("Mira (woman, red braid, slight smile), Peter, dancing, two friends", picture.Shows);

        engine = new FakeWriter(MiraLook, "{}", both);
        await FromWordsAsync(engine, "us", "I have a grey beard.", Mira with { KnowsAboutUser = false });
        Assert.DoesNotContain("grey beard", engine.Asked[2].Request);
        await Assert.ThrowsAsync<EngineException>(() => FromWordsAsync(new FakeWriter(MiraLook, "{}", """{"place":"garden"}"""), "us"));
    }

    [Fact]
    public void ExactWords_StayAsTheyAre() => Assert.Equal(
        new SceneDescription("close-up, no motion blur, axe", "close-up, no motion blur, axe", HasCharacter: true, IsCloseUp: true), ScenePrompter.UseWords(" close-up, no motion blur, axe\n"));

    [Fact]
    public async Task PicturesOfSomethingElse_StayThat_AlsoInAFileFromBefore()
    {
        var history = new ChatHistoryStore(_files.Folder);
        var id = (await history.OpenAsync("mira", Ct)).Id;
        using (var connection = new SqliteConnection($"Data Source={_files.PathOf("history.db")};Pooling=False"))
        {
            connection.Open();
            using var drop = connection.CreateCommand();
            drop.CommandText = "DROP TABLE other_pictures";
            drop.ExecuteNonQuery();
        }

        SavedPicture[] pictures = [new(0, "now.png", "Mira, waving"), new(0, "old.png", "old photo", IsOther: true)];
        foreach (var picture in pictures)
        {
            await history.AddPictureAsync(id, picture, Ct);
        }

        await history.SetPictureSeenAsync(id, "old.png", 2, Ct);
        Assert.Equal([pictures[0], pictures[1] with { SeenAt = 2 }], (await new ChatHistoryStore(_files.Folder).OpenAsync("mira", Ct)).Pictures);
    }

    /// <param name="answers">One for each question, in order.</param>
    internal sealed class FakeWriter(params string[] answers) : ILlmEngine
    {
        public List<(string Request, string Schema)> Asked { get; } = [];

        public Task<string> WriteJsonAsync(IReadOnlyList<ChatMessage> messages, string schema, SamplerSettings sampler, CancellationToken ct)
        {
            Asked.Add((string.Join('\n', messages.Select(m => m.Text)), schema));
            return Task.FromResult(answers[Asked.Count - 1]);
        }

        public Task LoadAsync(LlmOptions options, CancellationToken ct) => Task.CompletedTask;

        public IAsyncEnumerable<string> StreamReplyAsync(IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, CancellationToken ct) => throw new NotSupportedException();

        public Task<int> CountTokensAsync(string text, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
