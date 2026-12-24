using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

[Collection(RealModels.Name)]
public sealed class CharacterCreationTests : IDisposable
{
    private const string Version2 = """
        {
          "spec": "chara_card_v2", "spec_version": "2.0",
          "data": {
            "name": "Ķīsītis", "description": "<BOT> is a smith.\r\nStrong.", "personality": "grumpy", "scenario": "{{user}} needs a sword.",
            "first_mes": "What?", "mes_example": "<START>\n<USER>: Hi\n{{char}}: Hmph.", "system_prompt": "ignored",
            "character_book": { "entries": [
              { "keys": ["iron", " "], "content": "Iron is rare.", "enabled": true },
              { "keys": ["gold"], "content": "Hidden.", "enabled": false },
              { "keys": [], "content": "It always rains.", "constant": true },
              { "keys": ["empty"], "content": " " }, 5 ] }
          }
        }
        """;

    private static readonly VoiceInfo[] Voices =
    [
        new("af_a", "A", "en-US", VoiceGender.Female), new("am_b", "B", "en-US", VoiceGender.Male), new("ef_c", "C", "es-ES", VoiceGender.Female),
    ];

    private readonly TestModelFiles _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private static byte[] Json(string text) => Encoding.UTF8.GetBytes(text);

    private static byte[] Base64(string json) => Encoding.ASCII.GetBytes(Convert.ToBase64String(Json(json)));

    private static byte[] Zip(byte[] data)
    {
        using var packed = new MemoryStream();
        using (var stream = new ZLibStream(packed, CompressionLevel.Optimal))
        {
            stream.Write(data);
        }

        return packed.ToArray();
    }

    private static byte[] Png(params (string Type, byte[] Data)[] chunks)
    {
        static byte[] Chunk(string type, byte[] data)
        {
            var length = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
            return [.. length, .. Encoding.ASCII.GetBytes(type), .. data, 0, 0, 0, 0];
        }

        return [0x89, .. "PNG\r\n\x1a\n"u8, .. Chunk("IHDR", new byte[13]), .. chunks.SelectMany(c => Chunk(c.Type, c.Data)), .. Chunk("IEND", [])];
    }

    private static byte[] Keyword(string keyword, params byte[][] rest) => [.. Encoding.ASCII.GetBytes(keyword), 0, .. rest.SelectMany(r => r)];

    [Fact]
    public void Card_SaysWhatWasLeftOut_ButNotWhenThisAppWroteIt()
    {
        Assert.Equal(["its system prompt"], TavernCard.Read(Json(Version2)).LeftOut);
        Assert.Equal(["its instructions after the conversation", "2 other greetings"], TavernCard.Read(Json(
            """{ "data": { "name": "A", "system_prompt": " ", "post_history_instructions": "Be short.", "alternate_greetings": ["Hi", "", 4, "Hello"] } }""")).LeftOut);
        Assert.Empty(TavernCard.Read(Json("""{ "name": "A", "description": "x" }""")).LeftOut);
        Assert.Empty(TavernCard.Read(TavernCard.Write(new Character { Id = "a", Name = "A", Greeting = "Hi" }, null)).LeftOut);
    }

    [Fact]
    public void Card_Version2_BringsTextsAndLore()
    {
        var (character, picture) = TavernCard.Read([0xEF, 0xBB, 0xBF, .. Json(Version2)]);

        Assert.Null(picture);
        Assert.Equal(("Ķīsītis", "What?", "{{user}} needs a sword."), (character.Name, character.Greeting, character.Scenario));
        Assert.Equal("{{char}} is a smith.\nStrong.\nPersonality: grumpy\nIt always rains.", character.Persona);
        Assert.Equal(["iron"], Assert.Single(character.Lore).Keys);
        Assert.Equal("Iron is rare.", character.Lore[0].Text);
        Assert.Equal(CharacterGenerator.DefaultStyle + "\nExample of how {{char}} talks:\n{{user}}: Hi\n{{char}}: Hmph.", character.Style);
    }

    [Fact]
    public void Card_Version1_HasEverythingAtTheTop()
    {
        var character = TavernCard.Read(Json("""{ "name": "Old", "description": "A wizard.", "first_mes": "Hello." }""")).Character;

        Assert.Equal(("Old", "A wizard.", "Hello.", CharacterGenerator.DefaultStyle), (character.Name, character.Persona, character.Greeting, character.Style));
    }

