using System.Buffers.Binary;
using System.IO.Compression;

namespace Sarunio.Core.Images;

/// <summary>A picture as three bytes per pixel, row by row from the top, without gaps.</summary>
public sealed record RgbPicture
{
    public RgbPicture(int width, int height, byte[] pixels)
    {
        if (width <= 0 || height <= 0 || pixels.Length != (long)width * height * 3)
        {
            throw new ArgumentException($"{pixels.Length} bytes are not a picture of {width} x {height}.", nameof(pixels));
        }

        (Width, Height, Pixels) = (width, height, pixels);
    }

    public int Width { get; }

    public int Height { get; }

    public byte[] Pixels { get; }

    /// <summary>
    /// Fills exactly the given size: scaled until it covers it, then cut evenly at the sides that stick out, so nothing is
    /// stretched. The middle, where a portrait has its face, stays.
    /// </summary>
    public RgbPicture Cover(int width, int height)
    {
        if (width == Width && height == Height)
        {
            return this;
        }

        var scale = Math.Max((double)width / Width, (double)height / Height);
        var (left, top) = (((Width * scale) - width) / 2, ((Height * scale) - height) / 2);
        var pixels = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            var sourceY = Math.Clamp(((y + 0.5 + top) / scale) - 0.5, 0, Height - 1);
            var (y0, fy) = ((int)sourceY, sourceY - (int)sourceY);
            var y1 = Math.Min(y0 + 1, Height - 1);
            for (var x = 0; x < width; x++)
            {
                var sourceX = Math.Clamp(((x + 0.5 + left) / scale) - 0.5, 0, Width - 1);
                var (x0, fx) = ((int)sourceX, sourceX - (int)sourceX);
                var x1 = Math.Min(x0 + 1, Width - 1);
                for (var c = 0; c < 3; c++)
                {
                    double At(int px, int py) => Pixels[(((py * Width) + px) * 3) + c];
                    var value = (At(x0, y0) * (1 - fx) * (1 - fy)) + (At(x1, y0) * fx * (1 - fy)) + (At(x0, y1) * (1 - fx) * fy) + (At(x1, y1) * fx * fy);
                    pixels[(((y * width) + x) * 3) + c] = (byte)Math.Round(value);
                }
            }
        }

        return new RgbPicture(width, height, pixels);
    }

    /// <summary>Reads a PNG file, as the app and most programs write them: 8 or 16 bits, any colour type, not interlaced.</summary>
    /// <exception cref="InvalidDataException">It is not such a PNG, or it is damaged.</exception>
    public static RgbPicture FromPng(ReadOnlySpan<byte> png)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (!png.StartsWith(signature))
        {
            throw new InvalidDataException("This is not a PNG picture.");
        }

        int width = 0, height = 0, depth = 0, type = 0;
        byte[] palette = [];
        var packed = new MemoryStream();
        for (var at = 8; at + 12 <= png.Length;)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png[at..]);
            if (length < 0 || at + 12 + length > png.Length)
            {
                throw new InvalidDataException("The PNG picture is incomplete.");
            }

            var kind = System.Text.Encoding.ASCII.GetString(png.Slice(at + 4, 4));
            var data = png.Slice(at + 8, length);
            switch (kind)
            {
                case "IHDR":
                    (width, height, depth, type) = ((int)BinaryPrimitives.ReadUInt32BigEndian(data), (int)BinaryPrimitives.ReadUInt32BigEndian(data[4..]), data[8], data[9]);
                    if (data[12] != 0)
                    {
                        throw new InvalidDataException("Interlaced PNG pictures cannot be read here.");
                    }

                    break;
                case "PLTE":
                    palette = data.ToArray();
                    break;
                case "IDAT":
                    packed.Write(data);
                    break;
            }

            if (kind == "IEND")
            {
                break;
            }

            at += 12 + length;
        }

        var channels = type switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        if (width <= 0 || height <= 0 || channels == 0 || depth is not (8 or 16) || (long)width * height > 64_000_000 || (type == 3 && depth != 8))
        {
            throw new InvalidDataException("This kind of PNG picture cannot be read here.");
        }

        var bytesPerPixel = channels * depth / 8;
        var stride = width * bytesPerPixel;
        var raw = new byte[(stride + 1) * height];
        packed.Position = 0;
        using (var inflate = new ZLibStream(packed, CompressionMode.Decompress))
        {
            inflate.ReadExactly(raw);
        }

        var rows = Unfilter(raw, stride, height, bytesPerPixel);
        var pixels = new byte[width * height * 3];
        for (var i = 0; i < width * height; i++)
        {
            byte Sample(int channel) => rows[(i * bytesPerPixel) + (channel * depth / 8)];
            var (r, g, b) = type switch
            {
                0 or 4 => (Sample(0), Sample(0), Sample(0)),
                3 when Sample(0) * 3 + 2 < palette.Length => (palette[Sample(0) * 3], palette[(Sample(0) * 3) + 1], palette[(Sample(0) * 3) + 2]),
                3 => throw new InvalidDataException("The PNG picture is damaged."),
                _ => (Sample(0), Sample(1), Sample(2)),
            };
            (pixels[i * 3], pixels[(i * 3) + 1], pixels[(i * 3) + 2]) = (r, g, b);
        }

        return new RgbPicture(width, height, pixels);
    }

    /// <summary>Undoes the filter in front of each row.</summary>
    private static byte[] Unfilter(byte[] raw, int stride, int height, int bytesPerPixel)
    {
        var rows = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            var filter = raw[y * (stride + 1)];
            for (var x = 0; x < stride; x++)
            {
                int value = raw[(y * (stride + 1)) + 1 + x];
                int left = x >= bytesPerPixel ? rows[(y * stride) + x - bytesPerPixel] : 0;
                int up = y > 0 ? rows[((y - 1) * stride) + x] : 0;
                int upLeft = x >= bytesPerPixel && y > 0 ? rows[((y - 1) * stride) + x - bytesPerPixel] : 0;
                rows[(y * stride) + x] = (byte)(filter switch
                {
                    0 => value,
                    1 => value + left,
                    2 => value + up,
                    3 => value + ((left + up) / 2),
                    4 => value + Paeth(left, up, upLeft),
                    _ => throw new InvalidDataException("The PNG picture is damaged."),
                });
            }
        }

        return rows;
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var (pa, pb, pc) = (Math.Abs(p - a), Math.Abs(p - b), Math.Abs(p - c));
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
