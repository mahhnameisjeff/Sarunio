using System.Text;

namespace Sarunio.Core.Conversation;

/// <param name="IsNarration">What happens, as opposed to what is said.</param>
public sealed record ReplyPart(string Text, bool IsNarration);

/// <summary>
/// Separates what is said from what happens while a reply is still being written: "*Mira looks up.* You are late."
/// Narration comes out once it is complete; speech as soon as it is clear that it is speech. Stars around a single
/// word only stress it, as in "I *never* said that", so they stay in the speech, as <see cref="Narration"/> shows them.
/// </summary>
public sealed class NarrationReader
{
    private readonly StringBuilder _pending = new();

    public IReadOnlyList<ReplyPart> Add(string piece)
    {
        _pending.Append(piece);
        return Take(isLast: false);
    }

    /// <summary>What is left once the reply is complete. An unclosed narration ends with the reply.</summary>
    public IReadOnlyList<ReplyPart> Finish() => Take(isLast: true);

    private List<ReplyPart> Take(bool isLast)
    {
        var parts = new List<ReplyPart>();
        var text = _pending.ToString();
        var used = 0;
        var speech = new StringBuilder();
        void AddSpeech()
        {
            if (speech.Length > 0)
            {
                parts.Add(new ReplyPart(speech.ToString(), false));
                speech.Clear();
            }
        }

        while (used < text.Length)
        {
            var star = text.IndexOf('*', used);
            if (star < 0)
            {
                speech.Append(text[used..]);
                used = text.Length;
                break;
            }

            speech.Append(text[used..star]);
            var marks = 1;
            while (star + marks < text.Length && text[star + marks] == '*')
            {
                marks++;
            }

            // Bold, a lone star as in "5 * 3", or a star that may still become one of those.
            var opensNarration = marks == 1 && star + 1 < text.Length && !char.IsWhiteSpace(text[star + 1]);
            if (!opensNarration)
            {
                if (star + marks == text.Length && !isLast)
                {
                    used = star;
                    break;
                }

                speech.Append(text, star, marks);
                used = star + marks;
                continue;
            }

            var line = text.IndexOf('\n', star);
            var close = text.IndexOf('*', star + 1);
            var end = close >= 0 && (line < 0 || close < line) ? close : line;
            if (end < 0 && !isLast)
            {
                used = star;
                break;
            }

            end = end < 0 ? text.Length : end;
            var inner = text[(star + 1)..end];
            if (SentenceMarks.IsPhrase(inner))
            {
                AddSpeech();
                parts.Add(new ReplyPart(inner.Trim(), true));
            }
            else
            {
                // A stressed word: the sentence splitter keeps it in the speech.
                speech.Append(text, star, Math.Min(text.Length, end + 1) - star);
            }

            used = Math.Min(text.Length, end + 1);
        }

        AddSpeech();
        _pending.Remove(0, used);
        return parts;
    }
}
