using Sarunio.Core.Models;

namespace Sarunio.Core.Tests;

public class FitEstimatorTests
{
    private const long MiB = 1L << 20;
    private const long GiB = 1L << 30;
    private static readonly MemoryBudget Plenty = new(100 * GiB, 100 * GiB);

    /// <summary>The shape of a common 12B model in Q4_K_M.</summary>
    private static readonly ChatModelShape Model12B = new(
        [.. Enumerable.Repeat(new ChatModelLayer(149 * MiB, 8 * (128 + 128)), 40)], 360 * MiB, 525 * MiB, 5120, 14336, 32, 131072);

    private static ModelLoad Chat(ChatModelShape shape, ModelSettings? settings = null) =>
        new(new ModelFileInfo("chat.gguf", 0, ModelFileFormat.Gguf) { Role = ModelRole.Chat, Chat = shape }, settings ?? new(), UsesGpu: true);

    [Fact]
    public void Chat_AddsWeightsCacheAndWorkingSpace()
    {
        var fit = FitEstimator.Estimate(Chat(Model12B), Plenty);

        Assert.Equal((FitLevel.Green, 41, 41, 8192), (fit.Level, fit.GpuLayers, fit.TotalLayers, fit.ContextSize));
        Assert.Equal(1280 * MiB, fit.ContextBytes);
        Assert.Equal(360 * MiB, fit.RamBytes);
        Assert.Equal((40 * 149 * MiB) + (525 * MiB) + fit.ContextBytes + fit.WorkingBytes, fit.GpuBytes);
    }

    /// <summary>
    /// GPU memory Windows reported for llama-server b13368 (Vulkan, an AMD Radeon card with 12 GB) after two replies: a 4B, a hybrid
    /// 9B at two context sizes, and a 12B model. Weights and sizes are from the headers of the same files.
    /// </summary>
    [Theory]
    [InlineData(4076.43, 36, 0, 2560, 9728, 8192, 5369)]
    [InlineData(5595.78, 8, 24, 4096, 12288, 8192, 6066)]
    [InlineData(5595.78, 8, 24, 4096, 12288, 32768, 6859)]
    [InlineData(6763.30, 40, 0, 5120, 14336, 8192, 8239)]
    public void Chat_MatchesMeasuredMemory(double weightMiB, int attentionLayers, int recurrentLayers, int embedding, int feedForward, int context, int measuredMiB)
    {
        ChatModelLayer[] layers =
        [
            .. Enumerable.Repeat(new ChatModelLayer(0, 2048), attentionLayers),
            .. Enumerable.Repeat(new ChatModelLayer(0, 0, RecurrentStateBytes: 2_195_456), recurrentLayers),
        ];
        var model = new ChatModelShape(layers, 0, (long)(weightMiB * MiB), embedding, feedForward, 32, 262144);

        var fit = FitEstimator.Estimate(Chat(model, new() { ContextSize = context }), Plenty);

        Assert.InRange(fit.GpuBytes / (double)MiB, measuredMiB * 0.99, measuredMiB * 1.01);
    }

    /// <summary>The same 12B model with 30 of 41 layers on the GPU.</summary>
    [Fact]
    public void Chat_MatchesMeasuredMemory_WhenSplit()
    {
        var layer = new ChatModelLayer((long)(158.59 * MiB), 2048);
        var model = new ChatModelShape([.. Enumerable.Repeat(layer, 40)], 360 * MiB, (long)(419.66 * MiB), 5120, 14336, 32, 131072);

        var fit = FitEstimator.Estimate(Chat(model, new() { GpuLayers = new(30) }), Plenty);

        Assert.InRange(fit.GpuBytes / (double)MiB, 6162 * 0.99, 6162 * 1.01);
    }

