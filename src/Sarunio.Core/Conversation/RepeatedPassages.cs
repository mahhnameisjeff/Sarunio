using System.Text.RegularExpressions;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Conversation;

/// <summary>
/// Keeps a conversation from getting stuck. A model that sees its own sentence several times writes it once more, whatever
/// the instructions say, so from the third time on it does not get to see it. The user still does.
/// </summary>
internal static partial class RepeatedPassages
{
    /// <summary>Anybody may say "Yes, of course." again.</summary>
    private const int FewestWords = 5;

    /// <summary>Twice may be on purpose, for example because the user did not understand.</summary>
    private const int Allowed = 2;

    /// <summary>So many earlier replies count.</summary>
    private const int Reach = 12;

    /// <summary>How much of two passages has to be the same: "wipes the glass" and "wipes a glass" are.</summary>
    private const double SameShare = 0.7;

    /// <summary>
    /// What a message leaves out only depends on the messages before it. So it stays the same in every later prompt, and
    /// the engine does not have to read the conversation again.
    /// </summary>
    /// <returns>The messages from <paramref name="first"/> on. One with nothing new in it is empty.</returns>
    public static IReadOnlyList<ChatMessage> LeaveOut(IReadOnlyList<ChatMessage> messages, int first)
    {
        var result = new List<ChatMessage>(Math.Max(0, messages.Count - first));
        var earlier = new Queue<IReadOnlyList<Passage>>();
        var start = first;
        for (var replies = 0; start > 0 && replies < Reach; start--)
        {
            replies += messages[start - 1].Role == ChatRole.Assistant ? 1 : 0;
        }

        for (var i = start; i < messages.Count; i++)
        {
            var message = messages[i];
            if (message.Role == ChatRole.Assistant)
            {
                var passages = Read(message.Text);
                var old = i < first ? [] : passages.Where(p => p.Pairs.Count > 0 && earlier.Count(e => e.Any(p.IsSameAs)) >= Allowed).ToHashSet();
                if (old.Count > 0)
                {
                    message = message with { Text = Spaces().Replace(string.Concat(passages.Where(p => !old.Contains(p)).Select(p => p.Text)), " ").Trim() };
                }

                earlier.Enqueue(passages);
                if (earlier.Count > Reach)
                {
                    earlier.Dequeue();
                }
            }

            if (i >= first)
            {
                result.Add(message);
            }
        }

        return result;
    }

    /// <summary>All of the text, in order: each narration and each sentence with what follows it.</summary>
    private static List<Passage> Read(string text) => [.. Parts().Matches(text).Select(m => new Passage(m.Value))];

    /// <summary>One sentence or narration. Two with the same words are still two, so they are compared by reference.</summary>
    private sealed class Passage
    {
        public Passage(string text)
        {
            Text = text;
            var words = Word().Matches(text).Select(m => m.Value.ToUpperInvariant()).ToList();
            Pairs = words.Count < FewestWords ? [] : [.. words.Zip(words.Skip(1))];
        }

        public string Text { get; }

        /// <summary>Neighbouring words; none when the passage is too short to count.</summary>
        public HashSet<(string, string)> Pairs { get; }

        public bool IsSameAs(Passage other) => other.Pairs.Count > 0 && 2.0 * Pairs.Count(other.Pairs.Contains) / (Pairs.Count + other.Pairs.Count) >= SameShare;
    }

    [GeneratedRegex(@"\*[^*\n]+\*\s*|[^.!?…*\n]*[.!?…]+[""”’)\]]*\s*|[^.!?…*\n]+\s*|[*\n]\s*")]
    private static partial Regex Parts();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex Spaces();
}
