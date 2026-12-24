using System.Text.Json;
using System.Text.Json.Serialization;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Models;

/// <summary>One model in the library, as stored in models.json.</summary>
public sealed record ModelEntry
{
    public required string Id { get; init; }

    public required ModelRole Role { get; init; }

    /// <summary>Id of the engine that runs it; see <see cref="BackendRegistry"/>.</summary>
    public required string Backend { get; init; }

    public required ModelSource Source { get; init; }

    public ModelSettings Settings { get; init; } = new();

    /// <summary>Only chat models have one.</summary>
    public SamplerSettings? Sampler { get; init; }

    /// <summary>Only image models have one, and only once the user changed something.</summary>
    public ImageSettings? Image { get; init; }

    /// <summary>
    /// Compares what would be stored. The usual comparison of records takes two equal lists of engine settings for
    /// different, which would reload a model for nothing.
    /// </summary>
    public bool IsSameAs(ModelEntry other) => ReferenceEquals(this, other) || JsonStore.Serialize(this) == JsonStore.Serialize(other);

    /// <summary>Full paths of the model file and of the files its engine settings name, such as a VAE.</summary>
    public IEnumerable<string> ListFiles() => (Settings.EngineSettings?.Values ?? Enumerable.Empty<JsonElement>())
        .Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() : null).Prepend(Source.Path).Concat((Settings.AddOns ?? []).Select(a => a.Path))
        .OfType<string>().Where(Path.IsPathFullyQualified).Select(Path.GetFullPath);
}

public sealed record ModelSource
{
    public required ModelSourceKind Kind { get; init; }

    /// <summary>Full path of the model file, or null for a built-in model. In models.json it may be relative to the data folder.</summary>
    public string? Path { get; init; }
}

/// <summary>How a model is loaded. Settings that do not apply to a role are left at their defaults.</summary>
public sealed record ModelSettings
{
    /// <summary>Tokens of conversation the model can see; null uses the app's default.</summary>
    public int? ContextSize { get; init; }

    public GpuLayers GpuLayers { get; init; }

    public bool FlashAttention { get; init; } = true;

    /// <summary>Smaller types save VRAM but are unreliable on some AMD cards, so F16 is the default.</summary>
    public KvCacheType KvCacheType { get; init; }

    /// <summary>Language a speech recognition model listens for: a two-letter code, or "auto". Null means English.</summary>
    public string? Language { get; init; }

    /// <summary>
    /// How long a chat model may think before it answers. The thoughts are never shown or spoken, only waited
    /// for. Null for what suits the model; see <see cref="ThinkingTokensFor"/>.
    /// </summary>
    public int? ThinkingTokens { get; init; }

    /// <summary>
    /// For a model made of experts: in how many layers, from the first, the experts stay in RAM. Null for as few as
    /// needed to fit.
    /// </summary>
    public int? ExpertLayersInRam { get; init; }

    /// <summary>
    /// More options for the program that runs a chat model, as on its command line; null for none. The engine passes on only
    /// those it knows to be harmless, see <see cref="IBackendFactory.FindProblem"/>.
    /// </summary>
    public string? EngineArguments { get; init; }

    /// <summary>LoRA files an image model draws with; null when there are none.</summary>
    public IReadOnlyList<Files.ImageAddOn>? AddOns { get; init; }

    /// <summary>Settings only a particular engine knows. Kept as they are when the file is saved.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? EngineSettings { get; init; }

    /// <summary>
    /// What a model that always thinks first gets. It answers badly when it is cut off at once, and more is a long wait in a
    /// conversation.
    /// </summary>
    public const int ShortThoughts = 200;

    /// <summary>How long a model may think: what the user chose, else only as long as one needs that cannot do without.</summary>
    /// <param name="model">Null when nothing is known about it.</param>
    public int ThinkingTokensFor(ChatModelShape? model) =>
        Math.Max(0, ThinkingTokens ?? (model?.Thinking == ThinkingHabit.Always ? ShortThoughts : 0));

    /// <summary>The same with another value for one of the <see cref="EngineSettings"/>; null takes it away.</summary>
    public ModelSettings WithEngineSetting(string name, JsonElement? value)
    {
        var changed = new Dictionary<string, JsonElement>(EngineSettings ?? []);
        changed.Remove(name);
        if (value is { } given)
        {
            changed[name] = given;
        }

        return this with { EngineSettings = changed.Count > 0 ? changed : null };
    }
}

public enum KvCacheType
{
    F16,
    Q8_0,
    Q4_0,
}

/// <summary>How many layers go on the GPU; "auto" in JSON means as many as fit.</summary>
/// <param name="Count">Null for automatic.</param>
[JsonConverter(typeof(GpuLayersConverter))]
public readonly record struct GpuLayers(int? Count)
{
    public override string ToString() => Count?.ToString() ?? "auto";
}

internal sealed class GpuLayersConverter : JsonConverter<GpuLayers>
{
    public override GpuLayers Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.String when reader.ValueTextEquals("auto") => default,
        JsonTokenType.Number when reader.TryGetInt32(out var count) && count >= 0 => new GpuLayers(count),
        _ => throw new JsonException("gpuLayers must be \"auto\" or a whole number from 0."),
    };

    public override void Write(Utf8JsonWriter writer, GpuLayers value, JsonSerializerOptions options)
    {
        if (value.Count is { } count)
        {
            writer.WriteNumberValue(count);
        }
        else
        {
            writer.WriteStringValue("auto");
        }
    }
}
