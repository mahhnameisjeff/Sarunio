using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.App.Services;
using Sarunio.Core;
using Sarunio.Core.Characters;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;
using Sarunio.Core.Setup;
using Sarunio.Core.Speech;

namespace Sarunio.App.ViewModels;

/// <summary>One suggested set of models on the first-run screen.</summary>
/// <param name="there">Files that need no download.</param>
/// <param name="verification">Whether the set's models were checked together, in a few words.</param>
public sealed partial class StarterSetViewModel(StarterSet set, IReadOnlyList<StarterModel> models, bool isRecommended, Action<StarterSetViewModel> chosen, IReadOnlySet<string> there, string verification = "") : ObservableObject
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;

    public StarterSet Set => set;

    /// <summary>Only what the library still lacks.</summary>
    public IReadOnlyList<StarterModel> Models => models;

    public string Name => set.Name;

    public string Description => set.Description;

    public bool IsRecommended { get; } = isRecommended;

    public string Verification => verification;

    public bool HasVerification => verification.Length > 0;

    public string Size => FirstRunViewModel.DescribeSize(StarterSetup.SizeOf(models, [], there));

    [ObservableProperty]
    public partial bool IsChosen { get; set; }

    /// <summary>However it was chosen: mouse, keyboard or a screen reader.</summary>
    partial void OnIsChosenChanged(bool value)
    {
        if (value)
        {
            chosen(this);
        }
    }
}

/// <summary>A model in the library whose file is not where it was.</summary>
public sealed record LostModel(string Id, string Name, string Path);

/// <summary>A yes or no question whose answer takes a stronger PC.</summary>
public sealed partial class WishViewModel(string title, string text, Action changed) : ObservableObject
{
    public string Title => title;

    public string Text => text;

    [ObservableProperty]
    public partial bool IsWanted { get; set; }

    [ObservableProperty]
    public partial bool CanChoose { get; private set; } = true;

    /// <summary>Why there is nothing to choose; empty when there is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    public partial string Note { get; private set; } = "";

    public bool HasNote => Note.Length > 0;

    /// <param name="problem">Why it does not work here; null when it does.</param>
    public void Show(bool isThere, string? problem)
    {
        (CanChoose, Note) = (!isThere && problem is null, problem ?? (isThere ? "Already there. You can remove it in the settings." : ""));
        IsWanted = problem is null && (isThere || IsWanted);
    }

    partial void OnIsWantedChanged(bool value) => changed();
}

/// <summary>One line of what the answers bring.</summary>
public sealed record PlanLine(string Title, string Text, string Size);

/// <summary>Where a download comes from, for those who want to know.</summary>
public sealed record SourceLine(string Name, string License, Uri? Page);

/// <summary>One line of the download, and how far it is.</summary>
/// <param name="ids">The models and parts it consists of.</param>
/// <param name="detail">Where it ends up, or what it is for.</param>
public sealed partial class SetupItemViewModel(IReadOnlyList<string> ids, string name, long bytes, string detail) : ObservableObject
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;

    public string Name => name;

    /// <summary>Empty when it was on the PC already.</summary>
    public string Size => bytes == 0 ? "" : $"({FirstRunViewModel.Gb(bytes)})";

    public string Detail => detail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State), nameof(IsDone))]
    public partial SetupPhase? Phase { get; set; }

    public bool IsDone => Phase == SetupPhase.Done;

    public string State => Phase switch
    {
        null => "Waiting",
        // Its files were here, and are only read to see that they are whole.
        SetupPhase.Downloading => bytes == 0 ? "Checking" : "Downloading",
        SetupPhase.Unpacking => "Unpacking",
        _ => "Done",
    };

    /// <param name="done">Ids of what is there.</param>
    /// <param name="current">What is worked on now.</param>
    public void Follow(IReadOnlySet<string> done, SetupProgress current) =>
        Phase = ids.All(done.Contains) ? SetupPhase.Done
            : !ids.Contains(current.Id) ? null
            : current.Phase == SetupPhase.Done ? SetupPhase.Downloading
            : current.Phase;
}

public enum SetupStep
{
    CheckPc,
    Choose,
    Download,
    Done,
}

