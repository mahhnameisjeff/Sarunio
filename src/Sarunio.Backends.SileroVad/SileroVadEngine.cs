using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Sarunio.Core;
using Sarunio.Core.Speech;
using Sarunio.Onnx;

namespace Sarunio.Backends.SileroVad;

/// <summary>Detects speech with the Silero model, as its own OnnxWrapper in utils_vad.py does.</summary>
internal sealed class SileroVadEngine : IVoiceActivityDetector
{
    /// <summary>The end of the previous frame goes in front of every new one.</summary>
    private const int ContextSize = 64;

    private static readonly int[] StateShape = [2, 1, 128];

    private readonly Lock _lock = new();
    private readonly float[] _context = new float[ContextSize];
    private float[] _state = new float[2 * 128];
    private InferenceSession? _session;

    public int FrameSize => 512;

    public async Task LoadAsync(string modelPath, CancellationToken ct)
    {
        try
        {
            _session = await Task.Run(() => OnnxModel.Open(modelPath, new SessionOptions
            {
                IntraOpNumThreads = 1,
                InterOpNumThreads = 1,
                LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            }), ct).ConfigureAwait(false);
            GetSpeechProbability(new float[FrameSize]);
            Reset();
        }
        catch (OnnxRuntimeException e)
        {
            throw new EngineException($"The speech detector could not be loaded from {modelPath}. Install the app again.", e);
        }
    }

    public float GetSpeechProbability(ReadOnlySpan<float> frame)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(frame.Length, FrameSize);
        try
        {
            return Detect(frame);
        }
        catch (OnnxRuntimeException e)
        {
            throw new EngineException("The speech detector stopped working. Start the app again.", e);
        }
    }

    private float Detect(ReadOnlySpan<float> frame)
    {
        lock (_lock)
        {
            var session = _session ?? throw new EngineException("The speech detector was unloaded. Try again.");
            var input = new float[ContextSize + FrameSize];
            _context.CopyTo(input, 0);
            frame.CopyTo(input.AsSpan(ContextSize));
            frame[^ContextSize..].CopyTo(_context);
            using var results = session.Run(
            [
                NamedOnnxValue.CreateFromTensor("input", new DenseTensor<float>(input, [1, input.Length])),
                NamedOnnxValue.CreateFromTensor("state", new DenseTensor<float>(_state, StateShape)),
                NamedOnnxValue.CreateFromTensor("sr", new DenseTensor<long>(new long[] { SpeechFormat.SampleRate }, [])),
            ]);
            _state = results.First(r => r.Name == "stateN").AsTensor<float>().ToArray();
            return results.First(r => r.Name == "output").AsTensor<float>().First();
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _state = new float[_state.Length];
            Array.Clear(_context);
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
