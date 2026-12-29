using Sarunio.Core.Images;
using Sarunio.Core.Models;

namespace Sarunio.Core.Setup;

/// <summary>A file on the internet that never changes: its size and checksum are known.</summary>
public record RemoteFile
{
    public required Uri Url { get; init; }

    public required long SizeBytes { get; init; }

    public required string Sha256 { get; init; }

    /// <summary>What to call it in front of the user.</summary>
    public string Name { get; init; } = "";

    /// <summary>For a companion: the setting of its model that names it, such as "vae" or "llm"; empty when it is found by its place.</summary>
    public string Setting { get; init; } = "";

    public string FileName => Path.GetFileName(Url.AbsolutePath);
}

/// <summary>A model the app can download when the user asks for it.</summary>
public sealed record StarterModel : RemoteFile
{
    public required string Id { get; init; }

    public required ModelRole Role { get; init; }

    /// <summary>What it is like, for someone who does not know models: a few words without a full stop.</summary>
    public string Plain { get; init; } = "";

    /// <summary>Small files that have to be next to the model.</summary>
    public IReadOnlyList<RemoteFile> Companions { get; init; } = [];

    /// <summary>The model itself, and what it cannot run without.</summary>
    public IEnumerable<RemoteFile> ListFiles() => Companions.Prepend(this);

    /// <summary>What a voice speaks, or a chat model or speech recognition knows well, as two-letter codes. Empty means every language.</summary>
    public IReadOnlyList<string> Languages { get; init; } = [];

    /// <summary>Graphics memory it takes while it runs; 0 for one that runs on the processor, and for chat models, which adapt.</summary>
    public double GpuGb { get; init; }

    public long GpuBytes => (long)(GpuGb * (1L << 30));

    /// <summary>
    /// GPU memory that has to be free for models before an image model is suggested, when that is more than it takes: on a
    /// smaller card it runs, but slowly.
    /// </summary>
    public double MinGpuGb { get; init; }

    public long MinGpuBytes => Math.Max(GpuBytes, (long)(MinGpuGb * (1L << 30)));

    /// <summary>A chat model of which each word needs only a part, so it stays quick when the rest is in RAM.</summary>
    public bool HasExperts { get; init; }

    /// <summary>The engine knows this kind of model, but nobody has used this one in the app yet. The user is told.</summary>
    public bool IsUntried { get; init; }

    /// <summary>It refuses almost nothing, so only those see it who have accepted the terms; see <see cref="Content.UsageTerms"/>.</summary>
    public bool IsUncensored => Content.UncensoredModels.Is(Name) || Content.UncensoredModels.Is(FileName);

    /// <summary>Id of the part whose program runs it. Empty when that comes with the app, or when the model belongs to that part.</summary>
    public string Engine { get; init; } = "";

    /// <summary>How an image model draws best.</summary>
    public ImageSettings? Image { get; init; }

    public string License { get; init; } = "";

    /// <summary>What the licence forbids that people may not expect, as a sentence. Said before the download.</summary>
    public string Terms { get; init; } = "";

    /// <summary>Where the model is described.</summary>
    public Uri? Page { get; init; }

    public bool Speaks(string language) => Languages.Count == 0 || Languages.Contains(language);
}

/// <summary>An archive with files of an optional part.</summary>
public sealed record PartArchive : RemoteFile
{
    /// <summary>For a .zip: which files to take, as paths with wildcards. They all go into one folder.</summary>
    public IReadOnlyList<string> Take { get; init; } = [];

    /// <summary>For a Windows installer file (.msi): the folder in it to take, with everything below.</summary>
    public string Root { get; init; } = "";
}

/// <summary>What a PC needs for an optional part to be of any use.</summary>
public enum PartNeed
{
    Nothing,
    Vulkan,
    Cuda,

    /// <summary>See <see cref="HardwareInfo.Rocm"/>.</summary>
    Rocm,
}

/// <summary>The question in Setup that decides whether a part comes along; see <see cref="SetupAnswers"/>.</summary>
public enum SetupQuestion
{
    /// <summary>None: suggested parts come along without asking.</summary>
    None,
    Pictures,
    Moods,
}

