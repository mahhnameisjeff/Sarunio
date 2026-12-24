using System.Globalization;
using System.Text;
using System.Text.Json;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Conversation;

/// <summary>
/// Something the character can do besides talking, in a game that shows it. The game says what there is, and only that can
/// be chosen.
/// <para>
/// Two short questions find out what it is, outside of the conversation. Before the answer: does the user want something of it? Then the
/// character does it at once and talks meanwhile. Left to decide while it answers, a grumpy character talked itself out of every
/// third request, however it was told not to. After the answer, while the voice says it already: did the character say that it does something?
/// </para>
/// </summary>
/// <param name="Id">What the game knows it by: a word or two in English that say what it is, such as "pond" or "follow". The first question is answered with it, because long answers take longer.</param>
/// <param name="Text">What the character does, as a request to it, for example "go to the pond" or "follow {{user}}".</param>
public sealed record CharacterAction(string Id, string Text)
{
    /// <summary>What the model answers when there is nothing to do, which is most of the time.</summary>
    private const string OnlyTalk = "only talk";

    /// <summary>The end of the conversation, which the question is about: what the user said and the answer to it.</summary>
    private const int LastWords = 2;

    /// <summary>What was said before that. Shown as one conversation, models did again what had been asked for earlier.</summary>
    private const int EarlierWords = 2;

    /// <summary>What the first question is answered with when the user only talks.</summary>
    private const string Nothing = "nothing";

    /// <summary>What the user wants the character to do, before it answers.</summary>
    /// <param name="surroundings">What the character sees around it; null when the game does not tell.</param>
    /// <param name="messages">The conversation up to and with what the user said last.</param>
    /// <returns>Null when the user only talks.</returns>
    /// <exception cref="EngineException">The model failed.</exception>
    public static async Task<CharacterAction?> FindWishAsync(ILlmEngine engine, SamplerSettings sampler, Character character, string userName,
        IReadOnlyList<CharacterAction> actions, string? surroundings, IReadOnlyList<ChatMessage> messages, CancellationToken ct)
    {
        if (actions.Count == 0 || messages is not [.., { Role: ChatRole.User } last] || Happening.Find(last) is not null)
        {
            return null;
        }

        string Fill(string text) => PromptBuilder.FillNames(text, character, userName).ReplaceLineEndings(" ").Trim();
        var byId = new Dictionary<string, CharacterAction>(StringComparer.OrdinalIgnoreCase);
        foreach (var action in actions)
        {
            byId.TryAdd(action.Id, action);
        }

        // Always the same, so the engine has read it before.
        var rules = Fill(WishInstructions) + $"\n\nThe list, for {character.Name}:\n{string.Join('\n', byId.Select(a => $"- {a.Key}: {Fill(a.Value.Text)}"))}\n- {Nothing}";
        var request = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(surroundings))
        {
            request.Append(CultureInfo.InvariantCulture, $"What {character.Name} knows: {Fill(surroundings)}\n");
        }

        // What the user says in several messages is answered together.
        var before = messages.Count - 1;
        while (before >= 0 && messages[before].Role == ChatRole.User)
        {
            before--;
        }

        if (before >= 0)
        {
            request.Append(CultureInfo.InvariantCulture, $"{character.Name} said before: \"{ReplyMood.Remove(messages[before].Text).ReplaceLineEndings(" ").Trim()}\"\n");
        }

