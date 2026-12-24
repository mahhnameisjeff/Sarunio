using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Sarunio.App.Controls;
using Sarunio.App.ViewModels;
using Sarunio.Core;
using Sarunio.Core.Conversation;
using Wpf.Ui.Controls;

namespace Sarunio.App.Views;

/// <summary>
/// The conversation in a small window that stays in front of other apps, for talking while playing. It shows the
/// same conversation as the chat screen, which goes on behind it.
/// </summary>
public partial class SmallWindow : FluentWindow
{
    /// <summary>Room between the window and the taskbar and the edge of the screen, as Windows leaves it for its own pop-ups.</summary>
    private const double Gap = 12;

    /// <summary>The end of a long reply, which is what is being said now.</summary>
    private const int LongestReply = 180;

    private readonly ChatViewModel _chat = App.Chat;
    private MessageViewModel? _reply;
    private readonly ButtonFocus _buttons;
    private bool _isSpaceDown;

    /// <param name="place">Where it was last; null for the bottom right corner of the screen.</param>
    public SmallWindow(WindowPlace? place)
    {
        InitializeComponent();
        DataContext = _chat;
        // Only then is the height final, which the place in the corner depends on.
        ContentRendered += (_, _) => PlaceOnScreen(place);
        SizeChanged += KeepBottomEdge;
        _chat.Messages.CollectionChanged += OnMessagesChanged;
        FollowLatestReply();
        _buttons = new ButtonFocus(this);
        PreviewKeyDown += OnKeyDown;
        PreviewKeyUp += OnKeyUp;
        Deactivated += (_, _) => ReleaseSpace();
    }

    /// <summary>The user wants the full window back.</summary>
    public event Action? BackWanted;

    /// <summary>Where it is now, for the next time.</summary>
    public WindowPlace Place => new(Left, Top, ActualWidth, ActualHeight, false);

    protected override void OnClosed(EventArgs e)
    {
        ReleaseSpace();
        _chat.Messages.CollectionChanged -= OnMessagesChanged;
        Follow(null);
        base.OnClosed(e);
    }

    /// <summary>Where it was, if that is still on a screen; else in the bottom right corner, above the taskbar.</summary>
    private void PlaceOnScreen(WindowPlace? place)
    {
        var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (place is not null && double.IsFinite(place.Left + place.Top) && screens.Contains(new Rect(place.Left, place.Top, ActualWidth, Math.Min(ActualHeight, 48))))
        {
            (Left, Top) = (place.Left, place.Top);
            return;
        }

        var work = SystemParameters.WorkArea;
        (Left, Top) = (work.Right - ActualWidth - Gap, work.Bottom - ActualHeight - Gap);
    }

    /// <summary>Grows and shrinks upwards, so it stays just above the taskbar.</summary>
    private void KeepBottomEdge(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged && e.PreviousSize.Height > 0 && IsLoaded)
        {
            Top -= e.NewSize.Height - e.PreviousSize.Height;
        }
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        for (var element = e.OriginalSource as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is TalkButton or System.Windows.Controls.Primitives.ButtonBase)
            {
                return;
            }
        }

        DragMove();
    }

    private void OnBack(object sender, RoutedEventArgs e) => BackWanted?.Invoke();

    private void OnTalkPressed(object? sender, EventArgs e) => _chat.StartTalking();

    private void OnTalkReleased(object? sender, EventArgs e) => _chat.StopTalking();

    private void OnTalkClicked(object? sender, EventArgs e) => _chat.ExplainTalking();

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _chat.InterruptCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Space && _chat is { IsResting: true } or { IsReady: true, HasMicrophone: true } && !_buttons.WantsSpace)
        {
            // Windows repeats a held key many times a second.
            if (!_isSpaceDown)
            {
                _isSpaceDown = true;
                _chat.StartTalking();
            }

            e.Handled = true;
        }
    }

    private void OnKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && _isSpaceDown)
        {
            ReleaseSpace();
            e.Handled = true;
        }
    }

    private void ReleaseSpace()
    {
        if (_isSpaceDown)
        {
            _isSpaceDown = false;
            _chat.StopTalking();
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => FollowLatestReply();

    private void FollowLatestReply() => Follow(_chat.Messages.LastOrDefault(m => m is { IsUser: false, IsAside: false }));

    /// <summary>A reply arrives word by word, so its text is followed as it grows.</summary>
    private void Follow(MessageViewModel? reply)
    {
        if (reply != _reply)
        {
            _reply?.PropertyChanged -= OnReplyChanged;
            _reply = reply;
            _reply?.PropertyChanged += OnReplyChanged;
        }

        ShowReply();
    }

    private void OnReplyChanged(object? sender, PropertyChangedEventArgs e) => ShowReply();

    private void ShowReply() => Reply.Text = (_reply?.Speaker is { } speaker ? $"{speaker.Name}: " : "") + Shorten(_reply?.Text ?? "");

    /// <summary>The spoken words without the narration, and of a long reply only the end, which is being said now.</summary>
    internal static string Shorten(string reply)
    {
        var all = ReplyMood.Remove(reply);
        var spoken = Narration.RemoveFrom(all);

        // A reply that is all narration is shown whole, without its stars.
        var text = (spoken == all ? all.Replace("*", "", StringComparison.Ordinal) : spoken).ReplaceLineEndings(" ").Trim();
        if (text.Length <= LongestReply)
        {
            return text;
        }

        var start = text.IndexOf(' ', text.Length - LongestReply);
        return "…" + text[(start < 0 ? text.Length - LongestReply : start + 1)..];
    }
}
