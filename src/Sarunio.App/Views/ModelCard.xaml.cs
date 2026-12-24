using System.Windows;
using System.Windows.Controls;
using Sarunio.App.ViewModels;

namespace Sarunio.App.Views;

/// <summary>One model: what it is, whether it fits, and its settings when opened.</summary>
public partial class ModelCard : UserControl
{
    public ModelCard()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (DataContext is ModelItemViewModel { IsJustAdded: true } model)
            {
                model.IsJustAdded = false;
                BringIntoView();
            }
        };
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.OpenSettings();

    private async void OnChooseImageFile(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ImageFileViewModel file && ModelFiles.Choose(this, file.Name, false, file.Companion.IsTokenizer) is [var path, ..])
        {
            await file.ChooseAsync(path);
        }
    }

    private async void OnAddAddOn(object sender, RoutedEventArgs e)
    {
        if (DataContext is ModelItemViewModel model && ModelFiles.Choose(this, $"Choose a LoRA for {model.Title}", false) is [var path, ..])
        {
            await model.AddAddOnAsync(path);
        }
    }

    private async void OnFindFile(object sender, RoutedEventArgs e)
    {
        if (DataContext is ModelItemViewModel model && ModelFiles.Choose(this, $"Where is {model.Title}?", false) is [var path, ..])
        {
            await model.RelocateAsync(path);
        }
    }
}