/// <summary>Something the app can do without, which the user can add and remove.</summary>
public sealed record AppPart
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    /// <summary>One sentence for someone who does not know the words of the trade.</summary>
    public required string What { get; init; }

    public required string Why { get; init; }

    public SetupQuestion Asks { get; init; }

    /// <summary>Where it goes, relative to the folder of the app. Empty for a part that is only models.</summary>
    public string Folder { get; init; } = "";

    /// <summary>The file in <see cref="Folder"/> that shows that the part is there.</summary>
    public string Proof { get; init; } = "";

    public PartNeed Needs { get; init; }

    /// <summary>Chosen from the start on PCs it suits.</summary>
    public bool IsSuggested { get; init; }

    /// <summary>Roughly what it takes on the disk.</summary>
    public long UnpackedBytes { get; init; }

    public string License { get; init; } = "";

    public Uri? Page { get; init; }

    /// <summary>Empty for a part that is only models, for an engine that comes with the app.</summary>
    public IReadOnlyList<PartArchive> Archives { get; init; } = [];

    /// <summary>Ids of models that belong to it.</summary>
    public IReadOnlyList<string> Models { get; init; } = [];

    /// <summary>A model to add by itself. It is shown, added and removed the same way as a part that is only models.</summary>
    /// <param name="why">How it would run on this PC.</param>
    /// <param name="engine">The part it cannot run without; see <see cref="StarterCatalog.EngineOf"/>.</param>
    public static AppPart Of(StarterModel model, string why, AppPart? engine = null) => new()
    {
        Id = model.Id, Name = model.Name, What = $"{model.Plain}.", Needs = engine?.Needs ?? PartNeed.Nothing, Why = model.IsUntried ? $"{why} Not tried with Sarunio yet." : why, License = model.License, Page = model.Page, Models = [model.Id],
    };

    /// <summary>It brings no files of its own besides models, so it is there when they are.</summary>
    public bool IsOnlyModels => Archives.Count == 0;
}

/// <summary>Models that work well together on a certain amount of GPU memory.</summary>
public sealed record StarterSet
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string Description { get; init; } = "";

    /// <summary>GPU memory that has to be free for models; 0 also runs without a GPU.</summary>
    public double MinGpuGb { get; init; }

    public long MinGpuBytes => (long)(MinGpuGb * (1L << 30));

    /// <summary>Ids of the models.</summary>
    public required IReadOnlyList<string> Models { get; init; }
}

/// <summary>Models that do the same, to choose from.</summary>
/// <param name="Title">In words for the user.</param>
public sealed record StarterGroup(string Title, IReadOnlyList<StarterModel> Models)
{
    public bool IsVoices => Models is [{ Role: ModelRole.Tts }, ..];

    public bool IsUncensored => Models is [{ IsUncensored: true }, ..];
}

/// <summary>Everything the app can download, read from starter-models.json. No model and no part is named in the code.</summary>
public sealed record StarterCatalog
{
    private const string FileName = "starter-models.json";

    public IReadOnlyList<StarterModel> Models { get; init; } = [];

    /// <summary>The most demanding first.</summary>
    public IReadOnlyList<StarterSet> Sets { get; init; } = [];

    /// <summary>Optional parts of the app itself.</summary>
    public IReadOnlyList<AppPart> Parts { get; init; } = [];

