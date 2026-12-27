using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sarunio.Core.Models;

namespace Sarunio.Core.Images;

/// <summary>
/// A version of an image model, with what it draws best with. Versions of one family can need very different settings: one that
/// was made for 4 steps is spoiled by 20, and the other way round. Samplers and schedules have the names of stable-diffusion.cpp.
/// </summary>
/// <param name="Id">Its name in models.json.</param>
/// <param name="Size">Width and height of a square picture.</param>
/// <param name="Guidance">How closely to follow the words.</param>
public sealed record ImageVersion(ImageModelFamily Family, string Id, string Name, int Size, int Steps, double Guidance, string Sampler = "euler")
{
    /// <summary>How the noise gets less from step to step; null leaves it to the engine.</summary>
    public string? Schedule { get; init; }

    public double? FlowShift { get; init; }

    /// <summary>
    /// The model reads the guidance itself, as a number beside the words. All others draw every step a second time for more than 1,
    /// with the words that say what to leave out.
    /// </summary>
    public bool ReadsGuidance { get; init; }

    /// <summary>Made for these few steps. More or fewer spoil the picture.</summary>
    public bool IsFewStep { get; init; }

    /// <summary>It changes pictures it is given, and so keeps the person of a portrait.</summary>
    public bool Edits { get; init; }

    /// <summary>How much noise is left before each step and after the last, for one that was made for these steps alone.</summary>
    public IReadOnlyList<double>? Noise { get; init; }

    /// <summary>It draws the pixels themselves, and not something a VAE makes into a picture.</summary>
    public bool DrawsPixels { get; init; }

    /// <summary>What the engine has to be told when it loads the model, as "model_args".</summary>
    public string? EngineArguments { get; init; }

    /// <summary>What the engine has to be told for each picture, as "sample.args".</summary>
    public string? SamplerArguments { get; init; }

    /// <summary>
    /// What the numbers in its attention are made smaller by, for a model whose numbers get too large for a graphics card and
    /// then draws noise. The engine can do that only with flash attention, which is slower on some cards.
    /// </summary>
    public double? AttentionScale { get; init; }

    /// <summary>What the file has to hold, see <see cref="ImageModelShape.Contents"/>; null where the contents do not tell.</summary>
    internal string? Contents { get; init; }

    /// <summary>How the names of its files look, in small letters and with "-" between the words; null for the usual version.</summary>
    internal Regex? Names { get; init; }

    /// <summary>
    /// Whether a sampler the user chose is likely to draw well. Stable Diffusion and PixArt take any. All newer models learned another
    /// way to get rid of the noise: MOSS-Image drew harsh pictures with far too much colour with "dpm++2m_sde", and clean ones with its own.
    /// </summary>
    /// <param name="sampler">The engine's name; null or empty for automatic.</param>
    public bool SuitsSampler(string? sampler) => string.IsNullOrEmpty(sampler) || sampler == Sampler || sampler is "res_multistep" or "er_sde"
        || Family is ImageModelFamily.StableDiffusion1 or ImageModelFamily.StableDiffusion2 or ImageModelFamily.StableDiffusionXl or ImageModelFamily.PixArt or ImageModelFamily.Other;

    public override string ToString() => Name;
}

/// <summary>
/// The versions of image models. Where the contents of a file do not tell them apart, its name has to, or the user.
/// The numbers are those of the makers, as collected in examples/server/recipes/defaults.md of stable-diffusion.cpp, except where
/// a comment says why not.
/// </summary>
public static partial class ImageVersions
{
    private const string Setting = "version";

    private const double SmallerNumbers = 1.0 / 128;

    /// <summary>For a model that is not known. The engine may still know it.</summary>
    private static readonly ImageVersion Unknown = new(ImageModelFamily.Other, "", "diffusion model", 1024, 20, 1);

