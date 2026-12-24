namespace Sarunio.Core.Models.Probes;

/// <summary>Finds which adapters support CUDA. Returns nothing when there is no NVIDIA driver.</summary>
internal static class CudaProbe
{
    private const int Success = 0;

    public static IReadOnlyDictionary<long, Version> GetVersionsByLuid()
    {
        var versions = new Dictionary<long, Version>();
        try
        {
            if (NativeMethods.cuInit(0) != Success
                || NativeMethods.cuDriverGetVersion(out var packed) != Success
                || NativeMethods.cuDeviceGetCount(out var count) != Success)
            {
                return versions;
            }

            for (var i = 0; i < count; i++)
            {
                if (NativeMethods.cuDeviceGet(out var device, i) == Success
                    && NativeMethods.cuDeviceGetLuid(out var luid, out _, device) == Success)
                {
                    versions[luid] = DecodeVersion(packed);
                }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            // No NVIDIA driver.
        }

        return versions;
    }

    /// <summary>CUDA packs its version as 1000 * major + 10 * minor, so 12040 is 12.4.</summary>
    internal static Version DecodeVersion(int packed) => new(packed / 1000, packed % 1000 / 10);
}
