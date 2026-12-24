using Microsoft.ML.OnnxRuntime;

namespace Sarunio.Onnx;

/// <summary>The only place that opens a model with ONNX Runtime, so that none runs while its telemetry is on.</summary>
public static class OnnxModel
{
    /// <summary>
    /// ONNX Runtime reports the PC, the name of the model file and every run to Windows, which may pass it on to Microsoft.
    /// It does so until it is told not to, and it can only be told once it has started.
    /// </summary>
    /// <exception cref="OnnxRuntimeException">The model cannot be used.</exception>
    public static InferenceSession Open(string path, SessionOptions options)
    {
        OrtEnv.Instance().DisableTelemetryEvents();
        return new InferenceSession(path, options);
    }
}
