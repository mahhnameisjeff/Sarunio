using Sarunio.Core;
using Sarunio.Core.Models;
using Sarunio.Core.Recall;

namespace Sarunio.Backends.LlamaServer;

/// <summary>Embedding models (GGUF) through a second llama-server process, on the processor.</summary>
public sealed class LlamaServerEmbeddingBackend : IEmbeddingBackendFactory
{
    public ModelRole Role => ModelRole.Embedding;

    public string Id => "llama-server";

    public string DisplayName => "llama.cpp server";

    public IReadOnlyList<ModelSourceKind> SourceKinds { get; } = [ModelSourceKind.File];

    public string FileTypes => "GGUF embedding models (.gguf)";

    public bool UsesGpu => false;

    public bool CanLoad(ModelFileInfo file) => file is { Format: ModelFileFormat.Gguf, Role: ModelRole.Embedding };

    public IEmbeddingEngine CreateEngine() => new LlamaServerEmbeddingEngine(AppFolders.ListTools("llama-server"));
}
