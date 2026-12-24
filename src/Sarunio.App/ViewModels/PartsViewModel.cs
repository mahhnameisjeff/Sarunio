using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.App.Services;
using Sarunio.Core;
using Sarunio.Core.Conversation;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;

namespace Sarunio.App.ViewModels;

/// <summary>One optional part of the app: what it is, why one would want it, and whether it is there.</summary>
/// <param name="missingModels">Models that come with it and are not there yet.</param>
/// <param name="reason">Why it is of no use on this PC; null when it is.</param>
/// <param name="chosen">Called when the user ticks or clears it.</param>
/// <param name="there">Files that need no download.</param>
public sealed partial class PartItemViewModel(
    AppPart part, IReadOnlyList<StarterModel> missingModels, bool isInstalled, string? reason, Action? chosen = null, IReadOnlySet<string>? there = null) : ObservableObject
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;

    public AppPart Part => part;

    public IReadOnlyList<StarterModel> MissingModels => missingModels;

    public string Name => part.Name;

    public string Description => $"{part.What} {Use}";

    /// <summary>What it is good for, without what it is.</summary>
    public string Use => string.Join(' ', missingModels.Select(m => m.Terms).Where(t => t.Length > 0)
        .Prepend(HasOwnModel ? $"{part.Why} You have a model for it already, so only the engine is downloaded." : part.Why));

    /// <summary>It comes with a model, but one on this PC does the same.</summary>
    public bool HasOwnModel { get; init; }

    /// <summary>
    /// An optional part with voices that are not here, and nothing else needs it. Whoever chooses models finds each of its
    /// voices under "More voices", so the Settings screen offers it only to all others.
    /// </summary>
    public bool IsUnderMoreVoices { get; init; }

    /// <summary>What has to be downloaded besides models: the part itself, and the engines its models need.</summary>
    public IReadOnlyList<AppPart> MissingParts { get; init; } = isInstalled || part.IsOnlyModels ? [] : [part];

    /// <summary>Stands above it in a list with several groups. Empty for all but the first of a group.</summary>
    public string Heading { get; init; } = "";

    public bool HasHeading => Heading.Length > 0;

    /// <summary>What is downloaded. Empty when every file is on this PC already.</summary>
    public string Size => StarterSetup.SizeOf(missingModels, MissingParts, there) is > 0 and var bytes ? FirstRunViewModel.Gb(bytes) : "";

    public string AddText => Size.Length > 0 ? $"Add, {Size}" : "Add";

    /// <summary>For screen readers, which read buttons without what stands beside them.</summary>
    public string AddName => Size.Length > 0 ? $"Add {Name}, {Size}" : $"Add {Name}";

    public string RemoveName => $"Remove {Name}";

    public string Source => $"{part.License}, from {part.Page?.Host}";

    public Uri? Page => part.Page;

    public bool IsInstalled { get; } = isInstalled;

    /// <summary>It is there, or why it makes no sense here. Empty when it can be added.</summary>
    public string Note => IsInstalled ? "Already there" : reason ?? "";

    public bool HasNote => Note.Length > 0;

    /// <summary>Why it is of no use on this PC; empty when it is. Where a Remove button shows that it is there, this is all that needs saying.</summary>
    public string Reason => IsInstalled ? "" : reason ?? "";

    public bool HasReason => Reason.Length > 0;

    public bool CanAdd => !IsInstalled && reason is null;

    [ObservableProperty]
    public partial bool IsChosen { get; set; } = isInstalled;

    partial void OnIsChosenChanged(bool value) => chosen?.Invoke();
}

/// <summary>Turns the reports of a download into what a person wants to know.</summary>
internal sealed class ProgressReader(Action<double, string, SetupProgress> show) : IProgress<SetupProgress>
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Progress<(double, string, SetupProgress)> _screen = new(r => show(r.Item1, r.Item2, r.Item3));
    private long? _first;
    private long _shownAt;

    public void Report(SetupProgress value)
    {
        // What was there from an earlier attempt says nothing about the speed.
        _first ??= value.DoneBytes > 0 ? value.DoneBytes : null;

        // The screen needs a few reports a second, not one for every block that arrives.
        var now = Environment.TickCount64;
        if (value.Phase is SetupPhase.Downloading or SetupPhase.Moving && now - _shownAt < 200)
        {
            return;
        }

        _shownAt = now;
        var speed = (value.DoneBytes - (_first ?? 0)) / Math.Max(_clock.Elapsed.TotalSeconds, 1) / (1 << 20);
        var text = value.Phase == SetupPhase.Unpacking
            ? $"Unpacking: {value.Name}"
            : $"{FirstRunViewModel.Gb(value.DoneBytes)} of {FirstRunViewModel.Gb(value.TotalBytes)}  ·  {speed:F0} MB/s";
        ((IProgress<(double, string, SetupProgress)>)_screen).Report((value.TotalBytes == 0 ? 0 : (double)value.DoneBytes / value.TotalBytes, text, value));
    }
}

