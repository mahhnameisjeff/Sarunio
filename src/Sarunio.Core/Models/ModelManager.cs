using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Models.Files;
using Sarunio.Core.Recall;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Models;

/// <param name="Fit">The estimate the model was loaded with.</param>
public sealed record LoadedChatModel(ModelEntry Entry, ILlmEngine Engine, FitEstimate Fit)
{
    /// <summary>The context size the user wanted, when memory only allowed a smaller one.</summary>
    public int? ReducedFrom { get; init; }

    /// <summary>What the file says about its size; null when that is not known.</summary>
    public ChatModelShape? Shape { get; init; }

    /// <summary>Room for thoughts in each answer, see <see cref="ModelSettings.ThinkingTokensFor"/>.</summary>
    public int ThinkingTokens => Entry.Settings.ThinkingTokensFor(Shape);

    /// <summary>
    /// It can be asked something short between two turns, and the next reply comes as soon as without. For that it has to
    /// run on the graphics card alone and keep a copy of the conversation, which otherwise has to be read again.
    /// </summary>
    public bool CanAskBetweenTurns { get; init; }
}

public sealed record LoadedVoiceModel(ModelEntry Entry, ITextToSpeech Engine)
{
    /// <summary>It takes graphics memory that the chat model then lacks.</summary>
    public bool UsesGpu { get; init; }

    public long GpuBytes { get; init; }

    /// <inheritdoc cref="LoadedSpeechModel.RestingBytes"/>
    public long RestingBytes { get; init; }

    public long RamBytes { get; init; }
}

/// <param name="UsesGpu">False when there was not enough GPU memory, which makes recognition slower.</param>
public sealed record LoadedSpeechModel(ModelEntry Entry, ISpeechToText Engine, bool UsesGpu)
{
    /// <summary>The most it takes, while it works.</summary>
    public long GpuBytes { get; init; }

    /// <summary>The part of <see cref="GpuBytes"/> it had taken when it was loaded, as Windows reports it; 0 when Windows does not tell.</summary>
    public long RestingBytes { get; init; }

    public long RamBytes { get; init; }
}

/// <summary>An embedding model, which always runs on the processor.</summary>
public sealed record LoadedEmbeddingModel(ModelEntry Entry, IEmbeddingEngine Engine)
{
    public long RamBytes { get; init; }

    public SearchWords Words { get; init; } = SearchWords.None;

    public RecallLimits Limits { get; init; } = RecallLimits.Usual;

    /// <summary>What a character can recall with it.</summary>
    /// <inheritdoc cref="RecallIndex(IEmbeddingEngine, string, Character, string, long, ChatHistoryStore?)"/>
    public RecallIndex CreateIndex(Characters.Character character, string userName, long conversationId, Characters.ChatHistoryStore? store) =>
        new(Engine, RecallIndex.NameOf(Entry), character, userName, conversationId, store) { Words = Words, Limits = Limits };
}

/// <param name="UsesGpuMemory">False when the model stays in RAM because GPU memory is short, which makes drawing slower.</param>
public sealed record LoadedImageModel(ModelEntry Entry, IImageGenerator Engine, bool UsesGpuMemory)
{
    /// <summary>
    /// What it takes while it draws, and only then. Windows reports it as free in between, but other models must leave it,
    /// or the next picture spills into shared memory and takes many times as long.
    /// </summary>
    public long GpuBytes { get; init; }

    /// <summary>The part of <see cref="GpuBytes"/> that grows with the size of the picture.</summary>
    public long WorkingBytes { get; init; }
}

/// <summary>The only part of the app that loads and unloads models, so two screens can never fill the GPU at once.</summary>
public sealed class ModelManager(BackendRegistry backends, Func<CancellationToken, Task<HardwareInfo>>? detectHardware = null) : IAsyncDisposable
{
    /// <summary>With less, a character forgets what was said a moment ago.</summary>
    private const int SmallestRetryContext = 2048;

    private readonly Func<CancellationToken, Task<HardwareInfo>> _detectHardware = detectHardware ?? HardwareInfo.DetectAsync;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LoadedChatModel? _chat;
    private LoadedVoiceModel? _voice;
    private LoadedSpeechModel? _speech;
    private LoadedImageModel? _image;
    private LoadedEmbeddingModel? _embedding;
    private IVoiceActivityDetector? _detector;
    private ITurnEndDetector? _turnEnd;

