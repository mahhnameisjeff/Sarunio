using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Sarunio.Backends.StableDiffusion;
using Sarunio.Core.Images;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;

namespace Sarunio.Core.Tests;

[Collection(RealModels.Name)]
public sealed class FaceKeepingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly RgbPicture Portrait = new(2, 2, [255, 0, 0, 0, 255, 0, 0, 0, 255, 9, 9, 9]);

    [Fact]
    public void Png_WrittenByTheApp_ReadsBack()
    {
        var pixels = Enumerable.Range(0, 5 * 3 * 3).Select(i => (byte)(i * 17)).ToArray();
        var picture = RgbPicture.FromPng(PngEncoder.Encode(pixels, 5, 3));
        Assert.Equal((5, 3), (picture.Width, picture.Height));
        Assert.Equal(pixels, picture.Pixels);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Png_EveryRowFilter_ReadsBack(byte filter)
    {
        var rgb = Enumerable.Range(0, 4 * 3 * 3).Select(i => (byte)((i * 37) + 5)).ToArray();
        var picture = RgbPicture.FromPng(Build(4, 3, 8, 2, rgb, filter));
        Assert.Equal(rgb, picture.Pixels);
    }

    [Fact]
    public void Png_OtherColourTypes_BecomeRgb()
    {
        // Grey, grey with alpha, colour with alpha, 16 bits and a palette.
        Assert.Equal([7, 7, 7, 200, 200, 200], RgbPicture.FromPng(Build(2, 1, 8, 0, [7, 200], 0)).Pixels);
        Assert.Equal([7, 7, 7, 200, 200, 200], RgbPicture.FromPng(Build(2, 1, 8, 4, [7, 0, 200, 255], 4)).Pixels);
        Assert.Equal([1, 2, 3, 4, 5, 6], RgbPicture.FromPng(Build(2, 1, 8, 6, [1, 2, 3, 0, 4, 5, 6, 9], 3)).Pixels);
        Assert.Equal([1, 2, 3], RgbPicture.FromPng(Build(1, 1, 16, 2, [1, 99, 2, 99, 3, 99], 1)).Pixels);
        Assert.Equal([40, 50, 60, 10, 20, 30], RgbPicture.FromPng(Build(2, 1, 8, 3, [1, 0], 0, palette: [10, 20, 30, 40, 50, 60])).Pixels);
    }

    [Fact]
    public void Png_ItCannotRead_SaysSo()
    {
        Assert.Throws<InvalidDataException>(() => RgbPicture.FromPng("GIF89a"u8));
        Assert.Contains("Interlaced", Assert.Throws<InvalidDataException>(() => RgbPicture.FromPng(Build(1, 1, 8, 2, [1, 2, 3], 0, interlaced: true))).Message);
        Assert.Throws<InvalidDataException>(() => RgbPicture.FromPng(Build(1, 1, 8, 2, [1, 2, 3], 7)));
        Assert.Throws<InvalidDataException>(() => RgbPicture.FromPng(Build(2, 1, 8, 3, [5, 0], 0, palette: [1, 2, 3])));
        var cut = Build(4, 4, 8, 2, new byte[48], 0);
        Assert.ThrowsAny<Exception>(() => RgbPicture.FromPng(cut.AsSpan(0, cut.Length - 30)));
    }

    [Fact]
    public void Cover_FillsTheSize_AndKeepsTheMiddle()
    {
        // Four columns: black, red, green, black. A square keeps the two in the middle.
        var wide = new RgbPicture(4, 2, [0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 0, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 0]);
        var square = wide.Cover(2, 2);
        Assert.Equal([255, 0, 0, 0, 255, 0, 255, 0, 0, 0, 255, 0], square.Pixels);
        Assert.Same(wide, wide.Cover(4, 2));

        var larger = Portrait.Cover(8, 6);
        Assert.Equal((8, 6, 8 * 6 * 3), (larger.Width, larger.Height, larger.Pixels.Length));
    }

    [Fact]
    public void Apply_UsesTheBestWay_OnlyWhenThereIsAPortraitAndTheUserWantsIt()
    {
        var request = new ImageRequest("wide shot, woman in her thirties, pier");
        Assert.Equal(FaceWay.None, FaceKeeping.Apply(request, [FaceWay.StartImage], null, keepsFace: true, isCloseUp: true).Request.FaceWay);
        var off = FaceKeeping.Apply(request with { Face = Portrait }, [FaceWay.StartImage], Portrait, keepsFace: false, isCloseUp: true);
        Assert.Equal((FaceWay.None, null, null), (off.Request.FaceWay, off.Request.Face, off.Note));

        var cannot = FaceKeeping.Apply(request, [], Portrait, keepsFace: true, isCloseUp: true);
        Assert.Equal(FaceWay.None, cannot.Request.FaceWay);
        Assert.Contains("cannot", cannot.Note);

        var start = FaceKeeping.Apply(request, [FaceWay.StartImage], Portrait, keepsFace: true, isCloseUp: true).Request;
        Assert.Equal((FaceWay.StartImage, Portrait, request.Prompt), (start.FaceWay, start.Face, start.Prompt));

        var editing = FaceKeeping.Apply(request, [FaceWay.Editing, FaceWay.StartImage], Portrait, keepsFace: true, isCloseUp: false).Request;
        Assert.Equal(FaceWay.Editing, editing.FaceWay);
        Assert.StartsWith("the same person as in the reference picture, ", editing.Prompt);
    }

    /// <summary>It gave the portrait again: no full body, no new place, none of the things the user asked for.</summary>
    [Fact]
    public void StartingFromThePortrait_IsOnlyForCloseUps()
    {
        var request = new ImageRequest("wide shot, full body, a red umbrella, woman in her thirties, snowy forest");
        var (scene, note) = FaceKeeping.Apply(request, [FaceWay.StartImage], Portrait, keepsFace: true, isCloseUp: false);
        Assert.Equal(request, scene);
        Assert.Contains("only in close-ups", note);
        Assert.Null(FaceKeeping.Apply(request, [FaceWay.StartImage], Portrait, keepsFace: false, isCloseUp: false).Note);
    }

    [Fact]
    public void LoadPortrait_MissingOrBroken_DrawsAsBefore()
    {
        Assert.Null(FaceKeeping.LoadPortrait(null));
        Assert.Null(FaceKeeping.LoadPortrait(Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.png")));
        var broken = Path.GetTempFileName();
        try
        {
            File.WriteAllText(broken, "not a picture");
            Assert.Null(FaceKeeping.LoadPortrait(broken));
            File.WriteAllBytes(broken, PngEncoder.Encode(Portrait.Pixels, 2, 2));
            Assert.Equal(Portrait.Pixels, FaceKeeping.LoadPortrait(broken)!.Pixels);
        }
        finally
        {
            File.Delete(broken);
        }
    }

    [Fact]
    public void Ways_DependOnTheModel()
    {
        Assert.Equal([FaceWay.StartImage, FaceWay.Editing], StableDiffusionEngine.FindFaceWays(ImageModelFamily.Flux2, edits: true));
        Assert.Equal([FaceWay.StartImage], StableDiffusionEngine.FindFaceWays(ImageModelFamily.StableDiffusionXl, edits: false));
        Assert.Empty(StableDiffusionEngine.FindFaceWays(ImageModelFamily.Other, edits: true));
        Assert.Equal(FaceWay.Editing, FaceKeeping.Best([FaceWay.StartImage, FaceWay.Editing]));
        Assert.Equal(FaceWay.None, FaceKeeping.Best([]));
    }

    [Theory]
    [InlineData("flux-2-klein-4b-Q4_0.gguf", ImageModelFamily.Flux2, true)]
    [InlineData("flux3-image-klein-Q8_0.gguf", ImageModelFamily.Flux3, true)]
    [InlineData("flux1-dev.gguf", ImageModelFamily.Flux, false)]
    [InlineData("flux1-Kontext-dev.gguf", ImageModelFamily.Flux, true)]
    [InlineData("qwen-image-Q4_0.gguf", ImageModelFamily.QwenImage, false)]
    [InlineData("Qwen-Image-Edit-2511-Q4_0.gguf", ImageModelFamily.QwenImage, true)]
    [InlineData("mage_flow_edit_turbo_int8_convrot.safetensors", ImageModelFamily.MageFlow, true)]
    [InlineData("mage_flow_turbo_int8_convrot.safetensors", ImageModelFamily.MageFlow, false)]
    [InlineData("minimax_h3_image_pruned-Q4_K_M.gguf", ImageModelFamily.MiniMaxH3Image, true)]
    [InlineData("moss_image_sft_int8_convrot.safetensors", ImageModelFamily.MossImage, false)]
    [InlineData("edit.safetensors", ImageModelFamily.StableDiffusionXl, false)]
    public void Editing_IsKnownFromTheFamily_OrTheName(string file, ImageModelFamily family, bool expected)
    {
        Assert.Equal(expected, ImageCompanions.Edits(file, new(family, true, true), new()));

        // For a file with another name.
        var told = new ModelSettings { EngineSettings = new() { ["edits"] = JsonSerializer.SerializeToElement(true) } };
        Assert.Equal(family != ImageModelFamily.StableDiffusionXl, ImageCompanions.Edits("model.gguf", new(family, true, true), told));
    }

    [Fact]
    public void Flux2_IsToldApartFromFlux1()
    {
        string[] klein = ["double_blocks.0.img_attn.qkv.weight", "double_stream_modulation_img.lin.weight", "single_blocks.0.linear1.weight"];
        Assert.Equal(ImageModelFamily.Flux2, ImageModelReader.Describe(klein)!.Family);
        Assert.Equal(ImageModelFamily.Flux, ImageModelReader.Describe(["double_blocks.0.img_attn.qkv.weight"])!.Family);
    }

    [Fact]
    public void Flux3AndQwenImage_AreRecognised_AndMageFlowIsNotTakenForQwen()
    {
        string[] flux3 = ["emb_in.image.weight", "content_mode_blocks.image.0.q_proj.weight", "txt_in.weight"];
        var shape = ImageModelReader.Describe(flux3, name => name == "txt_in.weight" ? 20480 : null)!;
        Assert.Equal((ImageModelFamily.Flux3, 2560L), (shape.Family, shape.EncoderWidth));
        Assert.Equal(ImageModelFamily.Flux3, ImageModelReader.Describe([.. flux3.Select(n => $"model.diffusion_model.{n}")])!.Family);

        string[] qwen = ["transformer_blocks.0.img_mod.1.weight", "img_in.weight", "txt_in.weight"];
        ImageModelShape Describe(long pictureWidth) => ImageModelReader.Describe(qwen, name => name == "img_in.weight" ? pictureWidth : 3584)!;
        Assert.Equal((ImageModelFamily.QwenImage, 3584L), (Describe(64).Family, Describe(64).EncoderWidth));
        Assert.Equal(ImageModelFamily.MageFlow, Describe(128).Family);
        Assert.Equal(ImageModelFamily.Other, Describe(256).Family);
    }

    [Fact]
    public void Memory_IsWhatTheLargerOfReadingAndDrawingTakes_AndTheVae()
    {
        var vae = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(vae, new byte[1000]);
            var settings = new ModelSettings
            {
                EngineSettings = new Dictionary<string, JsonElement>
                {
                    ["vae"] = JsonSerializer.SerializeToElement(vae),
                    ["llm"] = JsonSerializer.SerializeToElement(vae),
                    ["clipL"] = JsonSerializer.SerializeToElement(Path.Combine(Path.GetTempPath(), "missing.safetensors")),
                },
            };
            Assert.Equal(6000, FitEstimator.ImageBytes(5000, settings));
            Assert.Equal(2000, FitEstimator.ImageBytes(500, settings));
            Assert.Equal(500, FitEstimator.ImageBytes(500, new ModelSettings()));
        }
        finally
        {
            File.Delete(vae);
        }
    }

    [Fact]
    [Trait("Category", "Gpu")]
    public Task RealModel_StartsFromThePortrait() => DrawAsync(ImageModelFamily.StableDiffusionXl, FaceWay.StartImage);

    [Theory]
    [InlineData(ImageModelFamily.Flux2, FaceWay.Editing)]
    [InlineData(ImageModelFamily.Flux2, FaceWay.StartImage)]
    [InlineData(ImageModelFamily.Flux3, FaceWay.Editing)]
    [InlineData(ImageModelFamily.Flux3, FaceWay.StartImage)]
    [Trait("Category", "Gpu")]
    public Task RealModel_KeepsThePerson(ImageModelFamily family, FaceWay way) => DrawAsync(family, way);

    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModel_StopsAtOnce_SurvivesItsEnd_AndDrawsAgain()
    {
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, BackendRegistry.Discover(AppContext.BaseDirectory), Ct);
        var entry = library.Entries.FirstOrDefault(e => e.Role == ModelRole.Image && File.Exists(e.Source.Path) && ModelFileInspector.InspectAsync(e.Source.Path!, Ct).Result.Image?.Family == ImageModelFamily.Flux2);
        Assert.SkipWhen(entry is null || StableDiffusionEngine.FindLibrary() is null, "The library needs a FLUX.2 model, and the app its engine for pictures.");
        await using var engine = new StableDiffusionEngine(new HashSet<string>());
        await engine.LoadAsync(new(entry!.Source.Path!, (await ModelFileInspector.InspectAsync(entry.Source.Path!, Ct)).Image!, entry.Settings, UseGpuMemory: true), Ct);
        var request = new ImageRequest("a red fox in the snow") { Seed = 1, Settings = new() { Size = 512, Steps = 4 }, Shape = PictureShape.Square };

        // Cancelled in the middle.
        using var cancel = new CancellationTokenSource();
        var stopped = 0L;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.GeneratePngAsync(request, new Reporter(done =>
        {
            stopped = Stopwatch.GetTimestamp();
            cancel.Cancel();
        }), cancel.Token));
        Assert.InRange(Stopwatch.GetElapsedTime(stopped).TotalSeconds, 0, 2);

        // The engine ends by itself, as it does on some problems.
        var failure = await Assert.ThrowsAsync<EngineException>(() => engine.GeneratePngAsync(request, new Reporter(_ =>
        {
            using var program = Process.GetProcessById(engine.ProcessId!.Value);
            program.Kill();
        }), Ct));
        Assert.StartsWith("The picture could not be drawn.", failure.Message);

        // Both times the next picture comes as if nothing had happened, and what it needed is free again.
        var reported = new List<double>();
        var picture = RgbPicture.FromPng(await engine.GeneratePngAsync(request, new Reporter(reported.Add), Ct));
        Assert.Equal((512, 512), (picture.Width, picture.Height));
        Assert.Equal(reported.Order(), reported);
        Assert.Equal(1, reported[^1]);
    }

    /// <summary>Calls back at once, unlike <see cref="Progress{T}"/>.</summary>
    private sealed class Reporter(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    /// <summary>Draws the same seed with and without a portrait: the portrait has to change the picture.</summary>
    private static async Task DrawAsync(ImageModelFamily family, FaceWay way)
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        var entry = library.Entries.FirstOrDefault(e => e.Role == ModelRole.Image && File.Exists(e.Source.Path)
            && ModelFileInspector.InspectAsync(e.Source.Path!, Ct).Result.Image?.Family == family);
        var portraitPath = Directory.Exists(Path.Combine(AppFolders.Data, "characters"))
            ? Directory.EnumerateFiles(Path.Combine(AppFolders.Data, "characters"), "portrait.png", SearchOption.AllDirectories).FirstOrDefault()
            : null;
        Assert.SkipWhen(entry is null || portraitPath is null, $"The library needs a {family} model and a character with a portrait.");

        await using var models = new ModelManager(backends);
        var engine = (await models.LoadImageAsync(entry!, Ct)).Engine;
        Assert.Contains(way, engine.FaceWays);
        var request = new ImageRequest("medium shot, a woman walking on a pier at dawn, digital painting")
        {
            Seed = 3, Settings = new() { Size = 512, Steps = 4 }, Shape = PictureShape.Square,
        };
        var (kept, note) = FaceKeeping.Apply(request, [way], FaceKeeping.LoadPortrait(portraitPath), keepsFace: true, isCloseUp: true);
        Assert.Null(note);
        var withFace = RgbPicture.FromPng(await engine.GeneratePngAsync(kept, null, Ct));
        var withoutFace = RgbPicture.FromPng(await engine.GeneratePngAsync(request, null, Ct));
        Assert.Equal((512, 512), (withFace.Width, withFace.Height));
        Assert.True(withFace.Pixels.Distinct().Count() > 50, "The picture is empty.");
        var difference = withFace.Pixels.Zip(withoutFace.Pixels).Average(p => Math.Abs(p.First - p.Second));
        Assert.True(difference > 10, $"The portrait changed almost nothing ({difference:F1}).");
    }

    /// <summary>A PNG with one data chunk, every row with the same filter.</summary>
    private static byte[] Build(int width, int height, byte depth, byte type, byte[] samples, byte filter, byte[]? palette = null, bool interlaced = false)
    {
        var stride = samples.Length / height;
        var bytesPerPixel = Math.Max(1, stride / width);
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (var y = 0; y < height; y++)
            {
                zlib.WriteByte(filter);
                for (var x = 0; x < stride; x++)
                {
                    int At(int dx, int dy) => x - dx >= 0 && y - dy >= 0 ? samples[((y - dy) * stride) + x - dx] : 0;
                    var (a, b, c) = (At(bytesPerPixel, 0), At(0, 1), At(bytesPerPixel, 1));
                    var p = a + b - c;
                    var paeth = Math.Abs(p - a) <= Math.Abs(p - b) && Math.Abs(p - a) <= Math.Abs(p - c) ? a : Math.Abs(p - b) <= Math.Abs(p - c) ? b : c;
                    var predicted = filter switch { 1 => a, 2 => b, 3 => (a + b) / 2, 4 => paeth, _ => 0 };
                    zlib.WriteByte((byte)(samples[(y * stride) + x] - predicted));
                }
            }
        }

        var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        (header[8], header[9], header[12]) = (depth, type, (byte)(interlaced ? 1 : 0));
        Chunk(png, "IHDR", header);
        if (palette is not null)
        {
            Chunk(png, "PLTE", palette);
        }

        Chunk(png, "IDAT", packed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    /// <summary>The reader does not check CRCs, so they are left zero.</summary>
    private static void Chunk(Stream png, string kind, byte[] data)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        png.Write(length);
        png.Write(Encoding.ASCII.GetBytes(kind));
        png.Write(data);
        png.Write(new byte[4]);
    }
}
