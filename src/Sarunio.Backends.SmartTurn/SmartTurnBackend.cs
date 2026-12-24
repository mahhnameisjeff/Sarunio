using Sarunio.Core;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;

namespace Sarunio.Backends.SmartTurn;

/// <summary>Tells a pause to think from the end of a turn, with Smart Turn v3 on ONNX Runtime.</summary>
public sealed class SmartTurnBackend : ITurnEndBackendFactory
{
    public ModelRole Role => ModelRole.Vad;

    public string Id => "smart-turn";

    public string DisplayName => "Smart Turn";

    public IReadOnlyList<ModelSourceKind> SourceKinds { get; } = [ModelSourceKind.BuiltIn];

    public string FileTypes => "the Smart Turn ONNX file (.onnx)";

    public bool UsesGpu => false;

    /// <summary>It comes with the app and is never chosen in the library.</summary>
    public bool CanLoad(ModelFileInfo file) => false;

    public string BuiltInModelPath => Path.Combine(AppFolders.ShippedTools, "smart-turn", "smart_turn.onnx");

    public ITurnEndDetector CreateEngine() => new SmartTurnEngine();
}