    public static TheoryData<string, byte[]> Pictures() => new()
    {
        { "plain", Png(("tEXt", Keyword("chara", Base64(Version2)))) },
        { "compressed", Png(("tEXt", Keyword("Comment", "x"u8.ToArray())), ("zTXt", Keyword("chara", [0], Zip(Base64(Version2))))) },
        { "international", Png(("iTXt", Keyword("chara", [0, 0], "en\0x\0"u8.ToArray(), Base64(Version2)))) },
        { "version 3 wins", Png(("tEXt", Keyword("chara", Base64("""{ "name": "Copy" }"""))), ("tEXt", Keyword("ccv3", Base64(Version2)))) },
    };

    [Theory]
    [MemberData(nameof(Pictures), DisableDiscoveryEnumeration = true)]
    public void Card_InAPicture_IsReadFromItsMetadata(string kind, byte[] png)
    {
        var (character, picture) = TavernCard.Read(png);

        Assert.True(character.Name == "Ķīsītis", kind);
        Assert.Same(png, picture);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportedCard_BringsTheWholeCharacterBack(bool hasPicture)
    {
        var mira = new Character
        {
            Id = "mira", Name = "Mīra", Persona = "{{char}} is a smuggler.\nBrave.", Scenario = "A tavern.", Greeting = "You're late.", Style = "Short.", Narrates = true, NarratesSometimes = true, PortraitPrompt = "red hair",
            Lore = [new() { Keys = ["harbor"], Text = "The Gulls run it." }, new() { Text = "She has a sister." }],
            Voice = new CharacterVoice { ModelId = "only-here", Engine = "kokoro", VoiceId = "af_alloy", Speed = 0.8, Manner = "slow" },
            Pronunciations = [new("Mīra", "Mee-ra")],
        };
        var old = Png(("tEXt", Keyword("chara", Base64("""{ "name": "Old" }"""))), ("tEXt", Keyword("ccv3", Base64("""{ "name": "Older" }"""))), ("tEXt", Keyword("Comment", "x"u8.ToArray())));

        var card = TavernCard.Write(mira, hasPicture ? old : null);
        var (read, picture) = TavernCard.Read(card);

        Assert.Equal(hasPicture, picture is not null);
        Assert.DoesNotContain("only-here", Encoding.UTF8.GetString(card));
        var expected = mira with { Id = "new", Voice = mira.Voice with { ModelId = null } };
        Assert.Equal(JsonStore.Serialize(expected), JsonStore.Serialize(read));
        Assert.Throws<InvalidDataException>(() => TavernCard.Write(mira, [1, 2, 3]));
    }

    [Fact]
    public void FilesThatAreNoCard_SaySo_AndDamagedOnesNeverCrash()
    {
        string Refusal(byte[] file) => Assert.Throws<InvalidDataException>(() => TavernCard.Read(file)).Message;
        Assert.Contains("holds no character", Refusal(Png()));
        Assert.Contains("damaged", Refusal(Png(("tEXt", Keyword("chara", "%%%"u8.ToArray())))));
        Assert.Contains("not a character card", Refusal(Json("hello")));
        Assert.Contains("not a character card", Refusal(Json("[1, 2]")));
        Assert.Contains("no name", Refusal(Json("""{ "title": "x" }""")));
        Assert.Contains("damaged", Refusal(Png(("zTXt", Keyword("chara", [0], Zip(new byte[20 << 20]))))));

        var random = new Random(1);
        foreach (var whole in new[] { Png(("tEXt", Keyword("chara", Base64(Version2)))), Json(Version2) })
        {
            for (var attempt = 0; attempt < 3000; attempt++)
            {
                var damaged = whole[..random.Next(1, whole.Length + 1)];
                damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
                damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
                try
                {
                    TavernCard.Read(damaged);
                }
                catch (InvalidDataException)
                {
                    // The expected way to refuse a damaged file.
                }
            }
        }
    }

    [Fact]
    public async Task Generator_TurnsTheAnswerIntoACharacter()
    {
        var engine = new FakeEngine("""
            { "name": " Borin ", "gender": "male", "persona": "{{char}} is a dwarf.", "scenario": "A mine.", "greeting": "\"Who goes there?\"",
              "speech": "Talks in grunts.", "lore": [ "The mine is closed.\nBorin misses it.", " " ] }
            """);

        var borin = await CharacterGenerator.GenerateAsync(engine, new(), new CharacterNotes("An old dwarf.") { World = "A cold mountain." }, Voices, "kokoro", "en", Ct);

        Assert.Equal(("Borin", "Who goes there?", "Talks in grunts. " + CharacterGenerator.DefaultStyle), (borin.Name, borin.Greeting, borin.Style));
        Assert.Equal(new CharacterVoice { Engine = "kokoro", VoiceId = "am_b", Gender = VoiceGender.Male }, borin.Voice);
        Assert.Equal(("The mine is closed. {{char}} misses it.", 0), (Assert.Single(borin.Lore).Text, borin.Lore[0].Keys.Count));
        Assert.Contains("A cold mountain.", engine.Messages![1].Text);
        Assert.Contains("An old dwarf.", engine.Messages[1].Text);
        Assert.Equal((1.0, 0.0), (engine.Sampler!.RepeatPenalty, engine.Sampler.Dry));
    }

    [Fact]
    public async Task Generator_KeepsWhatTheUserHasSaid_WordForWord_AndDoesNotAskForIt()
    {
        // The model answers what it was not asked for, and differently.
        var engine = new FakeEngine("""
            { "name": "Rose", "gender": "female", "persona": "Sam Vane mends clocks.", "looks": "blond", "scenario": "A shop.", "greeting": "Yes?",
              "speech": "Sings.", "lore": [ "The shop is old." ] }
            """);
        var notes = new CharacterNotes("Mends clocks.")
        {
            Name = " Sam Vane ", Gender = VoiceGender.Male, UserRole = "I am the new apprentice", Closeness = -2, Looks = "copper hair,\r\na scar", Speech = "Never swears.",
            Facts = "Hates being called Sammy.\r\n\r\n[crow, bird] The crow is called Button.",
        };

        var sam = await CharacterGenerator.GenerateAsync(engine, new(), notes, Voices, "kokoro", "en", Ct);

        Assert.Equal(("Sam Vane", "am_b", "Never swears.\n" + CharacterGenerator.DefaultStyle), (sam.Name, sam.Voice!.VoiceId, sam.Style));
        Assert.Equal("{{char}} mends clocks.\nWhat {{char}} looks like: copper hair, a scar\nWho {{user}} is to {{char}}, in {{user}}'s own words: \"I am the new apprentice\"", sam.Persona);
        Assert.Equal([("", "Hates being called Sammy."), ("crow,bird", "The crow is called Button.")], sam.Lore.Select(l => (string.Join(',', l.Keys), l.Text)));

        var asked = System.Text.Json.JsonDocument.Parse(engine.Schema!).RootElement;
        Assert.Equal(["persona", "scenario", "greeting"], asked.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        Assert.Equal(["persona", "scenario", "greeting"], asked.GetProperty("required").EnumerateArray().Select(p => p.GetString()!));
        Assert.DoesNotContain("- lore:", engine.Messages![0].Text);
        Assert.All(["Sam Vane", "male", "I am the new apprentice", "Distrustful", "a scar", "Never swears.", "Button"], text => Assert.Contains(text, engine.Messages[1].Text));
    }

    [Theory]
    [InlineData("es", "ef_c")]
    [InlineData("auto", "af_a")]
    public async Task Generator_ChoosesAVoiceThatSpeaksTheLanguage(string language, string expected)
    {
        var engine = new FakeEngine("""{ "name": "Rosa", "gender": "female", "persona": "Rosa sings." }""");
        var rosa = await CharacterGenerator.GenerateAsync(engine, new(), new CharacterNotes("a singer"), Voices, "kokoro", language, Ct);
        Assert.Equal(expected, rosa.Voice!.VoiceId);

        // These voices have no woman. The character stays one, for when another voice model comes.
        rosa = await CharacterGenerator.GenerateAsync(engine, new(), new CharacterNotes("a singer"), [Voices[1]], "kokoro", language, Ct);
        Assert.Equal(("am_b", VoiceGender.Female), (rosa.Voice!.VoiceId, rosa.Voice.Gender));
    }

    [Fact]
    public async Task Generator_WritesWhatIsLeftEmpty()
    {
        var engine = new FakeEngine("""
            { "name": "Bo", "gender": "female", "persona": "Bo sails.", "looks": "tall, red coat", "scenario": "A boat.", "greeting": "Ahoy.", "speech": "Loud.", "lore": [ "The sea is cold." ] }
            """);

        var bo = await CharacterGenerator.GenerateAsync(engine, new(), new CharacterNotes("a sailor") { Name = " ", Looks = " ", Facts = "\n" }, Voices, "kokoro", "en", Ct);

        Assert.Equal(("Bo", "{{char}} sails.\nWhat {{char}} looks like: tall, red coat", "The sea is cold."), (bo.Name, bo.Persona, Assert.Single(bo.Lore).Text));
        Assert.Equal(8, System.Text.Json.JsonDocument.Parse(engine.Schema!).RootElement.GetProperty("properties").EnumerateObject().Count());
        Assert.DoesNotContain("already part", engine.Messages![1].Text);
    }

    /// <summary>In the chat, "you" is the character.</summary>
    [Theory]
    [InlineData("You have just arrived. It is your first day, and you're late.", "{{user}} has just arrived. It is {{user}}'s first day, and {{user}} is late.")]
    [InlineData("You are at the door, and Bo watches you.", "{{user}} is at the door, and {{char}} watches {{user}}.")]
    [InlineData("A sign says \"You are here\". Young people wait for you.", "A sign says \"You are here\". Young people wait for {{user}}.")]
    [InlineData("{{user}} comes into your shop.", "{{user}} comes into your shop.")]
    [InlineData("The user waits for Bo, as you know.", "{{user}} waits for {{char}}, as you know.")]
    public async Task Generator_DoesNotPutTheCharacterInTheUsersPlace(string scenario, string expected)
    {
        var engine = new FakeEngine(System.Text.Json.JsonSerializer.Serialize(new { name = "Bo", gender = "male", persona = "Bo sails.", scenario, greeting = "Are you new?", speech = "Bo hums when you are late." }));

        var bo = await CharacterGenerator.GenerateAsync(engine, new(), new CharacterNotes("a sailor"), [], null, null, Ct);

        Assert.Equal((expected, "Are you new?", "{{char}} hums when {{user}} is late. " + CharacterGenerator.DefaultStyle), (bo.Scenario, bo.Greeting, bo.Style));
    }

    [Theory]
    [InlineData("""{ "name": "Bo""", "did not finish")]
    [InlineData("""{ "name": "", "persona": "x" }""", "left out")]
    public async Task Generator_ExplainsUnusableAnswers(string answer, string expected)
    {
        var problem = await Assert.ThrowsAsync<EngineException>(() => CharacterGenerator.GenerateAsync(new FakeEngine(answer), new(), new CharacterNotes("x"), [], null, null, Ct));
        Assert.Contains(expected, problem.Message);
        Assert.DoesNotContain("model", PlainWords.Describe(problem, choosesModels: false));
    }

    [Fact]
    public async Task Store_CreatesFreeIds_KeepsPortraits_AndRecyclesFolders()
    {
        var store = new CharacterStore(_files.Folder);
        Assert.Equal(("old-smith-ķīsis", "character"), (store.CreateId(" Old Smith: Ķīsis! "), store.CreateId("!?")));
        await store.SaveAsync(new Character { Id = store.CreateId("Bo"), Name = "Bo" }, Ct);
        Assert.Equal("bo-2", store.CreateId("Bo"));
        Assert.Null(store.FindPortrait("bo"));

        await store.SavePortraitAsync("bo", [1, 2, 3], Ct);

        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(store.FindPortrait("bo")!, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SavePortraitAsync("../x", [1], Ct));
        Assert.Throws<ArgumentException>(() => store.Delete(".."));
    }

    /// <summary>Two lines in, a usable character out, with the chat model of the profile in use.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_WritesACharacterFromTwoLines()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        Assert.SkipWhen(library.Entries.All(e => e.Role != ModelRole.Chat), "The library has no chat model.");
        var entry = TalkModels.ChooseChat(library, await Profiles.LoadAsync(AppFolders.Data, Ct));
        await using var models = new ModelManager(backends);
        var engine = (await models.LoadChatAsync(entry, Ct)).Engine;

        var character = await CharacterGenerator.GenerateAsync(engine, entry.Sampler ?? new(),
            new CharacterNotes("Old engineer Dana Voss, who secretly steals water for the poor.") { World = "A space station where water is worth more than gold." }, Voices, "kokoro", "en", Ct);

        var store = new CharacterStore(_files.Folder);
        await store.SaveAsync(character with { Id = store.CreateId(character.Name) }, Ct);
        var loaded = (await store.LoadAsync(store.ListIds()[0], Ct))!;
        Assert.Contains("Voss", loaded.Name);
        Assert.Contains("water", loaded.Persona + loaded.Scenario, StringComparison.OrdinalIgnoreCase);
        Assert.InRange(loaded.Lore.Count, 1, 8);
        Assert.All([loaded.Greeting, loaded.Scenario, loaded.Style], text => Assert.NotEmpty(text));
    }

    private sealed class FakeEngine(string answer) : ILlmEngine
    {
        public IReadOnlyList<ChatMessage>? Messages { get; private set; }

        public SamplerSettings? Sampler { get; private set; }

        public string? Schema { get; private set; }

        public Task<string> WriteJsonAsync(IReadOnlyList<ChatMessage> messages, string schema, SamplerSettings sampler, CancellationToken ct)
        {
            System.Text.Json.JsonDocument.Parse(schema).Dispose();
            (Messages, Sampler, Schema) = (messages, sampler, schema);
            return Task.FromResult(answer);
        }

        public Task LoadAsync(LlmOptions options, CancellationToken ct) => throw new NotSupportedException();

        public IAsyncEnumerable<string> StreamReplyAsync(IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<int> CountTokensAsync(string text, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
