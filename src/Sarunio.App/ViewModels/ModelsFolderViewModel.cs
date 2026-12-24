using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.App.Services;
using Sarunio.Core;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;

namespace Sarunio.App.ViewModels;

/// <summary>
/// Where downloaded models go, to see and to change, and a way to bring the others there. Setup and the Settings screen
/// share it, so both show a move that is going on. Used from the UI thread only.
/// </summary>
/// <param name="pauseChat">Ends a conversation, so nothing uses the models.</param>
public sealed partial class ModelsFolderViewModel(AppServices services, Func<Task> pauseChat) : ObservableObject
{
    /// <summary>For whatever cannot be done meanwhile.</summary>
    internal const string WaitForMove = "Your models are being moved. Wait until that is done, or stop it.";

    private readonly Dictionary<Func<Task>, Func<bool>> _screens = [];
    private CancellationTokenSource? _stop;
    private Task _moving = Task.CompletedTask;
    private bool _isClosing;

    /// <summary>Null until it was loaded.</summary>
    public ModelsFolder? Folder { get; private set; }

    /// <summary>Measured when it was loaded. Null when there is nothing to measure.</summary>
    public FreeSpace? FreeSpace { get; private set; }

    [ObservableProperty]
    public partial string Location { get; private set; } = "";

    /// <summary>How much is free there, or why it cannot be used at the moment.</summary>
    [ObservableProperty]
    public partial string Note { get; private set; } = "";

    /// <summary>Its drive is not connected, or somebody has deleted it.</summary>
    [ObservableProperty]
    public partial bool IsMissing { get; private set; }

    /// <summary>The user has chosen it, and can go back to the usual one.</summary>
    [ObservableProperty]
    public partial bool IsChosen { get; private set; }

    /// <summary>Which models are still somewhere else; empty when there is nothing to move.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMove))]
    public partial string Elsewhere { get; private set; } = "";

