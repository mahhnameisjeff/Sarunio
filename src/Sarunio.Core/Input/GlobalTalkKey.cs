using System.Runtime.InteropServices;

namespace Sarunio.Core.Input;

/// <summary>
/// Notices one key, key with modifiers or mouse button, whichever app is in front, so the user can hold it to talk while playing. It runs
/// on a thread of its own that does nothing else: Windows waits for this check at every key press and, for a mouse
/// button, at every mouse movement, so a busy thread would make the whole PC feel slow. Only the chosen key is looked
/// at, nothing is recorded, and the key still reaches the app in front.
/// </summary>
/// <remarks>
/// Windows does not tell an app about keys pressed in a program that runs as administrator.
/// Only one can watch at a time; a new one replaces the one before.
/// </remarks>
public sealed unsafe partial class GlobalTalkKey : IDisposable
{
    private const int KeyboardHook = 13;
    private const int MouseHook = 14;
    private const uint Quit = 0x0012;

    private static GlobalTalkKey? s_current;

    private readonly TalkKey _key;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _started = new();
    private uint _threadId;
    private bool _isDown;

    /// <summary>Modifiers held now, as the watching thread saw them go down and up.</summary>
    private KeyModifiers _held;
    private int _isDisposed;

    /// <exception cref="InvalidOperationException">Windows did not allow watching the key.</exception>
    public GlobalTalkKey(TalkKey key)
    {
        _key = key;
        Interlocked.Exchange(ref s_current, this)?.Dispose();
        _thread = new Thread(Watch) { IsBackground = true, Name = "Talk key" };
        _thread.Start();
        _started.Wait();
        if (_threadId == 0)
        {
            throw new InvalidOperationException($"Windows did not allow Sarunio to notice {key.Name} in other apps.");
        }
    }

    public TalkKey Key => _key;

    /// <summary>Raised on the watching thread when the key goes down; held keys repeat, but this comes once.</summary>
    public event Action? Pressed;

    /// <summary>Raised on the watching thread when the key comes up.</summary>
    public event Action? Released;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) == 1)
        {
            return;
        }

        Interlocked.CompareExchange(ref s_current, null, this);
        if (_threadId != 0)
        {
            PostThreadMessageW(_threadId, Quit, 0, 0);
            _thread.Join(TimeSpan.FromSeconds(2));
        }

        if (_isDown)
        {
            _isDown = false;
            Released?.Invoke();
        }

        _started.Dispose();
    }

    /// <summary>A key went down or up somewhere. Repeats of a held key are left out.</summary>
    internal void OnKey(int code, bool isDown)
    {
        var modifier = TalkKey.ModifierOf(code);
        if (code == _key.Code && !_key.IsMouseButton)
        {
            // The key counts with exactly its own modifiers, so Ctrl+F9 does not also start F9.
            Handle(isDown && (_isDown || _held == _key.Modifiers));
        }

        // Left and right are not told apart here; it is rare to hold both.
        _held = isDown ? _held | modifier : _held & ~modifier;
    }

    /// <summary>A side button of the mouse went down or up.</summary>
    internal void OnMouseButton(int button, bool isDown)
    {
        if (_key.IsMouseButton && button == _key.Code)
        {
            Handle(isDown);
        }
    }

    private void Handle(bool isDown)
    {
        if (isDown == _isDown)
        {
            return;
        }

        _isDown = isDown;
        (isDown ? Pressed : Released)?.Invoke();
    }

    private void Watch()
    {
        // Creates the message queue first, so the request to stop can never get lost.
        _ = PeekMessageW(out _, 0, 0, 0, 0);
        var hook = _key.IsMouseButton
            ? SetWindowsHookExW(MouseHook, &OnMouse, GetModuleHandleW(null), 0)
            : SetWindowsHookExW(KeyboardHook, &OnKeyboard, GetModuleHandleW(null), 0);
        if (hook != 0)
        {
            _threadId = GetCurrentThreadId();
        }

        _started.Set();
        if (hook == 0)
        {
            return;
        }

        try
        {
            while (GetMessageW(out _, 0, 0, 0) > 0)
            {
            }
        }
        finally
        {
            UnhookWindowsHookEx(hook);
        }
    }

    [UnmanagedCallersOnly]
    private static nint OnKeyboard(int code, nint message, nint data)
    {
        if (code >= 0 && s_current is { } current && (int)message is 0x0100 or 0x0101 or 0x0104 or 0x0105)
        {
            current.OnKey((int)((KeyboardData*)data)->Code, isDown: (int)message is 0x0100 or 0x0104);
        }

        return CallNextHookEx(0, code, message, data);
    }

    [UnmanagedCallersOnly]
    private static nint OnMouse(int code, nint message, nint data)
    {
        // Side buttons only; every movement passes here too, so this has to stay this short.
        if (code >= 0 && (int)message is 0x020B or 0x020C && s_current is { } current)
        {
            current.OnMouseButton((int)(((MouseData*)data)->Buttons >> 16), isDown: (int)message == 0x020B);
        }

        return CallNextHookEx(0, code, message, data);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardData
    {
        public uint Code;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData
    {
        public int X;
        public int Y;
        public uint Buttons;
        public uint Flags;
        public uint Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    [LibraryImport("user32.dll")]
    private static partial nint SetWindowsHookExW(int id, delegate* unmanaged<int, nint, nint, nint> callback, nint module, uint threadId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(out Message message, nint window, uint first, uint last);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessageW(out Message message, nint window, uint first, uint last, uint remove);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessageW(uint threadId, uint message, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);
}
