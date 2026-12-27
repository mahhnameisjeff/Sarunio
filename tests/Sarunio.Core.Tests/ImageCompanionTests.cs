using System.Text.Json;
using Sarunio.Backends.AudioCpp;
using Sarunio.Backends.Piper;
using Sarunio.Backends.StableDiffusion;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using Sarunio.Core.Setup;

namespace Sarunio.Core.Tests;

public class ImageCompanionTests
{
    private static readonly string AnyFile = typeof(ImageCompanionTests).Assembly.Location;

    private static ImageModelShape Shape(ImageModelFamily family, bool hasEncoder = false, bool hasVae = false) => new(family, hasEncoder, hasVae);

    [Theory]
    [InlineData(ImageModelFamily.Flux, false, false, "a VAE and the text encoders CLIP-L and T5-XXL")]
    [InlineData(ImageModelFamily.StableDiffusion3, false, true, "the text encoders CLIP-L, CLIP-G and T5-XXL")]
    [InlineData(ImageModelFamily.StableDiffusion1, false, true, "the text encoder CLIP-L")]
    [InlineData(ImageModelFamily.ZImage, false, false, "a VAE and a text encoder")]
    [InlineData(ImageModelFamily.StableDiffusionXl, true, false, "a VAE")]
    [InlineData(ImageModelFamily.MossImage, false, false, "the VAE of FLUX.2, the text encoder Qwen3.5 9B and the word list of the text encoder, called “tokenizer.json”")]
    [InlineData(ImageModelFamily.MiniT2I, false, false, "the text encoder FLAN-T5 Large")]
    [InlineData(ImageModelFamily.Ideogram4, false, false, "its second half, for drawing without words, the VAE of FLUX.2 and the text encoder Qwen3-VL 8B")]
    public void Problem_NamesWhatIsMissing(ImageModelFamily family, bool hasEncoder, bool hasVae, string missing) =>
        Assert.Contains($"It also needs {missing}:", ImageCompanions.FindProblem(Shape(family, hasEncoder, hasVae), new()));

    /// <summary>These are asked for openly on the Models screen; the others are under Advanced.</summary>
    [Theory]
    [InlineData(ImageModelFamily.Flux3, false, false, "flux3.gguf", "vae llm", "")]
    [InlineData(ImageModelFamily.Flux, false, true, "flux1.gguf", "clipL t5xxl", "vae")]
    [InlineData(ImageModelFamily.StableDiffusionXl, true, true, "sdxl.safetensors", "", "vae clipL clipG")]
    [InlineData(ImageModelFamily.QwenImage, false, false, "qwen-image.gguf", "vae llm", "llmVision")]
    [InlineData(ImageModelFamily.QwenImage, false, false, "qwen-image-edit.gguf", "vae llm llmVision", "")]
    [InlineData(ImageModelFamily.MossImage, false, false, "moss.gguf", "vae llm tokenizer", "llmVision")]
    [InlineData(ImageModelFamily.LladaImage, false, false, "llada.gguf", "vae llm tokenizer connectors", "")]
    [InlineData(ImageModelFamily.PH3Image, false, false, "p-h3.gguf", "vae llm", "llmVision connectors")]
    [InlineData(ImageModelFamily.Ideogram4, false, false, "ideogram4.gguf", "uncondModel vae llm", "")]
    [InlineData(ImageModelFamily.SenseNovaU1, true, false, "model-00001-of-00008.safetensors", "", "")]
    [InlineData(ImageModelFamily.Other, false, false, "x.gguf", "vae clipL clipG t5xxl llm", "llmVision")]
    public void Files_AreRequired_WhenTheModelHasNoSuchPart(ImageModelFamily family, bool hasEncoder, bool hasVae, string name, string required, string optional)
    {
        var shape = Shape(family, hasEncoder, hasVae);
        var files = ImageCompanions.ListFor(shape, new()).ToLookup(c => ImageCompanions.IsRequired(c, shape, new(), name), c => c.Setting);
        Assert.Equal((required, optional), (string.Join(' ', files[true]), string.Join(' ', files[false])));
    }

