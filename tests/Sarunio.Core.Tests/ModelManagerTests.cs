using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;

namespace Sarunio.Core.Tests;

public sealed class ModelManagerTests : IDisposable
{
    private const ulong Gb = 1UL << 30;

    private readonly TestModelFiles _files = new();
    private readonly FakeChatBackend _backend = new();
    private readonly BackendRegistry _backends = new();
    private HardwareInfo _hardware = new("CPU", 8, 32 * Gb, 16 * Gb, [new GpuInfo("Card", 1, new Version(1, 3), null, 12 * Gb, 10 * Gb)]);

    public ModelManagerTests() => _backends.Register(_backend);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private ModelManager CreateManager() => new(_backends, _ => Task.FromResult(_hardware));

    private ModelEntry Entry(string name) => new()
    {
        Id = name,
        Role = ModelRole.Chat,
        Backend = "fake",
        Source = new ModelSource { Kind = ModelSourceKind.File, Path = _files.WriteChatModel(name + ".gguf") },
        Settings = new ModelSettings { ContextSize = 4096 },
    };

    [Fact]
    public async Task Load_PassesOnWhatTheEstimateDecided()
    {
        await using var manager = CreateManager();

        var loaded = await manager.LoadChatAsync(Entry("a"), Ct);

        var options = Assert.Single(_backend.Engines).Options!;
        Assert.Equal((4096, 5, "Card"), (options.ContextSize, options.GpuLayers, options.Gpu!.Name));
        Assert.Equal(FitLevel.Green, loaded.Fit.Level);
    }

    [Fact]
    public async Task Load_WithoutGpu_RunsOnTheProcessor()
    {
        _hardware = _hardware with { Gpus = [] };
        await using var manager = CreateManager();

        await manager.LoadChatAsync(Entry("a"), Ct);

        Assert.Equal((0, null), (_backend.Engines[0].Options!.GpuLayers, _backend.Engines[0].Options!.Gpu));
    }

    [Fact]
    public async Task SwitchingModels_UnloadsTheOldOneFirst_AndReusesTheSame()
    {
        await using (var manager = CreateManager())
        {
            var first = Entry("a");
            var loaded = await manager.LoadChatAsync(first, Ct);
            Assert.Same(loaded, await manager.LoadChatAsync(first, Ct));

            await manager.LoadChatAsync(Entry("b"), Ct);
            Assert.Equal(["load a", "unload a", "load b"], _backend.Events);
        }

        Assert.Equal("unload b", _backend.Events[^1]);
    }

    [Fact]
    public async Task FailedLoad_LeavesNothingBehind_AndTheNextOneWorks()
    {
        await using var manager = CreateManager();
        _backend.Failure = new EngineException("no memory") { IsOutOfMemory = true };
        await Assert.ThrowsAsync<EngineException>(() => manager.LoadChatAsync(Entry("a"), Ct));
        Assert.Equal(["load a", "unload a", "load a", "unload a"], _backend.Events);

        _backend.Failure = null;
        Assert.Equal("b", (await manager.LoadChatAsync(Entry("b"), Ct)).Entry.Id);
    }

    [Fact]
    public async Task UnusableModel_IsRefusedInWords_BeforeTheOldOneIsUnloaded()
    {
        await using var manager = CreateManager();
        await manager.LoadChatAsync(Entry("a"), Ct);
        _backend.Problem = "The options are wrong.";

        Assert.Equal("The options are wrong.", (await Assert.ThrowsAsync<ModelLibraryException>(() => manager.LoadChatAsync(Entry("b"), Ct))).Message);

        Assert.Equal(["load a"], _backend.Events);
    }

    /// <summary>The estimate knows nothing of extra engine options, and can be off.</summary>
    [Fact]
    public async Task LayersSetByHand_AreTried_AlsoWhenTheyShouldNotFit()
    {
        _hardware = _hardware with { Gpus = [_hardware.Gpus[0] with { FreeVramBytes = 0 }] };
        await using var manager = CreateManager();
        var entry = Entry("a");

        var loaded = await manager.LoadChatAsync(entry with { Settings = entry.Settings with { GpuLayers = new(3) } }, Ct);

        Assert.Equal((FitLevel.Red, 3), (loaded.Fit.Level, _backend.Engines.Single().Options!.GpuLayers));
    }

