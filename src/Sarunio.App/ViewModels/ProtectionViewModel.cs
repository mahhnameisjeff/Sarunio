using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.App.Services;
using Sarunio.Core;
using Sarunio.Core.Privacy;

namespace Sarunio.App.ViewModels;

/// <summary>Whether other programs can open the user's files, and a copy that they can. Used from the UI thread only.</summary>
public sealed partial class ProtectionViewModel : ObservableObject
{
    private CancellationTokenSource? _stop;
    private Task _work = Task.CompletedTask;
    private bool _isShowing;
    private bool _isAskedForKey;

    /// <summary>Asks before something that cannot be undone.</summary>
    public required Func<string, string, Task<bool>> Confirm { private get; init; }

    /// <summary>The switch. Changing it converts the files, which takes a moment.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint), nameof(CanShowKey))]
    public partial bool IsOn { get; set; }

    public string Hint => IsOn
        ? "Only Sarunio opens your characters, pictures and conversations, for you on this PC."
        : "Any program can open your characters, pictures and conversations now. Turned on, only Sarunio can, for you on this PC.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(CanShowKey))]
    [NotifyCanExecuteChangedFor(nameof(DeleteUnprotectedCopyCommand))]
    public partial bool IsBusy { get; private set; }

    public bool IsIdle => !IsBusy;

    /// <summary>What is being done, or how it went.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string Status { get; private set; } = "";

    public bool HasStatus => Status.Length > 0;

    /// <summary>From 0 to 1.</summary>
    [ObservableProperty]
    public partial double Progress { get; private set; }

    /// <summary>Empty while it is not shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsRecoveryKey), nameof(CanShowKey))]
    public partial string RecoveryKey { get; private set; } = "";

    public bool ShowsRecoveryKey => RecoveryKey.Length > 0;

    public bool CanShowKey => IsOn && IsIdle && !ShowsRecoveryKey;

    /// <summary>The conversations from before they were protected are still there, for everybody to read.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteUnprotectedCopyCommand))]
    public partial bool HasUnprotectedCopy { get; private set; }

    /// <summary>Where everything was copied to last.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExport))]
    public partial string ExportFolder { get; private set; } = "";

