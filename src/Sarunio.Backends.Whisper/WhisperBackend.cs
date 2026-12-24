using Sarunio.Core.Models;
using Sarunio.Core.Speech;

namespace Sarunio.Backends.Whisper;

/// <summary>Speech-to-text with whisper.cpp ggml models through Whisper.net.</summary>
public sealed class WhisperBackend : ISttBackendFactory
{
    public ModelRole Role => ModelRole.Stt;

    public string Id => "whisper";

    public string DisplayName => "Whisper";

    public IReadOnlyList<ModelSourceKind> SourceKinds { get; } = [ModelSourceKind.File];

    public string FileTypes => "whisper.cpp files (ggml-*.bin)";

    public bool UsesGpu => true;

    public bool CanLoad(ModelFileInfo file) => file.Format == ModelFileFormat.WhisperGgml;

    public ISpeechToText CreateEngine() => new WhisperEngine();
}
