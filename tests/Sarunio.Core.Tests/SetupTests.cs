using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Sarunio.Core.Characters;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;

namespace Sarunio.Core.Tests;

public sealed class SetupTests : IDisposable
{
    private static readonly byte[] Content = [.. Enumerable.Range(0, 100_000).Select(i => (byte)(i * 7))];

    private readonly TestModelFiles _files = new();
    private readonly FakeServer _server = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StarterModel Model => new()
    {
        Id = "m",
        Role = ModelRole.Chat,
        Name = "Model",
        Url = new Uri("https://example.test/files/model.gguf"),
        SizeBytes = Content.Length,
        Sha256 = Convert.ToHexString(SHA256.HashData(Content)),
    };

    private string Target => _files.PathOf("model.gguf");

    public void Dispose() => _files.Dispose();

    private async Task<string> DownloadAsync(StarterModel? model = null, IProgress<long>? progress = null, CancellationToken? ct = null)
    {
        using var downloader = new ModelDownloader(_server, TimeSpan.FromMilliseconds(300), partBytes: 10_000);
        return await downloader.DownloadAsync(model ?? Model, _files.Folder, progress, ct ?? Ct);
    }

    [Fact]
    public async Task Download_GoesOnAfterConnectionsBreak()
    {
        _server.Broken = [3_000, 0, 6_000, 0, 0, 9_999];
        var reports = new List<long>();

        Assert.Equal(Target, await DownloadAsync(progress: new Relay(reports.Add)));

        Assert.Equal(Content, await File.ReadAllBytesAsync(Target, Ct));
        Assert.Equal(reports.Order(), reports);
        Assert.Equal(Content.Length, reports[^1]);
        Assert.Single(Directory.GetFiles(_files.Folder));

        // It is there now, so nothing is asked for again.
        var asked = _server.AskedFrom.Count;
        await DownloadAsync();
        Assert.Equal(asked, _server.AskedFrom.Count);
    }

    [Fact]
    public async Task SlowConnection_IsReplaced()
    {
        _server.SlowConnections = 1;
        var started = DateTime.UtcNow;
        await DownloadAsync();
        Assert.Equal(Content, await File.ReadAllBytesAsync(Target, Ct));

        // On its own, the slow one would take 100 times 20 ms for its part.
        Assert.InRange((DateTime.UtcNow - started).TotalSeconds, 0, 1.5);
    }

