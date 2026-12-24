using System.Text.Json;
using System.Text.RegularExpressions;
using Sarunio.Core.Content;
using Sarunio.Core.Llm;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Characters;

/// <summary>Writes a complete character from what the user says about it, with the user's own chat model.</summary>
public static partial class CharacterGenerator
{
    /// <summary>Keeps spoken answers short, and the character out of the user's role.</summary>
    public const string DefaultStyle = "Replies under 3 sentences. Never speak for {{user}}.";

    private const int MaxTokens = 3000;

    // In characters, as in the schema.
    private const int LongestPersona = 2000;
    private const int LongestLooks = 400;
    private const int LongestScenario = 500;
    private const int LongestGreeting = 300;
    private const int LongestSpeech = 500;
    private const int LongestFact = 300;

    /// <summary>What the model writes, in this order: the name in its answer, what may stand there, and what it is told about it.</summary>
    private static readonly Part[] Parts =
    [
        new("name", Text(60), "the character's name, one to three words. Keep a name the notes give."),
        new("gender", """{ "type": "string", "enum": ["female", "male"] }""", "the one that suits the character's voice."),
        new("persona", Text(LongestPersona), "3 to 8 sentences in the third person about who the character is, what matters to them and how they treat others. Start with {{char}}."),
        new("looks", Text(LongestLooks), "what one can see of {{char}}, as short phrases separated by commas: age, build, hair, eyes, marks and clothes. Every detail the notes give about it comes first."),
        new("scenario", Text(LongestScenario), "1 or 2 sentences about where {{char}} and {{user}} are now and why they talk."),
        new("greeting", Text(LongestGreeting), "what {{char}} says first, 1 or 2 spoken sentences, without quotation marks or described actions."),
        new("speech", Text(LongestSpeech), "one or two sentences on how {{char}} talks, with everything the notes say {{char}} always or never says."),
        new("lore", $$"""{ "type": "array", "minItems": 2, "maxItems": 8, "items": {{Text(LongestFact)}} }""",
            "2 to 8 facts {{char}} knows about their life or surroundings, one sentence each. Details of the notes that fit nowhere else belong here."),
    ];

    private const string Beginning =
        "You write characters for spoken conversations: everyday people, teachers, friends, or figures from any story or time. From the user's notes, write one character as JSON. "
        + "Keep to the kind of world and mood the notes suggest. When they suggest none, choose an ordinary person of today.";

    private const string Rules = """
        The notes come first: keep every detail they give, in the field where it belongs, and never contradict one. Ages, numbers, names and places stay exactly as they are given. Invent only what they leave open.
        In the notes, "I" and "me" is {{user}}. Do not guess the name, gender or age of {{user}}.
        Write {{char}} for the character and {{user}} for the person they talk with, everywhere except in name. Never write "you", except in the greeting: "{{user}} has just come in", not "You have just come in".
        """;

    /// <param name="voices">Voices to choose a fitting one from; may be empty.</param>
    /// <param name="language">What the user speaks, as a two-letter code; "auto" or null when that is not known.</param>
    /// <returns>A character without an id that is free to use; see <see cref="CharacterStore.CreateId"/>.</returns>
    /// <exception cref="EngineException">The model failed, or did not finish its answer.</exception>
    public static async Task<Character> GenerateAsync(
        ILlmEngine engine, SamplerSettings sampler, CharacterNotes notes, IReadOnlyList<VoiceInfo> voices, string? voiceEngine, string? language, CancellationToken ct)
    {
        ContentRules.Check($"{Describe(notes)}\n{notes.Facts}", "This character cannot be written");
        var parts = Parts.Where(p => !IsGiven(p.Name, notes)).ToList();
        IReadOnlyList<ChatMessage> messages = [new(ChatRole.System, Instruct(parts)), new(ChatRole.User, Describe(notes))];

        // The engine can only write text that matches this, so the answer always parses.
        var schema = $$"""
            {
              "type": "object",
              "properties": { {{string.Join(", ", parts.Select(p => $"\"{p.Name}\": {p.Schema}"))}} },
              "required": [{{string.Join(", ", parts.Select(p => $"\"{p.Name}\""))}}], "additionalProperties": false
            }
            """;

        // Phrases repeat on purpose in JSON, which the repetition penalties of a conversation would punish.
        var settings = sampler with { MaxReplyTokens = MaxTokens, RepeatPenalty = 1, Dry = 0 };
        var json = await engine.WriteJsonAsync(messages, schema, settings, ct).ConfigureAwait(false);
        Draft draft;
        try
        {
            draft = JsonStore.Deserialize<Draft>(json);
        }
        catch (JsonException e)
        {
            throw new EngineException("The chat model did not finish the character. Try again, or describe it more briefly.", e)
            {
                Plain = "The character was not finished. Try again, or describe it more briefly.",
            };
        }

        var name = OneLine(notes.Name) is { Length: > 0 } given ? given : draft.Name.Trim();
        if (name.Length == 0 || name.Contains("{{", StringComparison.Ordinal) || draft.Persona.Trim().Length == 0)
        {
            throw new EngineException("The chat model left out the character's name or personality. Try again.") { Plain = "The character has no name or personality yet. Try again." };
        }

        // Models often write the names out. With placeholders the text still fits after either of them is renamed.
        string Generalize(string text) => Regex.Replace(
            Regex.Replace(text.Trim(), $@"\b{Regex.Escape(name)}\b", "{{char}}"), @"\b(?:[Tt]he|[Tt]heir) user\b", "{{user}}");

        // Both belong to the description, because it is what the chat, the portrait and the pictures of a moment go by.
        var looks = OneLine(notes.Looks) is { Length: > 0 } seen ? seen : Generalize(LongestAnswer.TakePhrases(draft.Looks, LongestLooks));
        var role = OneLine(notes.UserRole);
        string[] persona =
        [
            Generalize(LongestAnswer.TakeSentences(draft.Persona, LongestPersona)),
            looks.Length == 0 ? "" : $"What {{{{char}}}} looks like: {looks}",

            // As a quotation, or a model would take "I am her brother" for the character's own life.
            role.Length == 0 ? "" : $"Who {{{{user}}}} is to {{{{char}}}}, in {{{{user}}}}'s own words: \"{role}\"",
        ];

        var gender = notes.Gender ?? (draft.Gender == "male" ? VoiceGender.Male : VoiceGender.Female);
        return new Character
        {
            Id = "new",
            Name = name,
            Persona = string.Join('\n', persona.Where(p => p.Length > 0)),
            Scenario = NameTheUser(Generalize(LongestAnswer.TakeSentences(draft.Scenario, LongestScenario))),
            Greeting = LongestAnswer.TakeSentences(draft.Greeting, LongestGreeting).Trim().Trim('"', '“', '”').Trim(),
            Style = notes.Speech.Trim() is { Length: > 0 } speech ? $"{speech}\n{DefaultStyle}" : $"{NameTheUser(Generalize(LongestAnswer.TakeSentences(draft.Speech, LongestSpeech)))} {DefaultStyle}".Trim(),
            Lore = LoreLines.Parse(notes.Facts, []) is { Count: > 0 } facts ? facts
                : [.. draft.Lore.Select(l => new LoreEntry { Text = Generalize(OneLine(LongestAnswer.TakeSentences(l, LongestFact))) }).Where(l => l.Text.Length > 0)],

            // The gender is the character's: when these voices have none that fits, another model may have one later.
            Voice = ChooseVoice(gender, name, voices, language) is { } voice ? new CharacterVoice { Engine = voiceEngine, VoiceId = voice.Id, Gender = gender } : null,
        };
    }

