using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Globalization;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.App.Services;
using Sarunio.Core;
using Sarunio.Core.Content;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Setup;
using Sarunio.Core.Speech;
using Sarunio.Core.Voice;
using ControlAppearance = Wpf.Ui.Controls.ControlAppearance;

namespace Sarunio.App.ViewModels;

/// <summary>One bubble in the transcript.</summary>
public sealed partial class MessageViewModel(int id, bool isUser) : ObservableObject
{
    [RelayCommand]
    private void Copy()
    {
        try
        {
            System.Windows.Clipboard.SetText(Text);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another program holds the clipboard.
        }
    }

    public int Id => id;

    public bool IsUser => isUser;

    /// <summary>Who said it, in a scene; null for the user and when there is only one character.</summary>
    public SpeakerViewModel? Speaker { get; init; }

    public bool HasSpeaker => Speaker is not null;

    /// <summary>Said out of character, so it is no part of the conversation.</summary>
    public bool IsAside { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHappening))]
    public partial string Text { get; set; } = "";

    /// <summary>The user told what happens and did not say it, so it stands between the messages; see <see cref="Happening"/>.</summary>
    public bool IsHappening => IsUser && Happening.Find(Text) is not null;

    /// <summary>Where the picture is, for a picture drawn in the conversation; null for words.</summary>
    public string? PicturePath { get; init; }

    public bool IsPicture => PicturePath is not null;

    /// <summary>Loaded in the background, so the transcript shows at once.</summary>
    [ObservableProperty]
    public partial ImageSource? Picture { get; set; }

    /// <summary>The character has not seen this picture, and it can be shown; see <see cref="ChatViewModel.ShowToCharacterCommand"/>.</summary>
    [ObservableProperty]
    public partial bool IsUnseen { get; set; }

    /// <summary>How many messages of the conversation came before it; null for pictures, asides and replies still being written.</summary>
    public int? Position { get; set; }

    /// <summary>The user said it, and can change it; see <see cref="ChatViewModel.EditCommand"/>.</summary>
    public bool CanEdit => IsUser && !IsAside && !IsPicture;

    /// <summary>Words of the conversation, which the character can be told never to forget; see <see cref="ChatViewModel.RememberCommand"/>.</summary>
    public bool CanRemember => !IsAside && !IsPicture;

    /// <summary>What is said under the message once the character will not forget it; empty before.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRemembered))]
    public partial string RememberedText { get; set; } = "";

    public bool IsRemembered => RememberedText.Length > 0;

    /// <summary>When it was said; null for a picture, or where that is not known.</summary>
    public DateTimeOffset? SaidAt { get; init; }

    /// <summary>When it was said, in the user's time format; empty when that is not known.</summary>
    public string Time => SaidAt is { } said ? Reading.FormatTime(said, DateTimeOffset.Now, CultureInfo.CurrentCulture) : "";

    public bool HasTime => SaidAt is not null;
}

/// <summary>How the user directs the character in this conversation; see <see cref="OutOfCharacter"/>.</summary>
/// <param name="Rule">As it is stored.</param>
/// <param name="Text">With names, as people read it.</param>
public sealed record DirectionViewModel(string Rule, string Text);

/// <summary>The chat screen. Lives as long as the app, so the conversation survives a look at another screen.</summary>
/// <param name="changesStored">Waits for a change that was made on another screen a moment ago.</param>
public sealed partial class ChatViewModel(ConversationService service, Func<Task> changesStored, Dispatcher dispatcher) : ObservableObject
{
    private CancellationTokenSource? _stop;
    private ConversationLoop? _loop;
    private Task _running = Task.CompletedTask;
    private PreparedConversation? _conversation;
    private int _lastMessageId;

    /// <summary>Older ones are remembered but not shown, so a long conversation opens quickly.</summary>
    private const int MostShown = 200;

    private string? _characterId;

    /// <summary>The chat is being shown or started.</summary>
    private bool _isOpening;
    private bool _openAgain;

    /// <summary>The character has another conversation or memory now than the one in use.</summary>
    private bool _hasOtherConversation;

    /// <summary>The conversation had to stop while the character was still thinking about an answer.</summary>
    private bool _owesAnswer;
    private bool _isShowingCharacters;

    /// <summary>The box for typing should get the focus.</summary>
    public event Action? InputWanted;

    public ObservableCollection<MessageViewModel> Messages { get; } = [];

    /// <summary>Asks the user before a conversation is left behind: title and question in, answer out.</summary>
    public Func<string, string, Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(true);

    /// <summary>Nobody expects to be listened to while looking at another screen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLiveElsewhere))]
    public partial bool IsOnScreen { get; set; }

    /// <summary>The user looks at another screen, and the conversation goes on behind it: a reply is still spoken, and the models stay loaded.</summary>
    public bool IsLiveElsewhere => (IsReady || IsChangingModel) && !IsOnScreen;

    /// <summary>The conversation gives up a model for another one, and then goes on by itself.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLiveElsewhere), nameof(LiveText))]
    public partial bool IsChangingModel { get; private set; }

