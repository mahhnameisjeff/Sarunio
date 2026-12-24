using System.Runtime.CompilerServices;
using System.Text;

namespace Sarunio.Core.Conversation;

/// <summary>
/// Keeps a reply from running away while it is being written: it ends at a sentence once the reply is clearly longer
/// than asked, and where the model starts to write the user's lines. A label with the character's own name is taken off.
/// </summary>
/// <param name="maxSentences">Null for no limit. Narration counts too.</param>
public sealed class ReplyGuard(string characterName, string userName, int? maxSentences)
{
    /// <summary>What may stand after the end of a sentence and still belong to it.</summary>
    private const string Closing = "*\"”'’)]»" + SentenceMarks.WideClosing;

    /// <summary>So much of what was passed on is kept, to know the word before a full stop.</summary>
    private const int KeptBefore = 16;

    /// <summary>Whose lines are not the character's.</summary>
    private readonly string[] _user = [.. new[] { userName, "User", "You", "{{user}}" }.Where(n => !string.IsNullOrWhiteSpace(n))];

    private readonly StringBuilder _pending = new();
    private string _before = "";
    private bool _atLineStart = true;
    private bool _afterLabel;
    private int _sentences;

    /// <summary>The model went on longer than allowed, or wrote for the user, and was stopped.</summary>
    public bool WasCut { get; private set; }

    /// <summary>The sentences a reply may have when asked for <paramref name="wanted"/>: some room, because models count loosely.</summary>
    public static int Limit(int wanted) => wanted + Math.Max(2, wanted / 2);

    /// <summary>Passes the reply on until it has to stop. Stopping ends the stream it reads, so the model stops writing.</summary>
    public async IAsyncEnumerable<string> LimitAsync(IAsyncEnumerable<string> pieces, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var piece in pieces.WithCancellation(ct).ConfigureAwait(false))
        {
            var (text, stop) = Add(piece);
            if (text.Length > 0)
            {
                yield return text;
            }

            if (stop)
            {
                WasCut = true;
                yield break;
            }
        }

        var (rest, _) = Finish();
        if (rest.Length > 0)
        {
            yield return rest;
        }
    }

    /// <returns>What can be passed on now, and whether the reply has to end after it.</returns>
    internal (string Text, bool Stop) Add(string piece)
    {
        _pending.Append(piece);
        return Take(isLast: false);
    }

    /// <returns>What was held back until it was clear how it goes on.</returns>
    internal (string Text, bool Stop) Finish() => Take(isLast: true);

    private (string Text, bool Stop) Take(bool isLast)
    {
        var text = _pending.ToString();
        var output = new StringBuilder();
        var i = 0;
        var stop = false;
        while (i < text.Length && !stop)
        {
            // The space after a label that was taken off may come in the next piece.
            if (_afterLabel && text[i] is ' ' or '\t')
            {
                i++;
                continue;
            }

            _afterLabel = false;
            if (_atLineStart)
            {
                // Still too short to tell, for example "Pet" on the way to "Peter:".
                var line = text[i..];
                var label = FindLabel(line, characterName);
                var isOver = _user.Select(name => FindLabel(line, name)).ToList();
                if (!isLast && (label is null || isOver.Contains(null)))
                {
                    break;
                }

                if (isOver.Exists(length => length > 0))
                {
                    stop = true;
                    break;
                }

                _atLineStart = false;
                if (label > 0)
                {
                    i += label.Value;
                    _afterLabel = true;
                    continue;
                }
            }

            var c = text[i];
            if (!SentenceMarks.IsEnd(c))
            {
                output.Append(c);
                _atLineStart = c == '\n';
                i++;
                continue;
            }

            // The whole ending: "?!", "..." and closing marks such as the star of a narration.
            var end = i;
            while (end < text.Length && (SentenceMarks.IsEnd(text[end]) || Closing.Contains(text[end])))
            {
                end++;
            }

            if (end == text.Length && !isLast)
            {
                break;
            }

            var next = end;
            while (next < text.Length && char.IsWhiteSpace(text[next]) && text[next] is not ('\n' or '\r'))
            {
                next++;
            }

            var isEnd = next == text.Length && isLast ? true
                : text[i..end].Any(SentenceMarks.IsClearEnd) || (end < text.Length && text[end] is '\n' or '\r') ? true
                : next == end ? false
                : !SentenceMarks.GoesOn(_before + output, text.AsSpan(i, end - i), next < text.Length ? text[next] : null);
            if (isEnd is null)
            {
                break;
            }

            output.Append(text, i, end - i);
            i = end;
            if (isEnd.Value)
            {
                _sentences++;
                stop = _sentences >= maxSentences;
            }
        }

        _pending.Remove(0, i);
        _before += output;
        _before = _before.Length > KeptBefore ? _before[^KeptBefore..] : _before;
        return (output.ToString(), stop);
    }

    /// <returns>How long a label with this name is at the start of a line, 0 when there is none, and null while there may still come one.</returns>
    private static int? FindLabel(string line, string name)
    {
        var rest = line.TrimStart(' ', '\t', '*');
        if (!rest.StartsWith(name, StringComparison.OrdinalIgnoreCase))
        {
            return name.StartsWith(rest, StringComparison.OrdinalIgnoreCase) ? null : 0;
        }

        var after = rest[name.Length..].TrimStart(' ', '\t', '*');
        return after.Length == 0 ? null : after[0] is ':' or '：' ? line.Length - after.Length + 1 : 0;
    }
}
