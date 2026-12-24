using System.Runtime.CompilerServices;
using Sarunio.Core;
using Sarunio.Core.Audio;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.App.Tests;

/// <summary>All engines in one, so a test has one place to say what happens.</summary>
internal sealed class FakeEngine
{
    /// <summary>What the voice was given to say.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Spoken { get; } = new();

    public List<string> Events { get; } = [];

    public Exception? ReplyFailure { get; set; }

    public bool IsDead { get; set; }

    /// <summary>As the real image engine does. The pictures of most tests need no real model.</summary>
    public bool ChecksImageFiles { get; set; }

    /// <summary>The optional part without which no voice can run; null when voices need none.</summary>
    public string? MissingVoicePart { get; set; }

    /// <summary>What the chat model answers next; null repeats what was said.</summary>
    public string? Reply { get; set; }

    /// <summary>What the chat model writes when it is asked for JSON.</summary>
    public string Json { get; set; } = """{"person":"a man"}""";

    /// <summary>The instructions of the last prompt.</summary>
    public string Instructions { get; set; } = "";

    /// <summary>The user's latest words in the last prompt, with everything that was put before them.</summary>
    public string Asked { get; set; } = "";

    /// <summary>What the image model was asked for last.</summary>
    public string Painted { get; set; } = "";

    /// <summary>Completes when a picture may be finished.</summary>
    public TaskCompletionSource Drawing { get; set; } = new();

    public bool HoldsVoice { get; set; }

    /// <summary>The voice engine makes voices from descriptions.</summary>
    public bool DesignsVoices { get; set; }

    /// <summary>Id of the voice that spoke last.</summary>
    public string SpokeWith { get; set; } = "";

    /// <summary>Every sentence that was spoken, after the id of its voice.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Heard { get; } = new();

    public TaskCompletionSource<bool>? ChatLoading { get; set; }

    /// <summary>Completes when the files of a voice model are read; null lets them at once.</summary>
    public TaskCompletionSource? VoiceReading { get; set; }

    /// <summary>Completes when the chat model may begin to answer; null lets it at once.</summary>
    public TaskCompletionSource? Thinking { get; set; }

    public void Note(string what)
    {
        lock (Events)
        {
            Events.Add(what);
        }
    }

    public int Count(string what)
    {
        lock (Events)
        {
            return Events.Count(e => e == what);
        }
    }
}

