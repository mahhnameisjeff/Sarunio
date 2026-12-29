using Sarunio.Core.Models.Files;

namespace Sarunio.Core.Models;

public enum FitLevel
{
    /// <summary>Runs entirely where it should: on the GPU, or in RAM for engines that use the processor.</summary>
    Green,

    /// <summary>Loads, but part or all of it runs on the processor, which is slower.</summary>
    Yellow,

    /// <summary>Will not load.</summary>
    Red,
}

/// <summary>Memory that models may use right now.</summary>
public sealed record MemoryBudget(long GpuBytes, long RamBytes)
{
    /// <summary>
    /// Kept free because estimates are approximate. The best published formula for llama.cpp, fitted to 19,517
    /// measurements, still has a median error of 365 MiB (oobabooga.github.io/blog/posts/gguf-vram-formula).
    /// </summary>
    private const long SmallestGpuReserve = 512L << 20;

    /// <summary>For cards with more than 12 GB nothing was measured, and a share would soon be too much.</summary>
    private const long LargestGpuReserve = 1L << 30;

    public const long RamReserveBytes = 1L << 30;

    private const long UsefulGpuBytes = 2L << 30;

    /// <summary>Roughly what the Windows desktop uses, for PCs where Windows cannot report free VRAM.</summary>
    private const long AssumedDesktopBytes = 1L << 30;

    /// <summary>
    /// What to keep free on a GPU. Windows does not hand out all of its memory: with an RX 6700 XT it stopped at 11.4 of 12 GB
    /// and moved the rest of the model to RAM without a word, and an answer then began after 5 seconds instead of one.
    /// </summary>
    public static long GpuReserve(GpuInfo gpu) => Math.Clamp((long)gpu.TotalVramBytes / 14, SmallestGpuReserve, LargestGpuReserve);

    public static MemoryBudget From(HardwareInfo hardware)
    {
        var gpu = ChooseGpu(hardware);
        return new MemoryBudget(
            gpu is null ? 0 : Math.Max(0, FreeVram(gpu) - GpuReserve(gpu)),
            Math.Max(0, (long)hardware.FreeRamBytes - RamReserveBytes));
    }

    /// <summary>
    /// What will usually be there, whatever runs at this moment. Models are chosen once and used for a long time, so a
    /// game that is open during the setup must not decide.
    /// </summary>
    public static MemoryBudget ForSetup(HardwareInfo hardware) => From(WhenIdle(hardware));

    /// <summary>The GPU <see cref="ForSetup"/> counts with, or null.</summary>
    public static GpuInfo? ChooseGpuForSetup(HardwareInfo hardware) => ChooseGpu(WhenIdle(hardware));

    private static HardwareInfo WhenIdle(HardwareInfo hardware) =>
        hardware with { FreeRamBytes = hardware.TotalRamBytes, Gpus = [.. hardware.Gpus.Select(g => g with { FreeVramBytes = null })] };

    /// <summary>
    /// The GPU every engine was told to use, else the best the engines can use, or null. A separate card comes before
    /// graphics that are a part of the processor, however much memory those have, unless it is too small to be of use.
    /// </summary>
    public static GpuInfo? ChooseGpu(HardwareInfo hardware) =>
        hardware.Gpus.FirstOrDefault(g => g.Luid == hardware.ChosenGpu)
            ?? hardware.Gpus.Where(g => g.SupportsVulkan).OrderByDescending(g => !g.IsIntegrated && HasRoom(g)).ThenByDescending(FreeVram).FirstOrDefault();

    /// <summary>
    /// Whether the GPU can do most of the work. With less memory, the processor does it, even though a small model may
    /// still go to the GPU.
    /// </summary>
    public static bool HasUsefulGpu(HardwareInfo hardware) => ChooseGpuForSetup(hardware) is { } gpu && HasRoom(gpu);

    /// <summary>What usually is free on it holds the smallest chat model with its conversation.</summary>
    private static bool HasRoom(GpuInfo gpu) => (long)gpu.TotalVramBytes - AssumedDesktopBytes - GpuReserve(gpu) >= UsefulGpuBytes;

