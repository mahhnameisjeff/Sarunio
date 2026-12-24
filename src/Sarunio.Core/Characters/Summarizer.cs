using System.Text;
using System.Text.Json;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Characters;

/// <summary>
/// What is left of the older part of a conversation. Facts are only added to: a summary of a summary loses names and
/// numbers within a few rounds. Events are for the mood and the thread, and the oldest are dropped first.
/// </summary>
public sealed record ConversationNotes
{
    /// <summary>Oldest first. When two contradict each other, the later one counts.</summary>
    public IReadOnlyList<string> Facts { get; init; } = [];

    public IReadOnlyList<string> Events { get; init; } = [];

    /// <summary>Where they were at the end of the noted part, in one sentence; empty when that is not known. See <see cref="FindPlace"/>.</summary>
    public string Place { get; init; } = "";

    /// <summary>The scenario when <see cref="Place"/> was noted.</summary>
    public string PlaceSince { get; init; } = "";

    /// <summary>
    /// Where they are now, as far as it is noted. Without it, models go on in the scenario, however long ago they left it.
    /// </summary>
    /// <returns>Empty when it is not known, or when the user has changed the scenario since: then that is where they are.</returns>
    public string FindPlace(string scenario) => PlaceSince == scenario ? Place : "";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Facts.Count == 0 && Events.Count == 0;

    /// <summary>Leaves out the oldest events, and then the oldest facts, until the text is short enough.</summary>
    public ConversationNotes Shorten(int maxLength)
    {
        var notes = this;
        while (!notes.IsEmpty && notes.ToString().Length > maxLength)
        {
            notes = notes.Events.Count > 0 ? notes with { Events = [.. notes.Events.Skip(1)] } : notes with { Facts = [.. notes.Facts.Skip(1)] };
        }

        return notes;
    }

    /// <summary>As the chat model gets it.</summary>
    public override string ToString()
    {
        var parts = new List<string>();
        if (Events.Count > 0)
        {
            parts.Add(string.Join(' ', Events));
        }

        if (Facts.Count > 0)
        {
            parts.Add("Remember, later points replace earlier ones:\n" + string.Join('\n', Facts.Select(f => "- " + f)));
        }

        return string.Join('\n', parts);
    }
}

/// <summary>Condenses the older part of a conversation, so the character still knows it when the words no longer fit.</summary>
public static class Summarizer
{
    private const int MaxAnswerTokens = 500;

    /// <summary>In characters, as in the schemas below.</summary>
    private const int MaxFactLength = 200;

    private const int MaxEventsLength = 400;

    /// <summary>Of the scenario, which only has to say where it began.</summary>
    private const int MaxScenarioLength = 500;

    /// <summary>Facts may take this share of the notes before they are merged.</summary>
    private const double FactShare = 0.7;

    private const string NotesSchema = """
        {
          "type": "object",
          "properties": {
            "events": { "type": "string", "maxLength": 400 },
            "facts": { "type": "array", "items": { "type": "string", "maxLength": 200 }, "maxItems": 4 },
            "place": { "type": "string", "maxLength": 200 }
          },
          "required": ["events", "facts", "place"], "additionalProperties": false
        }
        """;

    private const string MergeSchema = """
        {
          "type": "object",
          "properties": { "facts": { "type": "array", "items": { "type": "string", "maxLength": 200 }, "minItems": 1, "maxItems": "{{count}}" } },
          "required": ["facts"], "additionalProperties": false
        }
        """;

    private const string NotesInstructions = """
        You keep notes of a conversation between {{user}} and {{char}}. Read the new part and write JSON.
        - events: one or two short sentences in the past tense about what they did and talked about.
        - facts: what both must still know much later and the known facts do not say yet: names, places, exact amounts, dates, promises, debts, gifts, secrets, plans, decisions, and changes in how they feel about each other.
        Each fact is one short sentence that makes sense on its own, with names instead of "he" or "she". Copy names and numbers exactly.
        What {{user}} tells about themselves, their family and their plans matters most, and so does what either of them promises. Leave out habits, tastes and passing remarks of {{char}}.
        Most talk holds no such fact. Threats, jokes, opinions and small talk are not facts. An empty list is a good answer.
        - place: where {{user}} and {{char}} are at the end of the new part, in one short sentence. When they have gone nowhere, they are still where they were before.
        """;

    private const string MergeInstructions = """
        These are notes about {{user}} and {{char}}, oldest first. Write a shorter list as JSON with at most {{count}} facts.
        Merge facts about the same thing into one sentence. When two contradict each other, keep the later one. Leave out the least important: first habits, tastes and passing remarks of {{char}}, and last what {{user}} told about themselves and what was promised.
        Keep names, places, exact amounts, dates, promises and secrets exactly as they are. Add nothing.
        """;

