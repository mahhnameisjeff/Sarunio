using System.Windows;
using System.Windows.Controls;
using Sarunio.Core.Models;

namespace Sarunio.App.Controls;

/// <summary>A bar that shows how much of the GPU's memory is used, coloured by whether that is fine. Always next to words.</summary>
public partial class FitBar : UserControl
{
    public static readonly DependencyProperty LevelProperty =
        DependencyProperty.Register(nameof(Level), typeof(FitLevel?), typeof(FitBar), new PropertyMetadata(null));

    public static readonly DependencyProperty ShareProperty = DependencyProperty.Register(
        nameof(Share), typeof(double), typeof(FitBar), new PropertyMetadata(0.0, (d, e) => ((FitBar)d).ShowShare((double)e.NewValue)));

    public FitBar() => InitializeComponent();

    public FitLevel? Level
    {
        get => (FitLevel?)GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    /// <summary>From 0 to 1.</summary>
    public double Share
    {
        get => (double)GetValue(ShareProperty);
        set => SetValue(ShareProperty, value);
    }

    private void ShowShare(double share)
    {
        share = Math.Clamp(share, 0, 1);
        Used.Width = new GridLength(share, GridUnitType.Star);
        Free.Width = new GridLength(1 - share, GridUnitType.Star);
    }
}
