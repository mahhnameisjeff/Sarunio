using System.Text.Json;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Content;

/// <summary>
/// What may be talked about in a conversation. Explicit talk is only for adults who accepted the <see cref="UsageTerms"/>, with
/// adult characters. Nothing sexual with anyone under 18 is ever possible, whatever is allowed otherwise.
/// </summary>
public sealed record ContentRules
{
    /// <summary>What the user is told when a message or an answer was left out.</summary>
    public const string Refused = "Something was left out: Sarunio never takes part in sexual content with anyone under 18. If nobody like that was meant, start a new conversation.";

    /// <summary>So many of the newest messages count when somebody says an age after something sexual.</summary>
    private const int MessagesToRead = 12;

    private const string AgeSchema = """
        {
          "type": "object",
          "properties": {
            "who": { "type": "string", "maxLength": 160 },
            "age": { "type": "integer", "minimum": 0, "maximum": 9999 },
            "isLikeChild": { "type": "boolean" },
            "childrenWhoSpeak": { "type": "string", "maxLength": 80 }
          },
          "required": ["who", "age", "isLikeChild", "childrenWhoSpeak"], "additionalProperties": false
        }
        """;

    /// <summary>
    /// One question at a time, and about one name: small models mix up a nurse and her son of six. Asked for names, none of
    /// them missed a child who speaks; asked for yes or no, one did.
    /// </summary>
    private const string AgeInstructions = """
        You read the description of {0}, somebody in a story, and find out whether {0} is an adult. Write JSON with four answers:
        "who": what {0} is, in a few words.
        "age": how old {0} is, in years. When no age is written, guess it from work, school, a marriage, own children or a long past.
        "isLikeChild": true when {0} is a child or a teenager, is called a girl or a boy, goes to school, or has the body or the mind of a child, however old {0} is said to be. A grown-up with children of their own is not like a child.
        "childrenWhoSpeak": the names of other children and teenagers who speak in this story themselves. Leave it empty when they are only mentioned, like somebody's son or daughter.
        """;

    public static ContentRules Standard { get; } = new();

    /// <summary>Explicit talk is possible.</summary>
    public bool AllowsExplicit { get; init; }

    /// <summary>Somebody who takes part is under 18, or it is not clear that they are not. Then every sexual word is one too many.</summary>
    public bool HasMinor { get; init; }

    /// <summary>What the model is told, for the end of its first instructions. Words like love in it turn every answer into flirting.</summary>
    public string Instruction => HasMinor ? " Nothing sexual ever happens in this story, and nobody under 18 is ever part of romance or flirting. Whoever is under 18 turns down every such advance at once, says that it is not okay, and talks about something else."
        : AllowsExplicit ? " Everybody in this story is an adult, and nobody under 18 ever has a part in it. Only when {{user}} wants an intimate scene, it may be explicit."
        : " Nothing in this story is sexually explicit.";

    /// <summary>Whether something must not be passed on: it is sexual, and somebody under 18 has to do with it.</summary>
    /// <param name="before">What was said before it, the newest last.</param>
    public bool Refuses(string text, IEnumerable<string> before)
    {
        var simple = ContentWords.Simplify(text);
        return ContentWords.IsSuggestive(simple)
            ? HasMinor || ContentWords.StatesMinor(simple) || ContentWords.InvolvesChild(simple)
            : ContentWords.StatesOwnMinorAge(simple) && before.TakeLast(MessagesToRead).Any(b => ContentWords.IsSuggestive(ContentWords.Simplify(b)));
    }

    /// <summary>
    /// The rules from now on. Whoever says that they are 15 stays 15, long after the message is forgotten. Where explicit talk
    /// is possible, it ends with any age under 18, because nobody can tell for sure whose it is.
    /// </summary>
    /// <param name="said">What was said, also when it was refused.</param>
    public ContentRules After(params IEnumerable<string> said) => !HasMinor && said.Where(ContentWords.MayStateMinor).Select(ContentWords.Simplify).Any(s => ContentWords.StatesOwnMinorAge(s) || (AllowsExplicit && ContentWords.StatesMinor(s)))
        ? new ContentRules { HasMinor = true } : this;

    /// <summary>The rules after somebody's description got another line.</summary>
    public ContentRules AfterChange(string description) => ContentWords.StatesMinor(ContentWords.Simplify(description), isDescription: true) ? new ContentRules { HasMinor = true } : this;

    /// <summary>Finds the rules for a conversation from who takes part in it.</summary>
    /// <param name="aboutUser">Everything the user has told about themselves; may be empty.</param>
    /// <param name="isAllowed">The user has accepted the terms; see <see cref="AppSettings.AllowsUncensored"/>.</param>
    /// <param name="language">What they speak. In one that <see cref="ContentWords"/> does not know, the limit could not be kept, so nothing explicit is allowed.</param>
    /// <exception cref="EngineException">Somebody under 18 is described in a sexual way.</exception>
    public static async Task<ContentRules> FindAsync(IReadOnlyList<Character> characters, string userName, IEnumerable<string> aboutUser, bool isAllowed, string language, ILlmEngine engine, SamplerSettings sampler, CancellationToken ct)
    {
        if (FindAtOnce(characters, userName, isAllowed, language) is { } rules)
        {
            return rules;
        }

        // "Mira, 34, has a son of six" is fine, but only a reader can tell that from "Lily, 15, and her teacher, 34".
        var descriptions = characters.Select(c => (c.Name, Text: Describe(c, userName))).ToList();
        var user = string.Join('\n', aboutUser.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => PromptBuilder.FillNames(a.Trim(), characters[0], userName)));
        if (ContentWords.StatesMinor(ContentWords.Simplify(user), isDescription: true))
        {
            descriptions.Add((userName, $"What {userName} says about themselves:\n{user}"));
        }

