using Sarunio.Core;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;

namespace Sarunio.Backends.SileroVad;

/// <summary>Voice activity detection with Silero on ONNX Runtime.</summary>
public sealed class SileroVadBackend : IVadBackendFactory
{
    public ModelRole Role => ModelRole.Vad;

    public string Id => "silero-vad";

    public string DisplayName => "Silero VAD";

    public IReadOnlyList<ModelSourceKind> SourceKinds { get; } = [ModelSourceKind.BuiltIn, ModelSourceKind.File];

    public string FileTypes => "the Silero ONNX file (.onnx)";

    public bool UsesGpu => false;

    public bool CanLoad(ModelFileInfo file) =>
        file.Format == ModelFileFormat.Onnx && file.OnnxInputs.Contains("sr") && file.OnnxInputs.Contains("input");

    public string BuiltInModelPath => Path.Combine(AppFolders.ShippedTools, "silero-vad", "silero_vad.onnx");

    public IVoiceActivityDetector CreateEngine() => new SileroVadEngine();
}
