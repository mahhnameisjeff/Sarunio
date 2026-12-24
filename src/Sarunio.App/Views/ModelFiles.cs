using System.Windows;
using Microsoft.Win32;
using Sarunio.Core.Models.Files;

namespace Sarunio.App.Views;

/// <summary>Asks the user for model files, or for a folder to keep them in.</summary>
internal static class ModelFiles
{
    /// <returns>Empty when the user changed their mind.</returns>
    public static string[] Choose(DependencyObject owner, string title, bool several)
    {
        var endings = string.Join(";", ModelFileInspector.Extensions.Select(x => "*" + x));
        var dialog = new OpenFileDialog { Title = title, Multiselect = several, Filter = $"Model files|{endings}|All files|*.*" };
        return dialog.ShowDialog(Window.GetWindow(owner)) == true ? dialog.FileNames : [];
    }

    /// <param name="start">The folder to begin in; empty leaves that to Windows.</param>
    /// <returns>Null when the user changed their mind.</returns>
    public static string? ChooseFolder(DependencyObject owner, string title, string start)
    {
        var dialog = new OpenFolderDialog { Title = title, InitialDirectory = start };
        return dialog.ShowDialog(Window.GetWindow(owner)) == true ? dialog.FolderName : null;
    }
}
