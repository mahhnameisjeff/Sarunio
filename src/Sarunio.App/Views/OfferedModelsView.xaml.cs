using System.Windows;
using System.Windows.Controls;
using Sarunio.App.ViewModels;

namespace Sarunio.App.Views;

/// <summary>Models to download, with where they go and what became of the last one. Its data context is a <see cref="ModelsViewModel"/>.</summary>
public partial class OfferedModelsView : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(OfferedModelsView));

    public static readonly DependencyProperty ItemsProperty =
        DependencyProperty.Register(nameof(Items), typeof(IReadOnlyList<PartItemViewModel>), typeof(OfferedModelsView));

    public OfferedModelsView()
    {
        InitializeComponent();
        PartsPanel.DataContext = App.Parts;
    }

    /// <summary>Stands above the list and helps to choose.</summary>
    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public IReadOnlyList<PartItemViewModel>? Items
    {
        get => (IReadOnlyList<PartItemViewModel>?)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    private async void OnUseAdded(object sender, RoutedEventArgs e) => await App.Models.UseAddedAsync();
}
