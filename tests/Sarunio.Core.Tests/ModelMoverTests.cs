using System.Diagnostics;
using System.Text.Json;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using Sarunio.Core.Setup;

namespace Sarunio.Core.Tests;

/// <summary>Moves models of every kind: one file, helper files named by settings, and a voice whose files are found by their place.</summary>
public sealed class ModelMoverTests : IDisposable
{
    private static readonly BackendRegistry Backends = FindBackends();

    /// <summary>Everything in the app's own folder for models, seen from it.</summary>
    private static readonly string[] All =
    [
        "art.gguf", "chat.gguf", "notes.json", "singer/LICENSE", "singer/onnx/letters.json", "singer/onnx/singer.onnx", "singer/onnx/sound.onnx", "singer/voices/F1.json", "vae.bin", "words.gguf",
    ];

    private readonly TestModelFiles _files = new();
    private readonly StarterCatalog _catalog = new()
    {
        Models = [new StarterModel { Id = "art", Role = ModelRole.Image, Url = new Uri("https://example.test/art.gguf"), SizeBytes = 1, Sha256 = "", Companions = [Remote("vae.bin", "vae"), Remote("words.gguf", "llm"), Remote("notes.json", "")] }],
        Parts = [new AppPart { Id = "draw", Name = "Draw", What = "A.", Why = "B.", Models = ["art"] }],
    };

    private string _app;

    public ModelMoverTests() => _app = _files.PathOf("app");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Data => Path.Combine(_app, "data");

    private string Models => Path.Combine(_app, "models");

    private string JournalPath => Path.Combine(Data, "moving.json");

    public void Dispose() => _files.Dispose();

