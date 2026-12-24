namespace Sarunio.Core.Models.Files;

/// <summary>
/// What a file says about the text encoder in it. The image engine does not check whether one fits its model: it stops at the
/// first picture, with a message that means nothing to anybody.
/// </summary>
/// <param name="Kinds">What it can be, by the names llama.cpp has for them. Null when the file does not tell.</param>
/// <param name="Width">How many numbers a word has in it; null when the file does not tell.</param>
/// <param name="SeesPictures">It also holds the part that looks at pictures.</param>
/// <param name="HasConnector">It also holds the part that hands the words on to the image model.</param>
internal sealed record TextEncoderFile(IReadOnlyList<string>? Kinds, long? Width, bool SeesPictures, bool HasConnector)
{
    private static readonly string[] Words = ["embed_tokens.weight", "word_embeddings.weight", "token_embd.weight", "shared.weight"];

    /// <returns>Null when nothing can be told about it, such as for a file that is damaged or of another kind.</returns>
    public static TextEncoderFile? Read(string path)
    {
        try
        {
            using (var file = File.OpenRead(path))
            {
                Span<byte> start = stackalloc byte[9];
                if (file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) < start.Length)
                {
                    return null;
                }

                if (!start.StartsWith("GGUF"u8))
                {
                    if (!SafetensorsReader.IsSafetensors(start, file.Length))
                    {
                        return null;
                    }

                    file.Dispose();
                    var header = SafetensorsReader.Read(path, CancellationToken.None);
                    return Describe(header.Names, header.WidthOf, null, null);
                }
            }

            var gguf = GgufMetadataReader.Read(path, CancellationToken.None);
            var kind = gguf.GetString("general.architecture");
            var widths = gguf.Tensors.Where(t => t.Dimensions.Count == 2).DistinctBy(t => t.Name).ToDictionary(t => t.Name, t => t.Dimensions[0]);
            return Describe([.. gguf.Tensors.Select(t => t.Name)], name => widths.TryGetValue(name, out var width) ? width : null, kind, gguf.GetInteger($"{kind}.embedding_length"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <param name="kind">What a GGUF says it is. Those that the image engine makes itself do not say it.</param>
    private static TextEncoderFile Describe(IReadOnlyCollection<string> names, Func<string, long?> widthOf, string? kind, long? width)
    {
        bool Has(string part) => names.Any(n => n.Contains(part, StringComparison.Ordinal));
        var sees = Has("visual.");
        string[]? kinds = kind is not null ? [kind]
            : Has(".linear_attn.") ? ["qwen35"]
            : Has("deepstack_merger_list.") ? ["qwen3vl"]

            // Without its eyes, Qwen3-VL looks like Qwen3.
            : Has("self_attn.q_norm.") && !Has("feedforward_layernorm.") ? ["qwen3", "qwen3vl"]
            : sees ? ["qwen2vl"]
            : null;
        return new TextEncoderFile(kinds, width ?? names.Where(n => Words.Any(w => n.EndsWith(w, StringComparison.Ordinal))).Select(widthOf).FirstOrDefault(w => w is not null), sees,
            Has("text_connector.") || names.Any(n => n.StartsWith("connector.", StringComparison.Ordinal)));
    }
}
