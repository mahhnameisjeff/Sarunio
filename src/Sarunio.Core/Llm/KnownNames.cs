using System.Text.RegularExpressions;

namespace Sarunio.Core.Llm;

/// <summary>
/// Finds the names in a prompt. DRY makes every phrase unlikely that was there before, and a name of several words is one:
/// with "Elias Thornbury-Vance" three times in the conversation, a small model wrote the full name in 5 of 16 answers,
/// and in 13 when DRY started over at names.
/// </summary>
public static partial class KnownNames
{
    /// <summary>The engine looks through its whole vocabulary for each of them, which takes 3 to 4 ms before every reply.</summary>
    internal const int Most = 24;

    /// <summary>In German every noun has a capital letter. With so many of them, DRY would hardly ever see a phrase.</summary>
    private const double LargestShare = 0.2;

    /// <summary>The settings for a reply to this prompt, with the names that may repeat in it.</summary>
    /// <param name="known">Names that count in any case, such as those of the character and the user.</param>
    public static SamplerSettings Protect(SamplerSettings sampler, IReadOnlyList<ChatMessage> prompt, params IEnumerable<string> known) =>
        sampler.Dry > 0 ? sampler with { Names = Find(prompt.Select(m => m.Text), known) } : sampler;

    /// <returns>Single words: those of the known names first, then what came up most often.</returns>
    internal static IReadOnlyList<string> Find(IEnumerable<string> texts, params IEnumerable<string> known)
    {
        var sure = known.SelectMany(n => Word().Matches(n)).Select(m => m.Value).Where(IsLongEnough).ToList();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var ordinary = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var text in texts)
        {
            var found = FindIn(text, ordinary, out var words);
            if (found.Count <= Math.Max(words * LargestShare, 4))
            {
                foreach (var name in found)
                {
                    counts[name] = counts.GetValueOrDefault(name) + 1;
                }
            }
        }

        return [.. sure.Concat(counts.Where(c => !ordinary.Contains(c.Key)).OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Key)).Distinct(StringComparer.Ordinal).Take(Most)];
    }

    /// <summary>
    /// Words with a capital letter inside a sentence. At its start every word has one, so there it only counts when the
    /// next word has one too: "Elias Thornbury left", but not "The rain".
    /// </summary>
    /// <param name="ordinary">Gets the words that are written small, so that "And Elias" adds no "And".</param>
    private static List<string> FindIn(string text, HashSet<string> ordinary, out int words)
    {
        var names = new List<string>();
        var matches = Word().Matches(text);
        words = matches.Count;
        for (var i = 0; i < matches.Count; i++)
        {
            var word = matches[i];
            if (!char.IsUpper(word.Value[0]))
            {
                ordinary.Add(word.Value);
                continue;
            }

            if (!IsLongEnough(word.Value))
            {
                continue;
            }

            var before = text.AsSpan(0, word.Index).TrimEnd(' ');
            var isFirst = before.Length == 0 || !(char.IsLetterOrDigit(before[^1]) || before[^1] is ',' or '-' or '\'' or '’');
            var isFollowed = i + 1 < matches.Count && char.IsUpper(matches[i + 1].Value[0]) && IsLongEnough(matches[i + 1].Value)
                && matches[i + 1].Index == word.Index + word.Length + 1 && text[word.Index + word.Length] is ' ' or '-';
            if (!isFirst || isFollowed)
            {
                names.Add(word.Value);
            }
        }

        return names;
    }

    private static bool IsLongEnough(string word) => word.Length >= 3;

    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex Word();
}
