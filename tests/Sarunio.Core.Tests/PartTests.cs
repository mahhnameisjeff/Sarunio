using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;

namespace Sarunio.Core.Tests;

public sealed class PartTests : IDisposable
{
    private readonly TestModelFiles _files = new();
    private readonly FileServer _server = new();
    private readonly PartInstaller _installer;

    public PartTests() => _installer = new PartInstaller(_files.Folder);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Folder => _files.PathOf("tools/thing");

    public void Dispose() => _files.Dispose();

    private static byte[] Zip(params (string Name, string Text)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        }

        return stream.ToArray();
    }

    private AppPart Part(params (string Name, byte[] Content)[] archives) => new()
    {
        Id = "thing",
        Name = "Thing",
        What = "A thing.",
        Why = "Because.",
        Folder = "tools/thing",
        Proof = "thing.exe",
        Archives = [.. archives.Select(a => new PartArchive
        {
            Url = _server.Add(a.Name, a.Content),
            SizeBytes = a.Content.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(a.Content)),
            Take = ["thing.exe", "bin/*.dll"],
        })],
    };

    private async Task InstallAsync(AppPart part, List<(long, SetupPhase)>? reports = null)
    {
        using var downloader = new ModelDownloader(_server, TimeSpan.FromMilliseconds(300));
        await _installer.InstallAsync(part, downloader, new Recorder(reports ?? []), Ct);
    }

    [Fact]
    public async Task Part_IsUnpackedCompletely_AndLeavesNothingElse()
    {
        var part = Part(("one.zip", Zip(("thing.exe", "v1"), ("readme.md", "no"), ("other.exe", "no"))), ("two.zip", Zip(("bin/a.dll", "a"), ("bin/", ""), ("../../evil.dll", "no"))));
        Assert.False(_installer.IsInstalled(part));
        var reports = new List<(long Bytes, SetupPhase Phase)>();

        await InstallAsync(part, reports);

        Assert.True(_installer.IsInstalled(part));
        Assert.Equal(["a.dll", "thing.exe"], Directory.GetFiles(Folder).Select(Path.GetFileName).Where(n => n is "a.dll" or "thing.exe" or "evil.dll" or "other.exe").Order());
        Assert.Equal(["tools"], Directory.GetFileSystemEntries(_files.Folder).Select(Path.GetFileName));
        Assert.Equal(["thing"], Directory.GetDirectories(_files.PathOf("tools")).Select(Path.GetFileName));
        Assert.Equal((part.Archives.Sum(a => a.SizeBytes), SetupPhase.Unpacking), reports[^1]);
    }

    [Fact]
    public async Task HarmfulPaths_StayInTheFolder()
    {
        var part = Part(("one.zip", Zip(("thing.exe", "v1"), ("bin/../../../../evil.dll", "x"))));
        await InstallAsync(part);
        Assert.True(File.Exists(Path.Combine(Folder, "evil.dll")));
        Assert.False(File.Exists(Path.Combine(_files.Folder, "evil.dll")) || File.Exists(Path.Combine(_files.Folder, "..", "evil.dll")));
    }

    [Fact]
    public async Task FailedInstallation_KeepsTheOldOne()
    {
        await InstallAsync(Part(("one.zip", Zip(("thing.exe", "v1")))));

        // Without the expected file, with a wrong checksum, and no archive at all.
        var wrong = await Assert.ThrowsAsync<IOException>(() => InstallAsync(Part(("wrong.zip", Zip(("bin/a.dll", "a"))))));
        Assert.Contains("does not contain", wrong.Message);
        var other = Part(("other.zip", Zip(("thing.exe", "v2"))));
        await Assert.ThrowsAnyAsync<IOException>(() => InstallAsync(other with { Archives = [other.Archives[0] with { Sha256 = new string('0', 64) }] }));
        await Assert.ThrowsAsync<IOException>(() => InstallAsync(Part(("broken.zip", new byte[5000]))));

        Assert.Equal("v1", await File.ReadAllTextAsync(Path.Combine(Folder, "thing.exe"), Ct));
        Assert.Equal(["thing"], Directory.GetDirectories(_files.PathOf("tools")).Select(Path.GetFileName));
        await InstallAsync(other);
        Assert.Equal("v2", await File.ReadAllTextAsync(Path.Combine(Folder, "thing.exe"), Ct));
    }

    [Fact]
    public async Task StoppedDownloads_AreDeleted_AndOtherFilesStay()
    {
        var part = Part(("one.zip", Zip(("thing.exe", "v1"))), ("two.zip", new byte[50]), ("three.zip", new byte[50]));
        _installer.DeleteDownloads([part]);

        var folder = Directory.CreateDirectory(_files.PathOf("downloads")).FullName;
        foreach (var (name, bytes) in new[] { ("one.zip.part", 10), ("one.zip.part.done", 1), ("two.zip", 50), ("three.zip", 51), ("mine.zip.part", 10) })
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, name), new byte[bytes], Ct);
        }

        _installer.DeleteDownloads([part]);
        Assert.Equal(["mine.zip.part", "three.zip"], Directory.GetFiles(folder).Select(Path.GetFileName).Order());

        // Empty, the folder goes too.
        File.Delete(Path.Combine(folder, "three.zip"));
        File.Move(Path.Combine(folder, "mine.zip.part"), Path.Combine(folder, "one.zip.part"));
        _installer.DeleteDownloads([part]);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task LoadedLibrary_CanBeRemoved_AndGoesForGoodLater()
    {
        var part = Part(("one.zip", Zip(("thing.exe", "v1"))));
        await InstallAsync(part);

        // A real library, loaded from the folder of the part like the image engine is.
        var library = Path.Combine(Folder, "loaded.dll");
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), library);
        var handle = NativeLibrary.Load(library);
        try
        {
            _installer.Remove(part);
            Assert.False(_installer.IsInstalled(part));
            Assert.False(Directory.Exists(Folder) && Directory.EnumerateFiles(Folder).Any());
        }
        finally
        {
            NativeLibrary.Free(handle);
        }

        _installer.CleanUp();
        Assert.DoesNotContain(Directory.GetDirectories(_files.PathOf("tools")), d => Path.GetFileName(d).StartsWith('.'));
    }

    [Fact]
    public async Task FileThatCannotBeMoved_KeepsThePartWhole()
    {
        var part = Part(("one.zip", Zip(("thing.exe", "v1"), ("bin/z.dll", "z"))));
        await InstallAsync(part);
        using (File.Open(Path.Combine(Folder, "z.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Contains("still in use", Assert.Throws<IOException>(() => _installer.Remove(part)).Message);
            Assert.True(_installer.IsInstalled(part));
        }

        _installer.Remove(part);
        Assert.False(_installer.IsInstalled(part));
    }

    [Fact]
    public async Task ShippedParts_ExplainThemselves_AndKnowWhomTheySuit()
    {
        var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, Ct);
        Assert.Equal(["cuda", "portraits", "portraits-rocm", "piper", "moods", "audio-engine", "remembering"], catalog.Parts.Select(p => p.Id));
        Assert.All(catalog.Parts, p =>
        {
            Assert.True(p.What.EndsWith('.') && p.Why.EndsWith('.') && p.License.Length > 0 && p.Page is not null && (p.UnpackedBytes > 0 || p.IsOnlyModels), p.Id);
            Assert.All(p.Archives, a => Assert.Equal((64, true), (a.Sha256.Length, a.Take.Count > 0 || a.Root.Length > 0)));
        });
        Assert.Contains(catalog.ModelsOf(catalog.Parts[3]), m => m.Companions.Count == 1);

        var cuda = catalog.Parts[0];
        Assert.Null(PartInstaller.ExplainUnsuitable(cuda, Pc(new GpuInfo("GeForce", 1, new Version(1, 3), new Version(13, 0), 1, 1))));
        Assert.Contains("too old", PartInstaller.ExplainUnsuitable(cuda, Pc(new GpuInfo("GeForce", 1, new Version(1, 3), new Version(11, 8), 1, 1))));
        Assert.Contains("Only for NVIDIA", PartInstaller.ExplainUnsuitable(cuda, Pc(new GpuInfo("Radeon", 1, new Version(1, 3), null, 1, 1))));
        Assert.Contains("Vulkan", PartInstaller.ExplainUnsuitable(catalog.Parts[1], Pc()));
        Assert.Null(PartInstaller.ExplainUnsuitable(catalog.Parts[3], Pc()));
        Assert.Contains("Vulkan", PartInstaller.ExplainUnsuitable(catalog.Parts[4], Pc()));
        Assert.Equal(2, catalog.ModelsOf(catalog.Parts[4]).Count(m => m.Role == ModelRole.Tts));

        // Runs on the processor with the chat engine that comes with the app, so it suits every PC.
        var remembering = catalog.Parts[6];
        Assert.True(remembering.IsOnlyModels && remembering.IsSuggested);
        Assert.Null(PartInstaller.ExplainUnsuitable(remembering, Pc()));
        var model = Assert.Single(catalog.ModelsOf(remembering));
        Assert.Equal((ModelRole.Embedding, 64), (model.Role, model.Sha256.Length));
        Assert.Contains("/resolve/370f27d7550e0def9b39c1f16d3fbaa13aa67728/", model.Url.AbsolutePath);
    }

    [Fact]
    public async Task PartOfOnlyModels_IsThereWithItsModels_AndNeverTouchesTheAppFolder()
    {
        var part = new AppPart { Id = "remembering", Name = "Remembering", What = "A model.", Why = "Because.", Models = ["e"] };
        var catalog = new StarterCatalog
        {
            Models = [new StarterModel { Id = "e", Role = ModelRole.Embedding, Url = new Uri("https://example.org/e.gguf"), SizeBytes = 10, Sha256 = new string('0', 64) }],
            Parts = [part],
        };
        var library = await ModelLibrary.LoadAsync(_files.PathOf("data"), new BackendRegistry(), Ct);
        var keep = _files.Write("keep.txt", [1]);

        await InstallAsync(part);
        _installer.Remove(part);

        Assert.True(File.Exists(keep));
        Assert.False(_installer.IsInstalled(part));
        Assert.False(StarterSetup.IsInstalled(part, catalog, library, _installer));
        Assert.Equal(10, StarterSetup.SizeOf(catalog.ModelsOf(part), [part]));
    }

    [Theory]
    [InlineData("""{"id":"x","name":"X","what":"A.","why":"B."}""")]
    [InlineData("""{"id":"x","name":"X","what":"A.","why":"B.","folder":"tools/x","models":["e"]}""")]
    [InlineData("""{"id":"x","name":"X","what":"A.","why":"B.","folder":"..","proof":"a","archives":[{"url":"https://example.org/a.zip","sizeBytes":1,"sha256":"00"}]}""")]
    public async Task BrokenParts_AreRefused(string part)
    {
        _files.Write("starter-models.json", System.Text.Encoding.UTF8.GetBytes(
            """{"models":[{"id":"e","role":"embedding","url":"https://example.org/e.gguf","sizeBytes":1,"sha256":"00"}],"sets":[{"id":"s","name":"S","models":["e"]}],"parts":[""" + part + "]}"));

        await Assert.ThrowsAsync<InvalidDataException>(() => StarterCatalog.LoadAsync(_files.Folder, Ct));
    }

    [Fact]
    public void PcCheck_SaysWhatToDo()
    {
        var good = new PcFacts(26100, Architecture.X64, Pc(new GpuInfo("AMD Radeon", 1, new Version(1, 3), null, 12UL << 30, 10UL << 30)), 1, true, true, @"C:\App", new DriveSpace(@"C:\", 50L << 30));
        Assert.All(PcCheck.Run(good), c => Assert.Equal((CheckLevel.Good, null), (c.Level, c.Solution)));

        CheckResult Find(PcFacts facts, string title) => PcCheck.Run(facts).Single(c => c.Title == title);
        Assert.Equal(CheckLevel.Hint, Find(good with { Build = 19045 }, "Windows").Level);
        var noDriver = Find(good with { Hardware = Pc(new GpuInfo("NVIDIA GeForce", 1, null, null, 1, 1)) }, "Graphics card");
        Assert.Equal((CheckLevel.Hint, "www.nvidia.com"), (noDriver.Level, noDriver.Solution!.Host));
        Assert.Equal((CheckLevel.Hint, null), (Find(good with { Hardware = Pc() }, "Graphics card").Level, Find(good with { Hardware = Pc() }, "Graphics card").Solution));
        var denied = Find(good with { IsMicrophoneAllowed = false }, "Microphone");
        Assert.Equal((CheckLevel.Problem, "ms-settings:privacy-microphone"), (denied.Level, denied.Solution!.ToString()));
        Assert.Equal(CheckLevel.Hint, Find(good with { Microphones = 0 }, "Microphone").Level);
        Assert.Contains("Documents", Find(good with { CanWrite = false }, "Folder of the app").Detail);
        Assert.Equal(CheckLevel.Problem, Find(good with { Disk = new(@"E:\", 1L << 30) }, "Free disk space").Level);
        Assert.Contains("(drive E:)", Find(good with { Disk = new(@"E:\", 1L << 30) }, "Free disk space").Detail);
        Assert.Equal((CheckLevel.Problem, "Away."), (Find(good with { ModelsProblem = "Away." }, "Folder for models").Level, Find(good with { ModelsProblem = "Away." }, "Folder for models").Detail));
        Assert.Contains("Everything but the models", Find(good with { KeepsModelsElsewhere = true }, "Folder of the app").Detail);
        Assert.Equal(CheckLevel.Good, Find(good with { Disk = new(@"C:\", null) }, "Free disk space").Level);

        // And on this PC, for real.
        var facts = PcCheck.Look(Pc(), _files.Folder, new ModelsFolder(_files.Folder, true));
        Assert.True(facts.CanWrite && facts.Disk.FreeBytes > 0 && facts.KeepsModelsElsewhere && facts.ModelsProblem is null);
        Assert.NotNull(PcCheck.Look(Pc(), _files.Folder, new ModelsFolder(_files.PathOf("missing"), true)).ModelsProblem);
        Assert.Empty(Directory.GetFileSystemEntries(_files.Folder));
        Assert.False(PcCheck.Look(Pc(), _files.Write("a file", []), new ModelsFolder(_files.Folder, true)).CanWrite);
    }

    private static HardwareInfo Pc(params GpuInfo[] gpus) => new("CPU", 8, 1, 1, gpus);

    private sealed class Recorder(List<(long, SetupPhase)> reports) : IProgress<(long, SetupPhase)>
    {
        public void Report((long, SetupPhase) value) => reports.Add(value);
    }
}