    private static long FreeVram(GpuInfo gpu) =>
        (long?)gpu.FreeVramBytes ?? Math.Max(0, (long)gpu.TotalVramBytes - AssumedDesktopBytes);
}

/// <summary>One model as it would be loaded.</summary>
public sealed record ModelLoad(ModelFileInfo File, ModelSettings Settings, bool UsesGpu);

public sealed record FitEstimate(FitLevel Level, long GpuBytes, long RamBytes)
{
    public long WeightBytes { get; init; }

    /// <summary>The chat model's memory of the conversation (KV cache).</summary>
    public long ContextBytes { get; init; }

    public long WorkingBytes { get; init; }

    public int? ContextSize { get; init; }

    /// <summary>Layers that go on the GPU, out of <see cref="TotalLayers"/>.</summary>
    public int? GpuLayers { get; init; }

    public int? TotalLayers { get; init; }

    /// <summary>
    /// For a model made of experts: in how many layers, from the first, the experts stay in RAM while the rest of the layer
    /// is on the GPU. 0 when none do.
    /// </summary>
    public int ExpertLayersInRam { get; init; }

    /// <summary>Everything is on the GPU.</summary>
    public bool IsEntirelyOnGpu => GpuLayers == TotalLayers && ExpertLayersInRam == 0;

    /// <summary>
    /// It should not fit, but the user has set the layers by hand and may know better: an estimate can be off by several
    /// hundred MB, and does not know about extra engine options. Windows puts what is too much for the GPU into RAM, so
    /// there has to be room for that.
    /// </summary>
    public bool IsWorthTrying { get; init; }

    /// <summary>The largest context that still fits entirely on the GPU; null when none does.</summary>
    public int? LargestGpuContext { get; init; }
}

/// <summary>Estimates from file headers whether models fit, before anything is loaded.</summary>
public static class FitEstimator
{
    public const int DefaultContextSize = 8192;

    private const long MiB = 1L << 20;

    /// <summary>llama.cpp's default physical batch: how many prompt tokens it works on at once.</summary>
    private const int BatchTokens = 512;

    private const int ContextStep = 1024;

    /// <summary>
    /// For copies of what a chat model has read, per <see cref="DefaultContextSize"/>. Measured with a 9B and a 12B model:
    /// with half of it the conversation is only partly saved, or not at all, and then the RAM is wasted.
    /// </summary>
    private const long CopyBytes = 2048 * MiB;

    /// <summary>
    /// What a model for audio.cpp needs besides its file. Measured on an RX 6700 XT: Parakeet 0.6B (0.85 GB) takes 1.70 GB,
    /// Chatterbox (1.94 GB) 2.55 and VoxCPM2 (2.75 GB) 3.50. A larger voice does not need more to work with: on an RX 9070 XT
    /// Higgs Audio v3 (4.75 GB) takes 5.15 at most and Breeze TTS 2 (4.73 GB) 5.37.
    /// </summary>
    private const long HearingBytes = 870 * MiB, SpeakingBytes = 640 * MiB, MostSpeakingBytes = 768 * MiB;

    /// <summary>GPU memory a llama-server process takes besides its model and buffers.</summary>
    private const long ProcessBytes = 64 * MiB;

    public static FitEstimate Estimate(ModelLoad model, MemoryBudget budget) => EstimateTogether([model], budget)[0];

    /// <summary>What to give for <see cref="Llm.LlmOptions.ConversationCopyBytes"/>: enough to be of use, or nothing.</summary>
    /// <param name="chat">The chat model as it will be loaded.</param>
    /// <param name="budget">Before it is loaded.</param>
    public static long EstimateConversationCopy(FitEstimate chat, MemoryBudget budget)
    {
        var bytes = (long)(CopyBytes * Math.Max(1, (chat.ContextSize ?? 0) / (double)DefaultContextSize));

        // At most half of what is left: a voice or a picture model may be loaded later. What the engine has put on the GPU
        // seems to stay in RAM too, but Windows takes that back when others need it (measured).
        return (budget.RamBytes - chat.RamBytes) / 2 >= bytes ? bytes : 0;
    }

