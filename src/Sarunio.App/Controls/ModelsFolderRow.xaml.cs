using System.Windows;
using System.Windows.Controls;
using Sarunio.App.ViewModels;
using Sarunio.App.Views;

namespace Sarunio.App.Controls;

/// <summary>Where downloaded models go. Its data context is a <see cref="ModelsFolderViewModel"/>.</summary>
public partial class ModelsFolderRow : UserControl
{
    public ModelsFolderRow() => InitializeComponent();

    private async void OnChange(object sender, RoutedEventArgs e)
    {
        if (DataContext is ModelsFolderViewModel model && ModelFiles.ChooseFolder(this, "Where should models go?", model.IsMissing ? "" : model.Location) is { } folder)
        {
            await model.ChooseAsync(folder);
        }
    }
}
