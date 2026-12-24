using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sarunio.Core.Models.Files;

/// <summary>What the header of a safetensors file says, or of all parts of a model that is split.</summary>
/// <param name="SizeBytes">Of the file, or of all parts together.</param>
/// <param name="Names">Of the tensors.</param>
/// <param name="Type">Of most of what is in it; null when it is empty.</param>
/// <param name="Title">What the file calls itself; null when it does not say.</param>
/// <param name="Words">What wakes an add-on up; null when it does not say.</param>
/// <param name="Config">What ComfyUI has to know about the model, as JSON; null for most.</param>
/// <param name="UnreadableForm">What the form is called that its numbers are compressed in, when the image engine cannot read that; null for most.</param>
internal sealed record SafetensorsHeader(
    long SizeBytes, IReadOnlyCollection<string> Names, IReadOnlyDictionary<string, long> InputWidths, string? Type, string? Title, string? Words, string? Config,
    string? UnreadableForm = null)
{
    /// <summary>How many numbers a tensor takes in; null when that is not known.</summary>
    public long? WidthOf(string name) => InputWidths.TryGetValue(name, out var width) ? width : null;
}

/// <summary>Reads the header of a safetensors file: its length, and then JSON.</summary>
internal static partial class SafetensorsReader
{
    /// <summary>The format's own limit, from the safetensors README.</summary>
    private const long MaxHeaderBytes = 100_000_000;

    private const string Ending = ".safetensors";

    /// <param name="start">The first bytes of the file, at least 9.</param>
    public static bool IsSafetensors(ReadOnlySpan<byte> start, long size) =>
        start[8] == '{' && BinaryPrimitives.ReadInt64LittleEndian(start) is > 0 and <= MaxHeaderBytes and var length && length <= size - 8;

    /// <summary>Reads the file, and the other parts when it is the first part of a model that is split.</summary>
    /// <exception cref="InvalidDataException">A file is damaged or incomplete, or a part is missing; the message is meant for the user.</exception>
    public static SafetensorsHeader Read(string path, CancellationToken ct)
    {
        var first = ReadOne(path);
        if (FindIndex(path) is not { } index)
        {
            return first;
        }

        // The engine finds the other parts by this list.
        if (!File.Exists(index))
        {
            throw new InvalidDataException($"This model is split into parts, and the list of them, {Path.GetFileName(index)}, is missing from the same folder. It is on the page you got the model from.");
        }

        var size = first.SizeBytes;
        var names = new HashSet<string>(first.Names, StringComparer.Ordinal);
        var widths = new Dictionary<string, long>(first.InputWidths);
        var form = first.UnreadableForm;
        foreach (var part in ListOtherParts(path))
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(part))
            {
                throw new InvalidDataException($"This model is split into parts, and {Path.GetFileName(part)} is missing from the same folder.");
            }

            var other = ReadOne(part);
            size += other.SizeBytes;
            form ??= other.UnreadableForm;
            names.UnionWith(other.Names);
            foreach (var (name, width) in other.InputWidths)
            {
                widths[name] = width;
            }
        }

        return first with { SizeBytes = size, Names = names, InputWidths = widths, UnreadableForm = form };
    }

    /// <summary>The list of all parts, which lies beside the first part of a model that is split. Null for any other file.</summary>
    public static string? FindIndex(string path) => FirstPart().Match(Path.GetFileName(path)) is { Success: true } name
        ? Path.Combine(Path.GetDirectoryName(path) ?? "", name.Groups["base"].Value + Ending + ".index.json") : null;

    /// <summary>The other files of a model that is split into parts, as the name of the first says. None for any other file.</summary>
    public static IEnumerable<string> ListOtherParts(string path)
    {
        if (FirstPart().Match(Path.GetFileName(path)) is not { Success: true } name)
        {
            return [];
        }

        var count = int.Parse(name.Groups["count"].Value, CultureInfo.InvariantCulture);
        return Enumerable.Range(2, Math.Max(count - 1, 0)).Select(part => Path.Combine(Path.GetDirectoryName(path) ?? "",
            string.Create(CultureInfo.InvariantCulture, $"{name.Groups["base"].Value}-{part:D5}-of-{count:D5}{Ending}")));
    }

    public static bool IsLaterPart(string path) => AnyPart().IsMatch(Path.GetFileName(path)) && !FirstPart().IsMatch(Path.GetFileName(path));

    private static SafetensorsHeader ReadOne(string path)
    {
        byte[] json;
        long size;
        using (var file = File.OpenRead(path))
        {
            size = file.Length;
            var start = new byte[9];
            if (file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) < start.Length || !IsSafetensors(start, size))
            {
                throw new InvalidDataException("This is not a safetensors file, or it is damaged.");
            }

            json = new byte[(int)BinaryPrimitives.ReadInt64LittleEndian(start)];
            file.Position = 8;
            file.ReadExactly(json);
        }

        List<string> names = [];
        var inputWidths = new Dictionary<string, long>();
        var bytes = new Dictionary<string, long>();
        string? title = null;
        string? words = null;
        string? config = null;
        string? form = null;
        long dataEnd = 0;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("__metadata__", out var notes))
            {
                title = notes.TryGetProperty("modelspec.title", out var said) ? said.GetString() : null;
                words = notes.TryGetProperty("modelspec.trigger_phrase", out said) && said.GetString() is { } phrase && !string.IsNullOrWhiteSpace(phrase) ? phrase.Trim() : null;
                config = notes.TryGetProperty("config", out said) ? said.GetString() : null;
            }

            foreach (var tensor in document.RootElement.EnumerateObject().Where(p => p.Name != "__metadata__"))
            {
                names.Add(tensor.Name);

                // Unlike in a GGUF, what a tensor takes in comes last, or before the width and height of what it looks at.
                if (tensor.Value.TryGetProperty("shape", out var shape) && shape.GetArrayLength() is > 0 and var dimensions)
                {
                    inputWidths[tensor.Name] = shape[dimensions == 4 ? 1 : dimensions - 1].GetInt64();
                }

                var place = tensor.Value.GetProperty("data_offsets");
                dataEnd = Math.Max(dataEnd, place[1].GetInt64());
                var type = tensor.Value.GetProperty("dtype").GetString() ?? "";
                bytes[type] = bytes.GetValueOrDefault(type) + place[1].GetInt64() - place[0].GetInt64();
                form ??= FindUnreadableForm(tensor.Name, type);
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("The safetensors header is damaged. Download the file again.", e);
        }

        return dataEnd <= size - 8 - json.Length ? new SafetensorsHeader(size, names, inputWidths, bytes.Count > 0 ? bytes.MaxBy(b => b.Value).Key : null, title, words, config, form)
            : throw new InvalidDataException("The file is shorter than its contents list. The download is probably incomplete.");
    }

    /// <summary>
    /// ComfyUI compresses models in several forms. Of these two the engine leaves out the scales, without a word (its
    /// safetensors_io.cpp). It knows the others: int8, and those with four bits that are called "convrot" and "w4a8".
    /// </summary>
    private static string? FindUnreadableForm(string tensor, string type) =>
        tensor.EndsWith(".weight_scale_2", StringComparison.Ordinal) ? "nvfp4"
        : type == "U8" && tensor.EndsWith(".weight_scale", StringComparison.Ordinal) ? "mxfp8"
        : null;

    [GeneratedRegex(@"^(?<base>.+)-00001-of-(?<count>\d{5})\.safetensors$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FirstPart();

    [GeneratedRegex(@"-\d{5}-of-\d{5}\.safetensors$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnyPart();
}
