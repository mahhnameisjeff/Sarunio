using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Models;
using Sarunio.Core.Speech;

namespace Sarunio.Core.Setup;

/// <summary>Where the user can do something about <see cref="SetupNews"/>.</summary>
public enum NewsAction
{
    None,
    OpenSetup,
    OpenModels,
}

/// <summary>What has changed since the last time, in one sentence for the user.</summary>
public sealed record SetupNews(string Text, NewsAction Action)
{
    /// <summary>Comes with every review until it is solved, so whoever has closed it does not want to see it again right away.</summary>
    public bool IsLasting { get; init; }
}

/// <param name="IsAutomatic">Setup chose the models in use, so remarks about single models are of no help to the user.</param>
/// <param name="News">Null when there is nothing to say.</param>
public sealed record SetupReview(bool IsAutomatic, SetupNews? News)
{
    public static SetupReview Nothing { get; } = new(false, null);

    /// <summary>Whether a voice speaks the language of the conversation; null when that cannot be told.</summary>
    public Func<ModelEntry, bool>? Fits { get; init; }

    /// <summary>Some characters speak with another voice from now on.</summary>
    public bool HasChangedCharacters { get; init; }
}

/// <summary>
/// Keeps right what Setup has chosen. Looks at what is on this PC and uses the best of it, without the internet; what
/// would need a download is only offered. A profile the user has made or changed is left alone.
/// </summary>
/// <param name="folder">Where downloaded models go.</param>
/// <param name="freeSpace">Null when it does not matter.</param>
public sealed class SetupKeeper(string dataFolder, ModelsFolder folder, StarterCatalog catalog, PartInstaller installer, HardwareInfo hardware, FreeSpace? freeSpace)
{
    /// <summary>Keeps the answers for later starts, and goes by them. The first time, it also makes the profile with the best models there are.</summary>
    /// <param name="isAutomatic">False when the user chose the models. A new profile is then theirs from the start.</param>
    public async Task RememberAsync(SetupAnswers answers, bool isAutomatic, ModelLibrary library, CancellationToken ct = default)
    {
        var profiles = await Profiles.LoadAsync(dataFolder, ct).ConfigureAwait(false);
        var before = (await AppSettings.LoadAsync(dataFolder, ct).ConfigureAwait(false)).Setup;
        IReadOnlyList<string> own = [];
        if (profiles.All.Count == 0)
        {
            var planner = new SetupPlanner(catalog, hardware, SetupState.Look(catalog, library, installer, folder.FullPath));
            var usable = library.Entries.Where(library.IsUsable).ToList();
            var chosen = planner.Choose(answers, usable, usable);
            await SaveProfileAsync(profiles, chosen, ct).ConfigureAwait(false);
            own = isAutomatic ? [.. chosen.Select(e => e.Id)] : [];
        }
        else if (TalkModels.FindProfile(profiles) is { } profile && IsOwn(profile, before, library))
        {
            own = before?.Models ?? [.. profile.Models.Select(m => m.Id)];
        }

        await AppSettings.UpdateAsync(dataFolder, s => s with
        {
            Setup = new SetupMemory
            {
                Language = answers.Language,
                WantsPictures = answers.WantsPictures,
                WantsMoods = answers.WantsMoods,
                Models = own,
                Gone = before?.Gone ?? [],
            },

            // Whoever chooses in Setup wants to see the models later too.
            ChoosesModels = s.ChoosesModels || !isAutomatic,
        }, ct).ConfigureAwait(false);

        // Whatever it finds is no news: the user has just decided it.
        await ReviewAsync(library, ct).ConfigureAwait(false);
    }

    /// <summary>Whether Setup may choose the models, because the user has left them to it. Looks at files.</summary>
    public async Task<bool> IsAutomaticAsync(ModelLibrary library, CancellationToken ct = default) => IsOwn(
        TalkModels.FindProfile(await Profiles.LoadAsync(dataFolder, ct).ConfigureAwait(false)), (await AppSettings.LoadAsync(dataFolder, ct).ConfigureAwait(false)).Setup, library);

    /// <summary>What Setup may offer something better for: not where the user has a model of their own.</summary>
    public async Task<IReadOnlyList<ModelRole>> FindReplaceableAsync(ModelLibrary library, CancellationToken ct = default)
    {
        var profile = TalkModels.FindProfile(await Profiles.LoadAsync(dataFolder, ct).ConfigureAwait(false));
        return await IsAutomaticAsync(library, ct).ConfigureAwait(false) ? Replaceable(Profiles.Resolve(profile!, library)) : [];
    }

    private IReadOnlyList<ModelRole> Replaceable(IEnumerable<ModelEntry> inUse) => [.. inUse.Where(e => catalog.FindSuggested(e) is not null).Select(e => e.Role)];

