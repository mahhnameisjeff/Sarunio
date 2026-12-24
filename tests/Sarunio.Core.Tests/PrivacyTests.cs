using System.Text;
using Microsoft.Data.Sqlite;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;
using Sarunio.Core.Privacy;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

public sealed class PrivacyTests : IDisposable
{
    private static readonly byte[] Picture = [0x89, (byte)'P', (byte)'N', (byte)'G', .. Enumerable.Range(0, 5000).Select(i => (byte)i)];

    /// <summary>How <see cref="Picture"/> begins. Three letters alone also turn up by chance in sealed files, about once in 100 runs.</summary>
    private const string PictureStart = "PNG\0\u0001\u0002\u0003\u0004";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sarunio-" + Guid.NewGuid().ToString("N"));
    private readonly CharacterStore _store;

    public PrivacyTests()
    {
        Directory.CreateDirectory(_folder);
        _store = new CharacterStore(_folder);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>A character with two pictures and a voice, and settings with something about the user.</summary>
    private async Task FillAsync()
    {
        await _store.SaveAsync(new Character { Id = "mira", Name = "Mira", Persona = "Hides a smuggled letter." }, Ct);
        await _store.SavePortraitAsync("mira", Picture, Ct);
        await _store.AddPictureAsync("mira", [.. Picture, 1], Ct);
        await WavFile.WriteAsync(OwnVoice.PathOf(_store.FolderOf("mira")), new SpeechAudio([0.1f, 0.2f], 48_000), Ct);
        await AppSettings.UpdateAsync(_folder, s => s with { UserName = "Robin", AboutUser = "Lives with a cat named Olive.", Volume = 0.5f }, Ct);
        await SayAsync(_folder, "The key is under the flowerpot.");
        await new ChatHistoryStore(_folder).ChangeMemoryAsync("mira", null, "Is afraid of geese.", Ct);
    }

    private static async Task SayAsync(string folder, string text)
    {
        var history = new ChatHistoryStore(folder);
        var conversation = await history.OpenAsync("mira", Ct);
        await history.AddMessageAsync(conversation.Id, conversation.Messages.Count, new ChatMessage(ChatRole.User, text), Ct);
    }

    private async Task AssertReadableAsync(string folder)
    {
        var store = new CharacterStore(folder);
        Assert.Equal("Hides a smuggled letter.", (await store.LoadAsync("mira", Ct))!.Persona);
        var pictures = store.ListPictures("mira");
        Assert.Equal([[.. Picture, 1], Picture], pictures.Select(p => PrivateFiles.Read(p)));
        Assert.True(store.IsPortrait("mira", pictures[1]));
        Assert.False(store.IsPortrait("mira", pictures[0]));
        Assert.Equal(2, WavFile.Read(OwnVoice.PathOf(store.FolderOf("mira"))).Samples.Length);
        var settings = await AppSettings.LoadAsync(folder, Ct);
        Assert.Equal(("Robin", "Lives with a cat named Olive.", 0.5f), (settings.UserName, settings.AboutUser, settings.Volume));
        var conversation = await new ChatHistoryStore(folder).OpenAsync("mira", Ct);
        Assert.Equal("The key is under the flowerpot.", Assert.Single(conversation.Messages).Text);
        Assert.Equal(["Is afraid of geese."], conversation.Memory);
    }

    /// <summary>What any other program finds in the folder.</summary>
    private static bool Holds(string folder, string text) => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any(f => IsIn(f, text));

    private static bool IsIn(string path, string text)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var content = new byte[file.Length];
        file.ReadExactly(content);
        return content.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;
    }

    private static string CopyOf(string folder)
    {
        var copy = folder + "-copy";
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        return copy;
    }

