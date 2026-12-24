using Sarunio.Core.Models;
using Sarunio.Core.Voice;

namespace Sarunio.Backends.AudioCpp;

/// <summary>Speaks with every kind of voice model that audio.cpp knows.</summary>
public sealed class VoiceBackend : ITtsBackendFactory
{
    public ModelRole Role => ModelRole.Tts;

    public string Id => "audio.cpp";

    public string DisplayName => "audio.cpp";

    public IReadOnlyList<ModelSourceKind> SourceKinds { get; } = [ModelSourceKind.File];

    public string FileTypes => "a voice model made for audio.cpp (.gguf)";

    public bool UsesGpu => true;

    public string? PartName => AudioLibrary.PartName;

    public bool IsInstalled => AudioLibrary.FindLibrary() is not null;

    public bool CanLoad(ModelFileInfo file) => file.Audio?.Speaks == true;

    public VoiceModelInfo Describe(string modelPath) => SampleVoices.Load(SampleVoices.DefaultFolder).Describe(AudioModel.Read(modelPath));

    public ITextToSpeech CreateEngine() => new VoiceEngine(SampleVoices.DefaultFolder);
}
