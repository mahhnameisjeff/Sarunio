using System.IO;
using Sarunio.Core;
using Sarunio.Core.Audio;
using Sarunio.Core.Conversation;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.App.Services;

/// <summary>What all screens share: the engines, the app's only ModelManager, and the hardware.</summary>
public sealed class AppServices : IAsyncDisposable
{
    private readonly Task<BackendRegistry> _backends;
    private Task<HardwareInfo> _hardware;
    private readonly Lazy<Task<ModelManager>> _models;
    private readonly SemaphoreSlim _modelUse = new(1, 1);

    public AppServices()
        : this(Task.Run(() => BackendRegistry.Discover(AppContext.BaseDirectory)), HardwareInfo.DetectAsync())
    {
    }

    internal AppServices(Task<BackendRegistry> backends, Task<HardwareInfo> hardware)
    {
        (_backends, _hardware) = (backends, hardware);
        _models = new(async () =>
        {
            // An engine only learns which graphics card to use when its library is loaded, so that has to wait for the choice.
            await _hardware;
            return new ModelManager(await _backends, async ct => await (await _hardware).RefreshAsync(ct));
        });
    }

    /// <summary>Makes every engine use the same graphics card. Only once, before anything asks for the hardware or an engine.</summary>
    /// <param name="name">From <see cref="GraphicsCard.List"/>; null leaves it to the app.</param>
    public void UseGraphicsCard(string? name)
    {
        var detected = _hardware;
        _hardware = Task.Run(async () => GraphicsCard.Use(await detected, name));
    }

    /// <summary>Where a voice is played when it is tried outside a conversation: the speakers of the settings, or a stand-in for tests.</summary>
    internal Func<AppSettings, IAudioOutput> OpenSpeakers { get; init; } = settings => new AudioPlayer { Volume = settings.Volume, Device = settings.Speaker };

    /// <summary>What the models are used for right now, to follow "until". Empty when nobody holds them.</summary>
    public string ModelsUsedFor { get; private set; } = "";

    /// <summary>
    /// Whoever loads, uses or unloads models holds this, so no screen takes a model away from another. A running
    /// conversation does not hold it; who needs other models pauses it first.
    /// </summary>
    /// <param name="what">To follow "until", for example "the portrait is drawn".</param>
    public async Task<IDisposable> UseModelsAsync(string what, CancellationToken ct = default)
    {
        await _modelUse.WaitAsync(ct);
        ModelsUsedFor = what;
        return new ModelUse(this);
    }

    public Task<BackendRegistry> GetBackendsAsync() => _backends;

    public Task<ModelManager> GetModelsAsync() => _models.Value;

    /// <summary>The hardware with the memory that is free right now.</summary>
    public async Task<HardwareInfo> MeasureAsync(CancellationToken ct = default) => await (await _hardware.WaitAsync(ct)).RefreshAsync(ct);

    /// <summary>Keeps right what Setup has chosen. Looks at the disk, so not for the UI thread.</summary>
    /// <exception cref="InvalidDataException">The settings or the list of suggested models cannot be read.</exception>
    public async Task<SetupKeeper> GetSetupKeeperAsync(CancellationToken ct = default)
    {
        var folder = await ModelsFolder.LoadAsync(AppFolders.Data, ct);
        return new SetupKeeper(AppFolders.Data, folder, await StarterCatalog.LoadAsync(AppFolders.Starter, ct), new PartInstaller(AppFolders.Root), await _hardware.WaitAsync(ct),
            FreeSpace.Look(folder.FullPath, AppFolders.Root));
    }