    [Fact]
    public void ASealedFile_OpensOnlyWithItsKey_AndNotWhenAnythingChanged()
    {
        var key = DataKey.Create();
        var file = key.Seal("a secret"u8);
        Assert.True(DataKey.IsSealed(file));
        Assert.False(DataKey.IsSealed("a secret"u8));
        Assert.Equal("a secret"u8.ToArray(), key.Open(file));
        Assert.Equal(8 + DataKey.Overhead, file.Length);
        Assert.NotEqual(file, key.Seal("a secret"u8));
        Assert.Empty(key.Open(key.Seal([])));

        Assert.Contains("another recovery key", Assert.Throws<InvalidDataException>(() => DataKey.Create().Open(file)).Message);
        for (var i = 0; i < file.Length; i++)
        {
            var changed = file.ToArray();
            changed[i] ^= 1;
            Assert.ThrowsAny<Exception>(() => key.Open(changed));
        }

        Assert.Contains("emma.png is damaged", Assert.Throws<InvalidDataException>(() => key.Open(file.AsSpan(0, file.Length - 1), "emma.png")).Message);
        Assert.Throws<InvalidDataException>(() => key.Open(file.AsSpan(0, 12)));
    }

    [Fact]
    public void ARecoveryKey_IsReadAsPeopleTypeIt_AndMistakesAreFound()
    {
        var key = DataKey.Create();
        Assert.Matches(@"\A([0-9A-HJKMNP-TV-Z]{4}-){6}[0-9A-HJKMNP-TV-Z]{4}\z", key.RecoveryKey);
        Assert.NotEqual(key.RecoveryKey, DataKey.Create().RecoveryKey);

        var typed = " " + key.RecoveryKey.ToLowerInvariant().Replace('-', ' ').Replace('0', 'o').Replace('1', 'l') + "\r\n";
        var again = DataKey.FromRecoveryKey(typed)!;
        Assert.Equal((key.Id, key.RecoveryKey, key.DatabaseKey), (again.Id, again.RecoveryKey, again.DatabaseKey));
        Assert.Equal("x"u8.ToArray(), again.Open(key.Seal("x"u8)));

        Assert.Null(DataKey.FromRecoveryKey(""));
        Assert.Null(DataKey.FromRecoveryKey(key.RecoveryKey[..^1]));
        Assert.Null(DataKey.FromRecoveryKey(key.RecoveryKey + "0"));

        // One wrong character is noticed nearly always: two characters check the others.
        var missed = Enumerable.Range(0, 300).Count(_ =>
        {
            var right = DataKey.Create().RecoveryKey;
            return DataKey.FromRecoveryKey((right[0] == 'A' ? 'B' : 'A') + right[1..]) is not null;
        });
        Assert.InRange(missed, 0, 5);
    }

    [Fact]
    public void WindowsKeepsASecret_ForThisUser()
    {
        var kept = WindowsSeal.Seal("the key"u8);
        Assert.True(kept.AsSpan().IndexOf("the key"u8) < 0);
        Assert.Equal("the key"u8.ToArray(), WindowsSeal.Open(kept));
        kept[^1] ^= 1;
        Assert.Null(WindowsSeal.Open(kept));
        Assert.Null(WindowsSeal.Open([]));
    }

    [Fact]
    public async Task WhileNothingIsProtected_FilesArePlain()
    {
        await FillAsync();
        await AssertReadableAsync(_folder);
        Assert.True(Holds(_folder, "smuggled letter"));
        Assert.True(Holds(_folder, "named Olive"));
        Assert.True(Holds(_folder, PictureStart));
        Assert.Equal(new Vault(null, false, false), Vault.Of(_folder));
        Assert.Empty(await FileProtection.FinishAsync(_folder, ct: Ct));
        Assert.Empty(await FileProtection.TurnOffAsync(_folder, ct: Ct));
        Assert.False(File.Exists(Path.Combine(_folder, Vault.FileName)));
    }

