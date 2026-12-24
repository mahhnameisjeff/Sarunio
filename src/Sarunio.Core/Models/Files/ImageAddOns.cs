using System.Text.RegularExpressions;
using Sarunio.Core.Images;

namespace Sarunio.Core.Models.Files;

/// <summary>A small file that changes how an image model draws, known as a LoRA. It was made for one family of models.</summary>
/// <param name="Path">Full path. In models.json it may be relative to the data folder.</param>
public sealed record ImageAddOn(string Path)
{
    /// <summary>1 is as its maker meant it, and 0 is off. A few are made to work the other way round below 0.</summary>
    public double Strength { get; init; } = 1;

    /// <summary>Words that wake it up, as its maker says. They go before every description.</summary>
    public string? Words { get; init; }
}

/// <summary>What the file of an add-on tells about it.</summary>
/// <param name="Family">Null when it does not tell which models it was made for.</param>
/// <param name="Words">See <see cref="ImageAddOn.Words"/>; null when it names none.</param>
public sealed record ImageAddOnShape(ImageModelFamily? Family, string? Words);

/// <summary>
/// Which image models an add-on fits. The engine leaves out whatever does not fit and says so only in its log, so the picture
/// would look as if the add-on was no good.
/// </summary>
public static partial class ImageAddOns
{
    public const string Problem = "This is a LoRA, an add-on for another model. It cannot be used on its own. If it is for an image model, open that model on the Models screen, and add it there under Advanced.";

    private static readonly string[] Marks = ["lora_", ".lora.", "lokr_w", "hada_w"];

    public static bool IsAddOn(IEnumerable<string> tensorNames) =>
        tensorNames.Any(n => Marks.Any(m => n.Contains(m, StringComparison.OrdinalIgnoreCase)) || n.EndsWith(".lora_a", StringComparison.OrdinalIgnoreCase));

    /// <summary>Why the add-on cannot be used with a model of this family; null when it can, or when nothing is known.</summary>
    public static string? FindProblem(ImageModelFamily family, ModelFileInfo addOn)
    {
        var name = Path.GetFileName(addOn.Path);
        if (addOn.AddOn is not { } shape)
        {
            return $"“{name}” is not a LoRA for image models.";
        }

        return shape.Family is { } made && made != family && (IsToldApart(family) || (made is ImageModelFamily.StableDiffusion1 or ImageModelFamily.StableDiffusion2 or ImageModelFamily.StableDiffusionXl && family != ImageModelFamily.Other))
            ? $"“{name}” was made for {NameOf(made)}, and this model is {NameOf(family)}. It would change nothing."
            : null;
    }

    /// <summary>The layers of all others have the names and widths of one of these, so an add-on for them looks as if it was made for that.</summary>
    private static bool IsToldApart(ImageModelFamily family) => family is ImageModelFamily.StableDiffusion1 or ImageModelFamily.StableDiffusion2 or ImageModelFamily.StableDiffusionXl
        or ImageModelFamily.StableDiffusion3 or ImageModelFamily.Flux or ImageModelFamily.Flux2 or ImageModelFamily.Flux3 or ImageModelFamily.ZImage or ImageModelFamily.QwenImage or ImageModelFamily.MossImage;

    /// <summary>The same settings with these add-ons.</summary>
    public static ModelSettings With(ModelSettings settings, IReadOnlyList<ImageAddOn> addOns) => settings with { AddOns = addOns.Count > 0 ? addOns : null };