    [Fact]
    public async Task Stopped_KeepsWhatIsThere_AndGoesOnLater()
    {
        using var stop = new CancellationTokenSource();
        _server.StallsFrom = 60_000;
        var running = DownloadAsync(progress: new Relay(done =>
        {
            if (done == 60_000)
            {
                stop.CancelAfter(50);
            }
        }), ct: stop.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.False(File.Exists(Target));

        _server.StallsFrom = null;
        _server.AskedFrom.Clear();
        await DownloadAsync();
        Assert.Equal(Content, await File.ReadAllBytesAsync(Target, Ct));
        Assert.Equal([60_000, 70_000, 80_000, 90_000], _server.AskedFrom.Order());
    }

    [Fact]
    public async Task LeftoversOfStoppedDownloads_AreMeasured_Deleted_AndNeverMisleading()
    {
        // Notes that say "complete" about a file that is gone.
        await File.WriteAllBytesAsync(Target + ".part.done", Enumerable.Repeat((byte)1, 10).ToArray(), Ct);
        using (var stop = new CancellationTokenSource())
        {
            _server.StallsFrom = 60_000;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DownloadAsync(progress: new Relay(done =>
            {
                if (done == 60_000)
                {
                    stop.CancelAfter(50);
                }
            }), ct: stop.Token));
        }

        _server.StallsFrom = null;
        await DownloadAsync();
        Assert.Equal(Content, await File.ReadAllBytesAsync(Target, Ct));

        // Two models need the same companion, which counts once. A browser uses the same ending for its own downloads.
        var companion = Model with { Url = new Uri("https://example.test/files/shared.bin") };
        RemoteFile[] known = [Model, companion, Model with { Url = new Uri("https://example.test/files/Shared.bin") }];
        await File.WriteAllBytesAsync(_files.PathOf("shared.bin.part"), new byte[1000], Ct);
        await File.WriteAllBytesAsync(_files.PathOf("shared.bin.part.done"), [1], Ct);
        var (foreign, notes) = (_files.Write("holiday.mp4.part", new byte[500]), _files.Write("holiday.mp4.part.done", [1]));
        Assert.Equal(1000, ModelDownloader.MeasureUnfinished(_files.Folder, known));
        ModelDownloader.DeleteUnfinished(_files.Folder, known);
        Assert.Equal([foreign, notes, Target], Directory.GetFiles(_files.Folder).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(0, ModelDownloader.MeasureUnfinished(_files.PathOf("missing"), known));
        ModelDownloader.DeleteUnfinished(_files.PathOf("missing"), known);
    }

    [Fact]
    public async Task Problems_AreExplained_AndNeverLeaveAWrongFile()
    {
        _server.StallsFrom = 0;
        Assert.Contains("internet connection", (await Assert.ThrowsAnyAsync<IOException>(() => DownloadAsync())).Message);

        _server.StallsFrom = null;
        _server.Status = HttpStatusCode.NotFound;
        Assert.Contains("404", (await Assert.ThrowsAnyAsync<IOException>(() => DownloadAsync())).Message);

        _server.Status = null;
        Assert.Contains("damaged", (await Assert.ThrowsAnyAsync<IOException>(() => DownloadAsync(Model with { Sha256 = new string('0', 64) }))).Message);
        Assert.Contains("another size", (await Assert.ThrowsAnyAsync<IOException>(() => DownloadAsync(Model with { SizeBytes = 100 }))).Message);
        Assert.Contains("free space", (await Assert.ThrowsAnyAsync<IOException>(() => DownloadAsync(Model with { SizeBytes = long.MaxValue / 2 }))).Message);
        Assert.False(File.Exists(Target));

        // Someone else's file with the same name is left alone.
        await File.WriteAllTextAsync(Target, "mine", Ct);
        Assert.Contains("another file", (await Assert.ThrowsAsync<IOException>(() => DownloadAsync())).Message);
        Assert.Equal("mine", await File.ReadAllTextAsync(Target, Ct));
    }

    [Theory]
    [InlineData(24, "best")]
    [InlineData(8.5, "quality")]
    [InlineData(6.2, "balanced")]
    [InlineData(4.5, "light")]
    [InlineData(0, "small")]
    public async Task ShippedCatalog_HasASetForEveryPc(double freeGb, string expected)
    {
        var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, Ct);

        Assert.Equal(expected, catalog.Recommend(new MemoryBudget((long)(freeGb * (1L << 30)), 1L << 34)).Id);
        Assert.All(catalog.Sets, set =>
        {
            var models = catalog.ModelsOf(set);
            Assert.Equal(StarterSetup.NeededRoles, models.Select(m => m.Role));

            // At least half a GB on top of the files for the conversation and the working space.
            Assert.True(set.MinGpuGb == 0 || set.MinGpuGb * (1L << 30) > models.Where(m => m.Role != ModelRole.Tts).Sum(m => m.SizeBytes) + (1L << 29), set.Id);
        });
        Assert.All(catalog.Models, m => Assert.Equal((64, true), (m.Sha256.Length, m.Url.Scheme == "https" && m.License.Length > 0)));
    }

    /// <summary>Setup never chooses one of them, and the user is told when nobody has used it here yet.</summary>
    [Fact]
    public async Task ShippedCatalog_OffersModelsOutsideTheSets()
    {
        var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, Ct);
        var budget = new MemoryBudget(8L << 30, 32L << 30);

