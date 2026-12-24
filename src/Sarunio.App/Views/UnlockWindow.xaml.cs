using System.Windows;
using System.Windows.Controls;
using Sarunio.App.Services;
using Sarunio.Core;
using Sarunio.Core.Privacy;
using Wpf.Ui.Controls;

namespace Sarunio.App.Views;

/// <summary>Asks for the recovery key when the files cannot be opened. The dialog's result is true when the app can go on.</summary>
public partial class UnlockWindow : FluentWindow
{
    public UnlockWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Key.Focus();
    }

    /// <summary>Asks before the user gives up on the old files.</summary>
    public required Func<string, string, Task<bool>> Confirm { private get; init; }

    private void OnTyped(object sender, TextChangedEventArgs e) => (Open.IsEnabled, Problem.IsOpen) = (!string.IsNullOrWhiteSpace(Key.Text), false);

    private async void OnOpen(object sender, RoutedEventArgs e)
    {
        var typed = Key.Text;
        await TryAsync(() => FileProtection.UnlockAsync(AppFolders.Data, typed));
    }

    private async void OnStartOver(object sender, RoutedEventArgs e)
    {
        if (await Confirm("Start without your files", "Sarunio then starts as if it were new. Nothing is deleted: your protected files are kept in a folder of their own, in case you find the key."))
        {
            await TryAsync(() => FileProtection.SetAsideAsync(AppFolders.Data));
        }
    }

    private async Task TryAsync(Func<Task> work)
    {
        (Open.IsEnabled, StartOver.IsEnabled) = (false, false);
        try
        {
            await Task.Run(work);
            DialogResult = true;
        }
        catch (Exception problem) when (AppServices.CanShow(problem))
        {
            (Problem.Message, Problem.IsOpen) = (AppServices.Describe(problem), true);
            (Open.IsEnabled, StartOver.IsEnabled) = (true, true);
        }
    }
}