    [Fact]
    public async Task TurnedOn_NothingPrivateIsReadableOutside_AndTheAppGoesOnAsBefore()
    {
        await FillAsync();
        var dates = _store.ListPictures("mira").Select(File.GetLastWriteTimeUtc).ToList();
        var leftover = Path.Combine(_store.FolderOf("mira"), $"character.json.{Guid.NewGuid():N}.tmp");
        await File.WriteAllTextAsync(leftover, "smuggled letter", Ct);

        var key = DataKey.Create();
        Assert.False(FileProtection.HasUnprotectedCopy(_folder));
        Assert.Empty(await FileProtection.TurnOnAsync(_folder, key, ct: Ct));

        // The old conversations stay until the user has looked at the new ones.
        Assert.True(FileProtection.HasUnprotectedCopy(_folder));
        Assert.True(Holds(_folder, "flowerpot"));
        FileProtection.DeleteUnprotectedCopy(_folder);
        foreach (var text in new[] { "smuggled letter", "Mira", "named Olive", "Robin", PictureStart, "RIFF", "flowerpot", "geese", "SQLite", "conversations", key.RecoveryKey })
        {
            Assert.False(Holds(_folder, text), text);
        }

        Assert.False(File.Exists(leftover));
        await AssertReadableAsync(_folder);
        Assert.Equal(dates, _store.ListPictures("mira").Select(File.GetLastWriteTimeUtc));

        // What is saved from now on is sealed at once.
        await _store.SaveAsync(new Character { Id = "old-smith", Name = "Old Smith", Persona = "Forges coins." }, Ct);
        await _store.AddPictureAsync("old-smith", Picture, Ct);
        await AppSettings.UpdateAsync(_folder, s => s with { AboutUser = "Collects stamps." }, Ct);
        Assert.False(Holds(_folder, "Forges coins"));
        Assert.False(Holds(_folder, PictureStart));
        Assert.False(Holds(_folder, "stamps"));
        Assert.Equal("Forges coins.", (await _store.LoadAsync("old-smith", Ct))!.Persona);
        Assert.Equal("Collects stamps.", (await AppSettings.LoadAsync(_folder, Ct)).AboutUser);

        // The rest of the settings is needed before any key is.
        Assert.True(Holds(_folder, "\"volume\": 0.5"));
    }

    [Fact]
    public async Task TheNextStart_FindsTheKey()
    {
        await FillAsync();
        await FileProtection.TurnOnAsync(_folder, DataKey.Create(), ct: Ct);
        Vault.Forget(_folder);
        Assert.True(Vault.Of(_folder) is { IsOn: true, IsLocked: false, Key: not null });
        await AssertReadableAsync(_folder);
    }

    [Fact]
    public async Task TurnedOff_ThePlainFilesAreBack()
    {
        await FillAsync();
        var before = Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllBytes);
        await FileProtection.TurnOnAsync(_folder, DataKey.Create(), ct: Ct);
        FileProtection.DeleteUnprotectedCopy(_folder);
        Assert.Empty(await FileProtection.TurnOffAsync(_folder, ct: Ct));

