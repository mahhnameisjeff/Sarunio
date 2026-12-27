using System.Text.Json;
using Sarunio.Backends.StableDiffusion;
using Sarunio.Core.Images;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;

namespace Sarunio.Core.Tests;

public class ImageVersionTests
{
    /// <summary>Names as they are on Hugging Face and Civitai.</summary>
    [Theory]
    [InlineData(ImageModelFamily.StableDiffusion1, "v1-5-pruned-emaonly.safetensors", "sd1", 25)]
    [InlineData(ImageModelFamily.StableDiffusion1, "dreamshaper_8LCM.safetensors", "sd1-lcm", 6)]
    [InlineData(ImageModelFamily.StableDiffusion2, "sd_turbo.safetensors", "sd2-turbo", 4)]
    [InlineData(ImageModelFamily.StableDiffusion2, "v2-1_768-ema-pruned.safetensors", "sd2-768", 25)]
    [InlineData(ImageModelFamily.StableDiffusion2, "v2-1_512-ema-pruned.safetensors", "sd2", 25)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "sd_xl_base_1.0.safetensors", "sdxl", 20)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "sd_xl_turbo_1.0_fp16.safetensors", "sdxl-turbo", 4)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "dreamshaperXL_v21TurboDPMSDE.safetensors", "sdxl-few", 6)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "sdxl_lightning_4step.safetensors", "sdxl-few", 4)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "realvisxlV50_v50LightningBakedvae.safetensors", "sdxl-few", 6)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "juggernautXL_juggXIByRundiffusionHyper.safetensors", "sdxl-few", 6)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "Hyper-SDXL-8steps.safetensors", "sdxl-few", 8)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "hyperRealistic_v3.safetensors", "sdxl", 20)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "bigLove_dmd2.safetensors", "sdxl-lcm", 6)]
    [InlineData(ImageModelFamily.StableDiffusion3, "sd3.5_large_turbo.safetensors", "sd3.5-large-few", 4, "3.5-large")]
    [InlineData(ImageModelFamily.StableDiffusion3, "sd3.5_large.safetensors", "sd3.5-large", 20, "3.5-large")]
    [InlineData(ImageModelFamily.StableDiffusion3, "renamed.safetensors", "sd3-medium", 20, "3-medium")]
    [InlineData(ImageModelFamily.Flux, "flux1-dev-Q4_K_S.gguf", "flux1-dev", 20, "guided")]
    [InlineData(ImageModelFamily.Flux, "flux1-schnell-Q4_K_S.gguf", "flux1-schnell", 4, "unguided")]
    [InlineData(ImageModelFamily.Flux, "renamed.gguf", "flux1-schnell", 4, "unguided")]
    [InlineData(ImageModelFamily.Flux, "flux1-dev-schnell-merge.gguf", "flux1-dev-few", 8, "guided")]
    [InlineData(ImageModelFamily.Flux, "flux1-dev-kontext_fp8_scaled.safetensors", "flux1-kontext", 20, "guided")]
    [InlineData(ImageModelFamily.Flux2, "flux2-dev-Q4_K_S.gguf", "flux2-dev", 20, "dev")]
    [InlineData(ImageModelFamily.Flux2, "flux-2-klein-4b-Q4_0.gguf", "flux2-klein", 4, "klein")]
    [InlineData(ImageModelFamily.Flux2, "flux-2-klein-base-9b.safetensors", "flux2-klein-base", 20, "klein")]
    [InlineData(ImageModelFamily.Flux3, "flux3-image-klein-Q8_0.gguf", "flux3-klein", 8)]
    [InlineData(ImageModelFamily.Flux3, "flux3-image-klein-base-Q8_0.gguf", "flux3-klein-base", 20)]
    [InlineData(ImageModelFamily.ZImage, "z_image-Q4_K_M.gguf", "z-image", 20)]
    [InlineData(ImageModelFamily.ZImage, "z_image_turbo-Q4_K_M.gguf", "z-image-turbo", 9)]
    [InlineData(ImageModelFamily.ZImage, "moodyRealMix_zitV3.safetensors", "z-image-turbo", 9)]
    [InlineData(ImageModelFamily.QwenImage, "qwen-image-Q4_K_M.gguf", "qwen-image", 20)]
    [InlineData(ImageModelFamily.QwenImage, "Qwen-Image-Lightning-4steps.gguf", "qwen-image-few", 4)]
    [InlineData(ImageModelFamily.QwenImage, "Qwen_Image_Edit-Q4_K_M.gguf", "qwen-image-edit", 20)]
    [InlineData(ImageModelFamily.QwenImage, "qwen-image-edit-2511-lightning-8steps.gguf", "qwen-image-edit-2511-few", 8)]
    public void Version_IsKnownFromTheContents_AndTheName(ImageModelFamily family, string file, string id, int steps, string? contents = null)
    {
        var version = ImageVersions.Recognize(new(family, true, true) { Contents = contents }, "C:/models/" + file);
        Assert.Equal((id, steps), (version.Id, version.Steps));
    }

    [Fact]
    public void Versions_HaveTheirOwnIds_AndCanBeChosen()
    {
        var shapes = Enum.GetValues<ImageModelFamily>().Select(f => new ImageModelShape(f, true, true)).ToList();
        var all = shapes.SelectMany(ImageVersions.ListFor).ToList();
        Assert.Equal(all.Count, all.Select(v => v.Id).Distinct().Count());
        Assert.All(all.Where(v => v.IsFewStep), v => Assert.True(v.Steps <= 9 && (v.ReadsGuidance || v.Guidance < 2), v.Id));

        // The user knows better than the name.
        var shape = new ImageModelShape(ImageModelFamily.StableDiffusionXl, true, true);
        var chosen = ImageVersions.With(new(), "sdxl-few");
        Assert.Equal("sdxl-few", ImageVersions.Find(shape, chosen, "myMix.safetensors").Id);
        Assert.Equal("sdxl", ImageVersions.Find(shape, ImageVersions.With(chosen, null), "myMix.safetensors").Id);

        // What the name says about the steps still counts, and a version of another family does not.
        Assert.Equal(4, ImageVersions.Find(shape, chosen, "sdxl_lightning_4step.safetensors").Steps);
        Assert.Equal("sdxl", ImageVersions.Find(shape, ImageVersions.With(new(), "flux1-dev"), "myMix.safetensors").Id);
        Assert.Equal(20, ImageVersions.Find(new(ImageModelFamily.Other, true, true), new(), "x.gguf").Steps);
    }

    [Fact]
    public void Guidance_GoesWhereTheModelReadsIt()
    {
        static Dictionary<string, object> Ask(string id, ImageModelFamily family, double? guidance = null) => StableDiffusionEngine.CreateRequest(
            new ImageRequest("x") { Settings = new() { Guidance = guidance }, Quality = ImageQuality.Fast }, ImageVersions.ListFor(new(family, true, true)).Single(v => v.Id == id));

        // With more than 1 for the other kind, FLUX.1 would take twice as long and look burnt.
        var dev = Ask("flux1-dev", ImageModelFamily.Flux);
        Assert.Equal((1.0, 3.5), (dev["sample.guidance.txt_cfg"], dev["sample.guidance.distilled_guidance"]));
        Assert.Equal(5.0, Ask("flux1-dev", ImageModelFamily.Flux, guidance: 5)["sample.guidance.distilled_guidance"]);

        var schnell = Ask("flux1-schnell", ImageModelFamily.Flux);
        Assert.Equal((4L, 1.0, false), (schnell["sample.steps"], schnell["sample.guidance.txt_cfg"], schnell.ContainsKey("sample.guidance.distilled_guidance")));

        // Nine steps are few for this one, though eight are the limit where nothing is known.
        Assert.Equal(9L, Ask("z-image-turbo", ImageModelFamily.ZImage)["sample.steps"]);
        Assert.Equal(12L, Ask("z-image", ImageModelFamily.ZImage)["sample.steps"]);
        Assert.Equal("sgm_uniform", Ask("sdxl-few", ImageModelFamily.StableDiffusionXl)["sample.scheduler"]);
        Assert.Equal("lcm", Ask("sdxl-lcm", ImageModelFamily.StableDiffusionXl)["sample.method"]);
    }

    [Theory]
    [InlineData("flux1-dev", "guidance_in.in_layer.weight", "double_blocks.0.img_attn.qkv.weight")]
    [InlineData("flux1-schnell", "double_blocks.0.img_attn.qkv.weight")]
    [InlineData("flux2-dev", "double_blocks.0.x", "double_stream_modulation_img.lin.weight", "single_blocks.47.linear1.weight")]
    [InlineData("flux2-klein", "double_blocks.0.x", "double_stream_modulation_img.lin.weight", "single_blocks.19.linear1.weight")]
    [InlineData("sd3.5-large", "joint_blocks.0.x_block.attn.qkv.weight", "joint_blocks.37.x_block.attn.qkv.weight")]
    [InlineData("sd3.5-medium", "joint_blocks.0.x_block.attn.qkv.weight", "joint_blocks.0.x_block.attn2.qkv.weight")]
    [InlineData("sd3-medium", "joint_blocks.0.x_block.attn.qkv.weight", "joint_blocks.23.x_block.attn.qkv.weight")]
    public void Contents_TellVersionsApart_WhateverTheFileIsCalled(string id, params string[] tensors) =>
        Assert.Equal(id, ImageVersions.Recognize(ImageModelReader.Describe(tensors)!, "model.gguf").Id);

    /// <summary>Tensors by which stable-diffusion.cpp knows these families too, with what their pages call the files.</summary>
    [Theory]
    [InlineData("chroma-unlocked-v40-Q8_0.gguf", "chroma", "t5xxl vae", "double_blocks.0.img_attn.qkv.weight", "distilled_guidance_layer.in_proj.weight")]
    [InlineData("Chroma1-Flash-Q8_0.gguf", "chroma-flash", "t5xxl vae", "double_blocks.0.img_attn.qkv.weight", "distilled_guidance_layer.in_proj.weight")]
    [InlineData("Chroma1-Radiance-Q8_0.gguf", "chroma-radiance", "t5xxl", "distilled_guidance_layer.in_proj.weight", "nerf_final_layer_conv.conv.weight")]
    [InlineData("diffusion_pytorch_model.safetensors", "pixart-sigma", "t5xxl vae", "adaln_single.emb.timestep_embedder.linear_1.bias", "pos_embed.proj.weight")]
    [InlineData("PixArt-XL-2-512x512.safetensors", "pixart-alpha-512", "t5xxl vae", "adaln_single.emb.timestep_embedder.linear_1.bias", "pos_embed.proj.weight")]
    [InlineData("PixArt-XL-2-1024-MS.safetensors", "pixart-alpha", "t5xxl vae", "t_block.1.weight", "x_embedder.proj.weight", "csize_embedder.mlp.0.weight")]
    [InlineData("anima-base.safetensors", "anima", "llm vae", "net.llm_adapter.blocks.0.cross_attn.q_proj.weight")]
    [InlineData("anima-turbo.safetensors", "anima-few", "llm vae", "net.llm_adapter.blocks.0.cross_attn.q_proj.weight")]
    [InlineData("krea2_raw-Q4_K_M.gguf", "krea2-raw", "llm vae", "txtfusion.projector.weight")]
    [InlineData("krea2_turbo-Q4_K_M.gguf", "krea2-turbo", "llm vae", "text_fusion.projector.weight")]
    [InlineData("qwen-image-2.1-Q4_K_M.gguf", "qwen-image-2.1", "llm llmVision vae", "txt_in.text_norm.weight", "transformer_blocks.0.img_mod.1.weight")]
    [InlineData("qwen-image-2.1-turbo-Q4_K_M.gguf", "qwen-image-2.1-turbo", "llm llmVision vae", "txt_in.text_norm.weight")]
    [InlineData("ernie-image-turbo-Q4_K_M.gguf", "ernie-image-few", "llm vae", "layers.0.adaLN_sa_ln.weight")]
    [InlineData("Ovis-Image-7B-Q4_0.gguf", "ovis-image", "llm vae", "double_blocks.0.img_mlp.gate_proj.weight")]
    [InlineData("LongCat-Image-Q4_K_M.gguf", "longcat-image", "llm vae", "double_blocks.0.img_attn.qkv.weight", "txt_in.weight:3584")]
    [InlineData("LongCat-Image-Edit-Turbo-Q4_K_M.gguf", "longcat-image-edit-few", "llm llmVision vae", "single_transformer_blocks.0.attn.to_q.weight", "context_embedder.weight:3584")]
    [InlineData("boogu_image_edit.safetensors", "boogu-image-edit", "llm llmVision vae", "double_stream_layers.0.img_instruct_attn.processor.img_to_q.weight", "noise_refiner.0.x")]
    [InlineData("hidream_o1_image_dev.safetensors", "hidream-o1-dev", "", "model.x_embedder.proj1.weight", "model.language_model.layers.0.self_attn.q_proj.weight")]
    [InlineData("ideogram-4.6-dev-Q4_K.gguf", "ideogram-4.6", "llm vae", "reference_latent_indicator.weight", "ref_latent_proj.weight", "embed_image_indicator.weight")]
    [InlineData("Nucleus-Image-Q5_1.gguf", "nucleus-image", "llm vae", "transformer_blocks.3.img_mlp.experts.gate_up_proj", "transformer_blocks.0.img_mod.1.weight")]
    [InlineData("moss_image_sft_int8_convrot.safetensors", "moss-image", "llm tokenizer vae", "video_embedder.weight", "shared_block_modulation.weight")]
    [InlineData("lens_bf16.safetensors", "lens", "llm tokenizer vae", "transformer_blocks.0.attn.norm_added_q.weight", "transformer_blocks.0.img_mlp.w1.weight", "transformer_blocks.0.img_mod.1.weight", "img_in.weight:128")]
    [InlineData("lens_turbo_bf16.safetensors", "lens-few", "llm tokenizer vae", "transformer_blocks.0.attn.norm_added_q.weight", "transformer_blocks.0.img_mlp.w1.weight")]
    [InlineData("llada-image-q8_0.gguf", "llada-image", "connectors llm tokenizer vae", "sigvq_embedder.1.weight", "x_pad_token", "cap_embedder.1.weight", "noise_refiner.0.x")]
    [InlineData("llada-image-turbo-q8_0.gguf", "llada-image-few", "connectors llm tokenizer vae", "sigvq_embedder.1.weight")]
    [InlineData("ming_image_0.2_design_int8_convrot.safetensors", "ming-image", "llm tokenizer vae", "cap_embedder.0.weight:2560", "noise_refiner.0.attention.qkv.weight")]
    [InlineData("z_image_turbo-Q4_0.gguf", "z-image-turbo", "llm vae", "cap_embedder.0.weight:2560", "noise_refiner.0.attention.qkv.weight", "x_pad_token")]
    [InlineData("model-1k-merge.safetensors", "z-image-l2p", "llm", "cap_embedder.0.weight:2560", "noise_refiner.0.attention.to_q.weight", "local_decoder.out_conv.weight")]
    [InlineData("diffusion_pytorch_model.safetensors", "minit2i-b", "t5xxl", "net.img_embedder.proj1.weight", "net.double_blocks.0.img_norm1.weight:768")]
    [InlineData("diffusion_pytorch_model.safetensors", "minit2i-l", "t5xxl", "net.img_embedder.proj1.weight", "net.double_blocks.0.img_norm1.weight:1248")]
    [InlineData("model.safetensors", "iris", "llm", "y_embedder.layer_pool.weight", "modulation_cores.adaln_img.weight")]
    [InlineData("iris-3b-turbo.safetensors", "iris-few", "llm", "y_embedder.layer_pool.weight", "modulation_cores.adaln_img.weight")]
    [InlineData("fibo2_dev_int8_convrot.safetensors", "fibo-2", "llm llmVision vae", "perceiver.latent_queries", "noise_refiner.0.attention.q_norm.weight")]
    [InlineData("fibo2_edit_turbo_int8_convrot.safetensors", "fibo-2-edit-turbo", "llm llmVision vae", "perceiver.latent_queries")]
    [InlineData("mage_flow_int8_convrot.safetensors", "mage-flow", "llm vae", "transformer_blocks.0.img_mod.1.weight", "img_in.weight:128")]
    [InlineData("mage_flow_edit_turbo_int8_convrot.safetensors", "mage-flow-edit-few", "llm llmVision vae", "transformer_blocks.0.img_mod.1.weight", "img_in.weight:128")]
    [InlineData("sefi-image-5b-turbo.Q4_1.gguf", "sefi-image-few", "llm vae", "dual_time_embed.semantic_embedder.linear_1.weight", "double_stream_modulation_img.lin.weight", "txt_in.weight:7680")]
    [InlineData("minimax_h3_image_pruned-Q2_K.gguf", "minimax-h3-image", "llm vae", "video_patch_proj.weight", "condition_proj.weight:5120", "adaln_t_table:8")]
    [InlineData("p-h3-image_int8_convrot.safetensors", "p-h3-image", "llm vae", "video_patch_proj.weight", "condition_proj.weight:5120", "audio_patch_proj.weight", "adaln_t_table:16")]
    [InlineData("ideogram4-Q8_0.gguf", "ideogram-4", "llm uncondModel vae", "embed_image_indicator.weight")]
    [InlineData("model-00001-of-00008.safetensors", "sensenova-u1.5", "", "language_model.model.layers.0.self_attn.q_proj_mot_gen.weight")]
    [InlineData("boogu_image_edit_turbo_bf16.safetensors", "boogu-image-edit-few", "llm llmVision vae", "double_stream_layers.0.img_instruct_attn.processor.img_to_q.weight")]
    [InlineData("sdxs.safetensors", "sdxs", "clipL vae", "input_blocks.0.0.weight:4", "output_blocks.3.0.in_layers.0.weight")]
    [InlineData("bk-sdm-tiny.safetensors", "sd1", "clipL vae", "input_blocks.0.0.weight:4", "output_blocks.3.0.in_layers.0.weight", "output_blocks.7.1.proj_in.weight")]
    [InlineData("diffusion_pytorch_model.safetensors", "sd1", "clipL vae", "down_blocks.0.attentions.0.transformer_blocks.0.attn2.to_k.weight:768", "up_blocks.1.resnets.0.conv1.weight")]
    [InlineData("diffusion_pytorch_model.safetensors", "sdxl", "clipG clipL vae", "down_blocks.1.attentions.0.transformer_blocks.0.attn2.to_k.weight:2048", "up_blocks.1.resnets.0.conv1.weight")]
    [InlineData("Flex.2-preview.safetensors", "flex2", "clipL t5xxl vae", "double_blocks.0.img_attn.qkv.weight", "guidance_in.in_layer.weight", "img_in.weight:196")]
    [InlineData("flux1-dev.safetensors", "flux1-dev", "clipL t5xxl vae", "single_transformer_blocks.0.attn.to_q.weight", "time_text_embed.guidance_embedder.linear_1.weight", "context_embedder.weight:4096")]
    public void Families_AreKnownByTheirMarks_AndSayWhichFilesTheyNeed(string file, string id, string needed, params string[] tensors)
    {
        var widths = tensors.Select(t => t.Split(':')).ToDictionary(t => t[0], t => t.Length > 1 ? long.Parse(t[1]) : (long?)null);
        foreach (var prefix in new[] { "", "model.diffusion_model." })
        {
            var shape = ImageModelReader.Describe([.. widths.Keys.Select(t => prefix + t)], name => widths[name[prefix.Length..]])!;
            Assert.Equal(id, ImageVersions.Recognize(shape, file).Id);
            Assert.Equal(needed, string.Join(' ', ImageCompanions.ListFor(shape, new()).Where(c => ImageCompanions.IsRequired(c, shape, new(), file)).Select(c => c.Setting).Order(StringComparer.Ordinal)));
        }
    }

    /// <summary>What nobody can use is said when the file is added, and not at the first picture.</summary>
    [Theory]
    [InlineData("inpainting", "input_blocks.0.0.weight", 9, "label_emb.0.0.weight")]
    [InlineData("inpainting", "img_in.weight", 384, "double_blocks.0.img_attn.qkv.weight")]
    [InlineData("after another picture", "img_in.weight", 128, "double_blocks.0.img_attn.qkv.weight")]
    [InlineData("inpainting", "conv_in.weight", 9, "down_blocks.0.attentions.0.transformer_blocks.0.attn2.to_k.weight:768", "up_blocks.0.x")]
    [InlineData("apart into layers", "time_text_embed.addition_t_embedding.weight", 8, "transformer_blocks.0.img_mod.1.weight")]
    [InlineData("again, larger", "net.lq_proj.latent_proj.0.weight", 32)]
    [InlineData("how far away", "depth_reducer.weight", 3, "pixel.y_embedder.layer_pool.weight", "pixel.modulation_cores.adaln_img.weight")]
    [InlineData("makes films", "adaln_t_table", 8, "video_patch_proj.weight", "condition_proj.weight", "audio_patch_proj.weight")]
    [InlineData("makes films", "head.modulation", 8, "blocks.0.cross_attn.norm_k.weight", "patch_embedding.weight")]
    [InlineData("makes films", "txt_in.individual_token_refiner.blocks.0.norm1.weight", 8, "double_blocks.0.img_attn.qkv.weight")]
    [InlineData("cannot read", "time_in_sem.in_layer.weight", 256, "double_blocks.0.x", "double_stream_modulation_img.lin.weight")]
    [InlineData("Lumina 2", "cap_embedder.0.weight", 2304, "noise_refiner.0.attention.qkv.weight")]
    [InlineData(null, "cap_embedder.0.weight", 2560, "noise_refiner.0.attention.qkv.weight")]
    [InlineData(null, "img_in.weight", 64, "double_blocks.0.img_attn.qkv.weight")]
    [InlineData(null, "img_in.weight", 128, "model.diffusion_model.double_stream_modulation_img.lin.weight")]
    [InlineData(null, "input_blocks.0.0.weight", 4, "label_emb.0.0.weight")]
    public async Task Versions_ThatCannotDrawFromWords_AreRefused(string? problem, string input, int width, params string[] others)
    {
        using var files = new TestModelFiles();
        var isPart = input.StartsWith("input_blocks", StringComparison.Ordinal);
        var rest = others.Select(o => o.Split(':')).ToDictionary(o => o[0], o => o.Length > 1 ? int.Parse(o[1]) : 8);
        var gguf = files.WriteGguf("x.gguf", new Dictionary<string, object>(), [(input, isPart ? [3, 3, width, 2] : [width, 2], 16), .. rest.Select(o => (o.Key, new long[] { o.Value }, 16))]);
        var tensors = rest.ToDictionary(o => o.Key, o => (object)new { dtype = "F16", shape = new[] { o.Value }, data_offsets = new[] { 0, 16 } });
        tensors[input] = new { dtype = "F16", shape = isPart ? [2, width, 3, 3] : new[] { 2, width }, data_offsets = new[] { 0, 16 } };
        var safetensors = files.WriteSafetensors("x.safetensors", JsonSerializer.Serialize(tensors), 16);
        foreach (var file in new[] { gguf, safetensors })
        {
            var info = await ModelFileInspector.InspectAsync(file, TestContext.Current.CancellationToken);
            if (problem is null)
            {
                Assert.Equal((ModelRole.Image, null), (info.Role, info.Problem));
            }
            else
            {
                Assert.Contains(problem, info.Problem);
            }
        }
    }

    [Fact]
    public void Request_FitsModelsWithStepsOfTheirOwn_AndThoseThatDrawPixels()
    {
        static Dictionary<string, object> Ask(ImageModelFamily family, string id, ImageSettings? settings = null) => StableDiffusionEngine.CreateRequest(
            new ImageRequest("x") { Settings = settings ?? new(), Quality = ImageQuality.Best }, ImageVersions.ListFor(new(family, true, true)).Single(v => v.Id == id));

        var turbo = Ask(ImageModelFamily.QwenImage21, "qwen-image-2.1-turbo");
        Assert.Equal((8L, 9), (turbo["sample.steps"], Assert.IsAssignableFrom<IReadOnlyList<double>>(turbo["sample.sigmas"]).Count));
        Assert.False(Ask(ImageModelFamily.QwenImage21, "qwen-image-2.1-turbo", new() { Steps = 6 }).ContainsKey("sample.sigmas"));
        Assert.False(Ask(ImageModelFamily.QwenImage21, "qwen-image-2.1-turbo", new() { Schedule = "simple" }).ContainsKey("sample.sigmas"));

        // Their makers name the noise for every step too, one number more than there are steps.
        Assert.All(new[] { Ask(ImageModelFamily.MiniMaxH3Image, "minimax-h3-image"), Ask(ImageModelFamily.PH3Image, "p-h3-image") }, asked =>
            Assert.Equal((long)asked["sample.steps"] + 1, Assert.IsAssignableFrom<IReadOnlyList<double>>(asked["sample.sigmas"]).Count));

        Assert.Equal("sefi_alpha=0.3", Ask(ImageModelFamily.SefiImage, "sefi-image")["sample.args"]);
        Assert.False(Ask(ImageModelFamily.SefiImage, "sefi-image-few").ContainsKey("sample.args"));

        // They have no small version of the picture that could be drawn again larger, or be turned into pixels piece by piece.
        var pixels = Ask(ImageModelFamily.ChromaRadiance, "chroma-radiance", new() { Size = 1536 });
        Assert.False(pixels.ContainsKey("hires.enabled") || pixels.ContainsKey("vae_tiling.enabled"));
        Assert.Equal("logit_normal", Ask(ImageModelFamily.Ideogram46, "ideogram-4.6")["sample.scheduler"]);
        Assert.All(Enum.GetValues<ImageModelFamily>().SelectMany(f => ImageVersions.ListFor(new(f, true, true))), v =>
        {
            Assert.Contains(v.Sampler, ImageQualities.Samplers.Select(s => s.Id));
            Assert.True(v.Schedule is null || ImageQualities.Schedules.Any(s => s.Id == v.Schedule), v.Id);
        });
    }

    /// <summary>Many files are called the same, and lie in a folder that says more.</summary>
    [Theory]
    [InlineData(@"C:\iris-3b\turbo\model.safetensors", "iris-few")]
    [InlineData(@"C:\iris-3b\model.safetensors", "iris")]
    [InlineData(@"C:\iris-3b-turbo\transformer\diffusion_pytorch_model.fp16.safetensors", "iris-few")]
    [InlineData(@"C:\iris-3b-turbo\transformer\diffusion_pytorch_model-00001-of-00003.safetensors", "iris-few")]
    [InlineData(@"C:\turbo\iris-3b.safetensors", "iris")]
    [InlineData("model.safetensors", "iris")]
    [InlineData(null, "iris")]
    public void Folder_SaysWhatAFileWithoutANameIs(string? path, string version) =>
        Assert.Equal(version, ImageVersions.Recognize(new(ImageModelFamily.Iris, false, true), path).Id);

    /// <summary>It has the names of Z-Image, and only a note for another program tells it apart.</summary>
    [Fact]
    public async Task MingImageForLayers_IsRefused()
    {
        using var files = new TestModelFiles();
        string Write(string name, Dictionary<string, string> notes) => files.WriteSafetensors(name, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["__metadata__"] = notes,
            ["noise_refiner.0.attention.qkv.weight"] = new { dtype = "F16", shape = new[] { 8 }, data_offsets = new[] { 0, 16 } },
            ["x_pad_token"] = new { dtype = "F16", shape = new[] { 8 }, data_offsets = new[] { 0, 16 } },
        }), 16);
        var layers = await ModelFileInspector.InspectAsync(Write("a.safetensors", new() { ["config"] = """{"transformer": {"image_model": "ming_image"}}""" }), TestContext.Current.CancellationToken);
        Assert.Contains("apart into layers", layers.Problem);
        Assert.Null((await ModelFileInspector.InspectAsync(Write("b.safetensors", []), TestContext.Current.CancellationToken)).Problem);
    }

    [Theory]
    [InlineData(ImageModelFamily.MossImage, "dpm++2m_sde", false)]
    [InlineData(ImageModelFamily.MossImage, "euler", true)]
    [InlineData(ImageModelFamily.MossImage, "", true)]
    [InlineData(ImageModelFamily.MossImage, null, true)]
    [InlineData(ImageModelFamily.Flux3, "er_sde", true)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "dpm++2m_sde", true)]
    [InlineData(ImageModelFamily.Other, "dpm++2m_sde", true)]
    public void Samplers_ThatMaySpoilTheModel_AreKnown(ImageModelFamily family, string? sampler, bool suits) =>
        Assert.Equal(suits, ImageVersions.Recognize(new(family, true, true), "model.safetensors").SuitsSampler(sampler));

    /// <summary>A file that was given another name still says what it is, in both formats.</summary>
    [Fact]
    public async Task Title_CountsWhenTheNameSaysNothing()
    {
        using var files = new TestModelFiles();
        var gguf = files.WriteGguf("mine.gguf", new Dictionary<string, object> { ["general.name"] = "Z Image Turbo" }, ("noise_refiner.0.attention.qkv.weight", [8], 16));
        var safetensors = files.WriteSafetensors("mine.safetensors", JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["__metadata__"] = new Dictionary<string, string> { ["modelspec.title"] = "FLUX.1 Kontext dev" },
            ["guidance_in.in_layer.weight"] = new { dtype = "F16", shape = new[] { 8 }, data_offsets = new[] { 0, 16 } },
            ["double_blocks.0.img_attn.qkv.weight"] = new { dtype = "F16", shape = new[] { 8 }, data_offsets = new[] { 0, 16 } },
        }), 16);

        Assert.Equal("Z-Image Turbo", (await ModelFileInspector.InspectAsync(gguf, TestContext.Current.CancellationToken)).Family);
        var kontext = await ModelFileInspector.InspectAsync(safetensors, TestContext.Current.CancellationToken);
        Assert.Equal("FLUX.1 Kontext", kontext.Family);
        Assert.True(ImageCompanions.Edits(safetensors, kontext.Image!, new()));
    }
}
