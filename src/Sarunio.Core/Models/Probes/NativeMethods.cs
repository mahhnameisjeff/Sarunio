using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Sarunio.Core.Models.Probes;

/// <summary>
/// Driver and Windows entry points used for hardware detection. vulkan-1.dll and nvcuda.dll exist only
/// when a driver installed them, so callers handle <see cref="DllNotFoundException"/>. Everything is
/// loaded from System32 only, never from the app folder or PATH.
/// </summary>
internal static unsafe partial class NativeMethods
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [LibraryImport("dxgi.dll")]
    internal static partial int CreateDXGIFactory1(in Guid riid, out nint factory);

    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint PdhOpenQueryW(string? dataSource, nint userData, out nint query);

    /// <summary>Takes the English counter path whatever the Windows display language is.</summary>
    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint PdhAddEnglishCounterW(nint query, string path, nint userData, out nint counter);

    [LibraryImport("pdh.dll")]
    internal static partial uint PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll")]
    internal static partial uint PdhGetFormattedCounterArrayW(
        nint counter, uint format, ref uint bufferSize, out uint itemCount, void* buffer);

    [LibraryImport("pdh.dll")]
    internal static partial uint PdhCloseQuery(nint query);

    [LibraryImport("vulkan-1.dll")]
    internal static partial int vkCreateInstance(void* createInfo, void* allocator, out nint instance);

    [LibraryImport("vulkan-1.dll")]
    internal static partial void vkDestroyInstance(nint instance, void* allocator);

    [LibraryImport("vulkan-1.dll")]
    internal static partial int vkEnumeratePhysicalDevices(nint instance, ref uint count, nint* devices);

    [LibraryImport("vulkan-1.dll")]
    internal static partial void vkGetPhysicalDeviceProperties2(nint device, void* properties);

    [LibraryImport("vulkan-1.dll")]
    internal static partial int vkEnumerateDeviceExtensionProperties(nint device, byte* layer, ref uint count, void* properties);

    [LibraryImport("nvcuda.dll")]
    internal static partial int cuInit(uint flags);

    [LibraryImport("nvcuda.dll")]
    internal static partial int cuDriverGetVersion(out int version);

    [LibraryImport("nvcuda.dll")]
    internal static partial int cuDeviceGetCount(out int count);

    [LibraryImport("nvcuda.dll")]
    internal static partial int cuDeviceGet(out int device, int ordinal);

    [LibraryImport("nvcuda.dll")]
    internal static partial int cuDeviceGetLuid(out long luid, out uint nodeMask, int device);
}
