namespace Sarunio.Core.Models.Files;

/// <summary>
/// Recognises image models by their tensor names. Many image files carry no metadata at all, while the
/// names are fixed by the original checkpoints and survive conversion.
/// </summary>
internal static class ImageModelReader
{
    private static readonly string[] TextEncoderPrefixes = ["conditioner.", "cond_stage_model.", "text_encoders.", "text_encoder."];
    private static readonly string[] VaePrefixes = ["first_stage_model.", "vae."];
    private static readonly string[] DiffusionMarkers = ["diffusion_model.", "double_blocks.0.", "joint_blocks.0.", "input_blocks.0.", "noise_refiner.0.", "single_transformer_blocks.0.", Flux3Marker, QwenImageMarker];

    /// <summary>LongCat has the layers of FLUX.1, and reads the words of Qwen2.5-VL 7B, which are this long.</summary>
    private const long LongCatWords = 3584;
    private const string Flux3Marker = "emb_in.image.weight";
    private const string QwenImageMarker = "transformer_blocks.0.img_mod.1.weight";

    /// <summary>In files that follow the diffusers library. There, a VAE and a ControlNet have layers of similar names.</summary>
    private const string DiffusersUnetMarker = "transformer_blocks.0.attn2.to_k.weight";

    internal const string OnlyLayers = "This model takes a finished picture apart into layers, so it cannot draw a character from words. Take the usual version of the model.";

    /// <param name="inputWidth">How many numbers a tensor takes in, by its name; null when that is not known.</param>
    /// <returns>Null when the tensors do not belong to an image model.</returns>
    public static ImageModelShape? Describe(IReadOnlyCollection<string> tensorNames, Func<string, long?>? inputWidth = null)
    {
        bool Has(string part) => tensorNames.Any(n => n.Contains(part, StringComparison.Ordinal));

        var newer = FindNewer(Has, WidthOf);
        if (newer is null && !DiffusionMarkers.Any(Has))
        {
            return null;
        }

        var family = newer ?? (Has("joint_blocks.0.") ? ImageModelFamily.StableDiffusion3
            : Has("double_stream_modulation_img.") ? ImageModelFamily.Flux2
            : Has("double_blocks.0.") || Has("single_transformer_blocks.0.") ? ImageModelFamily.Flux
            : Has("noise_refiner.0.") ? ImageModelFamily.ZImage
            : Has(Flux3Marker) ? ImageModelFamily.Flux3

            // Mage-Flow has the same names, but puts 128 numbers into the picture instead of 64.
            : Has(QwenImageMarker) ? WidthOf("img_in.weight") switch { null or 64 => ImageModelFamily.QwenImage, 128 => ImageModelFamily.MageFlow, _ => ImageModelFamily.Other }
            : !Has("input_blocks.0.") ? ImageModelFamily.Other
            : Has("label_emb.") || Has("conditioner.embedders.1.") ? ImageModelFamily.StableDiffusionXl
            : Has("cond_stage_model.model.") ? ImageModelFamily.StableDiffusion2
            : ImageModelFamily.StableDiffusion1);

        return new ImageModelShape(family, family is ImageModelFamily.HiDreamO1 or ImageModelFamily.SenseNovaU1 || StartsWithAny(tensorNames, TextEncoderPrefixes), StartsWithAny(tensorNames, VaePrefixes))
        {
            EncoderWidth = family switch
            {
                // It reads three layers of the language model side by side.
                ImageModelFamily.Flux2 or ImageModelFamily.SefiImage => WidthOf("txt_in.weight") / 3,
                ImageModelFamily.ZImage or ImageModelFamily.ZImageL2P => WidthOf("cap_embedder.0.weight"),

                // Eight layers.
                ImageModelFamily.Flux3 => WidthOf("txt_in.weight") / 8,
                ImageModelFamily.QwenImage or ImageModelFamily.MageFlow => WidthOf("txt_in.weight"),
                ImageModelFamily.Lens => WidthOf("txt_norm.0.weight"),
                ImageModelFamily.MiniMaxH3Image or ImageModelFamily.PH3Image => WidthOf("condition_proj.weight"),
                ImageModelFamily.MiniT2I => WidthOf("txt_embedder.weight"),

                // Their files do not say it in a way that is known here, but each was made for one: Qwen3-VL 4B or 8B, Qwen3.5 9B,
                // Qwen2.5-VL 7B, or a relative of Ling-mini 2.0.
                ImageModelFamily.Krea2 or ImageModelFamily.Iris or ImageModelFamily.Fibo2 => 2560,
                ImageModelFamily.QwenImage21 or ImageModelFamily.BooguImage or ImageModelFamily.Ideogram46 or ImageModelFamily.Ideogram4 or ImageModelFamily.Nucleus or ImageModelFamily.MossImage => 4096,
                ImageModelFamily.LladaImage or ImageModelFamily.MingImage => 2048,
                ImageModelFamily.LongCat => LongCatWords,
                _ => null,
            },
            Contents = family switch
            {
                // As stable-diffusion.cpp tells them apart (get_sd_version in src/model_loader.cpp).
                ImageModelFamily.StableDiffusion3 => Has("joint_blocks.37.") ? "3.5-large" : Has("joint_blocks.0.x_block.attn2.") ? "3.5-medium" : "3-medium",
                ImageModelFamily.Flux => WidthOf("img_in.weight") == 196 ? "flex2" : Has("guidance_in.") || Has("guidance_embedder.") ? "guided" : "unguided",
                ImageModelFamily.PixArt => Has("csize_embedder.") || Has("resolution_embedder.") ? "alpha" : "sigma",
                ImageModelFamily.Flux2 => Has("single_blocks.47.") ? "dev" : "klein",
                ImageModelFamily.MiniT2I => WidthOf("double_blocks.0.img_norm1.weight") > 1000 ? "large" : "base",

                // Made smaller for drawing in one step. Others were made smaller too, but draw in the usual way.
                ImageModelFamily.StableDiffusion1 when Has("output_blocks.3.") && !Has("middle_block.1.") && !Has("output_blocks.7.1.") => "sdxs",
                ImageModelFamily.StableDiffusion2 when WidthOf("input_blocks.1.1.transformer_blocks.0.attn1.to_k.weight") == 1024 => "sdxs",
                _ => null,
            },
        };

        long? WidthOf(string ending) => tensorNames.FirstOrDefault(n => n.EndsWith(ending, StringComparison.Ordinal)) is { } name ? inputWidth?.Invoke(name) : null;
    }

