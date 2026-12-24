using Sarunio.Core.Models;
using Sarunio.Core.Models.Probes;

namespace Sarunio.Core.Tests;

[Collection(RealModels.Name)]
public class HardwareInfoTests
{
    private const ulong Gb = 1UL << 30;
    private static readonly Dictionary<long, Version> NoDevices = [];

    [Fact]
    public void CombineGpus_JoinsDriverReportsByLuid_LargestFirst()
    {
        DxgiAdapter[] adapters = [new("Integrated", 1, 1 * Gb, false), new("Discrete", 2, 12 * Gb, false)];
        var vulkan = new Dictionary<long, Version> { [1] = new(1, 3, 0), [2] = new(1, 4, 0) };
        var cuda = new Dictionary<long, Version> { [2] = new(12, 4) };
        var used = new Dictionary<long, ulong> { [1] = 0, [2] = 3 * Gb };

        var gpus = HardwareInfo.CombineGpus(adapters, vulkan, cuda, used);

        Assert.Equal(
            [
                new GpuInfo("Discrete", 2, new(1, 4, 0), new(12, 4), 12 * Gb, 9 * Gb),
                new GpuInfo("Integrated", 1, new(1, 3, 0), null, 1 * Gb, 1 * Gb),
            ],
            gpus);
    }

    [Fact]
    public void CombineGpus_DropsSoftwareAndRepeatedAdapters()
    {
        DxgiAdapter[] adapters = [new("Card", 1, Gb, false), new("Card", 1, Gb, false), new("Basic Render Driver", 2, 0, true)];

        Assert.Equal("Card", Assert.Single(HardwareInfo.CombineGpus(adapters, NoDevices, NoDevices, null)).Name);
    }

    [Fact]
    public void CombineGpus_KeepsGpuWithoutAnyApi()
    {
        var gpu = Assert.Single(HardwareInfo.CombineGpus([new("Old card", 1, Gb, false)], NoDevices, NoDevices, null));

        Assert.False(gpu.SupportsVulkan);
        Assert.False(gpu.SupportsCuda);
    }

    [Fact]
    public void CombineGpus_ReportsUnknownFreeVram_WhenWindowsHasNoFigure()
    {
        DxgiAdapter[] adapters = [new("Card", 1, Gb, false)];
        var otherAdapterOnly = new Dictionary<long, ulong> { [99] = 5 };

        Assert.Null(Assert.Single(HardwareInfo.CombineGpus(adapters, NoDevices, NoDevices, null)).FreeVramBytes);
        Assert.Null(Assert.Single(HardwareInfo.CombineGpus(adapters, NoDevices, NoDevices, otherAdapterOnly)).FreeVramBytes);
    }

    [Fact]
    public void CombineGpus_ReportsZeroFree_WhenUsageExceedsTotal()
    {
        var used = new Dictionary<long, ulong> { [1] = 2 * Gb };

        Assert.Equal(0UL, Assert.Single(HardwareInfo.CombineGpus([new("Card", 1, Gb, false)], NoDevices, NoDevices, used)).FreeVramBytes);
    }

    private static HardwareInfo ThreeCards() => new("CPU", 8, 32 * Gb, 16 * Gb,
    [
        new("Radeon", 3, new(1, 4), null, 16 * Gb, 15 * Gb) { VulkanIndex = 2 },
        new("GeForce", 1, new(1, 4), new(12, 4), 12 * Gb, 11 * Gb) { VulkanIndex = 1 },
        new("GeForce", 2, new(1, 4), new(12, 4), 12 * Gb, 2 * Gb) { VulkanIndex = 0 },
        new("Old card", 4, null, null, 4 * Gb, 4 * Gb),
    ]);

    [Fact]
    public void GraphicsCards_AreListedInTheOrderOfTheDriver_AndTwinsAreNumbered() =>
        Assert.Equal([("GeForce (1)", 2L), ("GeForce (2)", 1L), ("Radeon", 3L)], GraphicsCard.List(ThreeCards()).Select(c => (c.Name, c.Card.Luid)));

    [Fact]
    public void ChosenGraphicsCard_IsUsed_EvenWithLessMemory_AndWithoutAChoiceTheBest()
    {
        var hardware = ThreeCards();
        Assert.Equal(3L, MemoryBudget.ChooseGpu(hardware)!.Luid);
        Assert.Equal(2L, MemoryBudget.ChooseGpu(GraphicsCard.Choose(hardware, "GeForce (1)"))!.Luid);
        Assert.Equal(3L, MemoryBudget.ChooseGpu(GraphicsCard.Choose(hardware, "Sold card"))!.Luid);
        Assert.Equal(3L, GraphicsCard.Choose(hardware, null).ChosenGpu);
        Assert.Null(GraphicsCard.Choose(hardware with { Gpus = hardware.Gpus.Take(1).ToList() }, null).ChosenGpu);
    }

    [Theory]
    [InlineData("luid_0x00000000_0x0000C5E8_phys_0", 0xC5E8L)]
    [InlineData("luid_0x00000001_0x00000002_phys_1", 0x1_0000_0002L)]
    [InlineData("luid_0x00000000_0xFFFFFFFF_phys_0", 0xFFFF_FFFFL)]
    public void TryParseLuid_ReadsCounterInstanceName(string name, long expected)
    {
        Assert.True(VramUsageProbe.TryParseLuid(name, out var luid));
        Assert.Equal(expected, luid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("_Total")]
    [InlineData("pid_4_luid_0x00000000_0x0000C5E8_phys_0")]
    public void TryParseLuid_RejectsOtherNames(string name) => Assert.False(VramUsageProbe.TryParseLuid(name, out _));

    [Fact]
    public void DecodeVersion_UnpacksDriverVersions()
    {
        Assert.Equal(new Version(1, 3, 280), VulkanProbe.DecodeVersion((1u << 22) | (3u << 12) | 280u));
        Assert.Equal(new Version(12, 4), CudaProbe.DecodeVersion(12040));
    }

    [Fact]
    public async Task DetectAsync_HonoursCancellation() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HardwareInfo.DetectAsync(new CancellationToken(canceled: true)));

    [Fact]
    [Trait("Category", "Gpu")]
    public async Task DetectAsync_FindsUsableGpuOnThisPc()
    {
        var hardware = await HardwareInfo.DetectAsync(TestContext.Current.CancellationToken);

        Assert.InRange(hardware.FreeRamBytes, 1UL, hardware.TotalRamBytes);
        Assert.Contains(hardware.Gpus, g => g.SupportsVulkan || g.SupportsCuda);
        Assert.All(hardware.Gpus, g => Assert.InRange(g.FreeVramBytes ?? 0, 0UL, g.TotalVramBytes));

        // The tests take little of it themselves, and Windows tells how much.
        Assert.All(hardware.Gpus.Where(g => g.FreeVramBytes is not null), g => Assert.InRange(Assert.NotNull(g.OwnVramBytes), 0UL, g.TotalVramBytes));
    }
}