    /// <summary>
    /// Recognises the family from the names of the tensors, which follow either the original models or those of diffusers, and from
    /// how many numbers they take in.
    /// </summary>
    /// <param name="inputWidth">How many numbers a tensor takes in, by its name; null when that is not known.</param>
    internal static ImageModelFamily? FindFamily(IReadOnlyCollection<string> tensorNames, Func<string, long?> inputWidth)
    {
        // Some tools write "." between the parts and others "_".
        var names = tensorNames.Select(n => (Name: n, Plain: n.Replace('.', '_'))).ToList();
        bool Has(string part) => names.Any(n => n.Plain.Contains(part, StringComparison.Ordinal));

        // The half of an add-on that comes first takes in what the layer takes in.
        long? WidthOf(string layer) => names.Where(n => n.Plain.Contains(layer, StringComparison.Ordinal) && FirstHalf().IsMatch(n.Plain)).Select(n => inputWidth(n.Name)).FirstOrDefault(w => w is not null);

        if (Has("_proj_ffn_up_gate") || Has("_proj_ffn_down"))
        {
            return ImageModelFamily.MossImage;
        }

        if (Has("content_mode_blocks_"))
        {
            return ImageModelFamily.Flux3;
        }

        if (Has("joint_blocks_"))
        {
            return ImageModelFamily.StableDiffusion3;
        }

        if (Has("double_blocks_") || Has("single_blocks_"))
        {
            // Both have layers of these names. A block of FLUX.2 works with 3 times the numbers beside its own, one of FLUX.1 with 4 times.
            return (WidthOf("_img_attn_qkv") ?? WidthOf("_txt_attn_qkv") ?? WidthOf("_linear1"), WidthOf("_linear2"), WidthOf("_mlp_2")) switch
            {
                (not null and not 3072, _, _) or (_, 12288, _) or (_, _, 9216) => ImageModelFamily.Flux2,
                (_, 15360, _) or (3072, _, 12288) => ImageModelFamily.Flux,
                _ => null,
            };
        }

        if (Has("single_transformer_blocks_"))
        {
            return Has("_to_qkv_mlp_proj") || Has("_ff_linear_in") || Has("double_stream_modulation") ? ImageModelFamily.Flux2
                : Has("_proj_mlp") || Has("_proj_out") || Has("_norm_linear") || Has("_ff_net_") ? ImageModelFamily.Flux : null;
        }

        if (Has("transformer_blocks_") && !Has("down_blocks_") && !Has("up_blocks_") && !Has("input_blocks_") && !Has("output_blocks_"))
        {
            return Has("_img_mlp_") || Has("_img_mod_") || Has("_txt_mlp_") ? ImageModelFamily.QwenImage : WidthOf("_attn_to_q") switch
            {
                3072 => ImageModelFamily.QwenImage,
                1536 or 2432 => ImageModelFamily.StableDiffusion3,
                _ => null,
            };
        }

        if (names.Any(n => ZImageLayer().IsMatch(n.Plain)))
        {
            return ImageModelFamily.ZImage;
        }

        // Stable Diffusion: how long the words are that a picture listens to.
        return WidthOf("attn2_to_k") switch
        {
            768 => ImageModelFamily.StableDiffusion1,
            1024 => ImageModelFamily.StableDiffusion2,
            2048 => ImageModelFamily.StableDiffusionXl,
            _ => Has("lora_te2_") ? ImageModelFamily.StableDiffusionXl : null,
        };
    }

    /// <summary>Whether it belongs to an image model at all. Chat models have add-ons too.</summary>
    internal static bool IsForImages(IEnumerable<string> tensorNames) => tensorNames.Any(n => Block().IsMatch(n));

    private static string NameOf(ImageModelFamily family) => family switch
    {
        ImageModelFamily.StableDiffusion1 => "Stable Diffusion 1.x",
        ImageModelFamily.StableDiffusion2 => "Stable Diffusion 2.x",
        ImageModelFamily.StableDiffusionXl => "SDXL",
        ImageModelFamily.StableDiffusion3 => "Stable Diffusion 3.x",
        ImageModelFamily.Flux => "FLUX.1",
        ImageModelFamily.Flux2 => "FLUX.2",
        ImageModelFamily.Flux3 => "FLUX.3",
        ImageModelFamily.ZImage => "Z-Image",
        ImageModelFamily.QwenImage => "Qwen-Image",
        _ => ImageVersions.Recognize(new(family, true, true), null).Name,
    };

    [GeneratedRegex(@"lora_down|lora_A(?![a-z])|lora_a(?![a-z])", RegexOptions.CultureInvariant)]
    private static partial Regex FirstHalf();

    /// <summary>A text encoder has layers too, but those have "self_attn" and "mlp".</summary>
    [GeneratedRegex(@"(?:^|_)(?:layers|noise_refiner|context_refiner)_\d+_(?:attention|feed_forward|adaLN)", RegexOptions.CultureInvariant)]
    private static partial Regex ZImageLayer();

    [GeneratedRegex(@"unet|diffusion_model|transformer|lora_te|(?:double|single|joint|input|output|down|up|content_mode)_blocks|(?:^|[_.])layers[_.]\d+[_.](?:attention|feed_forward|adaLN|proj[_.](?:ffn|[qkvo][_.]))", RegexOptions.CultureInvariant)]
    private static partial Regex Block();
}
