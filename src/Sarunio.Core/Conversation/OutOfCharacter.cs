using System.Text.Json;
using System.Text.RegularExpressions;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Conversation;

/// <summary>
/// Lets the user step out of the conversation to direct the character: "Direction: be smarter." or "Out of character: be
/// smarter." The wish becomes a rule that holds in this conversation, until the user keeps it for good. Neither the wish nor
/// the answer is part of the conversation.
/// </summary>
public static partial class OutOfCharacter
{
    /// <summary>More rules than this only confuse the model. The oldest goes first.</summary>
    public const int MostChanges = 20;

    /// <summary>The same for those that hold in one conversation only, which come on top.</summary>
    public const int MostDirections = 10;

    private const int MaxAnswerTokens = 250;

    /// <summary>In characters, as in the schema below.</summary>
    private const int MostCharacters = 200;

    private const string Schema = """
        {
          "type": "object",
          "properties": {
            "change": { "type": "string", "maxLength": 200 },
            "answer": { "type": "string", "maxLength": 200 }
          },
          "required": ["change", "answer"], "additionalProperties": false
        }
        """;

    private const string Instructions = """
        You play {{char}} in a conversation. The user has stepped out of it to tell you something about how you play {{char}}. Write JSON.
        - change: when the user wants {{char}} to be, know, talk or behave differently, now or from now on, one clear rule for playing {{char}} that does exactly that, in one short sentence starting with {{char}}. Call the user "the user" there, never "you". Make a vague wish concrete, but add nothing that was not asked for. When the user only asks something, leave it empty.
        - answer: one short spoken sentence to the user, as yourself and not as {{char}}. Say what will be different, or answer the question.
        """;

    /// <param name="wish">What follows the word for it; may be empty.</param>
    /// <returns>False when the text is an ordinary part of the conversation.</returns>
    public static bool TryRead(string text, out string wish)
    {
        var match = Start().Match(text);
        wish = match.Success ? text[match.Length..].Trim().TrimEnd(')', ']').Trim() : "";
        return match.Success;
    }

    /// <summary>The way it is shown when the user pressed the button instead of saying the word for it.</summary>
    public static string Write(string wish) => TryRead(wish, out _) ? wish.Trim() : $"Direction: {wish.Trim()}";

    /// <returns>The rule to add, or empty when nothing is to change, and what to say to the user.</returns>
    /// <exception cref="EngineException">The model failed.</exception>
    public static async Task<(string Change, string Answer)> AskAsync(
        ILlmEngine engine, SamplerSettings sampler, Character character, string wish, CancellationToken ct)
    {
        if (wish.Length == 0)
        {
            return ("", "What should be different?");
        }

        var request = $"About {character.Name}: {character.Persona.Trim()}\n"
            + (character.Changes.Count == 0 ? "" : $"Rules so far:\n{string.Join('\n', character.Changes)}\n")
            + $"The user says, out of character: {wish}";
        sampler = sampler with { Temperature = Math.Min(sampler.Temperature, 0.3), RepeatPenalty = 1, Dry = 0, MaxReplyTokens = MaxAnswerTokens };
        var json = await engine.WriteJsonAsync(
            [new(ChatRole.System, Instructions.Replace("{{char}}", character.Name)), new(ChatRole.User, request)], Schema, sampler, ct).ConfigureAwait(false);
        try
        {
            var draft = JsonStore.Deserialize<Draft>(json);
            var change = LastingMemory.ToStored(LongestAnswer.TakeSentences(draft.Change ?? "", MostCharacters), character.Name, "");
            var answer = LongestAnswer.TakeSentences(draft.Answer ?? "", MostCharacters).ReplaceLineEndings(" ").Trim();
            return (change, answer.Length > 0 ? answer : change.Length > 0 ? "Done." : "I did not understand what should change.");
        }
        catch (JsonException)
        {
            // Better the user's own words than nothing.
            return (wish.ReplaceLineEndings(" "), "Done.");
        }
    }

    /// <summary>Adds a rule. One that is there already moves to the end, where it counts most.</summary>
    public static Character Add(Character character, string change) => character with { Changes = Add(character.Changes, change, MostChanges) };

    /// <param name="most">When there are more, the oldest goes.</param>
    public static IReadOnlyList<string> Add(IReadOnlyList<string> rules, string rule, int most) =>
        [.. rules.Where(r => !r.Equals(rule, StringComparison.OrdinalIgnoreCase)).TakeLast(most - 1), rule];

    /// <summary>
    /// At the start only. Speech recognition writes it with or without hyphens, and with any mark after it. "Direction" also
    /// begins ordinary sentences, so it needs such a mark.
    /// </summary>
    [GeneratedRegex(@"\A[\s(\[*""“]*(?:out[\s-]+of[\s-]+character|o\.?o\.?c|direction(?=\s*[.,:;!*…–—-]))\b[\s.,:;!*""”…–—-]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Start();

    private sealed record Draft
    {
        public string? Change { get; init; }

        public string? Answer { get; init; }
    }
}