    [Fact]
    public async Task OutOfMemory_RetriesOnceWithHalfTheContext()
    {
        await using var manager = CreateManager();
        _backend.Failure = new EngineException("no memory") { IsOutOfMemory = true };
        _backend.FailuresLeft = 1;

        var loaded = await manager.LoadChatAsync(Entry("a"), Ct);

        Assert.Equal((2048, 4096), (loaded.Fit.ContextSize, loaded.ReducedFrom));
        Assert.Equal([4096, 2048], _backend.Engines.Select(e => e.Options!.ContextSize));
        Assert.Equal(["load a", "unload a", "load a"], _backend.Events);

        _backend.FailuresLeft = 5;
        Assert.True((await Assert.ThrowsAsync<EngineException>(() => manager.LoadChatAsync(Entry("b"), Ct))).IsOutOfMemory);
        Assert.Equal(4, _backend.Engines.Count);
    }

    [Fact]
    public async Task OtherFailures_AreNotRetried()
    {
        await using var manager = CreateManager();
        _backend.Failure = new EngineException("broken");

        await Assert.ThrowsAsync<EngineException>(() => manager.LoadChatAsync(Entry("a"), Ct));

        Assert.Single(_backend.Engines);
    }

    [Fact]
    public async Task Switching_UnloadsOnlyWhatTheNewSetDoesNotUse()
    {
        await using var manager = CreateManager();
        var entry = Entry("a");
        await manager.LoadChatAsync(entry, Ct);
        Assert.True(manager.GpuBytes > 0);

        await manager.UnloadExceptAsync([entry with { Settings = entry.Settings with { } }], Ct);
        Assert.Equal(["load a"], _backend.Events);

        await manager.UnloadExceptAsync([entry with { Settings = entry.Settings with { ContextSize = 2048 } }], Ct);
        Assert.Equal(["load a", "unload a"], _backend.Events);
        Assert.Equal(0, manager.GpuBytes);
    }

    private ModelEntry ImageEntry(FakeImageBackend images)
    {
        _backends.Register(images);
        return new ModelEntry
        {
            Id = "art",
            Role = ModelRole.Image,
            Backend = "fake-image",
            Source = new ModelSource
            {
                Kind = ModelSourceKind.File,
                Path = _files.WriteGguf("art.gguf", new Dictionary<string, object>(),
                    ("model.diffusion_model.input_blocks.0.0.weight", [4], 16), ("first_stage_model.x", [4], 16), ("cond_stage_model.x", [4], 16)),
            },
        };
    }

    [Fact]
    public async Task MakingRoomForPictures_UnloadsTheConversation()
    {
        var images = new FakeImageBackend(_backend.Events);
        var image = ImageEntry(images);
        await using var manager = CreateManager();
        var chat = Entry("a");
        await manager.LoadChatAsync(chat, Ct);

        var loaded = await manager.LoadImageAsync(image, Ct);
        Assert.True(loaded.UsesGpuMemory);
        Assert.True(manager.IsLoaded(image));

        // Other drawing settings are no reason to load again.
        Assert.Same(loaded.Engine, (await manager.LoadImageAsync(image with { Image = new() { Steps = 8 } }, Ct)).Engine);

        // There is room for both, so the chat model comes back next to it.
        await manager.LoadChatAsync(chat, Ct);
        Assert.Equal(["load a", "unload a", "load art", "load a"], _backend.Events);
        Assert.Equal("art", manager.LoadedImage?.Id);

        // Short of GPU memory, it stays in RAM.
        await manager.UnloadExceptAsync([], Ct);
        images.FailOnGpu = true;
        Assert.False((await manager.LoadImageAsync(image, Ct)).UsesGpuMemory);
        Assert.Equal(0, manager.GpuBytes);
    }

