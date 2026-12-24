using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.App.Services;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;

namespace Sarunio.App.ViewModels;

/// <summary>Somebody in a scene, as the chat shows them.</summary>
public sealed record SpeakerViewModel(string Name, ImageSource? Portrait)
{
    /// <summary>Stands in for a missing portrait.</summary>
    public string Initial => Portrait is null && Name.Length > 0 ? Name[..1] : "";
}

/// <summary>One of the characters who can be in a scene.</summary>
public sealed partial class SceneMemberViewModel(string id, string name, Action changed) : ObservableObject
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;

    public string Id => id;

    public string Name => name;

    [ObservableProperty]
    public partial bool IsThere { get; set; }

    partial void OnIsThereChanged(bool value) => changed();
}

/// <content>Scenes: several characters in one conversation.</content>
public sealed partial class ChatViewModel
{
    /// <summary>The scene the chat is with, also when it cannot begin; null for one character.</summary>
    private Scene? _shownScene;

    /// <summary>Everybody in it who is still there, by their id.</summary>
    private Dictionary<string, SpeakerViewModel> _speakers = [];

    /// <summary>The scene in the box; null for a new one.</summary>
    private Scene? _editedScene;

    /// <summary>The chat is with several characters.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDrawHere), nameof(EditHint), nameof(LiveText), nameof(GoOnText), nameof(GoOnHint), nameof(StartText), nameof(TalkButtonName))]
    [NotifyCanExecuteChangedFor(nameof(ComposePictureCommand))]
    public partial bool IsScene { get; private set; }

    /// <summary>Everybody in the scene; empty for one character.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<SpeakerViewModel> Speakers { get; private set; } = [];

    /// <summary>There are enough characters for a scene.</summary>
    [ObservableProperty]
    public partial bool CanMakeScene { get; private set; }

    /// <summary>Pictures show one character.</summary>
    public bool CanDrawHere => IsReady && !IsScene;

    public string EditHint => IsScene ? "Change this scene" : "Edit this character";

    /// <summary>The scene cannot begin the way it is.</summary>
    [ObservableProperty]
    public partial bool NeedsScene { get; private set; }

    /// <summary>The box with who is in the scene is open.</summary>
    [ObservableProperty]
    public partial bool IsEditingScene { get; private set; }