    /// <summary>
    /// Compares with oobabooga's formula, fitted to 19,517 measurements (median error 365 MiB). It counts the
    /// whole process, which its own data shows as 888 MiB with no layers offloaded; this estimate counts only
    /// llama.cpp's buffers.
    /// </summary>
    [Theory]
    [InlineData(4096)]
    [InlineData(8192)]
    [InlineData(16384)]
    [InlineData(32768)]
    public void Chat_AgreesWithPublishedFormula(int context)
    {
        const double processMiB = 888, layers = 40, kvHeads = 8, cacheBits = 16, embedding = 5120, sizeMiB = (40 * 149) + 525 + 360;
        var published = ((sizeMiB / layers) - 17.99552795246051 + (3.148552680382576e-05 * kvHeads * cacheBits * context))
            * (layers + Math.Max(0.9690636483914102, cacheBits - (Math.Floor(50.77817218646521 * embedding / context) + 9.987899908205632)))
            + 1516.522943869404;

        var fit = FitEstimator.Estimate(Chat(Model12B, new() { ContextSize = context }), Plenty);

        Assert.InRange((fit.GpuBytes / (double)MiB) - (published - processMiB), -2 * 365, 2 * 365);
    }

    [Fact]
    public void Chat_UsesSmallerCacheTypes()
    {
        long Cache(KvCacheType type) => FitEstimator.Estimate(Chat(Model12B, new() { KvCacheType = type }), Plenty).ContextBytes;

        Assert.Equal(Cache(KvCacheType.F16) * 34 / 64, Cache(KvCacheType.Q8_0));
        Assert.Equal(Cache(KvCacheType.F16) * 18 / 64, Cache(KvCacheType.Q4_0));
    }

    [Fact]
    public void Chat_WithoutFlashAttention_NeedsMoreWorkingSpace()
    {
        var with = FitEstimator.Estimate(Chat(Model12B), Plenty).WorkingBytes;
        var without = FitEstimator.Estimate(Chat(Model12B, new() { FlashAttention = false }), Plenty).WorkingBytes;

        Assert.True(without > with);
    }

    [Fact]
    public void Chat_CapsWindowedLayers_AndKeepsRecurrentStateFixed()
    {
        long Cache(ChatModelLayer layer, int context) =>
            FitEstimator.Estimate(Chat(Model12B with { Layers = [layer] }, new() { ContextSize = context }), Plenty).ContextBytes;
        var windowed = new ChatModelLayer(MiB, 100, SlidingWindow: 1024);
        var recurrent = new ChatModelLayer(MiB, 0, RecurrentStateBytes: 5000);

        Assert.Equal(100 * 2 * 1536, Cache(windowed, 32768));
        Assert.Equal(100 * 2 * 1024, Cache(windowed, 1000));
        Assert.Equal((5000, 5000), (Cache(recurrent, 1024), Cache(recurrent, 32768)));
    }

    [Fact]
    public void Chat_SplitsBetweenGpuAndRam_WhenItDoesNotFit()
    {
        var budget = new MemoryBudget(5 * GiB, 32 * GiB);

        var fit = FitEstimator.Estimate(Chat(Model12B), budget);

        Assert.Equal(FitLevel.Yellow, fit.Level);
        Assert.InRange(fit.GpuLayers!.Value, 20, 30);
        Assert.InRange(fit.GpuBytes, 4 * GiB, 5 * GiB);
        var oneMore = FitEstimator.Estimate(Chat(Model12B, new() { GpuLayers = new(fit.GpuLayers + 1) }), budget);
        Assert.Equal((FitLevel.Red, true), (oneMore.Level, oneMore.IsWorthTrying));

        // Not without room for what is too much, and not when the app chose the layers.
        Assert.False(FitEstimator.Estimate(Chat(Model12B, new() { GpuLayers = new(41) }), new MemoryBudget(2 * GiB, 2 * GiB)).IsWorthTrying);
        Assert.False(FitEstimator.Estimate(Chat(Model12B), new MemoryBudget(2 * GiB, 2 * GiB)).IsWorthTrying);
        Assert.False(fit.IsWorthTrying);
    }

