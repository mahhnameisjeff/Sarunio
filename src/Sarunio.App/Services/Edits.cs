using System.Windows.Controls;
using System.Windows.Input;

namespace Sarunio.App.Services;

/// <summary>Text boxes hand over what was typed half a second later, or when they lose the focus. This does it now.</summary>
internal static class Edits
{
    /// <summary>Call it on the UI thread before something replaces the screen or the item being edited.</summary>
    public static void Commit() => (Keyboard.FocusedElement as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
}
