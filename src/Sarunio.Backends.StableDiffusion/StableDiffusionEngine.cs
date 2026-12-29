using System.ComponentModel;
using System.Text.Json;
using Sarunio.Core;
using Sarunio.Core.Images;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using Sarunio.Drawing;

namespace Sarunio.Backends.StableDiffusion;

/// <summary>
/// Draws with stable-diffusion.cpp in a program of its own; see <see cref="DrawingProcess"/>. Options have the names of its C
/// interface.
/// </summary>
/// <param name="failed">Folders of engines that are not to be tried again; shared by all engines, of which only one is there at a time.</param>
internal sealed class StableDiffusionEngine(ISet<string> failed) : IImageGenerator
{
    /// <summary>Smaller tiles change the colours more.</summary>
    private const int TileSize = 512;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private ImageModelOptions? _options;
    private DrawingProcess? _process;
    private DrawingLibrary? _library;

    public IReadOnlyList<FaceWay> FaceWays { get; private set; } = [];

    /// <summary>The program that draws; null when there is none. For tests.</summary>
    internal int? ProcessId => _process?.Id;

    private static string ProgramFolder => Path.Combine(AppContext.BaseDirectory, "sarunio-drawing");

    public async Task LoadAsync(ImageModelOptions options, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StartAsync(options, ct).ConfigureAwait(false);
            _options = options;
            FaceWays = FindFaceWays(options.Shape.Family, ImageCompanions.Edits(options.ModelPath, options.Shape, options.Settings));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>What a model can do with a portrait. Every known family can start from it.</summary>
    /// <param name="edits">It takes pictures and changes them; see <see cref="ImageCompanions.Edits"/>.</param>
    internal static IReadOnlyList<FaceWay> FindFaceWays(ImageModelFamily family, bool edits) =>
        family == ImageModelFamily.Other ? [] : edits ? [FaceWay.StartImage, FaceWay.Editing] : [FaceWay.StartImage];

    public async Task<byte[]> GeneratePngAsync(ImageRequest request, IProgress<double>? progress, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var options = _options ?? throw new EngineException("The image model was unloaded. Try again.");
            if (_process is not { IsAlive: true })
            {
                // The last picture was cancelled, or the engine did not survive it.
                await StartAsync(options, ct).ConfigureAwait(false);
            }

            var wanted = CreateRequest(request, VersionOf(options), options.Settings.AddOns);
            Picture picture;
            try
            {
                picture = await _process!.DrawAsync(wanted, progress, ct).ConfigureAwait(false);
            }
            catch (DrawingFailedException e) when (_library is { Rocm: not null })
            {
                picture = await DrawWithoutRocmAsync(_library.Folder, options, wanted, e, progress, ct).ConfigureAwait(false);
            }

            progress?.Report(1);
            return await Task.Run(() => PngEncoder.Encode(picture.Pixels, picture.Width, picture.Height), ct).ConfigureAwait(false);
        }
        catch (DrawingFailedException e)
        {
            throw Failure("The picture could not be drawn.", e);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        // A cancelled picture lets go of it at once.
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _options = null;
            await StopAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The engine for AMD's toolkit stopped or could not draw this. When the usual one can, it draws from now on. That goes for a
    /// lack of memory too, because the two do not need the same amount.
    /// </summary>
    private async Task<Picture> DrawWithoutRocmAsync(string folder, ImageModelOptions options, Dictionary<string, object> wanted, DrawingFailedException problem, IProgress<double>? progress, CancellationToken ct)
    {
        DebugLog.Write("Pictures", "The engine for AMD's toolkit could not draw, so the usual one does", problem.Message);
        failed.Add(folder);
        try
        {
            await StartAsync(options, ct).ConfigureAwait(false);
            var picture = await _process!.DrawAsync(wanted, progress, ct).ConfigureAwait(false);
            RunNotes.AddBreakdown(RocmName, [problem.Message]);
            return picture;
        }
        catch
        {
            // It was not at fault.
            failed.Remove(folder);
            throw;
        }
    }

    private async Task StartAsync(ImageModelOptions options, CancellationToken ct)
    {
        var parameters = CreateParameters(options);
        await StopAsync().ConfigureAwait(false);
        var libraries = ListLibraries(options.Rocm, failed);
        for (var i = 0; ; i++)
        {
            try
            {
                await StartAsync(libraries[i], parameters, ct).ConfigureAwait(false);

                // The model is fine, so the others were at fault.
                failed.UnionWith(libraries.Take(i).Select(l => l.Folder));
                return;
            }
            catch (EngineException e) when (i + 1 < libraries.Count)
            {
                DebugLog.Write("Pictures", "The engine for AMD's toolkit did not start, so the usual one is tried", e.Message);
                RunNotes.AddFailedStart(RocmName, [e.Message]);
            }
        }
    }

    private async Task StartAsync(DrawingLibrary library, Dictionary<string, object> parameters, CancellationToken ct)
    {
        _library = library;
        try
        {
            _process = await Task.Run(
                () => new DrawingProcess(ProgramFolder, library.Folder, library.Rocm is { } rocm ? RocmLibraries.Prepare(library.Folder, rocm.Folder) : null), ct).ConfigureAwait(false);
            await _process.LoadAsync(library.Folder, library.Rocm, parameters, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (library.Rocm is not null && e is IOException or UnauthorizedAccessException)
        {
            throw new EngineException($"The engine for AMD's toolkit could not be prepared: {e.Message}", e);
        }
        catch (Win32Exception e)
        {
            throw new EngineException($"Pictures need {DrawingProcess.FileName}, which could not be started from {ProgramFolder}. Install the app again.", e);
        }
        catch (DrawingFailedException e)
        {
            await StopAsync().ConfigureAwait(false);
            throw Failure("This image model could not be loaded.", e);
        }
    }

    private async Task StopAsync()
    {
        if (_process is { } process)
        {
            _process = null;
            await Task.Run(process.Dispose).ConfigureAwait(false);
        }
    }

    /// <summary>For the report about this PC.</summary>
    private const string RocmName = "The drawing engine (rocm)";

    /// <summary>The folder with the library, an optional part of the app. Null when there is none.</summary>
    internal static string? FindLibrary() => FindLibrary("stable-diffusion");

    private static string? FindLibrary(string part) => AppFolders.ListTools(part).FirstOrDefault(folder => File.Exists(Path.Combine(folder, "stable-diffusion.dll")));

    /// <summary>What can draw on this PC, the quickest first. The last one works with every card.</summary>
    /// <param name="rocm">Null when AMD's toolkit is not there, or not worth it with this card.</param>
    /// <exception cref="EngineException">There is none.</exception>
    internal static IReadOnlyList<DrawingLibrary> ListLibraries(RocmCard? rocm, ISet<string> failed)
    {
        var usual = FindLibrary()
            ?? throw new EngineException("The engine that draws is not there. Remove \"Draw portraits\" on the Settings screen and add it again.") { IsMissingPart = true };
        return rocm is not null && FindLibrary("stable-diffusion-rocm") is { } quicker && !failed.Contains(quicker) ? [new(quicker, rocm), new(usual, null)] : [new(usual, null)];
    }

    /// <param name="Folder">Where the library is.</param>
    /// <param name="Rocm">For the one that needs AMD's toolkit; null for the usual one, which needs only the driver.</param>
    internal sealed record DrawingLibrary(string Folder, RocmCard? Rocm);

    internal static Dictionary<string, object> CreateParameters(ImageModelOptions options)
    {
        var parameters = new Dictionary<string, object>
        {
            [options.Shape.HasTextEncoder || options.Shape.HasVae ? "model_path" : "diffusion_model_path"] = options.Shape.Family == ImageModelFamily.SenseNovaU1
                ? Path.GetDirectoryName(options.ModelPath)! : ForEngine(options.ModelPath),
            ["n_threads"] = (long)Math.Clamp(Environment.ProcessorCount / 2, 1, 16),

            // Each part of the model leaves the graphics memory after its turn, so it never has to hold all of them. Reading
            // them again for the next picture takes a second or two, because Windows still has the files in memory.
            ["run_once"] = true,
        };
        foreach (var (setting, option) in new[]
        {
            ("vae", "vae_path"), ("clipL", "clip_l_path"), ("clipG", "clip_g_path"), ("t5xxl", "t5xxl_path"), ("llm", "llm_path"), ("llmVision", "llm_vision_path"),
            ("tokenizer", "tokenizer"), ("connectors", "embeddings_connectors_path"), ("uncondModel", "uncond_diffusion_model_path"),
        })
        {
            if (options.Settings.EngineSettings?.GetValueOrDefault(setting) is { ValueKind: JsonValueKind.String } value)
            {
                var path = value.GetString()!;
                parameters[option] = File.Exists(path) ? ForEngine(path)
                    : throw new EngineException($"The file for '{setting}' of this image model is missing: {path}") { Plain = PlainWords.NoFileFor(ModelRole.Image) };
            }
        }

        if (ImageCompanions.FindProblem(options.Shape, options.Settings, options.ModelPath) is { } problem)
        {
            throw new EngineException(problem) { Plain = PlainWords.NoEngineFor(ModelRole.Image) };
        }

        if (!options.UseGpuMemory)
        {
            parameters["params_backend"] = "cpu";
        }

        var version = VersionOf(options);
        if (version.EngineArguments is { } arguments)
        {
            parameters["model_args"] = arguments;
        }

        if (version.AttentionScale is { } scale)
        {
            parameters["attn_type"] = "diffusion=flash";
            parameters["attn_scale"] = scale;
        }

        return parameters;
    }

    /// <summary>The engine finds the parts of a split model by the list that lies beside them.</summary>
    private static string ForEngine(string path) => ModelFileInspector.FindListOfParts(path) ?? path;

    /// <summary>What lies beside a model that comes as a folder, apart from its parts, by the names that such folders have.</summary>
    internal static IEnumerable<string> FolderFiles(string path) => ModelFileInspector.FindListOfParts(path) is null ? []
        : new[] { "vocab.json", "merges.txt", "tokenizer.json", "tokenizer_config.json", "added_tokens.json", "special_tokens_map.json", "config.json" }.Select(name => Path.Combine(Path.GetDirectoryName(path) ?? "", name));

    private static ImageVersion VersionOf(ImageModelOptions options) => ImageVersions.Find(options.Shape, options.Settings, options.ModelPath);

    /// <param name="version">Decides what the user left open.</param>
    internal static Dictionary<string, object> CreateRequest(ImageRequest request, ImageVersion version, IReadOnlyList<ImageAddOn>? addOns = null)
    {
        var used = (addOns ?? []).Where(a => a.Strength != 0).ToList();

        // The models only know multiples of 64. Other shapes keep about the same number of pixels.
        static int Round(double value) => Math.Clamp((int)(value / 64) * 64, 256, 2048);
        var size = request.Settings.Size is { } wanted ? Round(wanted) : version.Size;
        var (width, height) = request.Shape switch
        {
            PictureShape.Wide => (Round(size * 1.15), Round(size * 0.87)),
            PictureShape.Tall => (Round(size * 0.87), Round(size * 1.15)),
            _ => (size, size),
        };

        // Turbo and Lightning models are made for a few steps; more or fewer spoil them.
        var normal = Math.Clamp(request.Settings.Steps ?? version.Steps, 1, 150);
        var isFewStep = version.IsFewStep || normal <= 8;
        var steps = isFewStep ? normal : request.Quality switch
        {
            ImageQuality.Fast => Math.Max(8, (int)Math.Round(normal * 0.6)),
            ImageQuality.Best => Math.Min(150, (int)Math.Round(normal * 1.25)),
            _ => normal,
        };

        var options = new Dictionary<string, object>
        {
            ["prompt"] = string.Join(", ", used.Select(a => a.Words?.Trim().TrimEnd(',')).Where(w => !string.IsNullOrEmpty(w)).Append(request.Prompt)),
            ["negative_prompt"] = request.NegativePrompt,
            ["width"] = (long)width,
            ["height"] = (long)height,
            ["seed"] = request.Seed ?? Random.Shared.NextInt64(int.MaxValue),
            ["sample.steps"] = (long)steps,
            ["sample.guidance.txt_cfg"] = 1.0,
            [version.ReadsGuidance ? "sample.guidance.distilled_guidance" : "sample.guidance.txt_cfg"] = request.Settings.Guidance ?? version.Guidance,
            ["sample.method"] = Known(ImageQualities.Samplers, request.Settings.Sampler) ?? version.Sampler,
        };
        if ((Known(ImageQualities.Schedules, request.Settings.Schedule) ?? version.Schedule) is { } schedule)
        {
            options["sample.scheduler"] = schedule;
        }

        if (version.Noise is { } noise && noise.Count == steps + 1 && Known(ImageQualities.Schedules, request.Settings.Schedule) is null)
        {
            options["sample.sigmas"] = noise;
        }

        if (used.Count > 0)
        {
            options["loras"] = used.ConvertAll(a => new AddOn(a.Path, a.Strength));
        }

        if (version.SamplerArguments is { } arguments)
        {
            options["sample.args"] = arguments;
        }

        if (version.FlowShift is { } shift)
        {
            options["sample.flow_shift"] = shift;
        }

        var largest = Math.Max(width, height);
        if (request.Quality == ImageQuality.Best && !version.DrawsPixels)
        {
            // Drawn again at 1.5 times the size, which adds detail that a plain enlargement cannot. A model that also looks at
            // the portrait takes as much memory for 1.25 times. Beyond what a card with 12 GB has, a step takes five times as long.
            var scale = request is { Face: not null, FaceWay: FaceWay.Editing } ? 1.25 : 1.5;
            largest = (int)(largest * scale);
            options["hires.enabled"] = true;
            options["hires.upscaler"] = "latent";
            options["hires.scale"] = scale;

            // More of them take twice as long with FLUX.3, and spoiled an eye.
            options["hires.steps"] = (long)(isFewStep ? Math.Min(4, steps) : Math.Max(8, steps / 2));
            options["hires.denoising_strength"] = 0.45;
        }

        if (largest > TileSize && !version.DrawsPixels)
        {
            // In one piece, the end of the work needs a buffer of more than 2 GB, which many drivers refuse. The processor then
            // does it: three times as slow at the usual size, and with 9 GB of RAM for a picture of 1152 x 1152.
            options["vae_tiling.enabled"] = true;
            options["vae_tiling.tile_size_w"] = (long)TileSize;
            options["vae_tiling.tile_size_h"] = (long)TileSize;
            options["vae_tiling.target_overlap"] = 0.25;
        }

        UseFace(options, request, width, height);
        return options;
    }

    /// <summary>The engine draws nothing at all with a name it does not know, such as a slip in models.json.</summary>
    private static string? Known(IReadOnlyList<(string Id, string Name)> choices, string? id) => choices.FirstOrDefault(c => c.Id == id).Id;

    /// <summary>Gives the engine the portrait, in the way the request chose; see <see cref="FaceKeeping"/>.</summary>
    private static void UseFace(Dictionary<string, object> options, ImageRequest request, int width, int height)
    {
        if (request.Face is not { } face)
        {
            return;
        }

        switch (request.FaceWay)
        {
            case FaceWay.StartImage:
                // It has to be the size of the picture; cut, not stretched.
                options["init_image"] = ToPicture(face.Cover(width, height));
                options["strength"] = FaceKeeping.StartImageStrength;
                break;
            case FaceWay.Editing:
                options["ref_images"] = new[] { ToPicture(face) };
                break;
        }
    }

    private static Picture ToPicture(RgbPicture picture) => new(picture.Width, picture.Height, picture.Pixels);

    /// <summary>For those who do not choose models, without what the engine says: that is in the crash log.</summary>
    private static EngineException Failure(string problem, DrawingFailedException inner) => new(
        inner.IsOutOfMemory ? $"{problem} There is not enough GPU memory. Close other programs, or choose a smaller model."
            : inner.Message.Length > 0 ? $"{problem} The engine says: {inner.Message}" : problem, inner)
    {
        IsOutOfMemory = inner.IsOutOfMemory,
        Plain = inner.IsOutOfMemory ? PlainWords.NoMemoryFor(ModelRole.Image) : $"{problem} Try again.",
    };
}
