using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.App.Services;
using Sarunio.Core;

namespace Sarunio.App.ViewModels;

/// <summary>Shows what the models got and answered, newest first. Follows the log only while the screen is open.</summary>
public sealed partial class DebugViewModel(Dispatcher dispatcher) : ObservableObject
{
    private const int MostShown = 500;

    public ObservableCollection<DebugEntry> Entries { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text))]
    public partial DebugEntry? Selected { get; set; }

    /// <summary>The selected entry in full.</summary>
    public string Text => Selected is null ? "" : Selected.Text.Length > 0 ? Selected.Text : Selected.Title;

    [ObservableProperty]
    public partial bool IsEmpty { get; private set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; private set; } = "";

    public bool HasError => Error.Length > 0;

    public void Open()
    {
        DebugLog.Added += OnAdded;
        Show();
    }

    public void Close() => DebugLog.Added -= OnAdded;

    [RelayCommand]
    private void Clear()
    {
        DebugLog.Clear();
        Show();
    }

    /// <summary>Only ever called for a file the user has chosen.</summary>
    public async Task SaveAsync(string path)
    {
        Error = "";
        try
        {
            await File.WriteAllTextAsync(path, DebugLog.Format(DebugLog.Read()));
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    private void Show()
    {
        Entries.Clear();
        foreach (var entry in DebugLog.Read().Reverse())
        {
            Entries.Add(entry);
        }

        (Selected, IsEmpty, Error) = (Entries.FirstOrDefault(), Entries.Count == 0, "");
    }

    private void OnAdded(DebugEntry entry) => dispatcher.InvokeAsync(() =>
    {
        Entries.Insert(0, entry);
        while (Entries.Count > MostShown)
        {
            Entries.RemoveAt(Entries.Count - 1);
        }

        IsEmpty = false;
        Selected ??= entry;
    }, DispatcherPriority.Background);
}
