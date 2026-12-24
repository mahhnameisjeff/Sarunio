namespace Sarunio.Core.Characters;

/// <summary>
/// What a character knows, as the user writes it: one fact per line. A fact that waits for a word starts with it in square
/// brackets, "[harbor, ship] The harbor freezes in winter."
/// </summary>
public static class LoreLines
{
    public static string Show(IEnumerable<LoreEntry> lore) => string.Join('\n', lore.Select(Show));

    /// <summary>A line that was not changed stays the entry it was, and one whose words in brackets were not changed keeps them exactly.</summary>
    public static IReadOnlyList<LoreEntry> Parse(string lines, IReadOnlyList<LoreEntry> before)
    {
        var left = before.ToList();
        var written = lines.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

        // Lines that stayed first, so a changed one cannot take the entry of another with the same words.
        var facts = new LoreEntry?[written.Count];
        for (var i = 0; i < facts.Length; i++)
        {
            facts[i] = left.Find(l => Show(l) == written[i]);
            if (facts[i] is { } known)
            {
                left.Remove(known);
            }
        }

        return [.. written.Select((line, i) => facts[i] ?? Read(line, left))];
    }

    private static LoreEntry Read(string line, List<LoreEntry> left)
    {
        // Words from a card may hold commas or brackets themselves, which could not be told apart here.
        if (left.Find(l => l.Keys.Count > 0 && line.StartsWith(ShowKeys(l), StringComparison.Ordinal) && line.Length > ShowKeys(l).Length) is { } known)
        {
            left.Remove(known);
            return known with { Text = line[ShowKeys(known).Length..].Trim() };
        }

        var end = line.StartsWith('[') ? line.IndexOf(']', StringComparison.Ordinal) : -1;
        var text = end > 0 ? line[(end + 1)..].Trim() : "";
        string[] keys = text.Length > 0 ? line[1..end].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
        return keys.Length > 0 ? new LoreEntry { Keys = keys, Text = text } : new LoreEntry { Text = line };
    }

    private static string Show(LoreEntry entry) => (ShowKeys(entry) + entry.Text.ReplaceLineEndings(" ")).Trim();

    private static string ShowKeys(LoreEntry entry) => entry.Keys.Count == 0 ? "" : $"[{string.Join(", ", entry.Keys).ReplaceLineEndings(" ")}] ";
}
