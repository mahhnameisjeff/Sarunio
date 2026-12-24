using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace Sarunio.Backends.Kokoro;

/// <summary>Reads a Kokoro voice: a NumPy file with one row of numbers for every length a text can have.</summary>
internal static class VoiceFile
{
    /// <summary>The numbers in a row.</summary>
    public const int Width = 256;

    private const string Description = "{'descr': '<f4', 'fortran_order': False, 'shape': (510, 1, 256), }";

    /// <summary>The mark of NumPy files, then the version of the format.</summary>
    private static ReadOnlySpan<byte> Start => [0x93, (byte)'N', (byte)'U', (byte)'M', (byte)'P', (byte)'Y', 1, 0];

    /// <returns>All rows, one after the other; the first is for a text of one symbol.</returns>
    /// <exception cref="InvalidDataException">The file is not a Kokoro voice, or damaged.</exception>
    public static float[] Read(string path)
    {
        ReadOnlySpan<byte> file = File.ReadAllBytes(path);
        if (file.StartsWith(Start) && file.Length > Start.Length + 2)
        {
            // Two bytes say how long the description is. The numbers follow it.
            var text = file[(Start.Length + 2)..];
            var length = BinaryPrimitives.ReadUInt16LittleEndian(file[Start.Length..]);
            if (text.Length == length + (KokoroSymbols.Most * Width * sizeof(float)) && Encoding.ASCII.GetString(text[..length]).TrimEnd() == Description)
            {
                return MemoryMarshal.Cast<byte, float>(text[length..]).ToArray();
            }
        }

        throw new InvalidDataException($"{Path.GetFileName(path)} is not a Kokoro voice, or it is damaged.");
    }
}
