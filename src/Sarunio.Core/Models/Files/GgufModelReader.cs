using System.Globalization;
using System.Text.RegularExpressions;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Models.Files;

/// <summary>Turns a GGUF header into a description of the model: its role and what decides its memory use.</summary>
internal static partial class GgufModelReader
{
    /// <summary>
    /// Models that remember only a sliding window in most layers, for files that do not state the pattern.
    /// Every Nth layer sees the whole context. Values are llama.cpp's load_swa_pattern defaults (2026-12-19).
    /// A model missing here is treated as having no window, which can only overestimate its memory use.
    /// </summary>
    private static readonly Dictionary<string, (int Period, bool FullLayerFirst)> SlidingWindowDefaults = new(StringComparer.Ordinal)
    {
        ["afmoe"] = (4, false), ["cohere2"] = (4, false), ["cohere2moe"] = (4, true), ["exaone-moe"] = (4, false),
        ["exaone4"] = (4, false), ["gemma2"] = (2, false), ["gemma3"] = (6, false), ["gemma3n"] = (5, false),
        ["gpt-oss"] = (2, false), ["llama4"] = (4, false), ["olmo2"] = (4, false), ["plamo3"] = (8, false),
        ["smallthinker"] = (4, true),
    };

    public static ModelFileInfo Describe(string path, long size, GgufMetadata metadata, IReadOnlyList<GgufTensor> tensors)
    {
        var architecture = metadata.GetString("general.architecture");
        var names = tensors.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var info = new ModelFileInfo(path, size, ModelFileFormat.Gguf)
        {
            Family = architecture,
            Quantization = GgmlNames.ForFileType(metadata.GetInteger("general.file_type")) ?? GgmlNames.ForTensors(tensors),
        };

        if (FindProblem(metadata, architecture, names) is { } problem)
        {
            return info with { Problem = problem };
        }

        // Layers that look at a part of a picture have its width and height before what they take in.
        long? WidthOf(string name) => tensors.First(t => t.Name == name).Dimensions switch { [_, _, var width, _] => width, [var width, ..] => width, _ => null };
        if (ImageModelReader.Describe(names, WidthOf) is { } image)
        {
            image = image with { Title = metadata.GetString("general.name") };
            return info with { Role = ModelRole.Image, Family = Images.ImageVersions.Recognize(image, path).Name, Image = image, Problem = ImageModelReader.FindProblem(image.Family, names, WidthOf) };
        }

        if (ImageModelReader.FindProblem(ImageModelFamily.Other, names, WidthOf) is { } unfit)
        {
            return info with { Problem = unfit };
        }

        if (architecture is null)
        {
            return info;
        }

        // Text models that end in one vector per text instead of words. Not every file of an older kind says how it does that.
        var pooling = metadata.GetInteger($"{architecture}.pooling_type");
        if (pooling is not null || EmbeddingArchitecture().IsMatch(architecture))
        {
            const int none = 0, rank = 4;
            return info with
            {
                Role = ModelRole.Embedding,
                Problem = pooling == rank ? "This model puts search results in order. Remembering by meaning needs an embedding model instead." : null,
                Embedding = new EmbeddingModelShape((int)Math.Clamp(metadata.GetInteger($"{architecture}.context_length") ?? 512, 1, int.MaxValue), pooling is not (null or none),
                    Recall.SearchWords.For(metadata.GetString("general.name"), metadata.GetString("general.basename"), architecture, Path.GetFileNameWithoutExtension(path))),
            };
        }

        if (architecture == AudioModelReader.Architecture)
        {
            return AudioModelReader.Describe(info, metadata);
        }

        if (architecture.Contains("tts", StringComparison.Ordinal) || architecture.StartsWith("kokoro", StringComparison.Ordinal))
        {
            return info with { Role = ModelRole.Tts };
        }

        try
        {
            return ReadChat(path, metadata, architecture, tensors) is { } chat
                ? info with { Role = ModelRole.Chat, Chat = chat, Advice = (metadata.GetNumber("general.sampling.temp"), metadata.GetNumber("general.sampling.penalty_repeat")) }
                : info;
        }
        catch (OverflowException e)
        {
            throw new InvalidDataException("The GGUF header is damaged. Download the file again.", e);
        }
    }