    /// <summary>Roughly what the loaded models take, and what the image model takes while it draws.</summary>
    public long GpuBytes => TalkingGpuBytes + (_image?.GpuBytes ?? 0);

    /// <summary>What Windows reports as taken as long as they are loaded.</summary>
    private long TalkingGpuBytes => (_chat?.Fit.GpuBytes ?? 0) + (_speech?.GpuBytes ?? 0) + (_voice?.GpuBytes ?? 0);

    /// <summary>
    /// What the voice and speech recognition will take beyond what they have now. They get their working memory only when
    /// they have to say or hear something long, and a chat model that filled it by then makes them stall. Both run in this
    /// program. They take turns, one while the user talks and the other after that, so the larger of the two is enough. Zero
    /// when Windows does not tell.
    /// </summary>
    private long StillToComeBytes(HardwareInfo hardware)
    {
        if (OwnBytes(hardware) is not { } own)
        {
            return 0;
        }

        var both = (_speech?.GpuBytes ?? 0) + (_voice?.GpuBytes ?? 0) - own;
        var larger = Math.Max((_speech?.GpuBytes ?? 0) - (_speech?.RestingBytes ?? 0), (_voice?.GpuBytes ?? 0) - (_voice?.RestingBytes ?? 0));
        return Math.Max(0, Math.Min(both, larger));
    }

    private static long? OwnBytes(HardwareInfo hardware) => (long?)MemoryBudget.ChooseGpu(hardware)?.OwnVramBytes;

    /// <summary>What this program has taken since a model began to load.</summary>
    private async Task<long> TakenSinceAsync(HardwareInfo before, CancellationToken ct) =>
        OwnBytes(before) is { } had && OwnBytes(await _detectHardware(ct).ConfigureAwait(false)) is { } has ? Math.Max(0, has - had) : 0;

    /// <summary>
    /// What would be free if nothing was loaded, for the question whether other models would fit: those that are loaded
    /// leave first. The image model is not a part of it, because Windows reports its memory as free while it does not draw.
    /// </summary>
    /// <param name="hardware">As it is now, with the loaded models.</param>
    public MemoryBudget BudgetWithoutLoaded(HardwareInfo hardware)
    {
        var ram = (_chat?.Fit.RamBytes ?? 0) + (_speech?.RamBytes ?? 0) + (_voice?.RamBytes ?? 0) + (_embedding?.RamBytes ?? 0);
        var gpu = MemoryBudget.ChooseGpu(hardware);

        // Without a report from Windows the budget is that of an empty card already.
        return MemoryBudget.From(hardware with
        {
            FreeRamBytes = Math.Min(hardware.TotalRamBytes, hardware.FreeRamBytes + (ulong)ram),
            Gpus = [.. hardware.Gpus.Select(g => g == gpu && g.FreeVramBytes is { } free ? g with { FreeVramBytes = Math.Min(g.TotalVramBytes, free + (ulong)(TalkingGpuBytes - StillToComeBytes(hardware))) } : g)],
        });
    }

    /// <summary>The image model that is loaded, or null. It stays next to other models for as long as they all fit.</summary>
    public ModelEntry? LoadedImage => _image?.Entry;

    /// <summary>Whether using this model would change nothing.</summary>
    public bool IsLoaded(ModelEntry entry) =>
        new[] { _chat is { Engine.IsAlive: true } chat ? chat.Entry : null, _speech?.Entry, _voice?.Entry, _image?.Entry, _embedding is { Engine.IsAlive: true } embedding ? embedding.Entry : null }.Any(loaded => loaded is not null && loaded.IsSameAs(entry));

    /// <summary>
    /// First step of a switch: unloads every model the new set does not use, so old and new never share the memory.
    /// </summary>
    public async Task UnloadExceptAsync(IReadOnlyCollection<ModelEntry> needed, CancellationToken ct = default)
    {
        bool IsNeeded(ModelEntry entry) => needed.Any(entry.IsSameAs);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_chat is { } chat && !IsNeeded(chat.Entry))
            {
                await UnloadChatAsync().ConfigureAwait(false);
            }

