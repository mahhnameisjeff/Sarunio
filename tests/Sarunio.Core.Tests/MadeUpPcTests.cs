using System.Runtime.InteropServices;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;

namespace Sarunio.Core.Tests;

/// <summary>
/// PCs nobody here owns, as their drivers would report them. Shows which card is used and what the user is told, not
/// whether the engines really run there.
/// </summary>
public class MadeUpPcTests
{
    private static readonly Version Vulkan = new(1, 4);
    private static readonly Version NewCuda = new(13, 0);
    private static readonly Version OldCuda = new(11, 8);

    /// <param name="gb">Memory of its own. Intel graphics in a processor report 128 MB.</param>
    private static GpuInfo Card(string name, double gb, Version? cuda = null, bool isIntegrated = false, double? freeGb = null, bool hasDriver = true) =>
        new(name, 0, hasDriver ? Vulkan : null, cuda, (ulong)(gb * (1L << 30)), freeGb is { } free ? (ulong)(free * (1L << 30)) : null) { IsIntegrated = isIntegrated };

    private static readonly GpuInfo IrisXe = Card("Intel(R) Iris(R) Xe Graphics", 0.125, isIntegrated: true);

    /// <summary>In the order of the driver, which often has the graphics of the processor first.</summary>
    private static readonly Dictionary<string, GpuInfo[]> Pcs = new()
    {
        ["RTX 3060"] = [Card("NVIDIA GeForce RTX 3060", 12, NewCuda)],
        ["RTX 3060, old driver"] = [Card("NVIDIA GeForce RTX 3060", 12, OldCuda)],
        ["RTX 3060, no Vulkan"] = [Card("NVIDIA GeForce RTX 3060", 12, NewCuda, hasDriver: false)],
        ["Laptop with RTX 4060"] = [IrisXe, Card("NVIDIA GeForce RTX 4060 Laptop GPU", 8, NewCuda)],
        ["Laptop with RTX 4060 and a game"] = [IrisXe, Card("NVIDIA GeForce RTX 4060 Laptop GPU", 8, NewCuda, freeGb: 0.05)],
        ["Ryzen with much memory and RTX 4070"] = [Card("AMD Radeon(TM) Graphics", 16, isIntegrated: true), Card("NVIDIA GeForce RTX 4070", 12, NewCuda)],
        ["Arc B580"] = [Card("Intel(R) Arc(TM) B580 Graphics", 12)],
        ["Iris Xe"] = [IrisXe],
        ["Ryzen with much memory"] = [Card("AMD Radeon(TM) 8060S Graphics", 32, isIntegrated: true)],
        ["Ryzen with much memory and an old card"] = [Card("AMD Radeon(TM) 8060S Graphics", 32, isIntegrated: true), Card("NVIDIA GeForce GT 710", 2, OldCuda)],
        ["GT 710"] = [Card("NVIDIA GeForce GT 710", 2, OldCuda)],
        ["GTX 1650"] = [Card("NVIDIA GeForce GTX 1650", 4, NewCuda)],
        ["Radeon and RTX 3060"] = [Card("AMD Radeon RX 7900 XT", 20), Card("NVIDIA GeForce RTX 3060", 12, NewCuda)],
        ["None"] = [],
    };

    private static HardwareInfo Detect(string pc) => new("CPU", 16, 32UL << 30, 24UL << 30,
        [.. Pcs[pc].Select((g, i) => g with { Luid = i + 1, VulkanIndex = g.SupportsVulkan ? i : null }).OrderByDescending(g => g.TotalVramBytes)]);

