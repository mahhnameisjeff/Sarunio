using System.Text.Json.Serialization;

namespace Sarunio.Core.Characters;

/// <summary>How much of what happens a character describes, besides what it says.</summary>
public enum NarrationAmount
{
    /// <summary>It only speaks.</summary>
    None,

    /// <summary>Now and then, when something happens; see <see cref="Conversation.PlainAnswers"/>.</summary>
    Sometimes,

    /// <summary>In every answer.</summary>
    Always,
}

/// <summary>
/// A character as stored in character.json. Texts may contain {{char}} and {{user}}, which are replaced by
/// the names in the conversation.
/// </summary>
public sealed record Character
{
    /// <summary>Also the name of the character's folder.</summary>
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string Persona { get; init; } = "";

    public string Scenario { get; init; } = "";

    /// <summary>What the character says first.</summary>
    public string Greeting { get; init; } = "";

    public IReadOnlyList<LoreEntry> Lore { get; init; } = [];

    /// <summary>Rules for how the character talks.</summary>
    public string Style { get; init; } = "";

    /// <summary>Also writes what it does and what happens around it. The character does not say that; see <see cref="Conversation.Narration"/> and <see cref="Narrator"/>.</summary>
    public bool Narrates { get; init; }

    /// <summary>With <see cref="Narrates"/>: only now and then. It stays when narration is turned off and on again.</summary>
    public bool NarratesSometimes { get; init; }

    [JsonIgnore]
    public NarrationAmount NarrationAmount => !Narrates ? NarrationAmount.None : NarratesSometimes ? NarrationAmount.Sometimes : NarrationAmount.Always;

    public Character With(NarrationAmount amount) => this with { Narrates = amount != NarrationAmount.None, NarratesSometimes = amount == NarrationAmount.Sometimes };

    public CharacterVoice? Voice { get; init; }

    /// <summary>Who reads this character's narration aloud; null for the same as everyone's in the settings.</summary>
    public Voice.NarratorVoice? Narrator { get; init; }

    public CharacterModels ModelOverrides { get; init; } = new();

    public string PortraitPrompt { get; init; } = "";

    /// <summary>
    /// Rules the user gave while talking and kept for good, oldest first. They count more than the description; see <see cref="Conversation.OutOfCharacter"/>.
    /// </summary>
    public IReadOnlyList<string> Changes { get; init; } = [];

    /// <summary>
    /// Knows what the user wrote about themselves for everyone; see <see cref="AppSettings.AboutUser"/>. Off for stories in
    /// which the user is somebody else.
    /// </summary>
    public bool KnowsAboutUser { get; init; } = true;

    /// <summary>Still knows the user in the next conversation; see <see cref="LastingMemory"/>.</summary>
    public bool RemembersUser { get; init; } = true;

    /// <summary>How the voice says names and made-up words of this character; before the list for everyone.</summary>
    public IReadOnlyList<Voice.Pronunciation> Pronunciations { get; init; } = [];

    /// <summary>Compares what would be stored, because records do not look into lists.</summary>
    public bool IsSameAs(Character other) => ReferenceEquals(this, other) || JsonStore.Serialize(this) == JsonStore.Serialize(other);
}

/// <summary>Something the character knows about its life or surroundings.</summary>
public sealed record LoreEntry
{
    /// <summary>With keys, as imported cards have them, it only comes up once one of them is mentioned. Without, it is always known.</summary>
    public IReadOnlyList<string> Keys { get; init; } = [];

    public string Text { get; init; } = "";
}

public sealed record CharacterVoice
{
    /// <summary>Id of the voice model in the library. Null in files from elsewhere, where the engine has to do.</summary>
    public string? ModelId { get; init; }

    /// <summary>Takes over when the model is not in the library.</summary>
    public string? Engine { get; init; }

    public string? VoiceId { get; init; }

    /// <summary>Decides which voice takes over when the chosen one is not there. Null means any.</summary>
    public Voice.VoiceGender? Gender { get; init; }

    public double Speed { get; init; } = 1.0;

    /// <summary>A lasting way of speaking, for example "slow and gravelly", for voices that can be told one.</summary>
    public string? Manner { get; init; }

    /// <summary>What the character's own voice was made from, for engines that make voices; see <see cref="OwnVoice"/>.</summary>
    public string? Description { get; init; }

    /// <summary>What the sample of the character's own voice says, word for word.</summary>
    public string? SampleText { get; init; }
}

/// <summary>Models this character prefers over the active profile. Null means no preference.</summary>
public sealed record CharacterModels
{
    /// <summary>Id of a chat model in the library.</summary>
    public string? Chat { get; init; }
}
