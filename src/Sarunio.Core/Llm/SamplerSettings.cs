using System.Text.Json.Serialization;

namespace Sarunio.Core.Llm;

/// <summary>How the chat model picks its words.</summary>
public sealed record SamplerSettings
{
    public double Temperature { get; init; } = 0.8;

    public double RepeatPenalty { get; init; } = 1.07;

    /// <summary>Strength of DRY, which discourages repeating whole phrases from anywhere in the conversation. 0 turns it off.</summary>
    public double Dry { get; init; } = 0.8;

    /// <summary>Words that may repeat however strong DRY is. They belong to one reply and are not stored; see <see cref="KnownNames"/>.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>Leaves out words much less likely than the best one, from 0 to 1. Null, like the next two, leaves it to the engine.</summary>
    public double? MinP { get; init; }

    /// <summary>Chooses only among the likeliest words that together reach this share, from 0 to 1.</summary>
    public double? TopP { get; init; }

    /// <summary>Chooses only among this many of the likeliest words; 0 for all.</summary>
    public int? TopK { get; init; }

    /// <summary>Stops a reply that does not end by itself. One token is about three quarters of a word.</summary>
    public int MaxReplyTokens { get; init; } = 400;
}
