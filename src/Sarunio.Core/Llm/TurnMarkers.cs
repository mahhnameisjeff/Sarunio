using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Sarunio.Core.Llm;

/// <summary>
/// Marks such as "&lt;|im_end|&gt;" or "[INST]" tell a model who speaks and where a turn ends. The engine takes away those that
/// a model knows as one word. Others arrive letter by letter, for example from a merge of models with different formats, and
/// would be shown and read aloud. After such a mark the model usually goes on with the user's lines, so the answer ends there.
/// </summary>
public static partial class TurnMarkers
{
    /// <summary>Passes on the answer without marks and thoughts. At the end of the turn it stops reading, so the model stops writing.</summary>
    public static async IAsyncEnumerable<string> LeaveOutAsync(IAsyncEnumerable<string> pieces, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var reader = new Reader();
        await foreach (var piece in pieces.WithCancellation(ct).ConfigureAwait(false))
        {
            var (text, isOver) = reader.Add(piece);
            if (text.Length > 0)
            {
                yield return text;
            }

            if (isOver)
            {
                yield break;
            }
        }

        if (reader.Finish() is { Length: > 0 } rest)
        {
            yield return rest;
        }
    }

    /// <summary>The same for a whole answer, such as one that was saved before.</summary>
    public static string Clean(string answer)
    {
        if (!MayHaveMarks(answer))
        {
            return answer;
        }

        var reader = new Reader();
        var (text, isOver) = reader.Add(answer);
        return isOver ? text : text + reader.Finish();
    }

    /// <summary>
    /// Takes the marks out of a text and leaves everything else. In what a user says or a character card holds, the engine would
    /// read them as the end of the turn. JSON stays valid, because no mark has a quotation mark in it.
    /// </summary>
    public static string Remove(string text) => MayHaveMarks(text) ? Mark().Replace(text, "") : text;

    private static bool MayHaveMarks(string text) => text.AsSpan().ContainsAny('<', '[', '#') || BareRole().IsMatch(text);

    /// <summary>Reads one answer as it is being written.</summary>
    private sealed class Reader
    {
        private readonly StringBuilder _pending = new();
        private bool _hasBegun;
        private bool _atLineStart = true;

        /// <returns>What can be passed on now, and whether the answer is over after it.</returns>
        public (string Text, bool IsOver) Add(string piece)
        {
            _pending.Append(piece);
            return Take(isLast: false);
        }

        public string Finish() => Take(isLast: true).Text;

        private (string Text, bool IsOver) Take(bool isLast)
        {
            var text = ThoughtEnd().Replace(Thought().Replace(_pending.ToString(), ""), "");
            var held = "";
            if (ThoughtStart().Match(text) is { Success: true } thought)
            {
                // Not closed yet. One that never is was cut off, and there is no answer after it.
                (text, held) = (text[..thought.Index], isLast ? "" : text[thought.Index..]);
            }

            if (!_hasBegun && !TrySkipOpening(ref text, isLast, out var isOthers))
            {
                Keep(isOthers || isLast ? "" : text + held);
                return ("", isOthers);
            }

            // A heading counts only where a line begins, which may have been in an earlier piece.
            var end = Mark().Match(text);
            var heading = Heading().Matches(text).FirstOrDefault(h => h.Index > 0 || _atLineStart);
            if (end.Success || heading is not null)
            {
                Keep("");
                var at = Math.Min(end.Success ? end.Index : int.MaxValue, heading?.Index ?? int.MaxValue);
                DebugLog.Write("Chat model", "It wrote the end of its turn as text, so the answer stops there", text[at..]);
                return (text[..at].TrimEnd(), true);
            }

            if (held.Length == 0 && PartOfMark().Match(text) is { Success: true } part && (part.Value[0] != '#' || part.Index > 0 || _atLineStart))
            {
                // Cut off in the middle of a mark, at the longest answer. Anything else was only a sign such as "<3".
                held = isLast ? "" : part.Value;
                text = isLast && !part.Value.StartsWith("<|", StringComparison.Ordinal) ? text : text[..part.Index];
            }

            Keep(held);
            if (text.Length > 0)
            {
                (_hasBegun, _atLineStart) = (true, text[^1] == '\n');
            }

            return (text, false);
        }

        private void Keep(string text) => _pending.Clear().Append(text);