    /// <exception cref="InvalidDataException">The file is missing or has a mistake.</exception>
    public static async Task<StarterCatalog> LoadAsync(string folder, CancellationToken ct = default)
    {
        var path = Path.Combine(folder, FileName);
        var catalog = await JsonStore.LoadAsync<StarterCatalog>(path, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException($"The list of suggested models is missing: {path}");
        var broken = catalog.Sets.Count == 0 ? "has no sets"
            : catalog.Sets.SelectMany(s => s.Models).Concat(catalog.Parts.SelectMany(p => p.Models)).FirstOrDefault(id => catalog.Models.All(m => m.Id != id)) is { } unknown ? $"names the unknown model '{unknown}'"
            : catalog.Models.FirstOrDefault(m => m.Engine.Length > 0 && catalog.EngineOf(m) is null) is { } stranded ? $"has no engine '{stranded.Engine}' for the model '{stranded.Id}'"
            : catalog.ListFiles().FirstOrDefault(f => f.Url.Scheme != Uri.UriSchemeHttps) is { } open ? $"has no https address for {open.FileName}"
            : catalog.Parts.FirstOrDefault(p => !p.IsOnlyModels && (!p.Folder.StartsWith("tools/", StringComparison.Ordinal) || p.Folder.Contains("..", StringComparison.Ordinal)
                || p.Proof.Length == 0)) is { } stray
                ? $"puts the part '{stray.Id}' outside the folder tools"
            : catalog.Parts.FirstOrDefault(p => p.IsOnlyModels && (p.Models.Count == 0 || p.Folder.Length > 0)) is { } empty
                ? $"has the part '{empty.Id}' with neither files nor only models"
            : null;
        return broken is null ? catalog with { Sets = [.. catalog.Sets.OrderByDescending(s => s.MinGpuGb)] } : throw new InvalidDataException($"{path} {broken}.");
    }

    /// <summary>The most demanding set that fits entirely on the GPU, else the smallest.</summary>
    public StarterSet Recommend(MemoryBudget budget) =>
        Sets.FirstOrDefault(s => s.MinGpuBytes <= budget.GpuBytes) ?? Sets[^1];

    /// <summary>What is known about a model in the library; null for one the user found elsewhere.</summary>
    public StarterModel? Find(ModelEntry entry) => Models.FirstOrDefault(m => m.Role == entry.Role && string.Equals(m.FileName, Path.GetFileName(entry.Source.Path), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The same for a model Setup may choose by itself, and so also replace. Null for the others: like one from elsewhere,
    /// they are only there because the user picked them.
    /// </summary>
    public StarterModel? FindSuggested(ModelEntry entry) => Find(entry) is { } known && IsSuggested(known) ? known : null;

    /// <summary>
    /// Whether Setup may choose a model by itself. Not one for the conversation or for hearing that is in no set, and not a
    /// voice that takes graphics memory and belongs to no part: there the user says what it is worth to them.
    /// </summary>
    public bool IsSuggested(StarterModel model) => Sets.Any(s => s.Models.Contains(model.Id))
        || (model.Role is not (ModelRole.Chat or ModelRole.Stt) && (model.GpuGb == 0 || Parts.Any(p => p.Models.Contains(model.Id))));

    /// <summary>The part whose program runs a model; null when that comes with the app.</summary>
    public AppPart? EngineOf(StarterModel model) => Parts.FirstOrDefault(p => !p.IsOnlyModels && (model.Engine.Length > 0 ? p.Id == model.Engine : p.Models.Contains(model.Id)));

    /// <summary>Whether an optional part is only there for its voices. Those are also among <see cref="Groups"/>, each by itself.</summary>
    public bool IsForVoices(AppPart part) => Parts.Contains(part) && part.Models.Count > 0 && ModelsOf(part).All(m => m.Role == ModelRole.Tts);

    public IReadOnlyList<AppPart> EnginesOf(IEnumerable<StarterModel> models) => [.. models.Select(EngineOf).OfType<AppPart>().Distinct()];

    /// <summary>
    /// Everything the user can choose from to talk, listen and speak, the smallest first. Voices for a single language come
    /// last, by that language.
    /// </summary>
    public IReadOnlyList<StarterGroup> Groups
    {
        get
        {
            StarterGroup Of(string title, ModelRole role) => new(title, [.. Models.Where(m => m.Role == role && !m.IsUncensored && !IsForOneLanguage(m)).OrderBy(m => m.SizeBytes)]);
            return
            [
                .. new[]
                {
                    Of("Conversation", ModelRole.Chat), new StarterGroup("Uncensored conversation, only for adults", [.. Models.Where(m => m.IsUncensored).OrderBy(m => m.SizeBytes)]), Of("Understanding what you say", ModelRole.Stt), Of("Voices for several languages", ModelRole.Tts),
                    new StarterGroup("Voices for one language", [.. Models.Where(IsForOneLanguage).OrderBy(m => Speech.Languages.NameOf(m.Languages[0]), StringComparer.Ordinal)]),
                }.Where(g => g.Models.Count > 0),
            ];
        }
    }

    private static bool IsForOneLanguage(StarterModel model) => model is { Role: ModelRole.Tts, Languages.Count: 1 };

    /// <summary>False only for a voice that is known not to speak the language. Whoever adds one of their own knows what it speaks.</summary>
    /// <param name="language">A two-letter code, or "auto" or null when it is not settled.</param>
    public bool MaySpeak(ModelEntry voice, string? language) => language is null or Speech.Languages.Automatic || Find(voice)?.Speaks(language) != false;

    public IReadOnlyList<StarterModel> ModelsOf(StarterSet set) => Find(set.Models);

    /// <summary>Every model that belongs to a part, also those for other PCs; see <see cref="ModelsFor"/>.</summary>
    public IReadOnlyList<StarterModel> ModelsOf(AppPart part) => Find(part.Models);

    /// <summary>
    /// What a part brings to this PC. Its image models all do the same, so only one comes along: the first in the list that
    /// suits the graphics card, else the one that takes the least memory. One that needs no download goes before both.
    /// </summary>
    /// <param name="there">Files that need no download; see <see cref="StarterSetup.FindFiles"/>.</param>
    /// <param name="isSimplest">There is little room on the disk.</param>
    public IReadOnlyList<StarterModel> ModelsFor(AppPart part, MemoryBudget budget, IReadOnlySet<string>? there = null, bool isSimplest = false)
    {
        var all = ModelsOf(part);
        var images = all.Where(m => m.Role == ModelRole.Image).ToList();
        var suitable = images.Where(m => m.MinGpuBytes <= budget.GpuBytes).ToList();
        var image = suitable.Concat(images.Where(m => m.GpuBytes <= budget.GpuBytes)).FirstOrDefault(m => StarterSetup.SizeOf([m], [], there) == 0)
            ?? (isSimplest ? null : suitable.FirstOrDefault()) ?? images.MinBy(m => m.GpuBytes);
        return [.. all.Where(m => m.Role != ModelRole.Image || m == image)];
    }

    /// <summary>Every file the app may download.</summary>
    public IEnumerable<RemoteFile> ListFiles() => Models.SelectMany(m => m.ListFiles()).Concat(Parts.SelectMany(p => p.Archives));

    private IReadOnlyList<StarterModel> Find(IReadOnlyList<string> ids) => [.. ids.Select(id => Models.First(m => m.Id == id))];
}