    /// <summary>
    /// 8 layers with the sizes of Qwen3 30B A3B, 8-bit, and random weights. What llama-server b13368 reports as its buffers on
    /// Vulkan, with a context of 8192: weights, conversation and working space.
    /// </summary>
    private static readonly ChatModelShape Experts = new(
        [.. Enumerable.Repeat(new ChatModelLayer((long)((612 + 11.63) * MiB), 1024, ExpertBytes: 612 * MiB), 8)], (long)(315.3 * MiB), (long)(315.3 * MiB), 2048, 8192, 32, 32768)
    {
        LargestExpertBytes = 204 * MiB,
    };

    /// <summary>The real Gemma 4 26B A4B, 4-bit, as the engine reports it when it runs: every sixth layer reads the whole conversation.</summary>
    private static readonly ChatModelShape Gemma26B = new(
        [.. Enumerable.Range(1, 30).Select(i => i % 6 == 0 ? new ChatModelLayer((long)(513.3 * MiB), 2048, ExpertBytes: (long)(453.75 * MiB))
            : new ChatModelLayer((long)(513.3 * MiB), 4096, 1024, ExpertBytes: (long)(453.75 * MiB)))], 748 * MiB, 748 * MiB, 2816, 2112, 16, 262144)
    {
        LargestExpertBytes = (long)(272.25 * MiB),
    };

    [Theory]
    [InlineData(false, 9, 0, 5524.4)]
    [InlineData(false, 5, 0, 3161.9)]
    [InlineData(true, 31, 16, 9468.1)]
    [InlineData(true, 31, 17, 9014.4)]
    [InlineData(true, 31, 18, 8559.4)]
    [InlineData(true, 16, 0, 9078.5)]
    public void Chat_WithExperts_MatchesTheEngine(bool isGemma, int gpuLayers, int inRam, double reportedMiB)
    {
        var model = isGemma ? Gemma26B : Experts;
        var fit = FitEstimator.Estimate(Chat(model, new() { GpuLayers = new(gpuLayers), ExpertLayersInRam = inRam }), Plenty);

        // On top of what the engine reports comes what its process takes, see FitEstimator. The working space of Gemma's experts
        // is 0.1 GB more than the estimate, which the reserve covers.
        Assert.InRange((fit.GpuBytes / (double)MiB) - 64 - reportedMiB, -100, 60);
        Assert.Equal((gpuLayers, inRam, gpuLayers > model.Layers.Count && inRam == 0), (fit.GpuLayers!.Value, fit.ExpertLayersInRam, fit.IsEntirelyOnGpu));
        Assert.Equal(fit.IsEntirelyOnGpu ? FitLevel.Green : FitLevel.Yellow, fit.Level);
    }

    [Fact]
    public void Chat_MovesExpertsToRam_BeforeWholeLayers()
    {
        FitEstimate Fit(double gpuGiB, ModelSettings? settings = null) => FitEstimator.Estimate(Chat(Experts, settings), new MemoryBudget((long)(gpuGiB * GiB), 32 * GiB));

        Assert.Equal((FitLevel.Green, 9, 0), (Fit(6).Level, Fit(6).GpuLayers!.Value, Fit(6).ExpertLayersInRam));
        var some = Fit(4);
        Assert.Equal((FitLevel.Yellow, 9), (some.Level, some.GpuLayers!.Value));
        Assert.InRange(some.ExpertLayersInRam, 2, 4);
        Assert.InRange(some.GpuBytes, 3 * GiB, 4 * GiB);

        // As few as possible, and all of the model is somewhere.
        Assert.Equal(FitLevel.Red, Fit(4, new() { ExpertLayersInRam = some.ExpertLayersInRam - 1, GpuLayers = new(9) }).Level);
        Assert.Equal(Fit(6).GpuBytes + Fit(6).RamBytes, some.GpuBytes + some.RamBytes);

        // What was quickest on the 12 GB card: one layer less in RAM, and Windows moved other parts there.
        Assert.Equal(17, FitEstimator.Estimate(Chat(Gemma26B), new MemoryBudget((long)(9.05 * GiB), 32 * GiB)).ExpertLayersInRam);

        // Only when that is not enough, whole layers follow; and without the GPU there is nothing to divide.
        Assert.Equal((FitLevel.Yellow, 9, 8), (Fit(0.85).Level, Fit(0.85).GpuLayers!.Value, Fit(0.85).ExpertLayersInRam));
        Assert.InRange(Fit(0.62).GpuLayers!.Value, 1, 8);
        Assert.Equal((0, 0), (Fit(0.1).GpuLayers!.Value, Fit(0.1).ExpertLayersInRam));
        Assert.Equal(0, FitEstimator.Estimate(Chat(Model12B, new() { ExpertLayersInRam = 5 }), new MemoryBudget(5 * GiB, 32 * GiB)).ExpertLayersInRam);
    }

