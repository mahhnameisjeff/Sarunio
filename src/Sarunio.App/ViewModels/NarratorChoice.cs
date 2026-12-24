using Sarunio.Core.Models;
using Sarunio.Core.Voice;

namespace Sarunio.App.ViewModels;

/// <summary>A voice to choose the narrator from.</summary>
/// <param name="ModelName">As the other screens call the model.</param>
public sealed record VoiceChoice(VoiceInfo Voice, ModelEntry Model, string ModelName);

/// <summary>Who reads narration, as an entry of a list: a rule, or one of the voices.</summary>
internal static class NarratorChoice
{
    private const string Nobody = "nobody", Unlike = "unlike", Same = "same", VoicePrefix = "voice:";

    /// <summary>For a character: whatever the settings say.</summary>
    public const string AsInSettings = "";

    /// <summary>What can be chosen whatever voices there are.</summary>
    public static IReadOnlyList<ModelOption> Rules { get; } =
        [new(Nobody, "Nobody, it is only written"), new(Unlike, "Another voice than the character's"), new(Same, "The voice the character speaks with")];

    /// <param name="modelName">Null when all voices are from the same model.</param>
    public static ModelOption OptionOf(VoiceInfo voice, string? modelName = null) =>
        new(VoicePrefix + voice.Id, modelName is null ? Describe(voice) : $"{Describe(voice)} · {modelName}");

    /// <summary>A voice with what is known about it, such as "George (en-GB, male)".</summary>
    public static string Describe(VoiceInfo voice)
    {
        var about = string.Join(", ", new[] { voice.Language, voice.Gender?.ToString().ToLowerInvariant() ?? "" }.Where(p => p.Length > 0));
        return about.Length > 0 ? $"{voice.Name} ({about})" : voice.Name;
    }

    /// <summary>To follow "As in Settings:".</summary>
    public static string Describe(NarratorVoice narrator) => narrator.Kind switch
    {
        NarratorKind.Nobody => "only written",
        NarratorKind.Same => "the character's voice",
        NarratorKind.Chosen => narrator.Name ?? narrator.VoiceId ?? "",
        _ => "another voice",
    };

    public static string KeyOf(NarratorVoice? narrator) => narrator?.Kind switch
    {
        null => AsInSettings,
        NarratorKind.Nobody => Nobody,
        NarratorKind.Same => Same,
        NarratorKind.Chosen => VoicePrefix + narrator.VoiceId,
        _ => Unlike,
    };

    /// <param name="stored">Keeps a voice that is not there at the moment.</param>
    /// <returns>Null for <see cref="AsInSettings"/>.</returns>
    public static NarratorVoice? Read(string key, IEnumerable<VoiceInfo> voices, NarratorVoice? stored) => key switch
    {
        AsInSettings => null,
        Nobody => NarratorVoice.Nobody,
        Same => NarratorVoice.Same,
        Unlike => NarratorVoice.Unlike,
        _ => voices.FirstOrDefault(v => VoicePrefix + v.Id == key) is { } voice ? NarratorVoice.Choose(voice) : stored,
    };

    /// <returns>The list with the stored voice in it, also when that is not there at the moment, so it is not forgotten.</returns>
    public static IReadOnlyList<ModelOption> Complete(IReadOnlyList<ModelOption> options, NarratorVoice? stored) =>
        stored is not { Kind: NarratorKind.Chosen } || options.Any(o => o.Id == KeyOf(stored)) ? options : [.. options, new ModelOption(KeyOf(stored), $"{Describe(stored)} (one like it reads here)")];
}
