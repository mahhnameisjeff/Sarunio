using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Sarunio.App.ViewModels;
using Sarunio.Core.Setup;

namespace Sarunio.App.Views;

public partial class ModelLibraryView : Page
{
    private readonly ModelsViewModel _viewModel = App.Models;

    public ModelLibraryView()
    {
        InitializeComponent();
        DataContext = _viewModel;
        MoreModelsList.SetBinding(OfferedModelsView.ItemsProperty, new Binding(nameof(PartsViewModel.MoreModels)) { Source = App.Parts });
        MoreVoicesList.SetBinding(OfferedModelsView.ItemsProperty, new Binding(nameof(PartsViewModel.MoreVoices)) { Source = App.Parts });
        Loaded += (_, _) =>
        {
            _viewModel.LoadCommand.Execute(null);
            App.Parts.ModelAdded += OnDownloaded;
        };
        Unloaded += (_, _) => App.Parts.ModelAdded -= OnDownloaded;
        Tabs.SelectionChanged += (_, e) =>
        {
            // Lists on the tabs report their selections here too.
            if (e.Source == Tabs && (MoreModels.IsSelected || MoreVoices.IsSelected))
            {
                App.Parts.LoadCommand.Execute(null);
            }
        };
    }

    private async void OnDownloaded(StarterModel model) => await _viewModel.ShowDownloadedAsync(model);

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        if (ModelFiles.Choose(this, "Add models", true) is { Length: > 0 } files)
        {
            _viewModel.AddFilesCommand.Execute(files);
        }
    }

    private async void OnUseAdded(object sender, RoutedEventArgs e) => await _viewModel.UseAddedAsync();

    private void OnCheckPc(object sender, RoutedEventArgs e)
    {
        App.FirstRun.AskForBetter();
        (Window.GetWindow(this) as MainWindow)?.OpenSetup();
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.OpenSettings();

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            _viewModel.AddFilesCommand.Execute(files);
            e.Handled = true;
        }
    }
}
