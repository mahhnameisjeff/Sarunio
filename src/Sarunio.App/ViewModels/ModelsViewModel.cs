using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.App.Services;
using Sarunio.Core.Setup;
using Sarunio.Core;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;

namespace Sarunio.App.ViewModels;

/// <summary>One line of the short list on the Models screen.</summary>
public sealed record ModelInUseViewModel(ModelInUse Model)
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Model.Title;

    public string Size => Model.SizeBytes > 0 ? FirstRunViewModel.Gb(Model.SizeBytes) : "";

    public Wpf.Ui.Controls.SymbolRegular Icon => Model.Works ? ModelItemViewModel.IconOf(Model.Role) : Wpf.Ui.Controls.SymbolRegular.Warning24;
}

/// <summary>The Models screen: the library, and the profiles made from it. Used from the UI thread only.</summary>
public sealed partial class ModelsViewModel(AppServices services, ChatViewModel chat) : ObservableObject
{
    private readonly SemaphoreSlim _storing = new(1, 1);
    private BackendRegistry? _backends;
    private ModelLibrary? _library;
    private VerifiedSets? _verified;
    private Profiles? _profiles;
    private CancellationTokenSource? _test;

    /// <summary>What the user has added since the note about it was closed.</summary>
    private readonly List<ModelItemViewModel> _added = [];

    public ObservableCollection<ModelItemViewModel> Models { get; } = [];

    /// <summary>The same models for the screen, in one group for each type there is, in the order of <see cref="ModelRole"/>.</summary>
    public ICollectionView ModelsByType => field ??= new ListCollectionView(Models)
    {
        GroupDescriptions = { new PropertyGroupDescription(nameof(ModelItemViewModel.Role)) { CustomSort = PropertyGroupDescription.CompareNameAscending } },
    };

    public ObservableCollection<ProfileItemViewModel> ProfileItems { get; } = [];

    /// <summary>The combinations that were checked together, by name, for the Profiles tab.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> VerifiedNames { get; private set; } = [];

    /// <summary>What the characters use, in plain words, for someone who does not choose models.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ModelInUseViewModel> InUse { get; private set; } = [];

    /// <summary>Asks the user before something is removed: title and question in, answer out.</summary>
    public Func<string, string, Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(true);

    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsBusy { get; private set; }

