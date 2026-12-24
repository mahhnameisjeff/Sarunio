using System.Collections.Frozen;

namespace Sarunio.Backends.Kokoro;

/// <summary>The symbols that Kokoro models know, and how a long text is cut into parts they can say.</summary>
internal static class KokoroSymbols
{
    /// <summary>The most symbols a model says at once.</summary>
    public const int Most = 510;

    /// <summary>From the configuration of Kokoro 1.0. The place of a symbol is its number; "_" marks a number without one.</summary>
    private const string Symbols =
        "_;:,.!?¡¿—…\"()“” \u0303ʣʥʦʨᵝ\uAB67AI_____O_Q_ST__W_Yᵊabcdef_hijklmnopq" +
        "rstuvwxyzɑɐɒæ__βɔɕç_ɖðʤə_ɚɛɜ__ɟ_ɡ______ɥ_ɨɪʝ______ɯɰŋɳɲɴø_ɸθ" +
        "œ__ɹ_ɾɻ_ʁɽʂʃʈʧ_ʊʋ_ʌɣɤ_χʎ___ʒʔ_______ˈˌː___ʰ_ʲ____↓_→↗↘___ᵻ";

    /// <summary>Where a long text is cut: at the end of a sentence if there is one, else at a comma, else between words.</summary>
    private static readonly string[] Cuts = [".!?:", ",", " "];

    private const string PauseMarks = ";:,.!?…¿";

    private static readonly FrozenDictionary<char, long> Numbers = Symbols
        .Select((symbol, number) => KeyValuePair.Create(symbol, (long)number))
        .Where(s => s.Key != '_')
        .ToFrozenDictionary();

    /// <summary>The parts of a text, one after the other. Symbols that no model knows are left out.</summary>
    /// <param name="sounds">One or more lines. A line always ends a part, with a pause.</param>
    public static IEnumerable<string> Split(string sounds)
    {
        foreach (var line in sounds.Trim().Replace("\n", ".\n", StringComparison.Ordinal).Split('\n'))
        {
            var rest = string.Concat(line.Where(Numbers.ContainsKey)).Trim();
            while (rest.Length > Most)
            {
                var end = FindCut(rest);
                yield return rest[..end].TrimEnd();
                rest = rest[end..].TrimStart();
            }

            if (rest.Length > 0)
            {
                yield return rest;
            }
        }
    }

    /// <summary>The numbers of the symbols, with the empty one that models expect before and after them.</summary>
    public static long[] Encode(string part) => [0, .. part.Select(symbol => Numbers[symbol]), 0];

    private static int FindCut(string text)
    {
        var end = Cuts.Select(marks => text.AsSpan(0, Most).LastIndexOfAny(marks) + 1).FirstOrDefault(cut => cut > 0, Most);
        while (end < Most && PauseMarks.Contains(text[end]))
        {
            end++;
        }

        return end;
    }
}
