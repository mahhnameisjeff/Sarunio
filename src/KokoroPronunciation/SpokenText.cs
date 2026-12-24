// Copyright (c) 2026 Lyrcaxis and mahhnameisjeff
// SPDX-License-Identifier: GPL-3.0-only AND MIT
//
// Follows PreprocessText in Tokenizer.cs of KokoroSharp 0.8.5 (MIT, see NOTICE.txt), changed for single lines.

using System.Text;
using System.Text.RegularExpressions;

namespace KokoroPronunciation;

/// <summary>Writes a line the way it is said: "$5" as "5 dollar", "2.5" as "2 point 5", "Dr." as "Doctor".</summary>
internal static partial class SpokenText
{
    private const string PauseMarks = ";:,.!?…¿";

    /// <summary>Longer ones first, because the shorter ones are inside them.</summary>
    private static readonly (string Mark, string Name)[] Headings =
    [
        ("###### ", "Subnote: "), ("##### ", "Minor note: "), ("#### ", "Note: "), ("### ", "Minor Header: "), ("## ", "Subheader: "), ("# ", "Header: "),
    ];

    private static readonly (string Sign, string Name)[] Currencies =
    [
        ("$", "dollar"), ("€", "euro"), ("£", "pound"), ("¥", "yen"), ("₹", "rupee"), ("₽", "ruble"), ("₩", "won"), ("₺", "lira"), ("₫", "dong"),
    ];

    /// <summary>Words that espeak-ng takes for English, and "vas-y", where it says the name of the letter.</summary>
    public static string RespellFrench(string text) => LetterY().Replace(Assieds().Replace(text, "$1ssié"), "zi");

    [GeneratedRegex(@"\b([Aa])ssieds?\b")]
    private static partial Regex Assieds();

    [GeneratedRegex(@"(?<=\p{L})s-y\b")]
    private static partial Regex LetterY();

    /// <param name="keepsHyphens">English compounds such as "well-known" are said as one word, and "a-t-il" in French.</param>
    public static string Prepare(string text, bool keepsHyphens)
    {
        // MisakiSharp stops at emoji.
        text = string.Concat(text.EnumerateRunes().Where(r => r.IsBmp || Rune.IsLetter(r)));
        text = Apostrophe().Replace(text, "'");
        text = Link().Replace(text, "$1");
        text = PictureLink().Replace(text, "$1$2");
        text = MoneyAfterSign().Replace(text, "$2 $1 $3");
        text = MoneyBeforeSign().Replace(text, "$1 $3 $2");

        // More than once, for "1.2.3" and "www.a.b.com".
        for (var i = 0; i < 5; i++)
        {
            text = Decimal().Replace(text, m => $"{m.Groups[1]} point {string.Join(' ', m.Groups[2].Value.AsEnumerable())}");
            text = WebAddress().Replace(text, m => m.Value.Replace(".", " dot "));
        }

        text = Code().Replace(text, m => m.Groups[1].Value.Replace(".", " dot "));
        text = text.Replace("C#", "C SHARP").Replace(".NET", "dot net").Replace("->", " to ");
        text = About().Replace(text, "about ");
        text = Thousands().Replace(text, "");
        text = Bytes().Replace(text, m => m.Groups[1].Value + m.Groups[2].Value switch
        {
            "KB" => " kilobyte",
            "MB" => " megabyte",
            "GB" => " gigabyte",
            _ => " terabyte",
        });
        text = text.Replace("/", " slash ");
        foreach (var (mark, name) in Headings)
        {
            if (text.StartsWith(mark, StringComparison.Ordinal))
            {
                text = name + text[mark.Length..];
                break;
            }
        }

        text = text.Replace(".com", "dot com").Replace("**", "*").Replace('‘', '"').Replace('’', '"').Replace('।', '.').Replace('॥', '.');
        foreach (var (sign, name) in Currencies)
        {
            text = text.Replace(sign, $" {name} ");
        }

        text = Doctor().Replace(text, "Doctor");
        text = Mister().Replace(text, "Mister");
        text = Miss().Replace(text, "Miss");
        text = Spaces().Replace(text, " ");
        text = Time().Replace(text, "$1 $2");
        text = Brackets().Replace(text, ",");
        text = Silent().Replace(text, " ");
        if (!keepsHyphens)
        {
            text = text.Replace('-', ' ');
        }

        foreach (var mark in PauseMarks)
        {
            text = Regex.Replace(text, $" +{Regex.Escape(mark.ToString())}", mark.ToString()).Replace(mark.ToString(), mark + " ");
        }

        return Spaces().Replace(text, " ").Trim();
    }

    /// <summary>The curly one inside a word: "it’s". At the end of a word it may as well close a quote.</summary>
    [GeneratedRegex(@"(?<=\p{L})’(?=\p{L})")]
    private static partial Regex Apostrophe();

    /// <summary>[text](address)</summary>
    [GeneratedRegex(@"\[(.*?)\]\(.*?\)")]
    private static partial Regex Link();

    /// <summary>[![text](picture)](address)</summary>
    [GeneratedRegex(@"\[.*?\[(.*?)\].*?\]\(.*?\)|\[(.*?)\]\(.*?\)")]
    private static partial Regex PictureLink();

    [GeneratedRegex(@"([$€£¥₹₽₩₺₫]) ?(\d+)(?:[\.,](\d+))?")]
    private static partial Regex MoneyAfterSign();

    [GeneratedRegex(@"(\d+)(?:[\.,](\d+))? ?([$€£¥₹₽₩₺₫])")]
    private static partial Regex MoneyBeforeSign();

    [GeneratedRegex(@"(\d)\.(\d+)")]
    private static partial Regex Decimal();

    [GeneratedRegex(@"\b(https?://)?(www\.)?[a-zA-Z0-9]+\b|\b[a-zA-Z0-9]+\.(com|net|org|io|edu|gov|mil|info|biz|co|us|uk|ca|de|fr|jp|au|cn|ru|gr)\b")]
    private static partial Regex WebAddress();

    [GeneratedRegex(@"(?<!`)`([^`]+)`(?!`)")]
    private static partial Regex Code();

    [GeneratedRegex(@"~\s*(?=\d)")]
    private static partial Regex About();

    /// <summary>The comma in "15,000".</summary>
    [GeneratedRegex(@"(?<=\d),(?=\d\d\d\b)")]
    private static partial Regex Thousands();

    [GeneratedRegex(@"\b(\d+(?:\.\d+)?)(KB|MB|GB|TB)(?=\s)")]
    private static partial Regex Bytes();

    [GeneratedRegex(@"\bD[Rr]\.(?= [A-Z])")]
    private static partial Regex Doctor();

    [GeneratedRegex(@"\b(Mr|MR)\.(?= [A-Z])")]
    private static partial Regex Mister();

    [GeneratedRegex(@"\b(Ms|MS)\.(?= [A-Z])")]
    private static partial Regex Miss();

    [GeneratedRegex(@"(?<!\:)\b([1-9]|1[0-2]):([0-5]\d)\b(?!\:)")]
    private static partial Regex Time();

    [GeneratedRegex(@"[(){}]")]
    private static partial Regex Brackets();

    [GeneratedRegex(@"[`\[\]~]")]
    private static partial Regex Silent();

    [GeneratedRegex(@"\x20{2,}")]
    private static partial Regex Spaces();
}
