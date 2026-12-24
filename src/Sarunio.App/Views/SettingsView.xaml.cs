using System.Windows;
using System.Windows.Controls;
using Sarunio.App.ViewModels;

namespace Sarunio.App.Views;

public partial class SettingsView : Page
{
    private readonly SettingsViewModel _viewModel = App.Settings;

    public SettingsView()
    {
        InitializeComponent();
        DataContext = _viewModel;
        PartsPanel.DataContext = App.Parts;
        ProtectionPanel.DataContext = App.Protection;
        Loaded += (_, _) =>
        {
            _viewModel.LoadCommand.Execute(null);
            App.Parts.LoadCommand.Execute(null);
            App.Protection.LoadCommand.Execute(null);
        };
        Unloaded += (_, _) =>
        {
            _viewModel.StopTest();
            _viewModel.FinishChoosingTalkKey(null);
            App.Protection.HideRecoveryKeyCommand.Execute(null);
        };
    }

    private void OnOpenDebugLog(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.OpenDebugLog();

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose where to put the copy of your files" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            await App.Protection.ExportAsync(dialog.FolderName);
        }
    }

    private void OnOpenSetup(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.OpenSetup();

    private void OnOpenReleases(object sender, RoutedEventArgs e) => Links.Open(Links.Releases);

    /// <summary>The chat sends the user here for the key, which is far down.</summary>
    private void OnKeyShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (KeyPanel.IsVisible)
        {
            // With some room below, and only when everything around it has its size.
            Dispatcher.InvokeAsync(() => KeyPanel.BringIntoView(new Rect(0, 0, KeyPanel.ActualWidth, KeyPanel.ActualHeight + 48)), System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
    }

    private void OnReportRowResized(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged && e.NewSize.Height > e.PreviousSize.Height && _viewModel.HasReport)
        {
            ReportRow.BringIntoView();
        }
    }

    /// <summary>What to do and what was found appear below the button, which may be the last thing on the screen.</summary>
    private void OnMicrophoneRowResized(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged && e.NewSize.Height > e.PreviousSize.Height && (_viewModel.IsTesting || _viewModel.HasVerdict))
        {
            MicrophoneRow.BringIntoView();
        }
    }
}