    [Fact]
    public void LostFile_IsSaidToBeWhereItIsShown()
    {
        var (whole, part) = (Shape(ImageModelFamily.StableDiffusionXl, true, true), Shape(ImageModelFamily.StableDiffusionXl, true));
        var settings = ImageCompanions.With(new(), ImageCompanions.ListFor(whole, new()).Single(c => c.IsVae), AnyFile + ".gone");
        Assert.EndsWith("Choose it again on the Models screen, under Advanced.", ImageCompanions.FindProblem(whole, settings));
        Assert.EndsWith("Choose it again on the Models screen.", ImageCompanions.FindProblem(part, settings));
    }

    [Fact]
    public void ChosenFiles_SolveIt_UntilOneIsLost_AndCanBeTakenAway()
    {
        var shape = Shape(ImageModelFamily.Flux);
        var settings = new ModelSettings { EngineSettings = new() { ["photoMaker"] = JsonSerializer.SerializeToElement("x") } };
        var files = ImageCompanions.ListFor(shape, settings);
        Assert.Equal(["vae", "clipL", "t5xxl"], files.Select(f => f.Setting));

        var chosen = files.Aggregate(settings, (s, f) => ImageCompanions.With(s, f, AnyFile));
        Assert.Null(ImageCompanions.FindProblem(shape, chosen));
        Assert.Equal(AnyFile, ImageCompanions.PathOf(files[1], chosen));

        Assert.Contains("“VAE” is not there any more", ImageCompanions.FindProblem(shape, ImageCompanions.With(chosen, files[0], AnyFile + ".gone")));

        // Settings this app does not know about stay.
        var without = files.Aggregate(chosen, (s, f) => ImageCompanions.With(s, f, null));
        Assert.Equal(["photoMaker"], without.EngineSettings!.Keys);
        Assert.Null(ImageCompanions.With(ImageCompanions.With(new(), files[0], AnyFile), files[0], null).EngineSettings);
    }

    /// <summary>With another one, the image engine stops the whole app at the first picture.</summary>
    [Theory]
    [InlineData(ImageModelFamily.Flux2, 7680, 2560, true)]
    [InlineData(ImageModelFamily.Flux2, 12288, 4096, true)]
    [InlineData(ImageModelFamily.Flux2, 12288, 2560, false)]
    [InlineData(ImageModelFamily.ZImage, 2560, 2560, true)]
    [InlineData(ImageModelFamily.ZImage, 2560, 4096, false)]
    [InlineData(ImageModelFamily.Flux3, 20480, 2560, true, "qwen3vl")]
    [InlineData(ImageModelFamily.Flux3, 20480, 2560, false)]
    [InlineData(ImageModelFamily.QwenImage, 3584, 3584, true, "qwen2vl")]
    [InlineData(ImageModelFamily.QwenImage, 3584, 3584, false)]
    public async Task LanguageModel_HasToFitTheImageModel(ImageModelFamily family, int reads, int encoderWidth, bool fits, string encoderKind = "qwen3")
    {
        using var files = new TestModelFiles();
        var encoder = files.WriteChatModel("encoder.gguf", encoderKind, extra: new() { [$"{encoderKind}.embedding_length"] = (uint)encoderWidth });
        var settings = new ModelSettings { EngineSettings = new() { ["vae"] = JsonSerializer.SerializeToElement(AnyFile), ["llm"] = JsonSerializer.SerializeToElement(encoder) } };
        var (marker, reader) = family switch
        {
            ImageModelFamily.Flux2 => ("double_blocks.0.double_stream_modulation_img.lin.weight", "txt_in.weight"),
            ImageModelFamily.Flux3 => ("emb_in.image.weight", "txt_in.weight"),
            ImageModelFamily.QwenImage => ("transformer_blocks.0.img_mod.1.weight", "txt_in.weight"),
            _ => ("noise_refiner.0.x_pad_token", "cap_embedder.0.weight"),
        };

        // The two formats list the sizes of a tensor in opposite order.
        var gguf = files.WriteGguf("image.gguf", new Dictionary<string, object>(), (marker, [8], 16), (reader, [reads, 8], 16));
        var safetensors = files.WriteSafetensors("image.safetensors", JsonSerializer.Serialize(new Dictionary<string, object>
        {
            [marker] = new { dtype = "F16", shape = new[] { 8 }, data_offsets = new[] { 0, 16 } },
            [reader] = new { dtype = "F16", shape = new[] { 8, reads }, data_offsets = new[] { 0, 16 } },
        }), 16);
        foreach (var path in new[] { gguf, safetensors })
        {
            var image = await ModelFileInspector.InspectAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal(family, image.Image?.Family);
            var problem = new StableDiffusionBackend().FindProblem(image, settings);
            Assert.Equal(fits, problem is null);
            Assert.True(fits || problem!.StartsWith("“encoder.gguf” is not the text encoder of this image model", StringComparison.Ordinal), problem);
        }
    }

