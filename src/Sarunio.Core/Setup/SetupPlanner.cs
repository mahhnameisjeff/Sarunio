using Sarunio.Core.Models;
using Sarunio.Core.Speech;

namespace Sarunio.Core.Setup;

/// <summary>What the user says about themselves, in place of choosing models.</summary>
/// <param name="Language">What they speak, as a two-letter code.</param>
/// <param name="WantsPictures">Characters have faces, and scenes can be drawn.</param>
/// <param name="WantsMoods">Voices sound happy, annoyed or whispering, instead of always the same.</param>
public sealed record SetupAnswers(string Language, bool WantsPictures = false, bool WantsMoods = false);

/// <summary>What is on this PC already.</summary>
/// <param name="Models">Ids of the models in the catalog that need no download; see <see cref="StarterSetup.IsCovered"/>.</param>
/// <param name="Parts">Ids of the parts that are there.</param>
/// <param name="HasOwnVoice">The user added a voice the catalog does not know. They know best what it speaks.</param>
/// <param name="Files">Files in the models folder that only have to be added; see <see cref="StarterSetup.FindFiles"/>.</param>
public sealed record SetupState(IReadOnlyList<ModelRole> MissingRoles, IReadOnlySet<string> Models, IReadOnlySet<string> Parts, bool HasOwnVoice, IReadOnlySet<string>? Files = null)
{
    public static SetupState Fresh { get; } = new(StarterSetup.NeededRoles, new HashSet<string>(), new HashSet<string>(), false);

    /// <summary>Looks at files, so not for the UI thread.</summary>
    public static SetupState Look(StarterCatalog catalog, ModelLibrary library, PartInstaller installer, string modelFolder) => new(
        StarterSetup.FindMissingRoles(library),
        catalog.Models.Where(m => StarterSetup.IsCovered(m, library)).Select(m => m.Id).ToHashSet(),
        catalog.Parts.Where(p => StarterSetup.IsInstalled(p, catalog, library, installer)).Select(p => p.Id).ToHashSet(),
        library.Entries.Any(e => e.Role == ModelRole.Tts && library.IsUsable(e) && catalog.Find(e) is null),
        StarterSetup.FindFiles(catalog.Models, modelFolder));
}

/// <summary>One thing a plan brings, in words for someone who knows nothing about models.</summary>
/// <param name="SizeBytes">What has to be downloaded for it; 0 when its files are there and only have to be added.</param>
/// <param name="Ids">The models and parts it consists of.</param>
/// <param name="Role">What it does; null for something a conversation works without.</param>
public sealed record PlannedItem(string Title, string Text, long SizeBytes, IReadOnlyList<string> Ids, ModelRole? Role = null);

/// <summary>What to download for the user's answers. Empty when everything is there.</summary>
/// <param name="Models">In the order they are added, so the first of a kind is the one that is used.</param>
/// <param name="VoiceProblem">Why no voice speaks the user's language; null when one does.</param>
public sealed record SetupPlan(IReadOnlyList<StarterModel> Models, IReadOnlyList<AppPart> Parts, IReadOnlyList<PlannedItem> Items, string? VoiceProblem);

/// <summary>
/// Turns a few answers and the hardware into models and parts that work well together. It names no model: what it knows
/// about them is in the catalog.
/// </summary>
public sealed class SetupPlanner(StarterCatalog catalog, HardwareInfo hardware, SetupState state)
{
    /// <summary>What a conversation takes on the graphics card besides the models.</summary>
    private const long ConversationBytes = 512L << 20;

    private readonly long _gpuBytes = MemoryBudget.ForSetup(hardware).GpuBytes;

    public bool HasPictures => IsThere(SetupQuestion.Pictures);

    public bool HasMoods => IsThere(SetupQuestion.Moods);

    /// <summary>Its program and a model for it, because the large files may have been deleted, and then the user decides again.</summary>
    private bool IsThere(SetupQuestion question) => PartFor(question) is { } part
        && catalog.ModelsOf(part).Any(m => HasEngineOf(m) && (state.Models.Contains(m.Id) || (state.Files is not null && StarterSetup.SizeOf([m], [], state.Files) == 0)));

    private bool HasEngineOf(StarterModel model) => catalog.EngineOf(model) is not { } engine || state.Parts.Contains(engine.Id);

    /// <summary>Whether a model is one of the voices with moods.</summary>
    public bool HasMoodsOf(ModelEntry voice) => catalog.Find(voice) is { } known && HasMoodsOf(known);

