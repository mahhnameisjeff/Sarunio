using Sarunio.Core.Characters;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;

namespace Sarunio.Core.Voice;

/// <summary>Finds the voice a character asks for, or the closest thing the user has.</summary>
public static class VoiceSelection
{
    /// <param name="fits">False for a voice that does not speak the language of the conversation. When one does, the others are left out, whatever the character has.</param>
    /// <returns>The voice model to load: the character's own, else one of the same engine, else the first; null when the library has none.</returns>
    public static ModelEntry? FindModel(CharacterVoice? wanted, IEnumerable<ModelEntry> library, Func<ModelEntry, bool>? fits = null)
    {
        var voices = library.Where(e => e.Role == ModelRole.Tts).ToList();
        voices = fits is not null && voices.Exists(e => fits(e)) ? voices.FindAll(e => fits(e)) : voices;
        return voices.Find(e => string.Equals(e.Id, wanted?.ModelId, StringComparison.OrdinalIgnoreCase))
            ?? voices.Find(e => string.Equals(e.Backend, wanted?.Engine, StringComparison.OrdinalIgnoreCase)) ?? voices.FirstOrDefault();
    }

    /// <param name="language">What is spoken, as a two-letter code; see <see cref="FindBest"/>.</param>
    /// <returns>The id to speak with: the character's voice, or the first of those that suit best.</returns>
    public static string FindVoiceId(CharacterVoice? wanted, IReadOnlyList<VoiceInfo> voices, string? language) =>
        (voices.FirstOrDefault(v => v.Id.Equals(wanted?.VoiceId, StringComparison.OrdinalIgnoreCase)) ?? FindBest(voices, wanted?.Gender, language)[0]).Id;

    /// <summary>
    /// The voices that suit somebody best. One that speaks the language comes first, because nobody understands the others;
    /// then one that is not made to narrate, one of the right gender, and one that is native, or else English.
    /// </summary>
    /// <param name="gender">Null for no wish.</param>
    /// <param name="language">What is spoken, as a two-letter code; "auto" or null when that is not known, which counts as English.</param>
    /// <returns>All that are equally good, in the engine's order. Empty only when there are no voices.</returns>
    public static IReadOnlyList<VoiceInfo> FindBest(IReadOnlyList<VoiceInfo> voices, VoiceGender? gender, string? language)
    {
        var spoken = language is null or Languages.Automatic ? "en" : language;
        var groups = voices.GroupBy(v => (!Speaks(v, spoken), v.Id == NarratorId, gender is not null && v.Gender != gender, LanguageOf(v) == spoken ? 0 : LanguageOf(v) == "en" ? 1 : 2));
        return [.. groups.MinBy(g => g.Key) ?? Enumerable.Empty<VoiceInfo>()];
    }

    private static bool Speaks(VoiceInfo voice, string language) => voice.SpeaksOthers || voice.Language.Length == 0 || LanguageOf(voice) == language;

    private static string LanguageOf(VoiceInfo voice) => voice.Language.Split('-')[0];

    /// <summary>
    /// Gives everybody in a scene a voice nobody else there has, as long as the model has enough. Who has their own from
    /// this model keeps it; the others get one of the same gender, native in the language of the conversation if possible.
    /// </summary>
    /// <param name="wanted">For each of them the voice they would have alone, whether it is the one they chose, and their gender.</param>
    /// <param name="language">What is spoken, as a two-letter code; "auto" or null when that is not known.</param>
    /// <returns>The ids in the same order.</returns>
    public static IReadOnlyList<string> TellApart(IReadOnlyList<(string VoiceId, bool IsOwn, VoiceGender? Gender)> wanted, IReadOnlyList<VoiceInfo> voices, string? language = null)
    {
        var chosen = new string?[wanted.Count];
        bool IsTaken(string id) => chosen.Contains(id, StringComparer.OrdinalIgnoreCase);
        foreach (var i in Enumerable.Range(0, wanted.Count).OrderBy(i => wanted[i].IsOwn ? 0 : 1))
        {
            var (id, _, gender) = wanted[i];
            if (IsTaken(id))
            {
                var own = FindVoice(id, voices);
                gender ??= own.Gender;
                var native = language is null or Languages.Automatic ? LanguageOf(own) : language;
                id = voices.Where(v => !IsTaken(v.Id) && v.Id != NarratorId)
                    .OrderByDescending(v => Speaks(v, native)).ThenByDescending(v => gender is not null && v.Gender == gender)
                    .ThenByDescending(v => LanguageOf(v) == native).FirstOrDefault()?.Id ?? id;
            }

            chosen[i] = id;
        }

        return [.. chosen.OfType<string>()];
    }

