using System.Text;
using System.Text.RegularExpressions;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Characters;

/// <summary>
/// What a character still knows about the user in the next conversation: a short list of facts. They are stored with
/// {{char}} and {{user}} instead of names, so they stay right when one of them gets another name.
/// </summary>
public static class LastingMemory
{
    private const string Schema = """
        {
          "type": "object",
          "properties": {
            "facts": { "type": "array", "items": { "type": "string", "maxLength": 200 }, "maxItems": 8 },
            "feeling": { "type": "string", "maxLength": 200 },
            "change": { "type": "string", "enum": ["warmer", "same", "colder"] }
          },
          "required": ["facts", "feeling", "change"], "additionalProperties": false
        }
        """;

    private const string Instructions = """
        {{char}} and {{user}} will meet again, maybe weeks from now. Read their conversation and write as JSON what {{char}} should still know about {{user}} then, and the known facts do not say yet:
        - what {{user}} told about themselves: name, family, friends, pets, home, work, health, likes and dislikes, plans, important dates
        - what the two promised each other, agreed on, gave or owe each other
        Each fact is one short sentence that makes sense on its own, with names instead of "he" or "she". Copy names and numbers exactly. Do not write "today", "tomorrow" or "now".
        Only what {{user}} said or clearly agreed to counts. What {{char}} claims, asks or guesses is no fact about {{user}}.
        Small talk, questions, jokes, the weather and what just happens are not facts. Many conversations hold none. An empty list is a good answer.
        Also write how {{char}} feels about {{user}} after this conversation, building on how {{char}} felt before:
        - feeling: one short sentence about {{char}}'s feelings toward {{user}} and why, for example trust, gratitude, anger, a grudge or affection.
        - change: "warmer" when {{user}} was clearly kind, helpful or honest with {{char}}, "colder" when {{user}} was clearly rude, cruel or broke a promise, else "same". Most conversations change little: "same" is a good answer.
        """;

    /// <summary>The most characters of something the user wants a character never to forget. It takes room in every prompt.</summary>
    public const int LongestPinned = 300;

    /// <summary>What the character knows and feels about the user after learning from a conversation.</summary>
    public sealed record Learned(IReadOnlyList<string> Facts, Relationship Relationship);

    /// <param name="known">What the character remembers already, oldest first.</param>
    /// <param name="felt">How the character felt about the user before the conversation.</param>
    /// <param name="noted">Facts from the notes about the part of the conversation before the messages.</param>
    /// <param name="maxTokens">Longest memory. One token is about three quarters of a word.</param>
    /// <param name="pinned">What the user wants the character never to forget. It is known too, but not part of what is returned.</param>
    /// <returns>The new memory; the same facts as before when there was nothing worth remembering.</returns>
    /// <exception cref="EngineException">The model failed.</exception>
    public static async Task<Learned> LearnAsync(ILlmEngine engine, SamplerSettings sampler, string characterName, string userName,
        IReadOnlyList<string> known, Relationship felt, IReadOnlyList<string> noted, IReadOnlyList<ChatMessage> messages, int maxTokens, CancellationToken ct, IReadOnlyList<string>? pinned = null)
    {
        sampler = Summarizer.ForNotes(sampler);
        var facts = known.Select(f => Show(f, characterName, userName)).ToList();
        IReadOnlyList<string> knownToo = [.. (pinned ?? []).Select(f => Show(f, characterName, userName)), .. facts];
        var before = felt.Describe(characterName, userName);
        var request = new StringBuilder("Known facts:\n").Append(knownToo.Count == 0 ? "(none)" : string.Join('\n', knownToo))
            .Append("\n\nHow ").Append(characterName).Append(" felt about ").Append(userName).Append(" before: ")
            .Append(before.Length == 0 ? "They had not met yet." : before).Append("\n\nConversation:\n");
        foreach (var fact in noted)
        {
            request.Append("(Before this: ").Append(fact).Append(")\n");
        }

        foreach (var message in messages)
        {
            request.Append(Conversation.Happening.ToLine(message.Role == ChatRole.User ? userName : message.By?.Name ?? characterName, message)).Append('\n');
        }

        var draft = await Summarizer.AskAsync(engine, sampler, Show(Instructions, characterName, userName), request.ToString(), Schema, ct).ConfigureAwait(false);
        var relationship = felt.Move(draft?.Change);
        if (Summarizer.Clean([draft?.Feeling ?? ""]) is [var feeling])
        {
            relationship = Relationship.Of(relationship.Level, ToStored(feeling, characterName, userName));
        }

        var isKnown = knownToo.Select(Simplify).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = Summarizer.Clean(draft?.Facts ?? []).Where(f => isKnown.Add(Simplify(f))).ToList();
        if (added.Count == 0)
        {
            return new Learned(known, relationship);
        }

        IReadOnlyList<string> all = [.. facts, .. added];
        if (all.Count > 1 && await IsTooLongAsync().ConfigureAwait(false))
        {
            all = await Summarizer.MergeAsync(engine, sampler, characterName, userName, all, ct).ConfigureAwait(false);

            // Whatever the model did, the memory must not grow without end.
            while (all.Count > 1 && await IsTooLongAsync().ConfigureAwait(false))
            {
                all = [.. all.Skip(1)];
            }
        }

        return new Learned([.. all.Select(f => ToStored(f, characterName, userName))], relationship);

        async Task<bool> IsTooLongAsync() => await engine.CountTokensAsync(string.Join('\n', all.Select(f => "- " + f)), ct).ConfigureAwait(false) > maxTokens;
    }

    /// <summary>
    /// Who said what, as something to remember: as it was said, because the words of the user count and any language
    /// has to work. Only what was spoken, unless something only happened, on one line, and cut at a word when it is long.
    /// </summary>
    public static string Quote(string name, string text)
    {
        var happened = Conversation.Happening.Find(text);
        var start = happened is null ? $"{name} said: \"" : $"What happened with {name}: \"";
        var words = happened ?? Conversation.Narration.RemoveFrom(text).ReplaceLineEndings(" ").Trim();
        words = (words.Length > 0 ? words : text.ReplaceLineEndings(" ").Trim()).Replace('"', '\'');
        var room = LongestPinned - start.Length - "…\"".Length;
        if (words.Length > room)
        {
            var end = words.LastIndexOf(' ', room);
            words = words[..(end > room / 2 ? end : room)].TrimEnd(',', ' ') + "…";
        }

        return $"{start}{words}\"";
    }

    /// <summary>The fact with names, as people and the model read it.</summary>
    public static string Show(string fact, string characterName, string userName) => fact
        .Replace("{{char}}", characterName, StringComparison.OrdinalIgnoreCase)
        .Replace("{{user}}", userName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The opposite of <see cref="Show"/>, for a fact that a person or the model wrote.</summary>
    public static string ToStored(string fact, string characterName, string userName)
    {
        static string Hide(string text, string name, string placeholder) => string.IsNullOrWhiteSpace(name)
            ? text
            : Regex.Replace(text, $@"(?<![\p{{L}}\p{{Nd}}]){Regex.Escape(name.Trim())}(?![\p{{L}}\p{{Nd}}])", placeholder);

        return Hide(Hide(fact.ReplaceLineEndings(" ").Trim(), userName, "{{user}}"), characterName, "{{char}}");
    }

    private static string Simplify(string fact) => fact.Trim().TrimEnd('.', '!');
}