    /// <returns>Why this PC cannot draw pictures, in words for the user; null when it can.</returns>
    public string? ExplainNoPictures() => PartFor(SetupQuestion.Pictures) is not { } part ? "There is nothing that draws pictures in this version."
        : PartInstaller.ExplainUnsuitable(part, hardware)
            ?? (ModelsFor(part).Any(m => m.GpuBytes > _gpuBytes) ? "Needs a stronger graphics card." : null);

    /// <returns>Why there are no voices with moods here, in words for the user; null when there are.</returns>
    public string? ExplainNoMoods(string language) => PartFor(SetupQuestion.Moods) is not { } part ? "There are no such voices in this version."
        : PartInstaller.ExplainUnsuitable(part, hardware)
            ?? (FindVoice(part, language) is not { } voice ? $"They do not speak {Languages.NameOf(language)} yet."
            : catalog.Sets.Where(s => s.MinGpuGb > 0).All(s => s.MinGpuBytes > _gpuBytes - voice.GpuBytes) ? "They need a stronger graphics card."
            : null);

    /// <summary>The best of what is on this PC already: one model for each thing a conversation needs.</summary>
    /// <param name="usable">Models that can be loaded; see <see cref="ModelLibrary.IsUsable"/>.</param>
    /// <param name="inUse">Those used so far. One the user has found or picked themselves stays.</param>
    public IReadOnlyList<ModelEntry> Choose(SetupAnswers answers, IReadOnlyList<ModelEntry> usable, IReadOnlyList<ModelEntry> inUse)
    {
        ModelEntry? Own(ModelRole role) => usable.FirstOrDefault(e => e.Role == role && catalog.FindSuggested(e) is null && inUse.Any(u => u.Id == e.Id));
        ModelEntry? FirstOf(IEnumerable<StarterModel> wanted) => wanted.Select(m => usable.FirstOrDefault(e => catalog.Find(e) == m)).FirstOrDefault(e => e is not null);
        ModelEntry? Any(ModelRole role) => usable.FirstOrDefault(e => e.Role == role);

        // What nobody has tried comes last, and so does what only the user can have picked.
        var voices = catalog.Models.Where(m => m.Role == ModelRole.Tts && m.Speaks(answers.Language)).OrderBy(m => catalog.IsSuggested(m) ? 0 : 1).ThenBy(m => m.IsUntried ? 1 : 0).ToList();
        var voice = (answers.WantsMoods && ExplainNoMoods(answers.Language) is null ? FirstOf(voices.Where(HasMoodsOf)) : null)
            ?? Own(ModelRole.Tts) ?? FirstOf(voices.Where(v => !HasMoodsOf(v) && catalog.IsSuggested(v))) ?? FirstOf(voices.Where(v => v.GpuBytes < _gpuBytes))
            ?? usable.FirstOrDefault(e => e.Role == ModelRole.Tts && (catalog.Find(e) is not { } known || !HasMoodsOf(known))) ?? Any(ModelRole.Tts);
        var voiceBytes = voice is null ? 0 : catalog.Find(voice)?.GpuBytes ?? 0;

        // The best that fits, then simpler ones, and one that is too large only when there is nothing else.
        var best = catalog.Recommend(new MemoryBudget(_gpuBytes - voiceBytes, 0));
        var chat = Own(ModelRole.Chat)
            ?? FirstOf(catalog.Sets.SkipWhile(s => s != best).Concat(catalog.Sets.TakeWhile(s => s != best).Reverse()).Select(ChatOf)) ?? Any(ModelRole.Chat);
        var hearing = catalog.Models.Where(m => m.Role == ModelRole.Stt).OrderBy(m => m.Speaks(answers.Language) ? 0 : 1).ThenBy(m => catalog.IsSuggested(m) ? 0 : 1);
        var ears = Own(ModelRole.Stt)
            ?? FirstOf(hearing.Prepend(ChooseHearing(best, chat is null ? ChatOf(best) : catalog.Find(chat) ?? ChatOf(best), answers.Language, voiceBytes))) ?? Any(ModelRole.Stt);
        return [.. new[] { chat, ears, voice }.OfType<ModelEntry>()];
    }

    /// <summary>Whether one chat model needs a weaker graphics card than another. False when one of them is not in a set.</summary>
    public bool IsSimpler(StarterModel chat, StarterModel other)
    {
        int RankOf(StarterModel model) => catalog.Sets.TakeWhile(s => ChatOf(s) != model).Count();
        return RankOf(chat) < catalog.Sets.Count && RankOf(chat) > RankOf(other);
    }