    /// <summary>Every voice a character can have here, without loading any. Empty when the library cannot be read.</summary>
    /// <param name="language">What the user speaks. Voice models that do not speak it are left out when another one does.</param>
    internal Task<IReadOnlyList<ViewModels.VoiceChoice>> ListVoicesAsync(string? language) => Task.Run(async () =>
    {
        try
        {
            var backends = await GetBackendsAsync();
            var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends);
            var models = TalkModels.ListVoices(library, await Profiles.LoadAsync(AppFolders.Data));
            StarterCatalog? catalog = null;
            try
            {
                catalog = await StarterCatalog.LoadAsync(AppFolders.Starter);
                models = models.Any(m => catalog.MaySpeak(m, language)) ? [.. models.Where(m => catalog.MaySpeak(m, language))] : models;
            }
            catch (Exception e) when (IsExpected(e))
            {
                // Then every voice counts as fitting.
            }

            return (IReadOnlyList<ViewModels.VoiceChoice>)[.. VoiceSelection.ListAll(models, backends, language).Select(v => new ViewModels.VoiceChoice(v.Voice, v.Model,
                Mode.Current.IsSimple && catalog is not null ? ModelsInUse.NameOf(v.Model, catalog) : Path.GetFileNameWithoutExtension(v.Model.Source.Path) ?? v.Model.Id))];
        }
        catch (Exception e) when (IsExpected(e))
        {
            DebugLog.Write("Voices", "The voices could not be listed", e.Message);
            return [];
        }
    });

    /// <summary>Memory for a new set of models. What is loaded now makes room for it, so that counts as free.</summary>
    public async Task<MemoryBudget> GetBudgetAsync(CancellationToken ct = default) =>
        (await GetModelsAsync()).BudgetWithoutLoaded(await MeasureAsync(ct));

    /// <summary>Loads an image model next to the models in use, when it fits there; see <see cref="ModelManager.TryLoadImageBesideAsync"/>.</summary>
    /// <returns>True when it is loaded, so a conversation can go on meanwhile.</returns>
    public Task<bool> TryLoadBesideAsync(ModelEntry entry, CancellationToken ct) => Task.Run(async () =>
        entry.Role == ModelRole.Image && await (await GetModelsAsync()).TryLoadImageBesideAsync(entry, ct: ct) is not null, ct);

    /// <summary>
    /// Loads a model and lets it do something small. No conversation may be running, unless <see cref="TryLoadBesideAsync"/>
    /// has loaded it.
    /// </summary>
    /// <returns>What happened, in words for the user.</returns>
    public Task<string> TestAsync(ModelEntry entry, CancellationToken ct) => Task.Run(async () =>
    {
        var models = await GetModelsAsync();
        if (!models.IsLoaded(entry))
        {
            // An image model may stay: loading the model to test makes it leave when they do not fit together.
            await models.UnloadExceptAsync([entry, .. models.LoadedImage is { } image ? [image] : Array.Empty<ModelEntry>()], ct);
        }

        var time = TimeProvider.System;
        var started = time.GetTimestamp();
        string Seconds(long since) => $"{time.GetElapsedTime(since).TotalSeconds:F1} s";
        switch (entry.Role)
        {
            case ModelRole.Chat:
                var chat = await models.LoadChatAsync(entry, ct);
                var loading = Seconds(started);
                started = time.GetTimestamp();
                var reply = "";
                await foreach (var piece in chat.Engine.StreamReplyAsync(
                    [new(ChatRole.User, "Say hello in one short sentence.")], chat.Entry.Sampler ?? new SamplerSettings(), ct))
                {
                    reply += piece;
                }

                var reduced = chat.ReducedFrom is { } wanted ? $" Memory only allowed a context of {chat.Fit.ContextSize:N0} instead of {wanted:N0}." : "";
                return $"It works. Loaded in {loading}, answered in {Seconds(started)}: “{reply.Trim()}”{reduced}";

            case ModelRole.Tts:
                var voice = await models.LoadVoiceAsync(entry, ct);
                var settings = await AppSettings.LoadAsync(AppFolders.Data, ct);
                voice.Engine.UseLanguage("en");
                await new Speaker(OpenSpeakers(settings)) { Speakable = new Speakable(settings.Pronunciations) }.SpeakAsync(
                    voice.Engine, Once("Hello, nice to meet you. This is how I sound."), voice.Engine.Voices[0].Id, 1, null, ct);
                return $"It works. You just heard {voice.Engine.Voices[0].Name}, one of {voice.Engine.Voices.Count} voices.";

            case ModelRole.Stt:
                var speech = await models.LoadSpeechToTextAsync(entry, ct);
                loading = Seconds(started);
                started = time.GetTimestamp();
                await speech.Engine.TranscribeAsync(new float[SpeechFormat.SampleRate * 5], entry.Settings.Language ?? "en", ct);
                return $"It works. Loaded in {loading}, and five seconds of sound take {Seconds(started)} on the {(speech.UsesGpu ? "GPU" : "processor")}.";

            case ModelRole.Image:
                var image = await models.TryLoadImageBesideAsync(entry, ct: ct) ?? await models.LoadImageAsync(entry, ct);
                loading = Seconds(started);
                started = time.GetTimestamp();
                await image.Engine.GeneratePngAsync(new ImageRequest("a lighthouse on a cliff at sunset")
                {
                    Settings = (entry.Image ?? new ImageSettings()) with { Size = 512, Steps = 4 },
                }, null, ct);
                return $"It works. Loaded in {loading}, and a small test picture took {Seconds(started)}{(image.UsesGpuMemory ? "" : ", from RAM because GPU memory is short")}.";

            default:
                throw new ModelLibraryException("This kind of model cannot be tested in this version yet.");
        }
    }, ct);

    /// <summary>Writes the report about this PC, for the user to read and to give to whom they want.</summary>
    /// <param name="version">Of the app.</param>
    public Task<string> CreateReportAsync(string version, CancellationToken ct = default) =>
        Task.Run(async () => await PcReport.CreateAsync(version, await MeasureAsync(ct), await GetBackendsAsync(), ct), ct);

    /// <summary>Listens to the noise and to the user, and writes down what was said, with the model that conversations use.</summary>
    /// <param name="speakNow">Called when the user should speak.</param>
    /// <param name="levelChanged">Gets the loudest sample of each frame, from 0 to 1.</param>
    /// <param name="listened">Called when the microphone is closed again.</param>
    public Task<MicrophoneVerdict> TestMicrophoneAsync(IAudioInput input, Action speakNow, Action<float> levelChanged, Action listened, CancellationToken ct) => Task.Run(async () =>
    {
        var models = await GetModelsAsync();
        await using var detector = await models.LoadNewDetectorAsync(ct);
        var result = await MicrophoneTest.RunAsync(input, detector, speakNow, levelChanged, ct);
        listened();
        return MicrophoneTest.Describe(result.Sound, result.Speech.Length == 0 ? null : await UnderstandAsync(models, result.Speech, ct));
    }, ct);

    /// <returns>Null when there is no model for it yet.</returns>
    private async Task<string?> UnderstandAsync(ModelManager models, float[] speech, CancellationToken ct)
    {
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, await GetBackendsAsync(), ct);
        var entry = TalkModels.ListInUse(library, await Profiles.LoadAsync(AppFolders.Data, ct)).FirstOrDefault(e => e.Role == ModelRole.Stt);
        if (entry is null || !library.IsUsable(entry))
        {
            return null;
        }

        using var use = await UseModelsAsync("the microphone is tested", ct);
        var recogniser = await models.LoadSpeechToTextAsync(entry, ct);
        var language = (await AppSettings.LoadAsync(AppFolders.Data, ct)).Language ?? entry.Settings.Language ?? "en";
        return (await recogniser.Engine.TranscribeAsync(speech, language, ct)).Text;
    }

    public async ValueTask DisposeAsync()
    {
        if (_models.IsValueCreated)
        {
            await (await _models.Value).DisposeAsync();
        }
    }

    /// <summary>Problems with a message for the user, as opposed to mistakes in the app.</summary>
    public static bool IsExpected(Exception e) =>
        e is EngineException or ModelLibraryException or Core.Characters.SceneException or InvalidDataException or IOException or UnauthorizedAccessException;

    /// <summary>Everything but a cancellation can be shown. What nobody expected is written to the log as well.</summary>
    public static bool CanShow(Exception e) => e is not OperationCanceledException;

    /// <summary>The message for the user. For unexpected errors it says where the details are.</summary>
    public static string Describe(Exception e)
    {
        DebugLog.Write("Problem", e.Message, e.ToString());
        if (IsExpected(e))
        {
            // The message is for the user, and what is behind it for whoever has to help.
            var message = PlainWords.Describe(e, Mode.Current.ChoosesModels);
            if (e.InnerException is not null and not OperationCanceledException || message != e.Message)
            {
                CrashLog.Write(AppFolders.Data, $"Behind the message: {message}", message != e.Message ? e : e.InnerException!);
            }

            return message;
        }

        CrashLog.Write(AppFolders.Data, "Shown to the user", e);
        return $"Something unexpected went wrong ({e.GetType().Name}). Details are in {CrashLog.PathIn(AppFolders.Data)}.";
    }

    private static async IAsyncEnumerable<string> Once(string text)
    {
        await Task.CompletedTask;
        yield return text;
    }

    private sealed class ModelUse(AppServices services) : IDisposable
    {
        private bool _isReleased;

        public void Dispose()
        {
            if (!_isReleased)
            {
                _isReleased = true;
                services.ModelsUsedFor = "";
                services._modelUse.Release();
            }
        }
    }
}