        // Also no key is left that nobody needs.
        Assert.Equal(before.Keys.Order(), Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories).Order());

        // The database is a new file with the same content, which AssertReadable looks at.
        Assert.All(before.Where(f => Path.GetExtension(f.Key) != ".db"), f => Assert.Equal(f.Value, File.ReadAllBytes(f.Key)));
        Assert.True(IsIn(Path.Combine(_folder, "history.db"), "flowerpot"));
        await AssertReadableAsync(_folder);
        Assert.Equal(new Vault(null, false, false), Vault.Of(_folder));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StoppedHalfway_EverythingIsReadable_AndTheNextStartFinishes(bool turnsOn)
    {
        await FillAsync();
        var key = DataKey.Create();
        if (!turnsOn)
        {
            await FileProtection.TurnOnAsync(_folder, key, ct: Ct);
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var progress = new Reports(p =>
        {
            if (p.Done == 2)
            {
                stop.Cancel();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => turnsOn
            ? FileProtection.TurnOnAsync(_folder, key, progress, stop.Token)
            : FileProtection.TurnOffAsync(_folder, progress, stop.Token));
        var files = PrivateFiles.List(_folder);
        Assert.Equal(2, files.Count(f => PrivateFiles.IsSealed(f) == turnsOn));
        Assert.Equal(5, files.Count);

        Vault.Forget(_folder);
        await AssertReadableAsync(_folder);
        Assert.Empty(await FileProtection.FinishAsync(_folder, ct: Ct));
        Assert.All(files, f => Assert.Equal(turnsOn, PrivateFiles.IsSealed(f)));
        await AssertReadableAsync(_folder);
        Assert.Equal(turnsOn, File.Exists(Path.Combine(_folder, Vault.FileName)));
    }

    [Fact]
    public async Task TurnedOnAgainHalfway_TheOldKeyStays()
    {
        await FillAsync();
        var key = DataKey.Create();
        await FileProtection.TurnOnAsync(_folder, key, ct: Ct);
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FileProtection.TurnOffAsync(_folder, new Reports(p => stop.Cancel()), stop.Token));
        Assert.Empty(await FileProtection.TurnOnAsync(_folder, DataKey.Create(), ct: Ct));
        Assert.Equal(key.RecoveryKey, Vault.Of(_folder).Key!.RecoveryKey);
        await AssertReadableAsync(_folder);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnAnotherPc_TheRecoveryKeyOpensACopy(bool hasKeyFile)
    {
        await FillAsync();
        var key = DataKey.Create();
        await FileProtection.TurnOnAsync(_folder, key, ct: Ct);
        var copy = CopyOf(_folder);
        try
        {
            var file = Path.Combine(copy, Vault.FileName);
            if (hasKeyFile)
            {
                // As if another Windows had sealed it.
                var text = await File.ReadAllTextAsync(file, Ct);
                var start = text.IndexOf("\"windows\": \"", StringComparison.Ordinal) + 60;
                await File.WriteAllTextAsync(file, text[..start] + (text[start] == 'A' ? 'B' : 'A') + text[(start + 1)..], Ct);
            }
            else
            {
                File.Delete(file);
            }

            Assert.Equal(new Vault(null, true, true), Vault.Of(copy));
            var store = new CharacterStore(copy);
            await Assert.ThrowsAsync<LockedFilesException>(() => store.LoadAsync("mira", Ct));
            await Assert.ThrowsAsync<LockedFilesException>(() => new ChatHistoryStore(copy).OpenAsync("mira", Ct));

            // Nothing is saved plainly beside the sealed files, and nothing that is sealed gets lost.
            await Assert.ThrowsAsync<LockedFilesException>(() => store.SaveAsync(new Character { Id = "new", Name = "New" }, Ct));
            await Assert.ThrowsAsync<LockedFilesException>(() => FileProtection.TurnOnAsync(copy, DataKey.Create(), ct: Ct));
            await Assert.ThrowsAsync<LockedFilesException>(() => FileProtection.TurnOffAsync(copy, ct: Ct));
            Assert.Equal("Friend", (await AppSettings.UpdateAsync(copy, s => s with { ShowsDetails = true }, Ct)).UserName);

            Assert.Contains("typing mistake", (await Assert.ThrowsAsync<InvalidDataException>(() => FileProtection.UnlockAsync(copy, "1234", Ct))).Message);
            Assert.Contains("other files", (await Assert.ThrowsAsync<InvalidDataException>(() => FileProtection.UnlockAsync(copy, DataKey.Create().RecoveryKey, Ct))).Message);
            Assert.True(Vault.Of(copy).IsLocked);

            await FileProtection.UnlockAsync(copy, key.RecoveryKey.ToLowerInvariant(), Ct);
            await AssertReadableAsync(copy);
            Assert.True((await AppSettings.LoadAsync(copy, Ct)).ShowsDetails);
            Vault.Forget(copy);
            await AssertReadableAsync(copy);
        }
        finally
        {
            Directory.Delete(copy, recursive: true);
        }
    }

    [Fact]
    public async Task WithoutTheRecoveryKey_TheAppStartsAnew_AndTheOldFilesStay()
    {
        Assert.True(FileProtection.IsFresh(_folder));
        await FillAsync();
        Assert.False(FileProtection.IsFresh(_folder));
        var key = DataKey.Create();
        await FileProtection.TurnOnAsync(_folder, key, ct: Ct);
        var copy = CopyOf(_folder);
        try
        {
            // One character that is not protected, as when its folder was copied here.
            File.Delete(Path.Combine(copy, Vault.FileName));
            Directory.CreateDirectory(Path.Combine(copy, "characters", "anna"));
            await File.WriteAllTextAsync(Path.Combine(copy, "characters", "anna", "character.json"), """{ "name": "Anna" }""", Ct);
            Assert.True(Vault.Of(copy).IsLocked);
            var aside = await FileProtection.SetAsideAsync(copy, Ct);
            Assert.Equal(new Vault(null, false, false), Vault.Of(copy));
            Assert.Equal(["anna"], new CharacterStore(copy).ListIds());
            Assert.Empty((await new ChatHistoryStore(copy).OpenAsync("mira", Ct)).Messages);
            var settings = await AppSettings.LoadAsync(copy, Ct);
            Assert.Equal(("Friend", "", 0.5f), (settings.UserName, settings.AboutUser, settings.Volume));

            // The key turns up after all.
            Assert.True(Vault.Of(aside).IsLocked);
            await FileProtection.UnlockAsync(aside, key.RecoveryKey, Ct);
            await AssertReadableAsync(aside);
        }
        finally
        {
            Directory.Delete(copy, recursive: true);
        }
    }

    [Fact]
    public async Task ACharacterFromAnotherProtectedPc_IsRefusedAlone()
    {
        await FillAsync();
        await FileProtection.TurnOnAsync(_folder, DataKey.Create(), ct: Ct);
        var mira = Path.Combine(_store.FolderOf("mira"), "character.json");
        Directory.CreateDirectory(_store.FolderOf("stranger"));
        await File.WriteAllBytesAsync(Path.Combine(_store.FolderOf("stranger"), "character.json"), DataKey.Create().Seal("{}"u8), Ct);
        Assert.Contains("another recovery key", (await Assert.ThrowsAsync<InvalidDataException>(() => _store.LoadAsync("stranger", Ct))).Message);
        await AssertReadableAsync(_folder);
        Assert.True(PrivateFiles.IsSealed(mira));

        // Settings from another key start anew at the start of the app, and the old file is kept.
        var settings = Path.Combine(_folder, "settings.json");
        await File.WriteAllTextAsync(settings, $$"""{ "volume": 0.3, "sealed": "{{Convert.ToBase64String(DataKey.Create().Seal("{}"u8))}}" }""", Ct);
        await Assert.ThrowsAsync<InvalidDataException>(() => AppSettings.LoadAsync(_folder, Ct));
        Assert.Equal(settings + ".bad", (await AppSettings.LoadOrResetAsync(_folder, Ct)).Damaged);

        // They do not keep the other files from being converted.
        await File.WriteAllTextAsync(settings, $$"""{ "sealed": "{{Convert.ToBase64String(DataKey.Create().Seal("{}"u8))}}" }""", Ct);
        Assert.Equal(["settings.json"], (await FileProtection.TurnOffAsync(_folder, ct: Ct)).Where(f => !f.Contains("stranger", StringComparison.Ordinal)));
        Assert.False(PrivateFiles.IsSealed(mira));
    }

    [Fact]
    public async Task AFileInUse_IsWaitedFor()
    {
        await FillAsync();
        var mira = Path.Combine(_store.FolderOf("mira"), "character.json");
        async Task WhileInUseAsync(string file, Func<Task> action)
        {
            // As a virus scanner does: nobody else may read or replace it meanwhile.
            Task running;
            using (BusyFile.WhenFree(() => new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)))
            {
                running = Task.Run(action, Ct);
                await Task.WhenAny(running, Task.Delay(200, Ct));
                Assert.False(running.IsCompleted);
            }

            await running;
        }

        await WhileInUseAsync(mira, async () => Assert.Empty(await FileProtection.TurnOnAsync(_folder, DataKey.Create(), ct: Ct)));
        Assert.True(PrivateFiles.IsSealed(mira));
        await WhileInUseAsync(Path.Combine(_folder, "history.db"), async () => Assert.Empty(await FileProtection.TurnOffAsync(_folder, ct: Ct)));
        await WhileInUseAsync(Path.Combine(_folder, "settings.json"), async () => Assert.Empty(await FileProtection.TurnOnAsync(_folder, DataKey.Create(), ct: Ct)));
        Vault.Forget(_folder);
        await WhileInUseAsync(Path.Combine(_folder, Vault.FileName), () => Task.Run(() => Assert.True(Vault.Of(_folder) is { IsOn: true, IsLocked: false })));
        await AssertReadableAsync(_folder);

        await WhileInUseAsync(mira, () => PrivateFiles.WriteAsync(mira, "{ \"id\": \"mira\", \"name\": \"Mira\" }"u8.ToArray(), ct: Ct));
        Assert.Equal("Mira", (await _store.LoadAsync("mira", Ct))!.Name);
        Assert.DoesNotContain(Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories), f => f.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADamagedFile_IsNamed_AndTheOthersAreDone()
    {
        await FillAsync();
        await FileProtection.TurnOnAsync(_folder, DataKey.Create(), ct: Ct);
        var picture = _store.ListPictures("mira")[0];
        var content = await File.ReadAllBytesAsync(picture, Ct);
        content[^1] ^= 1;
        await File.WriteAllBytesAsync(picture, content, Ct);

        Assert.Contains(Path.GetFileName(picture), Assert.Throws<InvalidDataException>(() => PrivateFiles.Read(picture)).Message);
        Assert.Equal([picture], await FileProtection.TurnOffAsync(_folder, ct: Ct));
        Assert.Single(PrivateFiles.List(_folder), PrivateFiles.IsSealed);

        // Its key is still needed, should the file be repaired.
        Assert.True(File.Exists(Path.Combine(_folder, Vault.FileName)));
    }

    [Fact]
    public async Task FilesFromElsewhere_AreNeverSealed()
    {
        await FillAsync();
        await FileProtection.TurnOnAsync(_folder, DataKey.Create(), ct: Ct);
        foreach (var path in new[] { "profiles.json", "voices/narrator.wav", "characters/notes.json", "characters/mira/a/b/c.png", "characters/mira/card.txt" })
        {
            await PrivateFiles.WriteAsync(Path.Combine(_folder, path), "plain"u8.ToArray(), ct: Ct);
            Assert.Equal("plain", await File.ReadAllTextAsync(Path.Combine(_folder, path), Ct));
        }
    }

    [Fact]
    public async Task ANewDatabase_IsSealedFromTheStart_WithItsJournal()
    {
        var key = DataKey.Create();
        await FileProtection.TurnOnAsync(_folder, key, ct: Ct);
        for (var i = 0; i < 50; i++)
        {
            await SayAsync(_folder, $"The flowerpot number {i}.");
        }

        Assert.False(FileProtection.HasUnprotectedCopy(_folder));
        Assert.False(Holds(_folder, "flowerpot"));
        var path = Path.Combine(_folder, "history.db");
        using (var open = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Password = key.DatabaseKey }.ToString()))
        {
            open.Open();
            using var change = open.CreateCommand();
            change.CommandText = "BEGIN; UPDATE messages SET text = text || ' It is green.';";
            change.ExecuteNonQuery();
            Assert.True(new FileInfo(path + "-journal").Length > 0);
            Assert.False(Holds(_folder, "flowerpot"));
        }

        using var other = new SqliteConnection($"Data Source={path};Pooling=False");
        Assert.ThrowsAny<SqliteException>(() =>
        {
            other.Open();
            using var read = other.CreateCommand();
            read.CommandText = "SELECT count(*) FROM messages";
            read.ExecuteScalar();
        });
    }

    [Fact]
    public async Task ADatabaseInUseElsewhere_StaysAsItIs_AndIsDoneLater()
    {
        await FillAsync();
        var path = Path.Combine(_folder, "history.db");
        await using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            Assert.Equal(["history.db"], await FileProtection.TurnOnAsync(_folder, DataKey.Create(), ct: Ct));
            await AssertReadableAsync(_folder);
        }

        // Also what a crash has left is cleared away.
        await File.WriteAllTextAsync(PrivateFiles.TemporaryNameFor(path), "flowerpot", Ct);
        await File.WriteAllTextAsync(PrivateFiles.TemporaryNameFor(path) + "-journal", "flowerpot", Ct);
        Assert.Empty(await FileProtection.FinishAsync(_folder, ct: Ct));
        FileProtection.DeleteUnprotectedCopy(_folder);
        Assert.False(Holds(_folder, "flowerpot"));
        await AssertReadableAsync(_folder);
    }

    [Fact]
    public async Task ADamagedDatabase_IsRefusedWithAMessage_AndNotConverted()
    {
        await FillAsync();
        await FileProtection.TurnOnAsync(_folder, DataKey.Create(), ct: Ct);
        var path = Path.Combine(_folder, "history.db");
        var content = await File.ReadAllBytesAsync(path, Ct);
        content[200] ^= 1;
        await File.WriteAllBytesAsync(path, content, Ct);
        Assert.Contains("history.db", (await Assert.ThrowsAsync<IOException>(() => new ChatHistoryStore(_folder).OpenAsync("mira", Ct))).Message);
        Assert.Equal(["history.db"], await FileProtection.TurnOffAsync(_folder, ct: Ct));
        Assert.Equal(content, await File.ReadAllBytesAsync(path, Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EverythingCanBeTakenOut_AndUsedElsewhere(bool isProtected)
    {
        await FillAsync();
        if (isProtected)
        {
            await FileProtection.TurnOnAsync(_folder, DataKey.Create(), ct: Ct);
        }

        var parent = Directory.CreateDirectory(_folder + "-out").FullName;
        try
        {
            var folder = await FileExport.ExportAsync(_folder, parent, ct: Ct);
            await AssertReadableAsync(folder);
            Assert.Equal(new Vault(null, false, false), Vault.Of(folder));
            Assert.Equal(PrivateFiles.List(_folder).Count, PrivateFiles.List(folder).Count(f => !PrivateFiles.IsSealed(f)));
            var text = await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(Path.Combine(folder, "conversations", "mira"))), Ct);
            Assert.StartsWith("Robin, 2", text);
            Assert.Contains("The key is under the flowerpot.", text);
            Assert.EndsWith(" (2)", await FileExport.ExportAsync(_folder, parent, ct: Ct));

            // The original stays as it is, and half an export does not.
            Assert.Equal(isProtected, Vault.Of(_folder).IsOn);
            using var stop = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FileExport.ExportAsync(_folder, parent, new Reports(p => stop.Cancel()), stop.Token));
            Assert.Equal(2, Directory.GetDirectories(parent).Length);
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private sealed class Reports(Action<ProtectionProgress> onReport) : IProgress<ProtectionProgress>
    {
        public void Report(ProtectionProgress value) => onReport(value);
    }
}
