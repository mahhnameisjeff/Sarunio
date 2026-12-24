using System.Security.Cryptography;
using System.Text;
using Sarunio.Core;

namespace Sarunio.App.Services;

/// <summary>Two copies of the app with the same data would overwrite each other's files, so the second one only wakes the first.</summary>
internal sealed class SingleInstance : IDisposable
{
    /// <summary>The installer and the uninstaller wait until nobody holds this. The same name is in scripts/installer.iss.</summary>
    internal const string InstalledName = "Sarunio-installed";

    private readonly EventWaitHandle _wake;
    private readonly Mutex _mutex;
    private readonly Mutex? _installed;
    private RegisteredWaitHandle? _waiting;
    private volatile bool _isClosing;
    private volatile bool _isWantedAgain;

    public SingleInstance()
    {
        // A copy that saves in another folder has its own data and may run as well.
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppFolders.Root.ToUpperInvariant())))[..16];
        _wake = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\Sarunio-{id}-wake");
        _mutex = new Mutex(initiallyOwned: false, $@"Local\Sarunio-{id}", out var isNew);
        IsFirst = isNew;

        // Not for a copy from the zip: that one is no reason to hold up the installer.
        if (AppFolders.IsInstalled)
        {
            _installed = new Mutex(initiallyOwned: false, InstalledName);
        }
    }

    public bool IsFirst { get; }

    public void WakeFirst() => _wake.Set();

    /// <param name="action">Called from a background thread when the app is started once more.</param>
    public void WhenWoken(Action action) => _waiting = ThreadPool.RegisterWaitForSingleObject(_wake, (_, _) =>
    {
        if (_isClosing)
        {
            _isWantedAgain = true;
        }
        else
        {
            action();
        }
    }, null, Timeout.Infinite, executeOnlyOnce: false);

    /// <summary>The window is gone, and unloading the models takes a moment. Whoever starts the app now wants it back.</summary>
    public void StartClosing() => _isClosing = true;

    /// <summary>Lets another copy be the first one.</summary>
    /// <returns>True when the app was started once more while it was closing, so it has to be started again.</returns>
    public bool End()
    {
        if (_waiting is not null)
        {
            // Waits for an action that is running, so nothing is missed.
            using var isDone = new ManualResetEvent(false);
            _waiting.Unregister(isDone);
            isDone.WaitOne(TimeSpan.FromSeconds(1));
            _waiting = null;
        }

        _mutex.Dispose();
        _installed?.Dispose();

        // From here on another copy is the first one itself. This finds one that came just before.
        var isWantedAgain = IsFirst && _isClosing && (_isWantedAgain || _wake.WaitOne(0));
        _wake.Dispose();
        return isWantedAgain;
    }

    public void Dispose() => End();
}
