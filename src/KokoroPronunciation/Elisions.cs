// Copyright (c) 2026 mahhnameisjeff
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.RegularExpressions;

namespace KokoroPronunciation;

/// <summary>
/// Words that lost a vowel before another one: "n'attendrai", "d'olio". MisakiSharp only knows the common ones and spells the
/// letter of the others ("en attendrai"). So the word is sounded out without it, and its sound is put in front.
/// </summary>
internal static partial class Elisions
{
    private static readonly Dictionary<string, string> French = new(StringComparer.OrdinalIgnoreCase)
    {
        ["c"] = "s", ["d"] = "d", ["j"] = "ʒ", ["l"] = "l", ["m"] = "m", ["n"] = "n", ["qu"] = "k", ["s"] = "s", ["t"] = "t",
    };

    private static readonly Dictionary<string, string> Italian = new(StringComparer.OrdinalIgnoreCase)
    {
        ["c"] = "ʧ", ["d"] = "d", ["l"] = "l", ["m"] = "m", ["n"] = "n", ["s"] = "s", ["t"] = "t", ["v"] = "v",
    };

    /// <param name="language">As MisakiSharp calls it, such as "fr".</param>
    /// <param name="text">Prepared by <see cref="SpokenText"/>: one space between words.</param>
    /// <param name="phonemize">Sounds out a text of this language.</param>
    public static string Phonemize(string language, string text, Func<string, string> phonemize)
    {
        var letters = language switch { "fr" => French, "it" => Italian, _ => null };
        if (letters is null || !text.Contains('\''))
        {
            return phonemize(text);
        }

        var words = text.Split(' ');
        var sounds = new Dictionary<int, string>();
        var joined = (string[])words.Clone();
        for (var i = 0; i < words.Length; i++)
        {
            if (Elided().Match(words[i]) is { Success: true } word && letters.TryGetValue(word.Groups["letter"].Value, out var sound)
                && phonemize(word.Groups["letter"].Value + "'" + word.Groups["rest"].Value) != sound + phonemize(word.Groups["rest"].Value))
            {
                sounds[i] = sound;
                joined[i] = words[i].Remove(word.Groups["mark"].Index, 1);
                words[i] = words[i].Remove(word.Groups["letter"].Index, word.Groups["letter"].Length + 1);
            }
        }

        // A number becomes several words, and some words become one. Then nobody knows where the sound belongs.
        var spoken = phonemize(string.Join(' ', words)).Split(' ');
        return spoken.Length != words.Length ? phonemize(string.Join(' ', joined))
            : string.Join(' ', spoken.Select((word, i) => sounds.TryGetValue(i, out var sound) ? FirstSound().Replace(word, sound, 1) : word));
    }

    [GeneratedRegex(@"^[^\p{L}]*(?<letter>\p{L}{1,2})(?<mark>')(?<rest>\p{L}[\p{L}'-]*)")]
    private static partial Regex Elided();

    /// <summary>After an opening quote or bracket.</summary>
    [GeneratedRegex(@"(?<=^[""“¿¡(]*)")]
    private static partial Regex FirstSound();
}
