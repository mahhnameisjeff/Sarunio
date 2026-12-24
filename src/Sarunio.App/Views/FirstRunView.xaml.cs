using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Sarunio.App.ViewModels;
using Sarunio.Core.Setup;

namespace Sarunio.App.Views;

public partial class FirstRunView : Page
{
    private readonly FirstRunViewModel _viewModel = App.FirstRun;

    public FirstRunView()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Loaded += (_, _) =>
        {
            _viewModel.IsOnScreen = true;
            _viewModel.PropertyChanged += OnChanged;
            _viewModel.OpenCommand.Execute(null);
        };
        Unloaded += (_, _) =>
        {
            _viewModel.IsOnScreen = false;
            _viewModel.PropertyChanged -= OnChanged;
        };
    }

    /// <summary>Each step starts at its top, however far the one before was scrolled.</summary>
    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FirstRunViewModel.Step))
        {
            Scroller.ScrollToTop();
        }
    }

    private async void OnFindFile(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is LostModel model && ModelFiles.Choose(this, $"Where is {model.Name}?", false) is [var path, ..])
        {
            await _viewModel.RelocateAsync(model, path);
        }
    }

    private async void OnBrowse(object sender, RoutedEventArgs e)
    {
        if (ModelFiles.Choose(this, "Choose your models", true) is { Length: > 0 } files)
        {
            await _viewModel.AddFilesAsync(files);
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            e.Handled = true;
            await _viewModel.AddFilesAsync(files);
        }
    }

    /// <summary>In the user's own browser, and only when they click.</summary>
    private void OnOpenPage(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        Links.Open(e.Uri);
    }

    private void OnSolve(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is CheckResult { Solution: { } page })
        {
            Links.Open(page);
        }
    }

    private void OnSkip(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.OpenChat();
}
