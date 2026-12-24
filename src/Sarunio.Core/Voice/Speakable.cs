using System.Text;
using System.Text.RegularExpressions;

namespace Sarunio.Core.Voice;

/// <summary>A word and how a voice should say it, written as it sounds: "Saoirse" said as "Seer-sha".</summary>
public sealed record Pronunciation(string Word, string SaidAs)
{
    /// <summary>One entry per line, "word = how it sounds"; lines without both halves are left out.</summary>
    public static IReadOnlyList<Pronunciation> Parse(string lines) => [.. lines.Split('\n')
        .Select(line => line.Split(['=', '→'], 2))
        .Where(parts => parts.Length == 2)
        .Select(parts => new Pronunciation(parts[0].Trim(), parts[1].Trim()))
        .Where(p => p.Word.Length > 0 && p.SaidAs.Length > 0)];

    /// <summary>The list as the user writes it, one entry per line.</summary>
    public static string Show(IEnumerable<Pronunciation> list) => string.Join('\n', list.Select(p => $"{p.Word} = {p.SaidAs}"));
}

/// <summary>A pronunciation list that is equal to another with the same entries, so records that hold one compare by content.</summary>
public sealed class PronunciationList(IEnumerable<Pronunciation> entries) : System.Collections.ObjectModel.ReadOnlyCollection<Pronunciation>([.. entries])
{
    public static new PronunciationList Empty { get; } = new([]);

    public static PronunciationList From(IEnumerable<Pronunciation>? entries) => entries switch
    {
        PronunciationList list => list,
        null => Empty,
        _ => new(entries),
    };

    public override bool Equals(object? obj) => obj is PronunciationList other && this.SequenceEqual(other);

    public override int GetHashCode() => this.Aggregate(Count, HashCode.Combine);
}

/// <summary>
/// Makes a sentence speakable before a voice gets it. Chat models write the way people talk: a stutter ("W-when"), a
/// stretched word ("Sooo", "Wheeen") or a word broken at its first letter ("W-hen"). Voices read those as single
/// letters or nonsense. After that come the names and made-up words of the pronunciation list. The chat still shows
/// what was written.
/// </summary>
public sealed partial class Speakable
{
    /// <summary>Changes nothing but the way people write talk.</summary>
    public static Speakable Plain { get; } = new([]);

