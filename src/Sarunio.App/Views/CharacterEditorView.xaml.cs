using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Sarunio.App.ViewModels;

namespace Sarunio.App.Views;

public partial class CharacterEditorView : Page
{
    private readonly CharactersViewModel _viewModel = App.Characters;

    public CharacterEditorView()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Loaded += (_, _) => _viewModel.LoadCommand.Execute(null);
        Unloaded += (_, _) => _viewModel.StopPreview();
    }

    private void OnGenerate(object sender, RoutedEventArgs e)
    {
        _viewModel.IsGenerating = true;
        Dispatcher.InvokeAsync(Who.Focus, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnCancelGenerate(object sender, RoutedEventArgs e) => _viewModel.IsGenerating = false;

    private void OnImport(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Import characters", Multiselect = true, Filter = "Characters|*.zip;*.png;*.json|All files|*.*" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            _viewModel.ImportCommand.Execute(dialog.FileNames);
        }
    }

    /// <summary>The button opens its menu for the mouse only. This does it for the keyboard and for screen readers.</summary>
    private void OnExport(object sender, RoutedEventArgs e)
    {
        if (sender is Wpf.Ui.Controls.DropDownButton { Flyout: ContextMenu { IsOpen: false } menu } button)
        {
            (menu.PlacementTarget, menu.Placement, menu.IsOpen) = (button, System.Windows.Controls.Primitives.PlacementMode.Bottom, true);
        }
    }

    private async void OnExportWhole(object sender, RoutedEventArgs e) => await ExportAsync(CharacterFileKind.Whole);

    private async void OnExportWithConversations(object sender, RoutedEventArgs e) => await ExportAsync(CharacterFileKind.WithConversations);

    private async void OnExportCard(object sender, RoutedEventArgs e) => await ExportAsync(CharacterFileKind.Card);

    private async Task ExportAsync(CharacterFileKind kind)
    {
        if (!await _viewModel.AllowsExportAsync(kind) || _viewModel.SuggestExport(kind) is not { } file)
        {
            return;
        }

        var type = System.IO.Path.GetExtension(file);
        var dialog = new SaveFileDialog { Title = "Export character", FileName = file, DefaultExt = type, Filter = $"{(kind == CharacterFileKind.Card ? "Character card" : "Whole character")}|*{type}" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            await _viewModel.ExportAsync(dialog.FileName, kind);
        }
    }

    private async void OnSavePicture(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PictureItemViewModel picture } && PictureFiles.AskWhere(this, _viewModel.SuggestPictureFile(picture)) is { } target)
        {
            await _viewModel.SavePictureAsync(picture, target);
        }
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            _viewModel.ImportCommand.Execute(files);
            e.Handled = true;
        }
    }

    /// <summary>Shows the portrait large, as in the chat.</summary>
    private void OnPortrait(object sender, RoutedEventArgs e) => _viewModel.OpenPictureCommand.Execute(null);

    private async void OnTalk(object sender, RoutedEventArgs e)
    {
        if (await _viewModel.ChooseForChatAsync())
        {
            (Window.GetWindow(this) as MainWindow)?.StartChat();
        }
    }
}