    /// <summary>
    /// Estimates models that are loaded at the same time, in the order given. Chat models are placed last
    /// because only they can be split between GPU and processor.
    /// </summary>
    public static IReadOnlyList<FitEstimate> EstimateTogether(IReadOnlyList<ModelLoad> models, MemoryBudget budget)
    {
        var estimates = new FitEstimate[models.Count];
        foreach (var i in Enumerable.Range(0, models.Count).OrderBy(i => models[i].File.Chat is not null))
        {
            var model = models[i];
            var estimate = model.File.Chat is { } chat && model.UsesGpu
                ? EstimateChat(chat, model.Settings, budget)
                : EstimateWhole(model, budget);
            estimates[i] = estimate;
            if (estimate.Level != FitLevel.Red)
            {
                budget = new MemoryBudget(budget.GpuBytes - estimate.GpuBytes, budget.RamBytes - estimate.RamBytes);
            }
        }

        return estimates;
    }

    private static FitEstimate EstimateChat(ChatModelShape model, ModelSettings settings, MemoryBudget budget)
    {
        var context = Math.Max(1, settings.ContextSize ?? Math.Min(DefaultContextSize, model.MaxContext));
        var totalLayers = model.Layers.Count + 1;
        var plan = new ChatPlan(model, settings, context);
        var gpuLayers = Math.Clamp(settings.GpuLayers.Count ?? totalLayers, 0, totalLayers);
        var experts = !model.HasExperts || gpuLayers == 0 ? 0 : Math.Clamp(settings.ExpertLayersInRam ?? 0, 0, model.Layers.Count);
        if (settings.ExpertLayersInRam is null && model.HasExperts && gpuLayers > 0)
        {
            // Experts first: they are most of such a model, but only a few of them work on each word. Measured with the
            // sizes of a 30B model, it writes nearly twice as fast as with whole layers in RAM.
            while (experts < model.Layers.Count && plan.GpuBytes(gpuLayers, experts) > budget.GpuBytes)
            {
                experts++;
            }
        }

        while (settings.GpuLayers.Count is null && gpuLayers > 0 && plan.GpuBytes(gpuLayers, experts) > budget.GpuBytes)
        {
            gpuLayers--;
        }

        experts = gpuLayers == 0 ? 0 : experts;
        var gpuBytes = plan.GpuBytes(gpuLayers, experts);
        var ramBytes = plan.RamBytes(gpuLayers, experts);
        var level = gpuBytes > budget.GpuBytes || ramBytes > budget.RamBytes ? FitLevel.Red
            : gpuLayers == totalLayers && experts == 0 ? FitLevel.Green
            : FitLevel.Yellow;

        return new FitEstimate(level, gpuBytes, ramBytes)
        {
            WeightBytes = model.InputBytes + model.OutputBytes + model.Layers.Sum(l => l.WeightBytes),
            ContextBytes = plan.CacheBytes,
            WorkingBytes = plan.WorkingBytes,
            ContextSize = context,
            GpuLayers = gpuLayers,
            TotalLayers = totalLayers,
            ExpertLayersInRam = experts,
            IsWorthTrying = level == FitLevel.Red && settings.GpuLayers.Count > 0 && ramBytes + Math.Max(0, gpuBytes - budget.GpuBytes) <= budget.RamBytes,
            LargestGpuContext = FindLargestGpuContext(model, settings, budget.GpuBytes),
        };
    }

    private static int? FindLargestGpuContext(ChatModelShape model, ModelSettings settings, long gpuBytes)
    {
        bool Fits(int context) => new ChatPlan(model, settings, context).GpuBytes(model.Layers.Count + 1, 0) <= gpuBytes;

        if (Fits(model.MaxContext))
        {
            return model.MaxContext;
        }

        // Memory use only grows with the context, so halving the range finds the limit.
        int low = 0, high = model.MaxContext / ContextStep;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            (low, high) = Fits(middle * ContextStep) ? (middle, high) : (low, middle - 1);
        }

