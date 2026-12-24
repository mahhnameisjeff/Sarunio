namespace Sarunio.Core;

/// <summary>
/// Everything that happens, in full: what goes to the engines and comes back, word for word, and each step as it begins. Far
/// too much for <see cref="DebugLog"/>, so nothing is kept. Only the terminal of a debug build listens.
/// </summary>
public static class DetailLog
{
    /// <summary>Called from any thread.</summary>
    public static event Action<DebugEntry>? Written;

    /// <summary>Somebody listens. Ask before putting together a text that takes time.</summary>
    public static bool IsOn => Written is not null;

    /// <param name="text">As it was sent or received; whoever shows it makes it readable.</param>
    public static void Write(string area, string title, string text = "") => Written?.Invoke(new DebugEntry(DateTimeOffset.Now, area, title, text));
}
