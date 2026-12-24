using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Sarunio.Core.Models.Files;

/// <summary>Works out what a model file is from its contents, never from its name.</summary>
public static partial class ModelFileInspector
{
    private const uint GgufMagic = 0x46554747;
    private const uint GgmlMagic = 0x67676D6C;
    private const int WhisperHeaderBytes = 48;
    private const string LaterPart = "This is a later part of a split model. Add the first part (…-00001-of-…) instead.";

    /// <summary>File endings worth offering when the user points at a folder.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".gguf", ".bin", ".safetensors", ".onnx"];

    /// <exception cref="InvalidDataException">The file is damaged or incomplete; the message is meant for the user.</exception>
    public static Task<ModelFileInfo> InspectAsync(string path, CancellationToken ct = default) => Task.Run(() => Inspect(path, ct), ct);

    /// <inheritdoc cref="InspectAsync"/>
    /// <remarks>Not for the UI thread.</remarks>
    public static ModelFileInfo Inspect(string path, CancellationToken ct = default)
    {
        path = Path.GetFullPath(path);
        var header = new byte[WhisperHeaderBytes];
        long size;
        int read;
        using (var file = File.OpenRead(path))
        {
            size = file.Length;
            read = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        }

        if (read < 16)
        {
            throw new InvalidDataException("The file is empty or incomplete.");
        }

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (magic == GgufMagic)
        {
            return InspectGguf(path, size, ct);
        }

        if (magic == GgmlMagic && read == header.Length && InspectWhisper(path, size, header) is { } whisper)
        {
            return whisper;
        }

        if (SafetensorsReader.IsSafetensors(header, size))
        {
            return SafetensorsReader.IsLaterPart(path) ? new ModelFileInfo(path, size, ModelFileFormat.Safetensors) { Problem = LaterPart } : InspectSafetensors(path, ct);
        }

        // ONNX is bare protobuf without a signature, so here only the file name says what to expect.
        return path.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase)
            ? new ModelFileInfo(path, size, ModelFileFormat.Onnx) { OnnxInputs = OnnxModelReader.ReadInputNames(path, ct) }
            : new ModelFileInfo(path, size, ModelFileFormat.Unknown);
    }

    private static ModelFileInfo InspectGguf(string path, long size, CancellationToken ct)
    {
        var metadata = GgufMetadataReader.Read(path, ct);
        IReadOnlyList<GgufTensor> tensors = metadata.Tensors;

        var parts = metadata.GetInteger("split.count") ?? 1;
        if (parts > 1)
        {
            if (metadata.GetInteger("split.no") is > 0)
            {
                return new ModelFileInfo(path, size, ModelFileFormat.Gguf) { Problem = LaterPart };
            }

            (tensors, size) = ReadOtherParts(path, size, parts, tensors, ct);
        }

        return GgufModelReader.Describe(path, size, metadata, tensors);
    }

    /// <summary>The other files of a model that is split into parts, as its name says, with the list of them if there has to be one. None for any other file.</summary>
    public static IEnumerable<string> ListOtherParts(string path)
    {
        var name = Path.GetFileName(path);
        if (SafetensorsReader.FindIndex(path) is { } index)
        {
            return SafetensorsReader.ListOtherParts(path).Append(index);
        }

        if (SplitFileName().Match(name) is not { Success: true } match)
        {
            return [];
        }

        // The number of parts is right before the ending.
        var parts = int.Parse(name[^10..^5], CultureInfo.InvariantCulture);
        return Enumerable.Range(2, Math.Max(parts - 1, 0)).Select(part => PartPath(path, match, part, parts));
    }

    /// <summary>For the first part of a model that is split into safetensors files: the list that says which part holds what. Null for any other file.</summary>
    public static string? FindListOfParts(string path) => SafetensorsReader.FindIndex(path);

    private static string PartPath(string firstPath, Match name, long part, long parts) => Path.Combine(Path.GetDirectoryName(firstPath)!,
        string.Create(CultureInfo.InvariantCulture, $"{name.Groups["base"].Value}-{part:D5}-of-{parts:D5}.gguf"));

    private static (IReadOnlyList<GgufTensor> Tensors, long Size) ReadOtherParts(
        string firstPath, long size, long parts, IReadOnlyList<GgufTensor> firstTensors, CancellationToken ct)
    {
        var name = SplitFileName().Match(Path.GetFileName(firstPath));
        if (!name.Success || parts > 99999)
        {
            throw new InvalidDataException("This model is split into parts, but its file name was changed. Restore the original names (…-00001-of-…).");
        }

        var tensors = new List<GgufTensor>(firstTensors);
        for (var part = 2; part <= parts; part++)
        {
            var partPath = PartPath(firstPath, name, part, parts);
            if (!File.Exists(partPath))
            {
                throw new InvalidDataException($"This model has {parts} parts, and {Path.GetFileName(partPath)} is missing from the same folder.");
            }

            size += new FileInfo(partPath).Length;
            tensors.AddRange(GgufMetadataReader.Read(partPath, ct).Tensors);
        }

        return (tensors, size);
    }

    /// <summary>Reads whisper.cpp's header: eleven int32 values after the magic number.</summary>
    private static ModelFileInfo? InspectWhisper(string path, long size, byte[] header)
    {
        int Field(int index) => BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4 + (index * 4)));
        int vocabulary = Field(0), audioContext = Field(1), audioState = Field(2), audioLayers = Field(4),
            textContext = Field(5), textLayers = Field(8), melBands = Field(9), fileType = Field(10);

        // Other ggml tools share the magic number (whisper.cpp's own VAD files, for one).
        if (vocabulary is < 50_000 or > 60_000 || audioContext is < 1 or > 100_000 || audioState is < 64 or > 8192
            || audioLayers is < 1 or > 256 || textContext is < 1 or > 100_000 || textLayers is < 1 or > 256 || melBands is not (80 or 128))
        {
            return null;
        }

        // Multilingual models have the extra language tokens: 51865 entries, or 51866 from large-v3 on.
        var englishOnly = vocabulary < 51865;
        var sizeName = audioLayers switch { 4 => "tiny", 6 => "base", 12 => "small", 24 => "medium", 32 => "large", _ => "custom size" };
        if (audioLayers == 32 && melBands == 128)
        {
            sizeName = textLayers < audioLayers ? "large-v3-turbo" : "large-v3";
        }

        return new ModelFileInfo(path, size, ModelFileFormat.WhisperGgml)
        {
            Role = ModelRole.Stt,
            Family = $"whisper {sizeName}{(englishOnly ? ", English only" : "")}",
            Quantization = GgmlNames.ForFileType(fileType % 1000),
            Whisper = new WhisperModelShape(audioContext, audioState, audioLayers, textContext, textLayers, englishOnly),
        };
    }

    private static ModelFileInfo InspectSafetensors(string path, CancellationToken ct)
    {
        var header = SafetensorsReader.Read(path, ct);
        var info = new ModelFileInfo(path, header.SizeBytes, ModelFileFormat.Safetensors) { Quantization = header.Type };
        if (ImageAddOns.IsAddOn(header.Names))
        {
            return info with
            {
                Problem = ImageAddOns.Problem,
                AddOn = ImageAddOns.IsForImages(header.Names) ? new ImageAddOnShape(ImageAddOns.FindFamily(header.Names, header.WidthOf), header.Words) : null,
            };
        }

        return ImageModelReader.Describe(header.Names, header.WidthOf) is { } image
            ? info with
            {
                Role = ModelRole.Image,
                Family = Images.ImageVersions.Recognize(image with { Title = header.Title }, path).Name,
                Image = image with { Title = header.Title },

                // Its version that takes pictures apart has the names of Z-Image.
                Problem = header.UnreadableForm is { } form ? $"This model is compressed as “{form}”, which the image engine cannot read. Take it in another form, such as GGUF, int8 or bf16."
                    : image.Family == ImageModelFamily.ZImage && header.Config?.Contains("ming_image", StringComparison.Ordinal) == true ? ImageModelReader.OnlyLayers
                    : ImageModelReader.FindProblem(image.Family, header.Names, header.WidthOf),
            }
            : info with { Problem = ImageModelReader.FindProblem(ImageModelFamily.Other, header.Names, header.WidthOf) };
    }

    [GeneratedRegex(@"^(?<base>.+)-00001-of-\d{5}\.gguf$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SplitFileName();
}
