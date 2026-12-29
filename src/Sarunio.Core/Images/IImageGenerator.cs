using Sarunio.Core.Models;

namespace Sarunio.Core.Images;

/// <summary>How an image model draws. Null leaves a value to what suits its version, see <see cref="ImageVersions"/>.</summary>
public sealed record ImageSettings
{
    /// <summary>More steps take longer. Turbo and Lightning models are made for 4 to 8.</summary>
    public int? Steps { get; init; }

    /// <summary>How closely the picture follows the words. Turbo and Lightning models need 1 to 2.</summary>
    public double? Guidance { get; init; }

    /// <summary>Width and height in pixels.</summary>
    public int? Size { get; init; }

    /// <summary>The engine's name for a way to work out the picture, see <see cref="ImageQualities.Samplers"/>.</summary>
    public string? Sampler { get; init; }

    /// <summary>The engine's name for how the noise gets less, see <see cref="ImageQualities.Schedules"/>.</summary>
    public string? Schedule { get; init; }

    /// <summary>Words that go before every description, for models that were taught with them, such as "masterpiece, best quality".</summary>
    public string? Words { get; init; }

    /// <summary>What must not be in any picture, beside what the app always leaves out.</summary>
    public string? Unwanted { get; init; }

    /// <summary>These, and those of <paramref name="other"/> where nothing is chosen here.</summary>
    public ImageSettings Or(ImageSettings? other) => other is null ? this : new()
    {
        Steps = Steps ?? other.Steps,
        Guidance = Guidance ?? other.Guidance,
        Size = Size ?? other.Size,
        Sampler = Sampler ?? other.Sampler,
        Schedule = Schedule ?? other.Schedule,
        Words = Words ?? other.Words,
        Unwanted = Unwanted ?? other.Unwanted,
    };
}

/// <summary>How much time and memory a picture may take.</summary>
public enum ImageQuality
{
    /// <summary>Fewer steps: a picture in about half the time, a little rougher.</summary>
    Fast,

    /// <summary>What the model is set to.</summary>
    Balanced,

    /// <summary>More steps, then drawn again larger, for detail. Needs a GPU with plenty of memory.</summary>
    Best,
}

/// <summary>The shape of a picture, with about the same number of pixels in each.</summary>
public enum PictureShape
{
    Square,

    /// <summary>About 4:3, lying, for scenes.</summary>
    Wide,

    /// <summary>About 3:4, standing, for a whole person.</summary>
    Tall,
}

/// <summary>What the quality choices need.</summary>
public static class ImageQualities
{
    /// <summary>
    /// Drawing again larger needs about twice the working memory; cards with less run out. Cards sold as
    /// 12 GB report a little less than 12 GiB, so the line is drawn below that.
    /// </summary>
    public const ulong BestNeedsVramBytes = 11UL << 30;

    /// <summary>True when the graphics card has the memory for <see cref="ImageQuality.Best"/>.</summary>
    public static bool CanDrawBest(Models.HardwareInfo hardware) => hardware.Gpus.Any(g => g.TotalVramBytes >= BestNeedsVramBytes);

    /// <summary>Samplers the user can choose, by the names the engine knows.</summary>
    public static IReadOnlyList<(string Id, string Name)> Samplers { get; } =
    [
        ("euler", "Euler: calm and steady"), ("euler_a", "Euler a: lively, a little different each step"),
        ("dpm++2m", "DPM++ 2M: sharp detail"), ("dpm++2m_sde", "DPM++ 2M SDE: sharp and lively"), ("dpm++2s_a", "DPM++ 2S a: rich detail, slower"),
        ("heun", "Heun: careful, twice as slow"), ("res_multistep", "RES multistep: for newer models"), ("er_sde", "ER SDE: for newer models, lively"),
        ("ddim_trailing", "DDIM: for Hyper models"), ("tcd", "TCD: for TCD models"), ("lcm", "LCM: for LCM and DMD models"),
    ];

    /// <summary>Noise schedules the user can choose, by the names the engine knows.</summary>
    public static IReadOnlyList<(string Id, string Name)> Schedules { get; } =
    [
        ("discrete", "Normal"), ("karras", "Karras: more work on detail"), ("exponential", "Exponential"), ("sgm_uniform", "SGM uniform: for Lightning models"),
        ("simple", "Simple"), ("beta", "Beta"), ("smoothstep", "Smoothstep"), ("kl_optimal", "KL optimal"), ("logit_normal", "Logit normal: for Ideogram"),
    ];
}

/// <param name="Family">Decides the settings that were left open.</param>
/// <param name="UseGpuMemory">False keeps the model in RAM and moves only what is needed to the GPU, which is slower.</param>
public sealed record ImageModelOptions(string ModelPath, ImageModelShape Shape, ModelSettings Settings, bool UseGpuMemory)
{
    /// <summary>See <see cref="HardwareInfo.Rocm"/>.</summary>
    public RocmCard? Rocm { get; init; }
}

public sealed record ImageRequest(string Prompt)
{
    /// <summary>What must not be in the picture. Models that do not know this ignore it.</summary>
    public string NegativePrompt { get; init; } = "";

    public ImageSettings Settings { get; init; } = new();

    /// <summary>The same number gives the same picture; null takes a random one.</summary>
    public long? Seed { get; init; }

    public ImageQuality Quality { get; init; } = ImageQuality.Balanced;

    public PictureShape Shape { get; init; } = PictureShape.Square;

    /// <summary>The character's portrait, whose face the picture keeps; see <see cref="FaceKeeping.Apply"/>. Null draws from the words alone.</summary>
    public RgbPicture? Face { get; init; }

    /// <summary>How <see cref="Face"/> is used; one of the ways the model offers.</summary>
    public FaceWay FaceWay { get; init; }
}

/// <summary>
/// An image model that can be loaded and drawn with. Only <see cref="ModelManager"/> loads and disposes one. It takes memory of
/// the graphics card only while it draws.
/// Failures are reported as <see cref="EngineException"/>.
/// </summary>
public interface IImageGenerator : IAsyncDisposable
{
    Task LoadAsync(ImageModelOptions options, CancellationToken ct);

    /// <summary>How the loaded model can keep a face; empty when it cannot. See <see cref="FaceKeeping"/>.</summary>
    IReadOnlyList<FaceWay> FaceWays => [];

    /// <param name="progress">From 0 to 1.</param>
    /// <param name="ct">
    /// Stops waiting at once. An engine may still finish the picture in the background; disposing waits for that.
    /// </param>
    Task<byte[]> GeneratePngAsync(ImageRequest request, IProgress<double>? progress, CancellationToken ct);
}

/// <summary>A backend whose engine draws pictures.</summary>
public interface IImageBackendFactory : IBackendFactory
{
    IImageGenerator CreateEngine();
}