    /// <summary>Text encoders are often safetensors files, and those say what they are only by the names in them.</summary>
    [Theory]
    [InlineData(ImageModelFamily.MossImage, null, 4096, "model.language_model.layers.0.linear_attn.norm.weight", "model.visual.blocks.0.x")]
    [InlineData(ImageModelFamily.MossImage, "needs Qwen3.5 9B", 2560, "model.visual.deepstack_merger_list.0.norm.weight")]
    [InlineData(ImageModelFamily.MossImage, "needs Qwen3.5 9B", 4096, "model.layers.0.self_attn.q_norm.weight")]
    [InlineData(ImageModelFamily.Flux3, "needs Qwen3-VL 4B", 4096, "model.language_model.layers.0.linear_attn.norm.weight")]
    [InlineData(ImageModelFamily.Flux3, null, 2560, "model.layers.0.self_attn.q_norm.weight")]
    [InlineData(ImageModelFamily.MiniMaxH3Image, null, 5120, "visual.deepstack_merger_list.0.norm.weight")]
    [InlineData(ImageModelFamily.MiniMaxH3Image, "with a connector file", 2560, "visual.deepstack_merger_list.0.norm.weight")]
    [InlineData(ImageModelFamily.MiniMaxH3Image, null, 2560, "visual.deepstack_merger_list.0.norm.weight", "text_connector.proj.weight")]
    [InlineData(ImageModelFamily.MiniMaxH3Image, "whose name starts with “mmproj”", 5120, "model.layers.0.self_attn.q_norm.weight")]
    [InlineData(ImageModelFamily.MingImage, null, 2048, "thinker.layers.0.x", "connector.layers.0.x")]
    [InlineData(ImageModelFamily.MingImage, "needs Ling-mini 2.0 of Ming-Image", 2048, "model.layers.0.x")]
    [InlineData(ImageModelFamily.Lens, "2560 numbers long", 2560, "layers.0.x")]
    [InlineData(ImageModelFamily.MiniT2I, null, 1024, "encoder.block.0.x")]
    [InlineData(ImageModelFamily.MiniT2I, "The right one is the text encoder FLAN-T5 Large", 4096, "encoder.block.0.x")]
    public void SafetensorsEncoder_HasToFitTheImageModel(ImageModelFamily family, string? problem, int width, params string[] names)
    {
        using var files = new TestModelFiles();
        var tensors = names.ToDictionary(n => n, _ => (object)new { dtype = "I8", shape = new[] { 4 }, data_offsets = new[] { 0, 16 } });
        tensors[family == ImageModelFamily.MiniT2I ? "shared.weight" : "model.embed_tokens.weight"] = new { dtype = "I8", shape = new[] { 9, width }, data_offsets = new[] { 0, 16 } };
        var encoder = files.WriteSafetensors("words.safetensors", JsonSerializer.Serialize(tensors), 16);
        var needed = family switch { ImageModelFamily.MossImage => 4096, ImageModelFamily.Flux3 => 2560, ImageModelFamily.MiniMaxH3Image => 5120, ImageModelFamily.MingImage => 2048, ImageModelFamily.Lens => 2880, _ => 1024 };
        var shape = Shape(family) with { EncoderWidth = needed };
        var settings = Choose(new(), shape, (family == ImageModelFamily.MiniT2I ? "t5xxl" : "llm", encoder), ("vae", AnyFile), ("tokenizer", WriteTokenizer(files)));
        var found = ImageCompanions.FindProblem(shape, settings, "model.gguf");
        if (problem is null)
        {
            Assert.Null(found);
        }
        else
        {
            Assert.Contains(problem, found);
        }
    }

