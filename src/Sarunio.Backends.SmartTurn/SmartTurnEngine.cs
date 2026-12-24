using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Sarunio.Core;
using Sarunio.Core.Speech;
using Sarunio.Onnx;

namespace Sarunio.Backends.SmartTurn;

/// <summary>Judges the last 8 seconds of a turn, as predict_endpoint in Smart Turn's own inference.py does.</summary>
internal sealed class SmartTurnEngine : ITurnEndDetector
{
    /// <summary>The languages it was trained on, from its README.</summary>
    private static readonly HashSet<string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        "ar", "bn", "zh", "da", "nl", "de", "en", "fi", "fr", "hi", "id", "it", "ja", "ko", "mr", "no", "pl", "pt", "ru", "es", "tr", "uk", "vi",
    };

    private readonly Lock _lock = new();
    private InferenceSession? _session;

    public bool Understands(string language) => language == "auto" || Languages.Contains(language);

    public async Task LoadAsync(string modelPath, CancellationToken ct)
    {
        try
        {
            await Task.Run(() =>
            {
                _session = OnnxModel.Open(modelPath, new SessionOptions
                {
                    InterOpNumThreads = 1,
                    IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 4, 1, 4),
                    LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
                });

                // The first run is slow, so it must not be the one after the user's first sentence.
                GetEndProbability(new float[SpeechFormat.SampleRate]);
            }, ct).ConfigureAwait(false);
        }
        catch (OnnxRuntimeException e)
        {
            throw new EngineException($"The detector for unfinished sentences could not be loaded from {modelPath}. Install the app again.", e);
        }
    }

    public float GetEndProbability(ReadOnlySpan<float> turn)
    {
        var features = WhisperFeatures.Compute(turn);
        lock (_lock)
        {
            var session = _session ?? throw new EngineException("The detector for unfinished sentences was unloaded. Try again.");
            try
            {
                using var results = session.Run(
                [
                    NamedOnnxValue.CreateFromTensor("input_features", new DenseTensor<float>(features, [1, WhisperFeatures.Bands, WhisperFeatures.Frames])),
                ]);
                return results[0].AsTensor<float>().First();
            }
            catch (OnnxRuntimeException e)
            {
                throw new EngineException("The detector for unfinished sentences stopped working. Start the app again.", e);
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            _session?.Dispose();
            _session = null;
        }

        return ValueTask.CompletedTask;
    }
}
