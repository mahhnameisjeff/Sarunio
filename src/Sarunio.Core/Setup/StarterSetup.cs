using Sarunio.Core.Characters;
using Sarunio.Core.Models;

namespace Sarunio.Core.Setup;

/// <summary>Gets a fresh copy of the app to the point where the user can talk.</summary>
public static class StarterSetup
{
    /// <summary>The kinds of model a conversation needs.</summary>
    public static IReadOnlyList<ModelRole> NeededRoles { get; } = [ModelRole.Chat, ModelRole.Stt, ModelRole.Tts];

    /// <summary>Kinds of model for which the library has none that can be loaded. Empty when the user can talk.</summary>
    public static IReadOnlyList<ModelRole> FindMissingRoles(ModelLibrary library) =>
        [.. NeededRoles.Where(role => !library.Entries.Any(e => e.Role == role && library.IsUsable(e)))];

    /// <summary>
    /// Downloads models and adds them to the library, then downloads and unpacks parts. Each one counts as soon as it is
    /// there, so nothing is lost when stopped.
    /// </summary>
    /// <param name="folder">Where models go.</param>
    /// <exception cref="IOException">A download failed; the message is for the user.</exception>
    /// <exception cref="ModelLibraryException">A file cannot be used.</exception>
    public static async Task InstallAsync(IReadOnlyList<StarterModel> models, IReadOnlyList<AppPart> parts, ModelLibrary library, PartInstaller installer,
        ModelDownloader downloader, ModelsFolder folder, IProgress<SetupProgress>? progress, CancellationToken ct)
    {
        string? FindProblem() => models.Count > 0 ? folder.FindProblem() : null;
        if (FindProblem() is { } problem)
        {
            throw new IOException(problem);
        }

        try
        {
            await InstallAsync(models, parts, library, installer, downloader, folder.FullPath, progress, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && FindProblem() is not null)
        {
            // Its drive was unplugged meanwhile, which Windows describes in words nobody understands.
            throw new IOException(FindProblem(), e);
        }
    }

    private static async Task InstallAsync(IReadOnlyList<StarterModel> models, IReadOnlyList<AppPart> parts, ModelLibrary library, PartInstaller installer,
        ModelDownloader downloader, string modelFolder, IProgress<SetupProgress>? progress, CancellationToken ct)
    {
        // For everything together, so nobody waits for a large file only to hear that the next one does not fit.
        var total = SizeOf(models, parts);
        var there = FindFiles(models, modelFolder);
        var files = models.SelectMany(m => m.ListFiles()).ToList();
        var needs = NeededSpace(models, parts, there);
        if (FreeSpace.Look(modelFolder, installer.Root).FindShortage(needs with { ModelBytes = needs.ModelBytes - ModelDownloader.MeasureUnfinished(modelFolder, files) }) is { } shortage)
        {
            shortage.Drive.Check(shortage.Bytes);
        }

        foreach (var file in files.Where(f => !there.Contains(f.FileName)))
        {
            ModelDownloader.CheckName(file, modelFolder);
        }

        // Before the first download, so a mistake in the list does not come out after hours.
        var downloaded = await DownloadedFiles.LoadAsync(library.DataFolder, ct).ConfigureAwait(false);
        async Task<string> FetchAsync(RemoteFile file, IProgress<long> bytes)
        {
            // What was there before may be the user's, so it never counts as downloaded.
            var isNew = !File.Exists(Path.Combine(modelFolder, file.FileName));
            var path = await downloader.DownloadAsync(file, modelFolder, bytes, ct).ConfigureAwait(false);
            if (isNew)
            {
                await downloaded.AddAsync(path, CancellationToken.None).ConfigureAwait(false);
            }

            return path;
        }

        long before = 0;
        foreach (var model in models)
        {
            var offset = before;
            var bytes = new Relay<long>(done => progress?.Report(new SetupProgress(model.Id, model.Name, SetupPhase.Downloading, offset + done, total)));
            bytes.Report(0);

            // First, because the model is of no use without them.
            foreach (var companion in model.Companions)
            {
                var start = offset;
                await FetchAsync(companion, new Relay<long>(done => progress?.Report(new SetupProgress(model.Id, model.Name, SetupPhase.Downloading, start + done, total)))).ConfigureAwait(false);
                offset += companion.SizeBytes;
            }

            var path = await FetchAsync(model, bytes).ConfigureAwait(false);
            if (!library.Entries.Any(e => string.Equals(e.Source.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                var entry = await library.AddAsync(path, model.Role, ct: ct).ConfigureAwait(false);
                var named = model.Companions.Where(c => c.Setting.Length > 0).ToList();
                if (model.Image is not null || named.Count > 0)
                {
                    var settings = new Dictionary<string, System.Text.Json.JsonElement>(entry.Settings.EngineSettings ?? []);
                    foreach (var companion in named)
                    {
                        settings[companion.Setting] = System.Text.Json.JsonSerializer.SerializeToElement(Path.GetFullPath(Path.Combine(modelFolder, companion.FileName)));
                    }

                    await library.UpdateAsync(entry with { Image = model.Image ?? entry.Image, Settings = entry.Settings with { EngineSettings = settings } }, ct).ConfigureAwait(false);
                }
            }

            before += SizeOf([model], []);
            progress?.Report(new SetupProgress(model.Id, model.Name, SetupPhase.Done, before, total));
        }

        foreach (var part in parts.Where(p => !p.IsOnlyModels))
        {
            var offset = before;
            progress?.Report(new SetupProgress(part.Id, part.Name, SetupPhase.Downloading, before, total));
            var steps = new Relay<(long Bytes, SetupPhase Phase)>(p => progress?.Report(new SetupProgress(part.Id, part.Name, p.Phase, offset + p.Bytes, total)));
            await installer.InstallAsync(part, downloader, steps, ct).ConfigureAwait(false);
            before += part.Archives.Sum(a => a.SizeBytes);
            progress?.Report(new SetupProgress(part.Id, part.Name, SetupPhase.Done, before, total));
        }
    }

    /// <summary>
    /// Names of the files that lie in the models folder already, for example because the user copied them there. Goes by
    /// name and size, which is quick; the checksum follows when they are added.
    /// </summary>
    public static IReadOnlySet<string> FindFiles(IEnumerable<StarterModel> models, string modelFolder) =>
        models.SelectMany(m => m.ListFiles()).Where(f => new FileInfo(Path.Combine(modelFolder, f.FileName)) is { Exists: true } there && there.Length == f.SizeBytes)
            .Select(f => f.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>What has to be downloaded.</summary>
    /// <param name="there">Files that need no download; see <see cref="FindFiles"/>.</param>
    public static long SizeOf(IEnumerable<StarterModel> models, IEnumerable<AppPart> parts, IReadOnlySet<string>? there = null) =>
        models.SelectMany(m => m.ListFiles()).Where(f => there?.Contains(f.FileName) != true).Sum(f => f.SizeBytes) + parts.Sum(p => p.Archives.Sum(a => a.SizeBytes));

    /// <summary>Room on the disk while it is installed: the archives and what comes out of them are there at the same time.</summary>
    public static SpaceNeeds NeededSpace(IReadOnlyList<StarterModel> models, IReadOnlyList<AppPart> parts, IReadOnlySet<string>? there = null) =>
        new(SizeOf(models, [], there), SizeOf([], parts) + parts.Sum(p => p.UnpackedBytes));

    /// <summary>Whether a part is there: its files, or for a part that is only models, all of them with what they need to run.</summary>
    public static bool IsInstalled(AppPart part, StarterCatalog catalog, ModelLibrary library, PartInstaller installer) => part.IsOnlyModels
        ? catalog.ModelsOf(part) is var models && FindMissingModels(models, library).Count == 0 && FindMissingParts(part, models, catalog, installer).Count == 0
        : installer.IsInstalled(part);

    /// <summary>What still has to be downloaded of a part besides models: its own files, and the engines of its models.</summary>
    /// <param name="models">Those it brings to this PC.</param>
    public static IReadOnlyList<AppPart> FindMissingParts(AppPart part, IEnumerable<StarterModel> models, StarterCatalog catalog, PartInstaller installer) =>
        [.. catalog.EnginesOf(models).Prepend(part).Where(p => !p.IsOnlyModels && !installer.IsInstalled(p)).Distinct()];

    /// <summary>The models that still have to be downloaded. Whoever has an image model needs no second one.</summary>
    public static IReadOnlyList<StarterModel> FindMissingModels(IEnumerable<StarterModel> models, ModelLibrary library) =>
        [.. models.Where(m => !IsCovered(m, library))];

    /// <summary>Whether the library has this model, or for an image model any other, wherever its file is.</summary>
    public static bool IsCovered(StarterModel model, ModelLibrary library) => library.Entries.Any(e => File.Exists(e.Source.Path)
        && (string.Equals(Path.GetFileName(e.Source.Path), model.FileName, StringComparison.OrdinalIgnoreCase) || (model.Role == ModelRole.Image && e.Role == ModelRole.Image)));

    /// <summary>What hearing, the voice and the conversation take besides the chat model; about what the sets of the catalog leave for them.</summary>
    private const long BesideChatBytes = 1900L << 20;

    /// <summary>What Windows and a few other programs need of the RAM.</summary>
    private const long OtherProgramsBytes = 4L << 30;

    /// <summary>A model to add by itself, with what matters before the download.</summary>
    /// <param name="budget">See <see cref="MemoryBudget.ForSetup"/>.</param>
    /// <param name="language">What the user speaks, as a two-letter code, "auto" or null.</param>
    public static AppPart AsPart(StarterModel model, StarterCatalog catalog, MemoryBudget budget, string? language) =>
        AppPart.Of(model, string.Join(' ', new[] { DescribeLanguages(model, language), DescribeFit(model, budget) }.Where(t => t.Length > 0)), catalog.EngineOf(model));

    /// <returns>Empty when it is known for all languages, or for one that its name says.</returns>
    private static string DescribeLanguages(StarterModel model, string? language)
    {
        if (model.Role is not (ModelRole.Stt or ModelRole.Tts) || model.Languages.Count < 2)
        {
            return "";
        }

        var knows = $"{(model.Role == ModelRole.Tts ? "Speaks" : "Understands")} {model.Languages.Count} languages";
        return language is null or "en" or Speech.Languages.Automatic || Speech.Languages.All.All(l => l.Code != language) ? $"{knows}."
            : model.Speaks(language) ? $"{knows}, {Speech.Languages.NameOf(language)} too." : $"{knows}, but not {Speech.Languages.NameOf(language)}.";
    }

    /// <summary>How a model would run on a PC, in words for the user. For a chat model a rough guess, because only its size is known before the download.</summary>
    /// <param name="budget">See <see cref="MemoryBudget.ForSetup"/>.</param>
    public static string DescribeFit(StarterModel model, MemoryBudget budget) => model.Role == ModelRole.Chat ? DescribeChatFit(model, budget)
        : model.GpuBytes == 0 ? "Runs on the processor and takes no graphics memory."
        : model.GpuBytes > budget.GpuBytes ? "Too large for the graphics card of this PC."
        : $"Takes about {Gb(model.GpuBytes)} of graphics memory, which the conversation then has to do without.";

    private static string DescribeChatFit(StarterModel chat, MemoryBudget budget)
    {
        var needed = chat.SizeBytes + BesideChatBytes;
        return needed <= budget.GpuBytes ? "Fits on your graphics card."
            : needed > budget.GpuBytes + budget.RamBytes - OtherProgramsBytes ? "Probably too large for the memory of this PC."
            : budget.GpuBytes < BesideChatBytes ? "Runs without a graphics card, so answers take long."
            : chat.HasExperts ? "Too large for your graphics card alone. A part of it goes to RAM, which makes it somewhat slower."
            : "Too large for your graphics card alone. A part of it goes to RAM, which makes it much slower.";
    }

    /// <summary>A size in words for the user.</summary>
    public static string Gb(long bytes) => bytes < 1L << 30 ? $"{bytes / (double)(1L << 20):F0} MB" : $"{bytes / (double)(1L << 30):F1} GB";

    /// <summary>Copies the characters that come with the app, once and only when there are none yet.</summary>
    public static async Task AddCharactersAsync(string starterFolder, string dataFolder, CancellationToken ct = default)
    {
        if ((await AppSettings.LoadAsync(dataFolder, ct).ConfigureAwait(false)).HasStarterCharacters)
        {
            return;
        }

        var (source, target) = (new CharacterStore(starterFolder), new CharacterStore(dataFolder));
        foreach (var id in target.ListIds().Count > 0 ? [] : source.ListIds())
        {
            if (await source.LoadAsync(id, ct).ConfigureAwait(false) is { } character)
            {
                await target.SaveAsync(character, ct).ConfigureAwait(false);
                if (source.FindPortrait(id) is { } portrait)
                {
                    await target.SavePortraitAsync(id, await File.ReadAllBytesAsync(portrait, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                }
            }
        }

        await AppSettings.UpdateAsync(dataFolder, s => s with { HasStarterCharacters = true }, ct).ConfigureAwait(false);
    }

    /// <summary>Reports at once; the usual class would go through the thread pool and mix up the order.</summary>
    private sealed class Relay<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