    /// <summary>The id of a voice made to narrate, in engines that have one.</summary>
    public const string NarratorId = "narrator";

    /// <summary>A narrator that sounds unlike the character: the other gender, native in the language of the conversation.</summary>
    /// <param name="characterVoiceId">The character's own voice; null for the engine's first.</param>
    /// <param name="language">What is spoken, as a two-letter code; "auto" or null for the language of the character's voice.</param>
    /// <param name="gender">Instead of the other one, for a narrator the user has chosen and this model does not have. Null for no wish.</param>
    /// <returns>The character's own voice only when the model has no other.</returns>
    public static string FindNarratorId(string? characterVoiceId, IReadOnlyList<VoiceInfo> voices, string? language = null, VoiceGender? gender = null)
    {
        var own = FindVoice(characterVoiceId, voices);
        var wanted = language is null or Languages.Automatic ? LanguageOf(own) : language;
        var others = voices.Where(v => !v.Id.Equals(own.Id, StringComparison.OrdinalIgnoreCase)).ToList();

        if (gender is not null && (others.Find(v => v.Gender == gender && v.Id == NarratorId) ?? others.Find(v => v.Gender == gender && LanguageOf(v) == wanted)
            ?? others.Find(v => v.Gender == gender)) is { } standIn)
        {
            return standIn.Id;
        }

        // Engines that make voices have one made for narrating.
        if (others.Find(v => v.Id == NarratorId) is { } narrator)
        {
            return narrator.Id;
        }

        return (others.Find(v => LanguageOf(v) == wanted && v.Gender is not null && own.Gender is not null && v.Gender != own.Gender)
            ?? others.Find(v => LanguageOf(v) == wanted) ?? others.FirstOrDefault() ?? own).Id;
    }

    /// <summary>All voices of these models, to choose from without loading any. Looks at files, so not for the UI thread.</summary>
    /// <param name="language">Voices that speak it natively come first among those of their model.</param>
    /// <returns>Each id once, with the first model that has it. A model whose files cannot be read is left out.</returns>
    public static IReadOnlyList<(VoiceInfo Voice, ModelEntry Model)> ListAll(IEnumerable<ModelEntry> models, BackendRegistry backends, string? language)
    {
        var all = new List<(VoiceInfo Voice, ModelEntry Model)>();
        foreach (var model in models)
        {
            if (model.Source.Path is not { } path || !backends.TryGet(ModelRole.Tts, model.Backend, out var backend) || backend is not ITtsBackendFactory factory)
            {
                continue;
            }

            try
            {
                all.AddRange(factory.Describe(path).Voices.OrderBy(v => language is not null && LanguageOf(v) == language ? 0 : 1).Select(v => (v, model)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or EngineException)
            {
                DebugLog.Write("Voices", $"The voices of {model.Id} could not be listed", e.Message);
            }
        }

        return [.. all.DistinctBy(v => v.Voice.Id, StringComparer.OrdinalIgnoreCase)];
    }

    /// <returns>The voice with the wanted id, or the engine's first one.</returns>
    public static VoiceInfo FindVoice(string? wantedId, IReadOnlyList<VoiceInfo> voices) =>
        voices.FirstOrDefault(v => v.Id.Equals(wantedId, StringComparison.OrdinalIgnoreCase)) ?? voices[0];
}