    /// <param name="notes">The notes so far.</param>
    /// <param name="messages">The part of the conversation that comes after them.</param>
    /// <param name="maxTokens">Longest notes. One token is about three quarters of a word.</param>
    /// <param name="scenario">Where the conversation began; may be empty.</param>
    /// <returns>The new notes, or null when the model wrote nothing usable.</returns>
    /// <exception cref="EngineException">The model failed.</exception>
    public static async Task<ConversationNotes?> UpdateAsync(ILlmEngine engine, SamplerSettings sampler, string characterName, string userName,
        ConversationNotes notes, IReadOnlyList<ChatMessage> messages, int maxTokens, CancellationToken ct, string scenario = "")
    {
        sampler = ForNotes(sampler);
        var request = new StringBuilder("Known facts:\n");
        var before = notes.FindPlace(scenario) is { Length: > 0 } known ? known : Fill(scenario.Trim(), characterName, userName);
        request.Append(notes.Facts.Count == 0 ? "(none)" : string.Join('\n', notes.Facts))
            .Append("\n\nWhere they were before: ").Append(before.Length == 0 ? "(not known)" : before[..Math.Min(before.Length, MaxScenarioLength)]).Append("\n\nNew part:\n");
        foreach (var message in messages)
        {
            request.Append(Conversation.Happening.ToLine(message.Role == ChatRole.User ? userName : message.By?.Name ?? characterName, message)).Append('\n');
        }

        if (await AskAsync(engine, sampler, Fill(NotesInstructions, characterName, userName), request.ToString(), NotesSchema, ct).ConfigureAwait(false) is not { } draft
            || (draft.Events.Trim().Length == 0 && Clean(draft.Facts).Count == 0))
        {
            return null;
        }

        var events = LongestAnswer.TakeSentences(draft.Events, MaxEventsLength).Trim();
        notes = new ConversationNotes
        {
            Facts = [.. notes.Facts.Concat(Clean(draft.Facts)).Distinct(StringComparer.OrdinalIgnoreCase)],
            Events = events.Length > 0 ? [.. notes.Events, events] : notes.Events,
            Place = Clean([draft.Place]) is [var place] ? place : notes.FindPlace(scenario),
            PlaceSince = scenario,
        };

        while (notes.Events.Count > 1 && await IsTooLongAsync(notes, maxTokens).ConfigureAwait(false))
        {
            notes = notes with { Events = [.. notes.Events.Skip(1)] };
        }

        var factsOnly = new ConversationNotes { Facts = notes.Facts };
        if (notes.Facts.Count > 1 && await IsTooLongAsync(factsOnly, (int)(maxTokens * FactShare)).ConfigureAwait(false))
        {
            notes = notes with { Facts = await MergeAsync(engine, sampler, characterName, userName, notes.Facts, ct).ConfigureAwait(false) };

            // Whatever the model did, the notes must not grow without end.
            while (notes.Facts.Count > 1 && await IsTooLongAsync(notes, maxTokens).ConfigureAwait(false))
            {
                notes = notes with { Facts = [.. notes.Facts.Skip(1)] };
            }
        }

        return notes;

        async Task<bool> IsTooLongAsync(ConversationNotes candidate, int limit) =>
            await engine.CountTokensAsync(candidate.ToString(), ct).ConfigureAwait(false) > limit;
    }

    /// <summary>Notes repeat names on purpose, which the repetition penalties of a conversation would punish.</summary>
    internal static SamplerSettings ForNotes(SamplerSettings sampler) =>
        sampler with { Temperature = Math.Min(sampler.Temperature, 0.2), RepeatPenalty = 1, Dry = 0, MaxReplyTokens = MaxAnswerTokens };

    /// <returns>A shorter list that says the same, or the same list when the model wrote nothing usable.</returns>
    internal static async Task<IReadOnlyList<string>> MergeAsync(
        ILlmEngine engine, SamplerSettings sampler, string characterName, string userName, IReadOnlyList<string> facts, CancellationToken ct)
    {
        var count = Math.Max(1, facts.Count * 2 / 3).ToString();
        var merged = await AskAsync(engine, sampler, Fill(MergeInstructions, characterName, userName).Replace("{{count}}", count),
            string.Join('\n', facts), MergeSchema.Replace("\"{{count}}\"", count), ct).ConfigureAwait(false);
        return merged is not null && Clean(merged.Facts) is { Count: > 0 } shorter ? shorter : facts;
    }

    /// <returns>Null when the model wrote nothing usable.</returns>
    internal static async Task<Draft?> AskAsync(ILlmEngine engine, SamplerSettings sampler, string instructions, string text, string schema, CancellationToken ct)
    {
        var json = await engine.WriteJsonAsync([new(ChatRole.System, instructions), new(ChatRole.User, text)], schema, sampler, ct).ConfigureAwait(false);
        try
        {
            return JsonStore.Deserialize<Draft>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Fill(string text, string characterName, string userName) => text
        .Replace("{{char}}", characterName, StringComparison.OrdinalIgnoreCase).Replace("{{user}}", userName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The most tokens a call needs besides the facts and the messages: instructions and answer.</summary>
    internal const int OverheadTokens = MaxAnswerTokens + 500;

    /// <summary>One sentence each: some models go on to argue with themselves about the fact.</summary>
    internal static IReadOnlyList<string> Clean(IReadOnlyList<string> facts) =>
        [.. facts.Select(f => FirstSentence(f.ReplaceLineEndings(" ").Trim().TrimStart('-', '*', '•').Trim())).Where(f => f.Length > 0)];

    /// <returns>Empty when the text is so long without an end that it was cut off.</returns>
    private static string FirstSentence(string text)
    {
        // Shorter "sentences" are more likely abbreviations such as "Mr." or "St.".
        for (var i = 15; i < text.Length - 1; i++)
        {
            if (text[i] is '.' or '!' or '?' && text[i + 1] == ' ')
            {
                return text[..(i + 1)];
            }
        }

        return text.Length < MaxFactLength - 5 || text[^1] is '.' or '!' or '?' ? text : "";
    }

    internal sealed record Draft
    {
        public string Events { get; init; } = "";

        public IReadOnlyList<string> Facts { get; init; } = [];

        public string Place { get; init; } = "";

        /// <summary>Only for <see cref="LastingMemory"/>.</summary>
        public string Feeling { get; init; } = "";

        public string Change { get; init; } = "same";
    }
}