        Assert.Equal(["Conversation", "Uncensored conversation, only for adults", "Understanding what you say", "Voices for several languages", "Voices for one language"], catalog.Groups.Select(g => g.Title));
        Assert.Equal([false, false, false, true, true], catalog.Groups.Select(g => g.IsVoices));
        Assert.Equal([false, true, false, false, false], catalog.Groups.Select(g => g.IsUncensored));
        Assert.All(catalog.Groups, g => Assert.All(g.Models, m => Assert.Equal((g.IsUncensored, false), (m.IsUncensored, m.IsUncensored && (m.Role != ModelRole.Chat || catalog.IsSuggested(m))))));
        var offered = catalog.Groups.SelectMany(g => g.Models).ToList();
        Assert.Equal(catalog.Models.Where(m => StarterSetup.NeededRoles.Contains(m.Role)).Select(m => m.Id).Order(), offered.Select(m => m.Id).Order());
        Assert.All(catalog.Groups.SkipLast(1), g => Assert.Equal(g.Models.OrderBy(m => m.SizeBytes), g.Models));
        var languages = catalog.Groups[^1].Models.Select(m => Speech.Languages.NameOf(m.Languages[0])).ToList();
        Assert.True(languages.Count > 15 && languages.SequenceEqual(languages.Order(StringComparer.Ordinal)));
        Assert.All(offered, m =>
        {
            var entry = new ModelEntry { Id = "x", Role = m.Role, Backend = "b", Source = new ModelSource { Kind = ModelSourceKind.File, Path = $@"C:\models\{m.FileName}" } };
            Assert.Equal((m, catalog.IsSuggested(m) ? m : null), (catalog.Find(entry), catalog.FindSuggested(entry)));
            var part = StarterSetup.AsPart(m, catalog, budget, "de");
            Assert.Equal((m.IsUntried, true), (part.Why.EndsWith(" Not tried with Sarunio yet.", StringComparison.Ordinal), part.IsOnlyModels));
            Assert.Equal([m], catalog.ModelsOf(part));
            Assert.True(m.Languages.Distinct().Count() == m.Languages.Count && m.Languages.All(l => Speech.Languages.All.Any(k => k.Code == l)), m.Id);
            Assert.True(m.Plain.Length > 0 && !m.Plain.EndsWith('.') && m.Page is not null, m.Id);
            if (!catalog.IsSuggested(m))
            {
                Assert.Matches("/resolve/[0-9a-f]{40}/", m.Url.AbsolutePath);
            }
        });
        Assert.True(offered.Count(m => m.Role == ModelRole.Chat && !catalog.IsSuggested(m)) >= 5 && offered.Any(m => m.HasExperts));
        Assert.True(offered.Count(m => m.Role == ModelRole.Stt && !catalog.IsSuggested(m)) >= 5);

        // Settings leaves these to the list of voices, for those who choose models. A single voice of that list is no part.
        Assert.Equal(["piper", "moods"], catalog.Parts.Where(catalog.IsForVoices).Select(p => p.Id));
        Assert.All(offered, m => Assert.False(catalog.IsForVoices(StarterSetup.AsPart(m, catalog, budget, null))));

