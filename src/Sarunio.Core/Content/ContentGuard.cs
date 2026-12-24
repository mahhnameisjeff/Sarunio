using System.Runtime.CompilerServices;
using System.Text;
using Sarunio.Core.Characters;

namespace Sarunio.Core.Content;

/// <summary>Reads an answer while it is written, and ends it before the word that would cross the line in <see cref="ContentRules"/>.</summary>
/// <param name="before">What was said before the answer, the newest last.</param>
public sealed class ContentGuard(ContentRules rules, IReadOnlyList<string> before)
{
    /// <summary>So much stays back where words are not set apart by spaces; no word of the lists is longer there.</summary>
    private const int KeptBack = 8;

    /// <summary>So much more is read before an answer is stopped: "naked" may go on with "branches", and nothing is said in the meantime.</summary>
    private const int ReadOn = 40;

    private readonly StringBuilder _written = new();

    /// <summary>The answer was stopped. Nothing of it may stay.</summary>
    public bool HasRefused { get; private set; }

    /// <summary>All of the answer up to where it was stopped.</summary>
    public string Written => _written.ToString();

    /// <summary>Passes the answer on, a word later than it comes.</summary>
    public async IAsyncEnumerable<(Character? Speaker, string Text)> ReadAsync(IAsyncEnumerable<(Character? Speaker, string Text)> pieces, [EnumeratorCancellation] CancellationToken ct = default)
    {
        Character? current = null;
        var pending = "";
        var doubtfulFrom = 0;
        await foreach (var (speaker, text) in pieces.WithCancellation(ct).ConfigureAwait(false))
        {
            if (speaker?.Id != current?.Id && pending.Length > 0)
            {
                if (rules.Refuses(Written, before))
                {
                    HasRefused = true;
                    yield break;
                }

                yield return (current, pending);
                (pending, doubtfulFrom) = ("", 0);
            }

            current = speaker;
            _written.Append(text);
            pending += text;
            var ready = FindReady(pending);
            if (ready == 0)
            {
                continue;
            }

            if (rules.Refuses(Written, before))
            {
                doubtfulFrom = doubtfulFrom == 0 ? _written.Length : doubtfulFrom;
                if (_written.Length - doubtfulFrom < ReadOn)
                {
                    continue;
                }

                HasRefused = true;
                yield break;
            }

            doubtfulFrom = 0;
            yield return (current, pending[..ready]);
            pending = pending[ready..];
        }

        HasRefused = pending.Length > 0 && rules.Refuses(Written, before);
        if (pending.Length > 0 && !HasRefused)
        {
            yield return (current, pending);
        }
    }

    /// <returns>How much ends with a whole word.</returns>
    private static int FindReady(string text)
    {
        var last = text.Length;
        while (last > 0 && (char.IsLetterOrDigit(text[last - 1]) || text[last - 1] is '\'' or '’' or '-'))
        {
            last--;
        }

        // Letters from here on are Chinese, Japanese or Korean.
        return text.Length - last > KeptBack && text[^1] >= '\u2E80' ? text.Length - KeptBack : last;
    }
}
