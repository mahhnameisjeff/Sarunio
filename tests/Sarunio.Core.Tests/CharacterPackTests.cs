using System.IO.Compression;
using System.Text;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Privacy;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

public sealed class CharacterPackTests : IDisposable
{
    private static readonly byte[] Face = PngEncoder.Encode(new byte[12], 2, 2);
    private static readonly byte[] Walk = PngEncoder.Encode(new byte[27], 3, 3);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sarunio-" + Guid.NewGuid().ToString("N"));
    private readonly CharacterStore _here;
    private readonly CharacterStore _there;

    public CharacterPackTests()
    {
        Directory.CreateDirectory(_folder);
        (_here, _there) = (new CharacterStore(Path.Combine(_folder, "here")), new CharacterStore(Path.Combine(_folder, "there")));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Pack => Path.Combine(_folder, "Mira.zip");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>A character with everything a character can have, and things that are only between it and the user.</summary>
    private async Task<Character> FillAsync()
    {
        var mira = new Character
        {
            Id = "mira", Name = "Mira", Persona = "Hides a letter.", Greeting = "You're late.", Lore = [new() { Text = "She has a sister." }], PortraitPrompt = "red hair",
            Voice = new CharacterVoice { ModelId = "copier", Engine = "audio.cpp", VoiceId = OwnVoice.Id, Description = "low and warm", SampleText = "Well, look who walked in." },
            Changes = ["Be more suspicious."], KnowsAboutUser = false, RemembersUser = false, ModelOverrides = new() { Chat = "small" }, Narrator = NarratorVoice.Same,
        };
        await _here.SaveAsync(mira, Ct);
        await _here.SavePortraitAsync("mira", Face, Ct);
        await _here.AddPictureAsync("mira", Walk, Ct);
        await WavFile.WriteAsync(OwnVoice.PathOf(_here.FolderOf("mira")), new SpeechAudio(new float[24_000], 24_000), Ct);
        var history = new ChatHistoryStore(Path.Combine(_folder, "here"));
        var conversation = await history.OpenAsync("mira", Ct);
        await history.AddMessageAsync(conversation.Id, 0, new ChatMessage(ChatRole.User, "The key is under the flowerpot."), Ct);
        await history.ChangeMemoryAsync("mira", null, "Is afraid of geese.", Ct);
        return mira;
    }

    private static IReadOnlyList<(string Name, byte[] Content)> Unpack(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return [.. zip.Entries.Select(e =>
        {
            using var from = e.Open();
            using var to = new MemoryStream();
            from.CopyTo(to);
            return (e.FullName, to.ToArray());
        })];
    }

    private string Zip(params (string Name, byte[] Content)[] files)
    {
        var path = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in files)
        {
            using var to = zip.CreateEntry(name).Open();
            to.Write(content);
        }

        return path;
    }

    private static byte[] Card(string name) => Encoding.UTF8.GetBytes($$"""{ "data": { "name": "{{name}}" } }""");

    [Fact]
    public async Task Pack_BringsTheWholeCharacterToAnotherPc()
    {
        var mira = await FillAsync();
        await CharacterPack.WriteAsync(_here, mira, Pack, Ct);
        Assert.True(CharacterPack.IsPack(Pack));

        var read = await CharacterPack.ReadAsync(Pack, _there, ct: Ct);

        Assert.Equal(JsonStore.Serialize(mira), JsonStore.Serialize(read));
        Assert.Equal(JsonStore.Serialize(mira), JsonStore.Serialize(await _there.LoadAsync("mira", Ct)));
        Assert.Equal(_here.ListPictures("mira").Select(Path.GetFileName), _there.ListPictures("mira").Select(Path.GetFileName));
        Assert.Equal([false, true], _there.ListPictures("mira").Select(p => _there.IsPortrait("mira", p)));
        Assert.Equal(File.ReadAllBytes(OwnVoice.PathOf(_here.FolderOf("mira"))), File.ReadAllBytes(OwnVoice.PathOf(_there.FolderOf("mira"))));

        // What was said and what the character knows about the user stay where they are.
        var all = string.Concat(Unpack(Pack).Select(f => Encoding.UTF8.GetString(f.Content)));
        Assert.DoesNotContain("flowerpot", all);
        Assert.DoesNotContain("geese", all);

        // Again, and with a name whose conversations are still there: each is somebody new.
        Assert.Equal("mira-2", (await CharacterPack.ReadAsync(Pack, _there, ct: Ct)).Id);
        Assert.Equal("mira-4", (await CharacterPack.ReadAsync(Pack, _there, new HashSet<string> { "mira-3" }, Ct)).Id);
    }

    [Fact]
    public async Task Pack_OfSealedFiles_IsPlain_AndIsSealedAgainWhereFilesAre()
    {
        var mira = await FillAsync();
        await FileProtection.TurnOnAsync(Path.Combine(_folder, "here"), DataKey.Create(), ct: Ct);
        Assert.True(PrivateFiles.IsSealed(_here.FindPortrait("mira")!));

        await CharacterPack.WriteAsync(_here, mira, Pack, Ct);
        await CharacterPack.ReadAsync(Pack, _there, ct: Ct);
        Assert.Equal(Face, File.ReadAllBytes(_there.FindPortrait("mira")!));

        var again = await CharacterPack.ReadAsync(Pack, _here, ct: Ct);
        Assert.All(Directory.GetFiles(_here.FolderOf(again.Id), "*", SearchOption.AllDirectories), f => Assert.True(PrivateFiles.IsSealed(f)));
    }

