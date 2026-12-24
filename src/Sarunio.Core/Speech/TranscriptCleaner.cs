using System.Text.RegularExpressions;

namespace Sarunio.Core.Speech;

/// <summary>Removes what speech recognisers write for sounds that are not words.</summary>
public static partial class TranscriptCleaner
{
    /// <returns>The spoken words, or an empty text when there were none.</returns>
    public static string Clean(string text)
    {
        var words = Spaces().Replace(SoundLabels().Replace(text, " "), " ").Trim();
        return words.Any(char.IsLetterOrDigit) ? words : "";
    }

    /// <summary>
    /// True for "Thank you." and nothing else. That is what Whisper models write when they hear noise, silence or a piece
    /// of a word, in whatever language is set, and they are as sure of it as of real words. So it counts only when
    /// somebody clearly spoke; see <see cref="SoundReview"/>.
    /// </summary>
    public static bool IsOnlyThanks(string text) => OnlyThanks().IsMatch(text);

    [GeneratedRegex(@"^\W*(?:(?:thank you|thanks|paldies|danke|vielen dank|merci|gracias|muchas gracias|grazie|obrigad[oa]|bedankt|dank je|dank u|tack|takk|tak|kiitos|aitäh|ačiū|dziękuję|děkuji|ďakujem|köszönöm|спасибо|дякую)"
        + @"(?: very much| so much)?(?: for (?:watching|listening))?\W*)+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OnlyThanks();

    /// <summary>Labels such as (bubble popping), [BLANK_AUDIO], *sighs* and ♪ la la ♪.</summary>
    [GeneratedRegex(@"\([^()]*\)|\[[^\[\]]*\]|\*[^*]*\*|♪[^♪]*♪|[♪♫]")]
    private static partial Regex SoundLabels();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