    /// <summary>Words of one letter and a hyphen that are really written so, and must not be joined.</summary>
    private static readonly HashSet<string> LetterWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a-list", "b-movie", "b-side", "c-section", "d-day", "e-book", "e-mail", "f-word", "g-string", "h-bomb", "i-beam", "j-pop", "k-pop",
        "l-shaped", "o-ring", "q-tip", "s-curve", "s-shaped", "t-bone", "t-junction", "t-shirt", "t-shirts", "u-boat", "u-turn", "v-neck",
        "v-shaped", "x-ray", "x-rays", "x-rated", "y-axis", "z-axis",
    };

    /// <summary>Starts of real words that a hyphen joins to a word beginning the same way: "re-read" is no stutter.</summary>
    private static readonly HashSet<string> Prefixes = new(StringComparer.OrdinalIgnoreCase) { "re", "co", "de", "un", "bi", "ex", "in", "pre", "non" };

    /// <summary>Common words with a doubled letter, which a stretched word comes back to: "coool" is "cool", not "col".</summary>
    private static readonly HashSet<string> Doubled = new(StringComparer.OrdinalIgnoreCase)
    {
        "all", "been", "book", "boo", "call", "cool", "deep", "door", "feel", "fall", "food", "free", "good", "goodness", "hell", "hmm",
        "keep", "kill", "look", "meet", "mm", "moon", "need", "noon", "off", "poor", "room", "see", "seen", "sleep", "smell", "soon", "still",
        "stuff", "sweet", "tell", "too", "took", "tree", "wee", "week", "well", "will", "yell", "zoo", "shh", "pss", "brr", "grr", "ahh", "ohh",
    };

    private const string Vowels = "aeiouyäöüåæøõāēīōūáéíóúàèìòùâêîôû";

    private readonly (Regex Word, string SaidAs)[] _list;

    /// <param name="list">Earlier entries win where two are for the same word.</param>
    public Speakable(IEnumerable<Pronunciation> list) => _list = [.. list
        .Where(p => !string.IsNullOrWhiteSpace(p.Word) && !string.IsNullOrWhiteSpace(p.SaidAs))
        .DistinctBy(p => p.Word.Trim(), StringComparer.OrdinalIgnoreCase)

        // Longer first, so "New Haven" goes before "Haven".
        .OrderByDescending(p => p.Word.Trim().Length)
        .Select(p => (new Regex($@"(?<![\w-]){Regex.Escape(p.Word.Trim())}(?![\w-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), p.SaidAs.Trim()))];

    /// <summary>The character's own list first, so it wins over the one for everyone.</summary>
    public static Speakable For(IEnumerable<Pronunciation>? character, IEnumerable<Pronunciation>? everyone) =>
        new([.. character ?? [], .. everyone ?? []]);

    /// <summary>The sentence as the voice should get it.</summary>
    public string Prepare(string text)
    {
        var result = Stutter().Replace(text, m => KeepsHyphen(m) ? m.Value : Capitalized(m.Groups["word"].Value, char.IsUpper(m.Value[0])));
        result = BrokenWord().Replace(result, m => LetterWords.Contains(m.Groups["letter"].Value + "-" + m.Groups["rest"].Value) ? m.Value : m.Groups["letter"].Value + m.Groups["rest"].Value);
        result = Stretched().Replace(result, m => IsWrittenSo(m.Value) ? m.Value : Shorten(m.Value));
        foreach (var (word, saidAs) in _list)
        {
            result = word.Replace(result, saidAs.Replace("$", "$$", StringComparison.Ordinal));
        }

        return result;
    }

    /// <summary>A real word with a hyphen, not a stutter: "re-read", or "so-so" with the whole word twice.</summary>
    private static bool KeepsHyphen(Match stutter) => Prefixes.Contains(stutter.Groups["start"].Value)
        || (stutter.Groups["start"].Length >= 2 && stutter.Groups["start"].Value.Equals(stutter.Groups["word"].Value, StringComparison.OrdinalIgnoreCase));

    /// <summary>A stutter at the start of a sentence leaves its capital to the word.</summary>
    private static string Capitalized(string word, bool isCapital) => isCapital && word.Length > 0 ? char.ToUpperInvariant(word[0]) + word[1..] : word;

    /// <summary>Not stretched: a Roman numeral as in "World War III", or one letter three times as in "AAA" and "www".</summary>
    private static bool IsWrittenSo(string word) => RomanNumeral().IsMatch(word)
        || (word.Length == 3 && word.All(c => c == word[0]) && (char.IsUpper(word[0]) || word[0] == 'w'));

    /// <summary>Letters three or more times in a row come back to the word: once, or twice where the word has them twice.</summary>
    private static string Shorten(string word)
    {
        var once = Collapse(word, 1);
        var twice = Collapse(word, 2);
        return Doubled.Contains(twice) ? twice : once;
    }

    /// <summary>
    /// Each run of three or more of the same letter becomes at most <paramref name="most"/> of it. A consonant inside the word
    /// stays twice: "sorrry" and the German "Schifffahrt" sound right with two, and "verry" like "very".
    /// </summary>
    private static string Collapse(string word, int most)
    {
        var result = new StringBuilder(word.Length);
        for (var i = 0; i < word.Length;)
        {
            var end = i;
            while (end < word.Length && char.ToLowerInvariant(word[end]) == char.ToLowerInvariant(word[i]))
            {
                end++;
            }

            var run = end - i;
            var isInside = i > 0 && end < word.Length && !Vowels.Contains(char.ToLowerInvariant(word[i]));
            result.Append(word, i, run < 3 || !char.IsLetter(word[i]) ? run : isInside ? 2 : most);
            i = end;
        }

        return result.ToString();
    }

    /// <summary>"W-when", "I-I", "N-n-no": the start of the next word, once or more, with hyphens.</summary>
    [GeneratedRegex(@"(?<![\w-])(?<start>[A-Za-z]{1,3})(?:-\k<start>)*-(?<word>\k<start>[A-Za-z]*)(?![\w-])", RegexOptions.IgnoreCase)]
    private static partial Regex Stutter();

    /// <summary>"W-hen" at the start of a sentence: one capital, a hyphen and the rest of the word in small letters.</summary>
    [GeneratedRegex(@"(?<=^|[.!?…]\s+|[""“‘(]\s*)(?<letter>[A-Z])-(?<rest>[a-z]{2,})(?![\w-])")]
    private static partial Regex BrokenWord();

    /// <summary>A word with one letter three or more times in a row. Digits are no letters: "1000" is not a stretched "10".</summary>
    [GeneratedRegex(@"\b\w*(\p{L})\1{2,}\w*\b")]
    private static partial Regex Stretched();

    /// <summary>In capitals, or a small one as in "part iii".</summary>
    [GeneratedRegex(@"\A(?:M{0,3}(?:CM|CD|D?C{0,3})(?:XC|XL|L?X{0,3})(?:IX|IV|V?I{0,3})|x{0,3}(?:ix|iv|v?i{0,3}))\z")]
    private static partial Regex RomanNumeral();
}
