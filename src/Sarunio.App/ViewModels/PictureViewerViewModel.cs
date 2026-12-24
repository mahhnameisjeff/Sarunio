using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.App.Services;
using Sarunio.Core;
using Sarunio.Core.Characters;

namespace Sarunio.App.ViewModels;

/// <summary>A character's pictures in full size, one at a time, over the screen that opened them. Used from the UI thread only.</summary>
public sealed partial class PictureViewerViewModel : ObservableObject
{
    private readonly CharacterStore _store = new(AppFolders.Data);
    private string _characterId = "";
    private string _characterName = "";

    /// <summary>Changes with every opening and closing, so whatever is still being read for an earlier one is left out.</summary>
    private int _visit;

    private Task _showing = Task.CompletedTask;

    /// <summary>Asks the user before a picture is deleted: title and question in, answer out.</summary>
    public Func<string, string, Task<bool>> Confirm { get; init; } = (_, _) => Task.FromResult(true);

    /// <summary>The character has another portrait or one picture less: its id, and the path of the deleted picture or null.</summary>
    public Func<string, string?, Task> Changed { get; init; } = (_, _) => Task.CompletedTask;

    /// <summary>Tells the user what went wrong. The viewer is closed then, because it would cover the message.</summary>
    public Action<string> Failed { get; init; } = _ => { };

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    /// <summary>All of the character's pictures, newest first, for the strip of small ones.</summary>
    public ObservableCollection<PictureItemViewModel> Items { get; } = [];

