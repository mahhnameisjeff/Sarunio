using System.Text.Json;
using Sarunio.Backends.StableDiffusion;
using Sarunio.Core.Images;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using Sarunio.Drawing;

namespace Sarunio.Core.Tests;

public sealed class ImageAddOnTests : IDisposable
{
    private readonly TestModelFiles _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    /// <summary>Names as kohya's scripts, diffusers and ComfyUI write them.</summary>
    [Theory]
    [InlineData(ImageModelFamily.StableDiffusion1, "lora_unet_down_blocks_1_attentions_0_transformer_blocks_0_attn2_to_k.lora_down.weight", 768)]
    [InlineData(ImageModelFamily.StableDiffusion2, "lora_unet_down_blocks_1_attentions_0_transformer_blocks_0_attn2_to_k.lora_down.weight", 1024)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "lora_unet_input_blocks_4_1_transformer_blocks_0_attn2_to_k.lora_down.weight", 2048)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "unet.down_blocks.1.attentions.0.transformer_blocks.0.attn2.to_k.lora_A.weight", 2048)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "lora_te2_text_model_encoder_layers_0_self_attn_k_proj.lora_down.weight", 1280)]
    [InlineData(ImageModelFamily.StableDiffusion3, "lora_unet_joint_blocks_0_x_block_attn_qkv.lora_down.weight", 1536)]
    [InlineData(ImageModelFamily.StableDiffusion3, "transformer.transformer_blocks.0.attn.to_q.lora_A.weight", 2432)]
    [InlineData(ImageModelFamily.Flux, "lora_unet_single_blocks_0_linear2.lora_down.weight", 15360)]
    [InlineData(ImageModelFamily.Flux, "transformer.single_transformer_blocks.0.proj_mlp.lora_A.weight", 3072)]
    [InlineData(ImageModelFamily.Flux2, "diffusion_model.single_blocks.0.linear2.lora_A.weight", 12288)]
    [InlineData(ImageModelFamily.Flux2, "diffusion_model.double_blocks.0.img_attn.qkv.lora_A.weight", 4096)]
    [InlineData(ImageModelFamily.Flux2, "transformer.single_transformer_blocks.0.attn.to_qkv_mlp_proj.lora_A.weight", 3072)]
    [InlineData(ImageModelFamily.Flux3, "diffusion_model.content_mode_blocks.image.0.q_proj.lora_A.weight", 2560)]
    [InlineData(ImageModelFamily.QwenImage, "transformer_blocks.0.img_mlp.net.2.lora_down.weight", 12288)]
    [InlineData(ImageModelFamily.QwenImage, "transformer.transformer_blocks.0.attn.to_q.lora_A.weight", 3072)]
    [InlineData(ImageModelFamily.ZImage, "diffusion_model.layers.0.attention.to_q.lora_A.weight", 3840)]
    [InlineData(ImageModelFamily.MossImage, "diffusion_model.layers.0.proj.ffn_down.lora_down.weight", 8192)]
    [InlineData(ImageModelFamily.MossImage, "layers.0.proj.ffn_up_gate.lora_A", 3072)]
    [InlineData(null, "lora_unet_double_blocks_0_img_attn_qkv.lora_down.weight", 3072)]
    [InlineData(null, "lora_te_text_model_encoder_layers_0_self_attn_k_proj.lora_down.weight", 768)]
    public async Task Family_IsKnownFromTheNamesAndWidths(ImageModelFamily? family, string tensor, int width)
    {
        var file = await ModelFileInspector.InspectAsync(WriteLora("style.safetensors", tensor, width), Ct);
        Assert.Equal((null, family), (file.Role, file.AddOn!.Family));
        Assert.Contains("add-on", file.Problem);
    }

    [Fact]
    public async Task AddOn_IsTakenOnlyByModelsItWasMadeFor()
    {
        var sdxl = await ModelFileInspector.InspectAsync(WriteLora("ink.safetensors", "lora_unet_input_blocks_4_1_transformer_blocks_0_attn2_to_k.lora_down.weight", 2048, "ink drawing "), Ct);
        Assert.Equal("ink drawing", sdxl.AddOn!.Words);
        Assert.Null(ImageAddOns.FindProblem(ImageModelFamily.StableDiffusionXl, sdxl));
        Assert.Null(ImageAddOns.FindProblem(ImageModelFamily.Other, sdxl));
        Assert.Contains("made for SDXL, and this model is FLUX.1", ImageAddOns.FindProblem(ImageModelFamily.Flux, sdxl));

        // Chroma has the layers of FLUX.1, so what was made for it looks the same.
        var flux = await ModelFileInspector.InspectAsync(WriteLora("f.safetensors", "lora_unet_single_blocks_0_linear2.lora_down.weight", 15360), Ct);
        Assert.Null(ImageAddOns.FindProblem(ImageModelFamily.Chroma, flux));
        Assert.Contains("this model is Chroma", ImageAddOns.FindProblem(ImageModelFamily.Chroma, sdxl));

        // Nobody knows, so the user may try.
        var unknown = await ModelFileInspector.InspectAsync(WriteLora("x.safetensors", "lora_unet_double_blocks_0_img_attn_qkv.lora_down.weight", 3072), Ct);
        Assert.Null(ImageAddOns.FindProblem(ImageModelFamily.Flux2, unknown));

        // Add-ons of chat models, and models themselves.
        var chat = await ModelFileInspector.InspectAsync(WriteLora("chat.safetensors", "base_model.model.model.layers.0.self_attn.q_proj.lora_A.weight", 4096), Ct);
        Assert.Contains("not a LoRA for image models", ImageAddOns.FindProblem(ImageModelFamily.Flux, chat));
        var model = await ModelFileInspector.InspectAsync(_files.WriteGguf("m.gguf", new Dictionary<string, object>(), ("noise_refiner.0.attention.qkv.weight", [8], 16)), Ct);
        Assert.Contains("not a LoRA for image models", ImageAddOns.FindProblem(ImageModelFamily.ZImage, model));
    }

    [Fact]
    public void AddOns_ReachTheEngine_WithTheirWords()
    {
        var version = ImageVersions.Recognize(new(ImageModelFamily.StableDiffusionXl, true, true), null);
        ImageAddOn[] addOns = [new("a.safetensors") { Strength = 0.8, Words = "ink drawing, " }, new("b.safetensors") { Strength = 0, Words = "off" }, new("c.safetensors") { Strength = -1 }];
        var options = StableDiffusionEngine.CreateRequest(new ImageRequest("a smith"), version, addOns);
        Assert.Equal("ink drawing, a smith", options["prompt"]);
        Assert.Equal([new AddOn("a.safetensors", 0.8), new AddOn("c.safetensors", -1)], Assert.IsAssignableFrom<IReadOnlyList<AddOn>>(options["loras"]));
        Assert.False(StableDiffusionEngine.CreateRequest(new ImageRequest("a smith"), version, [addOns[1]]).ContainsKey("loras"));
    }

    [Theory]
    [InlineData(ImageModelFamily.StableDiffusionXl, "sdxl_lightning_8step_lora.safetensors", "sdxl-few", 8, 1.5)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "dmd2_sdxl_4step_lora_fp16.safetensors", "sdxl-lcm", 4, 1)]
    [InlineData(ImageModelFamily.QwenImage, "Qwen-Image-Lightning-4steps-V1.0.safetensors", "qwen-image-few", 4, 1)]
    [InlineData(ImageModelFamily.StableDiffusionXl, "ink_style.safetensors", "sdxl", 20, 5)]
    public void AddOn_ForFewSteps_ChangesTheRest(ImageModelFamily family, string file, string id, int steps, double guidance)
    {
        var shape = new ImageModelShape(family, true, true);
        var settings = ImageAddOns.With(new(), [new ImageAddOn(file)]);
        var version = ImageVersions.Find(shape, settings, "model.safetensors");
        Assert.Equal((id, steps, guidance), (version.Id, version.Steps, version.Guidance));
        Assert.False(ImageVersions.Find(shape, ImageAddOns.With(settings, [new ImageAddOn(file) { Strength = 0 }]), "model.safetensors").IsFewStep);
        Assert.Null(ImageAddOns.With(settings, []).AddOns);
    }

    /// <summary>A family without a version of its own for few steps still gets few.</summary>
    [Fact]
    public void AddOn_ForFewSteps_WorksWithAnyFamily()
    {
        var version = ImageVersions.Find(new(ImageModelFamily.ZImage, true, true), ImageAddOns.With(new(), [new ImageAddOn("turbo_lora.safetensors")]), "z_image.gguf");
        Assert.Equal((8, 1.0, true), (version.Steps, version.Guidance, version.IsFewStep));
    }

    [Fact]
    public async Task Library_KeepsAddOns_CountsThem_AndNoticesWhenTheyAreGone()
    {
        var backends = new BackendRegistry();
        backends.Register(new StableDiffusionBackend());
        var data = Path.Combine(_files.Folder, "data");
        var lora = Path.GetFullPath(WriteLora("styles/ink.safetensors", "lora_te2_x.lora_down.weight", 1280));
        var library = await ModelLibrary.LoadAsync(data, backends, Ct);
        var art = await library.AddAsync(_files.WriteGguf("art.gguf", new Dictionary<string, object>(), ("input_blocks.0.0.weight", [4], 16), ("label_emb.0.0.weight", [4], 16)), ct: Ct);
        await library.UpdateAsync(art with { Settings = ImageAddOns.With(art.Settings, [new ImageAddOn(lora) { Strength = 0.5, Words = "ink" }]) }, Ct);

        // The app and its data can move together.
        Assert.Contains("\"../styles/ink.safetensors\"", await File.ReadAllTextAsync(Path.Combine(data, "models.json"), Ct));
        art = (await ModelLibrary.LoadAsync(data, backends, Ct)).Entries.Single();
        Assert.Equal(new ImageAddOn(lora) { Strength = 0.5, Words = "ink" }, Assert.Single(art.Settings.AddOns!));
        Assert.Contains(lora, art.ListFiles());

        Assert.Equal(1000 + new FileInfo(lora).Length, FitEstimator.ImageBytes(1000, art.Settings));
        var shape = new ImageModelShape(ImageModelFamily.StableDiffusionXl, true, true);
        Assert.Null(ImageCompanions.FindProblem(shape, art.Settings));
        File.Delete(lora);
        Assert.Contains("“ink” is not there any more", ImageCompanions.FindProblem(shape, art.Settings));
    }

    private string WriteLora(string name, string tensor, int width, string? words = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_files.PathOf(name))!);
        return _files.WriteSafetensors(name, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["__metadata__"] = words is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["modelspec.trigger_phrase"] = words },
            [tensor] = new { dtype = "F16", shape = new[] { 4, width }, data_offsets = new[] { 0, 16 } },
        }), 16);
    }
}
