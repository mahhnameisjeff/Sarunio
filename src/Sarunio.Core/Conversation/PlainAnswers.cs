using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Conversation;

/// <summary>
/// For characters that narrate only now and then. Some models describe something in every answer, whatever they are asked
/// for, so the app decides whose turn it is: after a narration come answers that are only spoken.
/// </summary>
public static partial class PlainAnswers
{
    /// <summary>At least so many between two that narrate.</summary>
    internal const int Between = 2;

    /// <summary>Whether the next answer is to have no narration.</summary>
    /// <param name="said">Everything so far, with what the user just said.</param>
    public static bool IsNext(Character character, IReadOnlyList<ChatMessage> said) =>
        character.NarrationAmount == NarrationAmount.Sometimes

        // Whoever sees a glass fall may catch it.
        && (said.Count == 0 || Happening.Find(said[^1]) is null)
        && said.Where(m => m.Role == ChatRole.Assistant).TakeLast(Between).Any(m => Narrates(m.Text));

    /// <summary>Passes on only what is said. An answer in which nothing is said stays as it is, because silence would be worse.</summary>
    public static async IAsyncEnumerable<string> LeaveOutNarrationAsync(IAsyncEnumerable<string> pieces, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var written = new StringBuilder();
        var passed = "";
        await foreach (var piece in pieces.WithCancellation(ct).ConfigureAwait(false))
        {
            written.Append(piece);
            if (Next(Said(TakeCertain(written.ToString()))) is { Length: > 0 } text)
            {
                yield return text;
            }
        }

        var all = written.ToString();
        if (Next(Said(all) is { Length: > 0 } said ? said : all) is { Length: > 0 } rest)
        {
            yield return rest;
        }

        string Next(string text)
        {
            if (!text.StartsWith(passed, StringComparison.Ordinal))
            {
                return "";
            }

            var next = text[passed.Length..];
            passed = text;
            return next;
        }
    }

    private static bool Narrates(string text) => Narration.SplitBlocks(Mood().Replace(text, "")).Any(b => b is [{ IsNarration: true }]);

    /// <summary>The spoken part with the tone of voice before it; empty when there is none.</summary>
    private static string Said(string text)
    {
        var mood = Mood().Match(text).Value;
        text = text[mood.Length..];
        var said = string.Join(' ', Narration.SplitBlocks(text).Where(b => b is not [{ IsNarration: true }]).Select(b => string.Concat(b.Select(p => p.Text))));
        return said.Length == 0 ? "" : mood + said;
    }

    /// <summary>Without what may still turn out to be narration: open asterisks, or closed ones when it is not clear yet what follows.</summary>
    private static string TakeCertain(string text)
    {
        var (open, last) = (-1, -1);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                open = -1;
            }
            else if (text[i] == '*')
            {
                (open, last) = open < 0 ? (i, last) : (-1, open);
                if (open < 0 && i + 2 >= text.Length)
                {
                    return text[..last];
                }
            }
        }

        return open < 0 ? text : text[..open];
    }

    [GeneratedRegex(@"\A\s*\[[^\]\n]*\]\s*")]
    private static partial Regex Mood();
}
