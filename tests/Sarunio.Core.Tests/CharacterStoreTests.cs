using Sarunio.Core.Characters;

namespace Sarunio.Core.Tests;

public sealed class CharacterStoreTests : IDisposable
{
    private readonly TestModelFiles _files = new();
    private readonly CharacterStore _store;

    public CharacterStoreTests() => _store = new CharacterStore(_files.Folder);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private async Task Write(string folder, string json)
    {
        var path = Path.Combine(_store.Folder, folder);
        Directory.CreateDirectory(path);
        await File.WriteAllTextAsync(Path.Combine(path, "character.json"), json, Ct);
    }

    [Fact]
    public async Task Load_ReadsTheFormatFromThePlan()
    {
        await Write("harbor-mira", """
            {
              "id": "harbor-mira",
              "name": "Mira",
              "persona": "{{char}} is a smuggler in the harbor district...",
              "scenario": "Night, a tavern back room. {{user}} owes {{char}} money.",
              "greeting": "You're late. Sit down before someone sees you.",
              "lore": [ { "keys": ["harbor", "docks"], "text": "The harbor is run by the Gull family." } ],
              "style": "Replies under 3 sentences. Never speak for {{user}}.",
              "voice": { "engine": "kokoro", "voiceId": "af_heart", "speed": 1.1 },
              "modelOverrides": { "chat": null },
              "portraitPrompt": ""
            }
            """);

        var mira = (await _store.LoadAsync("harbor-mira", Ct))!;

        Assert.Equal(("harbor-mira", "Mira"), (mira.Id, mira.Name));
        Assert.Equal(["harbor", "docks"], Assert.Single(mira.Lore).Keys);
        Assert.Equal(new CharacterVoice { Engine = "kokoro", VoiceId = "af_heart", Speed = 1.1 }, mira.Voice);
        Assert.Null(mira.ModelOverrides.Chat);
    }

    [Fact]
    public async Task Save_ThenLoad_KeepsEverything_AlsoOtherAlphabets()
    {
        var character = new Character { Id = "Ķīsītis_1", Name = "Ķīsītis", Persona = "Runā latviski.", ModelOverrides = new() { Chat = "my-model" } };

        await _store.SaveAsync(character, Ct);
        var loaded = (await _store.LoadAsync(character.Id, Ct))!;

        Assert.Equal((character.Name, character.Persona, "my-model"), (loaded.Name, loaded.Persona, loaded.ModelOverrides.Chat));
        Assert.Equal([character.Id], _store.ListIds());
    }

    [Fact]
    public async Task CopiedFolder_IsANewCharacter()
    {
        await Write("copy", """{ "id": "original", "name": "Twin" }""");

        Assert.Equal("copy", (await _store.LoadAsync("copy", Ct))!.Id);
    }

    [Fact]
    public async Task List_SkipsFoldersWithoutACharacter()
    {
        Assert.Empty(_store.ListIds());
        await Write("b", """{ "id": "b", "name": "B" }""");
        await Write("A", """{ "id": "A", "name": "A" }""");
        Directory.CreateDirectory(Path.Combine(_store.Folder, "empty"));

        Assert.Equal(["A", "b"], _store.ListIds());
        Assert.Null(await _store.LoadAsync("empty", Ct));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../outside")]
    [InlineData("a/b")]
    [InlineData(@"C:\x")]
    [InlineData("")]
    [InlineData("name\n")]
    public async Task Ids_CannotLeaveTheCharactersFolder(string id)
    {
        Assert.Null(await _store.LoadAsync(id, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => _store.SaveAsync(new Character { Id = id, Name = "X" }, Ct));
    }

    [Fact]
    public async Task Mistakes_AreReportedWithTheFileName()
    {
        await Write("broken", """{ "id": "broken" }""");

        Assert.Contains("character.json", (await Assert.ThrowsAsync<InvalidDataException>(() => _store.LoadAsync("broken", Ct))).Message);
    }
}
