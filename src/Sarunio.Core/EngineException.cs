namespace Sarunio.Core;

/// <summary>An engine could not do its job. The message is meant for the user.</summary>
public sealed class EngineException(string message, Exception? inner = null) : Exception(message, inner), IPlainProblem
{
    public string? Plain { get; init; }

    /// <summary>True when loading with less context or fewer GPU layers may work.</summary>
    public bool IsOutOfMemory { get; init; }

    /// <summary>True when an optional part of the app is needed, which the Settings screen offers.</summary>
    public bool IsMissingPart { get; init; }

    /// <summary>True when the character's description has to become shorter, or the model's context larger.</summary>
    public bool IsDescriptionTooLong { get; init; }

    /// <summary>True when choosing or connecting another microphone or speaker may help.</summary>
    public bool IsSoundProblem { get; init; }
}