    /// <summary>Without the card the drawing engine never tries AMD's toolkit, and nothing says so.</summary>
    [Fact]
    public async Task PictureModel_IsToldWhichCardDrawsWithRocm()
    {
        var images = new FakeImageBackend(_backend.Events);
        var image = ImageEntry(images);
        await using var manager = CreateManager();
        await manager.LoadImageAsync(image, Ct);
        Assert.Null(images.Options?.Rocm);

        _hardware = _hardware with { RocmFolder = "sdk", Gpus = [_hardware.Gpus[0] with { IsRdna4 = true }] };
        await manager.UnloadExceptAsync([], Ct);
        await manager.LoadImageAsync(image, Ct);
        Assert.Equal(new RocmCard("Card", "sdk"), images.Options?.Rocm);

        images.Options = null;
        await manager.UnloadExceptAsync([], Ct);
        Assert.NotNull(await manager.TryLoadImageBesideAsync(image, ct: Ct));
        Assert.Equal(new RocmCard("Card", "sdk"), images.Options?.Rocm);
    }

    [Fact]
    public async Task PictureModel_LoadsNextToTheConversation_WhenItFits()
    {
        var image = ImageEntry(new FakeImageBackend(_backend.Events));
        await using var manager = CreateManager();
        await manager.LoadChatAsync(Entry("a"), Ct);

        var loaded = await manager.TryLoadImageBesideAsync(image, ct: Ct);

        Assert.NotNull(loaded);
        Assert.True(loaded.UsesGpuMemory);
        Assert.Equal(["load a", "load art"], _backend.Events);
        Assert.Same(loaded.Engine, (await manager.TryLoadImageBesideAsync(image, ct: Ct))!.Engine);
    }

    [Fact]
    public async Task PictureModel_DoesNotSqueezeIn_WhenTheGpuIsFull()
    {
        var image = ImageEntry(new FakeImageBackend(_backend.Events));
        await using var manager = CreateManager();
        await manager.LoadChatAsync(Entry("a"), Ct);
        _hardware = _hardware with { Gpus = [_hardware.Gpus[0] with { FreeVramBytes = Gb }] };

        Assert.Null(await manager.TryLoadImageBesideAsync(image, ct: Ct));
        Assert.Equal(["load a"], _backend.Events);
        Assert.True(manager.IsLoaded(Entry("a")));
    }

    [Fact]
    public async Task LoadedPictureModel_WithoutRoomToDraw_MakesTheConversationLeave_AndStays()
    {
        var image = ImageEntry(new FakeImageBackend(_backend.Events));
        await using var manager = CreateManager();
        var loaded = await manager.TryLoadImageBesideAsync(image, ct: Ct);
        await manager.LoadChatAsync(Entry("a"), Ct);

        // Something else took the memory it draws with.
        _hardware = _hardware with { Gpus = [_hardware.Gpus[0] with { FreeVramBytes = 1UL << 20 }] };
        Assert.Null(await manager.TryLoadImageBesideAsync(image, ct: Ct));

        Assert.Same(loaded!.Engine, (await manager.LoadImageAsync(image, Ct)).Engine);
        Assert.Equal(["load art", "load a", "unload a"], _backend.Events);
    }

    [Fact]
    public async Task ChatModel_LeavesThePictureModelRoomToDraw()
    {
        var image = ImageEntry(new FakeImageBackend(_backend.Events));
        await using var manager = CreateManager();
        var alone = (await manager.LoadChatAsync(Entry("a"), Ct)).Fit;
        await manager.UnloadExceptAsync([], Ct);
        var loaded = (await manager.TryLoadImageBesideAsync(image, ct: Ct))!;

        // Windows calls its memory free while it does not draw; the chat model must not take it.
        _hardware = _hardware with { Gpus = [_hardware.Gpus[0] with { FreeVramBytes = (ulong)(MemoryBudget.GpuReserve(_hardware.Gpus[0]) + alone.GpuBytes + (loaded.GpuBytes / 2)) }] };
        await manager.LoadChatAsync(Entry("a"), Ct);

        Assert.Equal(["load a", "unload a", "load art", "unload art", "load a"], _backend.Events);
    }

