using Sarunio.Core.Characters;

namespace Sarunio.Core.Voice;

/// <summary>Whose voice reads the narration.</summary>
public enum NarratorKind
{
    /// <summary>One that sounds unlike the character, as far as its voice model has one.</summary>
    Unlike,

    /// <summary>The voice the character speaks with. In a scene everybody then reads their own.</summary>
    Same,

    /// <summary>The one in <see cref="NarratorVoice.VoiceId"/>.</summary>
    Chosen,

    /// <summary>Narration is only written.</summary>
    Nobody,
}

/// <summary>
/// Who reads narration aloud. There is one voice model in a conversation, the character's, so a chosen voice of another
/// one gets a stand-in; see <see cref="FindId"/>.
/// </summary>
public sealed record NarratorVoice
{
    public static NarratorVoice Unlike { get; } = new();

    public static NarratorVoice Same { get; } = new() { Kind = NarratorKind.Same };

    public static NarratorVoice Nobody { get; } = new() { Kind = NarratorKind.Nobody };

    public NarratorKind Kind { get; init; }

    /// <summary>With <see cref="NarratorKind.Chosen"/>: the id of a voice, as in <see cref="VoiceInfo.Id"/>.</summary>
    public string? VoiceId { get; init; }

    /// <summary>What the chosen voice is called, to show it also when its model is gone.</summary>
    public string? Name { get; init; }

    /// <summary>Decides which voice takes over when the chosen one is not there. Null means any.</summary>
    public VoiceGender? Gender { get; init; }

    public static NarratorVoice Choose(VoiceInfo voice) => new() { Kind = NarratorKind.Chosen, VoiceId = voice.Id, Name = voice.Name, Gender = voice.Gender };

    /// <summary>What the settings say for everyone.</summary>
    public static NarratorVoice Of(AppSettings settings) => settings.ReadsNarration ? settings.Narrator ?? Unlike : Nobody;

    /// <summary>What the character has, else what the settings say.</summary>
    public static NarratorVoice Of(AppSettings settings, Character character) => character.Narrator ?? Of(settings);

    /// <param name="characterVoiceId">What the character speaks with.</param>
    /// <param name="voices">Of the voice model that is loaded.</param>
    /// <param name="language">What is spoken, as a two-letter code; "auto" or null when that is not known.</param>
    /// <param name="taken">Voices of others in a scene. They are only used when the user has chosen one of them.</param>
    /// <returns>The id to read with; null when nobody does.</returns>
    public string? FindId(string characterVoiceId, IReadOnlyList<VoiceInfo> voices, string? language = null, IReadOnlyCollection<string>? taken = null) => Kind switch
    {
        NarratorKind.Nobody => null,
        NarratorKind.Same => characterVoiceId,
        NarratorKind.Chosen when voices.FirstOrDefault(v => v.Id.Equals(VoiceId, StringComparison.OrdinalIgnoreCase)) is { } chosen => chosen.Id,
        _ => VoiceSelection.FindNarratorId(
            characterVoiceId, taken is null ? voices : [.. voices.Where(v => v.Id == characterVoiceId || !taken.Contains(v.Id))], language, Kind == NarratorKind.Chosen ? Gender : null),
    };
}
