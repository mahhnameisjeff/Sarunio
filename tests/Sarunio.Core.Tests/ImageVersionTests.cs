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
    [InlineData(null, "img_in.weight", 64, "double_blocks.0.img_attn.qkv.weight")]
    [InlineData(null, "img_in.weight", 128, "model.diffusion_model.double_stream_modulation_img.lin.weight")]
    [InlineData(null, "input_blocks.0.0.weight", 4, "label_emb.0.0.weight")]
    public async Task Versions_ThatCannotDrawFromWords_AreRefused(string? problem, string input, int width, string other)
    {
        using var files = new TestModelFiles();
        var isPart = input.StartsWith("input_blocks", StringComparison.Ordinal);
        var gguf = files.WriteGguf("x.gguf", new Dictionary<string, object>(), (input, isPart ? [3, 3, width, 2] : [width, 2], 16), (other, [8], 16));
        var safetensors = files.WriteSafetensors("x.safetensors", JsonSerializer.Serialize(new Dictionary<string, object>
        {
            [input] = new { dtype = "F16", shape = isPart ? [2, width, 3, 3] : new[] { 2, width }, data_offsets = new[] { 0, 16 } },
            [other] = new { dtype = "F16", shape = new[] { 8 }, data_offsets = new[] { 0, 16 } },
        }), 16);
        foreach (var file in new[] { gguf, safetensors })
        {
            var info = await ModelFileInspector.InspectAsync(file, TestContext.Current.CancellationToken);
            Assert.Equal(ModelRole.Image, info.Role);
            if (problem is null)
            {
                Assert.Null(info.Problem);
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
