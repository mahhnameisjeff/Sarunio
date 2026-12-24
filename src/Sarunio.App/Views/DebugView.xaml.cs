using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Sarunio.App.ViewModels;

namespace Sarunio.App.Views;

/// <summary>What the models got and answered.</summary>
public partial class DebugView : Page
{
    private readonly DebugViewModel _viewModel = App.Debug;

    public DebugView()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Loaded += (_, _) => _viewModel.Open();
        Unloaded += (_, _) => _viewModel.Close();
    }

    private void OnBack(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.OpenSettings();

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = $"sarunio-debug-{DateTime.Now:yyyy-MM-dd-HHmm}.txt", Filter = "Text|*.txt" };
        if (dialog.ShowDialog() == true)
        {
            await _viewModel.SaveAsync(dialog.FileName);
        }
    }
}
