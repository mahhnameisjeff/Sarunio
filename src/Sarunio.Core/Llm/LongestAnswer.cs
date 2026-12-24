namespace Sarunio.Core.Llm;

/// <summary>
/// Where a schema limits a text, the engine stops at that length, also within a word. What it writes then would be kept
/// with half a sentence at the end, or drawn. This takes the text only as far as it is finished.
/// </summary>
internal static class LongestAnswer
{
    /// <summary>For phrases separated by commas.</summary>
    /// <param name="most">The "maxLength" of the schema.</param>
    public static string TakePhrases(string text, int most) =>
        !IsCut(text, most) || text.LastIndexOfAny([',', '.']) is not (> 0 and var end) ? text : text[..end];

    /// <summary>For sentences. One that is longer than the limit ends after a whole word.</summary>
    /// <param name="most">The "maxLength" of the schema.</param>
    public static string TakeSentences(string text, int most)
    {
        if (!IsCut(text, most))
        {
            return text;
        }

        if (text.LastIndexOfAny(SentenceMarks.All) is > 0 and var end)
        {
            return text[..(end + 1)];
        }

        return text.LastIndexOf(' ') is > 0 and var word ? text[..word].TrimEnd(',', ' ') + "…" : text;
    }

    private static bool IsCut(string text, int most) => text.Length >= most - 1;
}
