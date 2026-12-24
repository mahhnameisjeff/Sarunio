using System.Globalization;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Sarunio.Core;
using Sarunio.Core.Voice;
using Sarunio.Onnx;

namespace Sarunio.Backends.Kokoro;

/// <summary>Speaks with a Kokoro model on the processor.</summary>
/// <param name="voicesFolder">Folder with one .npy file per voice.</param>
/// <param name="pronunciation">Says how a text sounds. The engine disposes it.</param>
internal sealed class KokoroEngine(string voicesFolder, PronunciationProgram pronunciation) : ITextToSpeech
{
    /// <summary>The model has 82 million numbers of at least a byte each. Smaller ones of the same build have other voices, and would only make noise with these.</summary>
    private const long SmallestFile = 82_000_000;

    private const int Rate = 24_000;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, float[]> _loadedVoices = new(StringComparer.OrdinalIgnoreCase);
    private InferenceSession? _session;

    public IReadOnlyList<VoiceInfo> Voices { get; private set; } = [];

    public int SampleRate => Rate;

    public async Task LoadAsync(string modelPath, CancellationToken ct)
    {
        Voices = await Task.Run(() => FindVoices(voicesFolder), ct).ConfigureAwait(false);
        if (Voices.Count == 0)
        {
            throw new EngineException($"The Kokoro voices are missing from {voicesFolder}. Install the app again.");
        }

        if (await Task.Run(() => new FileInfo(modelPath) is { Exists: true, Length: < SmallestFile }, ct).ConfigureAwait(false))
        {
            throw new EngineException("This file is too small for Kokoro. It is another model with voices of its own, which the app cannot use.");
        }

        try
        {
            _session = await Task.Run(() => OnnxModel.Open(modelPath, CreateOptions()), ct).ConfigureAwait(false);

            // The first sentence also starts the pronunciation and loads its dictionary. Better now than while the user waits.
            await SynthesizeAsync("Hello there, nice to see you.", Voices[0].Id, 1, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not (OperationCanceledException or EngineException))
        {
            throw new EngineException("This Kokoro model could not be loaded. The Models screen offers one that works, under More voices.", e);
        }
    }

    public async Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var session = _session ?? throw new EngineException("The voice was unloaded. Try again.");
            return await Task.Run(() => SynthesizeAsync(session, text, voiceId, (float)speed, ct), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not (OperationCanceledException or EngineException))
        {
            throw new EngineException("The voice engine could not say this sentence.", e);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Waits for a sentence that is still being prepared.
        await _gate.WaitAsync().ConfigureAwait(false);
        pronunciation.Dispose();
        _session?.Dispose();
        _session = null;
        _gate.Release();
    }

    /// <summary>Reads a voice's language and name from its id: "bf_emma" is British, female, Emma.</summary>
    internal static VoiceInfo Describe(string id)
    {
        var language = id[0] switch
        {
            'b' => "en-GB",
            'e' => "es-ES",
            'f' => "fr-FR",
            'h' => "hi-IN",
            'i' => "it-IT",
            'j' => "ja-JP",
            'p' => "pt-BR",
            'z' => "zh-CN",
            _ => "en-US",
        };
        var name = id.Length > 3 && id[2] == '_' ? id[3..] : id;
        VoiceGender? gender = id.Length > 1 ? id[1] switch { 'f' => VoiceGender.Female, 'm' => VoiceGender.Male, _ => null } : null;
        return new VoiceInfo(id, CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.Replace('_', ' ')), language, gender);
    }

    /// <summary>Leaves processor cores for the chat model, which writes the next sentence at the same time.</summary>
    private static SessionOptions CreateOptions() => new()
    {
        IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8),
        InterOpNumThreads = 1,
        LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
    };

    private async Task<SpeechAudio> SynthesizeAsync(InferenceSession session, string text, string voiceId, float speed, CancellationToken ct)
    {
        // Only known ids, so an id from a character file cannot point at another file.
        var voice = Voices.FirstOrDefault(v => v.Id.Equals(voiceId, StringComparison.OrdinalIgnoreCase))
            ?? throw new EngineException($"Kokoro has no voice called '{voiceId}'.");
        if (!_loadedVoices.TryGetValue(voice.Id, out var styles))
        {
            _loadedVoices[voice.Id] = styles = VoiceFile.Read(Path.Combine(voicesFolder, voice.Id + ".npy"));
        }

        var sounds = new List<string>();
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            ct.ThrowIfCancellationRequested();
            sounds.Add(await pronunciation.SoundOutAsync(voice.Language, line).ConfigureAwait(false));
        }

        var samples = new List<float>();
        foreach (var part in KokoroSymbols.Split(string.Join('\n', sounds)))
        {
            ct.ThrowIfCancellationRequested();
            samples.AddRange(Say(session, part, styles, speed));
        }

        return new SpeechAudio([.. samples], SampleRate);
    }

    private static float[] Say(InferenceSession session, string part, float[] styles, float speed)
    {
        var tokens = KokoroSymbols.Encode(part);

        // The same model is published in several builds, which differ in the name of the text and in how they take the speed.
        var isWholeSpeed = session.InputMetadata["speed"].ElementDataType == TensorElementType.Int32;
        var style = styles.AsMemory((part.Length - 1) * VoiceFile.Width, VoiceFile.Width);
        using var results = session.Run(
        [
            NamedOnnxValue.CreateFromTensor(FindTokens(session.InputNames)!, new DenseTensor<long>(tokens, [1, tokens.Length])),
            NamedOnnxValue.CreateFromTensor("style", new DenseTensor<float>(style, [1, VoiceFile.Width])),
            isWholeSpeed ? NamedOnnxValue.CreateFromTensor("speed", new DenseTensor<int>(new[] { 1 }, [1])) : NamedOnnxValue.CreateFromTensor("speed", new DenseTensor<float>(new[] { speed }, [1])),
        ]);
        var samples = results[0].AsTensor<float>().ToArray();
        return isWholeSpeed ? TimeStretch.Apply(new SpeechAudio(samples, Rate), speed).Samples : samples;
    }

    /// <summary>What a build calls the text; null when it is no Kokoro model.</summary>
    internal static string? FindTokens(IReadOnlyList<string> inputs) => inputs.FirstOrDefault(i => i is "tokens" or "input_ids");

    internal static IReadOnlyList<VoiceInfo> FindVoices(string voicesFolder)
    {
        if (!Directory.Exists(voicesFolder))
        {
            return [];
        }

        var ids = Directory.EnumerateFiles(voicesFolder, "*.npy").Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal).ToList();
        return [.. ids.Select(Describe)];
    }
}