    private static string? FindProblem(GgufMetadata metadata, string? architecture, IReadOnlySet<string> names)
    {
        var type = metadata.GetString("general.type");
        if (type == "adapter" || ImageAddOns.IsAddOn(names))
        {
            return ImageAddOns.Problem;
        }

        if (type == "mmproj" || architecture == "clip")
        {
            return "This is the vision add-on (mmproj) of a chat model. Add the chat model itself instead.";
        }

        if (type is "imatrix" or "vocab")
        {
            return $"This is a {type} helper file, not a model.";
        }

        if (architecture is not null && architecture.EndsWith("-tokenizer", StringComparison.Ordinal))
        {
            return "This is a helper file for a voice model. It cannot be used on its own.";
        }

        return null;
    }

    /// <returns>Null when the file is not a text model llama.cpp could chat with.</returns>
    private static ChatModelShape? ReadChat(string path, GgufMetadata metadata, string architecture, IReadOnlyList<GgufTensor> tensors)
    {
        var embeddings = tensors.FirstOrDefault(t => t.Name == "token_embd.weight");
        var blockCount = metadata.GetInteger($"{architecture}.block_count") ?? 0;
        var embeddingLength = metadata.GetInteger($"{architecture}.embedding_length") ?? 0;
        if (embeddings is not { Dimensions.Count: >= 2 } || blockCount is <= 0 or > 10_000 || embeddingLength <= 0)
        {
            return null;
        }

        var layerWeights = new long[blockCount];
        var layerExperts = new long[blockCount];
        long inputBytes = 0, outputBytes = 0;
        foreach (var tensor in tensors)
        {
            if (TryGetBlock(tensor.Name, out var block) && block < blockCount)
            {
                layerWeights[block] += tensor.SizeBytes;
                layerExperts[block] += ExpertTensor().IsMatch(tensor.Name) ? tensor.SizeBytes : 0;
            }
            else if (tensor.Name.StartsWith("token_embd", StringComparison.Ordinal) || tensor.Name.StartsWith("per_layer_token_embd", StringComparison.Ordinal))
            {
                inputBytes += tensor.SizeBytes;
            }
            else
            {
                outputBytes += tensor.SizeBytes;
            }
        }

        if (layerWeights[0] == 0)
        {
            return null;
        }

        // Without an output matrix the model reuses its embeddings, and llama.cpp puts a second copy on the GPU.
        if (tensors.All(t => t.Name != "output.weight"))
        {
            outputBytes += embeddings.SizeBytes;
        }

        return checked(new ChatModelShape(
            ReadLayers(metadata, architecture, layerWeights, layerExperts, embeddingLength),
            inputBytes,
            outputBytes,
            (int)embeddingLength,
            (int)(metadata.GetIntegers($"{architecture}.feed_forward_length")?.DefaultIfEmpty().Max()
                ?? metadata.GetInteger($"{architecture}.feed_forward_length") ?? (4 * embeddingLength)),
            (int)(metadata.GetIntegers($"{architecture}.attention.head_count")?.DefaultIfEmpty().Max()
                ?? metadata.GetInteger($"{architecture}.attention.head_count") ?? 0),
            (int)Math.Min(metadata.GetInteger($"{architecture}.context_length") ?? 4096, int.MaxValue))
        {
            Thinking = ThinkingReader.Recognize(metadata.GetString("tokenizer.chat_template"),
                metadata.GetString("general.name"), metadata.GetString("general.basename"), metadata.GetString("general.finetune")),

            // An empty template is the same as none, also for the engine.
            HasTemplate = !string.IsNullOrWhiteSpace(metadata.GetString("tokenizer.chat_template")),
            Format = ChatFormat.Find(metadata.KnownWords, metadata.GetString("general.name"), metadata.GetString("general.basename"), Path.GetFileNameWithoutExtension(path)),

            LargestExpertBytes = tensors.Where(t => ExpertTensor().IsMatch(t.Name)).Select(t => t.SizeBytes).DefaultIfEmpty().Max(),

            // Tables with something about each word for each layer are large and make a model no wiser, so its name does not count them.
            ParameterCount = tensors.Where(t => !t.Name.StartsWith("per_layer_token_embd", StringComparison.Ordinal))
                .Sum(t => t.Dimensions.Aggregate(1L, (product, length) => checked(product * length))),
        });
    }

