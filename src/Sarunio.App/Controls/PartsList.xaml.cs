using System.Windows;
using System.Windows.Controls;
using Sarunio.App.ViewModels;

namespace Sarunio.App.Controls;

/// <summary>Optional parts, or models to choose from. Its data context is a <see cref="PartsViewModel"/>.</summary>
public partial class PartsList : UserControl
{
    public static readonly DependencyProperty ItemsProperty =
        DependencyProperty.Register(nameof(Items), typeof(IReadOnlyList<PartItemViewModel>), typeof(PartsList));

    public PartsList() => InitializeComponent();

    /// <summary>Which of its lists to show.</summary>
    public IReadOnlyList<PartItemViewModel>? Items
    {
        get => (IReadOnlyList<PartItemViewModel>?)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }
}
