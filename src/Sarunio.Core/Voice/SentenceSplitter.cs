using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Sarunio.Core.Voice;

/// <summary>
/// Cuts a reply into sentences while it is still being written, so speech can start with the first one. Leaves
/// out what should not be spoken: *actions*, emoji, and the narration around "quoted speech".
/// </summary>
public sealed class SentenceSplitter
{
    /// <summary>
    /// A first sentence longer than this is cut at a comma or before a joining word, to start speaking sooner. The
    /// price: narration that is longer than this before its first comma is spoken up to there, because only the
    /// quote after it shows what it is.
    /// </summary>
    private const int FirstClauseLength = 28;

    /// <summary>Later sentences are only cut when they are too long for a voice engine to say in one breath.</summary>
    private const int LaterClauseLength = 200;

    /// <summary>Thai and Lao are cut at a space once there is this much. They do not say where a sentence ends.</summary>
    private const int PhraseLength = 60;

    /// <summary>As for <see cref="Conversation.ReplyMood"/>.</summary>
    private const int LongestBracket = 80;

    private const string ClauseEnds = ",;:—–،؛";
    private const string Quotes = "\"“”„«»";
    private const string ClosingMarks = "\"“”»'’)]" + SentenceMarks.WideClosing;

    private static readonly HashSet<string> JoiningWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "and", "but", "or", "so", "because", "until", "unless", "while", "when", "where", "before", "after", "if", "that", "which", "who", "though",
        "for", "with", "without", "from", "into", "about", "by", "instead", "than",
    };

    private readonly StringBuilder _pending = new();
    private string? _held;
    private bool _anySpoken;
    private bool _inQuote;

    /// <summary>The reply is written like a novel: only what stands in quotes is said out loud.</summary>
    private bool _onlyQuotes;

    /// <summary>Splits a streamed reply. Every sentence comes out as soon as it is known to be complete.</summary>
    public static async IAsyncEnumerable<string> SplitAsync(IAsyncEnumerable<string> pieces, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var splitter = new SentenceSplitter();
        await foreach (var piece in pieces.WithCancellation(ct).ConfigureAwait(false))
        {
            foreach (var sentence in splitter.Add(piece))
            {
                yield return sentence;
            }
        }

        foreach (var sentence in splitter.Finish())
        {
            yield return sentence;
        }
    }

    public IReadOnlyList<string> Add(string piece)
    {
        _pending.Append(piece);
        return Take(isLast: false);
    }

    /// <summary>Returns what is left once the reply is complete.</summary>
    public IReadOnlyList<string> Finish() => Take(isLast: true);

    private List<string> Take(bool isLast)
    {
        var sentences = new List<string>();
        while (true)
        {
            var text = _pending.ToString();
            var start = text.Length - text.AsSpan().TrimStart().Length;
            if (start == text.Length && !isLast)
            {
                return sentences;
            }

            // Narration is only recognisable by the quote that follows it, so each sentence waits for one more letter.
            if (_held is { } held)
            {
                _held = null;
                if (start < text.Length && Quotes.Contains(text[start]))
                {
                    _onlyQuotes = true;
                }
                else
                {
                    Speak(held, sentences);
                }
            }

            if (start == text.Length)
            {
                return sentences;
            }

            var end = FindEnd(text, start, isLast);
            if (end < 0)
            {
                return sentences;
            }

            _pending.Remove(0, end);

            // A phrase cut off before "until" gets a comma, so the voice does not drop as if the sentence were over.
            var chunk = RemoveActions(text[start..end]);
            var isCutPhrase = !isLast && char.IsLetterOrDigit(text[end - 1]);
            AddChunk(isCutPhrase ? chunk + "," : chunk, endsParagraph: chunk.EndsWith('\n'), sentences);
        }
    }

    /// <returns>The position after the sentence that starts at <paramref name="start"/>, or -1 when it may go on.</returns>
    private int FindEnd(string text, int start, bool isLast)
    {
        // Nobody says a tone of voice such as "[warm, teasing]", so it does not count, and it is not cut in two.
        var unsaid = 0;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '[' && BracketEnd(text, i) is var closed && closed != i)
            {
                if (closed < 0 && !isLast)
                {
                    return -1;
                }

                closed = closed < 0 ? text.Length : closed;
                unsaid += closed - i;
                i = closed - 1;
                continue;
            }

            if (c == '*')
            {
                var marks = CountMarks(text, i);
                if (IsActionStart(text, i, marks))
                {
                    var close = FindActionEnd(text, i, marks);
                    if (close < 0 && !isLast)
                    {
                        return -1;
                    }

                    i = close < 0 ? text.Length : close - 1;
                    continue;
                }

                i += marks - 1;
                continue;
            }

            if (c == '\n' || SentenceMarks.IsClearEnd(c))
            {
                return i + 1;
            }

            if (SentenceMarks.IsEnd(c))
            {
                var after = i + 1;
                while (after < text.Length && (SentenceMarks.IsEnd(text[after]) || ClosingMarks.Contains(text[after])))
                {
                    after++;
                }

                var next = after;
                while (next < text.Length && text[next] is ' ' or '\t')
                {
                    next++;
                }

                if (next == text.Length && !isLast)
                {
                    return -1;
                }

                if (next == text.Length || (next > after && SentenceMarks.GoesOn(text.AsSpan(start, i - start), text.AsSpan(i, after - i), text[next]) != true) || text[next] == '\n')
                {
                    return after;
                }

                i = after - 1;
                continue;
            }

            if (c == ' ' && !_anySpoken && !_inQuote && i - start - unsaid >= FirstClauseLength && char.IsLetterOrDigit(text[i - 1]) && StartsJoiningWord(text, i + 1))
            {
                return i;
            }

            // A Chinese or Japanese character takes about as long to say as two letters.
            var isWide = SentenceMarks.WideClauseEnds.Contains(c);
            var longEnough = (i - start - unsaid) * (isWide ? 2 : 1) >= (_anySpoken ? LaterClauseLength : FirstClauseLength);
            if (longEnough && (isWide || (ClauseEnds.Contains(c) && i + 1 < text.Length && text[i + 1] == ' ')))
            {
                return i + 1;
            }

            if (c == ' ' && i > start && SentenceMarks.EndsAtSpaces(text[i - 1]) && i - start - unsaid >= (_anySpoken ? PhraseLength : FirstClauseLength))
            {
                return i + 1;
            }
        }

        return isLast ? text.Length : -1;
    }

    /// <returns>The position after the bracket; -1 when it may still be closed, and <paramref name="at"/> when it is none for a tone of voice.</returns>
    private static int BracketEnd(string text, int at)
    {
        for (var i = at + 1; i < text.Length; i++)
        {
            if (text[i] == ']')
            {
                return i + 1;
            }

            if (i - at > LongestBracket || text[i] is '[' or '\n' || char.IsAsciiDigit(text[i]))
            {
                return at;
            }
        }

        return -1;
    }

    /// <summary>False as well while the word may still grow, as "so" into "some".</summary>
    private static bool StartsJoiningWord(string text, int at)
    {
        var end = at;
        while (end < text.Length && char.IsLetter(text[end]))
        {
            end++;
        }

        return end < text.Length && JoiningWords.Contains(text[at..end]);
    }

    /// <summary>Takes one cut-out piece, follows its quotes, and keeps what should be spoken.</summary>
    private void AddChunk(string chunk, bool endsParagraph, List<string> sentences)
    {
        var trimmed = chunk.Trim();
        var startsQuoted = _inQuote || (trimmed.Length > 0 && Quotes.Contains(trimmed[0]));
        var quoted = new StringBuilder();
        var all = new StringBuilder();
        var speechEndsInQuote = false;
        foreach (var c in trimmed)
        {
            if (Quotes.Contains(c))
            {
                // "She leaves." ends inside its quotes; "Run" is a word that does not.
                speechEndsInQuote |= _inQuote && quoted.Length > 0
                    && (SentenceMarks.IsEnd(quoted[^1]) || (ClauseEnds + SentenceMarks.WideClauseEnds).Contains(quoted[^1]));
                _inQuote = c is '«' or '„' || (c is not ('»' or '”') && !_inQuote);
                quoted.Append(' ');
                continue;
            }

            all.Append(c);
            if (_inQuote)
            {
                quoted.Append(c);
            }
        }

        _onlyQuotes |= startsQuoted && (speechEndsInQuote || _inQuote);
        if (endsParagraph)
        {
            _inQuote = false;
        }

        if (_onlyQuotes)
        {
            Speak(quoted.ToString(), sentences);
        }
        else if (startsQuoted)
        {
            Speak(all.ToString(), sentences);
        }
        else
        {
            _held = all.ToString();
        }
    }

    private void Speak(string text, List<string> sentences)
    {
        var clean = Clean(text);
        if (clean.Any(char.IsLetterOrDigit))
        {
            sentences.Add(clean);
            _anySpoken = true;
        }
    }

    private static int CountMarks(string text, int at)
    {
        var count = 0;
        while (at + count < text.Length && text[at + count] == '*')
        {
            count++;
        }

        return count;
    }

    /// <summary>In "5 * 3" the star stands alone; an action starts right after it.</summary>
    private static bool IsActionStart(string text, int at, int marks) => at + marks >= text.Length || !char.IsWhiteSpace(text[at + marks]);

    /// <returns>The position after the closing stars, or -1 when they have not come yet. A line break ends an unclosed action.</returns>
    private static int FindActionEnd(string text, int at, int marks)
    {
        var line = text.IndexOf('\n', at);
        var close = text.IndexOf('*', at + marks);
        return close >= 0 && (line < 0 || close < line) ? close + Math.Min(marks, CountMarks(text, close)) : line;
    }

    /// <summary>Drops *leans closer* but keeps single stressed words, as in "I *never* said that", and **bold** text.</summary>
    private static string RemoveActions(string text)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '*')
            {
                result.Append(text[i]);
                continue;
            }

            var marks = CountMarks(text, i);
            var end = IsActionStart(text, i, marks) ? FindActionEnd(text, i, marks) : -1;
            if (end < 0)
            {
                // A lone star is dropped; an action the reply never closed is dropped with everything after it.
                if (IsActionStart(text, i, marks))
                {
                    break;
                }

                i += marks - 1;
                continue;
            }

            var inner = text[(i + marks)..end].TrimEnd('*');
            var isStressedWord = marks == 1 && !SentenceMarks.IsPhrase(inner) && IsInsideSentence(text, i, end);
            result.Append(marks > 1 || isStressedWord ? inner : " ");
            i = end - 1;
        }

        return result.ToString();
    }

    /// <summary>A stressed word is part of its sentence: the sentence goes on after it, or ends right behind it.</summary>
    private static bool IsInsideSentence(string text, int start, int end)
    {
        var goesOn = end + 1 < text.Length && text[end] == ' ' && char.IsLower(text[end + 1]);
        var followsWord = start >= 2 && text[start - 1] == ' ' && char.IsLetterOrDigit(text[start - 2]);
        return goesOn || (followsWord && end < text.Length && char.IsPunctuation(text[end])) || (start > 0 && SentenceMarks.HasNoSpaces(text[start - 1]));
    }

    /// <summary>Removes emoji and their invisible helpers, and tidies the spaces that are left.</summary>
    private static string Clean(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            var isEmoji = (category is UnicodeCategory.OtherSymbol && rune.Value > 0x2000) || rune.Value is >= 0x1F3FB and <= 0x1F3FF
                || rune.Value is 0x200D or 0x20E3 or (>= 0xFE00 and <= 0xFE0F);
            if (Rune.IsWhiteSpace(rune) || isEmoji)
            {
                if (result.Length > 0 && result[^1] != ' ')
                {
                    result.Append(' ');
                }
            }
            else
            {
                // No space before punctuation, where an action or emoji was taken out.
                if (result.Length > 0 && result[^1] == ' ' && rune.Value < 128 && ".,!?;:".Contains((char)rune.Value))
                {
                    result.Length--;
                }

                result.Append(rune);
            }
        }

        return result.ToString().Trim();
    }
}