    /// <summary>Families with a mark of their own, as stable-diffusion.cpp looks for them. Many have layers named like those of FLUX.1.</summary>
    private static ImageModelFamily? FindNewer(Func<string, bool> has, Func<string, long?> widthOf) =>
        // LLaDA-Image, Ming-Image and Fibo 2.0 have layers of Z-Image, Lens has some of Qwen-Image, and SeFi-Image is made of FLUX.2.
        has("dual_time_embed.semantic_embedder.") ? ImageModelFamily.SefiImage
        : has("video_embedder.") && has("shared_block_modulation.") ? ImageModelFamily.MossImage
        : has("attn.norm_added_q.") && has("img_mlp.w1.") ? ImageModelFamily.Lens
        : has("sigvq_embedder.") ? ImageModelFamily.LladaImage
        : has("perceiver.latent_queries") ? ImageModelFamily.Fibo2
        : has("cap_embedder.0.") && has("local_decoder.out_conv.") ? ImageModelFamily.ZImageL2P
        : has("cap_embedder.0.") && has("noise_refiner.0.") && !has("x_pad_token") ? ImageModelFamily.MingImage
        : has("net.img_embedder.proj1.") ? ImageModelFamily.MiniT2I
        : has("y_embedder.layer_pool.") && has("modulation_cores.adaln_img.") ? ImageModelFamily.Iris
        : has(".self_attn.q_proj_mot_gen.") ? ImageModelFamily.SenseNovaU1

        // The one for films has an input for sound too. What others made of it for pictures still has that, but another table.
        : has("video_patch_proj.") && has("condition_proj.") ? !has("audio_patch_proj.") ? ImageModelFamily.MiniMaxH3Image : widthOf("adaln_t_table") == 16 ? ImageModelFamily.PH3Image : ImageModelFamily.Other
        : has("nerf_final_layer_conv.") ? ImageModelFamily.ChromaRadiance
        : has("distilled_guidance_layer.in_proj.") ? ImageModelFamily.Chroma
        : has("txtfusion.projector.") || has("text_fusion.projector.") ? ImageModelFamily.Krea2
        : has("txt_in.text_norm.") ? ImageModelFamily.QwenImage21
        : has("llm_adapter.blocks.0.cross_attn.") ? ImageModelFamily.Anima
        : has("double_blocks.0.img_mlp.gate_proj.") ? ImageModelFamily.OvisImage
        : has("double_stream_layers.0.img_instruct_attn.") ? ImageModelFamily.BooguImage
        : has("layers.0.adaLN_sa_ln.") ? ImageModelFamily.ErnieImage
        : has("reference_latent_indicator.") && has("ref_latent_proj.") ? ImageModelFamily.Ideogram46
        : has("img_mlp.experts.gate_up_proj") ? ImageModelFamily.Nucleus
        : has("x_embedder.proj1.") && has("language_model.layers.0.") ? ImageModelFamily.HiDreamO1

