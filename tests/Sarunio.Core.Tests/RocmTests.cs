using Sarunio.Backends.StableDiffusion;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;
using Sarunio.Drawing;

namespace Sarunio.Core.Tests;

/// <summary>AMD's toolkit: where it is looked for, which cards use it, and how the engine gets what it needs of it.</summary>
public sealed class RocmTests : IDisposable
{
    private const ulong Gb = 1UL << 30;

    private static readonly GpuInfo Rdna4 = new("AMD Radeon RX 9070 XT", 1, new(1, 4), null, 16 * Gb, 14 * Gb) { IsRdna4 = true };
    private static readonly GpuInfo Rdna2 = new("AMD Radeon RX 6700 XT", 2, new(1, 4), null, 12 * Gb, 11 * Gb);

    private readonly TestModelFiles _files = new();

    public void Dispose() => _files.Dispose();

    private static HardwareInfo Pc(string? toolkit, params GpuInfo[] gpus) => GraphicsCard.Choose(new HardwareInfo("CPU", 16, 32 * Gb, 24 * Gb, gpus) { RocmFolder = toolkit }, null);

    private string Make(string file, string text = "")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_files.PathOf(file))!);
        File.WriteAllText(_files.PathOf(file), text);
        return _files.PathOf(file);
    }

    [Fact]
    public void Toolkit_IsFound_OnlyWithAllThatIsNeeded()
    {
        Make("half/bin/hipblas.dll");
        Make("older/bin/hipblas.dll");
        Make("older/bin/hipblaslt.dll");
        Make("newer/bin/hipblas.dll");
        Make("newer/bin/libhipblaslt.dll");

        Assert.Null(RocmToolkit.Find([null, "", " ", "relative", _files.PathOf("missing"), _files.PathOf("half")]));

        // The app may still have the variable of one that was removed.
        Assert.Equal(_files.PathOf(@"older\bin"), RocmToolkit.Find([_files.PathOf("missing"), _files.PathOf("older")]));
        Assert.Equal(_files.PathOf(@"newer\bin"), RocmToolkit.Find([_files.PathOf("newer"), _files.PathOf("older")]));
    }

    [Fact]
    public void Toolkit_IsUsed_OnlyWithTheCardThatGainsFromIt()
    {
        Assert.Equal(new RocmCard(Rdna4.Name, "sdk"), Pc("sdk", Rdna4).Rocm);
        Assert.Null(Pc(null, Rdna4).Rocm);
        Assert.Null(Pc("sdk", Rdna2).Rocm);
        Assert.Null(Pc("sdk").Rocm);

        // Another program may have taken all its memory just now. It is still the card of this PC.
        Assert.NotNull(Pc("sdk", Rdna4 with { FreeVramBytes = 0 }).Rocm);

        // With two cards, the one that is used counts.
        var both = new HardwareInfo("CPU", 16, 32 * Gb, 24 * Gb, [Rdna4 with { VulkanIndex = 0 }, Rdna2 with { VulkanIndex = 1 }]) { RocmFolder = "sdk" };
        Assert.Equal(Rdna4.Name, GraphicsCard.Choose(both, null).Rocm?.Name);
        Assert.Null(GraphicsCard.Choose(both, Rdna2.Name).Rocm);
    }

    [Fact]
    public async Task Part_SaysWhomItSuits_AndNeverComesUnasked()
    {
        var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, TestContext.Current.CancellationToken);
        var part = catalog.Parts.Single(p => p.Needs == PartNeed.Rocm);

        Assert.Null(PartInstaller.ExplainUnsuitable(part, Pc("sdk", Rdna4)));
        Assert.Contains("HIP SDK", PartInstaller.ExplainUnsuitable(part, Pc(null, Rdna4)));
        Assert.Contains("Only for", PartInstaller.ExplainUnsuitable(part, Pc("sdk", Rdna2)));
        Assert.Contains("Only for", PartInstaller.ExplainUnsuitable(part, Pc("sdk")));
        Assert.Contains("not the one that is used", PartInstaller.ExplainUnsuitable(part, Pc("sdk", Rdna4 with { TotalVramBytes = 8 * Gb, FreeVramBytes = 8 * Gb }, Rdna2)));
        Assert.DoesNotContain(new SetupPlanner(catalog, Pc("sdk", Rdna4), SetupState.Fresh).Plan(new SetupAnswers("en", true, true)).Parts, p => p.Needs == PartNeed.Rocm);
    }

    [Fact]
    public void OlderToolkit_GivesTheEngineItsLibraryUnderTheNewName()
    {
        var original = Make("sdk/bin/hipblaslt.dll", "one");
        var (engine, toolkit) = (Directory.CreateDirectory(_files.PathOf("engine")).FullName, _files.PathOf(@"sdk\bin"));
        var copy = Path.Combine(engine, "libhipblaslt.dll");

        var variables = RocmLibraries.Prepare(engine, toolkit);
        Assert.Equal("one", File.ReadAllText(copy));
        Assert.Equal(Path.Combine(toolkit, "hipblaslt", "library"), variables["HIPBLASLT_TENSILE_LIBPATH"]);
        Assert.StartsWith(toolkit + ";", variables["PATH"]);

        // The same one is not copied again; another version is, even one of the same size.
        File.WriteAllText(copy, "own");
        File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(original));
        RocmLibraries.Prepare(engine, toolkit);
        Assert.Equal("own", File.ReadAllText(copy));
        File.WriteAllText(original, "two");
        File.SetLastWriteTimeUtc(original, new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        RocmLibraries.Prepare(engine, toolkit);
        Assert.Equal("two", File.ReadAllText(copy));

        // A toolkit that has the new name needs neither the copy nor to be told where its files are.
        Make("sdk/bin/libhipblaslt.dll", "three");
        Assert.Equal(["PATH"], RocmLibraries.Prepare(engine, toolkit).Keys);
        Assert.False(File.Exists(copy));
        Assert.Equal("two", File.ReadAllText(original));
    }

    [Fact]
    public void ToolkitThatWentAway_IsAProblemWithFiles() =>
        Assert.ThrowsAny<IOException>(() => RocmLibraries.Prepare(Directory.CreateDirectory(_files.PathOf("engine")).FullName, _files.PathOf("missing")));

    [Theory]
    [InlineData("CPU\tAMD Ryzen 7 5800X\nROCm0\tAMD Radeon(TM) Graphics\nROCm1\tAMD Radeon RX 9070 XT\n", "ROCm1")]
    [InlineData("ROCm0\tAMD Radeon RX 9070 XT\r\nCPU\tAMD Ryzen 7 5800X", "ROCm0")]
    [InlineData("Vulkan0\tAMD Radeon RX 9070 XT\nCPU\tAMD Ryzen 7 5800X", null)]
    [InlineData("ROCm0\tAMD Radeon RX 9070\nROCm1", null)]
    [InlineData("", null)]
    public void Card_IsFoundInTheListOfTheLibrary(string list, string? expected) => Assert.Equal(expected, Protocol.FindRocmDevice(list, "AMD Radeon RX 9070 XT"));
}
