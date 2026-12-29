using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Sarunio.Core.Content;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Recall;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Models;

/// <summary>Stands in front of an engine and tells <see cref="DebugLog"/> what goes in and comes out, and <see cref="RunNotes"/> how long it took.</summary>
internal static class LoggedEngines
{
    public static string Seconds(long since) => string.Create(CultureInfo.InvariantCulture, $"{Stopwatch.GetElapsedTime(since).TotalSeconds:F2} s");

    /// <summary>Logs how long loading took, or why it failed.</summary>
    public static async Task LoadAsync(string area, string path, ModelRun run, Func<Task> load)
    {
        var started = Stopwatch.GetTimestamp();
        var name = Path.GetFileName(path);
        DetailLog.Write(area, $"Loading {path}");
        try
        {
            await load().ConfigureAwait(false);
            run.Loaded(Stopwatch.GetElapsedTime(started));
            DebugLog.Write(area, $"Loaded {name} in {Seconds(started)}");
        }
        catch (Exception e)
        {
            if (e is not OperationCanceledException)
            {
                run.Failed(e.Message);
            }

            DebugLog.Write(area, $"Loading {name} failed", e.Message);
            throw;
        }
    }
}

/// <summary>Logs only loading: what was found with it is logged where it is used.</summary>
internal sealed class LoggedEmbedding(IEmbeddingEngine engine, ModelRun run) : IEmbeddingEngine
{
    private const string Area = "Embedding model";

    public bool IsAlive => engine.IsAlive;

    public Task LoadAsync(EmbeddingOptions options, CancellationToken ct) => LoggedEngines.LoadAsync(Area, options.ModelPath, run, () => engine.LoadAsync(options, ct));

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct) => engine.EmbedAsync(texts, ct);

    public ValueTask DisposeAsync()
    {
        DetailLog.Write(Area, "Unloading");
        return engine.DisposeAsync();
    }
}

internal sealed class LoggedChat(ILlmEngine engine, ModelRun run) : ILlmEngine
{
    private const string Area = "Chat model";

    public bool IsAlive => engine.IsAlive;

    public Task LoadAsync(LlmOptions options, CancellationToken ct) => LoggedEngines.LoadAsync(Area, options.ModelPath, run, () => engine.LoadAsync(options, ct));

    public async IAsyncEnumerable<string> StreamReplyAsync(IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, [EnumeratorCancellation] CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var (reply, first, isComplete) = (new StringBuilder(), "", false);
        var (pieces, firstAt, lastAt) = (0, 0L, 0L);
        try
        {
            await foreach (var piece in engine.StreamReplyAsync(messages, sampler, ct).ConfigureAwait(false))
            {
                lastAt = Stopwatch.GetTimestamp();
                if (pieces++ == 0)
                {
                    (first, firstAt) = (LoggedEngines.Seconds(started), lastAt);
                }

                if (DebugLog.IsOn || DetailLog.IsOn)
                {
                    reply.Append(piece);
                }

                yield return piece;
            }

            isComplete = true;
        }
        finally
        {
            if (pieces > 0 && sampler.MaxReplyTokens > 1)
            {
                run.Answered(Stopwatch.GetElapsedTime(started, firstAt), pieces, Stopwatch.GetElapsedTime(firstAt, lastAt));
            }

            if (sampler.MaxReplyTokens > 1)
            {
                DetailLog.Write(Area, isComplete ? "The whole answer" : "The answer so far", reply.ToString());
            }

            if (DebugLog.IsOn || DetailLog.IsOn)
            {
                var what = sampler.MaxReplyTokens <= 1 ? "Read the prompt ahead"
                    : isComplete ? $"Reply in {LoggedEngines.Seconds(started)}, first word after {(first.Length > 0 ? first : "-")}"
                    : $"Reply stopped or failed after {LoggedEngines.Seconds(started)}";
                DebugLog.Write(Area, what, DebugLog.IsOn ? Describe(messages, sampler, reply.ToString()) : "", isKnown: true);
            }
        }
    }

    public async Task<string> WriteJsonAsync(IReadOnlyList<ChatMessage> messages, string schema, SamplerSettings sampler, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var answer = await engine.WriteJsonAsync(messages, schema, sampler, ct).ConfigureAwait(false);
            DebugLog.Write(Area, $"Notes in {LoggedEngines.Seconds(started)}", DebugLog.IsOn ? Describe(messages, sampler, answer) : "", isKnown: true);
            return answer;
        }
        catch (Exception e)
        {
            DebugLog.Write(Area, $"Notes stopped or failed after {LoggedEngines.Seconds(started)}", e.Message);
            throw;
        }
    }

    public Task<int> CountTokensAsync(string text, CancellationToken ct) => engine.CountTokensAsync(text, ct);

    public ValueTask DisposeAsync()
    {
        DetailLog.Write(Area, "Unloading");
        return engine.DisposeAsync();
    }

    private static string Describe(IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, string answer)
    {
        static string Value(double? value) => value?.ToString("0.###", CultureInfo.InvariantCulture) ?? "as the engine has it";
        var text = new StringBuilder("ANSWER, as the model wrote it\n").Append(answer.Length == 0 ? "(nothing)" : answer)
            .Append("\n\nSETTINGS\n").Append(CultureInfo.InvariantCulture,
                $"temperature {Value(sampler.Temperature)}, min-p {Value(sampler.MinP)}, top-p {Value(sampler.TopP)}, top-k {Value(sampler.TopK)}, repeat penalty {Value(sampler.RepeatPenalty)}, DRY {Value(sampler.Dry)}, at most {sampler.MaxReplyTokens} tokens")
            .Append("\n\nPROMPT, everything the model got\n");
        foreach (var message in messages)
        {
            text.Append('[').Append(message.Role.ToString().ToLowerInvariant()).Append("]\n").Append(message.Text).Append("\n\n");
        }

        return text.ToString().TrimEnd();
    }
}