    /// <summary>The engine cannot load some forms that ComfyUI has, and draws rubbish with others. Neither says why.</summary>
    [Theory]
    [InlineData("nvfp4", "U8", "weight_scale", "F8_E4M3", "weight_scale_2", "F32")]
    [InlineData("mxfp8", "F8_E4M3", "weight_scale", "U8")]
    [InlineData(null, "I8", "weight_scale", "F32", "comfy_quant", "U8")]
    [InlineData(null, "U8", "weight_scale", "F32", "weight_codebook", "F32", "comfy_quant", "U8")]
    [InlineData(null, "F8_E4M3", "scale_weight", "F32")]
    public async Task CompressedForm_HasToBeOneThatTheEngineReads(string? form, string weight, params string[] others)
    {
        using var files = new TestModelFiles();
        string Write(string name, string layer, params string[] more)
        {
            var tensors = new Dictionary<string, object> { [layer + ".weight"] = Tensor(weight) };
            for (var i = 0; i < others.Length; i += 2)
            {
                tensors[$"{layer}.{others[i]}"] = Tensor(others[i + 1]);
            }

            foreach (var plain in more)
            {
                tensors[plain] = Tensor("BF16");
            }

            return files.WriteSafetensors(name, JsonSerializer.Serialize(tensors), 16);
        }

        static object Tensor(string type) => new { dtype = type, shape = new[] { 4, 4 }, data_offsets = new[] { 0, 16 } };

        var model = await ModelFileInspector.InspectAsync(Write("image.safetensors", "transformer_blocks.0.img_mod.1", "txt_in.weight"), TestContext.Current.CancellationToken);
        Assert.Equal(ImageModelFamily.QwenImage, model.Image?.Family);
        Assert.Equal(form is not null, model.Problem?.Contains($"compressed as “{form}”", StringComparison.Ordinal) == true);

        var shape = Shape(ImageModelFamily.Lens);
        var settings = Choose(new(), shape, ("llm", Write("words.safetensors", "layers.0.mlp")), ("vae", AnyFile), ("tokenizer", WriteTokenizer(files)));
        var problem = ImageCompanions.FindProblem(shape, settings);
        Assert.Equal(form is null ? null : $"“words.safetensors” is compressed as “{form}”, which the image engine cannot read. Take the file in another form, such as GGUF, int8 or bf16, and choose it on the Models screen.", problem);
    }

    /// <summary>The names are from real files. All VAEs have to pass, however strange.</summary>
    [Theory]
    [InlineData(null, "bn.running_mean", "decoder.conv_in.weight", "encoder.quant_conv.weight")]
    [InlineData(null, "decoder.up_blocks.0.resnets.0.conv1.weight", "encoder.down_blocks.0.resnets.0.conv1.weight")]
    [InlineData(null, "conv1.weight", "decoder.middle.0.residual.0.gamma", "decoder.upsamples.0.residual.0.gamma")]
    [InlineData(null, "pipeline.blocks.0.x", "pipeline.t_embedder.mlp.0.weight", "pipeline.y_embedder.x", "student.dconv_encoder.x")]
    [InlineData(null, "decoder.mask_token", "decoder.transformer_blocks.0.x", "encoder.down.0.x")]
    [InlineData(null, "model.diffusion_model.input_blocks.0.0.weight", "first_stage_model.decoder.conv_in.weight", "cond_stage_model.transformer.text_model.embeddings.token_embedding.weight")]
    [InlineData("a text encoder, not a VAE", "model.language_model.embed_tokens.weight", "model.visual.blocks.0.x")]
    [InlineData("a text encoder, not a VAE", "text_model.embeddings.token_embedding.weight", "text_model.encoder.layers.0.x")]
    [InlineData("a text encoder, not a VAE", "shared.weight", "encoder.block.0.x")]
    [InlineData("a model that draws, not a VAE", "double_blocks.0.img_attn.qkv.weight", "img_in.weight")]
    [InlineData("a LoRA, not a VAE", "diffusion_model.double_blocks.0.img_attn.qkv.lora_down.weight")]
    [InlineData("only a tiny VAE for quick previews (TAE)", "decoder.layers.1.weight", "encoder.layers.0.weight")]
    [InlineData("only a tiny VAE for quick previews (TAE)", "decoder.1.weight", "decoder.3.conv.0.weight")]
    [InlineData("only a tiny VAE for quick previews (TAE)", "1.weight", "3.conv.0.weight")]
    [InlineData("only a tiny VAE for quick previews (TAE)", "extra_decoder.weight", "tiny_vae.decoder.layers.0.weight")]
    public void Vae_IsNotAnotherFileBesideIt(string? other, params string[] names)
    {
        using var files = new TestModelFiles();
        var vaes = new[]
        {
            files.WriteSafetensors("some.safetensors", JsonSerializer.Serialize(names.ToDictionary(n => n, _ => new { dtype = "F16", shape = new[] { 8 }, data_offsets = new[] { 0, 16 } })), 16),
            files.WriteGguf("some.gguf", new Dictionary<string, object>(), [.. names.Select(n => (n, new long[] { 8 }, 16))]),
        };
        foreach (var vae in vaes)
        {
            var name = Path.GetFileName(vae);
            var flux = Shape(ImageModelFamily.Flux3);
            Assert.Equal(other is null ? null : $"“{name}” is {other}. This image model needs the VAE of FLUX.2, which makes the finished picture. Choose that file on the Models screen.",
                ImageCompanions.FindProblem(flux, Choose(new(), flux, ("vae", vae), ("llm", AnyFile))));

            // It has a VAE inside, and this one would take its place.
            var whole = Shape(ImageModelFamily.StableDiffusionXl, hasEncoder: true, hasVae: true);
            Assert.Equal(other is null ? null : $"“{name}” is {other}. Choose a VAE on the Models screen, under Advanced, or take the file away there: the model draws without one.",
                ImageCompanions.FindProblem(whole, Choose(new(), whole, ("vae", vae))));

            // Made with a tiny one.
            var sdxs = Shape(ImageModelFamily.StableDiffusion1, hasEncoder: true) with { Contents = "sdxs" };
            Assert.Equal(other is null || other.Contains("tiny", StringComparison.Ordinal), ImageCompanions.FindProblem(sdxs, Choose(new(), sdxs, ("vae", vae))) is null);
        }
    }