    [Fact]
    public async Task BestQuality_NeedsTwiceTheRoomToDraw()
    {
        var image = ImageEntry(new FakeImageBackend(_backend.Events));
        await using var manager = CreateManager();
        _hardware = _hardware with { Gpus = [_hardware.Gpus[0] with { FreeVramBytes = (ulong)MemoryBudget.GpuReserve(_hardware.Gpus[0]) + (700UL << 20) }] };

        Assert.Null(await manager.TryLoadImageBesideAsync(image, isLarge: true, Ct));
        Assert.NotNull(await manager.TryLoadImageBesideAsync(image, ct: Ct));
    }

    [Fact]
    public async Task PictureModel_GivesWay_WhenTheConversationWouldGetLessWithIt()
    {
        var image = ImageEntry(new FakeImageBackend(_backend.Events));
        await using var manager = CreateManager();
        var whole = (await manager.LoadChatAsync(Entry("a"), Ct)).Fit.GpuBytes;
        await manager.LoadImageAsync(image, Ct);

        // Without the picture model the chat model would just fit; next to it, not all of it.
        _hardware = _hardware with { Gpus = [_hardware.Gpus[0] with { FreeVramBytes = (ulong)(MemoryBudget.GpuReserve(_hardware.Gpus[0]) + whole - 1) }] };
        await manager.LoadChatAsync(Entry("a"), Ct);

        Assert.Equal(["load a", "unload a", "load art", "unload art", "load a"], _backend.Events);
        Assert.Null(manager.LoadedImage);
    }

    [Fact]
    public async Task ACopyOfTheConversation_NeedsFreeRam()
    {
        await using var manager = CreateManager();
        Assert.True((await manager.LoadChatAsync(Entry("a"), Ct)).CanAskBetweenTurns);
        _hardware = _hardware with { FreeRamBytes = 2 * Gb };

        // Without the copy, the next reply would have to wait until everything is read again.
        Assert.False((await manager.LoadChatAsync(Entry("b"), Ct)).CanAskBetweenTurns);

        Assert.Equal([2L << 30, 0], _backend.Engines.Select(e => e.Options!.ConversationCopyBytes));
    }

    [Fact]
    public async Task OnTheProcessor_NothingIsAskedBetweenTurns()
    {
        await using var manager = CreateManager();
        _hardware = _hardware with { Gpus = [] };
        Assert.False((await manager.LoadChatAsync(Entry("a"), Ct)).CanAskBetweenTurns);
        Assert.True(_backend.Engines[0].Options!.ConversationCopyBytes > 0);
    }

    [Fact]
    public async Task ImpossibleModels_AreRefusedBeforeTheEngineStarts()
    {
        await using var manager = CreateManager();
        async Task<string> Refusal(ModelEntry entry) => (await Assert.ThrowsAsync<ModelLibraryException>(() => manager.LoadChatAsync(entry, Ct))).Message;

        Assert.Contains("is missing", await Refusal(Entry("a") with { Source = new() { Kind = ModelSourceKind.File, Path = _files.PathOf("gone.gguf") } }));
        Assert.Contains("'other'", await Refusal(Entry("b") with { Backend = "other" }));
        _hardware = _hardware with { FreeRamBytes = 0, Gpus = [] };
        Assert.Contains("does not fit", await Refusal(Entry("c")));
        Assert.Empty(_backend.Engines);
    }

