namespace Sarunio.App.Services;

/// <summary>The screens the user has visited, for going back and forward like in a browser.</summary>
public sealed class ScreenHistory
{
    private const int MostKept = 50;

    private readonly List<Type> _screens = [];
    private int _at = -1;

    /// <summary>Call it for every screen that opens, also after going back or forward.</summary>
    public void Visit(Type screen)
    {
        if (_at >= 0 && _screens[_at] == screen)
        {
            return;
        }

        // Whoever goes somewhere else from here cannot go forward any more.
        _screens.RemoveRange(_at + 1, _screens.Count - _at - 1);
        _screens.Add(screen);
        if (_screens.Count > MostKept)
        {
            _screens.RemoveAt(0);
        }

        _at = _screens.Count - 1;
    }

    /// <returns>The screen to open, or null when there is none before this one.</returns>
    public Type? GoBack() => _at > 0 ? _screens[--_at] : null;

    /// <returns>The screen to open, or null when there is none after this one.</returns>
    public Type? GoForward() => _at + 1 < _screens.Count ? _screens[++_at] : null;
}