    [Fact]
    public void Chat_RunsOnProcessor_WithoutGpu_AndFailsWithoutRam()
    {
        var processor = FitEstimator.Estimate(Chat(Model12B), new MemoryBudget(0, 32 * GiB));
        Assert.Equal((FitLevel.Yellow, 0, 0L), (processor.Level, processor.GpuLayers, processor.GpuBytes));
        Assert.Null(processor.LargestGpuContext);

        Assert.Equal(FitLevel.Red, FitEstimator.Estimate(Chat(Model12B), new MemoryBudget(2 * GiB, 2 * GiB)).Level);
    }

    [Fact]
    public void LargestGpuContext_IsTheLastOneThatFits()
    {
        var budget = new MemoryBudget(10 * GiB, 32 * GiB);
        FitLevel Level(int context) => FitEstimator.Estimate(Chat(Model12B, new() { ContextSize = context }), budget).Level;

        var largest = FitEstimator.Estimate(Chat(Model12B), budget).LargestGpuContext!.Value;

        Assert.Equal((FitLevel.Green, FitLevel.Yellow), (Level(largest), Level(largest + 1024)));
        Assert.Equal(131072, FitEstimator.Estimate(Chat(Model12B), Plenty).LargestGpuContext);
    }

    /// <summary>File sizes and memory use from the table in whisper.cpp's README.</summary>
    [Theory]
    [InlineData(75, 273, 384, 4)]
    [InlineData(142, 388, 512, 6)]
    [InlineData(466, 852, 768, 12)]
    [InlineData(1536, 2100, 1024, 24)]
    [InlineData(2970, 3900, 1280, 32)]
    public void Whisper_MatchesPublishedMemoryTable(int fileMiB, int memoryMB, int state, int layers)
    {
        var file = new ModelFileInfo("stt.bin", fileMiB * MiB, ModelFileFormat.WhisperGgml)
        {
            Role = ModelRole.Stt,
            Whisper = new WhisperModelShape(1500, state, layers, 448, layers, EnglishOnly: false),
        };

        var fit = FitEstimator.Estimate(new ModelLoad(file, new(), UsesGpu: true), Plenty);

        Assert.InRange(fit.GpuBytes / 1e6, memoryMB * 0.9, memoryMB * 1.1);
    }

    /// <summary>File sizes and the most they took, as measured on an RX 6700 XT, and for the last two on an RX 9070 XT.</summary>
    [Theory]
    [InlineData("asr", 873, 1.70)]
    [InlineData("tts", 1992, 2.55)]
    [InlineData("tts", 2818, 3.50)]
    [InlineData("tts", 4844, 5.37)]
    [InlineData("tts", 4859, 5.37)]
    public void AudioModels_MatchWhatWasMeasured(string task, int fileMiB, double memoryGiB)
    {
        var file = new ModelFileInfo("audio.gguf", fileMiB * MiB, ModelFileFormat.Gguf) { Audio = AudioModelShape.Parse($$"""{"family":"some","tasks":["{{task}}"]}""") };

        Assert.InRange((double)FitEstimator.Estimate(new ModelLoad(file, new(), UsesGpu: true), Plenty).GpuBytes / GiB, memoryGiB * 0.97, memoryGiB * 1.03);
    }

