using System.Text.Json;
using System.Text.RegularExpressions;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Conversation;

/// <summary>
/// Keeps track of where they are while they talk. The instructions name one scene, and models fall back to it a few
/// messages after everybody has left it. The notes know the new place too, but they are written much later.
/// <para>
/// The model is asked after each reply, outside of the conversation: with the instructions in sight, the 9B found the new
/// place in 7 of 12 cases, and without them in 11. All questions are one conversation of their own that only grows, so the
/// engine has read all but the newest words before: 0.6 s for each question instead of 5 s over everything that was said.
/// </para>
/// </summary>
internal sealed partial class PlaceTracker
{
    /// <summary>In characters, as in <see cref="Schema"/>.</summary>
    private const int MaxPlaceLength = 120;
    private const int MaxAnswerTokens = 80;

    /// <summary>The questions start anew when they are longer than this together, or than a share of the context.</summary>
    private const int LongestRow = 8000;

    private const string Schema = """
        { "type": "object", "properties": { "place": { "type": "string", "maxLength": 120 } }, "required": ["place"], "additionalProperties": false }
        """;

    private const string Instructions =
        "You keep track of where the people in a conversation are. Answer as JSON: \"place\" is where {0} are together at the end of what was said, in a few words. "
        + "When they went somewhere, it is the new place. When they did not, it is still the place where they were before. Plans, offers, and places that others are at, do not count. "
        + "Neither does it when only one of them quickly goes to get something or to change.";

    /// <param name="Count">How many messages of the conversation are known with it.</param>
    private sealed record Step(int Count, string Asked, string Place);

    /// <param name="Before">Where they were until then.</param>
    /// <param name="IsNew">It starts a new row of questions.</param>
    internal sealed record Question(int Count, string Asked, string Before, bool IsNew, IReadOnlyList<ChatMessage> Request);

    private readonly List<Step> _steps = [];

    /// <summary>The next question, over what was said since the last one. A long part is asked about in several steps.</summary>
    /// <param name="noted">How many messages are part of the notes.</param>
    /// <param name="scene">Where they were after those: what the instructions call the scene.</param>
    /// <param name="names">Everybody who is there.</param>
    /// <returns>Null when everything is known, or when there is no scene that could be out of date.</returns>
    public Question? Next(IReadOnlyList<ChatMessage> messages, int noted, string scene, string names, string characterName, string userName, int contextSize)
    {
        var last = _steps.LastOrDefault();
        var (from, before) = last is null || last.Count < noted ? (noted, scene) : (last.Count, last.Place);

        // Whether the character comes along is not known before it has answered.
        var end = messages.Count;
        while (end > from && messages[end - 1].Role == ChatRole.User)
        {
            end--;
        }

        if (end <= from || string.IsNullOrWhiteSpace(scene) || !messages.Take(end).Any(m => m.Role == ChatRole.User))
        {
            return null;
        }

        var longestRow = Math.Min(LongestRow, contextSize);
        var (lines, length, to) = (new List<string>(), 0, from);
        while (to < end)
        {
            var message = messages[to];
            var line = Happening.ToLine(message.Role == ChatRole.User ? userName : message.By?.Name ?? characterName, message);
            line = line[Math.Max(0, line.Length - (longestRow / 2))..];
            if (lines.Count > 0 && length + line.Length > longestRow / 2)
            {
                break;
            }

            lines.Add(line);
            length += line.Length;
            to++;
        }

        var isNew = last is null || last.Count != from || _steps.Sum(s => s.Asked.Length) + length > longestRow;
        var asked = $"{(isNew ? $"Where they were: {before.Trim()}\n\n" : "")}Then they said:\n{string.Join('\n', lines)}\n\nWhere are {names} now?";
        return new Question(to, asked, before, isNew,
        [
            new ChatMessage(ChatRole.System, Instructions.Replace("{0}", names, StringComparison.Ordinal)),
            .. (isNew ? [] : _steps).SelectMany(s => new[] { new ChatMessage(ChatRole.User, s.Asked), new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new { place = s.Place }, JsonSerializerOptions.Web)) }),
            new ChatMessage(ChatRole.User, asked),
        ]);
    }

    /// <returns>Where they are now. Where they were before when the model wrote nothing usable.</returns>
    /// <exception cref="EngineException">The model failed.</exception>
    public static async Task<string> AskAsync(ILlmEngine engine, SamplerSettings sampler, Question question, CancellationToken ct)
    {
        // No penalty for repeating: it is the same place most of the time.
        var json = await engine.WriteJsonAsync(question.Request, Schema, sampler with { Temperature = 0, MaxReplyTokens = MaxAnswerTokens, RepeatPenalty = 1, Dry = 0 }, ct).ConfigureAwait(false);
        try
        {
            using var answer = JsonDocument.Parse(json);
            var place = LongestAnswer.TakePhrases(answer.RootElement.GetProperty("place").GetString() ?? "", MaxPlaceLength);
            return Spaces().Replace(place, " ").Trim(' ', '.') is { Length: > 0 } found ? found : question.Before;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return question.Before;
        }
    }

    public void Add(Question question, string place)
    {
        if (question.IsNew)
        {
            _steps.Clear();
        }

        _steps.Add(new Step(question.Count, question.Asked, place));
    }

    /// <summary>
    /// Where they are, when that has to be said because it is not the scene in the instructions. Naming the scene again
    /// would be of no use, and would make it worse whenever the model has missed that they left.
    /// </summary>
    /// <returns>Null when they are still there, or when the character has said something since the last question. A place they have left is worse than none.</returns>
    public string? FindOutside(string scene, IReadOnlyList<ChatMessage> messages, string names) =>
        _steps.LastOrDefault() is { } last && last.Count <= messages.Count && messages.Skip(last.Count).All(m => m.Role == ChatRole.User) && !IsIn(last.Place, scene, names)
            ? last.Place
            : null;

    /// <summary>Everything after so many messages was taken back.</summary>
    public void Forget(int count) => _steps.RemoveAll(s => s.Count > count);

    public void Clear() => _steps.Clear();

    /// <summary>Whether a place is one that the scene names, for example "the living room" and "On the couch in the living room, TV on".</summary>
    internal static bool IsIn(string place, string scene, string names)
    {
        var words = Words().Matches(place).Select(w => w.Value).Except(Words().Matches(names).Select(w => w.Value).Concat(Fillers), StringComparer.OrdinalIgnoreCase).ToList();
        return words.Count > 0 && !words.Except(Words().Matches(scene).Select(w => w.Value), StringComparer.OrdinalIgnoreCase).Any();
    }

    /// <summary>Words that say nothing about which place it is.</summary>
    private static readonly string[] Fillers = ["the", "and", "are", "both", "still", "now", "their", "his", "her", "together", "inside", "with"];

    [GeneratedRegex(@"\p{L}{3,}")]
    private static partial Regex Words();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
