using System.Text.RegularExpressions;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Conversation;

/// <summary>
/// Decides who speaks next in a scene. The chat model does not: left alone, it lets everybody speak each time, always in
/// the same order, whoever was asked.
/// </summary>
public static partial class SceneTurns
{
    /// <summary>Whoever was silent for so many turns of the user says something too, also when somebody else was asked.</summary>
    private const int LongestSilence = 3;

    /// <summary>Speech recognition writes "Victor" for "Viktor". In shorter names one letter makes another word.</summary>
    private const int ShortestMisheardName = 5;

    /// <summary>Endings in languages that change names, such as "Emmai" and "Viktoram" in Latvian.</summary>
    private const int LongestEnding = 3;

    /// <returns>Who speaks, one after another: whoever the user names, else who spoke last and then who was quiet the longest.</returns>
    /// <param name="messages">Everything said so far. When the last one is not the user's, they go on among themselves.</param>
    /// <param name="language">What is spoken, as a two-letter code; null or "auto" when that is not known.</param>
    public static IReadOnlyList<Character> Choose(Cast cast, IReadOnlyList<ChatMessage> messages, string? language = null)
    {
        int LastLine(Character member) => messages.ToList().FindLastIndex(m => m.By?.Id == member.Id);
        var quietest = cast.Members.OrderBy(LastLine).ToList();
        var last = messages.LastOrDefault(m => m.By is not null)?.By is { } by ? cast.Members.FirstOrDefault(m => m.Id == by.Id) : null;
        if (messages is not [.., { Role: ChatRole.User }])
        {
            var next = quietest.First(m => m != last);
            return [next, quietest.First(m => m != next)];
        }

        var words = string.Join('\n', messages.Reverse().TakeWhile(m => m.Role == ChatRole.User).Reverse().Select(m => m.Text));
        var asked = FindNamed(cast, words, language);
        if (asked.Count > 1)
        {
            return asked;
        }

        var first = asked.FirstOrDefault() ?? last ?? quietest[0];
        var second = quietest.First(m => m != first);
        var isLeftOut = messages.Skip(LastLine(second) + 1).Count(m => m.Role == ChatRole.User) >= LongestSilence;
        return asked.Count == 0 || isLeftOut ? [first, second] : [first];
    }

    /// <returns>Whose names are in the text, in the order they come up.</returns>
    internal static IReadOnlyList<Character> FindNamed(Cast cast, string text, string? language)
    {
        // Names such as Rose and Mark are words too. Somebody who never uses capitals means the name all the same.
        var usesCapitals = text.Any(char.IsUpper);
        var found = new List<(int Position, Character Member)>();
        foreach (var (name, member) in cast.CallNames)
        {
            if (name.Any(c => !char.IsLetter(c)))
            {
                if (text.IndexOf(name, StringComparison.OrdinalIgnoreCase) is >= 0 and var position)
                {
                    found.Add((position, member));
                }

                continue;
            }

            found.AddRange(Word().Matches(text).Where(w => (!usesCapitals || char.IsUpper(w.Value[0])) && Means(w.Value, name, language)).Select(w => (w.Index, member)));
        }

        return [.. found.OrderBy(f => f.Position).Select(f => f.Member).Distinct()];
    }

    private static bool Means(string word, string name, string? language)
    {
        if (word.Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (language != "en" && name.TrimEnd('a', 'e', 'i', 'o', 'u', 'ā', 'ē', 'ī', 'ū', 's', 'š') is { Length: >= 3 } stem
            && word.StartsWith(stem, StringComparison.OrdinalIgnoreCase) && word.Length - stem.Length <= LongestEnding)
        {
            return true;
        }

        return name.Length >= ShortestMisheardName && char.ToUpperInvariant(word[0]) == char.ToUpperInvariant(name[0]) && DiffersByOneLetter(word.ToUpperInvariant(), name.ToUpperInvariant());
    }

    /// <summary>One letter changed, added or left out.</summary>
    private static bool DiffersByOneLetter(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1)
        {
            return false;
        }

        var same = a.Zip(b).TakeWhile(p => p.First == p.Second).Count();
        return a[Math.Min(a.Length, same + (a.Length >= b.Length ? 1 : 0))..] == b[Math.Min(b.Length, same + (b.Length >= a.Length ? 1 : 0))..];
    }

    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex Word();
}