    /// <summary>Within a family the first that fits counts, so the usual version is the last one.</summary>
    private static readonly ImageVersion[] All =
    [
        new(ImageModelFamily.StableDiffusion1, "sdxs", "SDXS", 512, 1, 1) { IsFewStep = true, Contents = "sdxs" },
        .. WithFewSteps(new(ImageModelFamily.StableDiffusion1, "sd1", "Stable Diffusion 1.x", 512, 25, 7.5, "euler_a"), 6, isStableDiffusion: true),
        new(ImageModelFamily.StableDiffusion2, "sdxs-0.9", "SDXS 0.9", 512, 1, 1) { IsFewStep = true, Contents = "sdxs" },
        new(ImageModelFamily.StableDiffusion2, "sd2-turbo", "SD Turbo", 512, 4, 1) { IsFewStep = true, Names = FewSteps() },
        new(ImageModelFamily.StableDiffusion2, "sd2-768", "Stable Diffusion 2.x, 768 pixels", 768, 25, 7.5, "euler_a") { Names = Pixels768() },
        new(ImageModelFamily.StableDiffusion2, "sd2", "Stable Diffusion 2.x", 512, 25, 7.5, "euler_a"),

        // One step is enough, as its makers say, but nothing is left of it when a picture starts from the portrait.
        new(ImageModelFamily.StableDiffusionXl, "sdxl-turbo", "SDXL Turbo", 512, 4, 1) { IsFewStep = true, Names = SdxlTurbo() },

        // Full size and 30 steps take almost three times as long and look the same as a portrait.
        .. WithFewSteps(new(ImageModelFamily.StableDiffusionXl, "sdxl", "SDXL", 768, 20, 5, "euler_a"), 6, isStableDiffusion: true),
        .. WithFewSteps(new(ImageModelFamily.StableDiffusion3, "sd3.5-large", "Stable Diffusion 3.5 Large", 1024, 20, 3.5) { Contents = "3.5-large" }, 4),
        .. WithFewSteps(new(ImageModelFamily.StableDiffusion3, "sd3.5-medium", "Stable Diffusion 3.5 Medium", 1024, 20, 4.5) { Contents = "3.5-medium" }, 8),
        new(ImageModelFamily.StableDiffusion3, "sd3-medium", "Stable Diffusion 3 Medium", 1024, 20, 4.5) { Contents = "3-medium" },
        new(ImageModelFamily.Flux, "flex2", "Flex.2", 1024, 20, 3.5) { ReadsGuidance = true, Contents = "flex2" },
        new(ImageModelFamily.Flux, "flux1-schnell", "FLUX.1 schnell", 1024, 4, 1) { IsFewStep = true, Contents = "unguided", Names = Schnell() },
        .. WithFewSteps(new(ImageModelFamily.Flux, "flux1-kontext", "FLUX.1 Kontext", 1024, 20, 2.5) { ReadsGuidance = true, Edits = true, Contents = "guided", Names = Kontext() }, 8),
        .. WithFewSteps(new(ImageModelFamily.Flux, "flux1-dev", "FLUX.1 dev", 1024, 20, 3.5) { ReadsGuidance = true, Contents = "guided" }, 8),
        .. WithFewSteps(new(ImageModelFamily.Flux2, "flux2-dev", "FLUX.2 dev", 768, 20, 4) { ReadsGuidance = true, Edits = true, Contents = "dev" }, 8),
        new(ImageModelFamily.Flux2, "flux2-klein-base", "FLUX.2 klein base", 768, 20, 4) { Edits = true, Contents = "klein", Names = Base() },
        new(ImageModelFamily.Flux2, "flux2-klein", "FLUX.2 klein", 768, 4, 1) { IsFewStep = true, Edits = true, Contents = "klein" },
        new(ImageModelFamily.Flux3, "flux3-klein-base", "FLUX.3 klein base", 768, 20, 4) { Edits = true, Names = Base() },

        // Made for 16 steps, but half of them give practically the same picture. With four, hands suffer.
        new(ImageModelFamily.Flux3, "flux3-klein", "FLUX.3 klein", 768, 8, 1) { IsFewStep = true, Edits = true },

        // Most models that others made of it come from Turbo, and their names do not say so.
        new(ImageModelFamily.ZImage, "z-image", "Z-Image", 1024, 20, 4) { Names = ZImageItself() },
        new(ImageModelFamily.ZImage, "z-image-turbo", "Z-Image Turbo", 1024, 9, 1) { IsFewStep = true },

        // The makers say 4. The guide of the engine takes 2.5, which looks less hard.
        .. WithFewSteps(new(ImageModelFamily.QwenImage, "qwen-image-edit-2511", "Qwen-Image Edit 2511", 768, 20, 2.5)
        {
            FlowShift = 3, Edits = true, Names = Edit2511(),

            // It needs this, and its file does not always say so (docs/models/qwen_image_edit.md there).
            EngineArguments = "qwen_image_zero_cond_t=true",
        }, 8),
        .. WithFewSteps(new(ImageModelFamily.QwenImage, "qwen-image-edit", "Qwen-Image Edit", 768, 20, 2.5) { FlowShift = 3, Edits = true, Names = Edit() }, 8),
        .. WithFewSteps(new(ImageModelFamily.QwenImage, "qwen-image", "Qwen-Image", 768, 20, 2.5) { FlowShift = 3 }, 8),
        new(ImageModelFamily.QwenImage21, "qwen-image-2.1-turbo", "Qwen-Image 2.1 Turbo", 1024, 8, 1)
        {
            IsFewStep = true, Edits = true, Names = FewSteps(), Noise = [1, 0.978453, 0.95418, 0.926626, 0.89508, 0.845148, 0.704534, 0.414568, 0],
        },
        new(ImageModelFamily.QwenImage21, "qwen-image-2.1", "Qwen-Image 2.1", 1024, 20, 1) { Edits = true },

        // The engine has no numbers for the version for few steps; these are the ones of others of its kind.
        new(ImageModelFamily.Chroma, "chroma-flash", "Chroma Flash", 1024, 8, 1) { IsFewStep = true, Names = ChromaFlash() },
        new(ImageModelFamily.Chroma, "chroma", "Chroma", 1024, 20, 3),
        new(ImageModelFamily.ChromaRadiance, "chroma-radiance", "Chroma Radiance", 1024, 20, 3.5) { DrawsPixels = true },

        // Their files often have the same name as all others of the diffusers library, so the user has to say which it is.
        new(ImageModelFamily.PixArt, "pixart-alpha-512", "PixArt Alpha, 512 pixels", 512, 20, 4.5)
        {
            Contents = "sigma", Names = PixArtAlpha512(), EngineArguments = "pixart_vae_scale_factor=0.18215,pixart_pos_embed_base_size=32,pixart_interpolation_scale=1",
        },
        new(ImageModelFamily.PixArt, "pixart-alpha", "PixArt Alpha", 1024, 20, 4.5) { Contents = "alpha", EngineArguments = "pixart_vae_scale_factor=0.18215" },
        new(ImageModelFamily.PixArt, "pixart-sigma", "PixArt Sigma", 1024, 20, 4.5) { Contents = "sigma" },
        .. WithFewSteps(new(ImageModelFamily.Anima, "anima", "Anima", 1024, 20, 4), 8),
        new(ImageModelFamily.Krea2, "krea2-raw", "Krea 2 Raw", 1024, 20, 3.5) { Names = Raw() },
        new(ImageModelFamily.Krea2, "krea2-turbo", "Krea 2 Turbo", 1024, 8, 1) { IsFewStep = true },
        .. WithFewSteps(new(ImageModelFamily.ErnieImage, "ernie-image", "ERNIE-Image", 1024, 20, 4), 8),
        new(ImageModelFamily.OvisImage, "ovis-image", "Ovis-Image", 1024, 20, 5),
        .. WithFewSteps(new(ImageModelFamily.LongCat, "longcat-image-edit", "LongCat-Image Edit", 1024, 20, 4.5) { Edits = true, Names = Edit() }, 8),
        .. WithFewSteps(new(ImageModelFamily.LongCat, "longcat-image", "LongCat-Image", 1024, 20, 4), 8),
        .. WithFewSteps(new(ImageModelFamily.BooguImage, "boogu-image-edit", "Boogu Image Edit", 1024, 20, 5) { Edits = true, Names = Edit() }, 4),
        .. WithFewSteps(new(ImageModelFamily.BooguImage, "boogu-image", "Boogu Image", 1024, 20, 4), 4),
        new(ImageModelFamily.HiDreamO1, "hidream-o1-dev", "HiDream-O1-Image Dev", 1024, 20, 1) { Edits = true, DrawsPixels = true, Names = Dev() },
        new(ImageModelFamily.HiDreamO1, "hidream-o1", "HiDream-O1-Image", 1024, 20, 5) { Edits = true, DrawsPixels = true },
        new(ImageModelFamily.Ideogram46, "ideogram-4.6", "Ideogram 4.6", 1024, 12, 1) { Edits = true, Schedule = "logit_normal" },
        new(ImageModelFamily.Ideogram4, "ideogram-4", "Ideogram 4", 1024, 20, 7),
        new(ImageModelFamily.Nucleus, "nucleus-image", "Nucleus-Image", 768, 24, 4.5),
        new(ImageModelFamily.MossImage, "moss-image", "MOSS-Image", 1024, 20, 3) { FlowShift = 5 },

        // Without the scale it draws only a coloured surface on an RX 6700 XT (stable-diffusion.cpp, issue 1572).
        .. WithFewSteps(new(ImageModelFamily.Lens, "lens", "Lens", 1024, 20, 5) { AttentionScale = SmallerNumbers }, 4),
        .. WithFewSteps(new(ImageModelFamily.LladaImage, "llada-image", "LLaDA-Image", 1024, 20, 5) { Edits = true }, 4),
        new(ImageModelFamily.MingImage, "ming-image", "Ming-Image", 1024, 12, 1),

        // The recipe of the engine has no numbers for it. These are from its guide (docs/models/z_image_l2p.md there).
        new(ImageModelFamily.ZImageL2P, "z-image-l2p", "Z-Image L2P", 1024, 30, 2) { DrawsPixels = true },
        new(ImageModelFamily.MiniT2I, "minit2i-l", "MiniT2I L/16", 512, 20, 6) { DrawsPixels = true, Contents = "large" },
        new(ImageModelFamily.MiniT2I, "minit2i-b", "MiniT2I B/16", 512, 20, 2.5) { DrawsPixels = true, Contents = "base" },

        // The file for few steps is called "model" like the other one, so the user has to say which it is.
        .. WithFewSteps(new(ImageModelFamily.Iris, "iris", "Iris 3B", 1024, 20, 3) { DrawsPixels = true }, 4),
        new(ImageModelFamily.Fibo2, "fibo-2-edit-turbo", "Fibo 2.0 Edit Turbo", 1024, 4, 1) { IsFewStep = true, Edits = true, Names = FewSteps() },
        new(ImageModelFamily.Fibo2, "fibo-2", "Fibo 2.0", 1024, 20, 5) { Edits = true },

        // Without the scale it draws only noise on an RX 6700 XT.
        .. WithFewSteps(new(ImageModelFamily.MageFlow, "mage-flow-edit", "Mage-Flow Edit", 1024, 20, 5) { Edits = true, Names = Edit(), AttentionScale = SmallerNumbers }, 4),
        .. WithFewSteps(new(ImageModelFamily.MageFlow, "mage-flow", "Mage-Flow", 1024, 20, 5) { AttentionScale = SmallerNumbers }, 4),

        // The version for few steps was made without this (docs/models/sefi_image.md there).
        .. WithFewSteps(new(ImageModelFamily.SefiImage, "sefi-image", "SeFi-Image", 1024, 20, 4) { SamplerArguments = "sefi_alpha=0.3" }, 4),
        new(ImageModelFamily.MiniMaxH3Image, "minimax-h3-image", "MiniMax-H3-Image", 1024, 6, 1)
        {
            IsFewStep = true, Edits = true, Noise = [1, 0.9675236940383911, 0.8875485062599182, 0.75, 0.5327739119529724, 0.23200887441635132, 0],
        },
        new(ImageModelFamily.PH3Image, "p-h3-image", "P-H3-Image", 1024, 8, 1)
        {
            IsFewStep = true, Edits = true, Noise = [1, 0.984753, 0.967905, 0.951688, 0.925372, 0.881923, 0.810083, 0.528718, 0],
        },
        new(ImageModelFamily.SenseNovaU1, "sensenova-u1.5", "SenseNova U1.5", 1024, 20, 4) { FlowShift = 3, DrawsPixels = true },
    ];

