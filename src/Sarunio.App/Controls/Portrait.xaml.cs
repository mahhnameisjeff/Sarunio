using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Sarunio.App.Controls;

/// <summary>A character's round picture, or the first letter of the name.</summary>
public partial class Portrait : UserControl
{
    public static readonly DependencyProperty SourceProperty =
        DependencyProperty.Register(nameof(Source), typeof(ImageSource), typeof(Portrait), new PropertyMetadata(null));

    public static readonly DependencyProperty InitialProperty =
        DependencyProperty.Register(nameof(Initial), typeof(string), typeof(Portrait), new PropertyMetadata(string.Empty));

    public Portrait() => InitializeComponent();

    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public string Initial
    {
        get => (string)GetValue(InitialProperty);
        set => SetValue(InitialProperty, value);
    }
}