    /// <summary>What fits must not depend on what happens to be loaded while the user looks at the Models screen.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BudgetForOtherModels_IsTheSame_WhateverIsLoaded(bool isReported)
    {
        _hardware = isReported ? _hardware : _hardware with { Gpus = [_hardware.Gpus[0] with { FreeVramBytes = null }] };
        var image = ImageEntry(new FakeImageBackend(_backend.Events));
        _backends.Register(new FakeVoiceBackend());
        var path = _files.WriteGguf("voice.gguf", new Dictionary<string, object>(), ("a", [1 << 20], 1 << 22));
        var voice = new ModelEntry { Id = "voice", Role = ModelRole.Tts, Backend = "fake-voice", Source = new ModelSource { Kind = ModelSourceKind.File, Path = path } };
        await using var manager = CreateManager();
        var idle = _hardware;
        var budget = MemoryBudget.From(idle);
        Assert.Equal(budget, manager.BudgetWithoutLoaded(idle));

        // The voice and the chat model are taken off what Windows reports, on the card as well as in RAM.
        var spoken = await manager.LoadVoiceAsync(voice, Ct);
        Assert.InRange(spoken.GpuBytes, new FileInfo(path).Length, 2 * new FileInfo(path).Length);
        var chat = (await manager.LoadChatAsync(Entry("a"), Ct)).Fit;
        var busy = idle with
        {
            FreeRamBytes = idle.FreeRamBytes - (ulong)chat.RamBytes,
            Gpus = [idle.Gpus[0] with { FreeVramBytes = idle.Gpus[0].FreeVramBytes - (ulong)(spoken.GpuBytes + chat.GpuBytes) }],
        };
        Assert.Equal(budget, manager.BudgetWithoutLoaded(busy));

        // The image model is not: it only takes its memory while it draws.
        Assert.NotNull(await manager.TryLoadImageBesideAsync(image, ct: Ct));
        Assert.Equal(budget, manager.BudgetWithoutLoaded(busy));

        // Never more than there is, when an estimate was too high.
        if (isReported)
        {
            var full = idle with { Gpus = [idle.Gpus[0] with { FreeVramBytes = 12 * Gb }] };
            Assert.Equal(MemoryBudget.From(full), manager.BudgetWithoutLoaded(full) with { RamBytes = MemoryBudget.From(full).RamBytes });
        }
    }

    /// <summary>A voice takes its working memory only when it speaks, so what is free when the chat model comes is not all for that one.</summary>
    [Fact]
    public async Task ChatModel_LeavesWhatTheVoiceStillNeeds()
    {
        _backends.Register(new FakeVoiceBackend());
        var path = _files.WriteGguf("voice.gguf", new Dictionary<string, object>(), ("a", [1 << 20], 1 << 22));
        var voice = new ModelEntry { Id = "voice", Role = ModelRole.Tts, Backend = "fake-voice", Source = new ModelSource { Kind = ModelSourceKind.File, Path = path } };
        await using var manager = CreateManager();
        var needed = (ulong)(await manager.LoadVoiceAsync(voice, Ct)).GpuBytes;
        var whole = (ulong)FitEstimator.Estimate(new ModelLoad(await Models.Files.ModelFileInspector.InspectAsync(_files.WriteChatModel("same.gguf"), Ct), new() { ContextSize = 4096 }, true), new MemoryBudget(long.MaxValue, long.MaxValue)).GpuBytes;
        var room = (ulong)MemoryBudget.GpuReserve(_hardware.Gpus[0]) + whole;
        async Task<bool> FitsAsync(ulong free, ulong? own)
        {
            _hardware = _hardware with { Gpus = [_hardware.Gpus[0] with { FreeVramBytes = free, OwnVramBytes = own }] };
            await manager.UnloadExceptAsync([voice], Ct);
            return (await manager.LoadChatAsync(Entry("a"), Ct)).Fit.IsEntirelyOnGpu;
        }

        // It has half of what it needs.
        Assert.False(await FitsAsync(room + (needed / 4), needed / 2));
        Assert.True(await FitsAsync(room + needed, needed / 2));

        // It has everything, or Windows does not tell.
        Assert.True(await FitsAsync(room, needed));
        Assert.True(await FitsAsync(room, null));
    }