        return low > 0 ? low * ContextStep : null;
    }

    /// <summary>Models that load as one piece, on the GPU when they fit there and otherwise in RAM.</summary>
    private static FitEstimate EstimateWhole(ModelLoad model, MemoryBudget budget)
    {
        var working = model.File switch
        {
            { Whisper: { } whisper } => WhisperWorkingBytes(whisper),
            { Image: { } image } => ImageWorkingBytes(image.Family),
            { Audio.Hears: true } => Math.Max(HearingBytes, model.File.SizeBytes / 4),
            { Audio: not null } => Math.Clamp(model.File.SizeBytes / 4, SpeakingBytes, MostSpeakingBytes),
            _ => model.File.SizeBytes / 4,
        };
        var total = model.File.Image is null ? model.File.SizeBytes + working : ImageBytes(model.File.SizeBytes + working, model.Settings);
        var onGpu = model.UsesGpu && total <= budget.GpuBytes;
        var level = onGpu ? FitLevel.Green
            : total > budget.RamBytes ? FitLevel.Red
            : model.UsesGpu ? FitLevel.Yellow
            : FitLevel.Green;

        return new FitEstimate(level, onGpu ? total : 0, onGpu ? 0 : total) { WeightBytes = model.File.SizeBytes, WorkingBytes = working };
    }

    /// <summary>
    /// The most an image model takes at a time. Its text encoders read the words first and leave before the drawing begins; see
    /// the image engine. The VAE has a turn of its own as well, but stays with both to be on the safe side.
    /// </summary>
    /// <param name="drawing">The model itself and what it works with.</param>
    internal static long ImageBytes(long drawing, ModelSettings settings) =>
        Math.Max(drawing + SizeOf(settings, "uncondModel") + (settings.AddOns ?? []).Sum(a => File.Exists(a.Path) ? new FileInfo(a.Path).Length : 0), SizeOf(settings, "clipL", "clipG", "t5xxl", "llm", "llmVision", "connectors"))
            + SizeOf(settings, "vae");

    private static long SizeOf(ModelSettings settings, params string[] companions) => companions
        .Select(name => settings.EngineSettings?.GetValueOrDefault(name) is { ValueKind: System.Text.Json.JsonValueKind.String } value ? value.GetString() : null)
        .OfType<string>().SelectMany(path => ModelFileInspector.ListOtherParts(path).Prepend(path)).Sum(path => File.Exists(path) ? new FileInfo(path).Length : 0);

    /// <summary>
    /// Decoder caches as whisper.cpp allocates them, plus 0.4 MB of buffers per unit of model width. That
    /// reproduces the memory table in whisper.cpp's README for every size from tiny to large.
    /// </summary>
    private static long WhisperWorkingBytes(WhisperModelShape model)
    {
        const int bytesPerKeyAndValue = 2 * 2;
        long cachedPositions = (model.TextLayers * (PadContext(model.TextContext) + PadContext(model.AudioContext))) + PadContext(model.AudioContext);
        return (cachedPositions * model.AudioState * bytesPerKeyAndValue) + (400_000L * model.AudioState);
    }

    /// <summary>
    /// Peak of the diffusion step at each family's usual image size. For FLUX.2 and FLUX.3 measured on an RX 6700 XT at
    /// 768 x 768 with a portrait: FLUX.2 takes 5 GB when it can have them, but is hardly slower with 3. The others are from the
    /// regressions in gguf-parser-go, without flash attention, rounded up. When it is less, or decoding the image needs more,
    /// stable-diffusion.cpp works in smaller pieces instead of failing.
    /// </summary>
    private static long ImageWorkingBytes(ImageModelFamily family) => MiB * family switch
    {
        ImageModelFamily.StableDiffusion1 => 600,
        ImageModelFamily.StableDiffusion2 => 850,
        ImageModelFamily.StableDiffusionXl => 900,
        ImageModelFamily.StableDiffusion3 or ImageModelFamily.Flux3 => 2900,
        ImageModelFamily.Flux2 => 3200,
        _ => 2600,
    };

    /// <summary>llama.cpp and whisper.cpp round the number of cached tokens up to a multiple of 256.</summary>
    private static int PadContext(long tokens) => (int)Math.Min((tokens + 255) / 256 * 256, int.MaxValue);

    /// <summary>Where the parts of a chat model go for one context size.</summary>
    private sealed class ChatPlan
    {
        private readonly ChatModelShape _model;
        private readonly long[] _layerBytes;
        private readonly long _largestCache;

        public ChatPlan(ChatModelShape model, ModelSettings settings, int context)
        {
            _model = model;
            var cells = PadContext(context);
            var caches = model.Layers.Select(l => CacheBytesOf(l, cells, settings.KvCacheType)).ToArray();
            _layerBytes = [.. model.Layers.Select((l, i) => l.WeightBytes + caches[i])];
            CacheBytes = caches.Sum();
            WorkingBytes = WorkingBytesOf(model, cells, settings.FlashAttention);

            _largestCache = caches.Max();
        }

        public long CacheBytes { get; }

        public long WorkingBytes { get; }

        /// <summary>llama.cpp fills the GPU from the end: first the output, then the last layer, and so on.</summary>
        /// <param name="experts">Layers from the first whose experts stay in RAM.</param>
        public long GpuBytes(int gpuLayers, int experts) => gpuLayers == 0
            ? 0
            : WorkingBytes + _model.OutputBytes + _layerBytes.TakeLast(gpuLayers - 1).Sum() - MovedExpertBytes(gpuLayers, experts)
                + (gpuLayers <= _layerBytes.Length ? StagingBytes(experts) : 0);

        /// <summary>
        /// When whole layers stay in RAM, the GPU also needs room to pass their data on, one layer at a time, and to read long
        /// texts with their experts. Where only experts stay in RAM, they never come over; see the engine's options.
        /// </summary>
        private long StagingBytes(int experts) => _largestCache + (experts == 0 ? _model.LargestExpertBytes : 0);

        public long RamBytes(int gpuLayers, int experts) => _model.InputBytes
            + _layerBytes.SkipLast(Math.Max(0, gpuLayers - 1)).Sum() + MovedExpertBytes(gpuLayers, experts)
            + (gpuLayers == 0 ? _model.OutputBytes + WorkingBytes : 0);

        /// <summary>Experts in RAM of layers that are on the GPU otherwise.</summary>
        private long MovedExpertBytes(int gpuLayers, int experts) =>
            _model.Layers.Take(experts).Skip(_layerBytes.Length - Math.Max(0, gpuLayers - 1)).Sum(l => l.ExpertBytes);

        private static long CacheBytesOf(ChatModelLayer layer, int cells, KvCacheType type)
        {
            // llama.cpp gives windowed layers the window plus one batch.
            var layerCells = layer.SlidingWindow is { } window ? Math.Min(cells, PadContext((long)window + BatchTokens)) : cells;
            var elements = layer.CacheElementsPerToken * layerCells;
            var bytes = type switch
            {
                KvCacheType.Q8_0 => elements * 34 / 32,
                KvCacheType.Q4_0 => elements * 18 / 32,
                _ => elements * 2,
            };
            return bytes + layer.RecurrentStateBytes;
        }

        /// <summary>
        /// llama.cpp reuses one buffer for every step, so only the largest counts: the feed-forward step, or
        /// attention when it is not the flash kind. The formula is fitted to what llama-server b13368 reports on
        /// Vulkan, and <see cref="ProcessBytes"/> to what Windows reports on top of that.
        /// </summary>
        private static long WorkingBytesOf(ChatModelShape model, int cells, bool flashAttention)
        {
            const int floatBytes = 4;
            var feedForward = (long)BatchTokens * floatBytes * ((4L * model.FeedForwardLength) + model.EmbeddingLength);
            var attention = flashAttention ? 0 : (long)BatchTokens * floatBytes * model.HeadCount * cells;
            var mask = (long)BatchTokens * cells * (flashAttention ? 2 : 4);
            return Math.Max(feedForward, attention) + mask + ProcessBytes;
        }
    }
}