    [ObservableProperty]
    public partial string SceneTitle { get; private set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<SceneMemberViewModel> SceneMembers { get; private set; } = [];

    /// <summary>Where they are and what is happening.</summary>
    [ObservableProperty]
    public partial string SceneSetting { get; set; } = "";

    /// <summary>Empty for the names of those who are there.</summary>
    [ObservableProperty]
    public partial string SceneName { get; set; } = "";

    /// <summary>Why the scene cannot be stored; empty when it can.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSceneProblem))]
    public partial string SceneProblem { get; private set; } = "";

    public bool HasSceneProblem => SceneProblem.Length > 0;

    /// <summary>The scene in the box exists already.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SceneButton))]
    public partial bool IsKnownScene { get; private set; }

    public string SceneButton => IsKnownScene ? "Save" : "Start";

    /// <summary>Opens the box for a new scene, with whoever the chat is with now in it.</summary>
    [RelayCommand]
    private Task NewSceneAsync() => OpenSceneAsync(null);

    /// <summary>Opens the box with the scene the chat is with.</summary>
    [RelayCommand]
    private Task EditSceneAsync() => OpenSceneAsync(_shownScene);

    private async Task OpenSceneAsync(Scene? scene)
    {
        try
        {
            var characters = await ConversationService.ListCharactersAsync(CancellationToken.None);
            var there = scene?.CharacterIds ?? _shownScene?.CharacterIds ?? (CharacterId is { } id ? [id] : []);
            SceneMembers = [.. characters.Select(c => new SceneMemberViewModel(c.Id, c.Name, SaveSceneCommand.NotifyCanExecuteChanged) { IsThere = there.Contains(c.Id) })];
            (_editedScene, IsKnownScene, SceneTitle) = (scene, scene is not null, scene is null ? "New scene" : "Change this scene");
            (SceneSetting, SceneName, SceneProblem) = (scene?.Setting ?? "", scene?.Name ?? "", "");
            CancelRemember();
            (IsEditingScene, IsComposingPicture) = (true, false);
            SaveSceneCommand.NotifyCanExecuteChanged();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            ShowError("The scene could not be opened", e);
        }
    }

    private bool CanSaveScene => SceneMembers.Count(m => m.IsThere) is >= Scene.FewestCharacters and <= Scene.MostCharacters;

    /// <summary>Stores the scene in the box, and the chat goes on with it. A new one starts at once.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveScene))]
    private async Task SaveSceneAsync()
    {
        try
        {
            // Who was there before keeps their place.
            var there = SceneMembers.Where(m => m.IsThere).Select(m => m.Id).ToList();
            var before = _editedScene?.CharacterIds.Where(there.Contains).ToList() ?? [];
            var scene = (_editedScene ?? new Scene { Id = Scene.CreateId(), MadeAt = DateTimeOffset.Now }) with
            {
                CharacterIds = [.. before, .. there.Except(before)],
                Setting = SceneSetting.Trim(),
                Name = SceneName.Trim(),
            };
            _ = Cast.Of(scene, await ConversationService.ListCharactersAsync(CancellationToken.None));
            await ConversationService.SaveSceneAsync(scene);
            IsWanted |= _editedScene is null;
            WaitingText = "";
            CancelScene();
            await ConversationService.ChooseCharacterAsync(scene.Id);
            await OpenAsync();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            SceneProblem = AppServices.Describe(e);
        }
    }

    /// <summary>Deletes the scene in the box, and the chat goes on with one of those who were in it.</summary>
    [RelayCommand]
    private async Task DeleteSceneAsync()
    {
        if (_editedScene is not { } scene || !await Confirm("Delete scene",
            "Delete this scene and everything that was said in it for good? It cannot be brought back. The characters stay, with what they remember about you."))
        {
            return;
        }

        try
        {
            CancelScene();
            WaitingText = "";
            await PauseAsync();
            await ConversationService.DeleteSceneAsync(scene.Id);
            await ConversationService.ChooseCharacterAsync(scene.CharacterIds.Count > 0 ? scene.CharacterIds[0] : "");
            await OpenAsync();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            ShowError("The scene could not be deleted", e);
        }
    }

    [RelayCommand]
    public void CancelScene() => (IsEditingScene, _editedScene) = (false, null);

    /// <summary>What the picker shows for a scene, also when somebody in it is gone.</summary>
    private static string TitleOf(Scene scene, IReadOnlyList<Character> characters)
    {
        var names = scene.CharacterIds.Select(id => characters.FirstOrDefault(c => c.Id == id)?.Name).OfType<string>().ToList();
        return scene.Name.Length > 0 ? scene.Name : names.Count > 0 ? string.Join(", ", names) : "Empty scene";
    }

    private async Task ShowSpeakersAsync(Cast? cast)
    {
        var speakers = new Dictionary<string, SpeakerViewModel>();
        foreach (var member in cast?.Members ?? [])
        {
            speakers[member.Id] = new SpeakerViewModel(member.Name, await LoadPortraitAsync(member.Id));
        }

        (_speakers, Speakers) = (speakers, [.. speakers.Values]);
    }

    /// <returns>Null for the only character, whose name is above the conversation.</returns>
    private SpeakerViewModel? FindSpeaker(Core.Llm.Participant? by) => by is null ? null : _speakers.GetValueOrDefault(by.Id) ?? new SpeakerViewModel(by.Name, null);

    private async Task ChangeSceneNarrationAsync(Scene scene, bool narrates)
    {
        try
        {
            // The conversation first: a reply may begin while the file is written.
            var changed = scene with { Narrates = narrates };
            var isTold = await TellConversationAsync(changed);
            await ConversationService.SaveSceneAsync(changed);
            _shownScene = changed;
            if (!isTold && !await TellConversationAsync(changed) && _isOpening)
            {
                await OpenAsync();
            }
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            ShowError("The scene could not be changed", e);
        }
    }

    /// <summary>The running conversation goes on with the changed scene from the next reply on, without a new start.</summary>
    /// <returns>False when no conversation of this scene is running.</returns>
    private async Task<bool> TellConversationAsync(Scene changed)
    {
        if (_conversation is not { Cast: { } cast } conversation || cast.Scene.Id != changed.Id)
        {
            return false;
        }

        var next = Cast.Of(changed, cast.Members);
        await conversation.Memory.ChangeSceneAsync(next);
        _conversation = conversation with { Character = next.ToCharacter(), Cast = next };
        return true;
    }
}
