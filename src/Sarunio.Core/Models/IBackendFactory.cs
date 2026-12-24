namespace Sarunio.Core.Models;

/// <summary>The job a model or backend does in a conversation.</summary>
public enum ModelRole
{
    Chat,
    Stt,
    Vad,
    Tts,
    Image,

    /// <summary>Turns text into numbers that say what it means, so the app can find what was said about the same thing.</summary>
    Embedding,
}

/// <summary>Where a backend can take its model from.</summary>
public enum ModelSourceKind
{
    /// <summary>A model file the user added to the Model Library.</summary>
    File,

    /// <summary>A model that ships inside the app folder.</summary>
    BuiltIn,
}

/// <summary>
/// Describes one engine to the rest of the app. Each backend project has one public implementation
/// with a parameterless constructor; <see cref="BackendRegistry.Discover"/> finds it.
/// Constructing a factory must stay cheap and must not load native libraries or models.
/// </summary>
public interface IBackendFactory
{
    ModelRole Role { get; }

    /// <summary>Stable id stored in models.json, for example "llama-server".</summary>
    string Id { get; }

    string DisplayName { get; }

    IReadOnlyList<ModelSourceKind> SourceKinds { get; }

    /// <summary>The files this engine takes, worded to follow "needs", for example "ONNX files (.onnx)".</summary>
    string FileTypes { get; }

    /// <summary>False for engines that always run on the processor.</summary>
    bool UsesGpu { get; }

    /// <summary>False when the engine is an optional part of the app that the user has not added.</summary>
    bool IsInstalled => true;

    /// <summary>The optional part of the app that brings the engine, by its name on the Settings screen; null when the engine is always there.</summary>
    string? PartName => null;

    /// <summary>
    /// Why the engine cannot use a file with these settings, in words for someone who chooses models themselves, for example
    /// because it needs another file beside it. Null when nothing is wrong. May look at the disk but must not load the model.
    /// </summary>
    string? FindProblem(ModelFileInfo file, ModelSettings settings) => null;

    /// <summary>
    /// Asks the engine which graphics cards it sees, one line each, for <see cref="Setup.PcReport"/>. Must not load a model, and
    /// says in a line what went wrong instead of failing. Empty when the engine cannot tell.
    /// </summary>
    Task<IReadOnlyList<string>> ListCardsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>Decides from the file's contents. May look for companion files but must not load the model.</summary>
    bool CanLoad(ModelFileInfo file);

    /// <summary>
    /// Full paths of files the engine finds by their place, seen from the model file, such as the description of a voice.
    /// They go wherever the model goes. Those that are not there may be named too.
    /// </summary>
    IEnumerable<string> FindCompanions(string modelPath) => [];
}
