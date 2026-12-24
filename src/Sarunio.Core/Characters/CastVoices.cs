using Sarunio.Core.Conversation;
using Sarunio.Core.Models;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Characters;

/// <summary>The voices of a scene. One voice model speaks for everybody, so whoever chose a voice of another one gets a stand-in.</summary>
/// <param name="ByMember">For each character, by their id.</param>
public sealed record CastVoices(IReadOnlyDictionary<string, MemberVoice> ByMember)
{
    /// <summary>Who cannot be told apart by ear, because the voice model has too few voices.</summary>
    public IReadOnlyList<string> SoundAlike { get; init; } = [];

    /// <param name="model">The voice model of the scene; see <see cref="TalkModels.Choose(Cast, ModelLibrary, Profiles, Func{ModelEntry, bool}?)"/>.</param>
    /// <param name="folderOf">Where the files of a character are, by their id.</param>
    /// <param name="language">What is spoken, as a two-letter code or "auto".</param>
    /// <param name="narratorOf">Who reads the narration of a character; null when all of it is only written. As far as possible it is a voice nobody in the scene has.</param>
    public static CastVoices Prepare(Cast cast, ModelEntry model, ITextToSpeech engine, Func<string, string> folderOf, string? language, Func<Character, NarratorVoice>? narratorOf = null)
    {
        var ids = VoiceSelection.TellApart([.. cast.Members.Select(member =>
        {
            var id = OwnVoice.Prepare(member, engine, folderOf(member.Id), language);
            var isFromHere = member.Voice is { } voice && (voice.ModelId is { Length: > 0 } wanted
                ? wanted.Equals(model.Id, StringComparison.OrdinalIgnoreCase)
                : string.Equals(voice.Engine, model.Backend, StringComparison.OrdinalIgnoreCase));
            return (id, isFromHere && (id.Equals(member.Voice!.VoiceId, StringComparison.OrdinalIgnoreCase) || member.Voice.VoiceId == OwnVoice.Id), member.Voice?.Gender);
        })], engine.Voices, language);
        var voices = cast.Members.Zip(ids, (member, id) => (Member: member, Id: id)).ToList();

        // Looked for from the first of them, so the scene has one narrator unless somebody wants another.
        string? FindNarratorId(Character member, string id) => narratorOf?.Invoke(member) is { } narrator
            ? narrator.FindId(narrator.Kind == NarratorKind.Same ? id : ids[0], engine.Voices, language, ids) : null;
        return new CastVoices(voices.ToDictionary(v => v.Member.Id, v => new MemberVoice(v.Id, v.Member.Voice?.Speed ?? 1, FindNarratorId(v.Member, v.Id))))
        {
            SoundAlike = [.. voices.GroupBy(v => v.Id).Where(g => g.Count() > 1).SelectMany(g => g).Select(v => v.Member.Name)],
        };
    }
}