    /// <summary>What the file may be, as far as its contents tell. Empty for a model that is not known.</summary>
    public static IReadOnlyList<ImageVersion> ListFor(ImageModelShape shape)
    {
        var family = All.Where(v => v.Family == shape.Family).ToList();
        return shape.Contents is null ? family
            : family.Exists(v => v.Contents == shape.Contents) ? family.FindAll(v => v.Contents == shape.Contents)
            : family.FindAll(v => v.Contents is null);
    }

    /// <summary>What the file is most likely, from its contents and its name.</summary>
    /// <param name="path">Null when it is not known.</param>
    public static ImageVersion Recognize(ImageModelShape shape, string? path)
    {
        var possible = ListFor(shape);
        foreach (var name in new[] { NameOf(path), shape.Title }.OfType<string>().Select(Simplify))
        {
            if (possible.FirstOrDefault(v => v.Names?.IsMatch(name) == true) is { } version)
            {
                return WithStepsOf(version, name);
            }
        }

        return possible.Count > 0 ? possible[^1] : Unknown;
    }

    /// <summary>What to draw with: the version the user chose, or else the one that was recognised, and what add-ons make of it.</summary>
    /// <param name="path">Null when it is not known.</param>
    public static ImageVersion Find(ImageModelShape shape, ModelSettings settings, string? path)
    {
        var recognized = Recognize(shape, path);
        return ChosenIn(settings) is { } id && id != recognized.Id && ListFor(shape).FirstOrDefault(v => v.Id == id) is { } chosen ? WithAddOns(chosen, settings) : WithAddOns(recognized, settings);
    }