    [Fact]
    public void Vae_ThatCannotBeRead_IsNotCalledWrong()
    {
        using var files = new TestModelFiles();
        var shape = Shape(ImageModelFamily.Flux3);
        foreach (var vae in new[] { AnyFile, files.Write("empty.pt", []), files.Write("broken.gguf", "GGUF\u0003"u8.ToArray()) })
        {
            Assert.Null(ImageCompanions.FindProblem(shape, Choose(new(), shape, ("vae", vae), ("llm", AnyFile))));
        }
    }

    [Fact]
    public void Tokenizer_IsNotTheSmallFileBesideIt()
    {
        using var files = new TestModelFiles();
        var shape = Shape(ImageModelFamily.Lens);
        var settings = Choose(new(), shape, ("llm", AnyFile), ("vae", AnyFile));
        Assert.Contains("the word list of the text encoder", ImageCompanions.FindProblem(shape, settings));
        Assert.Contains("“tokenizer_config.json” is not a list of words", ImageCompanions.FindProblem(shape, Choose(settings, shape, ("tokenizer", files.Write("tokenizer_config.json", "{}"u8.ToArray())))));
        Assert.Contains("is not a list of words", ImageCompanions.FindProblem(shape, Choose(settings, shape, ("tokenizer", files.Write("model.bin", new byte[300_000])))));
        Assert.Null(ImageCompanions.FindProblem(shape, Choose(settings, shape, ("tokenizer", WriteTokenizer(files)))));
    }

    /// <summary>What it can do then depends on a file that comes in two kinds.</summary>
    [Fact]
    public void LladaImage_ChangesPictures_WhenItsConnectorSees()
    {
        using var files = new TestModelFiles();
        var shape = Shape(ImageModelFamily.LladaImage);
        string Write(string name, string tensor) => files.WriteSafetensors(name, JsonSerializer.Serialize(new Dictionary<string, object> { [tensor] = new { dtype = "F16", shape = new[] { 8 }, data_offsets = new[] { 0, 16 } } }), 16);
        var settings = Choose(new(), shape, ("llm", AnyFile), ("vae", AnyFile), ("tokenizer", WriteTokenizer(files)));
        Assert.Contains("its connector file", ImageCompanions.FindProblem(shape, settings));

        var blind = Choose(settings, shape, ("connectors", Write("llada-image-connectors.safetensors", "queryformer.x")));
        Assert.Equal((false, null), (ImageCompanions.Edits(null, shape, blind), ImageCompanions.FindProblem(shape, blind)));
        Assert.Contains("cannot see pictures", ImageCompanions.FindProblem(shape, ImageCompanions.WithEdits(blind, true)));

        var seeing = Choose(settings, shape, ("connectors", Write("llada-image-connectors-edit.safetensors", "sigvq.x")));
        Assert.Equal((true, null), (ImageCompanions.Edits(null, shape, seeing), ImageCompanions.FindProblem(shape, seeing)));
    }