    private static BackendRegistry FindBackends()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        backends.Register(new SingerBackend());
        return backends;
    }

    private static RemoteFile Remote(string name, string setting) => new() { Url = new Uri($"https://example.test/{name}"), SizeBytes = 1, Sha256 = "", Setting = setting };

    private Task<ModelLibrary> LoadAsync() => ModelLibrary.LoadAsync(Data, Backends, Ct);

    private async Task<ModelMover> MoverAsync(bool usesLinks = true) => new(await LoadAsync(), _catalog) { UsesLinks = usesLinks };

    private async Task<ModelsFolder> ChooseAsync(string name) => await ModelsFolder.ChooseAsync(Data, Directory.CreateDirectory(Path.Combine(_app, name)).FullName, Ct);

    private static List<string> Names(string folder) => !Directory.Exists(folder) ? []
        : [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    /// <summary>The models above, of which the app has downloaded only those of the image model, and one the user keeps elsewhere.</summary>
    private async Task SetUpAsync()
    {
        Directory.CreateDirectory(Path.Combine(Models, "singer", "onnx"));
        Directory.CreateDirectory(Path.Combine(Models, "singer", "voices"));
        _files.WriteChatModel("app/models/chat.gguf");
        _files.WriteGguf("app/models/art.gguf", new Dictionary<string, object>(),
            ("double_blocks.0.img_attn.qkv.weight", [4], 16), ("double_stream_modulation_img.lin.weight", [4], 16), ("single_blocks.0.linear1.weight", [4], 16));
        _files.WriteOnnx("app/models/singer/onnx/singer.onnx", "song");
        foreach (var name in All.Where(n => !File.Exists(Path.Combine(Models, n))))
        {
            // More than one block, so a copy can be stopped in the middle.
            await File.WriteAllBytesAsync(Path.Combine(Models, name), [.. Enumerable.Range(0, name == "vae.bin" ? 5 << 19 : 100 + name.Length).Select(i => (byte)(i * name.Length))], Ct);
        }

        var library = await LoadAsync();
        await library.AddAsync(Path.Combine(Models, "chat.gguf"), ct: Ct);
        await library.AddAsync(Path.Combine(Models, "singer", "onnx", "singer.onnx"), ct: Ct);
        await library.AddAsync(_files.WriteWhisper("own.bin"), ct: Ct);
        var art = await library.AddAsync(Path.Combine(Models, "art.gguf"), ct: Ct);
        await library.UpdateAsync(art with { Settings = art.Settings with { EngineSettings = Settings(("vae", "vae.bin"), ("llm", "words.gguf")) } }, Ct);
        var downloaded = await DownloadedFiles.LoadAsync(Data, Ct);
        foreach (var name in new[] { "art.gguf", "vae.bin", "words.gguf", "notes.json" })
        {
            await downloaded.AddAsync(Path.Combine(Models, name), Ct);
        }
    }

    private Dictionary<string, JsonElement> Settings(params (string Key, string Name)[] files) =>
        files.ToDictionary(f => f.Key, f => JsonSerializer.SerializeToElement(Path.Combine(Models, f.Name).Replace('\\', '/')));

    /// <summary>Every model has all of its files, each is there once, and nothing half-done is left.</summary>
    private async Task AssertWholeAsync(params string[] folders)
    {
        var library = await LoadAsync();
        Assert.Equal(["chat", "singer", "own", "art"], library.Entries.Select(e => e.Id));
        foreach (var entry in library.Entries)
        {
            Assert.True(library.IsUsable(entry) || entry.Role == ModelRole.Image, entry.Id);
            Assert.All(entry.ListFiles(), f => Assert.True(File.Exists(f), f));
            await ModelFileInspector.InspectAsync(entry.Source.Path!, Ct);
        }

        var singer = library.Find("singer")!;
        Assert.True(Backends.TryGet(singer.Role, singer.Backend, out var engine) && engine.CanLoad(await ModelFileInspector.InspectAsync(singer.Source.Path!, Ct)));
        Assert.Equal(4, library.ListFilesBeside(singer).Count());
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(library.Find("art")!.Source.Path)!, "notes.json")));
        Assert.Equal(All, folders.SelectMany(Names).Order(StringComparer.Ordinal));
        Assert.False(File.Exists(JournalPath));
        Assert.True(File.Exists(Path.Combine(_app, "..", "own.bin")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Models_GoToTheNewFolder_AndFromThereToTheNext(bool usesLinks)
    {
        await SetUpAsync();
        await File.WriteAllTextAsync(Path.Combine(Models, "mine.txt"), "mine", Ct);
        var first = await ChooseAsync("first");
        var mover = await MoverAsync(usesLinks);
        var plan = await mover.PlanAsync(first, Ct);
        Assert.Equal((3, Models), (plan.ModelCount, Assert.Single(plan.Folders)));
        Assert.Equal(All.Sum(n => new FileInfo(Path.Combine(Models, n)).Length), plan.TotalBytes);
        await AssertUntouchedAsync();

        var reports = new List<SetupProgress>();
        var result = await mover.MoveAsync(first, new Reporter(reports.Add), Ct);

        Assert.Equal((0, 0), (result.NameTaken.Count, result.InUse.Count));
        Assert.Equal(["mine.txt"], Names(Models));
        Assert.Equal(["mine.txt"], Directory.GetFileSystemEntries(Models).Select(Path.GetFileName));
        await AssertWholeAsync(first.FullPath);
        Assert.Equal(reports.Select(r => r.DoneBytes).Order(), reports.Select(r => r.DoneBytes));
        Assert.Equal((plan.TotalBytes, plan.TotalBytes, SetupPhase.Moving), (reports[^1].DoneBytes, reports[^1].TotalBytes, reports[^1].Phase));
        Assert.Contains("\"../first/vae.bin\"", await File.ReadAllTextAsync(Path.Combine(Data, "models.json"), Ct));
        Assert.Equal(0, (await mover.PlanAsync(first, Ct)).ModelCount);

        // The app knows what it has moved, also what it has not downloaded, and may still delete only the latter.
        var second = await ChooseAsync("second");
        Assert.Equal(3, (await mover.PlanAsync(second, Ct)).ModelCount);
        await mover.MoveAsync(second, null, Ct);
        await AssertWholeAsync(second.FullPath);
        Assert.False(Directory.Exists(Path.Combine(first.FullPath, "singer")));
        var library = await LoadAsync();
        var downloaded = await DownloadedFiles.LoadAsync(Data, Ct);
        Assert.Equal(["art.gguf", "notes.json", "vae.bin", "words.gguf"], Names(second.FullPath).Where(n => downloaded.Contains(Path.Combine(second.FullPath, n))));
        var third = await ChooseAsync("third");
        var removal = PartRemoval.Plan(_catalog.Parts[0], _catalog, library, downloaded, third.FullPath, _ => true);
        Assert.Equal((1, 4, 0), (removal.Models.Count, removal.Deleted.Count, removal.Unlisted.Count));

        // And back to where everything was.
        await mover.MoveAsync(await ModelsFolder.ChooseAsync(Data, null, Ct), null, Ct);
        File.Delete(Path.Combine(Models, "mine.txt"));
        await AssertWholeAsync(Models);
        await AssertUntouchedAsync();
    }

    private async Task AssertUntouchedAsync()
    {
        Assert.Equal(Path.Combine(Models, "singer", "onnx", "singer.onnx"), (await LoadAsync()).Find("singer")!.Source.Path);
        Assert.Equal(All, Names(Models).Where(n => n != "mine.txt"));
        Assert.False(File.Exists(JournalPath));
    }

    /// <summary>Stops at every moment there is a report about, each time in a fresh copy of the app, and then goes on.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StoppedAtAnyMoment_EveryModelStillWorks(bool usesLinks)
    {
        await SetUpAsync();
        var (app, stops) = (_app, 0);
        for (var isDone = false; !isDone;)
        {
            Assert.True(stops < 200);
            _app = _files.PathOf($"stop-{stops++}/app");
            CopyFolder(app, _app);
            File.Copy(_files.PathOf("own.bin"), Path.Combine(_app, "..", "own.bin"));
            var folder = await ChooseAsync("large");
            using var stop = new CancellationTokenSource();
            var left = stops;
            try
            {
                await (await MoverAsync(usesLinks)).MoveAsync(folder, new Reporter(_ =>
                {
                    if (--left == 0)
                    {
                        stop.Cancel();
                    }
                }), stop.Token);
                isDone = !stop.IsCancellationRequested;
            }
            catch (OperationCanceledException)
            {
                await AssertWholeAsync(Models, folder.FullPath);
                await (await MoverAsync(usesLinks)).MoveAsync(folder, null, Ct);
            }

            await AssertWholeAsync(folder.FullPath);
        }

        // At least once per file.
        Assert.True(stops > All.Length);
    }

    /// <summary>What is on the disk at every moment there is a report about is what a power cut would leave.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedAtAnyMoment_TheNextStartCleansUp(bool usesLinks)
    {
        await SetUpAsync();
        var folder = await ChooseAsync("large");
        var (app, cuts) = (_app, new List<string>());
        await (await MoverAsync(usesLinks)).MoveAsync(folder, new Reporter(_ =>
        {
            cuts.Add(_files.PathOf($"cut-{cuts.Count}/app"));
            CopyFolder(app, cuts[^1]);
        }), Ct);

        Assert.Contains(cuts, c => File.Exists(Path.Combine(c, "data", "moving.json")));
        Assert.Equal(!usesLinks, cuts.Any(c => Names(Path.Combine(c, "large")).Any(n => n.EndsWith(".moving", StringComparison.Ordinal))));
        foreach (var cut in cuts)
        {
            _app = cut;
            File.Copy(_files.PathOf("own.bin"), Path.Combine(cut, "..", "own.bin"));
            await (await MoverAsync()).FinishAsync(Ct);
            Assert.False(ModelMover.IsUnfinished(Data));
            await AssertWholeAsync(Models, Path.Combine(cut, "large"));

            await (await MoverAsync()).MoveAsync(await ModelsFolder.LoadAsync(Data, Ct), null, Ct);
            await AssertWholeAsync(Path.Combine(cut, "large"));
        }
    }

    [Fact]
    public async Task OldFileInUse_IsDeletedLater()
    {
        await SetUpAsync();
        var folder = await ChooseAsync("large");
        var old = Path.Combine(Models, "chat.gguf");
        using (new FileStream(old, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = await (await MoverAsync()).MoveAsync(folder, null, Ct);
            Assert.Equal([old], result.InUse);
            Assert.Equal(Path.Combine(folder.FullPath, "chat.gguf"), (await LoadAsync()).Find("chat")!.Source.Path);
            Assert.True(ModelMover.IsUnfinished(Data));
            await (await MoverAsync()).FinishAsync(Ct);
            Assert.True(File.Exists(old) && ModelMover.IsUnfinished(Data));
        }

        // The power went off right before the old file was deleted.
        File.Move(old, old + ".moved");
        await (await MoverAsync()).FinishAsync(Ct);
        await AssertWholeAsync(folder.FullPath);
        Assert.Empty(Names(Models));
    }

    [Fact]
    public async Task OldFileThatIsSomethingElseByNow_Stays()
    {
        await SetUpAsync();
        var folder = await ChooseAsync("large");
        var old = Path.Combine(Models, "chat.gguf");
        using (new FileStream(old, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await (await MoverAsync()).MoveAsync(folder, null, Ct);
        }

        await File.WriteAllTextAsync(old, "a letter", Ct);
        await (await MoverAsync()).FinishAsync(Ct);
        Assert.Equal("a letter", await File.ReadAllTextAsync(old, Ct));
        Assert.False(ModelMover.IsUnfinished(Data));
    }

    [Fact]
    public async Task OldFileThatIsAModelAgain_Stays()
    {
        await SetUpAsync();
        var folder = await ChooseAsync("large");
        var old = Path.Combine(Models, "chat.gguf");
        using (new FileStream(old, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await (await MoverAsync()).MoveAsync(folder, null, Ct);
        }

        await (await LoadAsync()).AddAsync(old, ct: Ct);
        await (await MoverAsync()).FinishAsync(Ct);
        var library = await LoadAsync();
        Assert.All(library.Entries.Where(e => e.Role == ModelRole.Chat), e => Assert.True(library.IsUsable(e), e.Source.Path));
        Assert.Equal(2, library.Entries.Count(e => e.Role == ModelRole.Chat));
        Assert.False(ModelMover.IsUnfinished(Data));
    }

    [Fact]
    public async Task NewCopyThatIsGone_KeepsTheOldFile()
    {
        await SetUpAsync();
        var folder = await ChooseAsync("large");
        var old = Path.Combine(Models, "chat.gguf");
        using (new FileStream(old, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await (await MoverAsync()).MoveAsync(folder, null, Ct);
        }

        Directory.Move(folder.FullPath, folder.FullPath + "-away");
        await (await MoverAsync()).FinishAsync(Ct);
        Assert.True(File.Exists(old) && ModelMover.IsUnfinished(Data));

        Directory.Move(folder.FullPath + "-away", folder.FullPath);
        await (await MoverAsync()).FinishAsync(Ct);
        await AssertWholeAsync(folder.FullPath);
    }

    [Fact]
    public async Task NameThatIsTaken_KeepsTheModel_AndTheSameFileIsNotCopied()
    {
        await SetUpAsync();
        var folder = await ChooseAsync("large");
        await File.WriteAllBytesAsync(Path.Combine(folder.FullPath, "chat.gguf"), new byte[new FileInfo(Path.Combine(Models, "chat.gguf")).Length], Ct);
        File.Copy(Path.Combine(Models, "vae.bin"), Path.Combine(folder.FullPath, "vae.bin"));

        var result = await (await MoverAsync()).MoveAsync(folder, null, Ct);

        Assert.Equal(["chat.gguf"], result.NameTaken);
        Assert.Equal(["chat.gguf"], Names(Models));
        var library = await LoadAsync();
        Assert.Equal(Path.Combine(Models, "chat.gguf"), library.Find("chat")!.Source.Path);
        Assert.Contains(Path.Combine(folder.FullPath, "vae.bin"), library.Find("art")!.ListFiles());

        // Somebody else has put that one there, so it is not for the app to delete.
        var downloaded = await DownloadedFiles.LoadAsync(Data, Ct);
        Assert.False(downloaded.Contains(Path.Combine(folder.FullPath, "vae.bin")));
        Assert.True(downloaded.Contains(Path.Combine(folder.FullPath, "art.gguf")));
    }

    /// <summary>One folder with two paths: every file is "there already", and deleting the old one would delete the only one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SameFolderUnderAnotherPath_LosesNothing(bool isNetwork)
    {
        await SetUpAsync();
        string other;
        if (isNetwork)
        {
            var root = Path.GetPathRoot(Models)!;
            other = Path.Combine($@"\\localhost\{root[0]}$", Path.GetRelativePath(root, Models));
            Assert.SkipUnless(Directory.Exists(other), "The administrative share cannot be reached.");
        }
        else
        {
            other = _files.PathOf("link");
            using var link = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", other, Models]) { CreateNoWindow = true })!;
            await link.WaitForExitAsync(Ct);
        }

        try
        {
            Assert.SkipUnless(PcCheck.CanWrite(other), "Nothing can be written through a link here, as in the temporary folder of a packaged app.");
            var folder = await ModelsFolder.ChooseAsync(Data, other, Ct);
            await (await MoverAsync()).MoveAsync(folder, null, Ct);
            Assert.StartsWith(folder.FullPath, (await LoadAsync()).Find("chat")!.Source.Path);
            await AssertWholeAsync(Models);

            // The app has not put them there, as far as it can tell, so they stay when it goes back.
            await (await MoverAsync()).MoveAsync(await ModelsFolder.ChooseAsync(Data, null, Ct), null, Ct);
            await AssertWholeAsync(Models);
        }
        finally
        {
            if (!isNetwork)
            {
                Directory.Delete(other);
            }
        }
    }

    [Fact]
    public async Task DriveThatIsGone_IsOneSentence_AndItsFolderIsNotMadeAgain()
    {
        await SetUpAsync();
        var folder = await ChooseAsync("large");
        var count = 0;
        var error = await Assert.ThrowsAsync<IOException>(async () => await (await MoverAsync()).MoveAsync(folder, new Reporter(_ =>
        {
            if (++count == 3)
            {
                Directory.Move(folder.FullPath, folder.FullPath + "-away");
            }
        }), Ct));
        Assert.Equal(folder.FindProblem(), error.Message);
        Assert.False(Directory.Exists(folder.FullPath));

        var before = Names(Models);
        Assert.Equal(folder.FindProblem(), (await Assert.ThrowsAsync<IOException>(async () => await (await MoverAsync()).MoveAsync(folder, null, Ct))).Message);
        Assert.Equal(before, Names(Models));

        Directory.Move(folder.FullPath + "-away", folder.FullPath);
        await (await MoverAsync()).MoveAsync(folder, null, Ct);
        await AssertWholeAsync(folder.FullPath);
    }

    [Fact]
    public async Task ChangesMeanwhile_AreKept()
    {
        await SetUpAsync();
        var folder = await ChooseAsync("large");
        var screen = await LoadAsync();
        var (chat, art) = (screen.Find("chat")!, screen.Find("art")!);
        var elsewhere = await LoadAsync();
        await (await MoverAsync(usesLinks: false)).MoveAsync(folder, new Reporter(r =>
        {
            // The user removes a model at the very moment it is moved.
            if (r.Name == "singer.onnx" && elsewhere.Find("singer") is not null)
            {
                elsewhere.RemoveAsync("singer", Ct).GetAwaiter().GetResult();
            }
        }), Ct);
        Assert.All(All.Where(n => n.StartsWith("singer", StringComparison.Ordinal)), n => Assert.True(File.Exists(Path.Combine(Models, n)), n));
        Assert.DoesNotContain(Names(folder.FullPath), n => n.StartsWith("singer", StringComparison.Ordinal));

        // A screen that was open all the time stores what it knows, which is the old place.
        await screen.UpdateAsync(chat with { Settings = chat.Settings with { ContextSize = 1234 } }, Ct);
        await screen.UpdateAsync(art, Ct);
        var library = await LoadAsync();
        Assert.Equal((Path.Combine(folder.FullPath, "chat.gguf"), 1234), (library.Find("chat")!.Source.Path, library.Find("chat")!.Settings.ContextSize));
        Assert.All(library.Find("art")!.ListFiles(), f => Assert.StartsWith(folder.FullPath, f));
    }

    [Fact]
    public async Task FilesThatSeveralModelsNeed_GoOnce_AndStayAsLongAsOneNeedsThem()
    {
        await SetUpAsync();
        var onnx = Path.Combine(Models, "singer", "onnx");
        File.Copy(Path.Combine(onnx, "singer.onnx"), Path.Combine(onnx, "twin.onnx"));
        var library = await LoadAsync();
        await library.AddAsync(Path.Combine(onnx, "twin.onnx"), ct: Ct);

        // One the user keeps elsewhere names the VAE of the app.
        var own = await library.AddAsync(_files.WriteGguf("own-art.gguf", new Dictionary<string, object>(), ("double_blocks.0.img_attn.qkv.weight", [4], 16)), ct: Ct);
        await library.UpdateAsync(own with { Settings = own.Settings with { EngineSettings = Settings(("vae", "vae.bin")), AddOns = [new ImageAddOn(Path.Combine(Models, "words.gguf"))] } }, Ct);
        var folder = await ChooseAsync("large");
        var plan = await (await MoverAsync()).PlanAsync(folder, Ct);
        Assert.Equal((5, All.Length + 1), (plan.ModelCount, plan.Steps.Sum(s => s.Files.Count)));

        await (await MoverAsync()).MoveAsync(folder, null, Ct);

        Assert.Empty(Names(Models));
        library = await LoadAsync();
        Assert.Equal(_files.PathOf("own-art.gguf"), library.Find("own-art")!.Source.Path);
        Assert.Contains(Path.Combine(folder.FullPath, "vae.bin"), library.Find("own-art")!.ListFiles());
        Assert.Equal(Path.Combine(folder.FullPath, "words.gguf"), library.Find("own-art")!.Settings.AddOns![0].Path);
        Assert.All(new[] { "singer", "twin" }, id => Assert.Equal(4, library.ListFilesBeside(library.Find(id)!).Count()));
    }

    /// <summary>Its voices are in the folder of the app itself, so in another folder for models they would be next to that.</summary>
    [Fact]
    public async Task ModelWithFilesOutsideTheFolder_Stays()
    {
        await SetUpAsync();
        foreach (var file in Directory.GetFiles(Path.Combine(Models, "singer", "onnx")))
        {
            File.Copy(file, Path.Combine(Models, "loose-" + Path.GetFileName(file)));
            File.Copy(file, Path.Combine(Models, Path.GetFileName(file)));
        }

        CopyFolder(Path.Combine(Models, "singer", "voices"), Path.Combine(_app, "voices"));
        await (await LoadAsync()).AddAsync(Path.Combine(Models, "loose-singer.onnx"), ct: Ct);
        var folder = await ChooseAsync("large");

        await (await MoverAsync()).MoveAsync(folder, null, Ct);

        Assert.Equal(Path.Combine(Models, "loose-singer.onnx"), (await LoadAsync()).Find("loose-singer")!.Source.Path);
        Assert.True(File.Exists(Path.Combine(Models, "sound.onnx")));
        Assert.DoesNotContain("loose-singer.onnx", Names(folder.FullPath));
    }

    [Fact]
    public async Task AnotherProcessThatIsMoving_IsLeftAlone()
    {
        await SetUpAsync();
        var folder = await ChooseAsync("large");
        await File.WriteAllTextAsync(JournalPath, "{}", Ct);
        using (new FileStream(Path.Combine(Data, "moving.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.StartsWith("Another Sarunio is moving", (await Assert.ThrowsAsync<IOException>(async () => await (await MoverAsync()).MoveAsync(folder, null, Ct))).Message);
            await (await MoverAsync()).FinishAsync(Ct);
            Assert.True(ModelMover.IsUnfinished(Data));
        }

        // And the other one sees this one.
        var locked = 0;
        await (await MoverAsync()).MoveAsync(folder, new Reporter(_ =>
        {
            Assert.Throws<IOException>(() => File.Open(Path.Combine(Data, "moving.lock"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            locked++;
        }), Ct);
        Assert.True(locked > 0);
        await AssertWholeAsync(folder.FullPath);
        Assert.False(File.Exists(Path.Combine(Data, "moving.lock")));
    }

    [Fact]
    public void DescriptionOfAPiperVoice_GoesWithIt()
    {
        Assert.True(Backends.TryGet(ModelRole.Tts, "piper", out var piper));
        Assert.Equal([@"C:\m\voice.onnx.json"], piper.FindCompanions(@"C:\m\voice.onnx"));
    }

    /// <summary>The settings name only its first part, and the engine finds the others beside that.</summary>
    [Fact]
    public async Task SplitTextEncoder_MovesWithAllOfItsParts()
    {
        await SetUpAsync();
        string[] parts = ["reader-00001-of-00002.safetensors", "reader-00002-of-00002.safetensors", "reader.safetensors.index.json"];
        foreach (var (name, size) in parts.Zip([300, 200, 10]))
        {
            await File.WriteAllBytesAsync(Path.Combine(Models, name), new byte[size], Ct);
        }

        var library = await LoadAsync();
        var art = library.Find("art")!;
        await library.UpdateAsync(art with { Settings = art.Settings with { EngineSettings = Settings(("llm", parts[0])) } }, Ct);

        // The memory it takes is that of all parts too.
        Assert.Equal(510, FitEstimator.ImageBytes(100, library.Find("art")!.Settings));

        var first = await ChooseAsync("first");
        await (await MoverAsync()).MoveAsync(first, null, Ct);
        Assert.All(parts, p => Assert.Equal((true, false), (File.Exists(Path.Combine(first.FullPath, p)), File.Exists(Path.Combine(Models, p)))));
        Assert.Contains(Path.Combine(first.FullPath, parts[0]), (await LoadAsync()).Find("art")!.ListFiles());
    }

    [Fact]
    public void PartsOfASplitModel_AreKnownByName()
    {
        Assert.Equal([@"C:\m\big-00002-of-00003.gguf", @"C:\m\big-00003-of-00003.gguf"], ModelFileInspector.ListOtherParts(@"C:\m\big-00001-of-00003.gguf"));
        Assert.Empty(ModelFileInspector.ListOtherParts(@"C:\m\big-00002-of-00003.gguf"));
        Assert.Empty(ModelFileInspector.ListOtherParts(@"C:\m\big.gguf"));

        // With safetensors files there is also a list that says which part holds what.
        Assert.Equal([@"C:\m\big-00002-of-00002.safetensors", @"C:\m\big.safetensors.index.json"], ModelFileInspector.ListOtherParts(@"C:\m\big-00001-of-00002.safetensors"));
        Assert.Equal(@"C:\m\big.safetensors.index.json", ModelFileInspector.FindListOfParts(@"C:\m\big-00001-of-00002.safetensors"));
        Assert.Null(ModelFileInspector.FindListOfParts(@"C:\m\big.safetensors"));
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var folder in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories).Prepend(from))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        }

        // The lock says that somebody is moving, which nobody is after a power cut.
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith("moving.lock", StringComparison.Ordinal)))
        {
            // The one that is being written is open.
            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var target = File.Create(Path.Combine(to, Path.GetRelativePath(from, file)));
            source.CopyTo(target);
        }
    }

    /// <summary>An engine whose models are a whole folder of files.</summary>
    private sealed class SingerBackend : IBackendFactory
    {
        public ModelRole Role => ModelRole.Tts;

        public string Id => "singer";

        public string DisplayName => "Singer";

        public IReadOnlyList<ModelSourceKind> SourceKinds => [ModelSourceKind.File];

        public string FileTypes => "a singer";

        public bool UsesGpu => false;

        public bool CanLoad(ModelFileInfo file) => file.OnnxInputs.Contains("song") && FindCompanions(file.Path).Count(File.Exists) >= 3;

        public IEnumerable<string> FindCompanions(string modelPath) =>
            from name in new[] { "letters.json", "sound.onnx", "../voices/F1.json", "../LICENSE" }
            select Path.Combine(Path.GetDirectoryName(modelPath)!, name);
    }

    /// <summary>Reports at once and in order.</summary>
    private sealed class Reporter(Action<SetupProgress> report) : IProgress<SetupProgress>
    {
        public void Report(SetupProgress value) => report(value);
    }
}