using System.Runtime.InteropServices;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;

namespace Sarunio.Backends.AudioCpp;

/// <summary>Writes down speech with a recognition model of any family.</summary>
internal sealed class HearingEngine : ISpeechToText
{
    /// <summary>
    /// How a model cuts a long recording. Its own choice may need a second model that does not come with the app, and what
    /// someone says in one go is short enough for all of them.
    /// </summary>
    private const string CutSetting = "audio_chunk_mode", Uncut = "none", EvenPieces = "fixed";

    /// <summary>Models were made with recordings of up to half a minute.</summary>
    private const int LongestUncut = 30 * SpeechFormat.SampleRate;

    private AudioModel? _model;

    private AudioModel Model => _model ?? throw new InvalidOperationException("No model is loaded.");

    public bool Understands(string language) => Model.Shape.Knows(language);

    public async Task LoadAsync(string modelPath, bool useGpu, CancellationToken ct)
    {
        _model = await AudioModel.LoadAsync(modelPath, useGpu, ct).ConfigureAwait(false);

        // The first recording builds the graphs. Better now than while the user waits.
        await TranscribeAsync(new float[SpeechFormat.SampleRate], Languages.Automatic, ct).ConfigureAwait(false);
    }

    public Task<Transcript> TranscribeAsync(ReadOnlyMemory<float> pcm16kMono, string language, CancellationToken ct)
    {
        var shape = Model.Shape;
        void Fill(nint request)
        {
            var failure = $"{shape.Name} could not take this recording.";
            unsafe
            {
                fixed (float* samples = pcm16kMono.Span)
                {
                    AudioLibrary.Check(AudioLibrary.RequestSetAudio(request, samples, (nuint)pcm16kMono.Length, SpeechFormat.SampleRate, 1), failure);
                }
            }

            foreach (var (setting, value) in ListSettings(shape, language, pcm16kMono.Length))
            {
                AudioLibrary.Check(AudioLibrary.RequestSetOption(request, setting, value), failure);
            }
        }

        Transcript Read(nint result)
        {
            // Nothing understood is no failure, only an empty text.
            if (AudioLibrary.ResultText(result, out var text, out var spoken) != AudioLibrary.Ok)
            {
                return new Transcript("", language);
            }

            var code = AudioModelShape.CodeOf(Marshal.PtrToStringUTF8(spoken) ?? "");
            return new Transcript(Marshal.PtrToStringUTF8(text)?.Trim() ?? "", language != Languages.Automatic ? language : code ?? language);
        }

        return Model.RunAsync("asr", Fill, Read, $"{shape.Name} could not write down this recording.", ct);
    }

    /// <param name="language">Two-letter code, or "auto".</param>
    internal static IReadOnlyList<(string Name, string Value)> ListSettings(AudioModelShape shape, string language, int samples)
    {
        var settings = new List<(string Name, string Value)>();
        if (shape.Request.TryGetValue(CutSetting, out var cut))
        {
            var wanted = samples > LongestUncut && cut.Values.Contains(EvenPieces) ? EvenPieces : Uncut;
            settings.AddRange(cut.Values.Contains(wanted) ? [(CutSetting, wanted)] : []);
        }

        // Without a language it knows, the model goes by its own default.
        if (shape.Request.ContainsKey("language") && language != Languages.Automatic && shape.FindLanguage(language) is { } name)
        {
            settings.Add(("language", name));
        }

        return settings;
    }

    public ValueTask DisposeAsync() => _model?.DisposeAsync() ?? ValueTask.CompletedTask;
}