    /// <summary>A part was added or removed on purpose, which is another answer to the question it belongs to.</summary>
    public static Task ChangeAnswerAsync(string dataFolder, SetupQuestion question, bool isWanted, CancellationToken ct = default) =>
        AppSettings.UpdateAsync(dataFolder, s => s with { Setup = s.Setup?.With(question, isWanted) }, ct);

    /// <summary>Uses the best of what is here now. Quick enough for every time the chat opens, but not for the UI thread.</summary>
    public async Task<SetupReview> ReviewAsync(ModelLibrary library, CancellationToken ct = default)
    {
        var settings = await AppSettings.LoadAsync(dataFolder, ct).ConfigureAwait(false);
        var profiles = await Profiles.LoadAsync(dataFolder, ct).ConfigureAwait(false);
        var (memory, profile) = (settings.Setup, TalkModels.FindProfile(profiles));
        var review = new SetupReview(IsOwn(profile, memory, library), null) { Fits = e => catalog.MaySpeak(e, settings.Language) };
        var state = SetupState.Look(catalog, library, installer, folder.FullPath);
        if (state.MissingRoles.Count > 0)
        {
            // Nobody can talk like this, and Setup says what to do. Afterwards there is something to compare.
            return review;
        }

        var planner = new SetupPlanner(catalog, hardware, state);
        var usable = library.Entries.Where(library.IsUsable).ToList();
        var inUse = profile is null ? [] : Profiles.Resolve(profile, library);
        var language = Languages.All.Any(l => l.Code == settings.Language && l.Code != Languages.Automatic) ? settings.Language!
            : memory is { Language.Length: > 0 } ? memory.Language : "en";
        var answers = memory is null ? new SetupAnswers(language, planner.HasPictures, inUse.Any(planner.HasMoodsOf))
            : new SetupAnswers(language, memory.WantsPictures, memory.WantsMoods);
        var gone = (profile?.Models ?? []).Select(m => m.Id)
            .Where(id => !usable.Any(e => e.Id == id) && (library.Find(id) is not { } entry || (StarterSetup.NeededRoles.Contains(entry.Role) && library.FindRefusal(entry) is null))).ToList();

        if (gone.Any(id => folder.Holds(library.Find(id)?.Source.Path)) && folder.FindProblem() is { } problem)
        {
            // Everything is most likely still on that drive. Others help out meanwhile, but nothing is changed for good.
            return review with { News = new(problem, NewsAction.OpenSetup) { IsLasting = true } };
        }

        var (chosen, isChanged) = (new List<ModelEntry>(), false);
        if (review.IsAutomatic)
        {
            chosen.AddRange(planner.Choose(answers, usable, inUse));
            isChanged = !chosen.Select(e => e.Id).SequenceEqual(profile!.Models.Select(m => m.Id));
            if (isChanged)
            {
                await SaveProfileAsync(profiles, chosen, ct).ConfigureAwait(false);
                review = review with { HasChangedCharacters = await ChangeVoicesAsync(
                    inUse.FirstOrDefault(e => e.Role == ModelRole.Tts && usable.Any(u => u.Id == e.Id)), chosen.Find(e => e.Role == ModelRole.Tts), language, ct).ConfigureAwait(false) };
            }
        }

        var note = HardwareNote.Of(hardware);
        var updated = new SetupMemory
        {
            Language = language,
            WantsPictures = answers.WantsPictures,
            WantsMoods = answers.WantsMoods,
            Hardware = note,
            Models = review.IsAutomatic ? [.. chosen.Select(e => e.Id)] : [],
            Gone = review.IsAutomatic ? [] : gone,
        };
        if (!updated.IsSameAs(memory))
        {
            await AppSettings.UpdateAsync(dataFolder, s => s with { Setup = updated }, ct).ConfigureAwait(false);
        }

        var isOtherPc = memory?.Hardware is { } before && before != note;
        var isOtherLanguage = memory is { Language.Length: > 0 } && memory.Language != language;
        return review with
        {
            News = !review.IsAutomatic ? gone.Except(memory?.Gone ?? []).FirstOrDefault() is { } id
                        ? settings.ChoosesModels ? DescribeGone(library.Find(id)?.Source.Path ?? id) : DescribeGone([library.Find(id)?.Role], planner.Plan(answers, freeSpace))
                    : isOtherLanguage ? DescribeLanguage(planner.Plan(answers, freeSpace), language) : null
                : gone.Count == 0 && !isOtherPc && !isOtherLanguage ? null
                : planner.Plan(answers, freeSpace, Replaceable(chosen)) is var plan && gone.Count > 0
                    ? DescribeGone([.. gone.Select(g => library.Find(g)?.Role)], plan)
                : (isOtherPc ? DescribePc(planner, plan, chosen, isChanged) : null) ?? (isOtherLanguage ? DescribeLanguage(plan, language) : null),
        };
    }