    [Fact]
    public void WholeModels_FallBackToProcessor_ThenFail()
    {
        var image = new ModelFileInfo("image.gguf", 3 * GiB, ModelFileFormat.Gguf)
        {
            Role = ModelRole.Image,
            Image = new ImageModelShape(ImageModelFamily.StableDiffusionXl, true, true),
        };
        (FitLevel, bool OnGpu) Fit(long gpu, long ram, bool usesGpu = true)
        {
            var fit = FitEstimator.Estimate(new ModelLoad(image, new(), usesGpu), new MemoryBudget(gpu, ram));
            return (fit.Level, fit.GpuBytes > 0);
        }

        Assert.Equal((FitLevel.Green, true), Fit(4 * GiB, GiB));
        Assert.Equal((FitLevel.Yellow, false), Fit(3 * GiB, 8 * GiB));
        Assert.Equal((FitLevel.Red, false), Fit(GiB, GiB));
        Assert.Equal((FitLevel.Green, false), Fit(8 * GiB, 8 * GiB, usesGpu: false));
    }

    [Fact]
    public void Together_GivesChatWhatTheOthersLeave()
    {
        var other = new ModelLoad(new ModelFileInfo("image.gguf", 4 * GiB, ModelFileFormat.Gguf), new(), UsesGpu: true);
        var budget = new MemoryBudget(10 * GiB, 32 * GiB);

        Assert.Equal(FitLevel.Green, FitEstimator.Estimate(Chat(Model12B), budget).Level);
        var fits = FitEstimator.EstimateTogether([Chat(Model12B), other], budget);

        Assert.Equal([FitLevel.Yellow, FitLevel.Green], fits.Select(f => f.Level));
        Assert.True(fits.Sum(f => f.GpuBytes) <= budget.GpuBytes);
    }

    [Fact]
    public void ConversationCopy_IsWholeOrNotThereAtAll()
    {
        long Copy(long ramBytes, int? context = null)
        {
            var budget = Plenty with { RamBytes = ramBytes };
            return FitEstimator.EstimateConversationCopy(FitEstimator.Estimate(Chat(Model12B, new() { ContextSize = context }), budget), budget);
        }

        // Half of the RAM stays free. What is on the GPU does not count.
        var model = FitEstimator.Estimate(Chat(Model12B), Plenty).RamBytes;
        Assert.Equal((2 * GiB, 0), (Copy(model + (4 * GiB)), Copy(model + (4 * GiB) - 1)));

        // A longer conversation needs more, a shorter one is saved together with other things.
        Assert.Equal((4 * GiB, 2 * GiB), (Copy(100 * GiB, 16384), Copy(100 * GiB, 4096)));
    }

    [Fact]
    public void Budget_UsesTheGpuWithMostFreeMemory_ThatAnEngineCanUse()
    {
        GpuInfo Gpu(string name, int totalGiB, int? freeGiB, bool vulkan = true) =>
            new(name, 0, vulkan ? new Version(1, 3) : null, null, (ulong)(totalGiB * GiB), freeGiB is { } free ? (ulong)(free * GiB) : null);
        HardwareInfo Pc(params GpuInfo[] gpus) => new("CPU", 8, (ulong)(32 * GiB), (ulong)(16 * GiB), gpus);

        Assert.Equal("B", MemoryBudget.ChooseGpu(Pc(Gpu("A", 24, 2), Gpu("B", 12, 10), Gpu("C", 48, 48, vulkan: false)))!.Name);
        Assert.Equal(new MemoryBudget((10 * GiB) - (12 * GiB / 14), 15 * GiB), MemoryBudget.From(Pc(Gpu("B", 12, 10))));
        Assert.Equal((11 * GiB) - (12 * GiB / 14), MemoryBudget.From(Pc(Gpu("no counter", 12, null))).GpuBytes);

        // Less on a small card, where every bit counts, and no more than that on a large one.
        Assert.Equal((GiB / 2, GiB), (MemoryBudget.GpuReserve(Gpu("small", 4, 4)), MemoryBudget.GpuReserve(Gpu("large", 48, 48))));
        Assert.Equal(0, MemoryBudget.From(Pc()).GpuBytes);
    }
}
