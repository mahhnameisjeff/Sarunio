using System.Runtime.InteropServices;
using Microsoft.Win32;
using Sarunio.Core.Models.Probes;

namespace Sarunio.Core.Models;

/// <summary>One physical GPU and the compute APIs its driver offers.</summary>
/// <param name="Luid">Windows adapter id. Stable until the next reboot or driver restart, so never store it.</param>
/// <param name="VulkanVersion">Highest Vulkan version the driver supports, or null without Vulkan.</param>
/// <param name="CudaVersion">Highest CUDA version the driver supports, or null without CUDA.</param>
/// <param name="FreeVramBytes">Dedicated VRAM no program is using right now, or null if Windows cannot tell.</param>
public sealed record GpuInfo(
    string Name,
    long Luid,
    Version? VulkanVersion,
    Version? CudaVersion,
    ulong TotalVramBytes,
    ulong? FreeVramBytes)
{
    /// <summary>Its place in the list of the Vulkan driver, by which <see cref="GraphicsCard"/> tells the engines which one to use.</summary>
    public int? VulkanIndex { get; init; }

    /// <summary>What this program takes of it right now, without the engines that run as programs of their own; null when Windows does not tell.</summary>
    public ulong? OwnVramBytes { get; init; }

    /// <summary>Null when Windows does not tell.</summary>
    public Version? DriverVersion { get; init; }

    /// <summary>A part of the processor. It shares the memory of the PC and is much slower than a separate card.</summary>
    public bool IsIntegrated { get; init; }

    /// <summary>A card from AMD with RDNA4 or newer, such as the Radeon RX 9000 series, by what its driver offers and not by its name.</summary>
    public bool IsRdna4 { get; init; }

    /// <summary>All engines can use it. CUDA alone is not enough: it is only an extra for the chat.</summary>
    public bool SupportsVulkan => VulkanVersion is not null;

    /// <summary>Who made the card, without the model: what may be told to others, for example in the list of verified combinations.</summary>
    public string Maker =>
        Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || Name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ? "NVIDIA GeForce"
        : Name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || Name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ? "AMD Radeon"
        : Name.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? "Intel"
        : "another graphics card";

    public bool SupportsCuda => CudaVersion is not null;

    /// <summary>What the CUDA engine the app offers was made with; see starter-models.json. Older drivers use Vulkan.</summary>
    public static Version OfferedCuda { get; } = new(12, 4);

    public bool SupportsOfferedCuda => CudaVersion >= OfferedCuda;
}

/// <summary>A card that can draw with AMD's own toolkit; see <see cref="HardwareInfo.Rocm"/>.</summary>
/// <param name="Folder">See <see cref="RocmToolkit.Find()"/>.</param>
public sealed record RocmCard(string Name, string Folder);