    /// <summary>What the conversation is doing meanwhile, for the note on the other screens.</summary>
    public string LiveText => IsChangingModel ? "Loading the new model…" : State switch
    {
        ConversationState.Transcribing or ConversationState.Thinking => IsScene ? "They are thinking." : $"{CharacterName} is thinking.",
        ConversationState.Speaking => IsScene ? "They are speaking." : $"{CharacterName} is speaking.",

        // Also while the talk key is held: nothing that is said there arrives.
        _ => IsScene ? "They do not hear you on this screen." : $"{CharacterName} does not hear you on this screen.",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Initial), nameof(LiveText), nameof(InputHint), nameof(StartText), nameof(TalkButtonName))]
    public partial string CharacterName { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Initial))]
    [NotifyCanExecuteChangedFor(nameof(OpenPortraitCommand))]
    public partial ImageSource? Portrait { get; private set; }

    /// <summary>The size of the conversation's letters, from the settings.</summary>
    [ObservableProperty]
    public partial double MessageFontSize { get; private set; } = Reading.FontSize(TextSize.Normal);

    /// <summary>From one line of a message to the next, from the settings.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LatestReplyHeight))]
    public partial double MessageLineHeight { get; private set; } = Reading.LineHeight(TextSize.Normal, LineSpacing.Normal);

    /// <summary>Three lines of the latest reply, for the small window.</summary>
    public double LatestReplyHeight => MessageLineHeight * 3;

    /// <summary>Less room around messages and a smaller portrait.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PortraitSize))]
    public partial bool IsCompact { get; private set; }

    public double PortraitSize => IsCompact ? 40 : 56;

    /// <summary>Each message shows when it was said.</summary>
    [ObservableProperty]
    public partial bool ShowsTimes { get; private set; }

    private void ShowReading(AppSettings settings)
    {
        (MessageFontSize, MessageLineHeight) = (Reading.FontSize(settings.TextSize), Reading.LineHeight(settings.TextSize, settings.LineSpacing));
        (IsCompact, ShowsTimes) = (settings.IsCompact, settings.ShowsTimes);
    }

    /// <summary>The character's pictures in full size, while the user looks at them.</summary>
    public PictureViewerViewModel Viewer => field ??= new PictureViewerViewModel
    {
        Confirm = (title, question) => Confirm(title, question),
        Changed = ShowChangedPicturesAsync,
        Failed = problem => PictureProblem = problem,
    };

    private bool HasPortrait => Portrait is not null;

    [RelayCommand(CanExecute = nameof(HasPortrait), AllowConcurrentExecutions = true)]
    private Task OpenPortraitAsync() => OpenViewerAsync(null);

    /// <summary>Shows a picture of the transcript large, among the character's other pictures.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task OpenPictureAsync(MessageViewModel? message) => message?.PicturePath is { } path ? OpenViewerAsync(path) : Task.CompletedTask;

    /// <param name="path">The picture to show first; null for the portrait.</param>
    private Task OpenViewerAsync(string? path) => _characterId is { } id ? Viewer.OpenAsync(id, CharacterName, path) : Task.CompletedTask;

    /// <summary>Shows the new portrait, and takes a deleted picture out of the transcript.</summary>
    private async Task ShowChangedPicturesAsync(string characterId, string? deleted)
    {
        foreach (var shown in Messages.Where(m => deleted is not null && string.Equals(m.PicturePath, deleted, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            Messages.Remove(shown);
        }

        if (characterId == _characterId)
        {
            Portrait = await LoadPortraitAsync(characterId);
        }
    }

    /// <summary>The box with what the character should never forget is open.</summary>
    [ObservableProperty]
    public partial bool IsRemembering { get; private set; }

    /// <summary>What the character should never forget, to be changed by the user first.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(KeepInMindCommand))]
    public partial string ToRemember { get; set; } = "";

    /// <summary>What happens when it is kept, or why this character cannot.</summary>
    [ObservableProperty]
    public partial string RememberHint { get; private set; } = "";

    private MessageViewModel? _remembered;

    /// <summary>Opens the box with who said what, ready to be kept or put into other words.</summary>
    [RelayCommand(CanExecute = nameof(IsReady))]
    private void Remember(MessageViewModel? message)
    {
        if (_conversation is not { } conversation || message is not { CanRemember: true })
        {
            return;
        }

        var character = conversation.Memory.Character;
        _remembered = character.RemembersUser ? message : null;
        RememberHint = !character.RemembersUser
            ? $"{character.Name} {(IsScene ? "do" : "does")} not remember you between conversations. Turn that on first, under Memory on the Characters screen."
            : (IsScene ? "Everyone here who remembers you knows" : $"{character.Name} knows")
                + $" this from the next answer on, in every conversation. Put it into other words if you like, for example \"{conversation.Settings.UserName} is allergic to nuts.\"";
        ToRemember = Core.Characters.LastingMemory.Quote(message.IsUser ? conversation.Settings.UserName : message.Speaker?.Name ?? character.Name, message.Text);
        (IsRemembering, IsComposingPicture, IsEditingScene) = (true, false, false);
        KeepInMindCommand.NotifyCanExecuteChanged();
    }

    private bool CanKeepInMind => _remembered is not null && !string.IsNullOrWhiteSpace(ToRemember);

    /// <summary>The character never forgets what is in the box.</summary>
    [RelayCommand(CanExecute = nameof(CanKeepInMind))]
    private async Task KeepInMindAsync()
    {
        var (message, fact) = (_remembered, ToRemember);
        CancelRemember();
        if (_conversation is not { } conversation || message is null)
        {
            return;
        }

        try
        {
            if (await Task.Run(() => conversation.Memory.PinAsync(fact)))
            {
                message.RememberedText = $"{(IsScene ? "They" : CharacterName)} will remember this";
                if (State == ConversationState.Idle)
                {
                    // It changes the start of the prompt, which the next reply would have to wait for.
                    conversation.Memory.ReadAhead();
                }
            }
        }
        catch (IOException e)
        {
            RememberProblem = AppServices.Describe(e);
        }
    }

    [RelayCommand]
    public void CancelRemember() => (IsRemembering, _remembered) = (false, null);

    /// <summary>Why something could not be kept in mind; empty when all is well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRememberProblem))]
    public partial string RememberProblem { get; private set; } = "";

    /// <summary>Closing the note forgets it.</summary>
    public bool HasRememberProblem
    {
        get => RememberProblem.Length > 0;
        set => RememberProblem = value ? RememberProblem : "";
    }

    /// <summary>The box for wishes about the picture is open.</summary>
    [ObservableProperty]
    public partial bool IsComposingPicture { get; private set; }

    /// <summary>
    /// What the user wants in the picture, such as "at night" or "close-up"; may stay empty for this moment. For something
    /// else it is what the picture is of.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DrawPictureCommand))]
    public partial string PictureWishes { get; set; } = "";

    /// <summary>The picture is not of this moment, but of what the user writes. Off again each time the box opens.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DrawPictureCommand))]
    [NotifyPropertyChangedFor(nameof(PictureIsOfMoment), nameof(PictureHint), nameof(PictureExample), nameof(LongestWishes))]
    public partial bool PictureIsOther { get; set; }

    /// <summary>The other choice of the two.</summary>
    public bool PictureIsOfMoment
    {
        get => !PictureIsOther;
        set => PictureIsOther = !value;
    }

    /// <summary>The words go to the image model as they are. Only for users who choose models themselves.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PictureHint), nameof(PictureExample), nameof(LongestWishes))]
    public partial bool PictureUsesExactWords { get; set; }

    private PictureSubject PictureSubject => !PictureIsOther ? PictureSubject.Moment : PictureUsesExactWords ? PictureSubject.ExactWords : PictureSubject.Words;

    /// <summary>What the choice draws, in a sentence or two.</summary>
    public string PictureHint => PictureSubject switch
    {
        PictureSubject.Words => "A few words are enough, the rest is thought up for you. It does not have to do with the conversation.",
        PictureSubject.ExactWords => "The image model gets your words as they are, so describe everything that is to be seen.",
        _ => "This draws what is happening now. Add wishes if you like, or leave it empty.",
    };

    public string PictureExample => PictureSubject switch
    {
        PictureSubject.Words => "For example: an old photo of you, a battle, a black cat",
        PictureSubject.ExactWords => "For example: film still, wide shot, a ship in a storm, cold light, rain",
        _ => "For example: full body, a red umbrella, at night, close-up, I am there too",
    };

    /// <summary>In characters. Whoever writes for an image model writes more.</summary>
    public int LongestWishes => PictureSubject == PictureSubject.ExactWords ? 1500 : 300;

    /// <summary>This picture starts from the portrait, so the character looks the same. Set from Settings each time the box opens.</summary>
    [ObservableProperty]
    public partial bool PictureKeepsFace { get; set; } = true;

    /// <summary>The character knows that the user took this picture. Off again each time the box opens.</summary>
    [ObservableProperty]
    public partial bool PictureIsNoticed { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ComposePictureCommand))]
    public partial bool IsDrawing { get; private set; }

    /// <summary>From 0 to 1.</summary>
    [ObservableProperty]
    public partial double DrawingProgress { get; private set; }

    [ObservableProperty]
    public partial string DrawingStatus { get; private set; } = "";

    /// <summary>Why the last picture failed; empty when it did not.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPictureProblem))]
    public partial string PictureProblem { get; private set; } = "";

    /// <summary>Closing the note forgets it.</summary>
    public bool HasPictureProblem
    {
        get => PictureProblem.Length > 0;
        set => PictureProblem = value ? PictureProblem : "";
    }

    private CancellationTokenSource? _drawing;

    /// <summary>Whose picture is being drawn, and when nothing more is stored for it.</summary>
    private (string CharacterId, TaskCompletionSource End)? _drawnNow;

    private bool CanComposePicture => IsReady && !IsDrawing && !IsScene;

    /// <summary>Opens the box for wishes about a picture of this moment.</summary>
    [RelayCommand(CanExecute = nameof(CanComposePicture))]
    private void ComposePicture()
    {
        CancelRemember();
        CancelScene();
        (IsComposingPicture, PictureProblem, PictureKeepsFace, PictureIsNoticed) = (true, "", _conversation?.Settings.KeepsFace ?? true, false);
        (PictureIsOther, PictureUsesExactWords) = (false, false);
    }

    /// <summary>Something else than this moment has to be named.</summary>
    private bool CanDrawPicture => !PictureIsOther || !string.IsNullOrWhiteSpace(PictureWishes);

    /// <summary>Draws what is happening now with the wishes from the box, or what they name.</summary>
    [RelayCommand(CanExecute = nameof(CanDrawPicture))]
    private async Task DrawPictureAsync()
    {
        if (_conversation is { } conversation && !IsDrawing && CanDrawPicture
            && await DrawAsync(conversation, PictureSubject, PictureWishes.Trim(), PictureKeepsFace, PictureIsNoticed && !PictureIsOther, null))
        {
            PictureWishes = "";
        }
    }

    /// <summary>The character agreed to send a picture. One at a time: another one meanwhile would only wait for the first.</summary>
    /// <param name="messages">The conversation up to there.</param>
    private async Task SendPictureAsync(PreparedConversation conversation, IReadOnlyList<ChatMessage> messages)
    {
        try
        {
            if (IsDrawing || !await service.IsPictureAskedForAsync(conversation, messages, CancellationToken.None) || IsDrawing || _conversation?.Loop != conversation.Loop)
            {
                return;
            }
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            PictureProblem = AppServices.Describe(e);
            return;
        }

        await DrawAsync(conversation, PictureSubject.Moment, PictureRequest.DescribeWish(conversation.Memory.Character.Name, conversation.Settings.UserName, messages), conversation.Settings.KeepsFace,
            isNoticed: false, messages);
    }

    /// <param name="offered">The conversation up to where the character agreed to send it; null when the user draws it.</param>
    /// <returns>Whether there is a picture.</returns>
    private async Task<bool> DrawAsync(PreparedConversation conversation, PictureSubject subject, string wishes, bool keepsFace, bool isNoticed, IReadOnlyList<ChatMessage>? offered)
    {
        (IsComposingPicture, IsDrawing, DrawingProgress, PictureProblem, DrawingStatus) = (false, true, 0, "", "Getting ready to draw…");
        using var drawing = new CancellationTokenSource();
        _drawing = drawing;
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _drawnNow = (conversation.Character.Id, end);
        DrawnScene? drawn = null;
        var hasPaused = false;
        try
        {
            drawn = await service.DrawSceneAsync(conversation, subject, wishes, keepsFace, isNoticed, offered,
                async () =>
                {
                    hasPaused = true;
                    await PauseAsync();
                },
                new Progress<string>(text => DrawingStatus = text), new Progress<double>(value => DrawingProgress = value), drawing.Token);
            if (_characterId == conversation.Character.Id)
            {
                var shown = new MessageViewModel(0, isUser: false) { PicturePath = drawn.Path };
                Messages.Add(shown);
                MarkUnseenPictures();
                shown.Picture = await Task.Run(() => Pictures.LoadPreview(drawn.Path));
            }
        }
        catch (OperationCanceledException)
        {
            // The user stopped it.
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            PictureProblem = AppServices.Describe(e);
        }
        finally
        {
            (_drawing, _drawnNow, IsDrawing, DrawingStatus) = (null, null, false, "");
            end.SetResult();
        }

        if (hasPaused && IsOnScreen)
        {
            // It gave up its models for the picture; the conversation goes on where it was.
            await StartAsync();
        }

        return drawn is not null;
    }

    /// <summary>Lets the character see a picture it knows of, from the user's next words on.</summary>
    [RelayCommand]
    private async Task ShowToCharacterAsync(MessageViewModel? message)
    {
        if (_conversation is { } conversation && message?.PicturePath is { } path)
        {
            message.IsUnseen = false;
            try
            {
                await Task.Run(() => conversation.Memory.ShowPictureAsync(Path.GetFileName(path)));
            }
            catch (IOException e)
            {
                PictureProblem = AppServices.Describe(e);
            }
        }
    }

    /// <summary>Marks the pictures the character has not seen. Without a running conversation none can be shown.</summary>
    private void MarkUnseenPictures()
    {
        var unseen = _conversation?.Memory.UnseenPictures ?? [];
        foreach (var message in Messages)
        {
            message.IsUnseen = message.PicturePath is { } path && unseen.Contains(Path.GetFileName(path));
        }
    }

    /// <summary>Closes the box for wishes, or stops the picture that is being drawn.</summary>
    [RelayCommand]
    private void CancelPicture()
    {
        IsComposingPicture = false;
        _drawing?.Cancel();
    }

    /// <summary>Stands in for a missing portrait.</summary>
    public string Initial => Portrait is null && CharacterName.Length > 0 ? CharacterName[..1] : "";

    /// <summary>Everyone there is to talk to.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ModelOption> Characters { get; private set; } = [];

    /// <summary>Who the chat is with. Null only while the list changes.</summary>
    [ObservableProperty]
    public partial string? CharacterId { get; set; }

    /// <summary>The character also describes what it does. Stored with the character, like the switch in the editor.</summary>
    [ObservableProperty]
    public partial bool Narrates { get; set; }

    private Core.Characters.Character? _shownCharacter;

    partial void OnNarratesChanged(bool value)
    {
        if (_shownScene is { } scene)
        {
            if (scene.Narrates != value)
            {
                _ = ChangeSceneNarrationAsync(scene, value);
            }
        }
        else if (_shownCharacter is { } character && character.Narrates != value)
        {
            _ = ChangeNarrationAsync(character, value);
        }
    }

    private async Task ChangeNarrationAsync(Core.Characters.Character character, bool narrates)
    {
        try
        {
            // The conversation first: a reply may begin while the file is written. Again afterwards, because the character
            // may have been edited meanwhile.
            await TellConversationAsync(character with { Narrates = narrates });
            var changed = await ConversationService.ChangeAsync(character, c => c with { Narrates = narrates });
            _shownCharacter = changed;
            if (!await TellConversationAsync(changed) && _isOpening)
            {
                await OpenAsync();
            }
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            ShowError("The character could not be changed", e);
        }
    }

    /// <summary>The running conversation goes on with the changed character from the next reply on, without a new start.</summary>
    /// <returns>False when no conversation with this character is running.</returns>
    private async Task<bool> TellConversationAsync(Core.Characters.Character changed)
    {
        if (_conversation is not { } conversation || conversation.Character.Id != changed.Id)
        {
            return false;
        }

        await conversation.Memory.ChangeCharacterAsync(changed);
        _conversation = conversation with { Character = changed };
        return true;
    }

    /// <summary>What the user is typing.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string Input { get; set; } = "";

    /// <summary>False when the microphone does not work and the user has to type.</summary>
    [ObservableProperty]
    public partial bool HasMicrophone { get; private set; } = true;

    /// <summary>Why the microphone does not work. Empty when it does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHint))]
    public partial string Hint { get; private set; } = "";

    public bool HasHint => Hint.Length > 0;

    /// <summary>Models of this conversation that do not work well together, in plain words; empty when all is well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAdvice))]
    public partial string Advice { get; private set; } = "";

    /// <summary>Closing the note only hides it until the next conversation.</summary>
    public bool HasAdvice
    {
        get => Advice.Length > 0;
        set => Advice = value ? Advice : "";
    }

    /// <summary>The files are protected, and the user has never seen the key that opens them elsewhere.</summary>
    [ObservableProperty]
    public partial bool HasKeyNote { get; private set; }

    /// <summary>Until the next conversation, like the advice.</summary>
    [RelayCommand]
    private void CloseKeyNote() => HasKeyNote = false;

    /// <summary>What has changed on this PC since the last time; null when nothing has, or the user has read it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNews), nameof(NewsButton))]
    public partial SetupNews? News { get; private set; }

    public bool HasNews => News is not null;

    /// <summary>Empty when there is nothing to do about it.</summary>
    public string NewsButton => News?.Action switch
    {
        NewsAction.OpenSetup => "Open Setup",
        NewsAction.OpenModels => "Open Models",
        _ => "",
    };

    /// <summary>Lasting news the user has closed. It comes again only after it was solved in between.</summary>
    private SetupNews? _closedNews;

    [RelayCommand]
    private void CloseNews() => (_closedNews, News) = (News is { IsLasting: true } ? News : null, null);

    /// <summary>What was said once stays until the user has read it, and what lasts goes when it is solved.</summary>
    private void ShowNews(SetupNews? news)
    {
        _closedNews = news is null ? null : _closedNews;
        News = news is not null && news != _closedNews ? news : News is { IsLasting: true } ? null : News;
    }

    /// <summary>Shows how long replies take, and the models in use.</summary>
    [ObservableProperty]
    public partial bool ShowsDetails { get; private set; }

    /// <summary>The character's description is too long; it is shortened on the Characters screen.</summary>
    [ObservableProperty]
    public partial bool NeedsCharacters { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveText))]
    public partial ConversationState State { get; private set; }

    /// <summary>What the microphone hears, from 0 to 1.</summary>
    [ObservableProperty]
    public partial double Level { get; private set; }

    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    /// <summary>How long the last reply took; empty before the first one.</summary>
    [ObservableProperty]
    public partial string Timings { get; private set; } = "";

    /// <summary>The models in use, for the tooltip.</summary>
    [ObservableProperty]
    public partial string Details { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDrawHere), nameof(IsLiveElsewhere), nameof(CanBegin))]
    [NotifyCanExecuteChangedFor(nameof(SendCommand), nameof(TakeBackCommand), nameof(ComposePictureCommand), nameof(GoOnCommand), nameof(EditCommand), nameof(RememberCommand))]
    public partial bool IsReady { get; private set; }

    /// <summary>
    /// The chat shows who is there and what was said last, and no model is loaded. The character wakes up when the
    /// user begins: with the talk button, or by writing.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanBegin), nameof(TalkButtonName), nameof(InputHint))]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial bool IsResting { get; private set; }

    /// <summary>The user can press the talk button or write, whether the character is awake or not.</summary>
    public bool CanBegin => IsReady || IsResting;

    /// <summary>Under the talk button while the character rests.</summary>
    public string StartText => IsScene ? "Start the scene" : $"Talk to {CharacterName}";

    /// <summary>What screen readers call the talk button while nobody speaks.</summary>
    public string TalkButtonName => IsResting ? StartText : "Hold to talk";

    /// <summary>The user wants to talk. From then on a visit to the chat also starts it; before that, it only shows who is there.</summary>
    public bool IsWanted { get; set; }

    /// <summary>What happens to words that were written while the character rested; empty when there are none. They stay in the box until they are sent.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWaitingText))]
    public partial string WaitingText { get; private set; } = "";

    public bool HasWaitingText => WaitingText.Length > 0;

    [ObservableProperty]
    public partial bool HasNoCharacter { get; private set; }

    /// <summary>Empty when all is well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; private set; } = "";

    public bool HasError => Error.Length > 0;

    [ObservableProperty]
    public partial string ErrorTitle { get; private set; } = "";

    /// <summary>The problem is solved on the Models screen.</summary>
    [ObservableProperty]
    public partial bool NeedsModels { get; private set; }

    /// <summary>A model is not there. Trying again cannot help before it is, so that is not what the user should press.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModelsButtonLook), nameof(TryAgainLook), nameof(SetupButton))]
    public partial bool IsModelMissing { get; private set; }

    public ControlAppearance ModelsButtonLook => IsModelMissing ? ControlAppearance.Primary : ControlAppearance.Secondary;

    public ControlAppearance TryAgainLook => IsModelMissing ? ControlAppearance.Secondary : ControlAppearance.Primary;

    /// <summary>For someone who does not choose models.</summary>
    public string SetupButton => IsModelMissing ? "Finish setup" : "Check this PC";

    /// <summary>The problem is solved on the Settings screen.</summary>
    [ObservableProperty]
    public partial bool NeedsSettings { get; private set; }

    /// <summary>Off at first: the app only reacts to a voice without a button once the user wants that.</summary>
    [ObservableProperty]
    public partial bool IsHandsFree { get; set; }

    /// <summary>How to use the key from the settings that talks while another app is in front, such as "hold F9"; null when there is none.</summary>
    [ObservableProperty]
    public partial string? TalkKeyName { get; set; }

    partial void OnTalkKeyNameChanged(string? value) => UpdateStatus();

    /// <summary>Starts the conversation, or goes on with it when its models were changed. Does nothing when all is well.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    public Task StartAsync()
    {
        IsWanted = true;
        return OpenAsync();
    }

    /// <summary>For a visit to the chat: starts it when the user wants to talk, and only shows it before that. See <see cref="IsResting"/>.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    public async Task OpenAsync()
    {
        if (IsWanted)
        {
            Status = IsResting ? "Getting ready…" : Status;
            (IsLoading, IsResting) = (true, false);
        }

        if (_isOpening)
        {
            // Something changed meanwhile, for example the character, or the user wants to talk now. It looks again when it is done.
            _openAgain = true;
            return;
        }

        _isOpening = true;
        try
        {
            do
            {
                _openAgain = false;
                await OpenOnceAsync();
            }
            while (_openAgain);
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            // What was written stays in the box, and is not sent behind the user's back later.
            (IsResting, WaitingText) = (false, "");
            ShowError("Not ready to talk yet", e);
        }
        finally
        {
            (_isOpening, IsLoading) = (false, false);
        }
    }

    /// <summary>A conversation runs or is being loaded, or it ended with a problem that another model may solve.</summary>
    public bool IsOpen => IsWanted && (IsLoading || IsReady || HasError);

    /// <summary>Whether that conversation is with this character, alone or in a scene.</summary>
    public bool IsOpenWith(string characterId) =>
        IsOpen && (_shownScene is { } scene ? scene.CharacterIds.Contains(characterId) : _shownCharacter?.Id == characterId);

    /// <summary>
    /// Another model was chosen on another screen. The conversation goes on with it at once, also behind that screen:
    /// loading takes long, and whoever comes back wants to talk. All other changes wait for the next visit. While the
    /// character rests there is nothing to load yet.
    /// </summary>
    public async Task UseNewModelsAsync()
    {
        if (!IsWanted)
        {
            return;
        }

        if (_isOpening)
        {
            _openAgain = true;
            return;
        }

        IsChangingModel = true;
        try
        {
            await StartAsync();
        }
        finally
        {
            IsChangingModel = false;
        }
    }

    /// <summary>An age under 18 came up, and an uncensored model never goes on then. Another one answers what the user said last.</summary>
    private async Task UseUsualModelAsync(PreparedConversation conversation)
    {
        service.NoteMinor(conversation.ConversationId);
        if (_conversation == conversation)
        {
            await PauseAsync();
            _owesAnswer = true;
            await UseNewModelsAsync();
        }
    }

    private static Task<System.Windows.Media.Imaging.BitmapImage?> LoadPortraitAsync(string characterId) =>
        Task.Run(() => Pictures.Load(new Core.Characters.CharacterStore(AppFolders.Data).FindPortrait(characterId)));

    /// <summary>Shows who is there and what was said last. That takes a moment only: it reads files, and loads no model.</summary>
    private async Task RestAsync(string characterId)
    {
        var settings = await ConversationService.LoadSettingsAsync(CancellationToken.None);
        ShowSettings(settings);
        await ShowOtherConversationAsync(characterId);
        if (Messages.Count == 0 && await ConversationService.FindConversationAsync(characterId, CancellationToken.None) is { } saved)
        {
            ShowSaved(saved.Messages, saved.Pictures, saved.SaidAt, characterId);
        }

        if (!IsWanted)
        {
            IsResting = true;
            UpdateStatus();
        }

        // Afterwards, because it looks at the whole PC. What it finds is better known before the models are loaded.
        var review = await service.ReviewSetupAsync(CancellationToken.None);
        ShowNews(review.News);
        if (review.HasChangedCharacters)
        {
            await ShowWhoAsync();
        }
    }

    /// <summary>Empties the transcript when the chat was with somebody else, or in another conversation.</summary>
    private async Task ShowOtherConversationAsync(string characterId)
    {
        if (_hasOtherConversation || _characterId != characterId)
        {
            _hasOtherConversation = false;
            await ClearAsync();
            _characterId = characterId;
        }
    }

    private void ShowSettings(AppSettings settings)
    {
        (Mode.Current.ChoosesModels, ShowsDetails) = (settings.ChoosesModels, settings.ShowsDetails && settings.ChoosesModels);
        ShowReading(settings);
        HasKeyNote &= !settings.HasSeenRecoveryKey;
    }

    private async Task OpenOnceAsync()
    {
        (Error, HasNoCharacter) = ("", false);
        await changesStored();
        _shownScene = await ConversationService.LoadSceneAsync(CancellationToken.None);
        var cast = await ShowWhoAsync();
        if (cast is null && _shownCharacter is null)
        {
            (HasNoCharacter, IsResting) = (true, false);
            return;
        }

        if (!IsWanted)
        {
            await RestAsync(_shownScene?.Id ?? _shownCharacter!.Id);
            return;
        }

        var review = await service.ReviewSetupAsync(CancellationToken.None);
        ShowNews(review.News);
        if (review.HasChangedCharacters)
        {
            cast = await ShowWhoAsync();
        }

        var character = cast?.ToCharacter() ?? _shownCharacter!;
        var models = await service.ChooseModelsAsync(character, cast, review, CancellationToken.None);
        var settings = await ConversationService.LoadSettingsAsync(CancellationToken.None);
        ShowSettings(settings);
        if (!_hasOtherConversation && _conversation is { } current && HasMicrophone && current.Models.IsSameAs(models)
            && (cast is null ? current.Cast is null && current.Character.IsSameAs(character) : current.Cast?.IsSameAs(cast) == true)
            && current.Settings.IsSameForConversation(settings))
        {
            if (current.Speaker is { } speaker)
            {
                speaker.Speakable = Speakable.For(character.Pronunciations, settings.Pronunciations);
            }

            current.Loop.GoesOnAfter = settings.GoesOnAfter;
            return;
        }

        var hadToWait = service.ModelsUsedFor is { Length: > 0 };
        if (hadToWait)
        {
            Status = $"Waiting until {service.ModelsUsedFor}…";
        }

        using var use = await service.UseModelsAsync(CancellationToken.None);
        if (hadToWait && !IsOnScreen && !(IsChangingModel && IsReady))
        {
            // The user has gone elsewhere meanwhile. The next visit starts it.
            return;
        }

        if (hadToWait)
        {
            // Perhaps it waited for exactly this picture, or for the models to be moved.
            cast = await ShowWhoAsync() ?? cast;
            models = await service.ChooseModelsAsync(character, cast, review, CancellationToken.None);
        }

        await PauseAsync();
        await ShowOtherConversationAsync(character.Id);
        (HasMicrophone, Hint, Advice, HasKeyNote) = (true, "", "", false);
        _stop = new CancellationTokenSource();
        var progress = new Progress<string>(text => Status = text);
        var conversation = await service.PrepareAsync(character, cast, models, review, _lastMessageId, settings, progress, _stop.Token);
        (Details, Advice, HasKeyNote) = (conversation.Details, string.Join("\n\n", conversation.Advice), conversation.NeedsRecoveryKey);
        if (Messages.Count == 0)
        {
            ShowSaved(conversation.Memory.Messages, conversation.Pictures, conversation.SaidAt, character.Id);
        }

        ShowDirections(conversation.Memory);
        Connect(conversation);
        conversation.Listener.HandsFree = IsHandsFree;
        conversation.Listener.IsPaused = !IsOnScreen;
        (_conversation, _loop, IsReady) = (conversation, conversation.Loop, true);
        UpdateStatus();
        MarkUnseenPictures();
        if (HasWaitingText && CanSend)
        {
            // Before the conversation runs, so the user begins and not the character.
            await SendAsync();
        }

        WaitingText = "";

        _running = RunAsync(conversation.Loop, _stop.Token);
        if (_owesAnswer)
        {
            _owesAnswer = false;
            conversation.Loop.AnswerWhatWaits();
        }
    }

    /// <summary>Shows who the chat is with, at once: the models take a while, and a conversation that goes on may have got a new portrait too.</summary>
    /// <returns>Everybody in the scene; null for one character, or for nobody.</returns>
    private async Task<Core.Characters.Cast?> ShowWhoAsync()
    {
        var characters = await ConversationService.ListCharactersAsync(CancellationToken.None);
        CanMakeScene = characters.Count >= Core.Characters.Scene.FewestCharacters;
        if (_shownScene is { } scene)
        {
            (_shownCharacter, IsScene, Narrates) = (null, true, scene.Narrates);
            await ShowCharactersAsync(characters, scene.Id);
            (CharacterName, Portrait, Speakers) = (TitleOf(scene, characters), null, []);
            var cast = Core.Characters.Cast.Of(scene, characters);
            await ShowSpeakersAsync(cast);
            return cast;
        }

        (_shownCharacter, IsScene) = (await ConversationService.LoadCharacterAsync(CancellationToken.None), false);
        await ShowSpeakersAsync(null);
        if (_shownCharacter is { } character)
        {
            Narrates = character.Narrates;
            await ShowCharactersAsync(characters, character.Id);
            (CharacterName, Portrait) = (character.Name, await LoadPortraitAsync(character.Id));
        }

        return null;
    }

    private bool CanSend => CanBegin && !string.IsNullOrWhiteSpace(Input);

    /// <summary>What the user types or says next is what happens, not something said; see <see cref="Happening"/>. Only once.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InputHint))]
    public partial bool TellsNext { get; set; }

    partial void OnTellsNextChanged(bool value)
    {
        if (_loop is { } loop)
        {
            loop.TellsNext = value;
        }

        if (value)
        {
            DirectsNext = false;
            InputWanted?.Invoke();
        }
    }

    /// <summary>What the user types or says next tells the character how to play and is no part of the conversation; see <see cref="OutOfCharacter"/>. Only once.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InputHint))]
    public partial bool DirectsNext { get; set; }

    partial void OnDirectsNextChanged(bool value)
    {
        if (_loop is { } loop)
        {
            loop.DirectsNext = value;
        }

        if (value)
        {
            if (IsEditing)
            {
                // A message of the conversation cannot become a direction, so it stays as it was.
                (Editing, Input) = (null, "");
            }

            TellsNext = false;
            InputWanted?.Invoke();
        }
    }

    public string InputHint => TellsNext ? "What happens? For example: I spill my drink"
        : DirectsNext ? $"Direct {CharacterName}, for example: be more suspicious"
        : IsResting ? "Type a message" : "or type here";

    /// <summary>What the user has told the character about how to play, as long as this conversation goes on. Newest first, so it is in view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDirections))]
    public partial IReadOnlyList<DirectionViewModel> Directions { get; private set; } = [];

    public bool HasDirections => Directions.Count > 0;

    private void ShowDirections(ConversationMemory memory) =>
        Directions = [.. memory.Directions.Reverse().Select(d => new DirectionViewModel(d, Core.Characters.LastingMemory.Show(d, memory.Character.Name, "you")))];

    /// <summary>A direction becomes one of the character's rules, which count in every conversation.</summary>
    [RelayCommand]
    private Task KeepDirectionAsync(DirectionViewModel? direction) => ChangeDirectionsAsync(direction, async (conversation, rule) =>
    {
        var changed = await ConversationService.ChangeAsync(conversation.Character, c => OutOfCharacter.Add(c, rule));
        await conversation.Memory.ChangeCharacterAsync(changed);
        await conversation.Memory.RemoveDirectionAsync(rule);
        if (_conversation is { } current && current.Loop == conversation.Loop)
        {
            // It is in use already, so the next visit to this screen needs no new start.
            _conversation = current with { Character = changed };
            _shownCharacter = changed;
        }

        Status = $"Kept for good. You can remove it where you edit {CharacterName}.";
    });

    /// <summary>The character no longer follows it.</summary>
    [RelayCommand]
    private Task RemoveDirectionAsync(DirectionViewModel? direction) => ChangeDirectionsAsync(direction, (conversation, rule) => conversation.Memory.RemoveDirectionAsync(rule));

    private async Task ChangeDirectionsAsync(DirectionViewModel? direction, Func<PreparedConversation, string, Task> change)
    {
        if (direction is null || _conversation is not { Cast: null } conversation)
        {
            return;
        }

        try
        {
            await change(conversation, direction.Rule);
            if (_conversation?.Loop != conversation.Loop)
            {
                return;
            }

            ShowDirections(conversation.Memory);
            if (State == ConversationState.Idle)
            {
                // It changes the start of the prompt, which the next reply would have to wait for.
                conversation.Memory.ReadAhead();
            }
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            ShowError("The direction could not be changed", e);
        }
    }

    private void EmptyBox() => (Input, TellsNext, DirectsNext) = ("", false, false);

    /// <summary>Says what was typed, or the changed words of a message that is being edited. A character who rests wakes up first.</summary>
    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        if (!IsReady)
        {
            WaitingText = $"Then your message is sent: “{Input.Trim()}”";
            await StartAsync();
            return;
        }

        var text = TellsNext ? Happening.Write(Input) : DirectsNext ? OutOfCharacter.Write(Input) : Input.Trim();
        if (Editing is { Position: { } position } edited && Messages.IndexOf(edited) is >= 0 and var index)
        {
            var after = Messages.Count - index - 1;
            if (after > 0 && !await Confirm("Change your message",
                $"{(after == 1 ? "The message" : $"The {after} messages and pictures")} after it will be removed, and {(IsScene ? "your new words are answered" : $"{CharacterName} answers your new words")}."))
            {
                return;
            }

            Editing = null;
            EmptyBox();
            _loop?.Edit(position, text);
            return;
        }

        // First, because the conversation may want the next words to be a direction again.
        Editing = null;
        EmptyBox();
        _loop?.Say(text);
    }

    /// <summary>Puts a message back into the box, the way it was typed.</summary>
    private void PutIntoBox(string text) => (DirectsNext, Input, TellsNext) = Happening.Find(text) is { } what ? (false, what, true) : (false, text, false);

    /// <summary>The user's message that is being changed in the box; null while typing something new.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing))]
    public partial MessageViewModel? Editing { get; private set; }

    public bool IsEditing => Editing is not null;

    /// <summary>Why a message could not be changed; empty when all is well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEditProblem))]
    public partial string EditProblem { get; set; } = "";

    public bool HasEditProblem
    {
        get => EditProblem.Length > 0;
        set
        {
            if (!value)
            {
                EditProblem = "";
            }
        }
    }

    /// <summary>Puts one of the user's messages into the box, to change it and send it again.</summary>
    [RelayCommand(CanExecute = nameof(IsReady))]
    private void Edit(MessageViewModel? message)
    {
        if (!IsReady || message is not { CanEdit: true, Position: { } position })
        {
            return;
        }

        if (_conversation is { } conversation && position < conversation.Memory.SummarizedCount)
        {
            EditProblem = $"This part of the conversation is already in {(IsScene ? "the notes of this scene" : $"{CharacterName}'s notes")}, so it can no longer be changed. Newer messages can.";
            return;
        }

        (EditProblem, Editing) = ("", message);
        PutIntoBox(message.Text);
        InputWanted?.Invoke();
    }

    /// <summary>Changes the user's last message, as the Up key in an empty box does.</summary>
    public void EditLast() => Edit(Messages.LastOrDefault(m => m is { CanEdit: true, Position: not null }));

    /// <summary>Leaves the message as it was.</summary>
    [RelayCommand]
    public void CancelEdit()
    {
        if (Editing is not null)
        {
            Editing = null;
            EmptyBox();
        }
    }

    private bool CanTakeBack => IsReady && Messages.Any(m => m is { IsUser: true, IsAside: false });

    /// <summary>Takes the user's last message back and puts it into the box, to correct what was misheard.</summary>
    [RelayCommand(CanExecute = nameof(CanTakeBack))]
    private void TakeBack() => _loop?.TakeBack();

    /// <summary>The same character starts from the beginning.</summary>
    [RelayCommand]
    private async Task StartOverAsync()
    {
        if (IsLoading || _characterId is not { } id
            || !await Confirm("Restart conversation", IsScene ? "The scene begins again. You can go back to this conversation under Past conversations."
                : $"{CharacterName} will greet you again and not remember this conversation. You can go back to it under Past conversations."))
        {
            return;
        }

        await PauseAsync();
        try
        {
            await ConversationService.StartOverAsync(id, CancellationToken.None);
            await ClearAsync();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            ShowError("The conversation could not be restarted", e);
            return;
        }

        await StartAsync();
    }

    /// <summary>Goes back to an earlier conversation. It appears at the next visit to the chat.</summary>
    public async Task ReopenAsync(string characterId, long conversationId)
    {
        await ConversationService.ReopenAsync(characterId, conversationId, CancellationToken.None);
        _hasOtherConversation = true;
    }

    /// <summary>What the character remembers was changed. The chat goes on with that at the next visit to its screen.</summary>
    public void UseNewMemory() => _hasOtherConversation = true;

    /// <param name="isCurrent">The character is in the middle of it, so it has to stop talking first.</param>
    public async Task DeleteConversationAsync(string characterId, long conversationId, bool isCurrent)
    {
        if (isCurrent)
        {
            await PauseAsync();
            _hasOtherConversation = true;
        }

        await ConversationService.DeleteConversationAsync(characterId, conversationId, CancellationToken.None);
    }

    /// <summary>Every conversation with every character. The next visit to the chat begins a new one.</summary>
    public async Task DeleteAllConversationsAsync()
    {
        await PauseAsync();
        _hasOtherConversation = true;
        await ConversationService.DeleteAllConversationsAsync(CancellationToken.None);
    }

    /// <summary>The talk button or its key is pressed. A character who rests wakes up, and hears the user from the next time on.</summary>
    public void StartTalking()
    {
        if (IsResting)
        {
            if (IsOnScreen)
            {
                _ = StartAsync();
            }
        }
        else if (HasMicrophone)
        {
            _loop?.StartTalking();
        }
    }

    /// <summary>The button was clicked instead of held.</summary>
    public void ExplainTalking()
    {
        if (IsReady && HasMicrophone)
        {
            Status = "Keep holding while you speak";
        }
    }

    public void StopTalking() => _loop?.StopTalking();

    private bool CanGoOn => IsReady && State == ConversationState.Idle;

    /// <summary>The character goes on without the user. In a scene, they go on among themselves.</summary>
    [RelayCommand(CanExecute = nameof(CanGoOn))]
    private void GoOn() => _loop?.GoOn();

    public string GoOnText => IsScene ? "Let them talk" : "Go on";

    public string GoOnHint => IsScene ? "They go on among themselves while you listen (Ctrl+G)"
        : "Say nothing, and the character goes on (Ctrl+G). In Settings you can let that happen by itself.";

    /// <summary>The user is busy with something, or has gone elsewhere. Then no character speaks up by itself; see <see cref="ConversationLoop.KeepsQuiet"/>.</summary>
    private bool IsBusy => !IsOnScreen || Input.Length > 0 || TellsNext || DirectsNext || IsEditing || IsRemembering || IsEditingScene || IsComposingPicture || IsDrawing || Viewer.IsOpen;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loop is { } loop)
        {
            loop.KeepsQuiet = IsBusy;
        }
    }

    /// <summary>Stops the character in mid-sentence.</summary>
    [RelayCommand]
    public void Interrupt() => _loop?.Interrupt();

    /// <summary>Stops talking and listening, so the models can be changed. What was said is kept.</summary>
    public async Task PauseAsync()
    {
        if (_stop is { } stop)
        {
            _owesAnswer |= _loop?.State == ConversationState.Thinking;
            await stop.CancelAsync();
            await _running;
        }
    }

    /// <summary>
    /// The character is about to be deleted. When this is done, the chat stores nothing more for it. A picture that is still
    /// being drawn would otherwise bring its folder back.
    /// </summary>
    public async Task LeaveAsync(string characterId)
    {
        if (_drawnNow is { } drawn && drawn.CharacterId == characterId)
        {
            _drawing?.Cancel();
            await drawn.End.Task;
        }

        if (IsOpenWith(characterId))
        {
            // Nobody is there to talk to any more. The next visit to the chat is with somebody else.
            await PauseAsync();
        }
    }

    /// <summary>Ends the conversation, because the app is closing.</summary>
    public Task StopAsync() => PauseAsync();

    partial void OnIsHandsFreeChanged(bool value)
    {
        if (_conversation is { } conversation)
        {
            conversation.Listener.HandsFree = value;
        }

        UpdateStatus();
    }

    partial void OnIsOnScreenChanged(bool value)
    {
        if (_conversation is { } conversation)
        {
            conversation.Listener.IsPaused = !value;
        }
    }

    partial void OnStateChanged(ConversationState value)
    {
        GoOnCommand.NotifyCanExecuteChanged();
        UpdateStatus();
        MarkUnseenPictures();
    }

    private async Task RunAsync(ConversationLoop loop, CancellationToken ct)
    {
        try
        {
            await Task.Run(() => loop.RunAsync(ct), CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            // Ended on purpose.
        }
        catch (Exception e)
        {
            // Whatever it was: the chat must not go silent without a word, and nobody who waits for the end may be hit by it.
            ShowError("The conversation stopped", e);
            if (e is not EngineException { IsSoundProblem: true })
            {
                await ForgetChatModelAsync();
            }
        }
        finally
        {
            loop.Dispose();
            (_lastMessageId, Details) = (loop.LastMessageId, "");
            (IsReady, _loop, _conversation, State, Level) = (false, null, null, ConversationState.Idle, 0);
            MarkUnseenPictures();
        }
    }

    private async Task ClearAsync()
    {
        // What the old conversation still had to show has to be through first.
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        Messages.Clear();
        CancelRemember();
        (Directions, DirectsNext) = ([], false);
        (_lastMessageId, Timings, Editing, EditProblem, _owesAnswer) = (0, "", null, "", false);
    }

    /// <param name="pictures">Drawn during the conversation, each shown after the messages that came before it.</param>
    /// <param name="saidAt">When each message was said, as far as that is known.</param>
    private void ShowSaved(IReadOnlyList<ChatMessage> messages, IReadOnlyList<Core.Characters.SavedPicture> pictures, IReadOnlyList<DateTimeOffset?> saidAt, string characterId)
    {
        var first = Math.Max(0, messages.Count - MostShown);
        var store = new Core.Characters.CharacterStore(AppFolders.Data);
        var shownPictures = new List<MessageViewModel>();
        void AddPictures(int position)
        {
            foreach (var picture in pictures.Where(p => p.Position == position || (position == first && p.Position < first) || (position == messages.Count && p.Position > position)))
            {
                var shown = new MessageViewModel(0, isUser: false) { PicturePath = Path.Combine(store.FolderOf(characterId), "pictures", picture.FileName) };
                Messages.Add(shown);
                shownPictures.Add(shown);
            }
        }

        for (var i = first; i < messages.Count; i++)
        {
            AddPictures(i);
            Messages.Add(new MessageViewModel(i + 1, messages[i].Role == ChatRole.User)
            {
                Text = messages[i].Role == ChatRole.User ? messages[i].Text : ReplyMood.Remove(messages[i].Text),
                Speaker = FindSpeaker(messages[i].By),
                SaidAt = i < saidAt.Count ? saidAt[i] : null,
                Position = i,
            });
        }

        AddPictures(messages.Count);
        _ = LoadPicturesAsync(shownPictures, characterId);
    }

    /// <summary>Pictures that were deleted meanwhile leave the transcript.</summary>
    private async Task LoadPicturesAsync(List<MessageViewModel> shown, string characterId)
    {
        var store = new Core.Characters.CharacterStore(AppFolders.Data);
        foreach (var message in shown)
        {
            var picture = await Task.Run(() => store.FindPicture(characterId, Path.GetFileName(message.PicturePath!)) is { } path ? Pictures.LoadPreview(path) : null);
            if (picture is null)
            {
                Messages.Remove(message);
            }
            else
            {
                message.Picture = picture;
            }
        }
    }

    private async Task ForgetChatModelAsync()
    {
        try
        {
            await service.ForgetChatModelAsync();
        }
        catch (Exception e)
        {
            AppServices.Describe(e);
        }
    }

    private void ShowError(string title, Exception e)
    {
        NeedsSettings = e is EngineException { IsSoundProblem: true } or EngineException { IsMissingPart: true };
        NeedsCharacters = e is EngineException { IsDescriptionTooLong: true };
        NeedsScene = e is Core.Characters.SceneException || (IsScene && NeedsCharacters);

        // Most engine problems are solved with another model or other settings of it.
        NeedsModels = !NeedsSettings && e is ModelLibraryException or System.IO.InvalidDataException or EngineException { IsSoundProblem: false };
        IsModelMissing = e is ModelLibraryException { IsMissing: true };
        (ErrorTitle, Error) = (title, AppServices.Describe(e));
    }

    private async Task ShowCharactersAsync(IReadOnlyList<Core.Characters.Character> characters, string chosen)
    {
        var scenes = await ConversationService.ListScenesAsync(CancellationToken.None);
        _isShowingCharacters = true;
        try
        {
            Characters = [.. characters.Select(c => new ModelOption(c.Id, c.Name)), .. scenes.Select(s => new ModelOption(s.Id, TitleOf(s, characters)))];
            CharacterId = chosen;
        }
        finally
        {
            _isShowingCharacters = false;
        }
    }

    partial void OnCharacterIdChanged(string? value)
    {
        if (!_isShowingCharacters && value is not null && value != _characterId)
        {
            _ = SwitchAsync(value);
        }
    }

    private async Task SwitchAsync(string id)
    {
        // It was meant for the one before.
        WaitingText = "";
        try
        {
            CancelScene();
            await ConversationService.ChooseCharacterAsync(id);
            await OpenAsync();
        }
        catch (Exception e) when (AppServices.CanShow(e))
        {
            ShowError("The character could not be changed", e);
        }
    }

    private void Connect(PreparedConversation conversation)
    {
        conversation.Loop.ListeningFailed += problem => Show(() =>
        {
            (HasMicrophone, Hint) = (false, $"{problem.Message} Until then you can type.");
            UpdateStatus();
        });
        conversation.Loop.HardToHear += isLost => Show(() => Advice = string.Join("\n\n",
            Advice.Split("\n\n").Where(a => a.Length > 0 && a != MicrophoneTest.DescribeLoss(true) && a != MicrophoneTest.DescribeLoss(false)).Append(MicrophoneTest.DescribeLoss(isLost))));
        conversation.Loop.TakenBack += text => Show(() =>
        {
            if (Messages.LastOrDefault(m => m is { IsUser: true, IsAside: false }) is { } last)
            {
                while (Messages.IndexOf(last) is >= 0)
                {
                    Messages.RemoveAt(Messages.Count - 1);
                }
            }

            PutIntoBox(text);
            TakeBackCommand.NotifyCanExecuteChanged();
            MarkUnseenPictures();
            InputWanted?.Invoke();
        });
        conversation.Loop.TellsNext = TellsNext;
        conversation.Loop.TellsNextChanged += tells => Show(() => TellsNext = tells);
        conversation.Loop.PictureOffered += messages => Show(() => _ = SendPictureAsync(conversation, messages));
        conversation.Loop.DirectsNext = DirectsNext;
        conversation.Loop.DirectsNextChanged += directs => Show(() => DirectsNext = directs);
        conversation.Loop.DirectionsChanged += () => Show(() =>
        {
            if (_conversation is { } current && current.Loop == conversation.Loop)
            {
                ShowDirections(conversation.Memory);
            }
        });
        conversation.Loop.TakenBackFrom += position => Show(() =>
        {
            if (Messages.FirstOrDefault(m => m.Position == position && m.CanEdit) is { } changed)
            {
                while (Messages.Count > Messages.IndexOf(changed))
                {
                    Messages.RemoveAt(Messages.Count - 1);
                }
            }

            TakeBackCommand.NotifyCanExecuteChanged();
            MarkUnseenPictures();
        });
        conversation.Loop.EditRefused += () => Show(() => EditProblem = $"That message is already in {(IsScene ? "the notes of this scene" : $"{CharacterName}'s notes")}, so it can no longer be changed.");
        conversation.Loop.ContentRefused += () => Show(() => Advice = string.Join("\n\n", Advice.Split("\n\n").Where(a => a.Length > 0 && a != ContentRules.Refused).Append(ContentRules.Refused)));
        conversation.Loop.UsualModelNeeded += () => Show(() => _ = UseUsualModelAsync(conversation));
        conversation.Loop.StateChanged += state => Show(() => State = state);
        conversation.Loop.MessageChanged += message => Show(() => ShowMessage(message));
        conversation.Loop.MessageRemoved += id => Show(() =>
        {
            if (Messages.FirstOrDefault(m => m.Id == id) is { } removed)
            {
                Messages.Remove(removed);
            }
        });
        conversation.Loop.TimingsChanged += timings => Show(() => Timings = Describe(timings));
        conversation.Loop.MoodsForgotten += () => Show(() => Advice = string.Join("\n\n", new[] { Advice, ModelAdvice.DescribeForgottenMoods(conversation.Character.Name, conversation.Settings.ChoosesModels ? conversation.Models.Chat.Id : null) }.Where(a => a.Length > 0)));
        conversation.Listener.LevelChanged += level => Show(() => Level = level);
    }

    /// <summary>Events come from background threads; the screen may only change on its own.</summary>
    private void Show(Action change) => dispatcher.InvokeAsync(change, DispatcherPriority.DataBind);

    private void ShowMessage(ConversationMessage message)
    {
        var shown = Messages.LastOrDefault(m => m.Id == message.Id);
        if (shown is null)
        {
            shown = new MessageViewModel(message.Id, message.Role == ChatRole.User) { IsAside = message.IsAside, SaidAt = DateTimeOffset.Now, Speaker = FindSpeaker(message.By) };
            Messages.Add(shown);
            TakeBackCommand.NotifyCanExecuteChanged();
        }

        shown.Text = message.Text;
        shown.Position = message.Position ?? shown.Position;
    }

    private void UpdateStatus() => Status = State switch
    {
        _ when IsResting => "Click or press Space to start",
        ConversationState.Listening => "Listening…",
        ConversationState.Transcribing => "Writing down what you said…",
        ConversationState.Thinking => IsScene ? "They are thinking…" : $"{CharacterName} is thinking…",
        ConversationState.Speaking => IsHandsFree ? "Speak to interrupt" : "Esc to interrupt",
        _ => !HasMicrophone ? "Type what you want to say" : IsHandsFree ? "Just start talking" : TalkKeyName is { } key ? $"Hold to talk, hold Space, or {key}" : "Hold to talk, or hold Space",
    };

    private static string Describe(ReplyTimings timings)
    {
        static string Part(string name, TimeSpan? time) => time is { } t ? string.Create(CultureInfo.CurrentCulture, $"{name} {t.TotalSeconds:F1} s") : "";
        return string.Join("  ·  ", new[] { Part("heard", timings.Transcribed), Part("first word", timings.FirstWord), Part("speaking", timings.FirstSound) }
            .Where(p => p.Length > 0));
    }
}