    /// <summary>Add-ons that make a model draw in few steps are common, and spoil the picture with the usual number.</summary>
    private static ImageVersion WithAddOns(ImageVersion version, ModelSettings settings)
    {
        foreach (var name in version.IsFewStep ? [] : (settings.AddOns ?? []).Where(a => a.Strength > 0).Select(a => Simplify(Path.GetFileNameWithoutExtension(a.Path))))
        {
            var isLcm = Lcm().IsMatch(name);
            if (isLcm || FewSteps().IsMatch(name))
            {
                var few = (isLcm ? All.FirstOrDefault(v => v.Id == version.Id + "-lcm") : null) ?? All.FirstOrDefault(v => v.Id == version.Id + "-few")
                    ?? version with { Steps = 8, Guidance = version.ReadsGuidance ? version.Guidance : 1, IsFewStep = true };
                return WithStepsOf(few, name);
            }
        }

        return version;
    }

    /// <summary>Many files of Hugging Face are only called "model", and the folder says what they are, such as "turbo".</summary>
    private static string? NameOf(string? path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (name is null || !NoName().IsMatch(Simplify(name)))
        {
            return name;
        }

        var folder = Path.GetDirectoryName(path);
        var isPart = Path.GetFileName(folder)?.ToLowerInvariant() is "transformer" or "unet";
        return $"{Path.GetFileName(isPart ? Path.GetDirectoryName(folder) : folder)}-{name}";
    }