/// <summary>A snapshot of the hardware models can run on.</summary>
public sealed record HardwareInfo(
    string CpuName,
    int LogicalProcessors,
    ulong TotalRamBytes,
    ulong FreeRamBytes,
    IReadOnlyList<GpuInfo> Gpus)
{
    /// <summary><see cref="GpuInfo.Luid"/> of the one every engine uses; see <see cref="GraphicsCard"/>. Null on a PC with only one.</summary>
    public long? ChosenGpu { get; init; }

    /// <summary>See <see cref="RocmToolkit.Find()"/>.</summary>
    public string? RocmFolder { get; init; }

    /// <summary>
    /// The card that is used, when it draws quicker with AMD's toolkit than with Vulkan and the toolkit is installed; else null.
    /// Measured on an RX 9070 XT only, so older cards stay with Vulkan. The chat is quicker with Vulkan there too.
    /// </summary>
    public RocmCard? Rocm => RocmFolder is { } folder && MemoryBudget.ChooseGpuForSetup(this) is { IsRdna4: true } card ? new(card.Name, folder) : null;

    /// <summary>Queries the drivers off the calling thread; the first call can take a second or more.</summary>
    public static Task<HardwareInfo> DetectAsync(CancellationToken ct = default) => Task.Run(() => Detect(ct), ct);

    /// <summary>
    /// Measures only the free memory again and looks for AMD's toolkit, which may have come since. Quick enough to do every second.
    /// </summary>
    public Task<HardwareInfo> RefreshAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var (used, own) = (VramUsageProbe.GetUsedBytesByLuid(), VramUsageProbe.GetOwnBytesByLuid());
        var (totalRam, freeRam) = GetRam();
        return this with
        {
            TotalRamBytes = totalRam,
            FreeRamBytes = freeRam,
            RocmFolder = RocmToolkit.Find(),
            Gpus = [.. Gpus.Select(g => g with
            {
                FreeVramBytes = used is not null && used.TryGetValue(g.Luid, out var bytes) ? g.TotalVramBytes - Math.Min(bytes, g.TotalVramBytes) : null,
                OwnVramBytes = own?.GetValueOrDefault(g.Luid),
            })],
        };
    }, ct);

    private static HardwareInfo Detect(CancellationToken ct)
    {
        var adapters = DxgiProbe.GetAdapters();
        ct.ThrowIfCancellationRequested();
        var vulkan = VulkanProbe.GetDevicesByLuid();
        ct.ThrowIfCancellationRequested();
        var cuda = CudaProbe.GetVersionsByLuid();
        ct.ThrowIfCancellationRequested();
        var (used, own) = (VramUsageProbe.GetUsedBytesByLuid(), VramUsageProbe.GetOwnBytesByLuid());

        var (totalRam, freeRam) = GetRam();
        return new HardwareInfo(GetCpuName(), Environment.ProcessorCount, totalRam, freeRam,
            [.. CombineGpus(adapters, vulkan.ToDictionary(d => d.Key, d => d.Value.Version), cuda, used)
                .Select(g => g with { OwnVramBytes = own?.GetValueOrDefault(g.Luid) })
                .Select(g => vulkan.TryGetValue(g.Luid, out var device) ? g with { VulkanIndex = device.Index, IsIntegrated = device.IsIntegrated, IsRdna4 = device.IsRdna4 } : g)])
        {
            RocmFolder = RocmToolkit.Find(),
        };
    }

    /// <summary>Joins what each driver API reported, largest GPU first. Software adapters are dropped.</summary>
    /// <param name="usedBytesByLuid">Null when Windows could not report VRAM use.</param>
    internal static IReadOnlyList<GpuInfo> CombineGpus(
        IEnumerable<DxgiAdapter> adapters,
        IReadOnlyDictionary<long, Version> vulkanByLuid,
        IReadOnlyDictionary<long, Version> cudaByLuid,
        IReadOnlyDictionary<long, ulong>? usedBytesByLuid) =>
        [.. adapters
            .Where(a => !a.IsSoftware)
            .DistinctBy(a => a.Luid)
            .Select(a => new GpuInfo(
                a.Name,
                a.Luid,
                vulkanByLuid.GetValueOrDefault(a.Luid),
                cudaByLuid.GetValueOrDefault(a.Luid),
                a.DedicatedVramBytes,
                usedBytesByLuid is not null && usedBytesByLuid.TryGetValue(a.Luid, out var used)
                    ? a.DedicatedVramBytes - Math.Min(used, a.DedicatedVramBytes)
                    : null) { DriverVersion = a.Driver })
            .OrderByDescending(g => g.TotalVramBytes)];

    private static string GetCpuName()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? "Unknown CPU";
    }

    private static (ulong Total, ulong Free) GetRam()
    {
        var status = new NativeMethods.MemoryStatusEx { Length = (uint)Marshal.SizeOf<NativeMethods.MemoryStatusEx>() };
        return NativeMethods.GlobalMemoryStatusEx(ref status) ? (status.TotalPhys, status.AvailPhys) : (0, 0);
    }
}