        /// <summary>Some models first write whose turn it is, for example "&lt;|im_start|&gt;assistant".</summary>
        /// <param name="isOthers">It is not the character's turn, so there is no answer.</param>
        /// <returns>False while there is nothing yet that belongs to the answer.</returns>
        private static bool TrySkipOpening(ref string text, bool isLast, out bool isOthers)
        {
            isOthers = false;
            while (true)
            {
                var opening = Opening().Match(text);
                if (!opening.Success)
                {
                    break;
                }

                if (OthersTurn().IsMatch(opening.Value))
                {
                    isOthers = true;
                    return false;
                }

                // The name of who speaks may still be coming.
                var rest = text[opening.Length..];
                if (!isLast && opening.Groups["role"].Value.Length == 0 && PartOfRole().IsMatch(rest))
                {
                    return false;
                }

                text = rest;
            }

            text = text.TrimStart();
            return text.Length > 0 && (isLast || !PartOfOpening().IsMatch(text));
        }
    }

    /// <summary>Those between "&lt;|" and "|&gt;", also when a model gets the second half wrong, and the older ones without a bar.</summary>
    private const string Marks = @"<[|｜][\w▁ ./\-]{1,40}[|｜]?>|<[\w▁/]{1,20}[|｜]>|</?(?:im_start|im_end|start_of_turn|end_of_turn|s|bos|eos|pad|unk)>|\[/?INST\]|<</?SYS>>";

    private const string Headings = @"^\#{2,3} ?(?:Instruction|Response|Input):";

    [GeneratedRegex(Marks)]
    private static partial Regex Mark();

    [GeneratedRegex(Headings, RegexOptions.Multiline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"\A\s*(?:(?:" + Marks + "|" + Headings + @")(?:\s*(?<role>assistant|model|user|system)\b)?|(?<role>assistant|model)[ \t]*\n)", RegexOptions.Multiline)]
    private static partial Regex Opening();

    [GeneratedRegex(@"user|system|\[INST|SYS|Instruction|Input", RegexOptions.IgnoreCase)]
    private static partial Regex OthersTurn();

    [GeneratedRegex(@"\A\s*(?:assistant|model)[ \t]*\n")]
    private static partial Regex BareRole();

    /// <summary>The beginning of a role, with nothing after it yet.</summary>
    [GeneratedRegex(@"\A\s*(?:a(?:s(?:s(?:i(?:s(?:t(?:a(?:nt?)?)?)?)?)?)?)?|m(?:o(?:d(?:el?)?)?)?|u(?:s(?:er?)?)?|s(?:y(?:s(?:t(?:em?)?)?)?)?)?\z")]
    private static partial Regex PartOfRole();

    /// <summary>What may still become a mark or a role that stands alone on the first line.</summary>
    [GeneratedRegex(@"\A\s*(?:(?:a(?:s(?:s(?:i(?:s(?:t(?:a(?:nt?)?)?)?)?)?)?)?|m(?:o(?:d(?:el?)?)?)?)[ \t]*|" + PartOfMarks + @")\z", RegexOptions.Multiline)]
    private static partial Regex PartOfOpening();

    /// <summary>The end of a text that may still become a mark or a thought.</summary>
    private const string PartOfMarks = @"(?:<(?:[|｜][\w▁ ./\-]{0,40}[|｜]?|/?[\w▁]{0,20}[|｜]?|</?S?Y?S?>?)?|\[/?I?N?S?T?|^\#{1,3} ?[A-Za-z]{0,11})";

    [GeneratedRegex(PartOfMarks + @"\z", RegexOptions.Multiline)]
    private static partial Regex PartOfMark();

    [GeneratedRegex(@"<(think|thinking|thought|reasoning)>.*?</\1>\s*|<\|channel>.*?<channel\|>\s*", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Thought();

    [GeneratedRegex(@"<(?:think|thinking|thought|reasoning)>|<\|channel>", RegexOptions.IgnoreCase)]
    private static partial Regex ThoughtStart();

    /// <summary>Left over when the beginning was in the prompt.</summary>
    [GeneratedRegex(@"</(?:think|thinking|thought|reasoning)>\s*|<channel\|>\s*", RegexOptions.IgnoreCase)]
    private static partial Regex ThoughtEnd();
}