    /// <summary>One works while the user talks and the other after that, so only the larger of their working memories has to stay free.</summary>
    [Fact]
    public async Task ChatModel_LeavesRoomForTheVoiceOrForHearing_NotForBothAtOnce()
    {
        ulong own = 0;
        void Take(ulong bytes) => _hardware = _hardware with { Gpus = [_hardware.Gpus[0] with { OwnVramBytes = own += bytes }] };
        var path = _files.WriteGguf("voice.gguf", new Dictionary<string, object>(), ("a", [1 << 20], 1 << 22));
        var needed = (ulong)FitEstimator.Estimate(new ModelLoad(await Models.Files.ModelFileInspector.InspectAsync(path, Ct), new(), true), new MemoryBudget(long.MaxValue, long.MaxValue)).GpuBytes;
        _backends.Register(new FakeVoiceBackend { Loaded = () => Take(needed / 2) });
        _backends.Register(new FakeHearingBackend { Loaded = () => Take(needed / 4) });
        ModelEntry Of(string id, ModelRole role, string backend) => new() { Id = id, Role = role, Backend = backend, Source = new ModelSource { Kind = ModelSourceKind.File, Path = path } };
        var (hearing, voice) = (Of("ears", ModelRole.Stt, "fake-hearing"), Of("voice", ModelRole.Tts, "fake-voice"));
        Take(0);
        await using var manager = CreateManager();
        Assert.Equal((needed, needed / 4), await manager.LoadSpeechToTextAsync(hearing, Ct) is var s ? ((ulong)s.GpuBytes, (ulong)s.RestingBytes) : default);
        Assert.Equal((needed, needed / 2), await manager.LoadVoiceAsync(voice, Ct) is var v ? ((ulong)v.GpuBytes, (ulong)v.RestingBytes) : default);

        var whole = (ulong)FitEstimator.Estimate(new ModelLoad(await Models.Files.ModelFileInspector.InspectAsync(_files.WriteChatModel("same.gguf"), Ct), new() { ContextSize = 4096 }, true), new MemoryBudget(long.MaxValue, long.MaxValue)).GpuBytes;
        async Task<bool> FitsAsync(ulong stillToCome)
        {
            _hardware = _hardware with { Gpus = [_hardware.Gpus[0] with { FreeVramBytes = (ulong)MemoryBudget.GpuReserve(_hardware.Gpus[0]) + whole + stillToCome }] };
            await manager.UnloadExceptAsync([hearing, voice], Ct);
            return (await manager.LoadChatAsync(Entry("a"), Ct)).Fit.IsEntirelyOnGpu;
        }

        // Hearing lacks three quarters and the voice a half: the larger one counts, until they have grown so far that less is missing.
        Assert.True(await FitsAsync(needed - (needed / 4)));
        Assert.False(await FitsAsync(needed / 2));
        Take(needed);
        Assert.True(await FitsAsync(needed / 2));
    }

    [Fact]
    public async Task VoicesOfAModel_AreKnownWithoutLoadingIt()
    {
        _backends.Register(new FakeVoiceBackend());
        var path = _files.WriteGguf("voice.gguf", new Dictionary<string, object>(), ("a", [1 << 20], 1 << 22));
        var voice = new ModelEntry { Id = "voice", Role = ModelRole.Tts, Backend = "fake-voice", Source = new ModelSource { Kind = ModelSourceKind.File, Path = path } };
        await using var manager = CreateManager();

        Assert.Equal("one", Assert.Single(manager.DescribeVoice(voice).Voices).Id);
        Assert.False(manager.IsLoaded(voice));

        File.Delete(path);
        Assert.True(Assert.Throws<ModelLibraryException>(() => manager.DescribeVoice(voice)).IsMissing);
        Assert.Throws<ModelLibraryException>(() => manager.DescribeVoice(voice with { Backend = "gone" }));
    }

    private sealed class FakeHearingBackend : Speech.ISttBackendFactory, Speech.ISpeechToText
    {
        public Action? Loaded { get; init; }

        public ModelRole Role => ModelRole.Stt;

        public string Id => "fake-hearing";

        public string DisplayName => "Fake";

        public IReadOnlyList<ModelSourceKind> SourceKinds => [ModelSourceKind.File];

        public string FileTypes => "any file";

        public bool UsesGpu => true;

        public bool CanLoad(ModelFileInfo file) => true;

        public Speech.ISpeechToText CreateEngine() => this;

