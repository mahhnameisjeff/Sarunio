using System.Text.RegularExpressions;

namespace Sarunio.Core.Voice;

/// <summary>What people do with their voice between the words.</summary>
public enum VoiceSound
{
    Laugh,
    Sigh,
    Cough,
    ClearThroat,
}

/// <summary>
/// Sounds in a text for a voice that can make them, written as "[laugh]". Chat models write them in many ways, for example
/// "[chuckles softly]"; the user never sees them.
/// </summary>
public static partial class VoiceSounds
{
    /// <summary>More words than this describe something else.</summary>
    private const int MostWords = 3;

    private static readonly (VoiceSound Sound, string Mark)[] Marks =
    [
        (VoiceSound.Laugh, "[laugh]"), (VoiceSound.Sigh, "[sigh]"), (VoiceSound.Cough, "[cough]"),
        (VoiceSound.ClearThroat, "[clear throat]"),
    ];

    /// <summary>How the sound stands in the text that a voice gets.</summary>
    public static string MarkOf(VoiceSound sound) => Marks.First(m => m.Sound == sound).Mark;

    /// <param name="words">What a chat model wrote in brackets, or a part of it up to a comma.</param>
    /// <returns>Null when that is no sound but a tone of voice, or says that somebody does not make it.</returns>
    public static VoiceSound? Find(string words)
    {
        if (words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > MostWords || Denied().IsMatch(words))
        {
            return null;
        }

        return Laugh().IsMatch(words) ? VoiceSound.Laugh
            : Sigh().IsMatch(words) ? VoiceSound.Sigh
            : ClearThroat().IsMatch(words) ? VoiceSound.ClearThroat
            : Cough().IsMatch(words) ? VoiceSound.Cough
            : null;
    }

    /// <summary>Puts what a voice understands in the place of each sound.</summary>
    /// <param name="write">Gets the sound and whether words follow it.</param>
    public static string Replace(string text, Func<VoiceSound, bool, string> write) => Marked().Replace(text, m =>
        write(Marks.First(k => k.Mark == m.Groups["mark"].Value).Sound, m.Index + m.Length < text.Length));

    [GeneratedRegex(@"\b(not|no|without|stops?|almost|nearly|barely)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Denied();

    [GeneratedRegex(@"\b(laugh(s|ing|ter)?|chuckl(e|es|ing)|giggl(e|es|ing)|snicker(s|ing)?|cackl(e|es|ing))\b", RegexOptions.IgnoreCase)]
    private static partial Regex Laugh();

    [GeneratedRegex(@"\bsigh(s|ing)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Sigh();

    [GeneratedRegex(@"\bcough(s|ing)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Cough();

    [GeneratedRegex(@"\bclear(s|ing)? (\w+ )?throat\b", RegexOptions.IgnoreCase)]
    private static partial Regex ClearThroat();

    [GeneratedRegex(@"(?<mark>\[(laugh|sigh|cough|clear throat)\])\s*")]
    private static partial Regex Marked();
}
