using System.Text;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Recall;

/// <summary>A few messages in a row, short enough that one vector can say what they are about.</summary>
/// <param name="FirstMessage">Position of its first message in the conversation.</param>
public sealed record Passage(int FirstMessage, int MessageCount, string Text)
{
    /// <summary>Position after its last message.</summary>
    public int End => FirstMessage + MessageCount;
}

/// <summary>Cuts conversations into passages, the same way every time, so a vector made once stays valid.</summary>
public static class Passages
{
    /// <summary>
    /// Characters in a passage at most, about 230 tokens. Longer ones mix several things, and their vector says less
    /// about each of them.
    /// </summary>
    public const int LongestPassage = 700;

    /// <summary>
    /// A passage this long ends before the user's next words, so it is usually one exchange. One exchange about a cat
    /// scores clearly higher for a question about it than three exchanges of which one is about the cat.
    /// </summary>
    public const int ShortestPassage = 150;

    /// <summary>
    /// Cuts messages into passages. Where one ends depends only on the messages up to the next one, so a conversation that
    /// goes on keeps its earlier passages.
    /// </summary>
    /// <param name="messages">The messages from <paramref name="offset"/> on.</param>
    /// <param name="offset">Position of the first of them in the conversation.</param>
    /// <param name="includeOpen">Also the last passage, which may still grow while the conversation goes on.</param>
    public static IReadOnlyList<Passage> Cut(IReadOnlyList<ChatMessage> messages, string userName, string characterName, bool includeOpen, int offset = 0)
    {
        var passages = new List<Passage>();
        var text = new StringBuilder();
        var first = 0;
        for (var i = 0; i < messages.Count; i++)
        {
            var line = LineOf(messages[i], userName, characterName);
            if (line.Length == 0)
            {
                // Still counted, so positions stay right.
                continue;
            }

            if (text.Length > 0 && (text.Length + 1 + line.Length > LongestPassage || (messages[i].Role == ChatRole.User && text.Length >= ShortestPassage)))
            {
                passages.Add(new Passage(offset + first, i - first, text.ToString()));
                (text, first) = (new StringBuilder(), i);
            }

            if (text.Length == 0)
            {
                first = i;
            }
            else
            {
                text.Append('\n');
            }

            text.Append(line.Length <= LongestPassage ? line : Shorten(line));
        }

        if (includeOpen && text.Length > 0)
        {
            // A few words at the end say little on their own, and their vector finds what they are not about.
            if (text.Length < ShortestPassage && passages.Count > 0 && passages[^1].Text.Length + 1 + text.Length <= LongestPassage)
            {
                var last = passages[^1];
                passages[^1] = new Passage(last.FirstMessage, messages.Count - (last.FirstMessage - offset), $"{last.Text}\n{text}");
            }
            else
            {
                passages.Add(new Passage(offset + first, messages.Count - first, text.ToString()));
            }
        }

        return passages;
    }

    private static string LineOf(ChatMessage message, string userName, string characterName)
    {
        var text = message.Role == ChatRole.Assistant ? ReplyMood.Remove(message.Text) : message.Text;
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? "" : $"{(message.Role == ChatRole.User ? userName : characterName)}: {text}";
    }

    /// <summary>Ends a message that is too long for one passage at a word.</summary>
    private static string Shorten(string line)
    {
        var end = line.LastIndexOf(' ', LongestPassage - 1);
        return line[..(end > LongestPassage / 2 ? end : LongestPassage)];
    }
}