    public bool HasExport => ExportFolder.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; private set; } = "";

    public bool HasError
    {
        get => Error.Length > 0;
        set => Error = value ? Error : "";
    }

    /// <summary>
    /// For the start of an installed app that has saved nothing yet: protects what will be saved. A copy from a ZIP file
    /// is there to be carried around, so there the user decides.
    /// </summary>
    public static async Task StartProtectedAsync()
    {
        try
        {
            await Task.Run(async () =>
            {
                if (AppFolders.IsInstalled && FileProtection.IsFresh(AppFolders.Data))
                {
                    await FileProtection.TurnOnAsync(AppFolders.Data, DataKey.Create());
                }
            });
        }
        catch (Exception e) when (AppServices.IsExpected(e))
        {
            // The switch in Settings shows that nothing is protected, and says why when it is used.
            AppServices.Describe(e);
        }
    }

    /// <summary>Finishes what was stopped when the app was closed. Most of the time there is nothing to do.</summary>
    public Task FinishAsync() => RunAsync("", (progress, ct) => FileProtection.FinishAsync(AppFolders.Data, progress, ct));

    /// <summary>The next visit to the screen is for the recovery key, which the chat has asked to write down.</summary>
    public void AskForKey() => _isAskedForKey = true;

    [RelayCommand]
    private async Task LoadAsync()
    {
        HideRecoveryKey();
        ExportFolder = "";
        if (IsIdle)
        {
            (Status, Error) = ("", "");
            await ShowAsync();
        }

        if (_isAskedForKey && CanShowKey)
        {
            await ShowRecoveryKeyAsync();
        }

        _isAskedForKey = false;
    }

    private async Task ShowAsync()
    {
        try
        {
            var (vault, hasCopy) = await Task.Run(() => (Vault.Of(AppFolders.Data), FileProtection.HasUnprotectedCopy(AppFolders.Data)));
            _isShowing = true;
            (IsOn, HasUnprotectedCopy) = (vault.IsOn, hasCopy);
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
        finally
        {
            _isShowing = false;
        }
    }

    partial void OnIsOnChanged(bool value)
    {
        if (!_isShowing)
        {
            _ = ChangeAsync(value);
        }
    }

    private async Task ChangeAsync(bool isOn)
    {
        HideRecoveryKey();
        await RunAsync(isOn ? "Protecting your files…" : "Opening your files…", async (progress, ct) =>
        {
            if (isOn)
            {
                return await FileProtection.TurnOnAsync(AppFolders.Data, DataKey.Create(), progress, ct);
            }

            // So there is a file that says that the user has decided; see FileProtection.IsFresh.
            await AppSettings.UpdateAsync(AppFolders.Data, s => s with { HasSeenRecoveryKey = false }, ct);
            return await FileProtection.TurnOffAsync(AppFolders.Data, progress, ct);
        });
        if (isOn && IsOn)
        {
            await ShowRecoveryKeyAsync();
        }
    }

    [RelayCommand]
    private async Task ShowRecoveryKeyAsync()
    {
        try
        {
            RecoveryKey = await Task.Run(async () =>
            {
                await AppSettings.UpdateAsync(AppFolders.Data, s => s with { HasSeenRecoveryKey = true });
                return Vault.Of(AppFolders.Data).Key?.RecoveryKey ?? "";
            });
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    [RelayCommand]
    private void HideRecoveryKey() => RecoveryKey = "";

    [RelayCommand(CanExecute = nameof(CanDeleteUnprotectedCopy))]
    private async Task DeleteUnprotectedCopyAsync()
    {
        if (!await Confirm("Delete the unprotected copy", "Are your conversations all there? Then delete the copy from before they were protected. This cannot be undone."))
        {
            return;
        }

        try
        {
            await Task.Run(() => FileProtection.DeleteUnprotectedCopy(AppFolders.Data));
            await ShowAsync();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    private bool CanDeleteUnprotectedCopy => IsIdle && HasUnprotectedCopy;

    /// <summary>Copies everything into a new folder where any program can open it.</summary>
    /// <param name="parent">Where to put the new folder.</param>
    public async Task ExportAsync(string parent)
    {
        ExportFolder = "";
        var folder = "";
        await RunAsync("Copying your files…", async (progress, ct) =>
        {
            folder = await FileExport.ExportAsync(AppFolders.Data, parent, progress, ct);
            return [];
        });
        ExportFolder = folder;
    }

    [RelayCommand]
    private void OpenExport() => Process.Start(new ProcessStartInfo(ExportFolder) { UseShellExecute = true })?.Dispose();

    /// <summary>Ends what is running. It goes on at the next start.</summary>
    public async Task StopAsync()
    {
        _stop?.Cancel();
        await _work;
    }

    /// <param name="status">Empty to stay quiet when all goes well.</param>
    private Task RunAsync(string status, Func<IProgress<ProtectionProgress>, CancellationToken, Task<IReadOnlyList<string>>> work)
    {
        // One after another: the switch cannot be used meanwhile, but the app may still be finishing what it started.
        var before = _work;
        return _work = DoAsync();

        async Task DoAsync()
        {
            await before;
            using var stop = new CancellationTokenSource();
            (_stop, IsBusy, Status, Error, Progress) = (stop, status.Length > 0, status, "", 0);
            var progress = new Progress<ProtectionProgress>(p => Progress = _stop == stop ? (double)p.Done / Math.Max(p.Total, 1) : Progress);
            try
            {
                var problems = await Task.Run(() => work(progress, stop.Token), stop.Token);
                if (problems.Count > 0)
                {
                    Error = $"{(problems.Count == 1 ? "One file stays" : $"{problems.Count} files stay")} as before, because another program uses them or they are damaged: "
                        + string.Join(", ", problems.Take(3).Select(p => Path.GetRelativePath(AppFolders.Data, Path.Combine(AppFolders.Data, p)))) + ". Sarunio tries again at the next start.";
                }
            }
            catch (OperationCanceledException)
            {
                // The app is closing.
            }
            catch (Exception e) when (AppServices.CanShow(e))
            {
                Error = AppServices.Describe(e);
            }
            finally
            {
                (_stop, IsBusy, Status) = (null, false, "");
            }

            await ShowAsync();
        }
    }
}
