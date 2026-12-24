using CommunityToolkit.Mvvm.ComponentModel;
using Sarunio.App.Services;
using Sarunio.Core;
using Sarunio.Core.Content;

namespace Sarunio.App.ViewModels;

/// <summary>The terms at the end of Help, and whether the user has accepted them. Used from the UI thread only.</summary>
public sealed partial class TermsViewModel : ObservableObject
{
    /// <summary>What is on the disk now, so showing it stores nothing.</summary>
    private bool _stored;

    /// <summary>The user has seen the terms to their end.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange), nameof(HasToRead))]
    public partial bool HasRead { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange), nameof(HasToRead))]
    public partial bool IsAccepted { get; set; }

    /// <summary>Turning it off needs no reading.</summary>
    public bool CanChange => HasRead || IsAccepted;

    public bool HasToRead => !CanChange;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; private set; } = "";

    public bool HasError => Error.Length > 0;

    /// <summary>The change the user made last, for whoever has to wait for it.</summary>
    public Task Storing { get; private set; } = Task.CompletedTask;

    public async Task LoadAsync()
    {
        await Storing;
        try
        {
            var settings = await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data));
            (Error, _stored) = ("", settings.AllowsUncensored);
            IsAccepted = _stored;
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }

    partial void OnIsAcceptedChanged(bool value)
    {
        if (value != _stored)
        {
            Storing = StoreAsync(value, Storing);
        }
    }

    private async Task StoreAsync(bool isAccepted, Task before)
    {
        _stored = isAccepted;
        await before;
        try
        {
            await Task.Run(() => AppSettings.UpdateAsync(AppFolders.Data, s => s with { AcceptedTerms = isAccepted ? UsageTerms.Version : 0 }));
            Error = "";
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Error = AppServices.Describe(e);
        }
    }
}
