using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sarunio.App.Controls;
using Sarunio.App.ViewModels;
using Sarunio.Core.Setup;

namespace Sarunio.App.Views;

public partial class ChatView : Page
{
    /// <summary>The buttons above the conversation have room for words from this width on, also beside a long name.</summary>
    private const double WideFrom = 860;

    /// <summary>Below this, all of them only fit without words, and beside a short name.</summary>
    private const double NarrowBelow = 720;

    public static readonly DependencyProperty IsNarrowProperty = DependencyProperty.Register(nameof(IsNarrow), typeof(bool), typeof(ChatView));

    public static readonly DependencyProperty IsWideProperty = DependencyProperty.Register(nameof(IsWide), typeof(bool), typeof(ChatView));

    private readonly ChatViewModel _viewModel = App.Chat;
    private Window? _window;
    private ButtonFocus? _buttons;
    private bool _isSpaceDown;

    public ChatView()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Transcript.ScrollChanged += KeepNewestInView;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, e) => (IsNarrow, IsWide) = (e.NewSize.Width < NarrowBelow, e.NewSize.Width >= WideFrom);
    }

    public bool IsNarrow
    {
        get => (bool)GetValue(IsNarrowProperty);
        set => SetValue(IsNarrowProperty, value);
    }

    /// <summary>There is room for words on the buttons that are icons otherwise.</summary>
    public bool IsWide
    {
        get => (bool)GetValue(IsWideProperty);
        set => SetValue(IsWideProperty, value);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // On the window, so Space works wherever the focus is.
        _window = Window.GetWindow(this);
        _buttons = new ButtonFocus(_window);
        _window.PreviewKeyDown += OnKeyDown;
        _window.PreviewKeyUp += OnKeyUp;
        _window.Deactivated += OnDeactivated;
        _viewModel.InputWanted += OnInputWanted;
        _viewModel.PropertyChanged += OnViewModelChanged;
        _viewModel.IsOnScreen = true;
        _viewModel.OpenCommand.Execute(null);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ReleaseSpace();
        _viewModel.InputWanted -= OnInputWanted;
        _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel.IsOnScreen = false;
        if (_window is { } window)
        {
            window.PreviewKeyDown -= OnKeyDown;
            window.PreviewKeyUp -= OnKeyUp;
            window.Deactivated -= OnDeactivated;
            _buttons?.Dispose();
        }
    }

    private void OnTalkPressed(object? sender, EventArgs e) => _viewModel.StartTalking();

    private void OnTalkReleased(object? sender, EventArgs e) => _viewModel.StopTalking();

    private void OnShowRecoveryKey(object sender, RoutedEventArgs e)
    {
        App.Protection.AskForKey();
        (_window as MainWindow)?.OpenSettings();
    }

    private async void OnOpenModels(object sender, RoutedEventArgs e)
    {
        if (_window is MainWindow window)
        {
            await window.OpenModelsAsync();
        }
    }

    private void OnFollowNews(object sender, RoutedEventArgs e)
    {
        var action = _viewModel.News?.Action;
        _viewModel.CloseNewsCommand.Execute(null);
        if (action == NewsAction.OpenModels)
        {
            (_window as MainWindow)?.OpenModels();
        }
        else if (action == NewsAction.OpenSetup)
        {
            App.FirstRun.AskForBetter();
            (_window as MainWindow)?.OpenSetup();
        }
    }

    private void OnTalkClicked(object? sender, EventArgs e) => _viewModel.ExplainTalking();

    private void OnOpenPastConversations(object sender, RoutedEventArgs e) => (_window as MainWindow)?.OpenPastConversations();

    private async void OnOpenSmallWindow(object sender, RoutedEventArgs e)
    {
        if (_window is MainWindow window)
        {
            await window.OpenSmallWindowAsync();
        }
    }

    private void OnEditCharacter(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsScene)
        {
            _viewModel.EditSceneCommand.Execute(null);
            return;
        }

        App.Characters.Wanted = _viewModel.CharacterId;
        (_window as MainWindow)?.OpenCharacters();
    }

    private void OnOpenCharacters(object sender, RoutedEventArgs e) => (_window as MainWindow)?.OpenCharacters();

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel.SendCommand.CanExecute(null))
        {
            _viewModel.SendCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && Keyboard.Modifiers == ModifierKeys.None && TypeBox.Text.Length == 0)
        {
            // As in many chats: Up in an empty box changes what one said last.
            _viewModel.EditLast();
            e.Handled = true;
        }
    }

    /// <summary>The box for wishes takes the focus as it opens, so one can type at once.</summary>
    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatViewModel.IsComposingPicture) && _viewModel.IsComposingPicture)
        {
            Dispatcher.InvokeAsync(() => WishesBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(ChatViewModel.IsRemembering) && _viewModel.IsRemembering)
        {
            Dispatcher.InvokeAsync(() => RememberBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void OnWishesKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _viewModel.DrawPictureCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnRememberKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel.KeepInMindCommand.CanExecute(null))
        {
            _viewModel.KeepInMindCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnInputWanted()
    {
        TypeBox.Focus();
        TypeBox.CaretIndex = TypeBox.Text.Length;
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e) => (_window as MainWindow)?.OpenSettings();

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel.Viewer.IsOpen && e.Key is Key.Escape or Key.Left or Key.Right)
        {
            // The viewer takes these itself.
        }
        else if (e.Key == Key.Escape && _viewModel.IsEditing)
        {
            _viewModel.CancelEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _viewModel.IsRemembering)
        {
            _viewModel.CancelRemember();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _viewModel.IsEditingScene)
        {
            _viewModel.CancelScene();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _viewModel.IsComposingPicture)
        {
            _viewModel.CancelPictureCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _viewModel.InterruptCommand.Execute(null);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.H)
        {
            _viewModel.IsHandsFree = !_viewModel.IsHandsFree;
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.E && _viewModel.IsReady)
        {
            _viewModel.TellsNext = !_viewModel.TellsNext;
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.D && _viewModel is { IsReady: true, IsScene: false })
        {
            _viewModel.DirectsNext = !_viewModel.DirectsNext;
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.G && _viewModel.GoOnCommand.CanExecute(null))
        {
            _viewModel.GoOnCommand.Execute(null);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.R && _viewModel.IsReady)
        {
            _viewModel.StartOverCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Space && _viewModel is { IsResting: true } or { IsReady: true, HasMicrophone: true } && Keyboard.FocusedElement is not (ComboBox or ComboBoxItem or CheckBox or RadioButton) && _buttons?.WantsSpace != true
            && !ScenePanel.IsKeyboardFocusWithin && !WishesBox.IsKeyboardFocusWithin && !RememberBox.IsKeyboardFocusWithin
            && (TypeBox.Text.Length == 0 || !TypeBox.IsKeyboardFocusWithin))
        {
            // Windows repeats a held key many times a second.
            if (!_isSpaceDown)
            {
                _isSpaceDown = true;
                _viewModel.StartTalking();
            }

            e.Handled = true;
        }
    }

    private void OnKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && _isSpaceDown)
        {
            ReleaseSpace();
            e.Handled = true;
        }
    }

    /// <summary>Another window gets the key-up then, so it has to count as released here.</summary>
    private void OnDeactivated(object? sender, EventArgs e) => ReleaseSpace();

    private void ReleaseSpace()
    {
        if (_isSpaceDown)
        {
            _isSpaceDown = false;
            _viewModel.StopTalking();
        }
    }

    /// <summary>Follows the reply, unless the user has scrolled up to read.</summary>
    private void KeepNewestInView(object sender, ScrollChangedEventArgs e)
    {
        var wasAtEnd = e.VerticalOffset >= e.ExtentHeight - e.ExtentHeightChange - e.ViewportHeight - 1;
        if (e.ExtentHeightChange > 0 && wasAtEnd)
        {
            Transcript.ScrollToEnd();
        }
    }
}
