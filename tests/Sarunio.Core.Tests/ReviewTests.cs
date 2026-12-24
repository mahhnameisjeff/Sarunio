using Sarunio.Core.Characters;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using Sarunio.Core.Setup;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Tests;

/// <summary>Problems with files and settings that were fixed and must not come back.</summary>
public sealed class ReviewTests : IDisposable
{
    private readonly TestModelFiles _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Data => _files.PathOf("data");

    public void Dispose() => _files.Dispose();

    [Fact]
    public async Task TwoScreens_DoNotOverwriteEachOthersModels()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var first = await ModelLibrary.LoadAsync(Data, backends, Ct);
        var second = await ModelLibrary.LoadAsync(Data, backends, Ct);
        var a = await first.AddAsync(_files.WriteChatModel("a.gguf"), ct: Ct);
        var b = await second.AddAsync(_files.WriteChatModel("b.gguf"), ct: Ct);

        await first.UpdateAsync(a with { Settings = a.Settings with { ContextSize = 1234 } }, Ct);
        await second.UpdateAsync(b with { Settings = b.Settings with { ContextSize = 4321 } }, Ct);

        var now = await ModelLibrary.LoadAsync(Data, backends, Ct);
        Assert.Equal([("a", 1234), ("b", 4321)], now.Entries.Select(e => (e.Id, e.Settings.ContextSize!.Value)));

        // What one removed, the other cannot bring back.
        Assert.True(await first.RemoveAsync("b", Ct));
        await Assert.ThrowsAsync<ModelLibraryException>(() => second.UpdateAsync(b, Ct));
        Assert.Equal("a", Assert.Single(second.Entries).Id);
    }

    [Fact]
    public async Task TwoScreens_DoNotOverwriteEachOthersProfiles()
    {
        var first = await Profiles.LoadAsync(Data, Ct);
        var second = await Profiles.LoadAsync(Data, Ct);
        await first.SaveAsync(new ModelProfile { Id = "one", Name = "One" }, Ct);
        await second.SaveAsync(new ModelProfile { Id = "two", Name = "Two" }, Ct);
        await first.SetActiveAsync("two", Ct);

        var now = await Profiles.LoadAsync(Data, Ct);
        Assert.Equal(("one,two", "two"), (string.Join(',', now.All.Select(p => p.Id)), now.Active!.Id));
        await Assert.ThrowsAsync<ArgumentException>(() => second.SetActiveAsync("three", Ct));
        Assert.Equal(2, second.All.Count);
    }

    [Fact]
    public async Task DamagedSettings_AreSetAside_AndTheAppGoesOn()
    {
        Directory.CreateDirectory(Data);
        await File.WriteAllBytesAsync(Path.Combine(Data, "settings.json"), new byte[300], Ct);

        var (settings, damaged) = await AppSettings.LoadOrResetAsync(Data, Ct);

        Assert.Equal(AppSettings.Fresh, settings);
        Assert.Equal(300, new FileInfo(damaged!).Length);
        await AppSettings.UpdateAsync(Data, s => s with { Volume = 0.5f }, Ct);
        Assert.Null((await AppSettings.LoadOrResetAsync(Data, Ct)).Damaged);
        Assert.Empty(Directory.GetFiles(Data, "*.tmp"));
    }

    [Fact]
    public async Task StarterCharacters_AreAddedOnce()
    {
        await StarterSetup.AddCharactersAsync(AppFolders.Starter, Data, Ct);
        var store = new CharacterStore(Data);
        Assert.Equal(["emma", "harbor-mira"], store.ListIds());

        Directory.Delete(store.Folder, recursive: true);
        await StarterSetup.AddCharactersAsync(AppFolders.Starter, Data, Ct);
        Assert.Empty(store.ListIds());
    }

    [Fact]
    public void Voice_IsTheCharactersOwn_ThenOneOfTheEngine_ThenAny()
    {
        ModelEntry Entry(string id, string backend) => new() { Id = id, Role = ModelRole.Tts, Backend = backend, Source = new ModelSource { Kind = ModelSourceKind.File } };
        ModelEntry[] library = [Entry("k", "kokoro"), Entry("p1", "piper"), Entry("p2", "piper")];
        string? Find(CharacterVoice? voice) => VoiceSelection.FindModel(voice, library)?.Id;

        Assert.Equal(("p2", "p1", "p1", "k"), (
            Find(new() { ModelId = "p2", Engine = "piper" }), Find(new() { Engine = "piper" }), Find(new() { ModelId = "gone", Engine = "piper" }), Find(null)));
    }

    [Fact]
    public async Task DamagedTextLength_IsRefused_WithoutAskingForGigabytes()
    {
        // A file of 5 MB whose first key claims to be almost as long.
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x46554747u);
            writer.Write(3u);
            writer.Write(0L);
            writer.Write(1L);
            writer.Write(4_500_000L);
            writer.Write(new byte[5_000_000]);
        }

        var path = _files.Write("broken.gguf", stream.ToArray());
        await Assert.ThrowsAsync<InvalidDataException>(() => ModelFileInspector.InspectAsync(path, Ct));
    }

    [Fact]
    public void Languages_HaveNames_AndEnglishAndLatvianAreThere()
    {
        Assert.Equal(Languages.Automatic, Languages.All[0].Code);
        Assert.Equal(("English", "Latvian"), (Languages.All.Single(l => l.Code == "en").Name, Languages.All.Single(l => l.Code == "lv").Name));
        Assert.All(Languages.All, l => Assert.False(l.Name.Length < 3 || l.Name.Contains("Unknown", StringComparison.Ordinal), l.Code));
        Assert.Equal(Languages.All.Count, Languages.All.DistinctBy(l => l.Name).Count());
    }

    [Fact]
    public void CrashLog_KeepsWhatHappened_AndNeverThrows()
    {
        CrashLog.Write(Data, "testing", new InvalidOperationException("odd"));
        var text = File.ReadAllText(CrashLog.PathIn(Data));
        Assert.Contains("testing", text);
        Assert.Contains("InvalidOperationException: odd", text);
        CrashLog.Write("Z:\\|not<a>folder", "testing", new InvalidOperationException("odd"));
    }

    [Fact]
    public void Prompts_SuitMoreThanGames()
    {
        var tutor = new Character { Id = "t", Name = "Lucia", Persona = "{{char}} teaches Spanish with videos on the computer." };
        var prompt = PromptBuilder.Build(tutor, [new(ChatRole.User, "Hi")], "Peter")[0].Text;
        Assert.DoesNotContain("never heard of computers", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("game", prompt, StringComparison.OrdinalIgnoreCase);
    }
}
