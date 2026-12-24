using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Sarunio.App.ViewModels;

namespace Sarunio.App.Views;

/// <summary>Shows a character's pictures large, over the screen it is on. Its data is a <see cref="PictureViewerViewModel"/>.</summary>
public partial class PictureViewer : UserControl
{
    private Window? _window;
    private IInputElement? _focusBefore;

    public PictureViewer()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private PictureViewerViewModel? ViewModel => DataContext as PictureViewerViewModel;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // On the window, so the keys work wherever the focus is.
        _window = Window.GetWindow(this);
        _window?.PreviewKeyDown += OnKeyDown;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _window?.PreviewKeyDown -= OnKeyDown;
        _window = null;
        ViewModel?.Close();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { IsOpen: true } viewer)
        {
            return;
        }

        var command = e.Key switch
        {
            Key.Escape => viewer.CloseCommand,
            Key.Left => viewer.PreviousCommand,
            Key.Right => viewer.NextCommand,
            _ => (ICommand?)null,
        };
        if (command is not null)
        {
            command.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Takes the focus while it is open, so no key presses a button underneath, and then gives it back.</summary>
    private void OnOpenedOrClosed(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (Backdrop.IsVisible)
        {
            _focusBefore = Keyboard.FocusedElement;
            Dispatcher.InvokeAsync(() =>
            {
                Backdrop.Focus();
                ShowSelected();
            }, DispatcherPriority.Input);
            return;
        }

        if (_focusBefore is UIElement { IsVisible: true } before)
        {
            before.Focus();
        }

        _focusBefore = null;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => ShowSelected();

    /// <summary>Scrolls the strip to the picture that is shown large.</summary>
    private void ShowSelected()
    {
        if (Strip is { IsVisible: true, SelectedItem: { } item })
        {
            Strip.ScrollIntoView(item);
        }
    }

    /// <summary>The wheel only scrolls up and down by itself.</summary>
    private void OnStripWheel(object sender, MouseWheelEventArgs e)
    {
        if (Strip.Template.FindName("Scroller", Strip) is ScrollViewer scroller)
        {
            scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - e.Delta);
            e.Handled = true;
        }
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewer && viewer.SuggestFile() is { } file && PictureFiles.AskWhere(this, file) is { } target)
        {
            await viewer.SaveAsync(target);
        }
    }
}
