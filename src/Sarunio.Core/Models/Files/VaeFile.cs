using System.Text.RegularExpressions;

namespace Sarunio.Core.Models.Files;

/// <summary>
/// Tells a VAE from the other files of an image model, which lie in the same folders. VAEs have so many forms that only a file that
/// is clearly something else is called wrong.
/// </summary>
internal static partial class VaeFile
{
    /// <summary>The list of words that a text encoder knows. No VAE has one.</summary>
    private static readonly string[] Words = ["embed_tokens.weight", "word_embeddings.weight", "token_embd.weight", "token_embedding.weight", "shared.weight"];

    /// <param name="canBeTiny">The model draws with a tiny VAE, which others cannot use.</param>
    /// <returns>What the file is instead, in words; null when it may be a VAE, or when nothing can be told about it.</returns>
    public static string? FindOther(string path, bool canBeTiny)
    {
        try
        {
            return FindOther(ReadNames(path), canBeTiny);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private static string? FindOther(IReadOnlyCollection<string> names, bool canBeTiny)
    {
        // The layers of a LoRA have the names of the model it was made for, so it has to be looked for first.
        if (ImageAddOns.IsAddOn(names))
        {
            return "a LoRA, not a VAE";
        }

        if (ImageModelReader.Describe(names) is { } image)
        {
            // A whole model in one file has a VAE inside.
            return image.HasVae ? null : "a model that draws, not a VAE";
        }

        return names.Any(n => Words.Any(w => n.EndsWith(w, StringComparison.Ordinal))) ? "a text encoder, not a VAE"
            : !canBeTiny && names.Count > 0 && (names.All(n => TinyLayer().IsMatch(n)) || names.Any(n => n.StartsWith("tiny_vae.", StringComparison.Ordinal)))
                ? "only a tiny VAE for quick previews (TAE)"
            : null;
    }

    private static IReadOnlyCollection<string> ReadNames(string path)
    {
        Span<byte> start = stackalloc byte[4];
        using (var file = File.OpenRead(path))
        {
            file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        }

        return start.SequenceEqual("GGUF"u8) ? [.. GgufMetadataReader.Read(path, CancellationToken.None).Tensors.Select(t => t.Name)] : SafetensorsReader.Read(path, CancellationToken.None).Names;
    }

    /// <summary>A tiny VAE is one plain row of layers, which only have numbers. All others have parts with names.</summary>
    [GeneratedRegex(@"^(?:(?:en|de)coder\.)?(?:layers\.)?\d+\.", RegexOptions.CultureInvariant)]
    private static partial Regex TinyLayer();
}
