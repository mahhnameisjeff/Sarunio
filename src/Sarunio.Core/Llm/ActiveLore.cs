using System.Text.RegularExpressions;
using Sarunio.Core.Characters;

namespace Sarunio.Core.Llm;

/// <summary>
/// Remembers which lore came up in a conversation. Once mentioned it stays, also after the message that mentioned it
/// was summarised, and the start of the prompt rarely changes, so the engine can reuse what it already processed.
/// </summary>
public sealed class ActiveLore
{
    /// <summary>Shorter words, such as "with", say little about what a fact is about.</summary>
    private const int ShortestTellingWord = 5;

    private readonly (LoreEntry Entry, bool IsAlwaysKnown, Regex? Keys)[] _entries;
    private readonly int[] _lastMention;
    private int _messages;

    public ActiveLore(Character character)
    {
        _entries = [.. character.Lore.Where(l => !string.IsNullOrWhiteSpace(l.Text)).Select(l =>
            l.Keys.All(string.IsNullOrWhiteSpace) ? (l, true, CreatePattern(FindTellingWords(l.Text))) : (l, false, CreatePattern(l.Keys)))];
        _lastMention = new int[_entries.Length];
    }

    /// <summary>Looks for keys in one more message.</summary>
    public void Add(string text)
    {
        _messages++;
        for (var i = 0; i < _entries.Length; i++)
        {
            if (_entries[i].Keys?.IsMatch(text) == true)
            {
                _lastMention[i] = _messages;
            }
        }
    }

    /// <summary>
    /// Brings up lore that the conversation is about in other words than its keys, found by meaning; see
    /// <see cref="Recall.RecallIndex"/>. It then stays like lore whose key was said in the latest message.
    /// </summary>
    /// <returns>False when the character has no such lore.</returns>
    public bool Mention(string text)
    {
        var found = false;
        for (var i = 0; i < _entries.Length; i++)
        {
            if (string.Equals(_entries[i].Entry.Text.Trim(), text.Trim(), StringComparison.Ordinal))
            {
                _lastMention[i] = Math.Max(_messages, 1);
                found = true;
            }
        }

        return found;
    }

    /// <summary>What came up so far and what is always known, in the character's own order.</summary>
    /// <param name="maxLength">Most characters in total. What the conversation was about last is kept when there is more.</param>
    public IReadOnlyList<string> GetTexts(int maxLength = int.MaxValue)
    {
        var chosen = new List<int>();
        foreach (var i in Enumerable.Range(0, _entries.Length).Where(i => _lastMention[i] > 0 || _entries[i].IsAlwaysKnown).OrderByDescending(i => _lastMention[i]))
        {
            var length = _entries[i].Entry.Text.Trim().Length + 1;
            if (length <= maxLength)
            {
                maxLength -= length;
                chosen.Add(i);
            }
        }

        return [.. chosen.Order().Select(i => _entries[i].Entry.Text.Trim())];
    }

    private static List<string> FindTellingWords(string text) =>
        [.. Regex.Matches(text, @"\w+").Select(m => m.Value).Where(w => w.Length >= ShortestTellingWord).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Whole words only, so the key "ale" does not match "tale".</summary>
    private static Regex? CreatePattern(IReadOnlyList<string> keys)
    {
        var words = keys.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => Regex.Escape(k.Trim())).ToList();
        return words.Count == 0 ? null : new Regex($@"(?<!\w)(?:{string.Join('|', words)})(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
