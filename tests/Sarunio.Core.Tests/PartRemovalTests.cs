using System.Security.Cryptography;
using System.Text.Json;
using Sarunio.Backends.StableDiffusion;
using Sarunio.Core.Images;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using Sarunio.Core.Setup;

namespace Sarunio.Core.Tests;

/// <summary>An image model with helper files, from its download to the day its part is removed.</summary>
public sealed class PartRemovalTests : IDisposable
{
    private static readonly BackendRegistry Backends = BackendRegistry.Discover(AppContext.BaseDirectory);

    private readonly TestModelFiles _files = new();
    private readonly FileServer _server = new();
    private readonly AppPart _part = new() { Id = "draw", Name = "Draw", What = "A.", Why = "B.", Models = ["art"] };
    private readonly StarterCatalog _catalog;
    private string _app;

    public PartRemovalTests()
    {
        _app = _files.PathOf("app");
        var art = _files.WriteGguf("art.gguf", new Dictionary<string, object>(),
            ("double_blocks.0.img_attn.qkv.weight", [4], 16), ("double_stream_modulation_img.lin.weight", [4], 16), ("single_blocks.0.linear1.weight", [4], 16));
        _catalog = new StarterCatalog
        {
            Models =
            [
                new StarterModel
                {
                    Id = "art", Role = ModelRole.Image, Url = Serve("art.gguf", File.ReadAllBytes(art), out var size, out var hash), SizeBytes = size, Sha256 = hash,
                    Companions = [Companion("vae.bin", 100, "vae"), Companion("words.gguf", 200, "llm"), Companion("notes.json", 300, "")],
                },
            ],
            Parts = [_part],
        };
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Data => Path.Combine(_app, "data");

    private string Models => Path.Combine(_app, "models");

    public void Dispose() => _files.Dispose();

    private string PathOf(string name) => Path.Combine(Models, name);

    private Uri Serve(string name, byte[] content, out long size, out string hash)
    {
        (size, hash) = (content.Length, Convert.ToHexString(SHA256.HashData(content)));
        return _server.Add(name, content);
    }

    private RemoteFile Companion(string name, int length, string setting) =>
        new() { Url = Serve(name, [.. Enumerable.Repeat((byte)length, length)], out var size, out var hash), SizeBytes = size, Sha256 = hash, Setting = setting };

    private Task<ModelLibrary> LoadAsync() => ModelLibrary.LoadAsync(Data, Backends, Ct);

    private async Task<ModelLibrary> InstallAsync()
    {
        var library = await LoadAsync();
        using var downloader = new ModelDownloader(_server);
        await StarterSetup.InstallAsync(_catalog.Models, [], library, new PartInstaller(_app), downloader, await ModelsFolder.LoadAsync(Data, Ct), null, Ct);
        return library;
    }

    private async Task<PartRemoval> PlanAsync(ModelLibrary library, bool isFree = true) =>
        PartRemoval.Plan(_part, _catalog, library, await DownloadedFiles.LoadAsync(Data, Ct), Models, _ => isFree);

    private async Task RemoveAsync(ModelLibrary library) =>
        await (await PlanAsync(library)).ApplyAsync(_catalog, library, await DownloadedFiles.LoadAsync(Data, Ct), Ct);

    private static IEnumerable<string?> Names(IEnumerable<string> paths) => paths.Select(Path.GetFileName);

    private IEnumerable<string?> Left() => Names(Directory.GetFiles(Models)).Order();

    private void MoveApp()
    {
        var target = _files.PathOf("moved");
        Directory.Move(_app, target);
        _app = target;
    }

    /// <summary>What the image engine would load, without loading it. It refuses when a file is missing.</summary>
    private static async Task<(string Vae, string Words)> OpenAsync(ModelLibrary library)
    {
        var entry = library.Find("art")!;
        var shape = (await ModelFileInspector.InspectAsync(entry.Source.Path!, Ct)).Image!;
        var parameters = StableDiffusionEngine.CreateParameters(new ImageModelOptions(entry.Source.Path!, shape, entry.Settings, UseGpuMemory: true));
        return ((string)parameters["vae_path"], (string)parameters["llm_path"]);
    }

    /// <summary>Stores helper files with full paths, as versions before this one did.</summary>
    private async Task StoreFullPathsAsync()
    {
        var path = Path.Combine(Data, "models.json");
        var json = await File.ReadAllTextAsync(path, Ct);
        var folder = Models.Replace('\\', '/');
        await File.WriteAllTextAsync(path, json.Replace("\"../models/vae.bin\"", $"\"{folder}/vae.bin\"").Replace("\"../models/words.gguf\"", $"\"{folder}/words.gguf\""), Ct);
        Assert.Contains($"\"{folder}/vae.bin\"", await File.ReadAllTextAsync(path, Ct));
    }

    /// <summary>Downloaded to one folder, then the user chose another one, and only then the part is removed.</summary>
    [Fact]
    public async Task AnotherFolderSince_ThePartIsStillRemovedWhole()
    {
        var first = Directory.CreateDirectory(_files.PathOf("first")).FullName;
        var second = Directory.CreateDirectory(_files.PathOf("second")).FullName;
        await ModelsFolder.ChooseAsync(Data, first, Ct);
        var library = await InstallAsync();
        Assert.Equal((Path.Combine(first, "vae.bin"), Path.Combine(first, "words.gguf")), await OpenAsync(library));
        Assert.False(Directory.Exists(Models));

        await ModelsFolder.ChooseAsync(Data, second, Ct);
        library = await LoadAsync();
        Assert.True(StarterSetup.IsInstalled(_part, _catalog, library, new PartInstaller(_app)));
        var plan = PartRemoval.Plan(_part, _catalog, library, await DownloadedFiles.LoadAsync(Data, Ct), second, _ => true);
        Assert.Equal(["art.gguf", "vae.bin", "words.gguf", "notes.json"], Names(plan.Deleted));

        await plan.ApplyAsync(_catalog, library, await DownloadedFiles.LoadAsync(Data, Ct), Ct);
        Assert.Empty(Directory.GetFiles(first));
        Assert.Empty(library.Entries);
    }

    [Fact]
    public async Task AFolderThatIsGone_IsNeitherMadeAgainNorDownloadedTo()
    {
        var drive = Directory.CreateDirectory(_files.PathOf("drive")).FullName;
        await ModelsFolder.ChooseAsync(Data, drive, Ct);
        Directory.Delete(drive);

        var error = await Assert.ThrowsAsync<IOException>(InstallAsync);

        Assert.Contains($"{drive}, cannot be found", error.Message);
        Assert.False(Directory.Exists(drive) || Directory.Exists(Models) || File.Exists(Path.Combine(Data, "models.json")));
    }

    [Fact]
    public async Task MovedApp_StillDraws()
    {
        var library = await InstallAsync();
        Assert.Equal((PathOf("vae.bin"), PathOf("words.gguf")), await OpenAsync(library));
        var stored = await File.ReadAllTextAsync(Path.Combine(Data, "models.json"), Ct);
        Assert.Contains("\"vae\": \"../models/vae.bin\"", stored);
        Assert.DoesNotContain(Path.GetFileName(_files.Folder), stored);

        MoveApp();
        library = await LoadAsync();
        Assert.Equal((PathOf("vae.bin"), PathOf("words.gguf")), await OpenAsync(library));

        // The app still knows what it has downloaded itself.
        Assert.Equal(["art.gguf", "vae.bin", "words.gguf", "notes.json"], Names((await PlanAsync(library)).Deleted));
    }

    [Fact]
    public async Task MovedApp_WithPathsOfAnEarlierVersion_FindsTheFilesNextToTheModel()
    {
        await InstallAsync();
        await StoreFullPathsAsync();
        Assert.Equal(["vae.bin", "words.gguf"], new[] { (await OpenAsync(await LoadAsync())).Vae, (await OpenAsync(await LoadAsync())).Words }.Select(Path.GetFileName));

        MoveApp();
        var library = await LoadAsync();
        Assert.Equal((PathOf("vae.bin"), PathOf("words.gguf")), await OpenAsync(library));

        // The next change stores them the new way.
        await library.UpdateAsync(library.Find("art")! with { Image = new ImageSettings { Steps = 5 } }, Ct);
        Assert.Contains("\"llm\": \"../models/words.gguf\"", await File.ReadAllTextAsync(Path.Combine(Data, "models.json"), Ct));
    }

    [Fact]
    public async Task OtherSettings_AreStoredAsTheyWere()
    {
        var library = await InstallAsync();
        var outside = _files.Write("outside.bin", [1]).Replace('\\', '/');
        var inData = Path.Combine(Data, "own.bin");
        var entry = library.Find("art")!;
        var settings = new Dictionary<string, JsonElement>(entry.Settings.EngineSettings!)
        {
            ["vae"] = JsonSerializer.SerializeToElement(outside),
            ["clipL"] = JsonSerializer.SerializeToElement(inData),
            ["t5xxl"] = JsonSerializer.SerializeToElement("Q:/gone/away.bin"),
            ["mode"] = JsonSerializer.SerializeToElement("vae.bin"),
            ["edits"] = JsonSerializer.SerializeToElement(true),
        };
        await library.UpdateAsync(entry with { Settings = entry.Settings with { EngineSettings = settings } }, Ct);

        var stored = await File.ReadAllTextAsync(Path.Combine(Data, "models.json"), Ct);
        Assert.All(new[] { $"\"vae\": \"{outside}\"", "\"clipL\": \"./own.bin\"", "\"t5xxl\": \"Q:/gone/away.bin\"", "\"mode\": \"vae.bin\"", "\"edits\": true" }, s => Assert.Contains(s, stored));
        var loaded = (await LoadAsync()).Find("art")!.Settings.EngineSettings!;
        Assert.Equal([outside, inData, "Q:/gone/away.bin", "vae.bin"], new[] { "vae", "clipL", "t5xxl", "mode" }.Select(s => loaded[s].GetString()));
    }

    [Fact]
    public async Task Removal_DeletesWhatWasDownloaded_AndNothingElse()
    {
        var library = await InstallAsync();
        await File.WriteAllTextAsync(PathOf("mine.txt"), "mine", Ct);
        var plan = await PlanAsync(library);
        Assert.Equal((1, 0, 0), (plan.Models.Count, plan.Shared.Count, plan.Unlisted.Count));
        Assert.Equal(5, Left().Count());

        await RemoveAsync(library);

        Assert.Equal(["mine.txt"], Left());
        Assert.Empty((await LoadAsync()).Entries);

        // Whatever gets one of the names now is the user's.
        await File.WriteAllBytesAsync(PathOf("vae.bin"), new byte[100], Ct);
        Assert.False((await DownloadedFiles.LoadAsync(Data, Ct)).Contains(PathOf("vae.bin")));
    }

    [Fact]
    public async Task HelperFileOfAnotherModel_Stays()
    {
        var library = await InstallAsync();

        // One file is a chat model of its own, and another image model names the other one.
        File.Delete(PathOf("words.gguf"));
        File.Copy(_files.WriteChatModel("chat.gguf"), PathOf("words.gguf"));
        await library.AddAsync(PathOf("words.gguf"), ct: Ct);
        var other = await library.AddAsync(_files.PathOf("art.gguf"), ct: Ct);
        await library.UpdateAsync(other with
        {
            Settings = other.Settings with { EngineSettings = new() { ["vae"] = JsonSerializer.SerializeToElement(PathOf("vae.bin").ToUpperInvariant().Replace('\\', '/')) } },
        }, Ct);

        var plan = await PlanAsync(library);
        Assert.Equal(["art.gguf", "notes.json"], Names(plan.Deleted));
        Assert.Equal(["vae.bin", "words.gguf"], Names(plan.Shared));

        await RemoveAsync(library);

        Assert.Equal(["vae.bin", "words.gguf"], Left());
        Assert.Equal(["art-2", "words"], library.Entries.Select(e => e.Id).Order());
    }

    /// <summary>A companion that no setting names is found by its place, so it is in use as long as its model is.</summary>
    [Fact]
    public async Task HelperFileFoundByItsPlace_StaysWithItsOtherModel()
    {
        var library = await InstallAsync();
        var twin = _catalog.Models[0] with { Id = "twin", Url = new Uri("https://example.test/twin.gguf"), Companions = [_catalog.Models[0].Companions[2]] };
        File.Copy(PathOf("art.gguf"), PathOf("twin.gguf"));
        await library.AddAsync(PathOf("twin.gguf"), ct: Ct);

        var plan = PartRemoval.Plan(_part, _catalog with { Models = [.. _catalog.Models, twin] }, library, await DownloadedFiles.LoadAsync(Data, Ct), Models, _ => true);

        Assert.Equal(["notes.json"], Names(plan.Shared));
        Assert.Equal(["art.gguf", "vae.bin", "words.gguf"], Names(plan.Deleted));
    }

    [Fact]
    public async Task ModelSomeoneNeedsByNow_KeepsItsFiles_AlsoAfterTheQuestion()
    {
        var library = await InstallAsync();
        var plan = await PlanAsync(library);

        // While the question is open, another screen adds a model that uses one of the files.
        var elsewhere = await LoadAsync();
        var other = await elsewhere.AddAsync(_files.PathOf("art.gguf"), ct: Ct);
        await elsewhere.UpdateAsync(other with { Settings = other.Settings with { EngineSettings = new() { ["vae"] = JsonSerializer.SerializeToElement(PathOf("vae.bin")) } } }, Ct);
        await plan.ApplyAsync(_catalog, library, await DownloadedFiles.LoadAsync(Data, Ct), Ct);

        Assert.Equal(["vae.bin"], Left());
    }

    [Fact]
    public async Task ModelOfTheUsersProfile_StaysWithEverythingItNeeds()
    {
        var plan = await PlanAsync(await InstallAsync(), isFree: false);
        Assert.Equal((0, 0, 0, 0), (plan.Models.Count, plan.Deleted.Count, plan.Shared.Count, plan.Unlisted.Count));
    }

    /// <summary>Copied there by the user, downloaded before there was a list, or replaced since: nobody can tell, so all of them stay.</summary>
    [Fact]
    public async Task FilesThatAreNotOnTheList_Stay()
    {
        Directory.CreateDirectory(Models);
        await File.WriteAllBytesAsync(PathOf("vae.bin"), [.. Enumerable.Repeat((byte)100, 100)], Ct);
        var library = await InstallAsync();
        await File.WriteAllBytesAsync(PathOf("notes.json"), new byte[301], Ct);

        var plan = await PlanAsync(library);
        Assert.Equal(["art.gguf", "words.gguf"], Names(plan.Deleted));
        Assert.Equal(["vae.bin", "notes.json"], Names(plan.Unlisted));

        File.Delete(Path.Combine(Data, "downloaded.json"));
        await RemoveAsync(library);
        Assert.Equal(["art.gguf", "notes.json", "vae.bin", "words.gguf"], Left());
        Assert.Empty(library.Entries);
    }

    [Fact]
    public async Task DamagedList_IsReportedBeforeAnythingIsDownloaded()
    {
        Directory.CreateDirectory(Data);
        await File.WriteAllTextAsync(Path.Combine(Data, "downloaded.json"), "{ not json", Ct);

        Assert.Contains("downloaded.json", (await Assert.ThrowsAsync<InvalidDataException>(InstallAsync)).Message);
        Assert.False(Directory.Exists(Models));
    }
}
