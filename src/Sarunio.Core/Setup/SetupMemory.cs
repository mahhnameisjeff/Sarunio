using Sarunio.Core.Models;

namespace Sarunio.Core.Setup;

/// <summary>What of the hardware decides which models suit it.</summary>
/// <param name="Gpu">Empty when no graphics card can help.</param>
/// <param name="GpuGb">Its whole memory, whatever uses it at this moment.</param>
public sealed record HardwareNote(string Gpu, double GpuGb, bool HasVulkan, bool HasCuda)
{
    public static HardwareNote Of(HardwareInfo hardware) => MemoryBudget.ChooseGpuForSetup(hardware) is { } gpu
        ? new(gpu.Name, Math.Round(gpu.TotalVramBytes / (double)(1L << 30), 1), gpu.SupportsVulkan, gpu.SupportsOfferedCuda)
        : new("", 0, false, false);
}

/// <summary>What Setup was told and what it found, so a later start notices when something has changed. Part of settings.json.</summary>
public sealed record SetupMemory
{
    /// <summary>The language the models were chosen for, as a two-letter code.</summary>
    public string Language { get; init; } = "";

    public bool WantsPictures { get; init; }

    public bool WantsMoods { get; init; }

    public HardwareNote? Hardware { get; init; }

    /// <summary>Ids of the models Setup has put into its profile. A profile with others was changed by the user, and is theirs.</summary>
    public IReadOnlyList<string> Models { get; init; } = [];

    /// <summary>Ids of models in the user's own profile that cannot be used, which the user knows about.</summary>
    public IReadOnlyList<string> Gone { get; init; } = [];

    /// <summary>Compares what is in the lists too, which records do not.</summary>
    public bool IsSameAs(SetupMemory? other) => other is not null && this with { Models = other.Models, Gone = other.Gone } == other
        && Models.SequenceEqual(other.Models) && Gone.SequenceEqual(other.Gone);

    /// <summary>Another answer to one of the questions, for example because a part was added or removed on the Settings screen.</summary>
    public SetupMemory With(SetupQuestion question, bool isWanted) => question switch
    {
        SetupQuestion.Pictures => this with { WantsPictures = isWanted },
        SetupQuestion.Moods => this with { WantsMoods = isWanted },
        _ => this,
    };
}