    /// <param name="freeSpace">Null when it does not matter.</param>
    /// <param name="renewed">What is there, but should be replaced when there is something that suits this PC better.</param>
    /// <returns>The best that fits. When not even the smallest fits on the disk, that is what comes back.</returns>
    public SetupPlan Plan(SetupAnswers answers, FreeSpace? freeSpace = null, IReadOnlyCollection<ModelRole>? renewed = null)
    {
        var (voice, problem) = ChooseVoice(answers);
        var voiceBytes = (voice ?? FindVoiceInUse(answers.Language))?.GpuBytes ?? 0;
        var best = catalog.Recommend(new MemoryBudget(_gpuBytes - voiceBytes, 0));
        SetupPlan? plan = null;

        // With little room, a simpler image model comes before a simpler conversation.
        foreach (var (set, hasSimplestPictures) in catalog.Sets.SkipWhile(s => s != best).Select(s => (s, true)).Prepend((best, false)))
        {
            plan = Build(answers, set, hasSimplestPictures, voice, voiceBytes, problem, set != best, [.. state.MissingRoles, .. renewed ?? []]);

            // A smaller model only helps on the drive the models go to.
            if (freeSpace?.FindShortage(StarterSetup.NeededSpace(plan.Models, plan.Parts, state.Files)) is not { } shortage || shortage.Drive != freeSpace.Models)
            {
                break;
            }
        }

        return plan!;
    }

    private SetupPlan Build(SetupAnswers answers, StarterSet set, bool hasSimplestPictures, StarterModel? voice, long voiceBytes, string? voiceProblem, bool isSmallerForDisk, IReadOnlyCollection<ModelRole> wantedRoles)
    {
        var (models, parts, items) = (new List<StarterModel>(), new List<AppPart>(), new List<PlannedItem>());
        var language = Languages.NameOf(answers.Language);

        void Add(string title, string text, IReadOnlyList<StarterModel> wanted, AppPart? part = null, ModelRole? role = null)
        {
            var added = wanted.Distinct().Where(m => !state.Models.Contains(m.Id) && !models.Contains(m)).ToList();
            var with = new[] { part }.OfType<AppPart>().Concat(catalog.EnginesOf(wanted)).Distinct().Where(p => !state.Parts.Contains(p.Id) && !parts.Contains(p)).ToList();
            if (added.Count + with.Count > 0)
            {
                models.AddRange(added);
                parts.AddRange(with);
                items.Add(new PlannedItem(title, text, StarterSetup.SizeOf(added, with, state.Files), [.. added.Select(m => m.Id), .. with.Select(p => p.Id)], role));
            }
        }

        var chat = ChatOf(set);
        if (wantedRoles.Contains(ModelRole.Chat))
        {
            Add(PlainWords.TitleOf(ModelRole.Chat), (isSmallerForDisk ? "A simpler one, because there is little room on the disk."
                : set != catalog.Recommend(new MemoryBudget(_gpuBytes, 0)) ? "A little simpler than this PC could run, because the voice needs a part of the graphics card."
                : set.MinGpuGb == 0 ? "The smallest one, because this PC has no strong graphics card."
                : "The best one that runs smoothly on this PC.") + (chat.Speaks(answers.Language) ? "" : $" It may make many mistakes in {language}."), [chat], role: ModelRole.Chat);
        }

        if (wantedRoles.Contains(ModelRole.Stt))
        {
            var ears = ChooseHearing(set, chat, answers.Language, voiceBytes);
            Add(PlainWords.TitleOf(ModelRole.Stt), ears.Speaks(answers.Language) ? $"Understands you when you speak {language}."
                : $"Understands {language}, but may often mishear words. Better hearing needs a stronger graphics card.", [ears], role: ModelRole.Stt);
        }

        if (voice is not null)
        {
            var moods = HasMoodsOf(voice) ? PartFor(SetupQuestion.Moods) : null;
            Add(PlainWords.TitleOf(ModelRole.Tts), voiceProblem is not null ? "Speaks English."
                : moods is not null ? $"Speaks {language}, in the mood of each answer. You can also describe a voice for each character."
                : $"Speaks {language}.{(voice.IsUntried ? " Nobody has tried this voice with Sarunio yet." : "")}", moods is null ? [voice] : [voice, .. catalog.ModelsOf(moods)], moods, ModelRole.Tts);
        }

        if (answers.WantsPictures && ExplainNoPictures() is null && PartFor(SetupQuestion.Pictures) is { } pictures)
        {
            var wanted = ModelsFor(pictures, hasSimplestPictures);
            var terms = wanted.Where(m => !state.Models.Contains(m.Id)).Select(m => m.Terms).FirstOrDefault(t => t.Length > 0);
            Add(PlainWords.TitleOf(ModelRole.Image), $"Draws faces for your characters, and scenes from your conversations.{(terms is null ? "" : $" {terms}")}",
                wanted, pictures, ModelRole.Image);
        }

        foreach (var part in catalog.Parts.Where(p => p is { IsSuggested: true, Asks: SetupQuestion.None } && PartInstaller.ExplainUnsuitable(p, hardware) is null))
        {
            // The first sentence says what it does; the others are about memory and speed.
            Add(part.Name, $"{part.Why.Split(". ")[0].TrimEnd('.')}.", catalog.ModelsOf(part), part);
        }

        return new SetupPlan(models, parts, items, voiceProblem);
    }

