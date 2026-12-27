using Sarunio.Core.Models;

namespace Sarunio.Core.Llm;

public enum ChatRole
{
    System,
    User,
    Assistant,
}

/// <summary>One of the characters in a scene, with the name they had then.</summary>
public sealed record Participant(string Id, string Name);

public sealed record ChatMessage(ChatRole Role, string Text)
{
    /// <summary>Which character said it, in a scene with several of them; null for the user and in a conversation with one.</summary>
    public Participant? By { get; init; }
}

/// <param name="GpuLayers">Layers to put on the GPU, already decided; 0 runs everything on the processor.</param>
/// <param name="Gpu">The GPU to use, or null to run on the processor.</param>
public sealed record LlmOptions(string ModelPath, ModelSettings Settings, int ContextSize, int GpuLayers, GpuInfo? Gpu)
{
    /// <summary>For a model made of experts: in how many layers, from the first, the experts stay in RAM.</summary>
    public int ExpertLayersInRam { get; init; }

    /// <summary>How long it may think before an answer, already decided; see <see cref="ModelSettings.ThinkingTokensFor"/>.</summary>
    public int ThinkingTokens { get; init; }

    /// <summary>What suits the model when its file has no chat template, or one that the engine cannot read. Null when that is not known.</summary>
    public ChatFormat? Format { get; init; }

    /// <summary>The file has no chat template, so <see cref="Format"/> counts from the start.</summary>
    public bool NeedsFormat { get; init; }

    /// <summary>True when the processor has next to nothing to do, so its cores can be left to the voice.</summary>
    public bool IsEntirelyOnGpu { get; init; }

    /// <summary>
    /// RAM for copies of what the model has read; 0 for none. Notes and other jobs behind the scenes take the place of the
    /// conversation, which then has to be read again from its first word unless there is a copy.
    /// </summary>
    public long ConversationCopyBytes { get; init; }
}

/// <summary>
/// A chat model that can be loaded and talked to. Only <see cref="ModelManager"/> loads and disposes one.
/// Failures are reported as <see cref="EngineException"/>.
/// </summary>
public interface ILlmEngine : IAsyncDisposable
{
    /// <summary>False when the engine has ended by itself, for example after a driver problem. It then has to be loaded again.</summary>
    bool IsAlive => true;

    Task LoadAsync(LlmOptions options, CancellationToken ct);

    /// <summary>Streams the reply in small pieces, without thoughts and marks; see <see cref="TurnMarkers"/>. Cancelling stops the model right away.</summary>
    IAsyncEnumerable<string> StreamReplyAsync(IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, CancellationToken ct);

    /// <summary>Writes one complete answer that matches a JSON schema. An answer that hit the length limit may be cut off.</summary>
    Task<string> WriteJsonAsync(IReadOnlyList<ChatMessage> messages, string schema, SamplerSettings sampler, CancellationToken ct);

    Task<int> CountTokensAsync(string text, CancellationToken ct);
}

/// <summary>A backend whose engine is a chat model.</summary>
public interface ILlmBackendFactory : IBackendFactory
{
    ILlmEngine CreateEngine();
}