    [Theory]
    [InlineData(ImageModelFamily.MossImage, "armV5-moss-edit-lora.safetensors", 1, true)]
    [InlineData(ImageModelFamily.MossImage, "armV5-moss-edit-lora.safetensors", 0, false)]
    [InlineData(ImageModelFamily.MossImage, "ink.safetensors", 1, false)]
    [InlineData(ImageModelFamily.Krea2, "krea2_identity_edit_v1_1_r64.safetensors", 1, true)]
    [InlineData(ImageModelFamily.Lens, "some-edit.safetensors", 1, false)]
    public void AddOn_CanLetAModelChangePictures(ImageModelFamily family, string addOn, double strength, bool edits)
    {
        var settings = ImageAddOns.With(new(), [new ImageAddOn("C:/x/" + addOn) { Strength = strength }]);
        Assert.Equal(edits, ImageCompanions.Edits("model.gguf", Shape(family), settings));
        Assert.Equal(family != ImageModelFamily.Lens, ImageCompanions.CanEdit(Shape(family)));
        Assert.False(ImageCompanions.Edits("model.gguf", Shape(family), ImageCompanions.WithEdits(settings, false)));
    }

    /// <summary>MOSS-Image without one repeated the portrait instead of drawing the scene.</summary>
    [Theory]
    [InlineData(ImageModelFamily.MossImage, "moss_image_sft.safetensors", null, true)]
    [InlineData(ImageModelFamily.MossImage, "moss_image_sft.safetensors", 0.0, true)]
    [InlineData(ImageModelFamily.MossImage, "moss_image_sft.safetensors", 1.0, false)]
    [InlineData(ImageModelFamily.MossImage, "moss-image-edit-merged.safetensors", null, false)]
    [InlineData(ImageModelFamily.Flux2, "flux-2-klein-4b.gguf", null, false)]
    public void ToldToChangePictures_NeedsAnAddOnForIt(ImageModelFamily family, string file, double? strength, bool lacks)
    {
        var settings = strength is { } s ? ImageAddOns.With(new(), [new ImageAddOn("C:/x/any.safetensors") { Strength = s }]) : new ModelSettings();
        Assert.Equal(lacks, ImageCompanions.LacksAddOnForEditing(file, Shape(family), ImageCompanions.WithEdits(settings, true)));
        Assert.False(ImageCompanions.LacksAddOnForEditing(file, Shape(family), ImageCompanions.WithEdits(settings, false)));
    }

    [Fact]
    public void Names_SayWhichFileItHasToBe()
    {
        string NamesFor(ImageModelFamily family) => string.Join("; ", ImageCompanions.ListFor(Shape(family) with { EncoderWidth = 2048 }, new()).Select(c => c.Name));
        Assert.Equal("VAE of FLUX.2; Text encoder Qwen3-VL 2B", NamesFor(ImageModelFamily.SefiImage));
        Assert.Equal("Text encoder FLAN-T5 Large", NamesFor(ImageModelFamily.MiniT2I));
        Assert.Equal("VAE; Text encoder CLIP-L", NamesFor(ImageModelFamily.StableDiffusion1));
    }