            if (_speech is { } speech && !IsNeeded(speech.Entry))
            {
                await UnloadSpeechAsync().ConfigureAwait(false);
            }

            if (_voice is { } voice && !IsNeeded(voice.Entry))
            {
                await UnloadVoiceAsync().ConfigureAwait(false);
            }

            if (_image is { } image && !IsNeeded(image.Entry))
            {
                await UnloadImageAsync().ConfigureAwait(false);
            }

            if (_embedding is { } embedding && !IsNeeded(embedding.Entry))
            {
                await UnloadEmbeddingAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Takes the chat model out of memory, because it does not work any more.</summary>
    public async Task UnloadChatAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await UnloadChatAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Loads a chat model after unloading the current one. Does nothing when it is already loaded.</summary>
    /// <exception cref="ModelLibraryException">The model cannot be used or will not fit.</exception>
    /// <exception cref="EngineException">The engine failed to load it.</exception>
    /// <exception cref="InvalidDataException">The file is damaged or incomplete.</exception>
    public async Task<LoadedChatModel> LoadChatAsync(ModelEntry entry, CancellationToken ct = default)
    {
        entry = ModelLibrary.FindAgain(entry);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_chat is { Engine.IsAlive: true } current && current.Entry.IsSameAs(entry))
            {
                return current;
            }

            var factory = FindBackend<ILlmBackendFactory>(entry, "hold a conversation");
            var path = FindFile(entry);
            var file = await ModelFileInspector.InspectAsync(path, ct).ConfigureAwait(false);
            ThrowIfUnusable(factory, file, entry);
            await UnloadChatAsync().ConfigureAwait(false);
            if (_image is { } image)
            {
                // The image model may stay when the chat model gets the same layers and context next to it.
                var hardware = await _detectHardware(ct).ConfigureAwait(false);
                var load = new ModelLoad(file, entry.Settings, factory.UsesGpu);
                var budget = BudgetNextToLoaded(hardware);
                var next = FitEstimator.Estimate(load, budget);
                var alone = FitEstimator.Estimate(load, budget with { GpuBytes = budget.GpuBytes + image.GpuBytes });
                if (next.Level == FitLevel.Red || (next.GpuLayers, next.ExpertLayersInRam, next.ContextSize) != (alone.GpuLayers, alone.ExpertLayersInRam, alone.ContextSize))
                {
                    await UnloadImageAsync().ConfigureAwait(false);
                }
            }

            return _chat = await LoadChatWithRetryAsync(entry, factory, file, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Estimates can be slightly off, so a model that runs out of memory gets a second chance with half the context.</summary>
    private async Task<LoadedChatModel> LoadChatWithRetryAsync(ModelEntry entry, ILlmBackendFactory factory, ModelFileInfo file, CancellationToken ct)
    {
        int? reducedFrom = null;
        var settings = entry.Settings;
        while (true)
        {
            // Measured after unloading, so the memory of the previous model counts as free.
            var hardware = await _detectHardware(ct).ConfigureAwait(false);
            var budget = BudgetNextToLoaded(hardware);
            var fit = FitEstimator.Estimate(new ModelLoad(file, settings, factory.UsesGpu), budget);
            if ((fit.Level == FitLevel.Red && !fit.IsWorthTrying) || fit is not { ContextSize: { } context, GpuLayers: { } layers })
            {
                throw new ModelLibraryException($"'{entry.Id}' does not fit into memory. Close other programs, lower its context size, or choose a smaller model.") { Plain = PlainWords.NoMemoryFor(entry.Role) };
            }

            var options = new LlmOptions(file.Path, settings, context, layers, layers > 0 ? MemoryBudget.ChooseGpu(hardware) : null)
            {
                ExpertLayersInRam = fit.ExpertLayersInRam,
                ThinkingTokens = settings.ThinkingTokensFor(file.Chat),
                Format = file.Chat?.Format,
                NeedsFormat = file.Chat?.HasTemplate == false,
                IsEntirelyOnGpu = fit.IsEntirelyOnGpu,
                ConversationCopyBytes = FitEstimator.EstimateConversationCopy(fit, budget),
            };
            try
            {
                var place = layers == 0 ? "on the processor" : $"{layers} of {fit.TotalLayers} layers on the graphics card"
                    + (fit.ExpertLayersInRam > 0 ? $", the experts of {fit.ExpertLayersInRam} in RAM" : "");
                var run = RunNotes.Start(entry.Role, RunNotes.Describe(file), $"{place}, context {context}");
                var engine = await LoadAsync<ILlmEngine>(new LoggedChat(factory.CreateEngine(), run), e => e.LoadAsync(options, ct)).ConfigureAwait(false);
                return new LoadedChatModel(entry, engine, fit)
                {
                    ReducedFrom = reducedFrom,
                    Shape = file.Chat,
                    CanAskBetweenTurns = options is { IsEntirelyOnGpu: true, ConversationCopyBytes: > 0 },
                };
            }
            catch (EngineException e) when (e.IsOutOfMemory && _image is not null)
            {
                // Estimates can be off. The picture model gives way before the conversation loses context.
                await UnloadImageAsync().ConfigureAwait(false);
            }
            catch (EngineException e) when (e.IsOutOfMemory && reducedFrom is null && context / 2 >= SmallestRetryContext)
            {
                reducedFrom = context;
                settings = settings with { ContextSize = context / 2 };
            }
        }
    }

    /// <summary>The voices of a model and what it can do, without loading it. Looks at files, so not for the UI thread.</summary>
    /// <exception cref="ModelLibraryException">The model cannot be used.</exception>
    /// <exception cref="EngineException">Its engine is not installed, or cannot read its files.</exception>
    public VoiceModelInfo DescribeVoice(ModelEntry entry)
    {
        entry = ModelLibrary.FindAgain(entry);
        return FindBackend<ITtsBackendFactory>(entry, "speak").Describe(FindFile(entry));
    }

    /// <summary>Loads a voice model after unloading the current one. Does nothing when it is already loaded.</summary>
    /// <exception cref="ModelLibraryException">The model cannot be used.</exception>
    /// <exception cref="EngineException">The engine failed to load it.</exception>
    public async Task<LoadedVoiceModel> LoadVoiceAsync(ModelEntry entry, CancellationToken ct = default)
    {
        entry = ModelLibrary.FindAgain(entry);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_voice is { } current && current.Entry.IsSameAs(entry))
            {
                return current;
            }

            var factory = FindBackend<ITtsBackendFactory>(entry, "speak");
            var path = FindFile(entry);
            var file = await InspectVoiceAsync(path, ct).ConfigureAwait(false);
            await UnloadVoiceAsync().ConfigureAwait(false);
            var run = RunNotes.Start(entry.Role, $"{factory.DisplayName}, {RunNotes.Size(file.SizeBytes)}", PlaceOf(factory.UsesGpu));
            var resting = 0L;
            var before = await _detectHardware(ct).ConfigureAwait(false);
            var engine = await LoadAsync<ITextToSpeech>(new LoggedVoice(factory.CreateEngine(), run), async e =>
            {
                await e.LoadAsync(path, ct).ConfigureAwait(false);
                resting = await TakenSinceAsync(before, ct).ConfigureAwait(false);
            }).ConfigureAwait(false);

            // A voice is loaded in one piece where its engine wants it, whether there is room or not.
            var load = new ModelLoad(file, entry.Settings, factory.UsesGpu);
            var fit = FitEstimator.Estimate(load, new MemoryBudget(long.MaxValue, long.MaxValue));
            return _voice = new LoadedVoiceModel(entry, engine) { UsesGpu = factory.UsesGpu, GpuBytes = fit.GpuBytes, RestingBytes = resting, RamBytes = fit.RamBytes };
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Only for the estimate. Whether the file is any good, its engine says.</summary>
    private static async Task<ModelFileInfo> InspectVoiceAsync(string path, CancellationToken ct)
    {
        try
        {
            return await ModelFileInspector.InspectAsync(path, ct).ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            return new ModelFileInfo(path, new FileInfo(path).Length, ModelFileFormat.Unknown);
        }
    }

    /// <summary>
    /// Loads a speech recognition model after unloading the current one. Load it before the chat model: that one can
    /// be split to fit into what is left, this one cannot.
    /// </summary>
    /// <exception cref="ModelLibraryException">The model cannot be used or will not fit.</exception>
    /// <exception cref="EngineException">The engine failed to load it.</exception>
    /// <exception cref="InvalidDataException">The file is damaged or incomplete.</exception>
    public async Task<LoadedSpeechModel> LoadSpeechToTextAsync(ModelEntry entry, CancellationToken ct = default)
    {
        entry = ModelLibrary.FindAgain(entry);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_speech is { } current && current.Entry.IsSameAs(entry))
            {
                return current;
            }

            var factory = FindBackend<ISttBackendFactory>(entry, "recognise speech");
            var path = FindFile(entry);
            var file = await ModelFileInspector.InspectAsync(path, ct).ConfigureAwait(false);
            await UnloadSpeechAsync().ConfigureAwait(false);
            var load = new ModelLoad(file, entry.Settings, factory.UsesGpu);
            var fit = FitEstimator.Estimate(load, BudgetNextToLoaded(await _detectHardware(ct).ConfigureAwait(false)));
            if (_image is not null && factory.UsesGpu && fit.GpuBytes == 0)
            {
                // Recognition on the processor makes every turn slower; the picture model gives way.
                await UnloadImageAsync().ConfigureAwait(false);
                fit = FitEstimator.Estimate(load, BudgetNextToLoaded(await _detectHardware(ct).ConfigureAwait(false)));
            }

            if (fit.Level == FitLevel.Red)
            {
                throw new ModelLibraryException($"'{entry.Id}' does not fit into memory. Close other programs or choose a smaller model.") { Plain = PlainWords.NoMemoryFor(entry.Role) };
            }

            var useGpu = fit.GpuBytes > 0;
            var run = RunNotes.Start(entry.Role, RunNotes.Describe(file), PlaceOf(useGpu));
            var before = await _detectHardware(ct).ConfigureAwait(false);
            var resting = 0L;
            var engine = await LoadAsync<ISpeechToText>(new LoggedHearing(factory.CreateEngine(), run), async e =>
            {
                await e.LoadAsync(path, useGpu, ct).ConfigureAwait(false);
                resting = await TakenSinceAsync(before, ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
            return _speech = new LoadedSpeechModel(entry, engine, useGpu) { GpuBytes = fit.GpuBytes, RestingBytes = resting, RamBytes = fit.RamBytes };
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Loads an image model next to the models that are loaded, when it fits entirely into the GPU memory they leave.
    /// Nothing else is unloaded, so a conversation can go on while it draws.
    /// </summary>
    /// <param name="isLarge">For <see cref="Images.ImageQuality.Best"/>, which draws again at a larger size and needs about twice the working memory.</param>
    /// <returns>
    /// Null when it does not fit there, or a loaded one has no room left to draw; then <see cref="LoadImageAsync"/> makes
    /// room, without a conversation running.
    /// </returns>
    /// <exception cref="ModelLibraryException">The model cannot be used.</exception>
    /// <exception cref="EngineException">The engine failed to load it.</exception>
    /// <exception cref="InvalidDataException">The file is damaged or incomplete.</exception>
    public async Task<LoadedImageModel?> TryLoadImageBesideAsync(ModelEntry entry, bool isLarge = false, CancellationToken ct = default)
    {
        var workingScale = isLarge ? 2 : 1;
        entry = ModelLibrary.FindAgain(entry);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_image is { } current && (current.Entry with { Image = entry.Image }).IsSameAs(entry))
            {
                // Other models may have come since it was loaded, and it needs its memory now. Without a report from
                // Windows, everything else that is loaded counts as taken.
                var now = await _detectHardware(ct).ConfigureAwait(false);
                var room = MemoryBudget.From(now).GpuBytes
                    - (MemoryBudget.ChooseGpu(now) is { FreeVramBytes: null } ? GpuBytes - current.GpuBytes : StillToComeBytes(now));
                return current.UsesGpuMemory && room >= current.GpuBytes + (current.WorkingBytes * (workingScale - 1)) ? _image = current with { Entry = entry } : null;
            }

            var factory = FindBackend<IImageBackendFactory>(entry, "draw");
            var path = FindFile(entry);
            var file = await ModelFileInspector.InspectAsync(path, ct).ConfigureAwait(false);
            if (file.Image is not { } shape)
            {
                throw new ModelLibraryException($"'{entry.Id}' is not an image model.");
            }

            ThrowIfUnusable(factory, file, entry);
            await UnloadImageAsync().ConfigureAwait(false);
            var hardware = await _detectHardware(ct).ConfigureAwait(false);
            var budget = BudgetNextToLoaded(hardware);
            var fit = FitEstimator.Estimate(new ModelLoad(file, entry.Settings, factory.UsesGpu), budget);
            if (fit.GpuBytes == 0 || budget.GpuBytes - fit.GpuBytes < fit.WorkingBytes * (workingScale - 1))
            {
                return null;
            }

            try
            {
                var options = new ImageModelOptions(path, shape, entry.Settings, UseGpuMemory: true) { Rocm = hardware.Rocm };
                var run = RunNotes.Start(entry.Role, RunNotes.Describe(file), PlaceOf(true));
                var engine = await LoadAsync<IImageGenerator>(new LoggedImages(factory.CreateEngine(), run), e => e.LoadAsync(options, ct)).ConfigureAwait(false);
                return _image = new LoadedImageModel(entry, engine, UsesGpuMemory: true) { GpuBytes = fit.GpuBytes, WorkingBytes = fit.WorkingBytes };
            }
            catch (EngineException e) when (e.IsOutOfMemory)
            {
                // The estimate was too hopeful; making room is the safe way.
                return null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Loads an image model, and makes room for it: the chat and speech recognition models leave the memory first. So
    /// no conversation may be running. Try <see cref="TryLoadImageBesideAsync"/> first, which needs no room.
    /// </summary>
    /// <exception cref="ModelLibraryException">The model cannot be used or will not fit.</exception>
    /// <exception cref="EngineException">The engine failed to load it.</exception>
    /// <exception cref="InvalidDataException">The file is damaged or incomplete.</exception>
    public async Task<LoadedImageModel> LoadImageAsync(ModelEntry entry, CancellationToken ct = default)
    {
        entry = ModelLibrary.FindAgain(entry);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Other drawing settings need no new load; they come with each request. The room is made all the same.
            if (_image is { } current && (current.Entry with { Image = entry.Image }).IsSameAs(entry))
            {
                await UnloadChatAsync().ConfigureAwait(false);
                await UnloadSpeechAsync().ConfigureAwait(false);
                return _image = current with { Entry = entry };
            }

            var factory = FindBackend<IImageBackendFactory>(entry, "draw");
            var path = FindFile(entry);
            var file = await ModelFileInspector.InspectAsync(path, ct).ConfigureAwait(false);
            if (file.Image is not { } shape)
            {
                throw new ModelLibraryException($"'{entry.Id}' is not an image model.");
            }

            ThrowIfUnusable(factory, file, entry);
            await UnloadImageAsync().ConfigureAwait(false);
            await UnloadChatAsync().ConfigureAwait(false);
            await UnloadSpeechAsync().ConfigureAwait(false);
            var hardware = await _detectHardware(ct).ConfigureAwait(false);
            var fit = FitEstimator.Estimate(new ModelLoad(file, entry.Settings, factory.UsesGpu), MemoryBudget.From(hardware));
            if (fit.Level == FitLevel.Red)
            {
                throw new ModelLibraryException($"'{entry.Id}' does not fit into memory. Close other programs or choose a smaller model.") { Plain = PlainWords.NoMemoryFor(entry.Role) };
            }

            var onGpu = fit.GpuBytes > 0;
            try
            {
                return _image = await LoadImageAsync(onGpu).ConfigureAwait(false);
            }
            catch (EngineException e) when (e.IsOutOfMemory && onGpu)
            {
                // Estimates can be slightly off, and from RAM it needs much less.
                return _image = await LoadImageAsync(false).ConfigureAwait(false);
            }

            async Task<LoadedImageModel> LoadImageAsync(bool useGpuMemory)
            {
                var options = new ImageModelOptions(path, shape, entry.Settings, useGpuMemory) { Rocm = hardware.Rocm };
                var run = RunNotes.Start(entry.Role, RunNotes.Describe(file), useGpuMemory ? PlaceOf(true) : "on the graphics card, kept in RAM");
                var engine = await LoadAsync<IImageGenerator>(new LoggedImages(factory.CreateEngine(), run), e => e.LoadAsync(options, ct)).ConfigureAwait(false);
                return new LoadedImageModel(entry, engine, useGpuMemory) { GpuBytes = useGpuMemory ? fit.GpuBytes : 0, WorkingBytes = useGpuMemory ? fit.WorkingBytes : 0 };
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Loads an embedding model after unloading the current one, on the processor, so it takes no GPU memory. Does
    /// nothing when it is already loaded.
    /// </summary>
    /// <exception cref="ModelLibraryException">The model cannot be used or will not fit.</exception>
    /// <exception cref="EngineException">The engine failed to load it.</exception>
    /// <exception cref="InvalidDataException">The file is damaged or incomplete.</exception>
    public async Task<LoadedEmbeddingModel> LoadEmbeddingAsync(ModelEntry entry, CancellationToken ct = default)
    {
        entry = ModelLibrary.FindAgain(entry);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_embedding is { Engine.IsAlive: true } current && current.Entry.IsSameAs(entry))
            {
                return current;
            }

            var factory = FindBackend<IEmbeddingBackendFactory>(entry, "remember by meaning");
            var path = FindFile(entry);
            var file = await ModelFileInspector.InspectAsync(path, ct).ConfigureAwait(false);
            await UnloadEmbeddingAsync().ConfigureAwait(false);
            var fit = FitEstimator.Estimate(new ModelLoad(file, entry.Settings, UsesGpu: false), BudgetNextToLoaded(await _detectHardware(ct).ConfigureAwait(false)));
            if (fit.Level == FitLevel.Red)
            {
                throw new ModelLibraryException($"'{entry.Id}' does not fit into memory. Close other programs or choose a smaller model.") { Plain = PlainWords.NoMemoryFor(entry.Role) };
            }

            var run = RunNotes.Start(entry.Role, RunNotes.Describe(file), PlaceOf(false));
            var shape = file.Embedding ?? throw new ModelLibraryException($"'{entry.Id}' is not a model that can remember by meaning.");
            var limits = RecallLimits.Usual;
            var engine = await LoadAsync<IEmbeddingEngine>(new LoggedEmbedding(factory.CreateEngine(), run), async e =>
            {
                await e.LoadAsync(new EmbeddingOptions(path, shape.ContextSize, NeedsPooling: !shape.HasPooling), ct).ConfigureAwait(false);
                limits = await RecallLimits.MeasureAsync(e, shape.Words, ct).ConfigureAwait(false)
                    ?? throw new ModelLibraryException($"'{entry.Id}' cannot tell texts about the same thing from others, so it is of no use for remembering by meaning.");
            }).ConfigureAwait(false);
            DebugLog.Write("Embedding model", $"{entry.Id} was measured: it recalls what scores {limits}");
            return _embedding = new LoadedEmbeddingModel(entry, engine) { RamBytes = fit.RamBytes, Words = shape.Words, Limits = limits };
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Loads the speech detector that ships with the app. Does nothing when it is already loaded.</summary>
    /// <exception cref="EngineException">It is missing or broken.</exception>
    public async Task<IVoiceActivityDetector> LoadDetectorAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_detector is { } current)
            {
                return current;
            }

            return _detector = await LoadNewDetectorAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Another speech detector, for listening while a conversation keeps the one of <see cref="LoadDetectorAsync"/>: it
    /// remembers what it heard. It is tiny and needs no GPU. Whoever asks for it disposes it.
    /// </summary>
    /// <exception cref="EngineException">It is missing or broken.</exception>
    public async Task<IVoiceActivityDetector> LoadNewDetectorAsync(CancellationToken ct = default)
    {
        var factory = backends.ForRole(ModelRole.Vad).OfType<IVadBackendFactory>().FirstOrDefault(f => File.Exists(f.BuiltInModelPath))
            ?? throw new EngineException("The speech detector is missing. Install the app again.");
        return await LoadAsync(factory.CreateEngine(), e => e.LoadAsync(factory.BuiltInModelPath, ct)).ConfigureAwait(false);
    }

    /// <summary>Loads the detector for unfinished sentences that ships with the app. Does nothing when it is already loaded.</summary>
    /// <param name="language">Two-letter code of the language that is spoken, or "auto".</param>
    /// <returns>Null when it is not there or does not know the language. Talking works without it.</returns>
    /// <exception cref="EngineException">It is broken.</exception>
    public async Task<ITurnEndDetector?> LoadTurnEndDetectorAsync(string language, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_turnEnd is null && backends.ForRole(ModelRole.Vad).OfType<ITurnEndBackendFactory>().FirstOrDefault(f => File.Exists(f.BuiltInModelPath)) is { } factory)
            {
                _turnEnd = await LoadAsync(factory.CreateEngine(), e => e.LoadAsync(factory.BuiltInModelPath, ct)).ConfigureAwait(false);
            }

            return _turnEnd?.Understands(language) == true ? _turnEnd : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_detector is { } detector)
            {
                _detector = null;
                await detector.DisposeAsync().ConfigureAwait(false);
            }

            if (_turnEnd is { } turnEnd)
            {
                _turnEnd = null;
                await turnEnd.DisposeAsync().ConfigureAwait(false);
            }

            await UnloadImageAsync().ConfigureAwait(false);
            await UnloadSpeechAsync().ConfigureAwait(false);
            await UnloadVoiceAsync().ConfigureAwait(false);
            await UnloadChatAsync().ConfigureAwait(false);
            await UnloadEmbeddingAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// What is free for one more model next to those that are loaded. Windows usually reports the GPU memory they
    /// take; when it cannot, their estimate is subtracted instead. Either way the image model keeps what it needs to draw,
    /// and the voice and speech recognition what they need to work.
    /// </summary>
    private MemoryBudget BudgetNextToLoaded(HardwareInfo hardware)
    {
        var budget = MemoryBudget.From(hardware);
        var taken = MemoryBudget.ChooseGpu(hardware) is { FreeVramBytes: null } ? GpuBytes : (_image?.GpuBytes ?? 0) + StillToComeBytes(hardware);
        return budget with { GpuBytes = Math.Max(0, budget.GpuBytes - taken) };
    }

    private static string PlaceOf(bool usesGpu) => usesGpu ? "on the graphics card" : "on the processor";

    private static string FindFile(ModelEntry entry) => entry.Source.Path is { } path && File.Exists(path)
        ? path
        : throw new ModelLibraryException($"The file of the model '{entry.Id}' is missing: {entry.Source.Path}") { Plain = PlainWords.NoFileFor(entry.Role), IsMissing = true };

    /// <summary>Before anything makes room for a model that cannot be loaded anyway.</summary>
    private static void ThrowIfUnusable(IBackendFactory factory, ModelFileInfo file, ModelEntry entry)
    {
        if (factory.FindProblem(file, entry.Settings) is { } problem)
        {
            throw new ModelLibraryException(problem) { Plain = PlainWords.NoEngineFor(entry.Role) };
        }
    }

    /// <summary>Leaves nothing behind when loading fails or is cancelled.</summary>
    private static async Task<T> LoadAsync<T>(T engine, Func<T, Task> load)
        where T : IAsyncDisposable
    {
        try
        {
            await load(engine).ConfigureAwait(false);
            return engine;
        }
        catch
        {
            await engine.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private T FindBackend<T>(ModelEntry entry, string job)
        where T : class, IBackendFactory =>
        !backends.TryGet(entry.Role, entry.Backend, out var backend) || backend is not T factory
            ? throw new ModelLibraryException($"The engine '{entry.Backend}' of the model '{entry.Id}' cannot {job} in this version.") { Plain = PlainWords.NoEngineFor(entry.Role) }
            : factory.IsInstalled ? factory : throw new EngineException($"'{entry.Id}' needs “{factory.PartName ?? factory.DisplayName}”, an optional part that is not installed. Add it on the Settings screen.") { IsMissingPart = true, Plain = PlainWords.NoPartFor(entry.Role) };

    private async Task UnloadChatAsync()
    {
        if (_chat is { } chat)
        {
            _chat = null;
            await chat.Engine.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task UnloadSpeechAsync()
    {
        if (_speech is { } speech)
        {
            _speech = null;
            await speech.Engine.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task UnloadImageAsync()
    {
        if (_image is { } image)
        {
            _image = null;
            await image.Engine.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task UnloadEmbeddingAsync()
    {
        if (_embedding is { } embedding)
        {
            _embedding = null;
            await embedding.Engine.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task UnloadVoiceAsync()
    {
        if (_voice is { } voice)
        {
            _voice = null;
            await voice.Engine.DisposeAsync().ConfigureAwait(false);
        }
    }
}
