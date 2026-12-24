using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.App.Services;
using Sarunio.Core.Characters;

namespace Sarunio.App.ViewModels;

/// <summary>One earlier conversation in the list.</summary>
public sealed partial class PastConversationViewModel(PastConversationsViewModel owner, ConversationSummary conversation) : ObservableObject
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Title;

    public ConversationSummary Conversation => conversation;

    public string Title { get; } = Core.Conversation.Happening.Find(conversation.FirstWords) ?? conversation.FirstWords.ReplaceLineEndings(" ").Trim();

    public string Details { get; } = string.Create(CultureInfo.CurrentCulture,
        $"{conversation.LastSaidAt.ToLocalTime():g}  ·  {conversation.MessageCount} messages{(conversation.IsCurrent ? "  ·  open now" : "")}");

    [RelayCommand]
    private Task OpenAsync() => owner.OpenAsync(this);

    [RelayCommand]
    private Task DeleteAsync() => owner.DeleteAsync(this);
}

/// <summary>The earlier conversations with the character of the chat: go back to one, or delete it.</summary>
public sealed partial class PastConversationsViewModel(ChatViewModel chat) : ObservableObject
{
    private string? _characterId;

    /// <summary>A conversation was chosen, and the chat can be shown.</summary>
    public event Action? Opened;

    /// <summary>Asks the user before something is deleted: title and question in, answer out.</summary>
    public Func<string, string, Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(true);

    public ObservableCollection<PastConversationViewModel> Conversations { get; } = [];

    [ObservableProperty]
    public partial string Title { get; private set; } = "Past conversations";

    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    /// <summary>False while something is being changed.</summary>
    [ObservableProperty]
    public partial bool IsIdle { get; private set; } = true;

    /// <summary>Empty when all is well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; private set; } = "";

    public bool HasError => Error.Length > 0;

    [RelayCommand]
    public Task LoadAsync() => DoAsync(ShowAsync);

    internal Task OpenAsync(PastConversationViewModel item) => DoAsync(async () =>
    {
        if (!item.Conversation.IsCurrent)
        {
            await chat.ReopenAsync(_characterId!, item.Conversation.Id);
        }

        Opened?.Invoke();
    });

    internal Task DeleteAsync(PastConversationViewModel item) => DoAsync(async () =>
    {
        if (await Confirm("Delete conversation", "Delete this conversation for good? It cannot be brought back. What the character remembers about you stays."))
        {
            await chat.DeleteConversationAsync(_characterId!, item.Conversation.Id, item.Conversation.IsCurrent);
            await ShowAsync();
        }
    });

    private async Task ShowAsync()
    {
        var scene = await ConversationService.LoadSceneAsync(CancellationToken.None);
        var character = scene is null ? await ConversationService.LoadCharacterAsync(CancellationToken.None) : null;
        _characterId = scene?.Id ?? character?.Id;
        var conversations = _characterId is null ? [] : await ConversationService.ListConversationsAsync(_characterId, CancellationToken.None);
        Title = scene is not null ? "Past conversations in this scene" : character is null ? "Past conversations" : $"Past conversations with {character.Name}";
        Conversations.Clear();
        foreach (var conversation in conversations)
        {
            Conversations.Add(new PastConversationViewModel(this, conversation));
        }

        IsEmpty = Conversations.Count == 0;
    }

    private async Task DoAsync(Func<Task> action)
    {
        if (!IsIdle)
        {
            return;
        }

        (IsIdle, Error) = (false, "");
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
            IsIdle = true;
        }
    }
}