    /// <summary>The one that is shown large; null for a portrait that is not among the pictures, for example one that was added by hand.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Caption), nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    public partial PictureItemViewModel? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    /// <summary>Null when the file cannot be shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Caption))]
    public partial ImageSource? Picture { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Caption))]
    [NotifyCanExecuteChangedFor(nameof(UseAsPortraitCommand))]
    public partial bool IsPortrait { get; private set; }

    /// <summary>Which picture is shown, and whether it is the portrait.</summary>
    public string Caption => Selected is not { } item ? ""
        : $"{Items.IndexOf(item) + 1} of {Items.Count}" + (IsPortrait ? " · portrait" : "") + (Picture is null ? " · cannot be shown" : "");

    public bool CanBrowse => Items.Count > 1;

    /// <param name="path">The picture to show first; null, or one that is gone, for the portrait.</param>
    public async Task OpenAsync(string characterId, string characterName, string? path)
    {
        Close();
        var visit = _visit;
        (_characterId, _characterName) = (characterId, characterName);
        try
        {
            var (paths, first) = await Task.Run(() =>
            {
                var all = _store.ListPictures(characterId);
                return (all, all.FirstOrDefault(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase))
                    ?? all.FirstOrDefault(p => _store.IsPortrait(characterId, p)) ?? all.FirstOrDefault());
            });
            if (visit != _visit)
            {
                return;
            }

            foreach (var each in paths)
            {
                Items.Add(new PictureItemViewModel(each));
            }

            OnPropertyChanged(nameof(CanBrowse));
            if (Items.FirstOrDefault(i => i.Path == first) is { } item)
            {
                Selected = item;
                await _showing;
            }
            else
            {
                var portrait = await Task.Run(() => Pictures.Load(_store.FindPortrait(characterId), isLarge: true));
                (Picture, IsPortrait) = visit == _visit ? (portrait, true) : (Picture, IsPortrait);
            }
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Fail(e);
            return;
        }

        if (visit == _visit)
        {
            IsOpen = HasSelection || Picture is not null;
            _ = LoadThumbnailsAsync(visit);
        }
    }

    /// <summary>The ones next to the shown picture first, because those are in sight.</summary>
    private async Task LoadThumbnailsAsync(int visit)
    {
        var shown = Selected is { } selected ? Items.IndexOf(selected) : 0;
        foreach (var item in Items.Index().OrderBy(i => Math.Abs(i.Index - shown)).Select(i => i.Item).ToList())
        {
            var thumbnail = await Task.Run(() => Pictures.Load(item.Path));
            if (visit != _visit)
            {
                return;
            }

            item.Thumbnail = thumbnail;
        }
    }

    partial void OnSelectedChanged(PictureItemViewModel? value) => _showing = value is null ? Task.CompletedTask : ShowAsync(value);

    private async Task ShowAsync(PictureItemViewModel item)
    {
        var id = _characterId;
        try
        {
            var (picture, isPortrait) = await Task.Run(() => (Pictures.Load(item.Path, isLarge: true), _store.IsPortrait(id, item.Path)));

            // The user may have gone on to another one meanwhile, or closed it.
            if (item == Selected)
            {
                (Picture, IsPortrait) = (picture, isPortrait);
            }
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            if (item == Selected)
            {
                Fail(e);
            }
        }
    }

    [RelayCommand]
    private Task PreviousAsync() => MoveAsync(-1);

    [RelayCommand]
    private Task NextAsync() => MoveAsync(1);

    /// <summary>After the last one comes the first again.</summary>
    private Task MoveAsync(int step)
    {
        if (CanBrowse && Selected is { } item)
        {
            Selected = Items[(Items.IndexOf(item) + step + Items.Count) % Items.Count];
        }

        return _showing;
    }

    private bool CanUseAsPortrait => !IsPortrait;

    /// <summary>Makes the picture that is shown the character's portrait.</summary>
    [RelayCommand(CanExecute = nameof(CanUseAsPortrait))]
    private async Task UseAsPortraitAsync()
    {
        if (Selected is not { } item)
        {
            return;
        }

        var id = _characterId;
        try
        {
            await Task.Run(() => _store.UseAsPortraitAsync(id, item.Path));
            await Changed(id, null);
            if (item == Selected)
            {
                IsPortrait = true;
            }
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Fail(e);
        }
    }

    /// <returns>A file name for the picture that is shown; null when none of the character's pictures is.</returns>
    public string? SuggestFile() => Selected is { } item ? Pictures.SuggestFile(_characterName, item.Path) : null;

    /// <summary>Copies the picture that is shown to where the user wants it, for any program to open.</summary>
    public async Task SaveAsync(string target)
    {
        if (Selected is not { } item)
        {
            return;
        }

        try
        {
            await Pictures.SaveAsync(item.Path, target);
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Fail(e);
        }
    }

    /// <summary>Moves the picture that is shown to the recycle bin, and shows the one after it.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task DeleteAsync()
    {
        if (Selected is not { } item || !await Confirm("Delete picture", AskToDelete(IsPortrait)))
        {
            return;
        }

        var (id, visit) = (_characterId, _visit);
        try
        {
            await Task.Run(() => _store.DeletePictureAsync(id, item.Path));
            if (visit == _visit)
            {
                var index = Items.IndexOf(item);
                if (item == Selected && CanBrowse)
                {
                    // Before it leaves the list, which would otherwise show none.
                    Selected = Items[index + 1 < Items.Count ? index + 1 : index - 1];
                }

                Items.Remove(item);
                OnPropertyChanged(nameof(CanBrowse));
                OnPropertyChanged(nameof(Caption));
                if (Items.Count == 0)
                {
                    Close();
                }
            }

            await Changed(id, item.Path);
            await _showing;
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            Fail(e);
        }
    }

    /// <returns>The question before a picture is deleted.</returns>
    public static string AskToDelete(bool isPortrait) =>
        (isPortrait ? "This is the portrait; the newest other picture takes its place. " : "") + "You can get the picture back from the recycle bin.";

    private void Fail(Exception e)
    {
        Close();
        Failed(AppServices.Describe(e));
    }

    [RelayCommand]
    public void Close()
    {
        _visit++;
        IsOpen = false;
        Selected = null;
        Items.Clear();
        OnPropertyChanged(nameof(CanBrowse));
        (Picture, IsPortrait) = (null, false);
    }
}
