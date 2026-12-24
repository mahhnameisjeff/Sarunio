using System.Text;
using Sarunio.Core;
using Sarunio.Core.Speech;
using Whisper.net;
using Whisper.net.LibraryLoader;
using Whisper.net.Wave;

namespace Sarunio.Backends.Whisper;

/// <summary>Recognises speech with whisper.cpp, inside the app's own process.</summary>
internal sealed class WhisperEngine : ISpeechToText
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WhisperFactory? _factory;

    public async Task LoadAsync(string modelPath, bool useGpu, CancellationToken ct)
    {
        try
        {
            RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cuda, RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx];
            _factory = await Task.Run(
                () => WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = useGpu, UseFlashAttention = useGpu }), ct).ConfigureAwait(false);

            // The first run prepares the GPU, which can take seconds.
            await TranscribeAsync(new float[SpeechFormat.SampleRate], "en", ct).ConfigureAwait(false);
        }
        catch (Exception e) when (IsWhisperProblem(e))
        {
            throw new EngineException("This speech recognition model could not be loaded. Download it again, or choose a smaller one.", e);
        }
    }

    public async Task<Transcript> TranscribeAsync(ReadOnlyMemory<float> pcm16kMono, string language, CancellationToken ct)
    {
        var factory = _factory ?? throw new EngineException("The speech recognition model was unloaded. Try again.");
        if (language != "auto" && !WhisperFactory.GetSupportedLanguages().Contains(language))
        {
            throw new EngineException($"Speech recognition does not know the language '{language}'. Choose your language in the settings.") { IsSoundProblem = true };
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // No context: each turn stands alone, and a misheard one must not colour the next.
            var builder = factory.CreateBuilder().WithNoContext().WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 1, 8));
            await using var processor = (language == "auto" ? builder.WithLanguageDetection() : builder.WithLanguage(language)).Build();
            var text = new StringBuilder();
            var heard = language;
            await foreach (var segment in processor.ProcessAsync(pcm16kMono, ct).ConfigureAwait(false))
            {
                text.Append(segment.Text);
                heard = segment.Language;
            }

            return new Transcript(TranscriptCleaner.Clean(text.ToString()), heard);
        }
        catch (Exception e) when (IsWhisperProblem(e))
        {
            throw new EngineException("Speech recognition failed for this recording.", e);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Waits for a transcription that is still running.
        await _gate.WaitAsync().ConfigureAwait(false);
        _factory?.Dispose();
        _factory = null;
        _gate.Release();
    }

    private static bool IsWhisperProblem(Exception e) =>
        e is WhisperModelLoadException or WhisperProcessingException or CorruptedWaveException or FileNotFoundException or DllNotFoundException;
}
