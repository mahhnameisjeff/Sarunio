using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Sarunio.App.Services;
using Sarunio.App.ViewModels;
using Sarunio.App.Views;
using Sarunio.Core;
using Sarunio.Core.Privacy;
using Sarunio.Core.Setup;
using Wpf.Ui.Appearance;

namespace Sarunio.App;

public partial class App : Application
{
    private static readonly AppServices Services = new();

    /// <summary>Shared, so the conversation goes on while another screen is open.</summary>
    public static ChatViewModel Chat { get; } = new(new ConversationService(Services), WaitForChangesAsync, Current.Dispatcher) { Confirm = AskAsync };

    public static PastConversationsViewModel PastConversations { get; } = new(Chat) { Confirm = AskAsync };

    public static ModelsViewModel Models { get; } = new(Services, Chat) { Confirm = AskAsync };

    public static CharactersViewModel Characters { get; } = new(Services, Chat) { Confirm = AskAsync };

    public static FirstRunViewModel FirstRun { get; } = new(Services) { PauseChat = Chat.PauseAsync };

    /// <summary>The key that talks while another app is in front.</summary>
    public static TalkKeyWatcher TalkKey { get; } = new(Chat, Current.Dispatcher);

    public static SettingsViewModel Settings { get; } = new(Services)
    {
        Confirm = AskAsync, MemoryCleared = Chat.UseNewMemory, DeleteAllConversations = Chat.DeleteAllConversationsAsync, TalkKeyChosen = TalkKey.Use, PauseChat = Chat.PauseAsync,
    };

    public static ProtectionViewModel Protection { get; } = new() { Confirm = AskAsync };

    public static TermsViewModel Terms { get; } = new();

    public static DebugViewModel Debug { get; } = new(Current.Dispatcher);

    public static PartsViewModel Parts { get; } = new(Services, Chat, FirstRun) { Confirm = AskAsync };

    public static StatusViewModel Status { get; } = new(Services, Chat, FirstRun);

    private SingleInstance? _instance;

    /// <summary>
    /// Only for the tests of the screens. WPF calls <see cref="OnStartup"/> by itself as soon as the thread runs, but they need
    /// the screens without a start. And nobody is there to click a message away, so they hear of an unexpected error here.
    /// </summary>
    internal Action<Exception>? TestProblem { get; init; }

    public App()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            // The app stays open: most of the time only one action failed, and closing would lose more.
            e.Handled = true;
            CrashLog.Write(AppFolders.Data, "Unhandled on the UI thread", e.Exception);
            if (TestProblem is { } tell)
            {
                tell(e.Exception);
                return;
            }

            _ = TellAsync("Something went wrong", AppServices.Describe(e.Exception));
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write(AppFolders.Data, "Unhandled, the app ends", (Exception)e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            e.SetObserved();
            CrashLog.Write(AppFolders.Data, "In the background", e.Exception);
        };
    }

    /// <summary>Reads the settings before there is a window, so it opens in the right place and colour.</summary>
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (TestProblem is not null)
        {
            return;
        }

        _instance = new SingleInstance();
        if (!_instance.IsFirst)
        {
            if (_instance.IsUsedByGame)
            {
                // It has no window to bring to the front, so without a word nothing would seem to happen.
                await TellAboutGameAsync();
            }
            else
            {
                _instance.WakeFirst();
            }

            Shutdown();
            return;
        }

        Themes.Look.Start();
        await ProtectionViewModel.StartProtectedAsync();
        if (!await UnlockAsync())
        {
            Shutdown();
            return;
        }

        AppSettings settings;
        string? damaged = null;
        try
        {
            (settings, damaged) = await Task.Run(() => AppSettings.LoadOrResetAsync(AppFolders.Data));
        }
        catch (Exception problem) when (AppServices.IsExpected(problem))
        {
            // The chat and the Settings screen say what is wrong.
            settings = new AppSettings();
        }

        DebugLog.IsOn = settings.KeepsDebugLog;
#if DEBUG
        TerminalLog.Start(Chat, Dispatcher);
