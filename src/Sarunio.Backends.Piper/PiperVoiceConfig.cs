using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sarunio.Backends.Piper;

/// <summary>The .onnx.json file that comes with every Piper voice.</summary>
internal sealed record PiperVoiceConfig
{
    private const string Pad = "_";
    private const string SentenceStart = "^";
    private const string SentenceEnd = "$";

    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public required AudioSettings Audio { get; init; }

    public EspeakSettings? Espeak { get; init; }

    public InferenceSettings Inference { get; init; } = new();

    public LanguageSettings? Language { get; init; }

    public string? Dataset { get; init; }

    /// <summary>"espeak" for phonemes, "text" for voices that read letters directly.</summary>
    public string PhonemeType { get; init; } = "espeak";

    public required Dictionary<string, long[]> PhonemeIdMap { get; init; }

    public Dictionary<string, long> SpeakerIdMap { get; init; } = [];

    public int NumSpeakers { get; init; } = 1;

    /// <exception cref="JsonException">The file is not a Piper voice configuration.</exception>
    public static PiperVoiceConfig Parse(string json) =>
        JsonSerializer.Deserialize<PiperVoiceConfig>(json, Options) ?? throw new JsonException("The file is empty.");

    /// <summary>
    /// Encodes phonemes as Piper's phoneme_ids.cpp does: start mark, then every phoneme followed by padding, then
    /// end mark. Phonemes the voice does not know are left out.
    /// </summary>
    public long[] Encode(string phonemes)
    {
        var ids = new List<long>();
        void Add(string phoneme, bool padded)
        {
            if (PhonemeIdMap.TryGetValue(phoneme, out var mapped))
            {
                ids.AddRange(mapped);
                if (padded && PhonemeIdMap.TryGetValue(Pad, out var pad))
                {
                    ids.AddRange(pad);
                }
            }
        }

        Add(SentenceStart, padded: true);
        foreach (var rune in phonemes.Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            Add(rune.ToString(), padded: true);
        }

        Add(SentenceEnd, padded: false);
        return [.. ids];
    }

    internal sealed record AudioSettings
    {
        public required int SampleRate { get; init; }
    }

    internal sealed record EspeakSettings
    {
        public required string Voice { get; init; }
    }

    internal sealed record InferenceSettings
    {
        public float NoiseScale { get; init; } = 0.667f;

        public float LengthScale { get; init; } = 1;

        [JsonPropertyName("noise_w")]
        public float NoiseWidth { get; init; } = 0.8f;
    }

    internal sealed record LanguageSettings
    {
        public string? Code { get; init; }
    }
}
