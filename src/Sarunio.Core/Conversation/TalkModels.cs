using Sarunio.Core.Characters;
using Sarunio.Core.Content;
using Sarunio.Core.Models;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Conversation;

/// <summary>The three models a spoken conversation needs, and the one that helps it remember by meaning.</summary>
public sealed record TalkModels(ModelEntry SpeechToText, ModelEntry Chat, ModelEntry Voice)
{
    /// <summary>Finds what was said before about the same thing; null when there is none, and talking works as before.</summary>
    public ModelEntry? Embedding { get; init; }

    /// <summary>There is a model that can draw, so a character can send a picture.</summary>
    public bool CanDraw { get; init; }

    /// <summary>The chat model the user wants here but may not use now, so another one stands in; null when there is none. See <see cref="ModelLibrary.FindRefusal"/>.</summary>
    public ModelEntry? LeftOut { get; init; }

    /// <summary>The uncensored model that <see cref="Chat"/> stands in for, because somebody may be under 18; see <see cref="WithUsualChat"/>.</summary>
    public ModelEntry? StandsInFor { get; init; }

    private const string Incomplete = "Setup is not finished: something your characters need is missing. “Check this PC” in Settings brings it.";

    /// <summary>The profile that is used when the user has not chosen one.</summary>
    public const string ProfileId = "talk";

    /// <summary>
    /// Takes the models the character asks for, then those of the profile in use, then the first of each kind. One whose
    /// file or engine is gone is passed over as long as another can do its job.
    /// </summary>
    /// <param name="fits">See <see cref="VoiceSelection.FindModel"/>.</param>
    /// <exception cref="ModelLibraryException">A kind of model is missing; the message says which.</exception>
    public static TalkModels Choose(Character character, ModelLibrary library, Profiles profiles, Func<ModelEntry, bool>? fits = null)
    {
        var entries = InOrder(library, profiles);
        ModelEntry Find(ModelRole role, string name) => Allowed(entries.FirstOrDefault(e => e.Role == role), library)
            ?? throw new ModelLibraryException($"The Model Library has no {name} yet. Add one to start talking.") { Plain = Incomplete, IsMissing = true };

        var first = (character.ModelOverrides.Chat is { } id ? library.Find(id) : null) ?? FindPreferred(library, profiles).FirstOrDefault(e => e.Role == ModelRole.Chat);
        var chat = character.ModelOverrides.Chat is { } wanted && library.Find(wanted) is { Role: ModelRole.Chat } own && library.IsUsable(own) ? own : Find(ModelRole.Chat, "chat model");
        return new TalkModels(
            Find(ModelRole.Stt, "speech recognition model"),
            chat,
            VoiceSelection.FindModel(character.Voice, ListVoices(library, profiles), fits) ?? Find(ModelRole.Tts, "voice"))
        {
            Embedding = entries.FirstOrDefault(e => e.Role == ModelRole.Embedding),
            CanDraw = entries.Any(e => e.Role == ModelRole.Image && library.IsUsable(e)),
            LeftOut = first is not null && library.FindRefusal(first) is not null ? first : null,
        };
    }

    /// <summary>
    /// The same with a usual chat model. An uncensored one turns nothing down: asked for romance as somebody of 15, one of
    /// them agreed, whatever its instructions said. So it never plays where somebody may be under 18.
    /// </summary>
    /// <exception cref="ModelLibraryException">There is no usual chat model.</exception>
    public TalkModels WithUsualChat(ModelLibrary library, Profiles profiles)
    {
        const string None = "It is not clear that everybody in this conversation is 18 or older, and uncensored models are only for adults. Add another chat model on the Models screen, or write their age into “Who they are” on the Characters screen and leave out children who take no part.";
        return !UncensoredModels.Is(Chat) ? this
            : InOrder(library, profiles).FirstOrDefault(e => e.Role == ModelRole.Chat && library.IsUsable(e) && !UncensoredModels.Is(e)) is { } usual ? this with { Chat = usual, StandsInFor = Chat }
            : throw new ModelLibraryException(None) { Plain = None, IsMissing = true };
    }