        // Nothing in a set needs a part, because Setup would not bring it for those who choose a set.
        Assert.Empty(catalog.EnginesOf(catalog.Sets.SelectMany(catalog.ModelsOf)));
    }

    [Theory]
    [InlineData(ModelRole.Tts, 2.6, "lv", "Speaks 2 languages, but not Latvian. Takes about 2.6 GB of graphics memory")]
    [InlineData(ModelRole.Tts, 0, "de", "Speaks 2 languages, German too. Runs on the processor")]
    [InlineData(ModelRole.Stt, 9, null, "Understands 2 languages. Too large for the graphics card of this PC.")]
    public void Voices_SayWhatTheySpeak_AndWhatTheyTake(ModelRole role, double gpuGb, string? language, string expected)
    {
        var part = StarterSetup.AsPart(Model with { Role = role, GpuGb = gpuGb, Languages = ["en", "de"], Engine = "engine" },
            new StarterCatalog { Parts = [new AppPart { Id = "engine", Name = "Engine", What = "", Why = "", Needs = PartNeed.Vulkan, Archives = [null!] }] }, new MemoryBudget(8L << 30, 0), language);
        Assert.StartsWith(expected, part.Why);
        Assert.Equal(PartNeed.Vulkan, part.Needs);
    }

    [Theory]
    [InlineData(6, 9.5, 31, false, "Fits on your graphics card.")]
    [InlineData(16, 9.5, 31, true, "somewhat slower")]
    [InlineData(16, 9.5, 31, false, "much slower")]
    [InlineData(16, 9.5, 9, true, "Probably too large")]
    [InlineData(3, 0, 15, false, "without a graphics card")]
    [InlineData(3, 1, 15, false, "without a graphics card")]
    public void ChatModel_SaysHowItWouldRun_BeforeTheDownload(double sizeGb, double gpuGb, double ramGb, bool hasExperts, string expected)
    {
        static long Bytes(double gb) => (long)(gb * (1L << 30));
        Assert.Contains(expected, StarterSetup.DescribeFit(Model with { SizeBytes = Bytes(sizeGb), HasExperts = hasExperts }, new MemoryBudget(Bytes(gpuGb), Bytes(ramGb))));
    }

    [Fact]
    public async Task FreshStart_GetsModelsProfileAndCharacters()
    {
        var chat = await File.ReadAllBytesAsync(_files.WriteChatModel("source.gguf"), Ct);
        _server.Content = chat;
        var data = _files.PathOf("app/data");
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(data, backends, Ct);
        Assert.Equal(StarterSetup.NeededRoles, StarterSetup.FindMissingRoles(library));

        using var downloader = new ModelDownloader(_server);
        var reports = new List<SetupProgress>();
        var model = Model with { SizeBytes = chat.Length, Sha256 = Convert.ToHexString(SHA256.HashData(chat)) };
        await StarterSetup.InstallAsync([model], [], library, new PartInstaller(_files.PathOf("app")), downloader, ModelsFolder.DefaultFor(data), new Relay<SetupProgress>(reports.Add), Ct);
        Assert.Equal([ModelRole.Stt, ModelRole.Tts], StarterSetup.FindMissingRoles(library));
        Assert.Equal((chat.Length, chat.Length), (reports[^1].DoneBytes, reports[^1].TotalBytes));

        var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, Ct);
        var keeper = new SetupKeeper(data, ModelsFolder.DefaultFor(data), catalog, new PartInstaller(_files.PathOf("app")), new HardwareInfo("CPU", 8, 16UL << 30, 8UL << 30, []), null);
        await keeper.RememberAsync(new SetupAnswers("en"), true, library, Ct);
        Assert.Equal("model", Assert.Single(Assert.Single((await Profiles.LoadAsync(data, Ct)).All).Models).Id);

        await StarterSetup.AddCharactersAsync(AppFolders.Starter, data, Ct);
        var store = new CharacterStore(data);
        Assert.NotEmpty(store.ListIds());

        // The whole folder can be moved, because the library does not store where it was.
        Assert.Contains("\"../models/model.gguf\"", await File.ReadAllTextAsync(Path.Combine(data, "models.json"), Ct));
        Directory.Move(_files.PathOf("app"), _files.PathOf("moved"));
        library = await ModelLibrary.LoadAsync(_files.PathOf("moved/data"), backends, Ct);
        Assert.Equal(Path.GetFullPath(_files.PathOf("moved/models/model.gguf")), library.Entries[0].Source.Path);
        Assert.Equal([ModelRole.Stt, ModelRole.Tts], StarterSetup.FindMissingRoles(library));
    }

    /// <summary>The user copied models from another copy of the app into the folder.</summary>
    [Fact]
    public async Task FilesThatAreThere_AreAddedWithoutTheServer()
    {
        var chat = await File.ReadAllBytesAsync(_files.WriteChatModel("source.gguf"), Ct);
        var extra = new RemoteFile { Name = "Extra", Url = new Uri("https://example.test/files/extra.bin"), SizeBytes = Content.Length, Sha256 = Model.Sha256 };
        var model = Model with { SizeBytes = chat.Length, Sha256 = Convert.ToHexString(SHA256.HashData(chat)), Companions = [extra] };
        var folder = Directory.CreateDirectory(_files.PathOf("app/models")).FullName;
        Assert.Empty(StarterSetup.FindFiles([model], folder));
        Assert.Equal(chat.Length + Content.Length, StarterSetup.SizeOf([model], []));

        await File.WriteAllBytesAsync(Path.Combine(folder, "model.gguf"), chat, Ct);
        Assert.Equal(Content.Length, StarterSetup.SizeOf([model], [], StarterSetup.FindFiles([model], folder)));
        await File.WriteAllBytesAsync(Path.Combine(folder, "EXTRA.bin"), Content, Ct);
        Assert.Equal(0, StarterSetup.SizeOf([model], [], StarterSetup.FindFiles([model], folder)));

        var library = await ModelLibrary.LoadAsync(_files.PathOf("app/data"), BackendRegistry.Discover(AppContext.BaseDirectory), Ct);
        using var downloader = new ModelDownloader(_server);
        await StarterSetup.InstallAsync([model], [], library, new PartInstaller(_files.PathOf("app")), downloader, new ModelsFolder(folder, false), null, Ct);

        Assert.Single(library.Entries);
        Assert.Empty(_server.AskedFrom);

        // They are the user's, so the app may not delete them later.
        var downloaded = await DownloadedFiles.LoadAsync(_files.PathOf("app/data"), Ct);
        Assert.False(downloaded.Contains(Path.Combine(folder, "model.gguf")) || downloaded.Contains(Path.Combine(folder, "extra.bin")));
    }

    /// <summary>Two makers of the same model often use the same name. That must not come out after hours of downloading.</summary>
    [Fact]
    public async Task AnotherFileWithTheSameName_IsNoticedBeforeAnythingIsDownloaded()
    {
        var second = Model with { Id = "n", Url = new Uri("https://example.test/files/other.gguf") };
        await File.WriteAllTextAsync(_files.PathOf("other.gguf"), "mine", Ct);
        var library = await ModelLibrary.LoadAsync(_files.PathOf("data"), BackendRegistry.Discover(AppContext.BaseDirectory), Ct);
        using var downloader = new ModelDownloader(_server);

        var error = await Assert.ThrowsAsync<IOException>(() =>
            StarterSetup.InstallAsync([Model, second], [], library, new PartInstaller(_files.Folder), downloader, new ModelsFolder(_files.Folder, true), null, Ct));

        Assert.Contains("another file called other.gguf", error.Message);
        Assert.Empty(_server.AskedFrom);
        Assert.Equal("mine", await File.ReadAllTextAsync(_files.PathOf("other.gguf"), Ct));
    }

    private sealed class Relay(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    private sealed class Relay<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    /// <summary>Answers requests for parts of a file, in the ways real servers do.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        private readonly ConcurrentQueue<int> _broken = [];
        private int _slow;

        public byte[] Content { get; set; } = SetupTests.Content;

        /// <summary>How many bytes each of the first answers delivers before the connection breaks.</summary>
        public int[] Broken
        {
            set => Array.ForEach(value, _broken.Enqueue);
        }

        /// <summary>How many of the first connections deliver only 100 bytes at a time.</summary>
        public int SlowConnections
        {
            set => _slow = value;
        }

        /// <summary>Nothing from this position on ever arrives.</summary>
        public int? StallsFrom { get; set; }

        public HttpStatusCode? Status { get; set; }

        public ConcurrentBag<long> AskedFrom { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var range = request.Headers.Range!.Ranges.Single();
            var (start, end) = ((int)range.From!, (int)Math.Min(range.To!.Value + 1, Content.Length));
            AskedFrom.Add(start);
            if (Status is { } status)
            {
                return Task.FromResult(new HttpResponseMessage(status));
            }

            int? breaks = _broken.TryDequeue(out var count) ? count : null;
            var connection = new Connection(Content[start..(breaks is { } b ? Math.Min(start + b, end) : end)])
            {
                Breaks = breaks is not null,
                Stalls = start >= StallsFrom,
                IsSlow = Interlocked.Decrement(ref _slow) >= 0,
            };
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new StreamContent(connection) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end - 1, Content.Length);
            return Task.FromResult(response);
        }

        private sealed class Connection(byte[] content) : MemoryStream(content)
        {
            public bool Breaks { get; init; }

            public bool Stalls { get; init; }

            public bool IsSlow { get; init; }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                if (Stalls)
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }

                if (Position == Length && Breaks)
                {
                    throw new IOException("reset");
                }

                await Task.Delay(IsSlow ? 20 : 1, ct);
                return await base.ReadAsync(IsSlow ? buffer[..Math.Min(100, buffer.Length)] : buffer, ct);
            }
        }
    }
}
