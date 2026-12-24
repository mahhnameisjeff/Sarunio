namespace Sarunio.Core.Characters;

/// <summary>
/// How a character feels about the user, carried from one conversation to the next. It changes by one step at most
/// per conversation, so a single bad moment does not end a friendship. The feeling is stored with {{char}} and {{user}},
/// like <see cref="LastingMemory"/> facts.
/// </summary>
/// <param name="Level">From <see cref="Lowest"/> (hostile) to <see cref="Highest"/> (very close); 0 is a stranger.</param>
/// <param name="Feeling">One sentence in the character's own terms; may be empty.</param>
public sealed record Relationship(int Level, string Feeling)
{
    public const int Lowest = -3;
    public const int Highest = 3;

    /// <summary>In characters, like a remembered fact.</summary>
    public const int MaxFeelingLength = 200;

    /// <summary>How two people who never met start.</summary>
    public static Relationship None { get; } = new(0, "");

    /// <summary>Names of the levels, from <see cref="Lowest"/> up, as the user reads them.</summary>
    public static IReadOnlyList<string> LevelNames { get; } = ["Hostile", "Distrustful", "Cool", "Neutral", "Friendly", "Close", "Very close"];

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsNone => Level == 0 && Feeling.Length == 0;

    [System.Text.Json.Serialization.JsonIgnore]
    public string LevelName => LevelNames[Math.Clamp(Level, Lowest, Highest) - Lowest];

    /// <summary>A level outside the scale and a feeling with line breaks or too long are made right.</summary>
    public static Relationship Of(int level, string? feeling)
    {
        var text = (feeling ?? "").ReplaceLineEndings(" ").Trim();
        return new(Math.Clamp(level, Lowest, Highest), text.Length > MaxFeelingLength ? text[..MaxFeelingLength].TrimEnd() : text);
    }

    /// <summary>One step at most in the direction the model saw.</summary>
    /// <param name="change">"warmer", "colder" or anything else for no change.</param>
    public Relationship Move(string? change) => Of(Level + change?.Trim().ToLowerInvariant() switch
    {
        "warmer" => 1,
        "colder" => -1,
        _ => 0,
    }, Feeling);

    /// <summary>As the chat model reads it, with names; empty for <see cref="None"/>.</summary>
    public string Describe(string characterName, string userName)
    {
        if (IsNone)
        {
            return "";
        }

        var level = Math.Clamp(Level, Lowest, Highest) switch
        {
            -3 => "{{char}} is hostile toward {{user}}.",
            -2 => "{{char}} distrusts {{user}}.",
            -1 => "{{char}} is cool toward {{user}}.",
            0 => "",
            1 => "{{char}} is friendly with {{user}}.",
            2 => "{{char}} feels close to {{user}}.",
            _ => "{{char}} feels very close to {{user}}.",
        };
        return LastingMemory.Show($"{level} {Feeling}".Trim(), characterName, userName);
    }
}
