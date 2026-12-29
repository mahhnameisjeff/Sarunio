using Sarunio.Core.Images;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;

namespace Sarunio.Backends.StableDiffusion;

/// <summary>Pictures with stable-diffusion.cpp.</summary>
public sealed class StableDiffusionBackend : IImageBackendFactory
{
    public ModelRole Role => ModelRole.Image;

    public string Id => "stable-diffusion";

    public string DisplayName => "stable-diffusion.cpp";

    public IReadOnlyList<ModelSourceKind> SourceKinds { get; } = [ModelSourceKind.File];

    public string FileTypes => "image models (.gguf or .safetensors)";

    public bool UsesGpu => true;

    public string? PartName => "Draw portraits";

    public string? FindProblem(ModelFileInfo file, ModelSettings settings) => file.Image is { } shape ? ImageCompanions.FindProblem(shape, settings, file.Path) : null;

    /// <summary>A model that is a whole folder also has its list of words there.</summary>
    public IEnumerable<string> FindCompanions(string modelPath) => StableDiffusionEngine.FolderFiles(modelPath);

    public bool IsInstalled => StableDiffusionEngine.FindLibrary() is not null;

    public bool CanLoad(ModelFileInfo file) => file.Image is not null;

    /// <summary>Folders of engines that did not work on this PC. Until the app starts again, the usual one draws.</summary>
    private readonly HashSet<string> _failed = [];

    public IImageGenerator CreateEngine() => new StableDiffusionEngine(_failed);
}