    [Theory]
    [InlineData("RTX 3060", "RTX 3060", CheckLevel.Good, "answers come quickly")]
    [InlineData("RTX 3060, old driver", "RTX 3060", CheckLevel.Good, "answers come quickly")]
    [InlineData("RTX 3060, no Vulkan", null, CheckLevel.Hint, "has no Vulkan driver")]
    [InlineData("Laptop with RTX 4060", "RTX 4060", CheckLevel.Good, "answers come quickly")]
    [InlineData("Laptop with RTX 4060 and a game", "RTX 4060", CheckLevel.Good, "answers come quickly")]
    [InlineData("Ryzen with much memory and RTX 4070", "RTX 4070", CheckLevel.Good, "answers come quickly")]
    [InlineData("Arc B580", "B580", CheckLevel.Good, "answers come quickly")]
    [InlineData("Iris Xe", "Iris", CheckLevel.Hint, "too little memory of its own")]
    [InlineData("Ryzen with much memory", "8060S", CheckLevel.Hint, "part of the processor")]
    [InlineData("Ryzen with much memory and an old card", "8060S", CheckLevel.Hint, "part of the processor")]
    [InlineData("GT 710", "GT 710", CheckLevel.Hint, "too little memory of its own")]
    [InlineData("GTX 1650", "GTX 1650", CheckLevel.Good, "answers come quickly")]
    [InlineData("Radeon and RTX 3060", "7900 XT", CheckLevel.Good, "answers come quickly")]
    [InlineData("None", null, CheckLevel.Hint, "the processor does the work")]
    public void TheBestCardIsUsed_AndNothingIsPromisedThatItCannotKeep(string pc, string? card, CheckLevel level, string said)
    {
        var hardware = GraphicsCard.Choose(Detect(pc), null);

        var used = MemoryBudget.ChooseGpu(hardware);
        Assert.Equal(card is null, used is null);
        Assert.Contains(card ?? "", used?.Name ?? "");
        var check = PcCheck.Run(new PcFacts(26100, Architecture.X64, hardware, 1, true, true, @"C:\App", new DriveSpace(@"C:\", 50L << 30))).Single(c => c.Title == "Graphics card");
        Assert.Equal(level, check.Level);
        Assert.Contains(said, check.Detail);

        // On a PC with several, each engine has to be told; a single one needs nothing.
        Assert.Equal(GraphicsCard.List(hardware).Count > 1 ? used!.Luid : null, hardware.ChosenGpu);
    }

    [Theory]
    [InlineData("RTX 3060", null)]
    [InlineData("Laptop with RTX 4060", null)]
    [InlineData("RTX 3060, old driver", "driver is too old")]
    [InlineData("Radeon and RTX 3060", "not the one that is used")]
    [InlineData("Arc B580", "Only for NVIDIA")]
    [InlineData("Iris Xe", "Only for NVIDIA")]
    public async Task TheNvidiaEngine_IsOfferedOnlyWhereItHelps_AndNeverComesUnasked(string pc, string? reason)
    {
        var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, TestContext.Current.CancellationToken);
        var hardware = GraphicsCard.Choose(Detect(pc), null);

        var said = PartInstaller.ExplainUnsuitable(catalog.Parts.Single(p => p.Needs == PartNeed.Cuda), hardware);
        Assert.Equal(reason is null, said is null);
        Assert.Contains(reason ?? "", said ?? "");
        Assert.DoesNotContain(new SetupPlanner(catalog, hardware, SetupState.Fresh).Plan(new SetupAnswers("en", true, true)).Parts, p => p.Needs == PartNeed.Cuda);
    }

    [Fact]
    public async Task WeakGraphics_GetTheSmallestModels_AndNoPictures()
    {
        var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter, TestContext.Current.CancellationToken);
        var planner = new SetupPlanner(catalog, GraphicsCard.Choose(Detect("Iris Xe"), null), SetupState.Fresh);

        Assert.NotNull(planner.ExplainNoPictures());
        Assert.NotNull(planner.ExplainNoMoods("en"));
        Assert.Contains(catalog.ModelsOf(catalog.Sets[^1]).First(m => m.Role == ModelRole.Chat), planner.Plan(new SetupAnswers("en", true, true)).Models);
    }
}
