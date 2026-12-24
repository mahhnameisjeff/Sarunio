using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using Sarunio.Backends.StableDiffusion;
using Sarunio.Core.Characters;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;
using Sarunio.Drawing;

namespace Sarunio.Core.Tests;

[Collection(RealModels.Name)]
public sealed class PortraitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ImageModelOptions Options(bool hasEncoder, bool hasVae, params (string Name, string Path)[] files) => new(
        "model.gguf", new ImageModelShape(ImageModelFamily.Flux, hasEncoder, hasVae),
        new ModelSettings { EngineSettings = files.ToDictionary(f => f.Name, f => JsonSerializer.SerializeToElement(f.Path)) }, UseGpuMemory: true);

    [Fact]
    public void Png_HoldsExactlyThePixels()
    {
        byte[] rgb = [.. Enumerable.Range(0, 5 * 4 * 3).Select(i => (byte)(i * 37))];
        var png = PngEncoder.Encode(rgb, 5, 4);

        Assert.Equal((5, 4), ReadSize(png));
        Assert.Equal(rgb, Decode(png, 5, 4));
        Assert.Throws<ArgumentException>(() => PngEncoder.Encode(rgb, 4, 4));

        // The check sum every PNG ends with.
        Assert.Equal([0, 0, 0, 0, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xAE, 0x42, 0x60, 0x82], png[^12..]);
    }

    [Fact]
    public void ModelInOneFile_NeedsNothingElse_AndPartsNeedTheirCompanions()
    {
        var whole = StableDiffusionEngine.CreateParameters(Options(true, true));
        Assert.Equal("model.gguf", whole["model_path"]);
        Assert.DoesNotContain("diffusion_model_path", whole.Keys);
        Assert.Contains("only a part", Assert.Throws<EngineException>(() => StableDiffusionEngine.CreateParameters(Options(false, false))).Message);
        Assert.Contains("is missing", Assert.Throws<EngineException>(() => StableDiffusionEngine.CreateParameters(Options(false, false, ("vae", "gone.gguf")))).Message);

        var file = typeof(PortraitTests).Assembly.Location;
        var parameters = StableDiffusionEngine.CreateParameters(Options(false, false, ("vae", file), ("t5xxl", file), ("clipL", file)));
        Assert.Equal(["model.gguf", file, file, file], new[] { "diffusion_model_path", "vae_path", "t5xxl_path", "clip_l_path" }.Select(name => parameters[name]));
        Assert.DoesNotContain("model_path", parameters.Keys);

        // The engine manages the graphics memory by itself; from RAM is for when the app knows better.
        Assert.DoesNotContain("params_backend", parameters.Keys);
        Assert.Equal("cpu", StableDiffusionEngine.CreateParameters(Options(true, true) with { UseGpuMemory = false })["params_backend"]);
    }

    /// <summary>Their numbers get too large for some graphics cards, which then draw noise or nothing.</summary>
    [Fact]
    public void MageFlowAndLens_AreDrawnWithSmallerNumbers()
    {
        using var files = new TestModelFiles();
        var file = files.Write("part.bin", []);
        var words = files.Write("tokenizer.json", [(byte)'{', .. new byte[300_000]]);
        Dictionary<string, object> For(string model, ImageModelFamily family) => StableDiffusionEngine.CreateParameters(new(model, new(family, false, false),
            new ModelSettings { EngineSettings = new[] { "vae", "llm", "tokenizer" }.ToDictionary(n => n, n => JsonSerializer.SerializeToElement(n == "tokenizer" ? words : file)) }, UseGpuMemory: true));

        Assert.All(new[] { ("mage_flow_int8", ImageModelFamily.MageFlow), ("mage_flow_turbo", ImageModelFamily.MageFlow), ("lens_bf16", ImageModelFamily.Lens), ("lens_turbo_bf16", ImageModelFamily.Lens) }, model =>
        {
            var parameters = For(model.Item1 + ".safetensors", model.Item2);
            Assert.Equal(("diffusion=flash", 0.0078125), (parameters["attn_type"], parameters["attn_scale"]));
        });
        Assert.DoesNotContain("attn_type", For("z_image.gguf", ImageModelFamily.ZImage).Keys);
    }

    /// <summary>The engine reads a split model by its list of parts, and SenseNova by its folder, where its words are too.</summary>
    [Fact]
    public void SplitModels_AreGivenToTheEngineTheWayItReadsThem()
    {
        using var files = new TestModelFiles();
        var first = files.Write("model-00001-of-00002.safetensors", []);
        var index = files.Write("model.safetensors.index.json", []);
        var folder = Path.GetDirectoryName(first)!;
        Assert.Equal(index, StableDiffusionEngine.CreateParameters(Options(true, true) with { ModelPath = first })["model_path"]);
        Assert.Equal(folder, StableDiffusionEngine.CreateParameters(new(first, new(ImageModelFamily.SenseNovaU1, true, false), new(), UseGpuMemory: true))["model_path"]);

        Assert.Contains(Path.Combine(folder, "vocab.json"), new StableDiffusionBackend().FindCompanions(first));
        Assert.Empty(new StableDiffusionBackend().FindCompanions(files.Write("whole.safetensors", [])));
    }

    [Theory]
    [InlineData("qwen-image-edit-2511-Q4_0.gguf", true)]
    [InlineData("Qwen_Image_Edit-Q4_0.gguf", false)]
    public void QwenImageEdit2511_GetsTheSwitchItsFileMayLack(string file, bool expected)
    {
        var options = Options(true, true) with { ModelPath = file, Shape = new(ImageModelFamily.QwenImage, true, true) };
        Assert.Equal(expected, StableDiffusionEngine.CreateParameters(options).ContainsKey("model_args"));
    }

    [Fact]
    public void Request_UsesTheFamilysDefaults_UnlessTheUserChose()
    {
        var automatic = StableDiffusionEngine.CreateRequest(new ImageRequest("x") { NegativePrompt = "y" }, Usual(ImageModelFamily.StableDiffusionXl));
        Assert.Equal([768L, 768L, 20L, 5.0, "euler_a", "y"], Pick(automatic, "width", "height", "sample.steps", "sample.guidance.txt_cfg", "sample.method", "negative_prompt"));

        var chosen = StableDiffusionEngine.CreateRequest(
            new ImageRequest("x") { Seed = 5, Settings = new() { Steps = 6, Guidance = 2, Size = 700 } }, Usual(ImageModelFamily.StableDiffusion1));
        Assert.Equal([640L, 6L, 5L, 2.0], Pick(chosen, "width", "sample.steps", "seed", "sample.guidance.txt_cfg"));

        Assert.Equal([4L, 1.0], Pick(StableDiffusionEngine.CreateRequest(new ImageRequest("x"), Usual(ImageModelFamily.Flux2)), "sample.steps", "sample.guidance.txt_cfg"));
        Assert.Equal([8L, 1.0], Pick(StableDiffusionEngine.CreateRequest(new ImageRequest("x"), Usual(ImageModelFamily.Flux3)), "sample.steps", "sample.guidance.txt_cfg"));
        Assert.Equal([20L, 2.5, 3.0], Pick(StableDiffusionEngine.CreateRequest(new ImageRequest("x"), Usual(ImageModelFamily.QwenImage)), "sample.steps", "sample.guidance.txt_cfg", "sample.flow_shift"));
    }

    [Fact]
    public void Portrait_IsCutToThePicture_ToStartFromIt_AndGivenWhole_ToKeepThePerson()
    {
        var request = new ImageRequest("x") { Face = new RgbPicture(4, 2, new byte[24]), Shape = PictureShape.Wide };

        var start = StableDiffusionEngine.CreateRequest(request with { FaceWay = FaceWay.StartImage }, Usual(ImageModelFamily.StableDiffusionXl));
        Assert.Equal((832, 640), Assert.IsType<Picture>(start["init_image"]) is var i ? (i.Width, i.Height) : default);
        Assert.Equal(FaceKeeping.StartImageStrength, start["strength"]);

        var editing = StableDiffusionEngine.CreateRequest(request with { FaceWay = FaceWay.Editing }, Usual(ImageModelFamily.Flux3));
        Assert.Equal((4, 2), Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<Picture>>(editing["ref_images"])) is var r ? (r.Width, r.Height) : default);
        Assert.DoesNotContain("init_image", editing.Keys);

        // Looking at the portrait as well takes the memory that the larger size would.
        var best = request with { FaceWay = FaceWay.Editing, Quality = ImageQuality.Best };
        Assert.Equal([1.25, 8L, 4L], Pick(StableDiffusionEngine.CreateRequest(best, Usual(ImageModelFamily.Flux3)), "hires.scale", "sample.steps", "hires.steps"));
        Assert.Equal(1.5, StableDiffusionEngine.CreateRequest(best with { FaceWay = FaceWay.None, Face = null }, Usual(ImageModelFamily.Flux3))["hires.scale"]);
    }

    [Theory]
    [InlineData(512, ImageQuality.Balanced, false)]
    [InlineData(512, ImageQuality.Best, true)]
    [InlineData(768, ImageQuality.Balanced, true)]
    public void LargePictures_AreFinishedInTiles(int size, ImageQuality quality, bool expected) =>
        Assert.Equal(expected, StableDiffusionEngine.CreateRequest(new ImageRequest("x") { Quality = quality, Settings = new() { Size = size } }, Usual(ImageModelFamily.Flux2)).ContainsKey("vae_tiling.enabled"));

    private static ImageVersion Usual(ImageModelFamily family) => ImageVersions.Recognize(new(family, true, true), null);

    private static IEnumerable<object> Pick(Dictionary<string, object> options, params string[] names) => names.Select(name => options[name]);

    [Fact]
    public void Quality_ChangesStepsAndDrawsAgainLarger_ButLeavesFewStepModelsAlone()
    {
        var fast = StableDiffusionEngine.CreateRequest(new ImageRequest("x") { Quality = ImageQuality.Fast }, Usual(ImageModelFamily.StableDiffusionXl));
        var best = StableDiffusionEngine.CreateRequest(new ImageRequest("x") { Quality = ImageQuality.Best }, Usual(ImageModelFamily.StableDiffusionXl));
        Assert.Equal(12L, fast["sample.steps"]);
        Assert.DoesNotContain("hires.enabled", fast.Keys);
        Assert.Equal([25L, true, 1.5, 12L], Pick(best, "sample.steps", "hires.enabled", "hires.scale", "hires.steps"));

        var turbo = StableDiffusionEngine.CreateRequest(new ImageRequest("x") { Quality = ImageQuality.Fast, Settings = new() { Steps = 4 } }, Usual(ImageModelFamily.StableDiffusionXl));
        Assert.Equal(4L, turbo["sample.steps"]);
    }

    [Fact]
    public void Shape_KeepsAboutTheSamePixels_InMultiplesOf64_AndTheSamplerIsUsed()
    {
        var wide = StableDiffusionEngine.CreateRequest(new ImageRequest("x") { Shape = PictureShape.Wide, Settings = new() { Sampler = "dpm++2m", Schedule = "karras" } }, Usual(ImageModelFamily.StableDiffusionXl));
        var tall = StableDiffusionEngine.CreateRequest(new ImageRequest("x") { Shape = PictureShape.Tall, Settings = new() { Sampler = "nonsense", Schedule = "nonsense" } }, Usual(ImageModelFamily.StableDiffusionXl));

        Assert.Equal([832L, 640L, "dpm++2m", "karras"], Pick(wide, "width", "height", "sample.method", "sample.scheduler"));
        Assert.Equal([640L, 832L, "euler_a"], Pick(tall, "width", "height", "sample.method"));
        Assert.False(tall.ContainsKey("sample.scheduler"));
    }

    [Fact]
    public void Settings_GiveScenesTheirShape_AndBestOnlyWithEnoughMemory()
    {
        var settings = new AppSettings { ImageQuality = ImageQuality.Best, SceneShape = PictureShape.Tall };
        Assert.Equal((PictureShape.Tall, ImageQuality.Best), (settings.ToImageRequest("x", "y", null, isScene: true) is var r ? (r.Shape, r.Quality) : default));
        Assert.Equal(PictureShape.Square, settings.ToImageRequest("x", "y", null, isScene: false).Shape);

        HardwareInfo Card(ulong gb) => new("CPU", 8, 32UL << 30, 16UL << 30, [new GpuInfo("Card", 1, new Version(1, 3), null, gb << 30, gb << 30)]);
        Assert.False(ImageQualities.CanDrawBest(Card(8)));
        Assert.True(ImageQualities.CanDrawBest(new("CPU", 8, 32UL << 30, 16UL << 30, [new GpuInfo("Card", 1, new Version(1, 3), null, 12272UL << 20, 0)])));
        Assert.True(ImageQualities.CanDrawBest(Card(16)));
    }

    /// <summary>What the app leaves out by itself always stays, whatever the user writes for the model.</summary>
    [Fact]
    public void WordsOfAModel_AreAddedToThoseOfTheApp()
    {
        var settings = new AppSettings();
        var model = new ImageSettings { Words = " masterpiece, best quality, ", Unwanted = "blurry" };
        var request = settings.ToImageRequest("a smith", "nudity", model, isScene: true);
        Assert.Equal(("masterpiece, best quality, a smith", "nudity, blurry"), (request.Prompt, request.NegativePrompt));

        var plain = settings.ToImageRequest("a smith", "nudity", null, isScene: true);
        Assert.Equal(("a smith", "nudity"), (plain.Prompt, plain.NegativePrompt));

        // The Cli asks for one thing, and the model keeps the rest.
        Assert.Equal(model with { Steps = 9 }, new ImageSettings { Steps = 9 }.Or(model));
        Assert.Equal(3, new ImageSettings { Steps = 3 }.Or(new() { Steps = 9 }).Steps);
    }

    [Fact]
    public async Task Prompt_IsPutTogetherFromWhatTheModelDescribes()
    {
        var engine = new FakeWriter("""{"person":"old smith.","face":" grey beard","clothes":"","background":"forge,","style":"painting"}""");
        var smith = new Character { Id = "s", Name = "Bram", Persona = "{{char}} forges swords for {{user}}." };
        Assert.Equal("portrait, head and shoulders, old smith, grey beard, forge, painting", await PortraitPrompter.WriteAsync(engine, new SamplerSettings(), smith, Ct));
        Assert.Contains("Bram forges swords for someone.", engine.Asked);

        engine.Answer = """{"person":"old sm""";
        Assert.Contains("did not finish", (await Assert.ThrowsAsync<EngineException>(() => PortraitPrompter.WriteAsync(engine, new SamplerSettings(), smith, Ct))).Message);
    }

    /// <summary>Whisper and the image engine each bring their own copy of ggml into this process.</summary>
    [Fact]
    [Trait("Category", "Gpu")]
    public async Task RealModels_DrawAPicture_AndSpeechRecognitionStillWorks()
    {
        var backends = BackendRegistry.Discover(AppContext.BaseDirectory);
        var library = await ModelLibrary.LoadAsync(AppFolders.Data, backends, Ct);
        var image = library.Entries.FirstOrDefault(e => e.Role == ModelRole.Image && File.Exists(e.Source.Path));
        var stt = library.Entries.Where(e => e.Role == ModelRole.Stt && File.Exists(e.Source.Path)).MinBy(e => new FileInfo(e.Source.Path!).Length);
        Assert.SkipWhen(image is null || stt is null, "The library needs an image and a whisper model.");
        await using var models = new ModelManager(backends);
        async Task ListenAsync() => await (await models.LoadSpeechToTextAsync(stt, Ct)).Engine.TranscribeAsync(new float[SpeechFormat.SampleRate], "en", Ct);
        await ListenAsync();

        var engine = (await models.LoadImageAsync(image, Ct)).Engine;
        var reached = new List<double>();
        var request = new ImageRequest("a lighthouse") { Seed = 1, Settings = new() { Size = 512, Steps = 4, Guidance = 2 } };
        var png = await engine.GeneratePngAsync(request, new Recorder(reached), Ct);
        Assert.Equal((512, 512), ReadSize(png));
        Assert.True(Decode(png, 512, 512).Distinct().Count() > 50, "The picture is empty.");
        Assert.Equal(1, reached[^1], 3);
        Assert.Equal(reached.Order(), reached);

        // Cancelling lets go at once, and the next model waits until the engine is really done.
        using var cancel = new CancellationTokenSource();
        var abandoned = engine.GeneratePngAsync(request with { Settings = request.Settings with { Steps = 10 } }, null, cancel.Token);
        await Task.Delay(500, Ct);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned.WaitAsync(TimeSpan.FromSeconds(1), Ct));
        await ListenAsync();

        // Both may stay when they fit. Otherwise the image model gives way, and never speech recognition.
        var listening = await models.LoadSpeechToTextAsync(stt, Ct);
        Assert.True(listening.UsesGpu || !models.IsLoaded(image), "Speech recognition was left to the processor beside an image model.");
    }

    private static (int Width, int Height) ReadSize(byte[] png) =>
        (BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));

    /// <summary>Reads what <see cref="PngEncoder"/> writes: one data chunk, every row with filter 1.</summary>
    private static byte[] Decode(byte[] png, int width, int height)
    {
        var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33));
        using var data = new ZLibStream(new MemoryStream(png, 41, length), CompressionMode.Decompress);
        var rgb = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            Assert.Equal(1, data.ReadByte());
            var row = rgb.AsSpan(y * width * 3, width * 3);
            data.ReadExactly(row);
            for (var x = 3; x < row.Length; x++)
            {
                row[x] += row[x - 3];
            }
        }

        return rgb;
    }

    private sealed class Recorder(List<double> reached) : IProgress<double>
    {
        public void Report(double value) => reached.Add(value);
    }

    private sealed class FakeWriter(string answer) : ILlmEngine
    {
        public string Answer { get; set; } = answer;

        public string Asked { get; private set; } = "";

        public Task<string> WriteJsonAsync(IReadOnlyList<ChatMessage> messages, string schema, SamplerSettings sampler, CancellationToken ct)
        {
            Asked = messages[^1].Text;
            return Task.FromResult(Answer);
        }

        public Task LoadAsync(LlmOptions options, CancellationToken ct) => Task.CompletedTask;

        public IAsyncEnumerable<string> StreamReplyAsync(IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, CancellationToken ct) => throw new NotSupportedException();

        public Task<int> CountTokensAsync(string text, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
