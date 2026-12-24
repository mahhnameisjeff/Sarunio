using System.Windows.Threading;
using Sarunio.App.ViewModels;
using Sarunio.Core;
using Sarunio.Core.Input;

namespace Sarunio.App.Services;

/// <summary>Holds the key from the settings that talks while another app is in front, and passes it on to the chat.</summary>
public sealed class TalkKeyWatcher(ChatViewModel chat, Dispatcher dispatcher) : IDisposable
{
    private GlobalTalkKey? _watching;
    private bool _taps;

    /// <summary>Watches another key, or none.</summary>
    /// <param name="id">Id of a <see cref="TalkKey"/>; null or one that cannot be read stops watching.</param>
    /// <param name="taps">A tap starts and the next one sends; else the key is held while speaking.</param>
    public void Use(string? id, bool taps)
    {
        _taps = taps;
        var key = TalkKey.Parse(id);
        if (key == _watching?.Key)
        {
            chat.TalkKeyName = key is null ? null : Describe(key);
            return;
        }

        _watching?.Dispose();
        _watching = null;
        chat.TalkKeyName = null;
        if (key is null)
        {
            return;
        }

        try
        {
            var watching = new GlobalTalkKey(key);

            // The hook thread must not wait for the screen, or every key press on the PC would wait with it.
            watching.Pressed += () => dispatcher.BeginInvoke(OnPressed);
            watching.Released += () => dispatcher.BeginInvoke(OnReleased);
            (_watching, chat.TalkKeyName) = (watching, Describe(key));
        }
        catch (InvalidOperationException problem)
        {
            CrashLog.Write(AppFolders.Data, "Watching the talk key", problem);
        }
    }

    /// <summary>For the hint below the talk button.</summary>
    private string Describe(TalkKey key) => (_taps ? "tap " : "hold ") + key.Name;

    private void OnPressed()
    {
        if (_taps && chat.State == Core.Conversation.ConversationState.Listening)
        {
            chat.StopTalking();
        }
        else
        {
            chat.StartTalking();
        }
    }

    private void OnReleased()
    {
        if (!_taps)
        {
            chat.StopTalking();
        }
    }

    public void Dispose()
    {
        _watching?.Dispose();
        _watching = null;
    }
}