    /// <summary>Whether the profile is the one Setup has made, and nobody has changed it since.</summary>
    private bool IsOwn(ModelProfile? profile, SetupMemory? memory, ModelLibrary library)
    {
        if (profile is not { Id: TalkModels.ProfileId, Models.Count: > 0 } || profile.Models.Any(m => m.ContextSize is not null))
        {
            return false;
        }

        // Before the answers were kept, Setup took the first model of each kind.
        return memory is not null ? profile.Models.All(m => memory.Models.Contains(m.Id))
            : profile.Models.Select(m => m.Id).SequenceEqual(StarterSetup.NeededRoles.Select(role => library.Entries.FirstOrDefault(e => e.Role == role)?.Id))
                && profile.Models.All(m => catalog.FindSuggested(library.Find(m.Id)!) is not null);
    }

    private static Task SaveProfileAsync(Profiles profiles, IEnumerable<ModelEntry> models, CancellationToken ct) => profiles.SaveAsync(
        (profiles.Find(TalkModels.ProfileId) ?? new ModelProfile { Id = TalkModels.ProfileId, Name = "Talk" }) with { Models = [.. models.Select(m => new ProfileModel(m.Id))] }, ct);

    /// <summary>
    /// Whoever speaks with the voice everybody had gets the new one too. Not for another language: that is decided for
    /// each conversation, so everyone has their voice back when the user returns to the first one.
    /// </summary>
    /// <returns>True when a character was changed.</returns>
    private async Task<bool> ChangeVoicesAsync(ModelEntry? before, ModelEntry? after, string language, CancellationToken ct)
    {
        if (before is null || after is null || before.Id == after.Id || !catalog.MaySpeak(before, language) || !catalog.MaySpeak(after, language))
        {
            return false;
        }

        var (store, hasChanged) = (new CharacterStore(dataFolder), false);
        foreach (var id in store.ListIds())
        {
            Character? character = null;
            try
            {
                character = await store.LoadAsync(id, ct).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                // The Characters screen says what is wrong with it.
            }

            // Not every engine can speak with a voice that was made for one character.
            if (character?.Voice is { } voice && voice.VoiceId != OwnVoice.Id
                && (voice.ModelId == before.Id || (voice.ModelId is null && string.Equals(voice.Engine, before.Backend, StringComparison.OrdinalIgnoreCase))))
            {
                await store.SaveAsync(character with { Voice = voice with { ModelId = after.Id, Engine = after.Backend } }, ct).ConfigureAwait(false);
                hasChanged = true;
            }
        }

        return hasChanged;
    }

    /// <summary>For a profile of the user, who knows the models by name.</summary>
    private static SetupNews DescribeGone(string path) =>
        new($"“{Path.GetFileNameWithoutExtension(path)}” cannot be used any more, so your characters use another model until you choose one.", NewsAction.OpenModels);

    private static SetupNews DescribeGone(IReadOnlyList<ModelRole?> roles, SetupPlan plan) => new(
        roles switch
        {
            [ModelRole.Chat] => "A file for the conversation is gone, so your characters answer with another one from this PC.",
            [ModelRole.Stt] => "The file that understands your voice is gone, so another one from this PC does it now.",
            [ModelRole.Tts] => "The voice your characters had is gone, so they speak with another one from this PC.",
            _ => "Some files are gone, so your characters use others from this PC.",
        },
        NeededItems(plan).Any() ? NewsAction.OpenSetup : NewsAction.None);

    private SetupNews? DescribePc(SetupPlanner planner, SetupPlan plan, List<ModelEntry> chosen, bool isChanged)
    {
        var used = chosen.Find(e => e.Role == ModelRole.Chat) is { } entry ? catalog.Find(entry) : null;
        return plan.Models.FirstOrDefault(m => m.Role == ModelRole.Chat) is { } offered && used is not null
            ? new(planner.IsSimpler(offered, used)
                ? $"Your characters may answer slowly on this PC, but Setup has something quicker for it ({DescribeSize(plan)})."
                : $"This PC can run better conversations now ({DescribeSize(plan)}).", NewsAction.OpenSetup)
            : isChanged ? new("This PC has changed, so your characters now use what runs best on it.", NewsAction.None) : null;
    }

    private static SetupNews? DescribeLanguage(SetupPlan plan, string language) =>
        plan.Items.Any(i => i.Role == ModelRole.Tts) ? new($"Your characters need another voice to speak {Languages.NameOf(language)} ({DescribeSize(plan)}).", NewsAction.OpenSetup)
            : plan.Items.Any(i => i.Role == ModelRole.Stt) ? new($"Your characters can understand {Languages.NameOf(language)} better ({DescribeSize(plan)}).", NewsAction.OpenSetup) : null;

    private static IEnumerable<PlannedItem> NeededItems(SetupPlan plan) => plan.Items.Where(i => i.Role is { } role && StarterSetup.NeededRoles.Contains(role));

    private static string DescribeSize(SetupPlan plan) =>
        NeededItems(plan).Sum(i => i.SizeBytes) is > 0 and var bytes ? $"a download of {StarterSetup.Gb(bytes)}" : "the files for it are here already";
}
