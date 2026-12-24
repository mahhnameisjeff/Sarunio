using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Sarunio.App.Services;
using Sarunio.Core;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Sarunio.App.Views;

public partial class MainWindow : FluentWindow
{
    private bool _isStopped;
    private bool _isWatchingTheme;
    private readonly ScreenHistory _history = new();

    public MainWindow(AppSettings settings)
    {
        InitializeComponent();

        // A warm wash over the Mica backdrop. It follows the theme, so it is a resource and not a colour.
        Screen.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty, "SarunioWashBrush");
        Restore(settings.Window);
        UseTheme(settings.Theme);
        App.Settings.ThemeChosen += UseTheme;
        App.FirstRun.Finished += StartChat;
        Navigation.Navigated += (_, e) =>
        {
            DetailLog.Write("Screen", $"Shows {e.Page.GetType().Name}");
            _history.Visit(e.Page.GetType());
        };
        FollowTextSize();
        StatusBar.DataContext = App.Status;
        Loaded += async (_, _) =>
        {
            NameTitleButtons(this);
            await OpenChatOrSetupAsync();
            await App.Status.StartAsync();
        };
    }

    /// <summary>For a problem with the models: the first-run screen when some are missing or the user does not choose them, else the Models screen.</summary>
    public async Task OpenModelsAsync() =>
        Navigation.Navigate(await App.FirstRun.IsNeededAsync() || Mode.Current.IsSimple ? typeof(FirstRunView) : typeof(ModelLibraryView));

    private async Task OpenChatOrSetupAsync() =>
        Navigation.Navigate(await App.FirstRun.IsNeededAsync() ? typeof(FirstRunView) : typeof(ChatView));

    public void OpenModels() => Navigation.Navigate(typeof(ModelLibraryView));

    public void OpenSetup() => Navigation.Navigate(typeof(FirstRunView));

    public void OpenSettings() => Navigation.Navigate(typeof(SettingsView));

    public void OpenDebugLog() => Navigation.Navigate(typeof(DebugView));

    public void OpenPastConversations() => Navigation.Navigate(typeof(PastConversationsView));

    public void OpenCharacters() => Navigation.Navigate(typeof(CharacterEditorView));

    /// <summary>The app was started once more.</summary>
    public void ComeToFront()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    /// <summary>Shows the chat. A character who rests there goes on resting.</summary>
    public void OpenChat() => Navigation.Navigate(typeof(ChatView));

    /// <summary>The user has said that they want to talk, so the character wakes up as the chat opens.</summary>
    public void StartChat()
    {
        App.Chat.IsWanted = true;
        OpenChat();
    }

    private SmallWindow? _small;
    private bool _isOpeningSmall;

    /// <summary>The conversation in a small window in front of every app; this window steps aside meanwhile.</summary>
    public async Task OpenSmallWindowAsync()
    {
        if (_small is not null)
        {
            _small.Activate();
            return;
        }

        if (_isOpeningSmall)
        {
            // Clicked twice. A second window would stay open for good.
            return;
        }

        _isOpeningSmall = true;
        WindowPlace? place = null;
        try
        {
            place = (await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data))).SmallWindow;
        }
        catch (Exception problem) when (AppServices.IsExpected(problem))
        {
            // Then it opens in the corner.
        }
        finally
        {
            _isOpeningSmall = false;
        }

        _small = new SmallWindow(place);
        _small.BackWanted += CloseSmallWindow;
        _small.Closed += async (_, _) =>
        {
            var closed = _small;
            _small = null;
            if (closed is null)
            {
                return;
            }

            try
            {
                var where = closed.Place;
                await Task.Run(() => AppSettings.UpdateAsync(AppFolders.Data, s => s with { SmallWindow = where }));
            }
            catch (Exception problem) when (AppServices.IsExpected(problem))
            {
                // Its place is not worth a message.
            }
        };
        _small.Show();
        WindowState = WindowState.Minimized;
    }

    /// <summary>Back to this window.</summary>
    private void CloseSmallWindow()
    {
        _small?.Close();
        ComeToFront();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);

        // Coming back from the taskbar ends the small window.
        if (WindowState != WindowState.Minimized && _small is not null)
        {
            _small.Close();
        }
    }

    /// <summary>Puts the window where it was, unless that screen is gone.</summary>
    private void Restore(WindowPlace? place)
    {
        if (place is null || !double.IsFinite(place.Left + place.Top + place.Width + place.Height))
        {
            return;
        }

        (Width, Height) = (Math.Max(place.Width, MinWidth), Math.Max(place.Height, MinHeight));

        // Enough of the title bar has to be in reach to move the window.
        var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var title = Rect.Intersect(screens, new Rect(place.Left, place.Top, Width, 32));
        if (!title.IsEmpty && title.Width >= 160 && title.Height >= 24)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top) = (place.Left, place.Top);
        }

        WindowState = place.IsMaximized ? WindowState.Maximized : WindowState.Normal;
    }

    /// <summary>The buttons of WPF UI's title bar have pictures only, and nothing for screen readers.</summary>
    private static void NameTitleButtons(DependencyObject parent)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is TitleBarButton button)
            {
                System.Windows.Automation.AutomationProperties.SetName(button, button.ButtonType.ToString());
            }

            NameTitleButtons(child);
        }
    }

    private void OnShowDownload(object sender, RoutedEventArgs e) => Navigation.Navigate(typeof(FirstRunView));

    private void OnTalkNow(object sender, RoutedEventArgs e)
    {
        App.FirstRun.IsReadyToTalk = false;
        StartChat();
    }

    private void OnBackToChat(object sender, RoutedEventArgs e) => OpenChat();

    /// <summary>Follows "Make text bigger" in the Windows settings, which WPF ignores by itself.</summary>
    private void FollowTextSize()
    {
        void Apply()
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility");
            var percent = key?.GetValue("TextScaleFactor") is int value ? Math.Clamp(value, 100, 225) : 100;
            Screen.LayoutTransform = percent == 100 ? null : new System.Windows.Media.ScaleTransform(percent / 100.0, percent / 100.0);
        }

        Apply();
        void OnChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e) => Dispatcher.InvokeAsync(Apply);
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnChanged;

        // The event is static and would keep the window alive.
        Closed += (_, _) => Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnChanged;
    }

    private void UseTheme(AppTheme theme)
    {
        if (theme == AppTheme.System)
        {
            if (!_isWatchingTheme)
            {
                // Applies the Windows app mode (light, dark or high contrast) now, and again whenever it changes.
                // The accent is Sarunio's own: Themes.Look sets it after every change of theme.
                SystemThemeWatcher.Watch(this, WindowBackdropType.Mica, updateAccents: false);
                ApplicationThemeManager.ApplySystemTheme(updateAccent: false);
                _isWatchingTheme = true;
            }

            return;
        }

        if (_isWatchingTheme)
        {
            SystemThemeWatcher.UnWatch(this);
            _isWatchingTheme = false;
        }

        ApplicationThemeManager.Apply(theme == AppTheme.Dark ? ApplicationTheme.Dark : ApplicationTheme.Light, WindowBackdropType.Mica, updateAccent: false);
    }

    /// <summary>The buttons on the side of many mice go to the screen before and after.</summary>
    /// <summary>A modifier pressed while a key is being chosen: it counts by itself only if nothing else follows.</summary>
    private int? _choosingModifier;

    /// <summary>Records the key that talks from other apps, before anything else here reacts to it.</summary>
    /// <returns>True when the event was used for that.</returns>
    private bool ChooseTalkKey(KeyEventArgs e, bool isDown)
    {
        if (!App.Settings.IsChoosingTalkKey)
        {
            _choosingModifier = null;
            return false;
        }

        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var code = KeyInterop.VirtualKeyFromKey(key);
        if (key == Key.Escape)
        {
            App.Settings.FinishChoosingTalkKey(null);
        }
        else if (Core.Input.TalkKey.IsModifier(code))
        {
            if (isDown)
            {
                _choosingModifier ??= code;
            }
            else if (_choosingModifier == code)
            {
                App.Settings.FinishChoosingTalkKey(Core.Input.TalkKey.Of(code, Core.Input.KeyModifiers.None));
            }
        }
        else if (isDown && code != 0)
        {
            var held = Keyboard.Modifiers;
            var modifiers = (held.HasFlag(ModifierKeys.Control) ? Core.Input.KeyModifiers.Ctrl : 0)
                | (held.HasFlag(ModifierKeys.Alt) ? Core.Input.KeyModifiers.Alt : 0)
                | (held.HasFlag(ModifierKeys.Shift) ? Core.Input.KeyModifiers.Shift : 0)
                | (held.HasFlag(ModifierKeys.Windows) ? Core.Input.KeyModifiers.Win : 0);
            App.Settings.FinishChoosingTalkKey(Core.Input.TalkKey.Of(code, modifiers));
        }

        if (!App.Settings.IsChoosingTalkKey)
        {
            _choosingModifier = null;
        }

        return true;
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        ChooseTalkKey(e, isDown: false);
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (App.Settings.IsChoosingTalkKey)
        {
            if (e.ChangedButton is MouseButton.XButton1 or MouseButton.XButton2)
            {
                e.Handled = true;
                App.Settings.FinishChoosingTalkKey(Core.Input.TalkKey.Of(e.ChangedButton == MouseButton.XButton1 ? 1 : 2, Core.Input.KeyModifiers.None, isMouseButton: true));
            }
            else
            {
                // A click elsewhere means the user changed their mind.
                App.Settings.FinishChoosingTalkKey(null);
            }

            return;
        }

        if (e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2))
        {
            return;
        }

        e.Handled = true;
        if (App.Chat.Viewer.IsOpen || App.Characters.Viewer.IsOpen)
        {
            App.Chat.Viewer.Close();
            App.Characters.Viewer.Close();
            return;
        }

        if ((e.ChangedButton == MouseButton.XButton1 ? _history.GoBack() : _history.GoForward()) is { } screen)
        {
            Edits.Commit();
            Navigation.Navigate(screen);
        }
    }

    /// <summary>Otherwise Windows turns it into a command of its own, and the navigation would move a second time.</summary>
    protected override void OnPreviewMouseUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseUp(e);
        e.Handled |= e.ChangedButton is MouseButton.XButton1 or MouseButton.XButton2;
    }

    /// <summary>Ctrl+1 to Ctrl+4 open the screens, F1 the help, and Ctrl+N creates a character from anywhere.</summary>
    protected override async void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (ChooseTalkKey(e, isDown: true))
        {
            return;
        }

        if (e.Key == Key.F1)
        {
            e.Handled = true;
            Edits.Commit();
            Navigation.Navigate(typeof(HelpView));
            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.Control)
        {
            return;
        }

        Type? page = e.Key switch
        {
            Key.D1 or Key.NumPad1 => typeof(ChatView),
            Key.D2 or Key.NumPad2 or Key.N => typeof(CharacterEditorView),
            Key.D3 or Key.NumPad3 => typeof(ModelLibraryView),
            Key.D4 or Key.NumPad4 => typeof(SettingsView),
            _ => null,
        };
        if (page is null)
        {
            return;
        }

        e.Handled = true;
        Edits.Commit();
        Navigation.Navigate(page);
        if (e.Key == Key.N)
        {
            await App.Characters.NewAsync();
        }
    }

    /// <summary>Disappears at once, but only ends when the models are unloaded.</summary>
    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        _small?.Close();
        if (_isStopped || e.Cancel)
        {
            return;
        }

        e.Cancel = true;
        if (!IsVisible)
        {
            return;
        }

        Edits.Commit();

        // A window that is maximised or minimised remembers its normal place.
        var place = new WindowPlace(RestoreBounds.Left, RestoreBounds.Top, RestoreBounds.Width, RestoreBounds.Height, WindowState == WindowState.Maximized);
        Hide();
        (Application.Current as App)?.StartClosing();
        try
        {
            await App.StopAsync();
            await Task.Run(() => AppSettings.UpdateAsync(AppFolders.Data, s => s with { Window = place }));
        }
        catch (Exception problem) when (AppServices.IsExpected(problem))
        {
            // The place of the window is not worth a message when closing.
        }
        finally
        {
            _isStopped = true;
            Close();
        }
    }
}