#endif
        Mode.Current.ChoosesModels = settings.ChoosesModels;
        TalkKey.Use(settings.TalkKey, settings.TalkKeyTaps);
        Services.UseGraphicsCard(settings.GraphicsCard);
        _ = Task.Run(() => new PartInstaller(AppFolders.Root).CleanUp());
        _ = FirstRun.Folder.FinishMoveAsync();
        _ = Protection.FinishAsync();
        var window = new MainWindow(settings);
        MainWindow = window;
        _instance.WhenWoken(() => Dispatcher.InvokeAsync(window.ComeToFront));
        window.Show();
        if (damaged is not null)
        {
            await TellAsync("Settings were reset", $"The file with your settings was damaged, so the app starts with the usual ones. The old file is kept as {damaged}.");
        }
    }

    /// <summary>Asks for the recovery key when the files are protected and this PC cannot open them.</summary>
    /// <returns>False when the user closed the question: without the files there is nothing to show.</returns>
    private async Task<bool> UnlockAsync()
    {
        AppTheme theme;
        try
        {
            if (!await Task.Run(() => Vault.Of(AppFolders.Data).IsLocked))
            {
                return true;
            }

            theme = (await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data))).Theme;
        }
        catch (Exception problem) when (AppServices.IsExpected(problem))
        {
            // The screens say what is wrong.
            return true;
        }

        // Closing this window, the only one now, must not end the app.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Apply(theme);
        var isOpen = new UnlockWindow { Confirm = AskAsync }.ShowDialog() == true;
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        return isOpen;
    }

    /// <summary>The first window does this by itself; for one before it.</summary>
    private static void Apply(AppTheme theme)
    {
        if (theme == AppTheme.System)
        {
            ApplicationThemeManager.ApplySystemTheme(updateAccent: false);
        }
        else
        {
            ApplicationThemeManager.Apply(theme == AppTheme.Dark ? ApplicationTheme.Dark : ApplicationTheme.Light, updateAccent: false);
        }
    }

    /// <summary>A character talks in a game, with the same files and the same graphics card.</summary>
    private async Task TellAboutGameAsync()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var theme = AppTheme.System;
        try
        {
            theme = (await Task.Run(() => AppSettings.LoadAsync(AppFolders.Data))).Theme;
        }
        catch (Exception problem) when (AppServices.IsExpected(problem))
        {
            // Then in the colours of Windows.
        }

        Apply(theme);
        await TellAsync("Sarunio is in use by a game", "One of your characters is talking in a game right now. Close the game, then open Sarunio again.", isAlone: true);
    }

    /// <summary>The window is closed. Starting the app from now on starts it again after it has ended.</summary>
    public void StartClosing() => _instance?.StartClosing();

    protected override void OnExit(ExitEventArgs e)
    {
        TalkKey.Dispose();
        base.OnExit(e);
        if (_instance?.End() == true && Environment.ProcessPath is { } program)
        {
            try
            {
                Process.Start(new ProcessStartInfo(program) { UseShellExecute = false })?.Dispose();
            }
            catch (Win32Exception problem)
            {
                CrashLog.Write(AppFolders.Data, "Starting again after closing", problem);
            }
        }
    }

    /// <summary>Ends the conversation and unloads every model.</summary>
    public static async Task StopAsync()
    {
        Status.Stop();
        Settings.StopTest();
        FirstRun.CancelCommand.Execute(null);
        Parts.CancelCommand.Execute(null);
        Characters.CancelCommand.Execute(null);
        Models.StopTest();
        await FirstRun.Folder.StopAsync();
        await Protection.StopAsync();
        await Chat.StopAsync();
        await Settings.WaitForStoringAsync();
        await Characters.WaitForStoringAsync();
        await Models.WaitForStoringAsync();
        await Task.Run(async () => await Services.DisposeAsync());
    }

    /// <summary>Whoever changes something and opens the chat at once talks with the change.</summary>
    private static async Task WaitForChangesAsync()
    {
        await Settings.WaitForStoringAsync();
        await Characters.WaitForStoringAsync();
        if (!Models.IsBusy)
        {
            // While it is busy it has stored its change, and may be waiting for this very chat.
            await Models.WaitForStoringAsync();
        }
    }

    /// <param name="isAlone">There is no other window, so without a button in the taskbar nobody would find it behind other programs.</param>
    private static Task TellAsync(string title, string message, bool isAlone = false) => new Wpf.Ui.Controls.MessageBox
    {
        Title = title,
        ShowInTaskbar = isAlone,
        Content = message,
        CloseButtonText = "OK",
    }.ShowDialogAsync();

    private static async Task<bool> AskAsync(string title, string question)
    {
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = title,
            Content = question,
            PrimaryButtonText = title.Split(' ')[0],
            CloseButtonText = "Cancel",
            Owner = Current.MainWindow,
        };
        return await box.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary;
    }
}
