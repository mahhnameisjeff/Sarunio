using System.Windows;
using Microsoft.Win32;

namespace Sarunio.App.Views;

/// <summary>Asks where to save a picture.</summary>
internal static class PictureFiles
{
    /// <returns>Null when the user decided against it.</returns>
    public static string? AskWhere(DependencyObject view, string suggestion)
    {
        var dialog = new SaveFileDialog { Title = "Save picture", FileName = suggestion, DefaultExt = ".png", Filter = "Picture|*.png" };
        return dialog.ShowDialog(Window.GetWindow(view)) == true ? dialog.FileName : null;
    }
}