        // LTX, which makes films with sound, shares the names of PixArt.
        : ((has("t_block.1.") && has("x_embedder.proj.")) || (has("adaln_single.emb.") && has("pos_embed.proj."))) && !has("audio_patchify_proj.") ? ImageModelFamily.PixArt
        : (has("double_blocks.0.") || has("single_transformer_blocks.0.")) && (widthOf("txt_in.weight") ?? widthOf("context_embedder.weight")) == LongCatWords
            && !has("double_stream_modulation_img.") ? ImageModelFamily.LongCat
        : has("embed_image_indicator.") ? ImageModelFamily.Ideogram4

        // It has the layers of Qwen-Image without being one.
        : has("addition_t_embedding.") ? ImageModelFamily.Other
        : has("down_blocks.") && has("up_blocks.") && has(DiffusersUnetMarker) && !has("controlnet_") ? widthOf(DiffusersUnetMarker) switch
        {
            768 => ImageModelFamily.StableDiffusion1,
            1024 => ImageModelFamily.StableDiffusion2,
            2048 => ImageModelFamily.StableDiffusionXl,
            _ => null,
        }
        : null;

    /// <summary>Why it cannot draw from words, though it is a model for pictures; null when it can, or when nothing is known.</summary>
    /// <param name="family"><see cref="ImageModelFamily.Other"/> for a file of unknown purpose.</param>
    /// <param name="inputWidth">See <see cref="Describe"/>.</param>
    public static string? FindProblem(ImageModelFamily family, IReadOnlyCollection<string> tensorNames, Func<string, long?> inputWidth)
    {
        bool Has(string part) => tensorNames.Any(n => n.Contains(part, StringComparison.Ordinal));
        long? InputOf(string ending) => tensorNames.FirstOrDefault(n => n.EndsWith(ending, StringComparison.Ordinal)) is { } found ? inputWidth(found) : null;

        if (Has("time_in_sem.") || Has("backbone.double_stream_modulation_img."))
        {
            return "This is SeFi-Image in a form that the engine that draws cannot read. Take a GGUF file of it.";
        }

        if (family is ImageModelFamily.ZImage or ImageModelFamily.MingImage && InputOf("cap_embedder.0.weight") == 2304)
        {
            return "This is a model of the kind Lumina 2, which the engine that draws does not know.";
        }

        if (family is ImageModelFamily.Other or ImageModelFamily.Flux or ImageModelFamily.Iris)
        {
            var problem = Has("net.lq_proj.") ? "This model only draws a finished picture again, larger. It cannot draw a character from words."
                : Has("addition_t_embedding.") ? OnlyLayers
                : Has("depth_reducer.") ? "This model finds out how far away things in a picture are. It cannot draw a character from words."
                : Has("audio_patch_proj.") || Has("audio_patchify_proj.") || Has("individual_token_refiner.") || (Has("blocks.0.cross_attn.norm_k.") && Has("patch_embedding.") && Has("head.modulation"))
                    ? "This model makes films, and this app draws pictures. Take a model for pictures."
                : null;
            if (problem is not null)
            {
                return problem;
            }
        }

        // They take in a marked picture, or one to follow, beside the noise.
        var width = tensorNames.FirstOrDefault(n => n.EndsWith("input_blocks.0.0.weight", StringComparison.Ordinal) || n.EndsWith("img_in.weight", StringComparison.Ordinal)
            || (n.EndsWith("conv_in.weight", StringComparison.Ordinal) && !n.Contains("coder.", StringComparison.Ordinal))) is { } name ? inputWidth(name) : null;
        return (family, width) switch
        {
            (ImageModelFamily.StableDiffusion1 or ImageModelFamily.StableDiffusion2 or ImageModelFamily.StableDiffusionXl, 9) or (ImageModelFamily.Flux, 384) =>
                "This version only fills in the marked part of a picture (inpainting), so it cannot draw a character from words. Take the usual version of the model.",
            (ImageModelFamily.StableDiffusion1 or ImageModelFamily.StableDiffusionXl, 8) or (ImageModelFamily.Flux, 128) =>
                "This version only draws after another picture, so it cannot draw a character from words. Take the usual version of the model.",
            _ => null,
        };
    }

    private static bool StartsWithAny(IEnumerable<string> names, string[] prefixes) =>
        names.Any(n => prefixes.Any(p => n.StartsWith(p, StringComparison.Ordinal)));
}
