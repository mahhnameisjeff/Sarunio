using Sarunio.Core.Models;
using Sarunio.Core.Speech;

namespace Sarunio.Backends.AudioCpp;

/// <summary>Writes down speech with every kind of recognition model that audio.cpp knows.</summary>
public sealed class HearingBackend : ISttBackendFactory
{
    public ModelRole Role => ModelRole.Stt;

    public string Id => "audio.cpp";

    public string DisplayName => "audio.cpp";

    public IReadOnlyList<ModelSourceKind> SourceKinds { get; } = [ModelSourceKind.File];

    public string FileTypes => "a speech recognition model made for audio.cpp (.gguf)";

    public bool UsesGpu => true;

    public string? PartName => AudioLibrary.PartName;

    public bool IsInstalled => AudioLibrary.FindLibrary() is not null;

    public bool CanLoad(ModelFileInfo file) => file.Audio?.Hears == true;

    public ISpeechToText CreateEngine() => new HearingEngine();
}
