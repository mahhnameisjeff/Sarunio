using Sarunio.Core.Models;

namespace Sarunio.Core.Recall;

/// <param name="ContextSize">Tokens of one text at most.</param>
/// <param name="NeedsPooling">The file does not say how to make one vector of a whole text.</param>
public sealed record EmbeddingOptions(string ModelPath, int ContextSize, bool NeedsPooling = false);

/// <summary>
/// A model that turns text into a vector, so texts about the same thing lie close together whatever their words. Only
/// <see cref="ModelManager"/> loads and disposes one. Failures are reported as <see cref="EngineException"/>.
/// </summary>
public interface IEmbeddingEngine : IAsyncDisposable
{
    /// <summary>False when the engine has ended by itself. It then has to be loaded again.</summary>
    bool IsAlive => true;

    /// <summary>Loads the model to run on the processor, so it takes no GPU memory.</summary>
    Task LoadAsync(EmbeddingOptions options, CancellationToken ct);

    /// <summary>One vector per text, in the same order. Of a text that is too long, only the start counts. Cancelling stops waiting at once.</summary>
    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct);
}

/// <summary>A backend whose engine is an embedding model.</summary>
public interface IEmbeddingBackendFactory : IBackendFactory
{
    IEmbeddingEngine CreateEngine();
}