    [Fact]
    public async Task Cancelled_LeavesTheOlderPack_AndNoHalfCharacter()
    {
        var mira = await FillAsync();
        File.WriteAllText(Pack, "older");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CharacterPack.WriteAsync(_here, mira, Pack, new CancellationToken(true)));
        Assert.Equal("older", File.ReadAllText(Pack));
        Assert.False(CharacterPack.IsPack(Pack));

        await CharacterPack.WriteAsync(_here, mira, Pack, Ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CharacterPack.ReadAsync(Pack, _there, ct: new CancellationToken(true)));
        Assert.Empty(_there.ListIds());
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public async Task FilesFromStrangers_StayInTheFolder_AndNothingElseIsTaken()
    {
        var path = Zip(("card.json", Card("Cleo")), ("portrait.png", Face), ("../evil.png", Face), ("pictures/../../evil.png", Face), ("pictures/20261223-101500-000.png", Walk),
            ("pictures/face.png", Face), ("character.json", Card("Other")), ("run.exe", [1]), ("C:/evil.png", Face));

        var cleo = await CharacterPack.ReadAsync(path, _there, ct: Ct);

        Assert.Equal("Cleo", cleo.Name);
        Assert.Equal(["character.json", "pictures\\20261223-101500-000.png", "portrait.png"],
            Directory.GetFiles(Path.Combine(_folder, "there"), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(_there.FolderOf(cleo.Id), f)).Order(StringComparer.Ordinal));
        Assert.Empty(Directory.GetFiles(_folder, "evil*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task WhatIsNoCharacter_IsRefused_AndLeavesNothing()
    {
        async Task<string> RefusalAsync(params (string, byte[])[] files) =>
            (await Assert.ThrowsAsync<InvalidDataException>(() => CharacterPack.ReadAsync(Zip(files), _there, ct: Ct))).Message;
        var huge = PngEncoder.Encode(new byte[12], 2, 2);
        (huge[16], huge[20]) = (0x10, 0x10);

        Assert.Contains("no character", await RefusalAsync(("readme.txt", [1])));
        Assert.Contains("no name", await RefusalAsync(("card.json", "{}"u8.ToArray())));
        Assert.Contains("damaged", await RefusalAsync(("card.json", Card("A")), ("portrait.png", [1, 2, 3])));
        Assert.Contains("damaged", await RefusalAsync(("card.json", Card("A")), ("portrait.png", huge)));
        Assert.Contains("damaged", await RefusalAsync(("card.json", Card("A")), ("voice.wav", "RIFF----WAVEfmt \u0002\0\0\0\u0001\0"u8.ToArray())));
        Assert.Contains("too large", await RefusalAsync(("card.json", Card("A")), ("portrait.png", [.. Face, .. new byte[70 << 20]])));

        // Each by itself is small enough, but together they would fill the disk.
        byte[] big = [.. Face, .. new byte[40 << 20]];
        Assert.Contains("too large", await RefusalAsync(("card.json", Card("A")), ("pictures/20261223-101500-000.png", big), ("pictures/20261223-101500-001.png", big)));
        Assert.False(Directory.Exists(_there.Folder) && Directory.EnumerateFileSystemEntries(_there.Folder).Any());
    }

    [Fact]
    public async Task DamagedPacks_NeverCrash_AndLeaveNoHalfCharacter()
    {
        await CharacterPack.WriteAsync(_here, await FillAsync(), Pack, Ct);
        var whole = File.ReadAllBytes(Pack);
        var damagedFile = Path.Combine(_folder, "damaged.zip");
        var random = new Random(1);
        for (var attempt = 0; attempt < 300; attempt++)
        {
            var damaged = attempt % 3 == 0 ? whole[..random.Next(1, whole.Length)] : [.. whole];
            damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            File.WriteAllBytes(damagedFile, damaged);
            var before = _there.ListIds().Count;
            try
            {
                await CharacterPack.ReadAsync(damagedFile, _there, ct: Ct);
                Assert.Equal(before + 1, _there.ListIds().Count);
            }
            catch (InvalidDataException)
            {
                // The expected way to refuse a damaged file.
            }

            Assert.Equal(_there.ListIds().Count, Directory.Exists(_there.Folder) ? Directory.GetDirectories(_there.Folder).Length : 0);
        }
    }

    [Theory]
    [InlineData("RIFF----WAVEjunk\u00f8\u00ff\u00ff\u00ff")]
    [InlineData("RIFF----WAVEfmt \u0004\0\0\0\u0001\0\u0001\0")]
    [InlineData("RIFF----WAVEfmt \u0010\0\0\0\u0001\0")]
    [InlineData("RIFF----WAVE")]
    [InlineData("MP3")]
    public void DamagedSound_IsRefused_AndNeverReadForever(string file) =>
        Assert.Throws<InvalidDataException>(() => WavFile.Parse(Encoding.Latin1.GetBytes(file), "voice.wav"));
}
