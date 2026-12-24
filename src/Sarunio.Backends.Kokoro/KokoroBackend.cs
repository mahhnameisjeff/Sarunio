using Sarunio.Core.Models;
using Sarunio.Core.Voice;

namespace Sarunio.Backends.Kokoro;

/// <summary>Text-to-speech with Kokoro on ONNX Runtime.</summary>
public sealed class KokoroBackend : ITtsBackendFactory
{
    public ModelRole Role => ModelRole.Tts;

    public string Id => "kokoro";

    public string DisplayName => "Kokoro";

    public IReadOnlyList<ModelSourceKind> SourceKinds { get; } = [ModelSourceKind.File];

    public string FileTypes => "the Kokoro ONNX file (.onnx)";

    public bool UsesGpu => false;

    public bool CanLoad(ModelFileInfo file) =>
        file.Format == ModelFileFormat.Onnx && file.OnnxInputs.Contains("style") && file.OnnxInputs.Contains("speed") && KokoroEngine.FindTokens(file.OnnxInputs) is not null;

    private static string VoicesFolder => Path.Combine(AppContext.BaseDirectory, "kokoro-voices");

    public VoiceModelInfo Describe(string modelPath) => new(KokoroEngine.FindVoices(VoicesFolder));

    public ITextToSpeech CreateEngine() => new KokoroEngine(
        VoicesFolder,
        new PronunciationProgram(Path.Combine(AppContext.BaseDirectory, "kokoro-pronunciation")));
}