    public bool CanMove => Elsewhere.Length > 0 && !IsMoving;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMove), nameof(IsIdle))]
    public partial bool IsMoving { get; private set; }

    public bool IsIdle => !IsMoving;

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    public partial string ProgressText { get; private set; } = "";

    /// <summary>Why the folder the user has just chosen cannot be used, or what could not be moved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; private set; } = "";

    public bool HasError => Error.Length > 0;

    /// <summary>For each screen that shows this. Doing it again changes nothing.</summary>
    /// <param name="reload">Looks at everything on the screen again, this included: what has to be downloaded and what fits depend on the folder.</param>
    /// <param name="isBusy">Whether it is downloading or removing something.</param>
    internal void Follow(Func<Task> reload, Func<bool> isBusy) => _screens[reload] = isBusy;

    public async Task LoadAsync()
    {
        var (folder, problem, space, move) = await Task.Run(async () =>
        {
            var folder = await ModelsFolder.LoadAsync(AppFolders.Data);
            var problem = folder.FindProblem();
            return (folder, problem, problem is null ? FreeSpace.Look(folder.FullPath, AppFolders.Root) : null, problem is null ? await PlanAsync(folder) : null);
        });
        (Folder, FreeSpace, Error) = (folder, space, "");
        (Location, IsChosen, IsMissing) = (folder.FullPath, folder.IsChosen, problem is not null);
        Note = problem ?? (space!.Models.FreeBytes is { } free ? $"{StarterSetup.Gb(free)} free on {space.Models.Name}" : "How much is free there cannot be measured.")
            + (folder.IsInOneDrive ? $"{Environment.NewLine}This folder is in OneDrive, which would upload the models." : "");
        Elsewhere = move is not { ModelCount: > 0 and var count } ? ""
            : $"{(count == 1 ? "1 model" : $"{count} models")} ({StarterSetup.Gb(move.TotalBytes)}) {(count == 1 ? "is" : "are")} still in {string.Join(" and ", move.Folders)}.";
    }

    private async Task<ModelMover> CreateMoverAsync() =>
        new(await ModelLibrary.LoadAsync(AppFolders.Data, await services.GetBackendsAsync()), await StarterCatalog.LoadAsync(AppFolders.Starter));

    private async Task<ModelMove?> PlanAsync(ModelsFolder folder)
    {
        try
        {
            return await (await CreateMoverAsync()).PlanAsync(folder);
        }
        catch (Exception e) when (AppServices.IsExpected(e))
        {
            // The library cannot be read, which the screen itself says. The folder can still be changed.
            return null;
        }
    }

    private async Task ReloadAsync()
    {
        foreach (var reload in _screens.Keys.ToList())
        {
            await reload();
        }
    }

    /// <summary>From now on models go to another folder. The old one stays in use when the app cannot use the new one.</summary>
    /// <param name="folder">Null for the one of the app.</param>
    public async Task ChooseAsync(string? folder)
    {
        if (IsMoving)
        {
            Error = WaitForMove;
            return;
        }

        try
        {
            Error = "";
            await Task.Run(() => ModelsFolder.ChooseAsync(AppFolders.Data, folder));
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
            return;
        }

        await ReloadAsync();
    }

    [RelayCommand]
    private Task UseDefaultAsync() => ChooseAsync(null);

    [RelayCommand]
    private Task CheckAgainAsync() => ReloadAsync();

    /// <summary>Brings the models here that the app has put elsewhere. Nobody is asked first, because nothing is lost and it can be stopped.</summary>
    [RelayCommand]
    private async Task MoveAsync()
    {
        if (IsMoving || Folder is not { } folder)
        {
            return;
        }

        if (_screens.Values.Any(isBusy => isBusy()))
        {
            Error = "Something is being downloaded or removed. Wait until that is done.";
            return;
        }

        using var stop = new CancellationTokenSource();
        (_stop, IsMoving, Error, Progress) = (stop, true, "", 0);
        ProgressText = services.ModelsUsedFor is { Length: > 0 } use ? $"Waiting until {use}…" : "Getting ready…";
        var problem = "";
        try
        {
            var moving = MoveNowAsync(folder, stop.Token);
            _moving = moving;
            problem = Describe(await moving);
        }
        catch (OperationCanceledException)
        {
            // What has moved stays in the new folder, and the rest is still where it was.
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            problem = AppServices.Describe(e);
        }
        finally
        {
            (_stop, IsMoving) = (null, false);
        }

        if (!_isClosing)
        {
            await ReloadAsync();
            Error = problem;
        }
    }

    private async Task<MoveResult> MoveNowAsync(ModelsFolder folder, CancellationToken ct)
    {
        using var use = await services.UseModelsAsync("your models are moved", ct);
        await pauseChat();
        var manager = await services.GetModelsAsync();
        var progress = new ProgressReader((share, text, _) =>
        {
            if (_stop is { IsCancellationRequested: false })
            {
                (Progress, ProgressText) = (share, text);
            }
        });
        return await Task.Run(
            async () =>
            {
                await manager.UnloadExceptAsync([], ct);
                return await (await CreateMoverAsync()).MoveAsync(folder, progress, ct);
            },
            ct);
    }

    private static string Describe(MoveResult result)
    {
        static string List(IEnumerable<string> names) => string.Join(", ", names);
        return string.Join(" ", new[]
        {
            result.NameTaken.Count switch
            {
                0 => null,
                1 => $"This folder already has another file called {result.NameTaken[0]}, so that model stays where it is. Rename or remove the file, then move again.",
                _ => $"This folder already has other files called {List(result.NameTaken)}, so those models stay where they are. Rename or remove the files, then move again.",
            },
            result.InUse.Count == 0 ? null
                : $"Another program still uses {List(result.InUse)}, so the old copy is deleted the next time Sarunio starts.",
        }.OfType<string>());
    }

    [RelayCommand]
    private void Stop()
    {
        ProgressText = "Stopping…";
        _stop?.Cancel();
    }

    /// <summary>Stops a move and waits until nothing is half done, because the app is closing.</summary>
    public async Task StopAsync()
    {
        _isClosing = true;
        Stop();
        await Task.WhenAny(_moving);
    }

    /// <summary>For the start of the app: cleans up when it was closed by force in the middle of a move, or could not delete an old file.</summary>
    public async Task FinishMoveAsync()
    {
        try
        {
            await Task.Run(async () =>
            {
                if (ModelMover.IsUnfinished(AppFolders.Data))
                {
                    await (await CreateMoverAsync()).FinishAsync();
                }
            });
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            // Every model works all the same, so this is only written down. The next start tries again.
            AppServices.Describe(e);
        }
    }
}