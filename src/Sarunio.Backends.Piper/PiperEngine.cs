using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Sarunio.Core;
using Sarunio.Core.Voice;
using Sarunio.Onnx;

namespace Sarunio.Backends.Piper;

/// <summary>Speaks with a Piper voice on the processor.</summary>
internal sealed class PiperEngine(EspeakPhonemizer phonemizer) : ITextToSpeech
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PiperVoiceConfig? _config;
    private InferenceSession? _session;

    internal const string Damaged = "This Piper voice could not be loaded. Download the .onnx file and its .onnx.json file again.";

    public IReadOnlyList<VoiceInfo> Voices { get; private set; } = [];

    public int SampleRate => _config?.Audio.SampleRate ?? throw new InvalidOperationException("No model is loaded.");

    public async Task LoadAsync(string modelPath, CancellationToken ct)
    {
        try
        {
            _config = PiperVoiceConfig.Parse(await File.ReadAllTextAsync(modelPath + ".json", ct).ConfigureAwait(false));
            _session = await Task.Run(() => OnnxModel.Open(modelPath, CreateOptions()), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is JsonException or OnnxRuntimeException)
        {
            throw new EngineException(Damaged, e);
        }

        Voices = DescribeVoices(_config, modelPath);
        if (_config.PhonemeType == "espeak")
        {
            await phonemizer.CheckAsync(_config.Espeak?.Voice ?? "", ct).ConfigureAwait(false);
        }

        // The first run is slower than the rest.
        await SynthesizeAsync("a", Voices[0].Id, 1, ct).ConfigureAwait(false);
    }

    public async Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, CancellationToken ct)
    {
        if (_config is not { } config || _session is not { } session)
        {
            throw new InvalidOperationException("No model is loaded.");
        }

        var ids = config.Encode(await ToPhonemesAsync(config, text, ct).ConfigureAwait(false));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Synthesize(config, session, ids, FindSpeaker(config, voiceId), speed), ct).ConfigureAwait(false);
        }
        catch (OnnxRuntimeException e)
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
        _session?.Dispose();
        _session = null;
        _gate.Release();
    }

    /// <summary>Cuts text at its punctuation, because Piper voices need the marks that espeak-ng drops.</summary>
    /// <returns>Each clause with the mark that ends it, reduced to the six marks Piper was trained with.</returns>
    internal static IReadOnlyList<(string Text, char Mark)> SplitClauses(string text)
    {
        var clauses = new List<(string, char)>();
        var clause = new StringBuilder();
        void Finish(char mark)
        {
            var words = clause.ToString().Trim();
            clause.Clear();
            if (words.Any(char.IsLetterOrDigit))
            {
                clauses.Add((words, mark));
            }
        }

        for (var i = 0; i < text.Length; i++)
        {
            // "3.5" and "10:30" are one word.
            var endsWord = i + 1 == text.Length || !char.IsLetterOrDigit(text[i + 1]);
            var mark = text[i] switch
            {
                '.' or ',' or '!' or '?' or ':' or ';' when endsWord => text[i],
                '…' => '.',
                '—' or '–' => ',',
                '\n' => '.',
                _ => '\0',
            };
            if (mark == '\0')
            {
                clause.Append(text[i]);
            }
            else
            {
                Finish(mark);
            }
        }

        Finish('.');
        return clauses;
    }

    private async Task<string> ToPhonemesAsync(PiperVoiceConfig config, string text, CancellationToken ct)
    {
        if (config.PhonemeType != "espeak")
        {
            return text.ToLowerInvariant();
        }

        var clauses = SplitClauses(text);
        if (clauses.Count == 0)
        {
            return "";
        }

        var phonemes = await phonemizer.PhonemizeAsync([.. clauses.Select(c => c.Text)], config.Espeak!.Voice, ct).ConfigureAwait(false);
        return string.Join(' ', phonemes.Zip(clauses, (p, c) => p + c.Mark));
    }

    private static SpeechAudio Synthesize(PiperVoiceConfig config, InferenceSession session, long[] ids, long speaker, double speed)
    {
        float[] scales = [config.Inference.NoiseScale, (float)(config.Inference.LengthScale / speed), config.Inference.NoiseWidth];
        List<NamedOnnxValue> inputs =
        [
            NamedOnnxValue.CreateFromTensor("input", new DenseTensor<long>(ids, [1, ids.Length])),
            NamedOnnxValue.CreateFromTensor("input_lengths", new DenseTensor<long>(new long[] { ids.Length }, [1])),
            NamedOnnxValue.CreateFromTensor("scales", new DenseTensor<float>(scales, [scales.Length])),
        ];
        if (config.NumSpeakers > 1)
        {
            inputs.Add(NamedOnnxValue.CreateFromTensor("sid", new DenseTensor<long>(new[] { speaker }, [1])));
        }

        using var results = session.Run(inputs);
        var samples = results[0].AsTensor<float>().ToArray();

        // Like Piper itself: voices differ a lot in loudness, so every sentence is raised to the same peak.
        var peak = samples.Length == 0 ? 0 : samples.Max(Math.Abs);
        if (peak > 0.01f)
        {
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] *= 0.9f / peak;
            }
        }

        return new SpeechAudio(samples, config.Audio.SampleRate);
    }

    internal static IReadOnlyList<VoiceInfo> DescribeVoices(PiperVoiceConfig config, string modelPath)
    {
        var language = (config.Language?.Code ?? config.Espeak?.Voice ?? "").Replace('_', '-');
        if (config.SpeakerIdMap.Count > 0)
        {
            return [.. config.SpeakerIdMap.OrderBy(s => s.Value).Select(s => new VoiceInfo(s.Key, s.Key, language))];
        }

        var id = config.Dataset ?? Path.GetFileNameWithoutExtension(modelPath);
        return [new VoiceInfo(id, CultureInfo.InvariantCulture.TextInfo.ToTitleCase(id.Replace('_', ' ')), language)];
    }

    private long FindSpeaker(PiperVoiceConfig config, string voiceId)
    {
        if (!Voices.Any(v => v.Id.Equals(voiceId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new EngineException($"This Piper model has no voice called '{voiceId}'.");
        }

        return config.SpeakerIdMap.FirstOrDefault(s => s.Key.Equals(voiceId, StringComparison.OrdinalIgnoreCase)).Value;
    }

    private static SessionOptions CreateOptions() => new()
    {
        IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
        InterOpNumThreads = 1,
        LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
    };
}