    private static string Simplify(string name) => Separators().Replace(name.ToLowerInvariant(), "-");

    /// <summary>Those for few steps mostly say for how many.</summary>
    private static ImageVersion WithStepsOf(ImageVersion version, string name) => version.IsFewStep && StepsInName().Match(name) is { Success: true } steps
        ? version with { Steps = Math.Clamp(int.Parse(steps.Groups["steps"].Value, CultureInfo.InvariantCulture), 2, 16) }
        : version;

    /// <summary>Id of the version the user chose; null when the app recognises it.</summary>
    public static string? ChosenIn(ModelSettings settings) =>
        settings.EngineSettings?.GetValueOrDefault(Setting) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } id ? id : null;

    /// <summary>The same settings with this version; null lets the app recognise it.</summary>
    public static ModelSettings With(ModelSettings settings, string? id) => settings.WithEngineSetting(Setting, id is null ? null : JsonSerializer.SerializeToElement(id));

    /// <summary>A version, and what others made of it for few steps: by themselves, or by merging an add-on into it.</summary>
    /// <param name="steps">When the name does not say how many.</param>
    /// <param name="isStableDiffusion">These take guidance of 1 to 2, and some of them a sampler of their own.</param>
    private static IEnumerable<ImageVersion> WithFewSteps(ImageVersion version, int steps, bool isStableDiffusion = false)
    {
        var few = version with
        {
            Id = version.Id + "-few",
            Name = version.Name + ", Turbo or Lightning",
            Steps = steps,
            Guidance = version.ReadsGuidance ? version.Guidance : isStableDiffusion ? 1.5 : 1,
            Sampler = "euler",
            Schedule = isStableDiffusion ? "sgm_uniform" : null,
            IsFewStep = true,
            SamplerArguments = null,
            Names = Both(version.Names, FewSteps()),
        };
        if (isStableDiffusion)
        {
            yield return few with { Id = version.Id + "-lcm", Name = version.Name + ", LCM or DMD", Guidance = 1, Sampler = "lcm", Schedule = null, Names = Lcm() };
        }

        yield return few;
        yield return version;
    }

    private static Regex Both(Regex? first, Regex second) => first is null ? second : new Regex($"(?=.*(?:{first}))(?=.*(?:{second}))", RegexOptions.CultureInvariant);

    [GeneratedRegex(@"[\s_.+]+", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();

    [GeneratedRegex(@"^(?:diffusion-pytorch-)?model(?:-b?fp?\d+)?(?:-\d{5}-of-\d{5})?$", RegexOptions.CultureInvariant)]
    private static partial Regex NoName();

    /// <summary>"Hyper" is a way to need fewer steps, "hyperrealistic" is a style.</summary>
    [GeneratedRegex(@"turbo|lightning|schnell|hyper(?!-?real)(?=$|[-\d]|sd|xl|baked|vae|pruned|fp)|(?<!\d)1?\d-?steps?(?![a-z])", RegexOptions.CultureInvariant)]
    private static partial Regex FewSteps();

    [GeneratedRegex(@"(?<!\d)(?<steps>1?\d)-?steps?(?![a-z])", RegexOptions.CultureInvariant)]
    private static partial Regex StepsInName();

    [GeneratedRegex(@"lcm|dmd", RegexOptions.CultureInvariant)]
    private static partial Regex Lcm();

    [GeneratedRegex(@"768", RegexOptions.CultureInvariant)]
    private static partial Regex Pixels768();

    /// <summary>The original, and not one of the many that were made with its help and draw larger.</summary>
    [GeneratedRegex(@"^sd-?xl-turbo", RegexOptions.CultureInvariant)]
    private static partial Regex SdxlTurbo();

    [GeneratedRegex(@"schnell", RegexOptions.CultureInvariant)]
    private static partial Regex Schnell();

    [GeneratedRegex(@"kontext", RegexOptions.CultureInvariant)]
    private static partial Regex Kontext();

    [GeneratedRegex(@"(?<![a-z])base(?![a-z])", RegexOptions.CultureInvariant)]
    private static partial Regex Base();

    [GeneratedRegex(@"^z-?image(?!.*(?:turbo|distill))|(?<![a-z])base(?![a-z])", RegexOptions.CultureInvariant)]
    private static partial Regex ZImageItself();

    [GeneratedRegex(@"flash|turbo|(?<!\d)1?\d-?steps?(?![a-z])", RegexOptions.CultureInvariant)]
    private static partial Regex ChromaFlash();

    [GeneratedRegex(@"^(?!.*sigma).*(?<!\d)512(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex PixArtAlpha512();

    [GeneratedRegex(@"(?<![a-z])(?:raw|base)(?![a-z])", RegexOptions.CultureInvariant)]
    private static partial Regex Raw();

    [GeneratedRegex(@"(?<![a-z])dev(?![a-z])", RegexOptions.CultureInvariant)]
    private static partial Regex Dev();

    [GeneratedRegex(@"edit.*2511", RegexOptions.CultureInvariant)]
    private static partial Regex Edit2511();

    [GeneratedRegex(@"edit", RegexOptions.CultureInvariant)]
    private static partial Regex Edit();
}
