// Copyright (c) 2026 mahhnameisjeff
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.RegularExpressions;
using MisakiSharp;

namespace KokoroPronunciation;

/// <summary>Turns text into sounds with MisakiSharp. The dictionary of a language is loaded with its first line.</summary>
internal sealed partial class Phonemizer
{
    private readonly Lazy<EnglishG2P> _american = new(() => CreateEnglish(british: false));
    private readonly Lazy<EnglishG2P> _british = new(() => CreateEnglish(british: true));
    private readonly Dictionary<string, EspeakG2P> _others = [];

    /// <param name="language">A language tag such as "en-US".</param>
    /// <param name="text">One line of text.</param>
    public string Phonemize(string language, string text)
    {
        var spoken = SpokenText.Prepare(text, keepsHyphens: language is "en-US" or "en-GB" or "fr-FR");
        if (spoken.Length == 0)
        {
            return "";
        }

        var sounds = language switch
        {
            "en-US" => _american.Value.Phonemize(spoken).Phonemes,
            "en-GB" => _british.Value.Phonemize(spoken).Phonemes,
            "ja-JP" => JapaneseG2P.Phonemize(spoken),
            "zh-CN" => PhonemizeChinese(spoken),
            "es-ES" => PhonemizeOther("es", spoken),
            "fr-FR" => PhonemizeOther("fr", SpokenText.RespellFrench(spoken)),
            "hi-IN" => PhonemizeOther("hi", spoken),
            "it-IT" => PhonemizeOther("it", spoken),
            "pt-BR" => PhonemizeOther("pt-br", spoken),
            _ => throw new ArgumentException($"There is no language '{language}'.", nameof(language)),
        };
        return sounds.ReplaceLineEndings(" ");
    }

    private static EnglishG2P CreateEnglish(bool british)
    {
        var english = new EnglishG2P(EnglishG2P.DefaultTagger, british);
        english.AddWords([("kokoro", "kOkˈOɹO")]);
        return english;
    }

    private string PhonemizeOther(string language, string text)
    {
        if (!_others.TryGetValue(language, out var other))
        {
            _others[language] = other = new EspeakG2P(EspeakReplay.Provider(language));
        }

        return Elisions.Phonemize(language, text, other.Phonemize);
    }

    /// <summary>
    /// The voices belong to Kokoro 1.0, which learned Chinese in the same alphabet as the other languages. What MisakiSharp calls
    /// the new way is for Kokoro 1.1, and only noise to them. The old one leaves English words as they are.
    /// </summary>
    private string PhonemizeChinese(string text) =>
        BeforeMark().Replace(string.Concat(Latin().Split(text).Select((part, i) => i % 2 == 1 ? $" {_american.Value.Phonemize(part).Phonemes} " : part.Length > 0 ? ChineseG2P.PhonemizeLegacy(part) : "")), "").Trim();

    [GeneratedRegex(@"([A-Za-z][A-Za-z' ]*)")]
    private static partial Regex Latin();

    [GeneratedRegex(@" +(?=[,.!?;:])")]
    private static partial Regex BeforeMark();
}
