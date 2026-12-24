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
    public void Problem_NamesWhatIsMissing(ImageModelFamily family, bool hasEncoder, bool hasVae, string missing) =>
        Assert.Contains($"It also needs {missing}:", ImageCompanions.FindProblem(Shape(family, hasEncoder, hasVae), new()));

    /// <summary>These are asked for openly on the Models screen; the others are under Advanced.</summary>
    [Theory]
    [InlineData(ImageModelFamily.Flux3, false, false, "flux3.gguf", "vae llm", "")]
    [InlineData(ImageModelFamily.Flux, false, true, "flux1.gguf", "clipL t5xxl", "vae")]
    [InlineData(ImageModelFamily.StableDiffusionXl, true, true, "sdxl.safetensors", "", "vae clipL clipG")]
    [InlineData(ImageModelFamily.QwenImage, false, false, "qwen-image.gguf", "vae llm", "llmVision")]
    [InlineData(ImageModelFamily.QwenImage, false, false, "qwen-image-edit.gguf", "vae llm llmVision", "")]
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
            _ => ("noise_refiner.0.attention.qkv.weight", "cap_embedder.0.weight"),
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
