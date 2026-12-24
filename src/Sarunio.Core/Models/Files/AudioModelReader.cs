using System.Text.Json;

namespace Sarunio.Core.Models.Files;

/// <summary>Reads what a GGUF file made for audio.cpp says about its model.</summary>
internal static class AudioModelReader
{
    public const string Architecture = "audiocpp";

    private const string DescriptionKey = "audiocpp.model_spec.json";
    private const string FilesKey = "audiocpp.embedded_files.";
    private const string ConfigName = "config.json";
    private const int MaxConfigBytes = 1 << 20;

    /// <summary>What Qwen3-TTS calls the kind of its models, which all have the same description but do different things.</summary>
    private const string KindKey = "tts_model_type";

    /// <param name="info">What is known of any file.</param>
    public static ModelFileInfo Describe(ModelFileInfo info, GgufMetadata metadata)
    {
        if (AudioModelShape.Parse(metadata.GetString(DescriptionKey), ReadKind(info.Path, metadata)) is not { } audio)
        {
            return info with { Family = metadata.GetString("audiocpp.model_spec.family") ?? Architecture, Problem = "This file does not say what kind of audio model it is. Download a newer version of it." };
        }

        // One that does both was usually made to talk, and hears only as a part of that.
        return info with
        {
            Audio = audio,
            Family = audio.Name,
            Role = audio.Speaks ? ModelRole.Tts : audio.Hears ? ModelRole.Stt : null,
            Problem = audio.Speaks || audio.Hears ? null : $"{audio.Name} neither speaks nor writes down speech, so there is no use for it here.",
        };
    }

    /// <summary>The files of the original model are in the GGUF file, one after another.</summary>
    private static string ReadKind(string path, GgufMetadata metadata)
    {
        var (names, offsets) = (metadata.GetStrings(FilesKey + "names"), metadata.GetIntegers(FilesKey + "offsets"));
        var index = names?.ToList().IndexOf(ConfigName) ?? -1;
        if (index < 0 || offsets is null || offsets.Count <= index + 1 || metadata.GetArrayPosition(FilesKey + "data") is not { } data
            || offsets[index] < 0 || offsets[index + 1] - offsets[index] is not (> 0 and <= MaxConfigBytes) || offsets[index + 1] > metadata.GetArrayLength(FilesKey + "data"))
        {
            return "";
        }

        try
        {
            var bytes = new byte[offsets[index + 1] - offsets[index]];
            using var file = File.OpenRead(path);
            file.Seek(data + offsets[index], SeekOrigin.Begin);
            file.ReadExactly(bytes);
            using var config = JsonDocument.Parse(bytes);
            return config.RootElement.ValueKind == JsonValueKind.Object && config.RootElement.TryGetProperty(KindKey, out var kind) && kind.ValueKind == JsonValueKind.String ? kind.GetString()! : "";
        }
        catch (Exception e) when (e is JsonException or EndOfStreamException)
        {
            return "";
        }
    }
}
