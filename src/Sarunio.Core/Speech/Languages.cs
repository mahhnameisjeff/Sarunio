using System.Globalization;

namespace Sarunio.Core.Speech;

/// <param name="Code">What the speech recognition takes, for example "lv".</param>
public sealed record Language(string Code, string Name)
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;
}

/// <summary>The languages Whisper models understand.</summary>
public static class Languages
{
    /// <summary>Lets the model find out. Slower, and less reliable for short sentences.</summary>
    public const string Automatic = "auto";

    private const string Codes = "af am ar as az ba be bg bn bo br bs ca cs cy da de el en es et eu fa fi fo fr gl gu ha haw he hi hr ht hu hy id is it ja jw ka kk km kn ko "
        + "la lb ln lo lt lv mg mi mk ml mn mr ms mt my ne nl nn no oc pa pl ps pt ro ru sa sd si sk sl sn so sq sr su sv sw ta te tg th tk tl tr tt uk ur uz vi yi yo yue zh";

    /// <summary>By name, with the automatic choice first.</summary>
    public static IReadOnlyList<Language> All { get; } =
        [new(Automatic, "Find out automatically"), .. Codes.Split(' ').Select(c => new Language(c, NameOf(c))).OrderBy(l => l.Name, StringComparer.Ordinal)];

    /// <summary>
    /// A guess for what the user speaks. English says little, because many use Windows in English whatever they speak, so
    /// anything else goes before it.
    /// </summary>
    /// <param name="display">The language Windows is shown in.</param>
    /// <param name="countryLanguage">What most people speak in the user's country, as a code; null when it is not known.</param>
    /// <param name="format">How Windows writes dates and numbers.</param>
    public static string Guess(CultureInfo display, string? countryLanguage, CultureInfo format) =>
        new[] { display.TwoLetterISOLanguageName, countryLanguage, format.TwoLetterISOLanguageName }
            .Select(code => code switch
            {
                // Listed under another code here.
                "nb" or "nn" => "no",
                "fil" => "tl",
                "jv" => "jw",
                _ => code,
            })
            .FirstOrDefault(code => code is not null and not "en" and not Automatic && All.Any(l => l.Code == code)) ?? "en";

    /// <summary>In English, for example "Latvian" for "lv".</summary>
    public static string NameOf(string code) => code switch
    {
        "jw" => "Javanese",
        "tl" => "Tagalog",
        "yue" => "Cantonese",
        _ => CultureInfo.GetCultureInfo(code).EnglishName.Split(" (")[0],
    };
}
