using System.Runtime.InteropServices;

namespace Sarunio.Core.Models.Probes;

internal sealed record DxgiAdapter(string Name, long Luid, ulong DedicatedVramBytes, bool IsSoftware)
{
    /// <summary>As Windows shows it, for example 32.0.15.6094; null when it cannot be told.</summary>
    public Version? Driver { get; init; }
}

/// <summary>Lists display adapters through DXGI, which reports the true VRAM size for every vendor.</summary>
internal static unsafe class DxgiProbe
{
    private const uint AdapterFlagSoftware = 2;

    // Slots in the COM vtables declared in dxgi.h.
    private const int ReleaseSlot = 2;
    private const int FactoryEnumAdapters1Slot = 12;
    private const int AdapterCheckInterfaceSupportSlot = 9;
    private const int AdapterGetDesc1Slot = 10;

    private static readonly Guid IidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IidDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    public static IReadOnlyList<DxgiAdapter> GetAdapters()
    {
        Marshal.ThrowExceptionForHR(NativeMethods.CreateDXGIFactory1(in IidFactory1, out var factory));
        try
        {
            var adapters = new List<DxgiAdapter>();
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(factory, FactoryEnumAdapters1Slot);

            // The call fails with DXGI_ERROR_NOT_FOUND once the index passes the last adapter.
            nint adapter;
            for (uint i = 0; enumAdapters1(factory, i, &adapter) >= 0; i++)
            {
                try
                {
                    AdapterDesc1 desc;
                    var getDesc1 = (delegate* unmanaged[Stdcall]<nint, AdapterDesc1*, int>)Slot(adapter, AdapterGetDesc1Slot);
                    Marshal.ThrowExceptionForHR(getDesc1(adapter, &desc));
                    adapters.Add(new DxgiAdapter(
                        new string(desc.Description).Trim(),
                        ((long)desc.LuidHigh << 32) | desc.LuidLow,
                        desc.DedicatedVideoMemory,
                        (desc.Flags & AdapterFlagSoftware) != 0) { Driver = GetDriver(adapter) });
                }
                finally
                {
                    Release(adapter);
                }
            }

            return adapters;
        }
        finally
        {
            Release(factory);
        }
    }

    /// <summary>The call that asks whether the adapter knows an interface also tells the version of its driver.</summary>
    private static Version? GetDriver(nint adapter)
    {
        var iid = IidDevice;
        long packed;
        var checkInterfaceSupport = (delegate* unmanaged[Stdcall]<nint, Guid*, long*, int>)Slot(adapter, AdapterCheckInterfaceSupportSlot);
        return checkInterfaceSupport(adapter, &iid, &packed) >= 0 ? DecodeDriver(packed) : null;
    }

    /// <summary>Four parts of 16 bits, the first one highest.</summary>
    internal static Version DecodeDriver(long packed) =>
        new((int)((packed >> 48) & 0xFFFF), (int)((packed >> 32) & 0xFFFF), (int)((packed >> 16) & 0xFFFF), (int)(packed & 0xFFFF));

    private static void* Slot(nint comObject, int index) => (*(void***)comObject)[index];

    private static void Release(nint comObject) =>
        ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(comObject, ReleaseSlot))(comObject);
}