    public bool IsIdle => !IsBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; set; } = "";

    public bool HasError
    {
        get => Error.Length > 0;
        set => Error = value ? Error : "";
    }

    /// <summary>What was added, and whether the characters use it. Empty when nothing was, or the user has read it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAddedNote))]
    public partial string AddedNote { get; private set; } = "";

    public bool HasAddedNote => AddedNote.Length > 0;

    /// <summary>Empty when there is nothing to do.</summary>
    [ObservableProperty]
    public partial string AddedButton { get; private set; } = "";

    /// <summary>Open when a file does not say what it is for.</summary>
    public FileQuestionViewModel FileQuestion => field ??= new(RunAsync, AddAsync);

    /// <summary>Reads everything again, because the files may have changed since the last visit.</summary>
    [RelayCommand]
    public Task LoadAsync() => RunAsync(async () =>
    {
        CloseAddedNote();

        // Gone before anything is read. A card that is still shown would take a change, and the new one would not show it.
        Models.Clear();
        ProfileItems.Clear();
        _backends = await services.GetBackendsAsync();
        var library = _library = await Task.Run(() => ModelLibrary.LoadAsync(AppFolders.Data, _backends));
        if (Mode.Current.IsSimple)
        {
            InUse = await Task.Run<IReadOnlyList<ModelInUseViewModel>>(async () =>
                [.. ModelsInUse.List(library, await Profiles.LoadAsync(AppFolders.Data), await StarterCatalog.LoadAsync(AppFolders.Starter)).Select(m => new ModelInUseViewModel(m))]);
            return;
        }

        _verified = await Task.Run(() => VerifiedSets.LoadAsync(AppFolders.Starter));
        VerifiedNames = [.. _verified.Verified.Select(s => $"{s.Name}: verified on {s.VerifiedOn}, {s.Gpu}")];
        _profiles = await Task.Run(() => Profiles.LoadAsync(AppFolders.Data));
        foreach (var entry in _library.Entries)
        {
            Models.Add(await CreateItemAsync(entry));
        }

        ShowProfiles();
        await EstimateAsync();
    });

    /// <summary>Adds files one by one. One that cannot be used does not stop the others.</summary>
    [RelayCommand]
    public Task AddFilesAsync(IReadOnlyList<string> paths) => RunAsync(async () =>
    {
        Error = "";
        CloseAddedNote();
        var problems = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                await AddAsync(path, null);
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

        Error = string.Join(Environment.NewLine, problems);
    });

    /// <summary>Shows a model that was downloaded, and offers to use it.</summary>
    internal async Task ShowDownloadedAsync(StarterModel model)
    {
        await LoadAsync();
        await RunAsync(() =>
        {
            _added.AddRange(Models.Where(m => m.Role == model.Role && string.Equals(Path.GetFileName(m.Entry.Source.Path), model.FileName, StringComparison.OrdinalIgnoreCase)).Take(1));
            DescribeAdded();
            return Task.CompletedTask;
        });
    }

    /// <summary>Points a model at its file again after that was moved.</summary>
    internal Task RelocateAsync(ModelItemViewModel model, string path) => RunAsync(async () =>
    {
        var entry = await Task.Run(() => _library!.RelocateAsync(model.Entry.Id, path));
        Models[Models.IndexOf(model)] = await CreateItemAsync(entry);
        ShowProfiles();
        await EstimateAsync();
    });

    /// <summary>Puts a model into the profile in use, in place of the one that does the same job.</summary>
    internal Task UseForConversationAsync(ModelItemViewModel model) => RunAsync(async () =>
    {
        var profile = UsedProfile;
        var id = profile?.Id ?? Core.Conversation.TalkModels.ProfileId;
        var others = Models.Where(m => m.IsInUse && m.Entry.Role != model.Entry.Role).Select(m => profile?.Models.FirstOrDefault(p => p.Id == m.Entry.Id) ?? new ProfileModel(m.Entry.Id));
        var changed = new ModelProfile { Id = id, Name = profile?.Name ?? "Talk", Models = [.. others, new ProfileModel(model.Entry.Id)] };
        await Task.Run(async () =>
        {
            await _profiles!.SaveAsync(changed);
            await _profiles.SetActiveAsync(id);
        });
        ShowProfiles();
        await EstimateAsync();
        DescribeAdded();
        await ChangeChatAsync();
    });

    /// <summary>The button of the note about a model that was added.</summary>
    public Task UseAddedAsync() => _added is [var model] ? UseForConversationAsync(model) : Task.CompletedTask;

    [RelayCommand]
    private void CloseAddedNote()
    {
        _added.Clear();
        DescribeAdded();
    }

    public void StopTest() => _test?.Cancel();

    /// <summary>Waits until the last change is on the disk.</summary>
    public async Task WaitForStoringAsync()
    {
        await _storing.WaitAsync();
        _storing.Release();
    }

    [RelayCommand]
    private Task AddProfileAsync() => RunAsync(async () =>
    {
        if (_profiles is null)
        {
            return;
        }

        var number = 1;
        while (_profiles.Find($"profile-{number}") is not null)
        {
            number++;
        }

        // Starts as the one in use, for there it is a small change the user wants. One that does not work is not worth copying.
        var models = Models.Where(m => m.IsInUse).Select(m => m.HasProblem ? Models.FirstOrDefault(o => o.Role == m.Role && !o.HasProblem) : m)
            .OfType<ModelItemViewModel>().Select(m => UsedProfile?.Models.FirstOrDefault(p => p.Id == m.Entry.Id) ?? new ProfileModel(m.Entry.Id));
        var profile = new ModelProfile { Id = $"profile-{number}", Name = $"Profile {number}", Models = [.. models] };
        await Task.Run(() => _profiles.SaveAsync(profile));
        ProfileItems.Add(new ProfileItemViewModel(this, profile, isActive: false));
        await EstimateAsync();
    });

    internal ModelRole? RoleOf(string id) => _library?.Find(id)?.Role;

    internal IReadOnlyList<ModelOption> OptionsFor(ModelRole role) =>
        [new ModelOption("", "None"), .. Models.Where(m => m.Entry.Role == role).Select(m => new ModelOption(m.Entry.Id, m.Title))];

    internal Task StoreAsync(ModelItemViewModel model) => StoreAsync(() => _library!.UpdateAsync(model.Entry));

    /// <param name="hasOtherModels">When it is the profile in use, the conversation goes on with them.</param>
    internal async Task StoreAsync(ProfileItemViewModel profile, bool hasOtherModels)
    {
        await StoreAsync(() => _profiles!.SaveAsync(profile.Profile));
        if (hasOtherModels && profile.IsActive)
        {
            await ChangeChatAsync();
        }
    }

    /// <summary>A conversation goes on with the models that were just chosen. One that is not running is left for the next visit to the chat.</summary>
    private async Task ChangeChatAsync()
    {
        if (chat.IsOpen)
        {
            var before = chat.Error;
            await chat.UseNewModelsAsync();
            Error = chat.HasError ? chat.Error : Error == before ? "" : Error;
        }
    }

    internal Task TestAsync(ModelItemViewModel model, CancellationToken ct) => RunAsync(async () =>
    {
        (model.TestResult, model.TestFailed, model.IsTesting) = ("Testing…", false, true);
        using var test = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _test = test;
        try
        {
            using var use = await services.UseModelsAsync("the model is tested", test.Token);

            // An image model that fits next to the conversation leaves it alone. Otherwise the conversation gives up
            // its models for the test, and takes them back on the next visit to the chat.
            if (!await services.TryLoadBesideAsync(model.Entry, test.Token))
            {
                await chat.PauseAsync();
            }

            model.TestResult = await services.TestAsync(model.Entry, test.Token);
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            (model.TestResult, model.TestFailed) = (AppServices.Describe(e), true);
        }
        catch (OperationCanceledException)
        {
            model.TestResult = "";
        }
        finally
        {
            (_test, model.IsTesting) = (null, false);
        }

        await EstimateAsync();
    });

    internal Task RemoveAsync(ModelItemViewModel model) => RunAsync(async () =>
    {
        if (_profiles!.Using(model.Entry.Id) is { Count: > 0 } users)
        {
            Error = $"{model.Title} is used by the profile {string.Join(", ", users.Select(p => p.Name))}. Choose another model there first.";
            return;
        }

        if (await Confirm("Remove model", $"Remove {model.Title} from the library? The file stays on your disk."))
        {
            await Task.Run(() => _library!.RemoveAsync(model.Entry.Id));
            Models.Remove(model);
            _added.Remove(model);
            ShowProfiles();
            await EstimateAsync();
            DescribeAdded();
        }
    });

    /// <summary>Switches to a profile. The conversation goes on with the new models.</summary>
    internal Task UseAsync(ProfileItemViewModel profile) => RunAsync(async () =>
    {
        profile.IsSwitching = true;
        try
        {
            await Task.Run(() => _profiles!.SetActiveAsync(profile.Profile.Id));
            foreach (var item in ProfileItems)
            {
                item.IsActive = item == profile;
            }

            MarkUsed();
            await chat.UseNewModelsAsync();
            Error = chat.Error;
        }
        finally
        {
            profile.IsSwitching = false;
        }

        await EstimateAsync();
    });

    internal Task DeleteAsync(ProfileItemViewModel profile) => RunAsync(async () =>
    {
        if (await Confirm("Delete profile", $"Delete the profile {profile.Profile.Name}? Its models stay in the library."))
        {
            await Task.Run(() => _profiles!.RemoveAsync(profile.Profile.Id));
            ProfileItems.Remove(profile);
        }
    });

    private async Task AddAsync(string path, IBackendFactory? backend)
    {
        var entry = await Task.Run(() => _library!.AddAsync(path, backend?.Role, backend?.Id));
        var item = await CreateItemAsync(entry);
        item.IsJustAdded = true;
        Models.Add(item);
        _added.Add(item);
        ShowProfiles();
        await EstimateAsync();
        DescribeAdded();
    }

    /// <summary>A model that was added is not in use by that, which nobody would guess.</summary>
    private void DescribeAdded() => (AddedNote, AddedButton) = _added switch
    {
        [] => ("", ""),
        [{ HasProblem: true } one] => ($"{one.Title} was added, but it does not work yet. {one.Problem}", ""),
        [{ IsInUse: true } one] => ($"{one.Title} was added, and your characters use it.", ""),
        [var one] => (Models.FirstOrDefault(m => m.IsInUse && m.Role == one.Role) is { } used
            ? $"{one.Title} was added. Your characters still use {used.Title}." : $"{one.Title} was added. Your characters do not use it yet.", "Use this one"),
        _ when _added.TrueForAll(m => m.IsInUse) => ($"{_added.Count} models were added, and your characters use them.", ""),
        _ => ($"{_added.Count} models were added. Your characters do not use all of them yet: open one and press “Use this one”.", ""),
    };

    private async Task<ModelItemViewModel> CreateItemAsync(ModelEntry entry)
    {
        var usesGpu = _backends!.TryGet(entry.Role, entry.Backend, out var backend) && backend.UsesGpu;
        if (backend is null)
        {
            return new ModelItemViewModel(this, entry, null, usesGpu, $"This version has no engine called '{entry.Backend}'.");
        }

        if (entry.Source.Path is not { } path || !await Task.Run(() => File.Exists(path)))
        {
            return new ModelItemViewModel(this, entry, null, usesGpu, "The file was moved or deleted.") { IsLost = true };
        }

        if (!await Task.Run(() => backend.IsInstalled))
        {
            return new ModelItemViewModel(this, entry, null, usesGpu, $"Needs “{backend.PartName ?? backend.DisplayName}”, an optional part of the app. Add it on the Settings screen.");
        }

        try
        {
            return new ModelItemViewModel(this, entry, await Task.Run(() => ModelFileInspector.InspectAsync(path)), usesGpu, _library!.FindRefusal(entry));
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            return new ModelItemViewModel(this, entry, null, usesGpu, AppServices.Describe(e));
        }
    }

    private void ShowProfiles()
    {
        IsEmpty = Models.Count == 0;
        ProfileItems.Clear();
        foreach (var profile in _profiles!.All)
        {
            ProfileItems.Add(new ProfileItemViewModel(this, profile, profile == UsedProfile));
        }
    }

    /// <summary>The profile conversations use; null when there is none yet.</summary>
    private ModelProfile? UsedProfile => _profiles?.Active ?? _profiles?.Find(Core.Conversation.TalkModels.ProfileId);

    /// <summary>Marks what a conversation would use: the models of the profile, else the first of each kind.</summary>
    private void MarkUsed()
    {
        var profile = UsedProfile;
        var ids = profile?.Models.Select(m => m.Id).ToList() ?? [];
        var ordered = Models.OrderBy(m => ids.IndexOf(m.Entry.Id) is >= 0 and var i ? i : int.MaxValue).ToList();
        foreach (var model in Models)
        {
            var used = ordered.First(m => m.Entry.Role == model.Entry.Role);
            model.IsInUse = used == model;
            model.UseHint = $"Takes the place of {used.Title}{(profile is null ? "" : $" in the profile {profile.Name}")}, and a running conversation goes on with it";
        }
    }

    /// <summary>Says for every model alone, and for every profile as a whole, whether it fits right now.</summary>
    private async Task EstimateAsync()
    {
        MarkUsed();
        var budget = await services.GetBudgetAsync();
        foreach (var model in Models.Where(m => m.File is not null))
        {
            var (entry, file) = (model.Entry, model.File!);
            model.Problem = _library!.FindRefusal(entry) ?? await Task.Run(() => _backends!.TryGet(entry.Role, entry.Backend, out var backend) ? backend.FindProblem(file, entry.Settings) : null) ?? "";
        }

        static ModelLoad Load(ModelItemViewModel model) => new(model.File!, model.Entry.Settings, model.UsesGpu);

        // A chat model is never alone: these are loaded before it, and it gets what they leave.
        var others = FitEstimator.EstimateTogether(
            [.. Models.Where(m => m is { IsInUse: true, HasProblem: false, File: not null, Role: ModelRole.Stt or ModelRole.Tts or ModelRole.Embedding }).Select(Load)], budget)
            .Where(f => f.Level != FitLevel.Red).ToList();
        var left = new MemoryBudget(budget.GpuBytes - others.Sum(f => f.GpuBytes), budget.RamBytes - others.Sum(f => f.RamBytes));
        foreach (var model in Models.Where(m => m.File is not null))
        {
            var usable = model.IsChat ? left : budget;
            (model.UsableGpuBytes, model.OthersGpuBytes) = (usable.GpuBytes, budget.GpuBytes - usable.GpuBytes);
            model.FitsAlone = model.IsChat && FitEstimator.Estimate(Load(model), budget).Level == FitLevel.Green;
            model.Fit = model.HasProblem ? null : FitEstimator.Estimate(Load(model), usable);
        }

        foreach (var item in ProfileItems)
        {
            var used = item.Profile.Models
                .Select(m => (Model: Models.FirstOrDefault(i => i.Entry.Id == m.Id), m.ContextSize))
                .Where(m => m.Model?.File is not null)
                .Select(m => (new ModelLoad(m.Model!.File!, m.ContextSize is { } c ? m.Model.Entry.Settings with { ContextSize = c } : m.Model.Entry.Settings, m.Model.UsesGpu), m.Model.Entry.Role))
                .ToList();
            var fit = ProfileFit.Estimate(used, budget);
            item.Level = fit.Talking;
            item.FitShare = ModelItemViewModel.ShareOf(fit.TalkingGpuBytes, budget.GpuBytes);
            var memory = $"{fit.TalkingGpuBytes / (double)(1L << 30):F1} of {budget.GpuBytes / (double)(1L << 30):F1} GB";
            var portraits = fit.Drawing switch
            {
                FitLevel.Yellow => ". Portraits are drawn more slowly, partly from RAM",
                FitLevel.Red => ". The image model is too big for this PC",
                _ => "",
            };
            item.FitText = item.Level switch
            {
                null => "Choose models for this profile",
                FitLevel.Green => $"Fits together for talking, {memory}{portraits}",
                FitLevel.Yellow => $"Partly on the processor while talking, slower, {memory}{portraits}",
                _ => $"Too big for this PC together{portraits}",
            };
            (item.IsVerified, item.Verification, item.VerificationDetails) = await Task.Run(() => Verify(item));
        }
    }

    /// <summary>Whether the profile's chat model, speech recognition and voice were checked together.</summary>
    private (bool IsVerified, string Text, string Details) Verify(ProfileItemViewModel item)
    {
        ModelEntry? Entry(string id) => _library?.Find(id);
        if (Entry(item.Chat) is not { } chat || Entry(item.SpeechToText) is not { } speech || Entry(item.Voice) is not { } voice)
        {
            return (false, "", "");
        }

        return _verified?.Find(chat, speech, voice) switch
        {
            { Passed: true } set => (true, $"Verified together on {set.VerifiedOn}, {set.Gpu}", set.Results),
            { } set => (false, $"Checked together on {set.VerifiedOn}, {set.Gpu}, and did not pass. {set.Problems}. A smaller chat model or another voice works better.", set.Results),
            null => (false, "Unverified: these models were not checked together. They may still work well; the verified combinations are listed below.", ""),
        };
    }

    /// <summary>One after another, so quick changes cannot overtake each other on their way to the disk.</summary>
    private async Task StoreAsync(Func<Task> store)
    {
        await _storing.WaitAsync();
        try
        {
            await Task.Run(store);
            await EstimateAsync();
            DescribeAdded();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
        finally
        {
            _storing.Release();
        }
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (IsBusy)
        {
            return;
        }

        Edits.Commit();

        // Leaving a text box stores its change at the very moment a button is pressed, so the button has to wait.
        IsBusy = true;
        await _storing.WaitAsync();
        try
        {
            await action();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
        finally
        {
            _storing.Release();
            IsBusy = false;
        }
    }
}
