namespace Sarunio.Core;

/// <summary>
/// Where sentences end, in every script the voices speak. Speech, the length of a reply and narration all go by this, so
/// they agree about what a sentence is.
/// </summary>
internal static class SentenceMarks
{
    /// <summary>They end a sentence only where a space follows, because they also stand in "3.5" and "e.g.".</summary>
    private const string Latin = ".!?…";

    /// <summary>They end one wherever they stand: Chinese and Japanese, Hindi, Arabic, Urdu, Armenian, Burmese and Khmer.</summary>
    private const string Clear = "。！？｡।॥؟۔։။។៕";

    /// <summary>Commas and the like that need no space behind them.</summary>
    public const string WideClauseEnds = "，、；：";

    /// <summary>Closing quotes and brackets of Chinese and Japanese.</summary>
    public const string WideClosing = "」』）】》";

    /// <summary>What stands before a full stop that ends nothing.</summary>
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "mr", "mrs", "ms", "dr", "prof", "st", "sr", "jr", "vs", "capt", "lt", "sgt", "col", "gen", "rev", "hon", "e.g", "i.e",
        "hr", "fr", "nr", "ca", "bzw", "z.b", "d.h", "u.a", "sra", "srta", "dra", "plkst",
    };

    public static char[] All { get; } = [.. Latin + Clear];

    public static bool IsEnd(char c) => Latin.Contains(c) || IsClearEnd(c);

    public static bool IsClearEnd(char c) => Clear.Contains(c);

    /// <summary>
    /// Whether a sentence goes on behind a mark and a space: the full stop belongs to "Dr.", "J. Smith", "3. Mai" or
    /// "2024. gadā", or an ellipsis is only a pause.
    /// </summary>
    /// <param name="before">The sentence up to the mark; its last word is enough.</param>
    /// <param name="marks">The mark and all others right behind it.</param>
    /// <param name="next">What comes after the space; null when it is not known yet.</param>
    /// <returns>Null when only what comes next tells.</returns>
    public static bool? GoesOn(ReadOnlySpan<char> before, ReadOnlySpan<char> marks, char? next)
    {
        bool? IfSmall() => next is { } letter ? char.IsLower(letter) : null;
        if (marks[0] == '…' || marks.StartsWith("..", StringComparison.Ordinal))
        {
            return IfSmall();
        }

        if (marks[0] != '.')
        {
            return false;
        }

        // A day or a number in a list goes on. Where a short number does end a sentence, nothing is lost by taking the next one with it.
        var digits = before.Length - before.TrimEnd("0123456789").Length;
        if (digits > 0)
        {
            return marks.Length > 1 ? false : digits <= 2 ? true : IfSmall();
        }

        var start = before.Length;
        while (start > 0 && (char.IsLetter(before[start - 1]) || before[start - 1] == '.'))
        {
            start--;
        }

        var word = before[start..];
        var isInitial = word.Length == 1 && char.IsUpper(word[0]) && word[0] != 'I';
        return isInitial || Abbreviations.Contains(word.ToString());
    }

    /// <summary>Whether what stands between two stars is narration, and not one stressed word.</summary>
    public static bool IsPhrase(string text)
    {
        const int longestWord = 12;
        text = text.Trim();

        // Without spaces only the length tells. One Chinese or Japanese character says about as much as three letters.
        return text.Contains(' ', StringComparison.Ordinal) || text.Any(IsClearEnd) || text.Sum(c => IsWide(c) ? 3 : HasNoSpaces(c) ? 1 : 0) > longestWord;
    }

    /// <summary>Whether words are written without spaces between them in the script of this character.</summary>
    public static bool HasNoSpaces(char c) => IsWide(c) || EndsAtSpaces(c) || c is (>= '\u1000' and <= '\u109F') or (>= '\u1780' and <= '\u17FF');

    /// <summary>Thai and Lao have no mark at the end of a sentence, only a space.</summary>
    public static bool EndsAtSpaces(char c) => c is >= '\u0E00' and <= '\u0EFF';

    /// <summary>Chinese characters and Japanese syllables.</summary>
    private static bool IsWide(char c) => c is (>= '\u3040' and <= '\u30FF') or (>= '\u3400' and <= '\u9FFF');
}