        public Task LoadAsync(string modelPath, bool useGpu, CancellationToken ct)
        {
            Loaded?.Invoke();
            return Task.CompletedTask;
        }

        public Task<Speech.Transcript> TranscribeAsync(ReadOnlyMemory<float> pcm16kMono, string language, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeVoiceBackend : Voice.ITtsBackendFactory, Voice.ITextToSpeech
    {
        public Action? Loaded { get; init; }

        public ModelRole Role => ModelRole.Tts;

        public string Id => "fake-voice";

        public string DisplayName => "Fake";

        public IReadOnlyList<ModelSourceKind> SourceKinds => [ModelSourceKind.File];

        public string FileTypes => "any file";

        public bool UsesGpu => true;

        public IReadOnlyList<Voice.VoiceInfo> Voices => [new("one", "One", "en-US")];

        public int SampleRate => 24_000;

        public bool CanLoad(ModelFileInfo file) => true;

        public Voice.VoiceModelInfo Describe(string modelPath) => new(Voices);

        public Voice.ITextToSpeech CreateEngine() => this;

        public Task LoadAsync(string modelPath, CancellationToken ct)
        {
            Loaded?.Invoke();
            return Task.CompletedTask;
        }

        public Task<Voice.SpeechAudio> SynthesizeAsync(string text, string voiceId, double speed, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeImageBackend(List<string> events) : IImageBackendFactory, IImageGenerator
    {
        public bool FailOnGpu { get; set; }

        /// <summary>What it was loaded with last.</summary>
        public ImageModelOptions? Options { get; set; }

        public ModelRole Role => ModelRole.Image;

        public string Id => "fake-image";

        public string DisplayName => "Fake";

        public IReadOnlyList<ModelSourceKind> SourceKinds => [ModelSourceKind.File];

        public string FileTypes => "any file";

        public bool UsesGpu => true;

        public bool CanLoad(ModelFileInfo file) => true;

        public IImageGenerator CreateEngine() => this;

        public Task LoadAsync(ImageModelOptions options, CancellationToken ct)
        {
            events.Add("load art");
            Options = options;
            return FailOnGpu && options.UseGpuMemory ? Task.FromException(new EngineException("full") { IsOutOfMemory = true }) : Task.CompletedTask;
        }

        public Task<byte[]> GeneratePngAsync(ImageRequest request, IProgress<double>? progress, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            events.Add("unload art");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeChatBackend : ILlmBackendFactory
    {
        public List<string> Events { get; } = [];

        public List<FakeEngine> Engines { get; } = [];

        public Exception? Failure { get; set; }

        public int FailuresLeft { get; set; } = int.MaxValue;

        public string? Problem { get; set; }

        public string? FindProblem(ModelFileInfo file, ModelSettings settings) => Problem;

        public ModelRole Role => ModelRole.Chat;

        public string Id => "fake";

        public string DisplayName => "Fake";

        public IReadOnlyList<ModelSourceKind> SourceKinds => [ModelSourceKind.File];

        public string FileTypes => "any file";

        public bool UsesGpu => true;

        public bool CanLoad(ModelFileInfo file) => true;

        public ILlmEngine CreateEngine()
        {
            Engines.Add(new FakeEngine(this));
            return Engines[^1];
        }
    }

    private sealed class FakeEngine(FakeChatBackend backend) : ILlmEngine
    {
        public LlmOptions? Options { get; private set; }

        private string Name => Path.GetFileNameWithoutExtension(Options!.ModelPath);

        public Task LoadAsync(LlmOptions options, CancellationToken ct)
        {
            Options = options;
            backend.Events.Add($"load {Name}");
            return backend.Failure is { } failure && backend.FailuresLeft-- > 0 ? Task.FromException(failure) : Task.CompletedTask;
        }

        public IAsyncEnumerable<string> StreamReplyAsync(IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<string> WriteJsonAsync(IReadOnlyList<ChatMessage> messages, string schema, SamplerSettings sampler, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<int> CountTokensAsync(string text, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            backend.Events.Add($"unload {Name}");
            return ValueTask.CompletedTask;
        }
    }
}
