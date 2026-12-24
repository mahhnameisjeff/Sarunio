using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Sarunio.Core.Images;

/// <summary>Writes pictures as PNG without needing a graphics library.</summary>
public static class PngEncoder
{
    private static readonly uint[] CrcTable = [.. Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var bit = 0; bit < 8; bit++)
        {
            c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }

        return c;
    })];

    /// <param name="rgb">Three bytes per pixel, row by row from the top, without gaps.</param>
    public static byte[] Encode(ReadOnlySpan<byte> rgb, int width, int height)
    {
        var stride = width * 3;
        if (width <= 0 || height <= 0 || rgb.Length != stride * height)
        {
            throw new ArgumentException($"{rgb.Length} bytes are not a picture of {width} x {height}.", nameof(rgb));
        }

        using var pixels = new MemoryStream();
        using (var packed = new ZLibStream(pixels, CompressionLevel.Optimal, leaveOpen: true))
        {
            // Each row starts with its filter. "Sub" stores the difference to the pixel on the left, which packs better.
            var row = new byte[stride + 1];
            row[0] = 1;
            for (var y = 0; y < height; y++)
            {
                var source = rgb.Slice(y * stride, stride);
                for (var x = 0; x < stride; x++)
                {
                    row[x + 1] = (byte)(source[x] - (x >= 3 ? source[x - 3] : 0));
                }

                packed.Write(row);
            }
        }

        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;
        header[9] = 2;
        header[10..].Clear();

        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, pixels.ToArray());
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    /// <summary>Hides a text in a picture. Older texts with one of the same names are left out.</summary>
    /// <param name="replaced">Names of texts that must not stay in the picture.</param>
    /// <exception cref="InvalidDataException">This is not a PNG picture.</exception>
    public static byte[] AddText(ReadOnlySpan<byte> png, string name, string text, params IReadOnlyList<string> replaced)
    {
        const int signature = 8;
        if (png.Length < signature || !png[..signature].SequenceEqual((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            throw new InvalidDataException("This is not a PNG picture.");
        }

        using var result = new MemoryStream();
        result.Write(png[..signature]);
        for (var at = signature; at + 12 <= png.Length;)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(png[at..]);
            if (length > png.Length - at - 12)
            {
                break;
            }

            var type = Encoding.ASCII.GetString(png.Slice(at + 4, 4));
            if (type == "IEND")
            {
                WriteChunk(result, "tEXt"u8, [.. Encoding.Latin1.GetBytes(name), 0, .. Encoding.Latin1.GetBytes(text)]);
                WriteChunk(result, "IEND"u8, []);
                return result.ToArray();
            }

            var data = png.Slice(at + 8, (int)length);
            var isReplaced = type is "tEXt" or "zTXt" or "iTXt" && data.IndexOf((byte)0) is >= 0 and var end && replaced.Contains(Encoding.Latin1.GetString(data[..end]));
            if (!isReplaced)
            {
                result.Write(png.Slice(at, (int)length + 12));
            }

            at += (int)length + 12;
        }

        throw new InvalidDataException("This picture is damaged.");
    }

    private static void WriteChunk(Stream png, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        png.Write(type);
        png.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc(Crc(uint.MaxValue, type), data));
        png.Write(number);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc = CrcTable[(byte)(crc ^ b)] ^ (crc >> 8);
        }

        return crc;
    }
}
