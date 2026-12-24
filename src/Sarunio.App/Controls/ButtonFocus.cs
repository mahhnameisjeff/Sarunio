using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Wpf.Ui.Controls;

namespace Sarunio.App.Controls;

/// <summary>
/// Knows whether the user has chosen a button with the keyboard. Space then presses it, as everywhere in Windows. A
/// button that was clicked has the focus too, but there the user means to talk.
/// </summary>
internal sealed class ButtonFocus : IDisposable
{
    private readonly Window _window;
    private bool _isFromKeyboard;

    public ButtonFocus(Window window)
    {
        _window = window;
        window.PreviewGotKeyboardFocus += OnFocus;
        window.PreviewMouseDown += OnMouse;
    }

    /// <summary>The entry of the open screen does nothing, so it does not count.</summary>
    public bool WantsSpace => _isFromKeyboard && Keyboard.FocusedElement is ButtonBase and not NavigationViewItem { IsActive: true };

    public void Dispose()
    {
        _window.PreviewGotKeyboardFocus -= OnFocus;
        _window.PreviewMouseDown -= OnMouse;
    }

    private void OnFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Coming back from another app, the focus is where it was before, for the same reason.
        if (e.OldFocus is not null)
        {
            _isFromKeyboard = InputManager.Current.MostRecentInputDevice is KeyboardDevice;
        }
    }

    private void OnMouse(object sender, MouseButtonEventArgs e) => _isFromKeyboard = false;
}
