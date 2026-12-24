using System.Text.RegularExpressions;

namespace Sarunio.Core.Conversation;

/// <param name="IsNarration">What happens, as opposed to what is said.</param>
public sealed record NarrationPart(string Text, bool IsNarration);

/// <summary>Tells what a character says from what it does: "*She looks up.* You are late."</summary>
public static partial class Narration
{
    /// <returns>The text in order and without the stars. Also works while it is still being written.</returns>
    public static IReadOnlyList<NarrationPart> Split(string text)
    {
        var parts = new List<NarrationPart>();
        var from = 0;
        void Add(string part, bool isNarration)
        {
            if (part.Length > 0)
            {
                parts.Add(new NarrationPart(part, isNarration));
            }
        }

        foreach (Match match in Stars().Matches(text))
        {
            Add(text[from..match.Index], false);

            // Two stars or more only stress a word.
            Add(match.Groups["inner"].Value, match.Groups["open"].Length == 1);
            from = match.Index + match.Length;
        }

        Add(text[from..], false);
        return parts;
    }

    /// <summary>For showing: what happens gets a block of its own, unless it stands in the middle of a sentence.</summary>
    /// <returns>Blocks from top to bottom. One that is narration has only that one part.</returns>
    public static IReadOnlyList<IReadOnlyList<NarrationPart>> SplitBlocks(string text)
    {
        var blocks = new List<List<NarrationPart>>();
        var block = new List<NarrationPart>();
        void Finish()
        {
            // Spaces at the edges would shift the lines.
            if (block.Count > 0)
            {
                block[0] = block[0] with { Text = block[0].Text.TrimStart() };
                block[^1] = block[^1] with { Text = block[^1].Text.TrimEnd() };
                block.RemoveAll(p => p.Text.Length == 0);
            }

            if (block.Count > 0)
            {
                blocks.Add(block);
            }

            block = [];
        }

        var parts = Split(text);
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i].IsNarration && StandsAlone(string.Concat(block.Select(p => p.Text)), parts[i].Text, i + 1 < parts.Count ? parts[i + 1].Text : ""))
            {
                Finish();
                block.Add(parts[i]);
                Finish();
            }
            else
            {
                block.Add(parts[i]);
            }
        }

        Finish();
        return blocks;
    }

    /// <summary>Only what is said, as a model gets it that is not to narrate. All of the text when nothing is said.</summary>
    public static string RemoveFrom(string text)
    {
        var said = string.Join(' ', SplitBlocks(text).Where(b => b is not [{ IsNarration: true }]).Select(b => string.Concat(b.Select(p => p.Text))));
        return said.Length > 0 ? said : text;
    }

    private static bool StandsAlone(string before, string narration, string after)
    {
        before = before.TrimEnd();
        var endsSentence = before.Length == 0 || SentenceMarks.IsEnd(before[^1]) || "\"”:：」』".Contains(before[^1]);
        var isStressedWord = !SentenceMarks.IsPhrase(narration) && after.Length > 1 && after[0] == ' ' && char.IsLower(after[1]);
        return endsSentence && !isStressedWord;
    }

    /// <summary>In "5 * 3" the star stands alone. A star at the very end is the start of something that is still to come.</summary>
    [GeneratedRegex(@"(?<open>\*+)(?:(?=[^\s*])(?<inner>[^*\n]*)(?:\*+|(?=\n)|\z)|\z)")]
    private static partial Regex Stars();
}
