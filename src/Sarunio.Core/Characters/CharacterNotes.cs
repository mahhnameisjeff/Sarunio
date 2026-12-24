using Sarunio.Core.Voice;

namespace Sarunio.Core.Characters;

/// <summary>
/// What the user says about a character that is still to be written; see <see cref="CharacterGenerator"/>. Only the description
/// is needed. The others are kept word for word, and what is empty is written by the chat model.
/// </summary>
/// <param name="Description">Who the character is, in as many words as the user likes.</param>
public sealed record CharacterNotes(string Description)
{
    /// <summary>The place, time or situation.</summary>
    public string World { get; init; } = "";

    public string Name { get; init; } = "";

    /// <summary>Of the voice. Null leaves it to the model.</summary>
    public VoiceGender? Gender { get; init; }

    /// <summary>Who the user is to the character, for example "her new apprentice".</summary>
    public string UserRole { get; init; } = "";

    /// <summary>How the character feels about the user before they have talked; a level of <see cref="Relationship"/>.</summary>
    public int Closeness { get; init; }

    /// <summary>What one can see of the character.</summary>
    public string Looks { get; init; } = "";

    /// <summary>How the character talks.</summary>
    public string Speech { get; init; } = "";

    /// <summary>What the character knows, one fact per line; see <see cref="LoreLines"/>.</summary>
    public string Facts { get; init; } = "";
}