/// <summary>
/// The first start, in three steps: looks whether the PC has what is needed, lets the user choose, and downloads. Used
/// from the UI thread only.
/// </summary>
/// <param name="createDownloader">Stand-in for tests.</param>
public sealed partial class FirstRunViewModel(AppServices services, Func<ModelDownloader>? createDownloader = null) : ObservableObject
{
    private const string ListensAndAnswers = "Your characters listen and answer in it.";

    private CancellationTokenSource? _cancel;
    private ModelLibrary? _library;
    private StarterCatalog? _catalog;
    private SetupPlanner? _planner;
    private SetupPlan? _plan;
    private VerifiedSets? _verified;
    private IReadOnlySet<string> _there = new HashSet<string>();
    private IReadOnlyList<ModelRole> _replaceable = [];
    private Task _storing = Task.CompletedTask;
    private bool _isReady;
    private bool _isAskedForBetter;
    private bool _hasAnswered;

    /// <summary>Everything is there; the chat can open.</summary>
    public event Action? Finished;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsGpu))]
    public partial bool IsOnScreen { get; set; }

    /// <summary>The memory in the status bar says nothing to someone who only answers questions.</summary>
    public bool ShowsGpu => !IsOnScreen || ChoosesModels;

    /// <summary>The models arrived while the user was looking at another screen.</summary>
    [ObservableProperty]
    public partial bool IsReadyToTalk { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChecking), nameof(IsChoosing), nameof(IsInstalling), nameof(IsDone), nameof(StepText))]
    public partial SetupStep Step { get; private set; }

    public bool IsChecking => Step == SetupStep.CheckPc;

    public bool IsChoosing => Step == SetupStep.Choose;

    public bool IsInstalling => Step == SetupStep.Download;

    public bool IsDone => Step == SetupStep.Done;

    /// <summary>What the questions are for.</summary>
    [ObservableProperty]
    public partial string Intro { get; private set; } = "";

    /// <summary>Ends a conversation, because its models are moved.</summary>
    public Func<Task> PauseChat { get; init; } = () => Task.CompletedTask;

    /// <summary>Where the models go.</summary>
    public ModelsFolderViewModel Folder => field ??= new(services, PauseChat);

    /// <summary>Where everything is now.</summary>
    [ObservableProperty]
    public partial string DoneText { get; private set; } = "";

    /// <summary>Where to draw a character's face, when there is something new that can; empty else.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFaceHint))]
    public partial string FaceHint { get; private set; } = "";

    public bool HasFaceHint => FaceHint.Length > 0;

    public string StepText => IsDone ? "Ready" : $"Step {(int)Step + 1} of 3";

    /// <summary>What was found out about the PC.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<CheckResult> Checks { get; private set; } = [];

    /// <summary>Parts of the app one can do without.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PartItemViewModel> Parts { get; private set; } = [];

    /// <summary>Something a conversation needs is missing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SkipText), nameof(CanAddFiles))]
    public partial bool NeedsModels { get; private set; } = true;

    public string SkipText => NeedsModels ? "Skip for now" : "Close";

    /// <summary>The user chooses sets and parts, instead of answering questions.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGuided), nameof(CanAddFiles), nameof(ShowsGpu))]
    public partial bool ChoosesModels { get; set; }

    public bool IsGuided => !ChoosesModels;

    public bool CanAddFiles => ChoosesModels && NeedsModels;

    /// <summary>Without the automatic choice: a voice has to be found for one language.</summary>
    public IReadOnlyList<Language> LanguageOptions { get; } = [.. Languages.All.Where(l => l.Code != Languages.Automatic)];

    /// <summary>What the user speaks. Stored right away.</summary>
    [ObservableProperty]
    public partial string SpokenLanguage { get; set; } = "en";

    [ObservableProperty]
    public partial string LanguageHint { get; private set; } = ListensAndAnswers;

    public WishViewModel Pictures => field ??= new("Faces and pictures", "Draws faces for your characters, and scenes from your conversations.", AddUp);

    public WishViewModel Moods => field ??= new("Voices with moods", "Characters sound glad, annoyed or whispering, instead of always the same. You can also describe how each one should sound.", AddUp);

    /// <summary>Offered only when there is something that suits this PC better, for example after a new graphics card.</summary>
    public WishViewModel Better => field ??= new("Conversations that suit this PC", "There is something that suits this PC better than what your characters use now.", AddUp);

    [ObservableProperty]
    public partial bool HasBetter { get; private set; }

    /// <summary>What the answers bring.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlan))]
    public partial IReadOnlyList<PlanLine> Plan { get; private set; } = [];

    public bool HasPlan => Plan.Count > 0;

    [ObservableProperty]
    public partial IReadOnlyList<SourceLine> Sources { get; private set; } = [];

    /// <summary>Whether what the answers bring was checked together; empty when it is not a whole set.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlanVerification))]
    public partial string PlanVerification { get; private set; } = "";

    public bool HasPlanVerification => PlanVerification.Length > 0;

    /// <summary>Why no voice speaks the user's language; empty when one does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVoiceProblem))]
    public partial string VoiceProblem { get; private set; } = "";

    public bool HasVoiceProblem => VoiceProblem.Length > 0;

    /// <summary>Open when one of the user's own files does not say what it is for.</summary>
    public FileQuestionViewModel FileQuestion => field ??= new(RunAsync, async (path, backend) =>
    {
        await Task.Run(() => _library!.AddAsync(path, backend.Role, backend.Id));
        await UseOwnFilesAsync();
    });

    /// <summary>Everything that is downloaded, in order.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<SetupItemViewModel> Items { get; private set; } = [];

    /// <summary>What was chosen takes, and what is free.</summary>
    [ObservableProperty]
    public partial string Total { get; private set; } = "";

    /// <summary>What the characters call the user. Stored right away.</summary>
    [ObservableProperty]
    public partial string UserName { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLost))]
    public partial IReadOnlyList<LostModel> Lost { get; private set; } = [];

    public bool HasLost => Lost.Count > 0;

    /// <summary>What stopped downloads left on the disk; empty when nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnfinished))]
    public partial string Unfinished { get; private set; } = "";

    public bool HasUnfinished => Unfinished.Length > 0;

    [ObservableProperty]
    public partial string Hardware { get; private set; } = "Looking at your PC…";

    /// <summary>The kinds of model the user already has; empty when there are none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOwn))]
    public partial string Own { get; private set; } = "";

    public bool HasOwn => Own.Length > 0;

    [ObservableProperty]
    public partial IReadOnlyList<StarterSetViewModel> Sets { get; private set; } = [];

    [ObservableProperty]
    public partial StarterSetViewModel? Chosen { get; private set; }

    [ObservableProperty]
    public partial string DownloadText { get; private set; } = "Download";

    /// <summary>Something is chosen, and there is room for it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand))]
    public partial bool CanDownload { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsDownloading { get; private set; }

    public bool IsIdle => !IsDownloading;

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    public partial string ProgressText { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; private set; } = "";

    public bool HasError
    {
        get => Error.Length > 0;
        set => Error = value ? Error : "";
    }

    /// <summary>Whether a set's chat model, speech recognition and voice were checked together.</summary>
    private static string Describe(VerifiedSets verified, IReadOnlyList<StarterModel> models)
    {
        long SizeOf(ModelRole role) => models.FirstOrDefault(m => m.Role == role)?.SizeBytes ?? -1;
        return verified.Find(SizeOf(ModelRole.Chat), SizeOf(ModelRole.Stt), SizeOf(ModelRole.Tts)) switch
        {
            { Passed: true } set => $"Verified together on {set.Gpu}.",
            { } set => $"Checked together on {set.Gpu}, and did not pass: {set.Problems}.",
            null => "Not verified together yet.",
        };
    }

    /// <summary>Whether something a conversation needs is missing. A broken library is for the Models screen to explain.</summary>
    public async Task<bool> IsNeededAsync()
    {
        try
        {
            await Task.Run(() => StarterSetup.AddCharactersAsync(AppFolders.Starter, AppFolders.Data));
            var library = await LoadLibraryAsync();
            return await Task.Run(() => StarterSetup.FindMissingRoles(library).Count > 0);
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            return false;
        }
    }

    /// <summary>The next visit is for something that suits this PC better, which the chat has offered.</summary>
    public void AskForBetter() => _isAskedForBetter = true;

    /// <summary>For each visit to the screen. A download that is going on is shown as it is.</summary>
    [RelayCommand]
    public async Task OpenAsync()
    {
        if (!IsDownloading)
        {
            Step = SetupStep.CheckPc;
            var memory = await LoadMemoryAsync();
            _hasAnswered = memory is not null;
            Pictures.IsWanted |= memory is { WantsPictures: true };
            Moods.IsWanted |= memory is { WantsMoods: true };
            Better.IsWanted |= _isAskedForBetter;
            await LoadAsync();

            Step = IsBack || _isAskedForBetter ? SetupStep.Choose : Step;
            _isAskedForBetter = false;
        }
    }

    /// <summary>Not a first start: something has changed, and that is what the user has to see.</summary>
    private bool IsBack => NeedsModels && (HasLost || Folder.IsMissing || _hasAnswered);

    /// <returns>What was answered before; null at the first start, and when the settings cannot be read, which loading them explains.</returns>
    private static async Task<SetupMemory?> LoadMemoryAsync()
    {
        try
        {
            return (await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data))).Setup;
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            return null;
        }
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (IsDownloading)
        {
            return;
        }

        Folder.Follow(LoadAsync, () => IsDownloading);
        try
        {
            Task storing;
            AppSettings settings;
            do
            {
                // Again when the user changed an answer while the last ones were read.
                await (storing = _storing);
                settings = await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data));
            }
            while (storing != _storing);

            _isReady = false;
            UserName = settings.UserName;
            var isKnown = LanguageOptions.Any(l => l.Code == settings.Language);
            SpokenLanguage = isKnown ? settings.Language! : WindowsLanguage.Guess();
            LanguageHint = isKnown || SpokenLanguage == "en" ? ListensAndAnswers : $"{ListensAndAnswers} This is a guess from your Windows settings, so change it if you prefer another.";
            _isReady = true;
            var hardware = await services.MeasureAsync();
            await Folder.LoadAsync();
            var folder = Folder.Folder!;
            Checks = await Task.Run(() => PcCheck.Run(PcCheck.Look(hardware, AppFolders.Root, folder)));
            var budget = MemoryBudget.ForSetup(hardware);
            Hardware = MemoryBudget.ChooseGpu(hardware) is not { } gpu ? "The processor does the work on this PC, so the smallest models suit it best."
                : !MemoryBudget.HasUsefulGpu(hardware) ? $"{gpu.Name} has too little memory for models, so the processor does most of the work and the smallest models suit this PC best."
                : $"{gpu.Name}, with {Gb(budget.GpuBytes)} of memory for models.";
            var catalog = _catalog = await Task.Run(() => StarterCatalog.LoadAsync(AppFolders.Starter));
            var library = _library = await LoadLibraryAsync();
            var missing = await Task.Run(() => StarterSetup.FindMissingRoles(library));
            NeedsModels = missing.Count > 0;

            // When the whole folder is away, that is said once, and not for each of its models.
            Lost = await Task.Run<IReadOnlyList<LostModel>>(() => [.. library.Entries.Where(e => missing.Contains(e.Role) && e.Source.Path is { } path && !File.Exists(path))
                .Where(e => !Folder.IsMissing || !folder.Holds(e.Source.Path)).Select(e => new LostModel(e.Id, Path.GetFileName(e.Source.Path)!, Path.GetDirectoryName(e.Source.Path) ?? ""))]);
            Intro = IsBack && Folder.IsMissing ? Folder.Note
                : (IsBack ? "Something your characters need is no longer on this PC, and this brings it back. " : "Sarunio picks what suits you and this PC. ")
                    + "It is downloaded once, and after that everything runs here, without the internet. You can add more later.";
            var (kept, left) = await Task.Run(() =>
            {
                var files = catalog.ListFiles();
                return (ModelDownloader.MeasureUnfinished(folder.FullPath, files) + ModelDownloader.MeasureUnfinished(AppFolders.Downloads, files),
                    folder.IsChosen ? ModelDownloader.MeasureUnfinished(AppFolders.Models, files) : 0);
            });
            Unfinished = string.Join(" ", new[]
            {
                kept == 0 ? null : $"{Gb(kept)} of a stopped download are kept. The same download goes on from there.",
                left == 0 ? null : $"{Gb(left)} of a stopped download are left in {AppFolders.Models}, where it does not go on any more.",
            }.OfType<string>());
            Own = await DescribeOwnAsync(library, [.. StarterSetup.NeededRoles.Except(missing)], budget);

            var state = await Task.Run(() => SetupState.Look(catalog, library, new PartInstaller(AppFolders.Root), folder.FullPath));
            _there = state.Files!;
            _planner = new SetupPlanner(catalog, hardware, state);
            _replaceable = NeedsModels ? [] : await Task.Run(async () => await (await services.GetSetupKeeperAsync()).FindReplaceableAsync(library));
            _verified = await Task.Run(() => VerifiedSets.LoadAsync(AppFolders.Starter));
            ShowWishes();

            // What was ticked stays ticked when the screen looks again.
            var before = Parts.Where(p => p.IsChosen).Select(p => p.Part.Id).ToList();
            var isFirst = Parts.Count == 0;
            Parts = await Task.Run<IReadOnlyList<PartItemViewModel>>(() => [.. catalog.Parts.Select(p => PartsViewModel.Describe(p, catalog, library, hardware, folder.FullPath, AddUp))]);
            foreach (var part in Parts.Where(p => p.CanAdd && (isFirst ? p.Part.IsSuggested : before.Contains(p.Part.Id))))
            {
                part.IsChosen = true;
            }

            var chosen = Chosen?.Set.Id;
            var recommended = catalog.Recommend(budget);
            Chosen = null;
            Sets = !NeedsModels ? [] : [.. catalog.Sets.Select(s => new StarterSetViewModel(s, [.. catalog.ModelsOf(s).Where(m => missing.Contains(m.Role))], s == recommended, Choose, _there,
                // What was checked together was the whole set, not a part of it beside a model of the user.
                missing.Count < StarterSetup.NeededRoles.Count ? "" : Describe(_verified, catalog.ModelsOf(s))))];
            (Sets.FirstOrDefault(s => s.Set.Id == chosen) ?? Sets.FirstOrDefault(s => s.IsRecommended))?.IsChosen = true;
            AddUp();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    /// <summary>Names the files that do a job already, so nobody has to wonder whether theirs were found, or copied.</summary>
    private async Task<string> DescribeOwnAsync(ModelLibrary library, IReadOnlyList<ModelRole> roles, MemoryBudget budget)
    {
        var backends = await services.GetBackendsAsync();
        var own = await Task.Run(async () =>
        {
            var found = new List<string>();
            foreach (var entry in roles.Select(r => library.Entries.FirstOrDefault(e => e.Role == r && library.IsUsable(e))).OfType<ModelEntry>())
            {
                var fit = "";
                if (entry.Role == ModelRole.Chat && backends.TryGet(entry.Role, entry.Backend, out var backend))
                {
                    try
                    {
                        var file = await ModelFileInspector.InspectAsync(entry.Source.Path!);
                        fit = $" ({ModelItemViewModel.Describe(FitEstimator.Estimate(new ModelLoad(file, entry.Settings, backend.UsesGpu), budget), backend.UsesGpu, entry.Role == ModelRole.Image)})";
                    }
                    catch (Exception e) when (AppServices.CanShow(e))
                    {
                        // The Models screen says what is wrong with it.
                    }
                }

                found.Add($"{ModelItemViewModel.NameOf(entry.Role)}: {Path.GetFileName(entry.Source.Path)}{fit}");
            }

            return found;
        });
        return own.Count == 0 ? "" : $"Already there, so not downloaded. The files stay where they are and are not copied.\n{string.Join('\n', own)}";
    }

    [RelayCommand]
    private void Continue() => Step = SetupStep.Choose;

    [RelayCommand]
    private void Back() => Step = SetupStep.CheckPc;

    /// <summary>The last button: opens the chat.</summary>
    [RelayCommand]
    private void Finish() => Finished?.Invoke();

    private void Choose(StarterSetViewModel set)
    {
        foreach (var other in Sets)
        {
            other.IsChosen = other == set;
        }

        Chosen = set;
        AddUp();
    }

    /// <summary>Says which questions make sense on this PC and in this language.</summary>
    private void ShowWishes()
    {
        Pictures.Show(_planner!.HasPictures, _planner.ExplainNoPictures());
        Moods.Show(_planner.HasMoods, _planner.ExplainNoMoods(SpokenLanguage));
    }

    /// <summary>Turns the answers into a plan, in words for anyone.</summary>
    private void MakePlan(FreeSpace? space)
    {
        var answers = new SetupAnswers(SpokenLanguage, Pictures.IsWanted, Moods.IsWanted);
        var better = _planner?.Plan(answers, space, _replaceable);
        HasBetter = better is not null && _replaceable.Count > 0 && better.Items.Any(i => i.Role is ModelRole.Chat or ModelRole.Stt);
        _plan = HasBetter && Better.IsWanted ? better : _planner?.Plan(answers, space);
        Plan = [.. (_plan?.Items ?? []).Select(i => new PlanLine(i.Title, i.Text, DescribeSize(i.SizeBytes)))];
        VoiceProblem = _plan?.VoiceProblem ?? "";
        Sources =
        [
            // Without the format in brackets, which only matters to those who choose.
            .. (_plan?.Models ?? []).Select(m => new SourceLine(m.Name.Split(" (")[0], m.License, m.Page)),
            .. (_plan?.Parts ?? []).Where(p => !p.IsOnlyModels).Select(p => new SourceLine(p.Name, p.License, p.Page)),
        ];
        PlanVerification = _verified is not null && StarterSetup.NeededRoles.All(r => _plan!.Models.Any(m => m.Role == r)) ? Describe(_verified, _plan!.Models) : "";
    }

    private (IReadOnlyList<StarterModel> Models, IReadOnlyList<AppPart> Parts) GetChoice()
    {
        if (IsGuided)
        {
            return (_plan?.Models ?? [], _plan?.Parts ?? []);
        }

        var parts = Parts.Where(p => p.IsChosen && p.CanAdd).ToList();
        return ([.. (Chosen?.Models ?? []).Concat(parts.SelectMany(p => p.MissingModels))], [.. parts.SelectMany(p => p.MissingParts).Distinct()]);
    }

    /// <summary>Says what the choice takes, before anything is downloaded.</summary>
    private void AddUp()
    {
        var space = Folder.FreeSpace;
        MakePlan(space);
        var (models, parts) = GetChoice();
        var (size, needs) = (StarterSetup.SizeOf(models, parts, _there), StarterSetup.NeededSpace(models, parts, _there));
        var isChosen = models.Count + parts.Count > 0;
        var isReachable = models.Count == 0 || !Folder.IsMissing;
        var shortage = space?.FindShortage(needs);
        DownloadText = size > 0 ? $"Download {Gb(size)}" : isChosen ? "Set up" : "Download";
        CanDownload = isChosen && isReachable && shortage is null;
        Total = !isChosen ? IsGuided ? "Everything for this is there already." : "Nothing is chosen that has to be downloaded."
            : !isReachable ? "" // The folder is shown right above, with what is wrong.
            : size == 0 ? "The files for this are in the models folder already. Nothing has to be downloaded."
            : shortage is { } full ? $"This needs {Gb(full.Bytes)} on {full.Drive.Name}, but only {Gb(full.Drive.FreeBytes ?? 0)} are free there. "
                + (full.Drive == space!.Models ? "Choose less, make room, or choose another folder for models." : "Choose less, or make room.")
            : space is null ? $"This needs {Gb(needs.TotalBytes)} of disk space."
            : $"This needs {string.Join(" and ", space.Divide(needs).Select(d => $"{Gb(d.Bytes)} on {d.Drive.Name}{(d.Drive.FreeBytes is { } free ? $" ({Gb(free)} free)" : "")}"))}.";
    }

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadAsync()
    {
        if (IsDownloading)
        {
            return;
        }

        if (Folder.IsMoving)
        {
            Error = ModelsFolderViewModel.WaitForMove;
            return;
        }

        Edits.Commit();
        IsReadyToTalk = false;
        var (models, parts) = GetChoice();
        var (installer, folder) = (new PartInstaller(AppFolders.Root), Folder.Folder!);
        // A part that is only models is there with its last model.
        string[] order = [.. models.Select(m => m.Id), .. parts.Where(p => !p.IsOnlyModels).Select(p => p.Id)];
        Items = IsGuided
            ? [.. _plan!.Items.Select(i => new SetupItemViewModel([.. i.Ids.Intersect(order)], i.Title, i.SizeBytes, i.Text))]
            :
            [
                .. models.Select(m => new SetupItemViewModel([m.Id], m.Name, StarterSetup.SizeOf([m], [], _there), folder.FullPath)),
                .. parts.Where(p => !p.IsOnlyModels).Select(p => new SetupItemViewModel([p.Id], p.Name, StarterSetup.SizeOf([], [p]), installer.FolderOf(p))),
            ];
        using var cancel = new CancellationTokenSource();
        (_cancel, IsDownloading, Step, Error, Progress, ProgressText) = (cancel, true, SetupStep.Download, "", 0, "Getting ready…");
        var progress = new ProgressReader((share, text, report) =>
        {
            if (!IsDownloading)
            {
                return;
            }

            (Progress, ProgressText) = (share, text);
            var done = order.TakeWhile(id => id != report.Id).Concat(report.Phase == SetupPhase.Done ? [report.Id] : []).ToHashSet();
            foreach (var item in Items)
            {
                item.Follow(done, report);
            }
        });
        var isComplete = false;
        try
        {
            using var downloader = createDownloader?.Invoke() ?? new ModelDownloader();
            await Task.Run(() => StarterSetup.InstallAsync(models, parts, _library!, installer, downloader, folder, progress, cancel.Token));
            foreach (var item in Items)
            {
                item.Phase = SetupPhase.Done;
            }

            await RememberAsync();
            // An installed app has two folders, so the one that is meant is named.
            var own = AppFolders.IsInstalled ? AppFolders.Root : "the folder of the app";
            DoneText = (folder.IsChosen && models.Count > 0 ? $"The models are in {folder.FullPath}, and everything else is in {own}. " : $"This was added to {own}. ")
                + "Nothing was installed in Windows, and from now on nothing needs the internet.";
            // The part alone is enough for someone who has a model of their own.
            FaceHint = models.Concat(parts.SelectMany(_catalog!.ModelsOf)).Any(m => m.Role == ModelRole.Image) ? await Task.Run(DescribeFacesAsync) : "";
            isComplete = true;
        }
        catch (OperationCanceledException)
        {
            // What was downloaded stays, and the next attempt goes on from there.
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
        finally
        {
            (_cancel, IsDownloading) = (null, false);
        }

        if (isComplete)
        {
            (Step, IsReadyToTalk) = (SetupStep.Done, !IsOnScreen);
            return;
        }

        // Some of it may be there already, so it looks again.
        Step = SetupStep.Choose;
        var problem = Error;
        await LoadAsync();
        Error = problem;
    }

    /// <summary>Faces are not drawn by themselves, because each takes a while. So this says how, for a character that is there.</summary>
    private static async Task<string> DescribeFacesAsync()
    {
        try
        {
            var store = new CharacterStore(AppFolders.Data);
            return (await ConversationService.ListCharactersAsync(CancellationToken.None)).FirstOrDefault(c => store.FindPortrait(c.Id) is null) is { } character
                ? $"To give {character.Name} a face, open Characters and press Draw portrait." : "";
        }
        catch (Exception e) when (AppServices.IsExpected(e))
        {
            // The Characters screen says what is wrong with them.
            return "";
        }
    }

    [RelayCommand]
    private void Cancel() => _cancel?.Cancel();

    [RelayCommand]
    private async Task DeleteUnfinishedAsync()
    {
        try
        {
            await Task.Run(async () =>
            {
                var catalog = await StarterCatalog.LoadAsync(AppFolders.Starter);
                foreach (var folder in new[] { (await ModelsFolder.LoadAsync(AppFolders.Data)).FullPath, AppFolders.Models })
                {
                    ModelDownloader.DeleteUnfinished(folder, catalog.ListFiles());
                }

                new PartInstaller(AppFolders.Root).DeleteDownloads(catalog.Parts);
            });
            await LoadAsync();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    /// <summary>Points a model at its file again.</summary>
    public async Task RelocateAsync(LostModel model, string path)
    {
        var problem = "";
        try
        {
            _library ??= await LoadLibraryAsync();
            await Task.Run(() => _library.RelocateAsync(model.Id, path));
            if (await FinishWhenCompleteAsync())
            {
                return;
            }
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            problem = AppServices.Describe(e);
        }

        await LoadAsync();
        Error = problem;
    }

    private async Task<bool> FinishWhenCompleteAsync()
    {
        var library = _library!;
        if (await Task.Run(() => StarterSetup.FindMissingRoles(library).Count > 0))
        {
            return false;
        }

        await FinishAsync();
        return true;
    }

    partial void OnUserNameChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            Store(s => s with { UserName = value.Trim() });
        }
    }

    partial void OnSpokenLanguageChanged(string value)
    {
        // The list briefly has no selection while it is filled.
        if (_isReady && value is not null)
        {
            LanguageHint = ListensAndAnswers;
            ShowWishes();
            AddUp();
            Store(s => s with { Language = value });
        }
    }

    partial void OnChoosesModelsChanged(bool value) => AddUp();

    private void Store(Func<AppSettings, AppSettings> change)
    {
        if (_isReady)
        {
            _storing = StoreAsync(change, _storing);
        }
    }

    /// <summary>After what was stored before, so the last of several quick changes wins.</summary>
    private async Task StoreAsync(Func<AppSettings, AppSettings> change, Task before)
    {
        await before;
        try
        {
            await Task.Run(() => AppSettings.UpdateAsync(AppFolders.Data, change));
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    /// <summary>Adds files the user already has. They stay where they are.</summary>
    public Task AddFilesAsync(IReadOnlyList<string> paths) => RunAsync(async () =>
    {
        var problems = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                _library ??= await LoadLibraryAsync();
                await Task.Run(() => _library.AddAsync(path));
            }
            catch (ModelChoiceNeededException e)
            {
                FileQuestion.Ask(path, e.Choices);
            }
            catch (Exception e) when (AppServices.CanShow(e))
            {
                problems.Add($"{Path.GetFileName(path)}: {AppServices.Describe(e)}");
            }
        }

        await UseOwnFilesAsync();
        Error = string.Join(Environment.NewLine, problems);
    });

    /// <summary>Goes to the chat when nothing is missing any more, but not before every file has its answer.</summary>
    private async Task UseOwnFilesAsync()
    {
        if (FileQuestion.IsOpen || _library is null || !await FinishWhenCompleteAsync())
        {
            await LoadAsync();
        }
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (IsDownloading)
        {
            return;
        }

        try
        {
            Error = "";
            await action();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    internal static string DescribeSize(long bytes) => bytes == 0 ? "Already on this PC" : Gb(bytes);

    public static string Gb(long bytes) => StarterSetup.Gb(bytes);

    private async Task FinishAsync()
    {
        await RememberAsync();
        IsReadyToTalk = !IsOnScreen;
        if (IsOnScreen)
        {
            Finished?.Invoke();
        }
    }

    /// <summary>Keeps the answers, and makes the profile the first time.</summary>
    private async Task RememberAsync()
    {
        bool Wants(SetupQuestion question, WishViewModel wish) => IsGuided ? wish.IsWanted : Parts.Any(p => p.Part.Asks == question && p.IsChosen);
        var (answers, isAutomatic) = (new SetupAnswers(SpokenLanguage, Wants(SetupQuestion.Pictures, Pictures), Wants(SetupQuestion.Moods, Moods)), IsGuided);
        await _storing;
        await Task.Run(async () =>
        {
            // The guess stood on the screen and nobody corrected it. What was chosen earlier stays.
            await AppSettings.UpdateAsync(AppFolders.Data, s => s with { Language = s.Language ?? answers.Language });
            await (await services.GetSetupKeeperAsync()).RememberAsync(answers, isAutomatic, _library!);
        });
        Mode.Current.ChoosesModels |= !isAutomatic;
        Better.IsWanted = false;
    }

    private async Task<ModelLibrary> LoadLibraryAsync()
    {
        var backends = await services.GetBackendsAsync();
        return await Task.Run(() => ModelLibrary.LoadAsync(AppFolders.Data, backends));
    }
}