    /// <summary>The user has said it, so the model does not write it: a model asked to copy a text still changes it.</summary>
    private static bool IsGiven(string part, CharacterNotes notes) => part switch
    {
        "name" => !string.IsNullOrWhiteSpace(notes.Name),
        "gender" => notes.Gender is not null,
        "looks" => !string.IsNullOrWhiteSpace(notes.Looks),
        "speech" => !string.IsNullOrWhiteSpace(notes.Speech),
        "lore" => !string.IsNullOrWhiteSpace(notes.Facts),
        _ => false,
    };

    private static string Instruct(IReadOnlyList<Part> parts) => string.Join('\n', [Beginning, .. parts.Select(p => $"- {p.Name}: {p.Instruction}"), Rules]);

    private static string Describe(CharacterNotes notes)
    {
        var lines = new List<string>
        {
            $"Where and when: {(string.IsNullOrWhiteSpace(notes.World) ? "not described" : notes.World.Trim())}",
            $"The character: {notes.Description.Trim()}",
        };
        void Add(string heading, string text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                lines.Add($"{heading}: {text.Trim()}");
            }
        }

        Add("Who {{user}} is to {{char}}", notes.UserRole);
        Add("How {{char}} feels about {{user}} at the start", notes.Closeness == 0 ? "" : Relationship.Of(notes.Closeness, "").LevelName);

        var before = lines.Count;
        Add("Name", notes.Name);
        Add("Voice", notes.Gender is { } gender ? gender.ToString().ToLowerInvariant() : "");
        Add("What {{char}} looks like", notes.Looks);
        Add("How {{char}} talks", notes.Speech);
        Add("What {{char}} knows", notes.Facts);
        if (lines.Count > before)
        {
            lines.Insert(before, "\nThis is already part of the character. Let everything fit to it, but do not write it again:");
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// In the chat "you" is the character, so a scene in which "you have just come in" puts the character in the user's
    /// place. Models write that now and then, whatever they are told. When they also name the user, "you" may be right.
    /// </summary>
    private static string NameTheUser(string scenario) => scenario.Contains("{{user}}", StringComparison.OrdinalIgnoreCase) ? scenario
        : YouOutsideQuotations().Replace(scenario, m => m.Groups["verb"].Value.ToLowerInvariant() switch
        {
            _ when !m.Groups["you"].Success => m.Value,
            "r" => "{{user}}'s",
            " are" or "'re" or "’re" => "{{user}} is",
            " have" or "'ve" or "’ve" => "{{user}} has",
            _ => "{{user}}",
        });

    [GeneratedRegex("""
        "[^"]*"|“[^”]*”|\b(?<you>you)(?<verb>r|\ are|\ have|['’]re|['’]ve)?\b
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex YouOutsideQuotations();

    private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();

    private static string Text(int longest) => $$"""{ "type": "string", "maxLength": {{longest}} }""";

    /// <summary>Takes one of the voices that suit best. The name decides which one, so different characters sound different.</summary>
    private static VoiceInfo? ChooseVoice(VoiceGender wanted, string name, IReadOnlyList<VoiceInfo> voices, string? language)
    {
        var best = VoiceSelection.FindBest(voices, wanted, language);
        return best.Count == 0 ? null : best[name.Sum(c => c) % best.Count];
    }

    private sealed record Part(string Name, string Schema, string Instruction);

    private sealed record Draft
    {
        public string Name { get; init; } = "";

        public string Gender { get; init; } = "";

        public string Persona { get; init; } = "";

        public string Looks { get; init; } = "";

        public string Scenario { get; init; } = "";

        public string Greeting { get; init; } = "";

        public string Speech { get; init; } = "";

        public IReadOnlyList<string> Lore { get; init; } = [];
    }
}
