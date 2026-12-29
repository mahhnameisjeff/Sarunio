namespace Sarunio.Drawing;

/// <summary>What the app and its drawing program say to each other. This file is part of both.</summary>
internal enum MessageKind : byte
{
    /// <summary>
    /// To the program: the folder of the library, the folder with libraries of AMD's toolkit and the name of the card to use with
    /// it, both empty for Vulkan, then the options of the model.
    /// </summary>
    Load,

    /// <summary>To the program: the options of a picture.</summary>
    Draw,

    /// <summary>The model can draw.</summary>
    Loaded,

    /// <summary>How much of the picture is done, from 0 to 1.</summary>
    Progress,

    /// <summary>The picture.</summary>
    Drawn,

    /// <summary>Whether memory ran out, then what the library says. The program goes on.</summary>
    Failed,
}

/// <param name="Pixels">Red, green and blue of each pixel, row by row from the top.</param>
internal sealed record Picture(int Width, int Height, byte[] Pixels)
{
    /// <summary>Takes away the fourth value of each pixel, which says how much of it is there. White shows where there is nothing.</summary>
    public static byte[] OnWhite(ReadOnlySpan<byte> pixels)
    {
        var result = new byte[pixels.Length / 4 * 3];
        for (int from = 0, to = 0; to < result.Length; from += 4, to += 3)
        {
            var there = pixels[from + 3];
            for (var i = 0; i < 3; i++)
            {
                result[to + i] = (byte)(((pixels[from + i] * there) + (255 * (255 - there)) + 127) / 255);
            }
        }

        return result;
    }
}

/// <summary>A LoRA file, which changes how the model draws.</summary>
internal sealed record AddOn(string Path, double Strength);

/// <summary>
/// Options go by the names stable-diffusion.cpp gives them (docs/guides/c_api.md there), so the program need not know what
/// they mean. A value is a text, a whole number, a number, a yes or no, a picture, or a list of numbers, pictures or add-ons.
/// </summary>
internal static class Protocol
{
    /// <summary>What the program is started with, so that somebody who opens it by hand is told what it is.</summary>
    public const string Start = "--for-sarunio";

    private const int LargestSide = 8192;

    private enum ValueKind : byte
    {
        Text,
        Whole,
        Number,
        YesNo,
        Picture,
        Pictures,
        AddOns,
        Numbers,
    }

    public static void WriteOptions(this BinaryWriter writer, IReadOnlyDictionary<string, object> options)
    {
        writer.Write(options.Count);
        foreach (var (name, value) in options)
        {
            writer.Write(name);
            switch (value)
            {
                case string text:
                    writer.Write((byte)ValueKind.Text);
                    writer.Write(text);
                    break;
                case long whole:
                    writer.Write((byte)ValueKind.Whole);
                    writer.Write(whole);
                    break;
                case double number:
                    writer.Write((byte)ValueKind.Number);
                    writer.Write(number);
                    break;
                case bool yes:
                    writer.Write((byte)ValueKind.YesNo);
                    writer.Write(yes);
                    break;
                case Picture picture:
                    writer.Write((byte)ValueKind.Picture);
                    writer.WritePicture(picture);
                    break;
                case IReadOnlyList<Picture> pictures:
                    writer.Write((byte)ValueKind.Pictures);
                    writer.Write(pictures.Count);
                    foreach (var picture in pictures)
                    {
                        writer.WritePicture(picture);
                    }

                    break;
                case IReadOnlyList<double> numbers:
                    writer.Write((byte)ValueKind.Numbers);
                    writer.Write(numbers.Count);
                    foreach (var number in numbers)
                    {
                        writer.Write(number);
                    }

                    break;
                case IReadOnlyList<AddOn> addOns:
                    writer.Write((byte)ValueKind.AddOns);
                    writer.Write(addOns.Count);
                    foreach (var (path, strength) in addOns)
                    {
                        writer.Write(path);
                        writer.Write(strength);
                    }

                    break;
                default:
                    throw new ArgumentException($"The option '{name}' has a value of the type {value.GetType().Name}, which has no place here.", nameof(options));
            }
        }
    }

    public static Dictionary<string, object> ReadOptions(this BinaryReader reader)
    {
        var options = new Dictionary<string, object>();
        for (var left = reader.ReadInt32(); left > 0; left--)
        {
            var name = reader.ReadString();
            options[name] = (ValueKind)reader.ReadByte() switch
            {
                ValueKind.Text => reader.ReadString(),
                ValueKind.Whole => reader.ReadInt64(),
                ValueKind.Number => reader.ReadDouble(),
                ValueKind.YesNo => reader.ReadBoolean(),
                ValueKind.Picture => reader.ReadPicture(),
                ValueKind.Pictures => ReadPictures(reader),
                ValueKind.AddOns => ReadAddOns(reader),
                ValueKind.Numbers => ReadNumbers(reader),
                var other => throw new InvalidDataException($"The option '{name}' has a value of the unknown kind {other}."),
            };
        }

        return options;
    }

    /// <summary>Finds a card in the list of the library, which has lines like "ROCm0", a tab, and "AMD Radeon Graphics".</summary>
    /// <returns>What the library calls it, or null.</returns>
    public static string? FindRocmDevice(string list, string card) => list.Split('\n', StringSplitOptions.TrimEntries).Select(line => line.Split('\t', 2, StringSplitOptions.TrimEntries))
        .FirstOrDefault(parts => parts.Length == 2 && parts[0].StartsWith("ROCm", StringComparison.OrdinalIgnoreCase) && string.Equals(parts[1], card, StringComparison.OrdinalIgnoreCase))?[0];

    /// <summary>Whether the library says, in one of its many ways, that memory ran out.</summary>
    public static bool IsAboutMemory(string text) => text.Split('\n').Any(line =>
        line.Contains("OutOfDeviceMemory", StringComparison.OrdinalIgnoreCase) || line.Contains("out of memory", StringComparison.OrdinalIgnoreCase)
        || (line.Contains("alloc", StringComparison.OrdinalIgnoreCase) && line.Contains("fail", StringComparison.OrdinalIgnoreCase)));

    public static void WritePicture(this BinaryWriter writer, Picture picture)
    {
        writer.Write(picture.Width);
        writer.Write(picture.Height);
        writer.Write(picture.Pixels);
    }

    public static Picture ReadPicture(this BinaryReader reader)
    {
        var (width, height) = (reader.ReadInt32(), reader.ReadInt32());
        if (width is < 1 or > LargestSide || height is < 1 or > LargestSide)
        {
            throw new InvalidDataException($"A picture cannot have {width} x {height} pixels.");
        }

        var pixels = reader.ReadBytes(width * height * 3);
        return pixels.Length == width * height * 3 ? new Picture(width, height, pixels) : throw new EndOfStreamException();
    }

    private static double[] ReadNumbers(BinaryReader reader)
    {
        var numbers = new double[reader.ReadInt32()];
        for (var i = 0; i < numbers.Length; i++)
        {
            numbers[i] = reader.ReadDouble();
        }

        return numbers;
    }

    private static AddOn[] ReadAddOns(BinaryReader reader)
    {
        var addOns = new AddOn[reader.ReadInt32()];
        for (var i = 0; i < addOns.Length; i++)
        {
            addOns[i] = new AddOn(reader.ReadString(), reader.ReadDouble());
        }

        return addOns;
    }

    private static Picture[] ReadPictures(BinaryReader reader)
    {
        var pictures = new Picture[reader.ReadInt32()];
        for (var i = 0; i < pictures.Length; i++)
        {
            pictures[i] = reader.ReadPicture();
        }

        return pictures;
    }
}
