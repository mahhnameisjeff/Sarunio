using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Sarunio.Core.Models.Probes;

/// <summary>
/// Reads how much dedicated VRAM all programs together use, and this one alone, from the same Windows counters as
/// Task Manager. The DXGI and Vulkan budget queries only describe the calling process, so they cannot tell
/// whether a model fits next to a running game.
/// </summary>
internal static unsafe partial class VramUsageProbe
{
    private const string CardsPath = @"\GPU Adapter Memory(*)\Dedicated Usage", ProgramsPath = @"\GPU Process Memory(*)\Dedicated Usage";
    private const uint Success = 0;
    private const uint MoreData = 0x800007D2;
    private const uint FormatLarge = 0x00000400;

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public char* Name;
        public uint Status;
        public long Value;
    }

    /// <returns>Used bytes per adapter, or null when the counters are unavailable.</returns>
    public static IReadOnlyDictionary<long, ulong>? GetUsedBytesByLuid() => Read(CardsPath, "");

    /// <returns>What this program uses per adapter, or null when the counters are unavailable. An adapter it does not use is missing.</returns>
    public static IReadOnlyDictionary<long, ulong>? GetOwnBytesByLuid() => Read(ProgramsPath, $"pid_{Environment.ProcessId}_");

    /// <param name="owner">What the names of the instances that count begin with, before the adapter.</param>
    private static Dictionary<long, ulong>? Read(string path, string owner)
    {
        if (NativeMethods.PdhOpenQueryW(null, 0, out var query) != Success)
        {
            return null;
        }

        try
        {
            if (NativeMethods.PdhAddEnglishCounterW(query, path, 0, out var counter) != Success
                || NativeMethods.PdhCollectQueryData(query) != Success)
            {
                return null;
            }

            uint size = 0;
            if (NativeMethods.PdhGetFormattedCounterArrayW(counter, FormatLarge, ref size, out _, null) != MoreData)
            {
                return null;
            }

            var buffer = NativeMemory.Alloc(size);
            try
            {
                return NativeMethods.PdhGetFormattedCounterArrayW(counter, FormatLarge, ref size, out var count, buffer) == Success
                    ? Sum(new ReadOnlySpan<CounterItem>(buffer, (int)count), owner)
                    : null;
            }
            finally
            {
                NativeMemory.Free(buffer);
            }
        }
        finally
        {
            _ = NativeMethods.PdhCloseQuery(query);
        }
    }

    private static Dictionary<long, ulong> Sum(ReadOnlySpan<CounterItem> items, string owner)
    {
        var used = new Dictionary<long, ulong>();
        foreach (var item in items)
        {
            // Status 0 and 1 are PDH_CSTATUS_VALID_DATA and PDH_CSTATUS_NEW_DATA.
            if (item.Status <= 1 && new string(item.Name) is { } name && name.StartsWith(owner, StringComparison.Ordinal) && TryParseLuid(name[owner.Length..], out var luid))
            {
                used[luid] = used.GetValueOrDefault(luid) + (ulong)Math.Max(0, item.Value);
            }
        }

        return used;
    }

    /// <summary>Counter instances are named like "luid_0x00000000_0x0000C5E8_phys_0" (high part first).</summary>
    internal static bool TryParseLuid(string instanceName, out long luid)
    {
        var match = InstanceName().Match(instanceName);
        luid = match.Success
            ? ((long)ParseHex(match.Groups[1].Value) << 32) | ParseHex(match.Groups[2].Value)
            : 0;
        return match.Success;
    }

    private static uint ParseHex(string digits) => uint.Parse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

    [GeneratedRegex("^luid_0x([0-9a-f]{1,8})_0x([0-9a-f]{1,8})_phys_", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstanceName();
}