internal sealed class FakeBackend(ModelRole role, FakeEngine engine)
    : ILlmBackendFactory, ISttBackendFactory, IVadBackendFactory, ITtsBackendFactory, IImageBackendFactory
{
    public ModelRole Role => role;

    public string Id => "fake-" + role.ToString().ToLowerInvariant();

    public string DisplayName => "Fake";

    public IReadOnlyList<ModelSourceKind> SourceKinds => [ModelSourceKind.File];

    public string FileTypes => "anything";

    public bool UsesGpu => role is not (ModelRole.Tts or ModelRole.Vad);

    public string? PartName => role == ModelRole.Tts ? engine.MissingVoicePart : null;

    public bool IsInstalled => PartName is null;

    public string BuiltInModelPath => typeof(FakeBackend).Assembly.Location;

    public bool CanLoad(ModelFileInfo file) => role switch
    {
        ModelRole.Chat => file.Chat is not null,
        ModelRole.Stt => file.Whisper is not null,
        ModelRole.Image => file.Image is not null,
        ModelRole.Tts => file.Format == ModelFileFormat.Onnx,

        // Also takes ONNX files, so those without a role need a question.
        _ => file.Format == ModelFileFormat.Onnx,
    };

    public string? FindProblem(ModelFileInfo file, ModelSettings settings) =>
        engine.ChecksImageFiles && file.Image is { } shape ? ImageCompanions.FindProblem(shape, settings) : null;

    ILlmEngine ILlmBackendFactory.CreateEngine() => new Chat(engine);

    ISpeechToText ISttBackendFactory.CreateEngine() => new Ears();

    IVoiceActivityDetector IVadBackendFactory.CreateEngine() => new Detector();

    ITextToSpeech ITtsBackendFactory.CreateEngine() => new Voice(engine);

    public VoiceModelInfo Describe(string modelPath)
    {
        engine.Note("read voice " + Path.GetFileNameWithoutExtension(modelPath));
        IReadOnlyList<VoiceInfo> voices = new Voice(engine).Voices;
        if (engine.VoiceReading is { } reading)
        {
            reading.Task.Wait();
            voices = [.. voices, new("late", "Late", "en-US")];
        }

        return new VoiceModelInfo(voices) { CopiesVoices = engine.DesignsVoices, DesignsVoices = engine.DesignsVoices };
    }

    IImageGenerator IImageBackendFactory.CreateEngine() => new Painter(engine);

    private sealed class Chat(FakeEngine engine) : ILlmEngine
    {
        private bool _isDisposed;

        public bool IsAlive => !engine.IsDead;

        public async Task LoadAsync(LlmOptions options, CancellationToken ct)
        {
            engine.IsDead = false;
            engine.Note("load chat " + Path.GetFileNameWithoutExtension(options.ModelPath));
            if (engine.ChatLoading is { } loading)
            {
                await loading.Task;
            }
        }

        public async IAsyncEnumerable<string> StreamReplyAsync(
            IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            if (_isDisposed || engine.IsDead)
            {
                throw new EngineException("The engine is gone.");
            }

            if (engine.ReplyFailure is { } failure)
            {
                throw failure;
            }

            if (engine.Thinking is { } thinking)
            {
                await thinking.Task.WaitAsync(ct);
            }

            (engine.Instructions, engine.Asked) = (messages[0].Text, messages[^1].Text);
            yield return engine.Reply ?? $"You said {messages[^1].Text}.";
        }

        public Task<string> WriteJsonAsync(IReadOnlyList<ChatMessage> messages, string schema, SamplerSettings sampler, CancellationToken ct) =>
            Task.FromResult(engine.Json);

        public Task<int> CountTokensAsync(string text, CancellationToken ct) => Task.FromResult(text.Length / 4);

        public ValueTask DisposeAsync()
        {
            _isDisposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Ears : ISpeechToText
    {
        public Task LoadAsync(string modelPath, bool useGpu, CancellationToken ct) => Task.CompletedTask;

        public Task<Transcript> TranscribeAsync(ReadOnlyMemory<float> pcm16kMono, string language, CancellationToken ct) => Task.FromResult(new Transcript("heard", language));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Detector : IVoiceActivityDetector
    {
        public int FrameSize => 512;

        public Task LoadAsync(string modelPath, CancellationToken ct) => Task.CompletedTask;

        public float GetSpeechProbability(ReadOnlySpan<float> frame) => frame[0] > 0 ? 1 : 0;

        public void Reset()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Voice(FakeEngine engine) : ITextToSpeech
    {
        public IReadOnlyList<VoiceInfo> Voices { get; } = [new("v", "V", "en-US", VoiceGender.Male), new("w", "W", "en-US", VoiceGender.Female)];

        public int SampleRate => 1000;

        public bool DesignsVoices => engine.DesignsVoices;

        public bool CopiesVoices => engine.DesignsVoices;

        public Task<SpeechAudio> DesignVoiceAsync(string description, string text, CancellationToken ct) => Task.FromResult(new SpeechAudio([0.5f], SampleRate));

        public void AddVoice(VoiceInfo voice, SpeechAudio sample, string sampleText) => engine.Note("add voice " + voice.Id);

        public Task LoadAsync(string modelPath, CancellationToken ct)
        {
            engine.Note("load voice " + Path.GetFileNameWithoutExtension(modelPath));
            return Task.CompletedTask;
        }

        public async Task<SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, CancellationToken ct)
        {
            engine.SpokeWith = voiceId;
            engine.Heard.Enqueue($"{voiceId}: {text}");
            engine.Spoken.Enqueue(text);
            if (engine.HoldsVoice)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return new SpeechAudio([0.5f], SampleRate);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Painter(FakeEngine engine) : IImageGenerator
    {
        private bool _isDisposed;

        public Task LoadAsync(ImageModelOptions options, CancellationToken ct)
        {
            engine.Note("load art");
            return Task.CompletedTask;
        }

        public async Task<byte[]> GeneratePngAsync(ImageRequest request, IProgress<double>? progress, CancellationToken ct)
        {
            engine.Painted = request.Prompt;
            await engine.Drawing.Task.WaitAsync(ct);
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            return PngEncoder.Encode(new byte[12], 2, 2);
        }

        public ValueTask DisposeAsync()
        {
            _isDisposed = true;
            engine.Note("unload art");
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed class FakeMicrophone : IAudioInput
{
    public bool IsMissing { get; set; }

    /// <summary>What it hears first; after that it hears nothing more.</summary>
    public float[] Sound { get; set; } = [];

    public async IAsyncEnumerable<float[]> CaptureAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        if (IsMissing)
        {
            throw new EngineException("Nothing is plugged in.") { IsSoundProblem = true };
        }

        foreach (var block in Sound.Chunk(1600))
        {
            yield return block;
        }

        await Task.Delay(Timeout.Infinite, ct);
    }
}

internal sealed class FakeSpeakers : IAudioOutput, IAudioSession
{
    public SoundPlace? Place { get; private set; }

    public Task<IAudioSession> OpenAsync(int sampleRate, CancellationToken ct, SoundPlace? place = null)
    {
        Place = place;
        return Task.FromResult<IAudioSession>(this);
    }

    public Task Enqueue(SpeechAudio audio, Action? started = null)
    {
        started?.Invoke();
        return Task.CompletedTask;
    }

    public void Clear()
    {
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