internal sealed class LoggedHearing(ISpeechToText engine, ModelRun run) : ISpeechToText
{
    private const string Area = "Speech recognition";

    public Task LoadAsync(string modelPath, bool useGpu, CancellationToken ct) => LoggedEngines.LoadAsync(Area, modelPath, run, () => engine.LoadAsync(modelPath, useGpu, ct));

    public bool Understands(string language) => engine.Understands(language);

    public async Task<Transcript> TranscribeAsync(ReadOnlyMemory<float> pcm16kMono, string language, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        DetailLog.Write(Area, string.Create(CultureInfo.InvariantCulture, $"Writing down {pcm16kMono.Length / (double)SpeechFormat.SampleRate:F1} s of sound, language {language}"));
        var transcript = await engine.TranscribeAsync(pcm16kMono, language, ct).ConfigureAwait(false);
        var sound = TimeSpan.FromSeconds(pcm16kMono.Length / (double)SpeechFormat.SampleRate);
        run.Handled(sound, Stopwatch.GetElapsedTime(started));
        var length = string.Create(CultureInfo.InvariantCulture, $"{sound.TotalSeconds:F1}");
        DebugLog.Write(Area, $"Heard {length} s of sound in {LoggedEngines.Seconds(started)}, language {transcript.Language}", transcript.Text.Length == 0 ? "(nothing understood)" : transcript.Text);
        return transcript;
    }

    public ValueTask DisposeAsync()
    {
        DetailLog.Write(Area, "Unloading");
        return engine.DisposeAsync();
    }
}

internal sealed class LoggedVoice(ITextToSpeech engine, ModelRun run) : ITextToSpeech
{
    private const string Area = "Voice";

    public IReadOnlyList<VoiceInfo> Voices => engine.Voices;

    public int SampleRate => engine.SampleRate;

    public Task LoadAsync(string modelPath, CancellationToken ct) => LoggedEngines.LoadAsync(Area, modelPath, run, () => engine.LoadAsync(modelPath, ct));

    public bool FollowsManner => engine.FollowsManner;

    public IReadOnlyList<VoiceSound> Sounds => engine.Sounds;

    public bool Speaks(string language) => engine.Speaks(language);

    public void UseLanguage(string? language) => engine.UseLanguage(language);

    public bool CopiesVoices => engine.CopiesVoices;

    public bool DesignsVoices => engine.DesignsVoices;

    public void AddVoice(VoiceInfo voice, SpeechAudio sample, string sampleText) => engine.AddVoice(voice, sample, sampleText);

    public async Task<SpeechAudio> DesignVoiceAsync(string description, string text, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var audio = await engine.DesignVoiceAsync(description, text, ct).ConfigureAwait(false);
        DebugLog.Write(Area, string.Create(CultureInfo.InvariantCulture, $"Made a voice from \"{description}\" in {LoggedEngines.Seconds(started)}"), text);
        return audio;
    }

    public Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, CancellationToken ct) => SynthesizeAsync(text, voiceId, speed, null, ct);

    public async Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, string? manner, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        DetailLog.Write(Area, string.Create(CultureInfo.InvariantCulture, $"Speaking as {voiceId}, speed {speed:F2}"), text);
        var audio = await engine.SynthesizeAsync(text, voiceId, speed, manner, ct).ConfigureAwait(false);
        run.Handled(audio.Duration, Stopwatch.GetElapsedTime(started));
        var how = manner is null || !engine.FollowsManner ? "" : $", told \"{manner}\",";
        DebugLog.Write(Area, string.Create(CultureInfo.InvariantCulture, $"{voiceId}{how} made {audio.Duration.TotalSeconds:F1} s of speech in {LoggedEngines.Seconds(started)}"), text);
        return audio;
    }

    public ValueTask DisposeAsync()
    {
        DetailLog.Write(Area, "Unloading");
        return engine.DisposeAsync();
    }
}

internal sealed class LoggedImages(IImageGenerator engine, ModelRun run) : IImageGenerator
{
    private const string Area = "Image model";

    public IReadOnlyList<FaceWay> FaceWays => engine.FaceWays;

    public Task LoadAsync(ImageModelOptions options, CancellationToken ct) => LoggedEngines.LoadAsync(Area, options.ModelPath, run, () => engine.LoadAsync(options, ct));

    public async Task<byte[]> GeneratePngAsync(ImageRequest request, IProgress<double>? progress, CancellationToken ct)
    {
        // Here, because every picture comes through here, whoever wrote the words.
        ContentRules.CheckPicture(request.Prompt);
        var started = Stopwatch.GetTimestamp();
        DetailLog.Write(Area, "Drawing", request.Prompt);
        var picture = await engine.GeneratePngAsync(request, progress, ct).ConfigureAwait(false);
        run.Drew(Stopwatch.GetElapsedTime(started));
        DebugLog.Write(Area, $"Drew a picture in {LoggedEngines.Seconds(started)}", request.Prompt);
        return picture;
    }

    public ValueTask DisposeAsync()
    {
        DetailLog.Write(Area, "Unloading");
        return engine.DisposeAsync();
    }
}
