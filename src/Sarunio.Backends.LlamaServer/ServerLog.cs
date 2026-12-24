using System.Text.RegularExpressions;
using Sarunio.Core;

namespace Sarunio.Backends.LlamaServer;

/// <summary>
/// The last lines a server wrote, which explain why it failed and may go into the report about the PC. What it writes for
/// debugging is not kept: there is so much of it that it would push out the reason, and it holds the words of the answers.
/// <see cref="DetailLog"/> gets every line.
/// </summary>
/// <param name="area">What the server is called there.</param>
internal sealed partial class ServerLog(string area)
{
    private const int KeptLines = 200;

    private readonly Queue<string> _lines = new();
    private bool _isDebugging;

    /// <param name="line">As the server wrote it. Null when there is nothing more.</param>
    public void Add(string? line)
    {
        // A few debugging lines have colours, also when colours are off.
        line = line is null ? "" : Colour().Replace(line, "");
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        DetailLog.Write(area, line);
        lock (_lines)
        {
            // A message can have several lines, and only the first one says what kind it is.
            _isDebugging = Kind().Match(line) is { Success: true } kind ? kind.Groups[1].Value == "D" : _isDebugging;
            if (_isDebugging)
            {
                return;
            }

            _lines.Enqueue(line);
            if (_lines.Count > KeptLines)
            {
                _lines.Dequeue();
            }
        }
    }

    public IReadOnlyList<string> Read()
    {
        lock (_lines)
        {
            return [.. _lines];
        }
    }

    [GeneratedRegex(@"\x1b\[[\d;]*m")]
    private static partial Regex Colour();

    [GeneratedRegex(@"^\d+\.\d+\.\d+\.\d+ ([A-Z]) ")]
    private static partial Regex Kind();
}