    /// <summary>Large text encoders are shared in parts, and the engine finds the others beside the first.</summary>
    [Fact]
    public void SplitEncoder_HasToBeComplete()
    {
        using var files = new TestModelFiles();
        var json = JsonSerializer.Serialize(new Dictionary<string, object> { ["model.embed_tokens.weight"] = new { dtype = "I8", shape = new[] { 1, 2880 }, data_offsets = new[] { 0, 16 } } });
        var first = files.WriteSafetensors("model-00001-of-00002.safetensors", json, 16);
        var shape = Shape(ImageModelFamily.Lens) with { EncoderWidth = 2880 };
        string? Problem(string encoder) => ImageCompanions.FindProblem(shape, Choose(new(), shape, ("llm", encoder), ("vae", AnyFile), ("tokenizer", WriteTokenizer(files))));

        Assert.Contains("“model-00002-of-00002.safetensors” is missing beside it", Problem(first));
        var second = files.WriteSafetensors("model-00002-of-00002.safetensors", json.Replace("embed_tokens", "norm"), 16);
        Assert.Contains("“model.safetensors.index.json” is missing beside it", Problem(first));
        files.Write("model.safetensors.index.json", "{}"u8.ToArray());
        Assert.Null(Problem(first));
        Assert.Contains("Choose the first part", Problem(second));
    }

    private static ModelSettings Choose(ModelSettings settings, ImageModelShape shape, params (string Setting, string Path)[] files) =>
        files.Aggregate(settings, (s, f) => ImageCompanions.ListFor(shape, new()).SingleOrDefault(c => c.Setting == f.Setting) is { } file ? ImageCompanions.With(s, file, f.Path) : s);

    private static string WriteTokenizer(TestModelFiles files) => files.Write("tokenizer.json", [(byte)'{', .. new byte[300_000]]);

    /// <summary>Without it the engine would draw, but not see the portrait.</summary>
    [Fact]
    public void QwenImageEdit_AsksForTheVisionFile_QwenImageDoesNot()
    {
        using var files = new TestModelFiles();
        var encoder = files.WriteChatModel("words.gguf", "qwen2vl");
        var shape = Shape(ImageModelFamily.QwenImage);
        var settings = new ModelSettings { EngineSettings = new() { ["vae"] = JsonSerializer.SerializeToElement(AnyFile), ["llm"] = JsonSerializer.SerializeToElement(encoder) } };

        Assert.Null(ImageCompanions.FindProblem(shape, settings, "qwen-image-Q4_0.gguf"));
        var problem = ImageCompanions.FindProblem(shape, settings, "qwen-image-edit-2511-Q4_0.gguf");
        Assert.Contains("“mmproj”, from the page you got “words.gguf” from", problem);

        var vision = ImageCompanions.ListFor(shape, settings).Single(c => c.IsVision);
        Assert.Null(ImageCompanions.FindProblem(shape, ImageCompanions.With(settings, vision, AnyFile), "qwen-image-edit-2511-Q4_0.gguf"));
        Assert.Contains("It also needs a VAE and the text encoder Qwen2.5-VL 7B:", ImageCompanions.FindProblem(shape, new()));
    }

    [Fact]
    public void LanguageModel_ThatCannotBeRead_IsNotCalledWrong()
    {
        var llm = ImageCompanions.ListFor(Shape(ImageModelFamily.Flux2), new()).Single(c => !c.IsVae);
        Assert.Null(ImageCompanions.FindProblem(Shape(ImageModelFamily.Flux2, hasVae: true) with { EncoderWidth = 2560 }, ImageCompanions.With(new(), llm, AnyFile)));
    }

    [Fact]
    public void List_AlsoHasWhatWasChosenBefore()
    {
        var llm = ImageCompanions.ListFor(Shape(ImageModelFamily.Flux2), new()).Single(c => !c.IsVae);

        Assert.Equal(["vae", "clipL", "llm"], ImageCompanions.ListFor(Shape(ImageModelFamily.StableDiffusion1), ImageCompanions.With(new(), llm, AnyFile)).Select(c => c.Setting));
        Assert.Null(ImageCompanions.FindProblem(Shape(ImageModelFamily.StableDiffusion1, true, true), new()));
    }

    /// <summary>The Models screen sends the user to it by this name.</summary>
    [Fact]
    public async Task OptionalEngines_AreCalledWhatTheSettingsCallThem()
    {
        var names = (await StarterCatalog.LoadAsync(AppFolders.Starter, TestContext.Current.CancellationToken)).Parts.Select(p => p.Name).ToList();
        IBackendFactory[] optional = [new StableDiffusionBackend(), new VoiceBackend(), new HearingBackend(), new PiperBackend()];

        Assert.All(optional, b => Assert.Contains(b.PartName, names));
    }
}