/// <summary>
/// The optional parts on the Settings screen and more models on the Models screen, to add and to remove. Used from the UI
/// thread only.
/// </summary>
public sealed partial class PartsViewModel(
    AppServices services, ChatViewModel chat, FirstRunViewModel setup, Func<ModelDownloader>? createDownloader = null) : ObservableObject
{
    private CancellationTokenSource? _cancel;

    /// <summary>Where the models of a part go. The same one as in Setup.</summary>
    public ModelsFolderViewModel Folder => setup.Folder;

    public Func<string, string, Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(true);

    [ObservableProperty]
    public partial IReadOnlyList<PartItemViewModel> Items { get; private set; } = [];

    /// <summary>Models to choose from, for those who choose them themselves; see <see cref="StarterCatalog.Groups"/>. All but the voices.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PartItemViewModel> MoreModels { get; private set; } = [];

    /// <summary>The voices to choose from. There are so many that the other models would get lost among them.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PartItemViewModel> MoreVoices { get; private set; } = [];

    /// <summary>One of <see cref="MoreModels"/> or <see cref="MoreVoices"/> was downloaded and is in the library now. It is not in use by that.</summary>
    public event Action<StarterModel>? ModelAdded;

    /// <summary>What is going on; empty when nothing is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsIdle))]
    public partial string Busy { get; private set; } = "";

    public bool IsBusy => Busy.Length > 0;

    public bool IsIdle => !IsBusy;

    /// <summary>Something is being added, which can be stopped. Removing takes only a moment.</summary>
    [ObservableProperty]
    public partial bool IsAdding { get; private set; }

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; private set; } = "";

    public bool HasError
    {
        get => Error.Length > 0;
        set => Error = value ? Error : "";
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        Folder.Follow(LoadAsync, () => IsBusy);
        try
        {
            await Folder.LoadAsync();
            var folder = Folder.Folder!.FullPath;
            var (catalog, library, hardware) = (await Task.Run(() => StarterCatalog.LoadAsync(AppFolders.Starter)), await LoadLibraryAsync(), await services.MeasureAsync());
            Items = await Task.Run<IReadOnlyList<PartItemViewModel>>(() => [.. catalog.Parts.Select(p => Describe(p, catalog, library, hardware, folder, null))]);
            var budget = MemoryBudget.ForSetup(hardware);
            var settings = await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data));

            // One that is here already can still be removed after the terms were taken back.
            bool MayShow(StarterModel model) => !model.IsUncensored || settings.AllowsUncensored || library.Entries.Any(e => catalog.Find(e) == model);
            IReadOnlyList<PartItemViewModel> Offer(IEnumerable<StarterGroup> groups) =>
                [.. groups.SelectMany(g => g.Models.Select((m, i) =>
                    Describe(StarterSetup.AsPart(m, catalog, budget, settings.Language), catalog, library, hardware, folder, null, i == 0 ? g.Title : "")))];
            (MoreModels, MoreVoices) = await Task.Run(() => (Offer(catalog.Groups.Where(g => !g.IsVoices).Select(g => g with { Models = [.. g.Models.Where(MayShow)] })), Offer(catalog.Groups.Where(g => g.IsVoices))));
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    internal static PartItemViewModel Describe(AppPart part, StarterCatalog catalog, ModelLibrary library, HardwareInfo hardware, string modelFolder, Action? chosen, string heading = "")
    {
        var (installer, there) = (new PartInstaller(AppFolders.Root), StarterSetup.FindFiles(catalog.ModelsOf(part), modelFolder));
        var models = catalog.ModelsFor(part, MemoryBudget.ForSetup(hardware), there);
        var missing = StarterSetup.FindMissingModels(models, library);
        var parts = StarterSetup.FindMissingParts(part, models, catalog, installer);
        var isInstalled = StarterSetup.IsInstalled(part, catalog, library, installer);
        return new(part, missing, isInstalled, PartInstaller.ExplainUnsuitable(part, hardware), chosen, there)
        {
            MissingParts = parts,
            HasOwnModel = parts.Count > 0 && models.Count > 0 && missing.Count == 0,
            IsUnderMoreVoices = !isInstalled && catalog.IsForVoices(part) && !library.IsWaitingFor(part.Name),
            Heading = heading,
        };
    }

    /// <summary>One of the models to choose from, not an optional part.</summary>
    private bool IsModel(PartItemViewModel item) => MoreModels.Contains(item) || MoreVoices.Contains(item);

    [RelayCommand]
    private async Task AddAsync(PartItemViewModel item)
    {
        var (isAdded, isMore) = (false, IsModel(item));
        await RunAsync("Connecting…", async ct =>
        {
            await AddAsync(item, ct);
            isAdded = true;
        });
        if (isAdded && isMore && item.MissingModels is [var model])
        {
            ModelAdded?.Invoke(model);
        }
    }

    private async Task AddAsync(PartItemViewModel item, CancellationToken ct)
    {
        if (setup.IsDownloading)
        {
            throw new IOException("Another download is going on. Wait until it is done.");
        }

        IsAdding = true;
        var library = await LoadLibraryAsync();
        using var downloader = createDownloader?.Invoke() ?? new ModelDownloader();
        var progress = new ProgressReader((share, text, _) =>
        {
            if (IsBusy)
            {
                (Progress, Busy) = (share, text);
            }
        });
        await Task.Run(
            async () =>
            {
                var folder = await ModelsFolder.LoadAsync(AppFolders.Data, ct);
                await StarterSetup.InstallAsync(item.MissingModels, item.MissingParts, library, new PartInstaller(AppFolders.Root), downloader, folder, progress, ct);
                await SetupKeeper.ChangeAnswerAsync(AppFolders.Data, item.Part.Asks, true, CancellationToken.None);
            },
            ct);
    }

    /// <summary>Names everything that is deleted, and says why other files of the part stay.</summary>
    /// <param name="stranded">Models that cannot run without the part, but stay.</param>
    private static string AskToRemove(AppPart part, PartRemoval removal, IReadOnlyList<string> stranded)
    {
        static string List(IEnumerable<string> names) => names.ToList() is { Count: > 1 } several ? $"{string.Join(", ", several.SkipLast(1))} and {several[^1]}" : names.First();
        static string Names(IReadOnlyList<string> files) => List(files.Select(f => Path.GetFileName(f)));
        static string Pick(IReadOnlyList<string> files, string one, string several) => files.Count == 1 ? one : several;

        var question = $"Remove \"{part.Name}\"?";
        List<string> deleted = [.. part.IsOnlyModels ? [] : new[] { $"the folder {part.Folder.Replace('/', '\\')}" }, .. removal.Deleted.Select(f => Path.GetFileName(f))];
        if (deleted.Count > 0)
        {
            question += $" This deletes {List(deleted)}.";
        }

        if (removal.Shared.Count > 0)
        {
            question += $" {Names(removal.Shared)} {Pick(removal.Shared, "stays, because another model uses it", "stay, because other models use them")}.";
        }

        if (removal.Unlisted.Count > 0)
        {
            question += $" Sarunio only deletes files it knows it has downloaded itself. {Names(removal.Unlisted)} {Pick(removal.Unlisted, "is", "are")} not on its list, "
                + $"because you put {Pick(removal.Unlisted, "it", "them")} there or an earlier version downloaded {Pick(removal.Unlisted, "it", "them")}, "
                + $"so {Pick(removal.Unlisted, "it stays", "they stay")} in the models folder.";
        }

        if (stranded.Count > 0)
        {
            question += $" {List(stranded)} {(stranded.Count == 1 ? "needs" : "need")} it, and will not work without it.";
        }

        return $"{question} You can add it again at any time{(deleted.Count > 0 ? ", with a new download" : "")}.";
    }

    /// <summary>Removes a part with the models that came with it.</summary>
    [RelayCommand]
    private Task RemoveAsync(PartItemViewModel item) => RunAsync("Removing…", async ct =>
    {
        var catalog = await Task.Run(() => StarterCatalog.LoadAsync(AppFolders.Starter), ct);
        var folder = await Task.Run(() => ModelsFolder.LoadAsync(AppFolders.Data, ct), ct);
        if (catalog.ModelsOf(item.Part).Any() && await Task.Run(folder.FindProblem, ct) is { } problem)
        {
            // Its models may be on that drive, and nobody can see which.
            throw new IOException(problem);
        }

        var library = await LoadLibraryAsync();
        var profiles = await Task.Run(() => Profiles.LoadAsync(AppFolders.Data), ct);

        // Not a model the user has put into a profile. Setup's own profile finds something else.
        var keeper = await Task.Run(() => services.GetSetupKeeperAsync(ct), ct);
        var isAutomatic = await Task.Run(() => keeper.IsAutomaticAsync(library, ct), ct);
        var downloaded = await Task.Run(() => DownloadedFiles.LoadAsync(AppFolders.Data, ct), ct);
        var removal = await Task.Run(
            () => PartRemoval.Plan(item.Part, catalog, library, downloaded, folder.FullPath, e => profiles.Using(e.Id).All(p => isAutomatic && p.Id == TalkModels.ProfileId)), ct);
        var isModel = IsModel(item);
        if (isModel && removal.Models.Count == 0)
        {
            // Otherwise the user would agree to something and see nothing happen.
            var users = library.Entries.Where(e => catalog.Find(e)?.Id == item.Part.Id).SelectMany(e => profiles.Using(e.Id)).Select(p => p.Name).Distinct().ToList();
            throw new ModelLibraryException(users.Count > 0 ? $"{item.Name} is used by the profile {string.Join(", ", users)}. Choose another model there first."
                : $"{item.Name} is a file you have added yourself. Remove it on the tab Models.");
        }

        var needing = catalog.Models.Where(m => !item.Part.IsOnlyModels && catalog.EngineOf(m)?.Id == item.Part.Id).ToList();
        var stranded = library.Entries.Where(e => catalog.Find(e) is { } known && needing.Contains(known) && removal.Models.All(r => r.Id != e.Id)).Select(e => catalog.Find(e)!.Name).Distinct().ToList();
        if (!await Confirm(isModel ? "Remove model" : "Remove part", AskToRemove(item.Part, removal, stranded)))
        {
            return;
        }

        using var use = await services.UseModelsAsync(isModel ? "a model has been removed" : "a part has been removed", ct);
        await chat.PauseAsync();
        var manager = await services.GetModelsAsync();
        await Task.Run(
            async () =>
            {
                await manager.UnloadExceptAsync([], CancellationToken.None);
                new PartInstaller(AppFolders.Root).Remove(item.Part);
                await removal.ApplyAsync(catalog, library, downloaded, CancellationToken.None);

                // Now, because later it would look like a loss, and the user knows what they removed.
                foreach (var question in catalog.Parts.Where(p => p.Id == item.Part.Id || catalog.ModelsOf(p).Any(needing.Contains)).Select(p => p.Asks).Distinct())
                {
                    await SetupKeeper.ChangeAnswerAsync(AppFolders.Data, question, false, CancellationToken.None);
                }

                await keeper.ReviewAsync(library, CancellationToken.None);
            },
            CancellationToken.None);
    });

    [RelayCommand]
    private void Cancel() => _cancel?.Cancel();

    private async Task<ModelLibrary> LoadLibraryAsync()
    {
        var backends = await services.GetBackendsAsync();
        return await Task.Run(() => ModelLibrary.LoadAsync(AppFolders.Data, backends));
    }

    private async Task RunAsync(string what, Func<CancellationToken, Task> action)
    {
        if (IsBusy)
        {
            return;
        }

        if (Folder.IsMoving)
        {
            Error = ModelsFolderViewModel.WaitForMove;
            return;
        }

        using var cancel = new CancellationTokenSource();
        (_cancel, Busy, Progress, Error) = (cancel, what, 0, "");
        var problem = "";
        try
        {
            await action(cancel.Token);
        }
        catch (OperationCanceledException)
        {
            // What was downloaded is kept for the next attempt.
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            problem = AppServices.Describe(e);
        }
        finally
        {
            (_cancel, Busy, IsAdding) = (null, "", false);
        }

        await LoadAsync();
        Error = problem;
    }
}