    /// <returns>The voice to add, or null when one that speaks the language is there; and the problem when none does.</returns>
    private (StarterModel? Voice, string? Problem) ChooseVoice(SetupAnswers answers)
    {
        var part = PartFor(SetupQuestion.Moods);
        var moods = part is null ? null : FindVoice(part, answers.Language);
        if (answers.WantsMoods && ExplainNoMoods(answers.Language) is null)
        {
            return (moods, null);
        }

        if (!state.MissingRoles.Contains(ModelRole.Tts) && (state.HasOwnVoice || FindVoiceInUse(answers.Language) is not null))
        {
            return (null, null);
        }

        var plain = catalog.Models.Where(v => v.Role == ModelRole.Tts && v.Speaks(answers.Language) && catalog.IsSuggested(v) && !HasMoodsOf(v)
            && (catalog.EngineOf(v) is not { } engine || PartInstaller.ExplainUnsuitable(engine, hardware) is null)).ToList();
        if (plain.Find(v => !v.IsUntried) is { } tried)
        {
            return (tried, null);
        }

        // Better with a simpler chat model than in the wrong language.
        var smallest = catalog.ModelsOf(catalog.Sets[^1]).Where(m => m.Role != ModelRole.Tts).Sum(m => m.SizeBytes);
        if (moods is not null && PartInstaller.ExplainUnsuitable(part!, hardware) is null && moods.GpuBytes + smallest + ConversationBytes <= _gpuBytes)
        {
            return (moods, null);
        }

        if (plain.Count > 0)
        {
            return (plain[0], null);
        }

        var name = Languages.NameOf(answers.Language);
        var problem = moods is null
            ? $"There is no voice for {name} yet. Characters answer in {name}, but with an English voice, which sounds wrong. You can read along, or talk in English instead."
            : $"The voice for {name} needs a stronger graphics card. Characters answer in {name}, but with an English voice, which sounds wrong. You can read along, or talk in English instead.";
        return (state.MissingRoles.Contains(ModelRole.Tts) ? catalog.ModelsOf(catalog.Sets[^1]).First(m => m.Role == ModelRole.Tts) : null, problem);
    }

    /// <summary>The set's own, or a better one for a language that one hears badly, when it fits next to the others.</summary>
    private StarterModel ChooseHearing(StarterSet set, StarterModel chat, string language, long voiceBytes)
    {
        var own = catalog.ModelsOf(set).First(m => m.Role == ModelRole.Stt);
        return own.Speaks(language) ? own
            : catalog.Models.FirstOrDefault(m => m.Role == ModelRole.Stt && catalog.IsSuggested(m) && m.Speaks(language) && chat.SizeBytes + m.GpuBytes + voiceBytes + ConversationBytes <= _gpuBytes) ?? own;
    }

    /// <summary>A voice that is there with its engine and speaks the language, one without moods first.</summary>
    private StarterModel? FindVoiceInUse(string language) => catalog.Models
        .Where(m => m.Role == ModelRole.Tts && m.Speaks(language) && state.Models.Contains(m.Id) && HasEngineOf(m))
        .MinBy(m => HasMoodsOf(m) ? 1 : 0);

    private bool HasMoodsOf(StarterModel voice) => PartFor(SetupQuestion.Moods)?.Models.Contains(voice.Id) == true;

    private StarterModel ChatOf(StarterSet set) => catalog.ModelsOf(set).First(m => m.Role == ModelRole.Chat);

    private IReadOnlyList<StarterModel> ModelsFor(AppPart part, bool isSimplest = false) => catalog.ModelsFor(part, new MemoryBudget(_gpuBytes, 0), state.Files, isSimplest);

    private AppPart? PartFor(SetupQuestion question) => catalog.Parts.FirstOrDefault(p => p.Asks == question);

    private StarterModel? FindVoice(AppPart part, string language) => catalog.ModelsOf(part).FirstOrDefault(m => m.Role == ModelRole.Tts && m.Speaks(language));
}