    /// <summary>
    /// The models for a scene. There is one of each kind, so everybody speaks with the voice model that most of them have,
    /// and the same goes for the chat model.
    /// </summary>
    /// <exception cref="ModelLibraryException">A kind of model is missing; the message says which.</exception>
    public static TalkModels Choose(Cast cast, ModelLibrary library, Profiles profiles, Func<ModelEntry, bool>? fits = null)
    {
        var each = cast.Members.Select(m => Choose(m, library, profiles, fits)).ToList();
        static ModelEntry MostCommon(IEnumerable<ModelEntry> entries) => entries.GroupBy(e => e.Id).MaxBy(g => g.Count())!.First();
        return each[0] with { Chat = MostCommon(each.Select(e => e.Chat)), Voice = MostCommon(each.Select(e => e.Voice)) };
    }

    /// <summary>The voices a character can have, the one everybody uses first. Looks at files, so not for the UI thread.</summary>
    public static IReadOnlyList<ModelEntry> ListVoices(ModelLibrary library, Profiles profiles)
    {
        var voices = InOrder(library, profiles).Where(e => e.Role == ModelRole.Tts).DistinctBy(e => e.Id).ToList();
        return voices.Exists(library.IsUsable) ? voices.FindAll(library.IsUsable) : voices;
    }

    /// <summary>One model for each job, as a character without wishes of its own would use them. Looks at files, so not for the UI thread.</summary>
    public static IReadOnlyList<ModelEntry> ListInUse(ModelLibrary library, Profiles profiles) => [.. InOrder(library, profiles).DistinctBy(e => e.Role)];

    /// <summary>The profile in use, or the one of Setup.</summary>
    public static ModelProfile? FindProfile(Profiles profiles) => profiles.Active ?? profiles.Find(ProfileId);

    /// <summary>The models of the profile in use, then all others; those that cannot be loaded come last, so their error says what is wrong.</summary>
    private static IReadOnlyList<ModelEntry> InOrder(ModelLibrary library, Profiles profiles)
    {
        return [.. FindPreferred(library, profiles).Concat(library.Entries).OrderBy(e => library.IsUsable(e) ? 0 : 1)];
    }

    private static IReadOnlyList<ModelEntry> FindPreferred(ModelLibrary library, Profiles profiles) => FindProfile(profiles) is { } profile ? Profiles.Resolve(profile, library) : [];

    /// <exception cref="ModelLibraryException">The user may not use it now; the message says why.</exception>
    private static ModelEntry? Allowed(ModelEntry? entry, ModelLibrary library) =>
        entry is not null && library.FindRefusal(entry) is { } refusal ? throw new ModelLibraryException(refusal) { Plain = refusal, IsMissing = true } : entry;

    /// <summary>The chat model alone, for work that needs no voice.</summary>
    /// <exception cref="ModelLibraryException">There is none.</exception>
    public static ModelEntry ChooseChat(ModelLibrary library, Profiles profiles) =>
        ChooseOne(ModelRole.Chat, library, profiles) ?? throw new ModelLibraryException("The Model Library has no chat model yet. Add one first.") { Plain = Incomplete, IsMissing = true };

    /// <summary>The model that draws portraits.</summary>
    /// <exception cref="ModelLibraryException">There is none.</exception>
    public static ModelEntry ChooseImage(ModelLibrary library, Profiles profiles) =>
        ChooseOne(ModelRole.Image, library, profiles) ?? throw new ModelLibraryException("There is no image model yet. Add \"Draw portraits\" on the Settings screen, or a model of your own on the Models screen.")
        {
            Plain = "Nothing here can draw yet. Add \"Draw portraits\" on the Settings screen.",
        };

    /// <summary>The model that finds what was said about the same thing; null when there is none, and talking works as before.</summary>
    public static ModelEntry? ChooseEmbedding(ModelLibrary library, Profiles profiles) => ChooseOne(ModelRole.Embedding, library, profiles);

    private static ModelEntry? ChooseOne(ModelRole role, ModelLibrary library, Profiles profiles) =>
        Allowed(InOrder(library, profiles).FirstOrDefault(e => e.Role == role), library);

    /// <summary>True when a conversation can go on as it is.</summary>
    public bool IsSameAs(TalkModels other) =>
        SpeechToText.IsSameAs(other.SpeechToText) && (StandsInFor ?? Chat).IsSameAs(other.StandsInFor ?? other.Chat) && Voice.IsSameAs(other.Voice) && CanDraw == other.CanDraw
        && (Embedding is null ? other.Embedding is null : other.Embedding is not null && Embedding.IsSameAs(other.Embedding));
}
