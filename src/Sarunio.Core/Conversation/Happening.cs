using System.Text.RegularExpressions;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Conversation;

/// <summary>
/// Lets the user tell what happens instead of saying something: "Narration: I spill my drink." or "Narration: the lights
/// go out." Unlike <see cref="OutOfCharacter"/> it is part of the conversation, so the character reacts to it and
/// remembers it. It is kept as a message of the user in asterisks, the way narration is written everywhere else.
/// </summary>
public static partial class Happening
{
    /// <param name="what">What happens, without asterisks; empty when only the word was said, and the rest is still to come.</param>
    /// <returns>False when the text is something the user says.</returns>
    public static bool TryRead(string text, out string what)
    {
        if (Start().Match(text) is { Success: true } start)
        {
            what = Clean(text[start.Length..].Trim().TrimEnd(')', ']', '"', '”'));
            return true;
        }

        what = Find(text) ?? "";
        return what.Length > 0;
    }

    /// <summary>The way it is kept and shown.</summary>
    public static string Write(string what) => $"*{Clean(what)}*";

    /// <summary>What a kept message tells, without asterisks; null when somebody says something in it.</summary>
    public static string? Find(string text) => Whole().Match(text) is { Success: true } match ? Clean(match.Groups["what"].Value) : null;

    /// <summary>What the user tells in a message; null when the user says something in it, or it is not the user's.</summary>
    public static string? Find(ChatMessage message) => message.Role == ChatRole.User ? Find(message.Text) : null;

    /// <summary>Whether a character's message came after something that happened. Then it may do something too, also when it does not narrate.</summary>
    public static bool IsReaction(IReadOnlyList<ChatMessage> messages, int index)
    {
        while (index > 0 && messages[index].Role == ChatRole.Assistant)
        {
            index--;
        }

        return Find(messages[index]) is not null;
    }

    /// <summary>A message as a line of a script, for questions about the conversation.</summary>
    /// <param name="speaker">Whose message it is.</param>
    public static string ToLine(string speaker, ChatMessage message) =>
        Find(message) is { } what ? PromptBuilder.Happens(what, speaker) : $"{speaker}: {message.Text}";

    /// <summary>One line without asterisks, which would end the narration early.</summary>
    private static string Clean(string text) =>
        string.Join(' ', text.Replace("*", "", StringComparison.Ordinal).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// At the start only. The other words also begin ordinary sentences ("Action films are fun"), so they need a mark
    /// after them, which speech recognition writes when somebody pauses there.
    /// </summary>
    [GeneratedRegex(@"\A[\s(\[*""“]*(?:narration\b|(?:narrator|action|something\s+happens)\b(?=\s*[.,:;!*…–—-]))[\s.,:;!*""”…–—-]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Start();

    /// <summary>All of it in single asterisks. With words beside them, the user says something too.</summary>
    [GeneratedRegex(@"\A\s*\*(?<what>[^*]*[^*\s][^*]*)\*\s*\z")]
    private static partial Regex Whole();
}
