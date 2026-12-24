using Sarunio.Core.Models;

namespace Sarunio.Core.Tests;

public class ProfileFitTests
{
    private const long Gb = 1L << 30;

    private static (ModelLoad, ModelRole) Model(ModelRole role, double gb) =>
        (new ModelLoad(new ModelFileInfo($"{role}.bin", (long)(gb * Gb), ModelFileFormat.Onnx), new ModelSettings(), UsesGpu: true), role);

    [Fact]
    public void TheImageModel_IsNotCountedWhileTalking_ButNextToTheVoice()
    {
        var budget = new MemoryBudget(10 * Gb, 32 * Gb);
        (ModelLoad Load, ModelRole Role)[] talking = [Model(ModelRole.Chat, 5), Model(ModelRole.Stt, 1), Model(ModelRole.Tts, 1)];
        var fit = ProfileFit.Estimate([.. talking, Model(ModelRole.Image, 3)], budget);

        Assert.Equal(FitLevel.Green, fit.Talking);
        Assert.Equal(FitLevel.Green, fit.Drawing);
        Assert.Equal(FitEstimator.EstimateTogether([.. talking.Select(m => m.Load)], budget).Sum(f => f.GpuBytes), fit.TalkingGpuBytes);
        // Counting the image model too, as before, made the same profile look slower than it is.
        Assert.NotEqual(FitLevel.Green, FitEstimator.EstimateTogether([.. talking.Select(m => m.Load), Model(ModelRole.Image, 3).Item1], budget).Max(f => f.Level));

        // The image model and the voice do not fit together, even though talking does.
        var tight = ProfileFit.Estimate([Model(ModelRole.Chat, 2), Model(ModelRole.Tts, 4), Model(ModelRole.Image, 7)], budget);
        Assert.Equal(FitLevel.Green, tight.Talking);
        Assert.NotEqual(FitLevel.Green, tight.Drawing);

        Assert.Equal(new ProfileFitResult(null, 0, null), ProfileFit.Estimate([], budget));
    }

    [Fact]
    public void TheEmbeddingModel_CountsWhileTalking_InRamOnly()
    {
        var embedding = (new ModelLoad(new ModelFileInfo("e.gguf", Gb / 2, ModelFileFormat.Gguf) { Role = ModelRole.Embedding }, new ModelSettings(), UsesGpu: false), ModelRole.Embedding);

        var fit = ProfileFit.Estimate([Model(ModelRole.Tts, 1), embedding], new MemoryBudget(10 * Gb, 32 * Gb));

        Assert.Equal((FitLevel.Green, Gb + (Gb / 4)), (fit.Talking!.Value, fit.TalkingGpuBytes));
        Assert.Equal(FitLevel.Red, ProfileFit.Estimate([Model(ModelRole.Tts, 1), embedding], new MemoryBudget(10 * Gb, Gb / 2)).Talking);
    }
}