    /// <summary>Kinds of model that never write anything.</summary>
    [GeneratedRegex("bert|embed|^t5encoder$")]
    private static partial Regex EmbeddingArchitecture();

    /// <summary>The names llama.cpp itself looks for when experts are to stay in RAM.</summary>
    [GeneratedRegex(@"\.ffn_(up|down|gate|gate_up)_(ch|)exps")]
    private static partial Regex ExpertTensor();

    private static ChatModelLayer[] ReadLayers(GgufMetadata metadata, string architecture, long[] weights, long[] experts, long embeddingLength)
    {
        long? Value(string key) => metadata.GetInteger($"{architecture}.{key}");
        IReadOnlyList<long>? List(string key) => metadata.GetIntegers($"{architecture}.{key}");
        long PerLayer(string key, int layer, long fallback) =>
            List(key) is { } list ? (layer < list.Count ? list[layer] : fallback) : Value(key) ?? fallback;

        var window = Value("attention.sliding_window") is > 0 and <= int.MaxValue and var w ? (int?)w : null;
        var windowPattern = List("attention.sliding_window_pattern");
        var (period, fullLayerFirst) = SlidingWindowDefaults.GetValueOrDefault(architecture);
        if (Value("attention.sliding_window_pattern") is > 0 and <= int.MaxValue and var statedPeriod)
        {
            period = (int)statedPeriod;
        }

        bool HasWindow(int layer) => window is not null && (windowPattern is not null
            ? layer < windowPattern.Count && windowPattern[layer] != 0
            : period > 0 && (fullLayerFirst ? layer % period != 0 : layer % period != period - 1));

        // Mamba-like layers keep a state of fixed size instead of a cache that grows with the context.
        long convolution = Value("ssm.conv_kernel") ?? 0, inner = Value("ssm.inner_size") ?? 0,
            state = Value("ssm.state_size") ?? 0, groups = Value("ssm.group_count") ?? 0;
        var recurrentBytes = checked(sizeof(float)
            * ((Math.Max(0, convolution - 1) * (inner + (2 * groups * state))) + (state * inner)));
        var recurrentLayers = List("attention.recurrent_layers");
        var attentionInterval = Value("full_attention_interval") ?? 0;

        var layers = new ChatModelLayer[weights.Length];
        var firstSharedLayer = weights.Length - (Value("attention.shared_kv_layers") ?? 0);
        for (var i = 0; i < layers.Length; i++)
        {
            var heads = PerLayer("attention.head_count", i, 0);
            var cacheHeads = PerLayer("attention.head_count_kv", i, heads);
            var recurrentOnly = recurrentLayers is not null ? i < recurrentLayers.Count && recurrentLayers[i] != 0
                : attentionInterval > 0 && (i + 1) % attentionInterval != 0;
            var hasWindow = HasWindow(i);

            var headLength = embeddingLength / Math.Max(1, heads);
            var keyLength = Value("attention.key_length") ?? headLength;
            var valueLength = Value("attention.value_length") ?? headLength;
            if (hasWindow)
            {
                keyLength = Value("attention.key_length_swa") ?? keyLength;
                valueLength = Value("attention.value_length_swa") ?? valueLength;
            }

            var sharesCache = i >= firstSharedLayer;
            var alwaysRecurrent = recurrentLayers is null && attentionInterval == 0;
            layers[i] = checked(new ChatModelLayer(
                weights[i],
                recurrentOnly || sharesCache ? 0 : cacheHeads * (keyLength + valueLength),
                hasWindow ? window : null,
                recurrentOnly || alwaysRecurrent ? recurrentBytes : 0,
                experts[i]));
        }

        return layers;
    }

    /// <summary>Reads the layer number from names like "blk.12.attn_k.weight".</summary>
    private static bool TryGetBlock(string tensorName, out int block)
    {
        block = 0;
        if (!tensorName.StartsWith("blk.", StringComparison.Ordinal))
        {
            return false;
        }

        var end = tensorName.IndexOf('.', 4);
        return end > 4 && int.TryParse(tensorName.AsSpan(4, end - 4), NumberStyles.None, CultureInfo.InvariantCulture, out block);
    }
}
