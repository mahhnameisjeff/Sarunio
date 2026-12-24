using System.Runtime.InteropServices;

namespace Sarunio.Core.Privacy;

/// <summary>Seals a little text so that only this user of this Windows can read it (DPAPI). No password is asked.</summary>
internal static unsafe partial class WindowsSeal
{
    /// <summary>Never shows a window of Windows.</summary>
    private const int Silent = 1;

    private static ReadOnlySpan<byte> Purpose => "Sarunio data key"u8;

    /// <exception cref="IOException">Windows refused.</exception>
    public static byte[] Seal(ReadOnlySpan<byte> content) => Run(content, seals: true)
        ?? throw new IOException($"Windows could not keep the key for your files (error {Marshal.GetLastPInvokeError()}).");

    /// <returns>Null when another user, another PC or an earlier Windows has sealed it, or it is damaged.</returns>
    public static byte[]? Open(ReadOnlySpan<byte> content) => Run(content, seals: false);

    private static byte[]? Run(ReadOnlySpan<byte> content, bool seals)
    {
        fixed (byte* data = content, purpose = Purpose)
        {
            var input = new Blob { Size = content.Length, Data = data };
            var extra = new Blob { Size = Purpose.Length, Data = purpose };
            Blob output;
            var succeeded = seals
                ? CryptProtectData(&input, null, &extra, 0, 0, Silent, &output)
                : CryptUnprotectData(&input, null, &extra, 0, 0, Silent, &output);
            if (succeeded == 0)
            {
                return null;
            }

            try
            {
                return new ReadOnlySpan<byte>(output.Data, output.Size).ToArray();
            }
            finally
            {
                NativeMemory.Clear(output.Data, (nuint)output.Size);
                LocalFree(output.Data);
            }
        }
    }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    private static partial int CryptProtectData(Blob* input, char* description, Blob* purpose, nint reserved, nint prompt, int flags, Blob* output);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    private static partial int CryptUnprotectData(Blob* input, char** description, Blob* purpose, nint reserved, nint prompt, int flags, Blob* output);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(void* memory);

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public int Size;
        public byte* Data;
    }
}