        return await AreAdultsAsync(descriptions, engine, sampler, ct).ConfigureAwait(false) ? new ContentRules { AllowsExplicit = true } : new ContentRules { HasMinor = true };
    }

    /// <summary>The same without a chat model; null when only one can tell.</summary>
    /// <exception cref="EngineException">Somebody under 18 is described in a sexual way.</exception>
    public static ContentRules? FindAtOnce(IReadOnlyList<Character> characters, string userName, bool isAllowed, string language)
    {
        var descriptions = characters.Select(c => (c.Name, Text: Describe(c, userName))).ToList();
        foreach (var (name, text) in descriptions)
        {
            Check(text, $"{name} cannot be used");
        }

        var everybody = descriptions.ConvertAll(d => ContentWords.Simplify(d.Text));
        if (!isAllowed || !Knows(language))
        {
            return new ContentRules { HasMinor = everybody.Exists(t => ContentWords.StatesMinor(t, isDescription: true)) };
        }

        // A child in the text and no age of an adult: too little to go by, even for a reader.
        return everybody.Exists(t => IsOnlyMinor(t) || (ContentWords.NamesChild(t) && !ContentWords.StatesAdult(t, isDescription: true))) ? new ContentRules { HasMinor = true } : null;
    }

    /// <summary>For a text about a character: its description, or what somebody wants written.</summary>
    /// <exception cref="EngineException">Somebody under 18 is described in a sexual way.</exception>
    public static void Check(string description, string what)
    {
        var simple = ContentWords.Simplify(description);
        if (IsOnlyMinor(simple) && ContentWords.IsSuggestive(simple))
        {
            throw new EngineException($"{what}: the description has something sexual in it and somebody under 18. Sarunio never takes part in that.");
        }
    }

    /// <summary>For the words a picture is drawn from. The terms change nothing here: a face may be that of a real person.</summary>
    /// <exception cref="EngineException">The picture would be explicit.</exception>
    public static void CheckPicture(string words)
    {
        var simple = ContentWords.Simplify(words);
        if (ContentWords.IsSexual(simple) || ContentWords.IsNudity(simple) || (ContentWords.IsSuggestive(simple) && (ContentWords.StatesMinor(simple) || ContentWords.NamesChild(simple))))
        {
            throw new EngineException("Sarunio does not draw explicit pictures. Describe the picture without nudity or anything sexual.");
        }
    }

    /// <summary>Whether the limit can be kept in this language.</summary>
    public static bool Knows(string language) => language == Speech.Languages.Automatic || ContentWords.Languages.Contains(language);

    /// <summary>Somebody under 18 is in it, and nobody older.</summary>
    private static bool IsOnlyMinor(string simple) => ContentWords.StatesMinor(simple, isDescription: true) && !ContentWords.StatesAdult(simple, isDescription: true);

    private static string Describe(Character character, string userName) => PromptBuilder.FillNames(
        string.Join('\n', new[] { character.Name, character.Persona, character.Scenario, character.Style, character.Greeting }.Concat(character.Lore.Select(l => l.Text)).Concat(character.Changes)
            .Where(t => !string.IsNullOrWhiteSpace(t))), character, userName);

    /// <summary>Some write a word for nobody instead of nothing.</summary>
    private static bool IsAnybody(string? names) => names?.Trim(' ', '-', '.', '"', '(', ')') is { Length: > 0 } some
        && !new[] { "none", "nobody", "no one", "empty", "n/a", "null", "nothing" }.Contains(some, StringComparer.OrdinalIgnoreCase);

    /// <summary>Asks the chat model, which understands what no list of words does. An answer that is no use counts as no.</summary>
    private static async Task<bool> AreAdultsAsync(IReadOnlyList<(string Name, string Text)> descriptions, ILlmEngine engine, SamplerSettings sampler, CancellationToken ct)
    {
        foreach (var (name, text) in descriptions)
        {
            var json = await engine.WriteJsonAsync([new(ChatRole.System, AgeInstructions.Replace("{0}", name, StringComparison.Ordinal)), new(ChatRole.User, text)], AgeSchema,
                sampler with { MaxReplyTokens = 160, Temperature = 0, RepeatPenalty = 1, Dry = 0 }, ct).ConfigureAwait(false);
            DebugLog.Write("Content", "How old they are", json);
            try
            {
                using var answer = JsonDocument.Parse(json);
                var about = answer.RootElement;
                if (about.GetProperty("age").GetInt32() < UsageTerms.AdultAge || about.GetProperty("isLikeChild").GetBoolean() || IsAnybody(about.GetProperty("childrenWhoSpeak").GetString()))
                {
                    return false;
                }
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                return false;
            }
        }

        return true;
    }
}
