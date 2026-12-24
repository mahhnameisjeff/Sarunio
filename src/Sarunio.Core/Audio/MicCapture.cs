using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Sarunio.Core.Speech;

namespace Sarunio.Core.Audio;

/// <summary>Somewhere speech comes from: a microphone, or a recording.</summary>
public interface IAudioInput
{
    /// <returns>Blocks of any length at <see cref="SpeechFormat.SampleRate"/>, one channel.</returns>
    /// <exception cref="EngineException">There is no usable microphone, or it was unplugged.</exception>
    IAsyncEnumerable<float[]> CaptureAsync(CancellationToken ct);
}

/// <summary>
/// Records from a Windows microphone, which converts to the format speech engines need. One that stops delivering is opened
/// again; see <see cref="SteadyInput"/>.
/// </summary>
/// <param name="name">Part of a microphone's name, or null for the Windows default. Looked for when recording starts.</param>
public sealed class MicCapture(string? name = null) : IAudioInput
{
    private const int BufferMilliseconds = 40;

    public IAsyncEnumerable<float[]> CaptureAsync(CancellationToken ct) => new SteadyInput(new Microphone(name)).CaptureAsync(ct);

    /// <summary>The microphone as Windows gives it, opened once.</summary>
    private sealed class Microphone(string? name) : IAudioInput
    {
        public async IAsyncEnumerable<float[]> CaptureAsync([EnumeratorCancellation] CancellationToken ct)
        {
            // Unlimited, because a recording must not lose sound while the computer is busy.
            var blocks = Channel.CreateUnbounded<float[]>(new UnboundedChannelOptions { SingleReader = true });
            var started = Stopwatch.GetTimestamp();
            DetailLog.Write("Microphone", "Opening");
            await using var recorder = await Task.Run(() => Open(name, blocks.Writer), ct).ConfigureAwait(false);
            DebugLog.Write("Microphone", string.Create(CultureInfo.InvariantCulture, $"Opened in {Stopwatch.GetElapsedTime(started).TotalSeconds:F2} s"), name ?? "The one Windows uses");
            try
            {
                await foreach (var block in blocks.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    yield return block;
                }
            }
            finally
            {
                DetailLog.Write("Microphone", "Closing");
            }
        }
    }

    private static WasapiRecorder Open(string? name, ChannelWriter<float[]> blocks)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var deviceId = AudioDevices.FindId(AudioDevices.ListMicrophones(), name, "microphone");
            var builder = new WasapiRecorderBuilder().WithSharedMode().WithEventSync().WithBufferLength(BufferMilliseconds)
                .WithFormat(WaveFormat.CreateIeeeFloatWaveFormat(SpeechFormat.SampleRate, 1));
            var recorder = (deviceId is null ? builder : builder.WithDevice(enumerator.GetDevice(deviceId))).Build();
            try
            {
                recorder.DataAvailable += (buffer, _, _, _) => blocks.TryWrite(MemoryMarshal.Cast<byte, float>(buffer).ToArray());
                recorder.RecordingStopped += (_, e) => blocks.TryComplete(Unavailable(e.Exception));
                recorder.StartRecording();
                return recorder;
            }
            catch
            {
                recorder.Dispose();
                throw;
            }
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
        {
            throw Unavailable(e);
        }
    }

    private static EngineException Unavailable(Exception? inner) =>
        new("Windows cannot record from the microphone. Check that it is connected, and that Settings > Privacy & security > Microphone allows desktop apps.", inner) { IsSoundProblem = true };
}
