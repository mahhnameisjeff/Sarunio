using System.Globalization;
using System.Text;

namespace Sarunio.Core;

/// <param name="Area">Which part of the app it is about, for example "Chat model".</param>
/// <param name="Title">What happened, in one line.</param>
/// <param name="Text">Everything about it, for example the whole prompt and the answer; may be empty.</param>
public sealed record DebugEntry(DateTimeOffset Time, string Area, string Title, string Text)
{
    public override string ToString()
    {
        var head = string.Create(CultureInfo.InvariantCulture, $"{Time:yyyy-MM-dd HH:mm:ss.fff}  {Area}: {Title}");
        return Text.Length == 0 ? head : $"{head}\n{Text}";
    }
}

/// <summary>
/// What the models got and what they answered, for the user to look at. It holds whole conversations, so it is off unless the
/// user wants it, and it stays in memory: nothing is written to the disk.
/// </summary>
public static class DebugLog
{
    private const int MostEntries = 500;
    private const int MostCharacters = 5_000_000;

    private static readonly Lock Writing = new();
    private static readonly Queue<DebugEntry> Entries = new();
    private static int _characters;
    private static volatile bool _isOn;

    /// <summary>Called from any thread.</summary>
    public static event Action<DebugEntry>? Added;

    /// <summary>Turning it off also forgets what was recorded.</summary>
    public static bool IsOn
    {
        get => _isOn;
        set
        {
            _isOn = value;
            if (!value)
            {
                Clear();
            }
        }
    }

    /// <summary>Also goes to <see cref="DetailLog"/>, whether or not this log is on.</summary>
    /// <param name="isKnown">The text has already been in <see cref="DetailLog"/>, piece by piece, so it only gets the title.</param>
    public static void Write(string area, string title, string text = "", bool isKnown = false)
    {
        DetailLog.Write(area, title, isKnown ? "" : text);
        if (!IsOn)
        {
            return;
        }

        var entry = new DebugEntry(DateTimeOffset.Now, area, title, text);
        lock (Writing)
        {
            Entries.Enqueue(entry);
            _characters += text.Length;
            while (Entries.Count > MostEntries || (_characters > MostCharacters && Entries.Count > 1))
            {
                _characters -= Entries.Dequeue().Text.Length;
            }
        }

        Added?.Invoke(entry);
    }

    /// <returns>Oldest first.</returns>
    public static IReadOnlyList<DebugEntry> Read()
    {
        lock (Writing)
        {
            return [.. Entries];
        }
    }

    public static void Clear()
    {
        lock (Writing)
        {
            Entries.Clear();
            _characters = 0;
        }
    }

    /// <summary>Everything as one text, for a file the user wants to keep or send.</summary>
    public static string Format(IEnumerable<DebugEntry> entries)
    {
        var text = new StringBuilder();
        foreach (var entry in entries)
        {
            text.Append(entry).Append("\n\n");
        }

        return text.ToString();
    }
}
