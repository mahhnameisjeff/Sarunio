using System.Runtime.InteropServices;

namespace Sarunio.Core.Models.Probes;

/// <param name="Index">Its place in the list of the driver.</param>
/// <param name="IsIntegrated">It is a part of the processor.</param>
/// <param name="IsRdna4">See <see cref="GpuInfo.IsRdna4"/>.</param>
internal sealed record VulkanDevice(Version Version, int Index, bool IsIntegrated, bool IsRdna4);

/// <summary>Finds which adapters have a Vulkan driver. Returns nothing when Vulkan is not installed.</summary>
internal static unsafe class VulkanProbe
{
    private const int Success = 0;
    private const int StructureTypeApplicationInfo = 0;
    private const int StructureTypeInstanceCreateInfo = 1;
    private const int StructureTypePhysicalDeviceProperties2 = 1000059001;
    private const int StructureTypePhysicalDeviceIdProperties = 1000071004;
    private const uint ApiVersion11 = (1u << 22) | (1u << 12);
    private const int IntegratedGpu = 1;
    private const uint Amd = 0x1002;

    /// <summary>
    /// Of the cards from AMD, those with RDNA4 are the first that calculate with numbers of 8 bits. The engines tell them from
    /// older ones by this too.
    /// </summary>
    private const string SmallNumbers = "VK_EXT_shader_float8";

    [StructLayout(LayoutKind.Sequential)]
    private struct ApplicationInfo
    {
        public int Type;
        public void* Next;
        public byte* ApplicationName;
        public uint ApplicationVersion;
        public byte* EngineName;
        public uint EngineVersion;
        public uint ApiVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceCreateInfo
    {
        public int Type;
        public void* Next;
        public uint Flags;
        public ApplicationInfo* ApplicationInfo;
        public uint EnabledLayerCount;
        public byte** EnabledLayerNames;
        public uint EnabledExtensionCount;
        public byte** EnabledExtensionNames;
    }

    /// <summary>
    /// VkPhysicalDeviceProperties2 up to the first field used here. The real struct is 840 bytes;
    /// the size leaves room to spare because the driver writes all of it.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 2048)]
    private struct PhysicalDeviceProperties2
    {
        [FieldOffset(0)] public int Type;
        [FieldOffset(8)] public void* Next;
        [FieldOffset(16)] public uint ApiVersion;
        [FieldOffset(24)] public uint Vendor;
        [FieldOffset(32)] public int DeviceType;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct PhysicalDeviceIdProperties
    {
        [FieldOffset(0)] public int Type;
        [FieldOffset(8)] public void* Next;
        [FieldOffset(48)] public long DeviceLuid;
        [FieldOffset(60)] public uint DeviceLuidValid;
    }

    /// <summary>VkExtensionProperties.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtensionProperties
    {
        public fixed byte Name[256];
        public uint Version;
    }

    public static IReadOnlyDictionary<long, VulkanDevice> GetDevicesByLuid()
    {
        var versions = new Dictionary<long, VulkanDevice>();
        try
        {
            var application = new ApplicationInfo { Type = StructureTypeApplicationInfo, ApiVersion = ApiVersion11 };
            var createInfo = new InstanceCreateInfo { Type = StructureTypeInstanceCreateInfo, ApplicationInfo = &application };
            if (NativeMethods.vkCreateInstance(&createInfo, null, out var instance) != Success)
            {
                return versions;
            }

            try
            {
                foreach (var (index, device) in GetDevices(instance).Index())
                {
                    AddDevice(device, index, versions);
                }
            }
            finally
            {
                NativeMethods.vkDestroyInstance(instance, null);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            // No Vulkan driver, or one older than Vulkan 1.1.
        }

        return versions;
    }

    private static nint[] GetDevices(nint instance)
    {
        uint count = 0;
        if (NativeMethods.vkEnumeratePhysicalDevices(instance, ref count, null) != Success || count == 0)
        {
            return [];
        }

        var devices = new nint[count];
        fixed (nint* first = devices)
        {
            return NativeMethods.vkEnumeratePhysicalDevices(instance, ref count, first) == Success
                ? devices[..(int)count]
                : [];
        }
    }

    private static void AddDevice(nint device, int index, Dictionary<long, VulkanDevice> versions)
    {
        var id = new PhysicalDeviceIdProperties { Type = StructureTypePhysicalDeviceIdProperties };
        var properties = new PhysicalDeviceProperties2 { Type = StructureTypePhysicalDeviceProperties2, Next = &id };
        NativeMethods.vkGetPhysicalDeviceProperties2(device, &properties);
        if (id.DeviceLuidValid == 0)
        {
            return;
        }

        // A second driver layered over Direct3D can report the same GPU again; keep the newest version.
        var version = DecodeVersion(properties.ApiVersion);
        if (!versions.TryGetValue(id.DeviceLuid, out var known) || version > known.Version)
        {
            versions[id.DeviceLuid] = new(version, index, properties.DeviceType == IntegratedGpu, properties.Vendor == Amd && Offers(device, SmallNumbers));
        }
    }

    private static bool Offers(nint device, string extension)
    {
        uint count = 0;
        if (NativeMethods.vkEnumerateDeviceExtensionProperties(device, null, ref count, null) != Success || count == 0)
        {
            return false;
        }

        var offered = new ExtensionProperties[count];
        fixed (ExtensionProperties* first = offered)
        {
            if (NativeMethods.vkEnumerateDeviceExtensionProperties(device, null, ref count, first) != Success)
            {
                return false;
            }

            for (var i = 0; i < count; i++)
            {
                if (Marshal.PtrToStringUTF8((nint)first[i].Name) == extension)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Unpacks VK_MAKE_API_VERSION: 3 bits variant, 7 bits major, 10 bits minor, 12 bits patch.</summary>
    internal static Version DecodeVersion(uint packed) =>
        new((int)((packed >> 22) & 0x7F), (int)((packed >> 12) & 0x3FF), (int)(packed & 0xFFF));
}
