using System.Text.Json;
using Sarunio.Core;
using Sarunio.Core.Models;
using Sarunio.Core.Voice;

namespace Sarunio.Backends.Piper;

/// <summary>Text-to-speech with Piper voices on ONNX Runtime.</summary>
public sealed class PiperBackend : ITtsBackendFactory
{
    public ModelRole Role => ModelRole.Tts;

    public string Id => "piper";

    public string DisplayName => "Piper";

    public IReadOnlyList<ModelSourceKind> SourceKinds { get; } = [ModelSourceKind.File];

    public string FileTypes => "a Piper voice (.onnx with its .onnx.json beside it)";

    public bool UsesGpu => false;

    public string? PartName => "Latvian and other Piper voices";

    public bool IsInstalled => File.Exists(Path.Combine(FindEspeak(), EspeakPhonemizer.FileName));

    public bool CanLoad(ModelFileInfo file) =>
        file.Format == ModelFileFormat.Onnx && file.OnnxInputs.Contains("scales") && File.Exists(file.Path + ".json");

    public IEnumerable<string> FindCompanions(string modelPath) => [modelPath + ".json"];

    public VoiceModelInfo Describe(string modelPath)
    {
        try
        {
            return new VoiceModelInfo(PiperEngine.DescribeVoices(PiperVoiceConfig.Parse(File.ReadAllText(modelPath + ".json")), modelPath));
        }
        catch (JsonException e)
        {
            throw new EngineException(PiperEngine.Damaged, e);
        }
    }

    public ITextToSpeech CreateEngine() => new PiperEngine(new EspeakPhonemizer(FindEspeak()));

    /// <returns>Where it belongs when it is missing.</returns>
    private static string FindEspeak()
    {
        var folders = AppFolders.ListTools("espeak-ng");
        return folders.FirstOrDefault(f => File.Exists(Path.Combine(f, EspeakPhonemizer.FileName))) ?? folders[0];
    }
}