        var words = string.Join(' ', messages.Skip(before + 1).Where(m => Happening.Find(m) is null).Select(m => m.Text.ReplaceLineEndings(" ").Trim()));
        request.Append(CultureInfo.InvariantCulture, $"Now {userName} says: \"{words}\"\n\nWhich word from the list is it?");
        return await AskAsync(engine, sampler, rules, request.ToString(), "wants", [Nothing, .. byId.Keys], ct).ConfigureAwait(false) is { } id ? byId.GetValueOrDefault(id) : null;
    }

    /// <summary>What the character does after its answer, by what it said.</summary>
    /// <param name="surroundings">What the character sees around it; null when the game does not tell.</param>
    /// <param name="messages">The conversation up to and with the answer.</param>
    /// <returns>Null when it only talks.</returns>
    /// <exception cref="EngineException">The model failed.</exception>
    public static async Task<CharacterAction?> ChooseAsync(ILlmEngine engine, SamplerSettings sampler, Character character, string userName,
        IReadOnlyList<CharacterAction> actions, string? surroundings, IReadOnlyList<ChatMessage> messages, CancellationToken ct)
    {
        string Fill(string text) => PromptBuilder.FillNames(text, character, userName).ReplaceLineEndings(" ").Trim();
        var byText = new Dictionary<string, CharacterAction>(StringComparer.OrdinalIgnoreCase);
        foreach (var action in actions)
        {
            byText.TryAdd(Fill(action.Text), action);
        }

        if (byText.Count == 0 || messages.Count == 0)
        {
            return null;
        }

        var request = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(surroundings))
        {
            request.Append(CultureInfo.InvariantCulture, $"What {character.Name} knows: {Fill(surroundings)}\n\n");
        }

        void Add(string heading, IEnumerable<ChatMessage> said)
        {
            var lines = said.Select(m => Happening.ToLine(m.Role == ChatRole.User ? userName : character.Name, m.Role == ChatRole.Assistant ? m with { Text = ReplyMood.Remove(m.Text) } : m).ReplaceLineEndings(" ")).ToList();
            if (lines.Count > 0)
            {
                request.Append(heading).Append('\n').AppendJoin('\n', lines).Append("\n\n");
            }
        }

        Add("Earlier, and over now:", messages.SkipLast(LastWords).TakeLast(EarlierWords));
        Add("The end of the conversation:", messages.TakeLast(LastWords));
        request.Append(CultureInfo.InvariantCulture, $"What {character.Name} can do:\n- {OnlyTalk}\n");
        foreach (var text in byText.Keys)
        {
            request.Append("- ").Append(text).Append('\n');
        }

        request.Append(CultureInfo.InvariantCulture, $"\nWhat does {character.Name} do now, after the last words?");
        return await AskAsync(engine, sampler, Fill(Instructions), request.ToString(), "does", [OnlyTalk, .. byText.Keys], ct).ConfigureAwait(false) is { } done ? byText.GetValueOrDefault(done) : null;
    }

    /// <returns>One of the choices; null when the model wrote nothing usable.</returns>
    private static async Task<string?> AskAsync(ILlmEngine engine, SamplerSettings sampler, string instructions, string request, string name, string[] choices, CancellationToken ct)
    {
        var schema = JsonSerializer.Serialize(new
        {
            type = "object",
            properties = new Dictionary<string, object> { [name] = new { type = "string", @enum = choices } },
            required = (string[])[name],
            additionalProperties = false,
        });
        var json = await engine.WriteJsonAsync([new(ChatRole.System, instructions), new(ChatRole.User, request)], schema,
            sampler with { MaxReplyTokens = 60, Temperature = 0, RepeatPenalty = 1, Dry = 0 }, ct).ConfigureAwait(false);
        try
        {
            using var answer = JsonDocument.Parse(json);
            return answer.RootElement.GetProperty(name).GetString();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>"Can you" has to be named: a larger model took it for a question.</summary>
    private const string WishInstructions =
        "You read what {{user}} says to {{char}} in a game, in any language, and find out what {{user}} wants {{char}} to do right now, as JSON: \"wants\" is one word from the list, or \"" + Nothing + "\". "
        + "Requests come in many forms: as an order, as an invitation, as a hint, or as \"please\" after {{char}} has said no. "
        + "\"Can you\", \"could you\" and \"would you\" with something from the list are polite requests too, not questions. "
        + "It is \"" + Nothing + "\" when {{user}} only talks, asks about something, says goodbye or thanks, or tells what {{user}} does. What was asked for earlier is done already.\n\n"
        + "Examples, with other people and another list:\n"
        + "Get me the ladder. -> ladder\nCan you get me the ladder? -> ladder\nWould you please climb up? -> climb\nCould you see if the shed is locked? -> shed\nCan you show me the shed? -> shed\n"
        + "Let's go to the shed! -> shed\nAre you coming along? -> follow\nYou need not hold the ladder any more. -> let go\nAfter \"No, I do not like the shed.\": Oh, come on, do it for me. -> shed\n"
        + "Where is the ladder? -> " + Nothing + "\nMay I go to the shed? -> " + Nothing + "\nI was in the shed today. -> " + Nothing + "\nWhat is in the shed? -> " + Nothing + "\nAfter \"I am going to the shed.\": Good, what is in it? -> " + Nothing;

    /// <summary>
    /// The examples matter most: without them, a model of 4 billion parameters missed every fifth action, and either took each place that was
    /// named for one to go to, or waited for a clear yes.
    /// </summary>
    private const string Instructions =
        "You read the end of a conversation, in any language, and find out what {{char}} does right after it, as JSON: \"does\" is one line of the list. "
        + "When {{user}} asks {{char}} at the end to do something on the list, and {{char}} does not refuse, {{char}} does it, also when {{char}} only grumbles or jokes about it. "
        + "When {{char}} says to be going somewhere or doing something on the list now, {{char}} does that. "
        + "In all other cases it is \"" + OnlyTalk + "\": when {{char}} refuses or puts it off, when they only talk about a place, when {{char}} tells where something is, or when {{user}} is the one who goes there.\n\n"
        + "Examples, with other people and another list:\n"
        + "Tom: Can you fetch the ladder? Eva: My back will hate me for it. -> fetch the ladder\n"
        + "Tom: Is the shed locked? Go and see. Eva: If there are spiders again, I will scream. -> go to the shed\n"
        + "Tom: Fetch the ladder. Eva: Fetch it yourself. -> " + OnlyTalk + "\n"
        + "Tom: Where is the ladder? Eva: In the shed, behind the door. -> " + OnlyTalk + "\n"
        + "Tom: May I go to the shed? Eva: If you must. -> " + OnlyTalk + "\n"
        + "Tom: I am tired. Eva: Then sleep. I will be in the shed. -> go to the shed\n"
        + "Tom: You need not hold the ladder any more. Eva: At last. -> let go of the ladder";
}
