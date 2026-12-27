using System.Security.Cryptography;
using System.Text;
using Sarunio.Core.Characters;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Images;

/// <summary>
/// What a character looked like after so many messages. Kept with the conversation: the next picture then only has to ask
/// about what was said since, and what the model had to make up ("a whole new look") stays the same.
/// </summary>
public sealed record KnownLook
{
    /// <summary>How many messages of the conversation are known with it.</summary>
    public int Count { get; init; }

    /// <summary>Tells whether the text for the portrait, or what the user changed out of character, is still the one it began with.</summary>
    public string Origin { get; init; } = "";

    /// <summary>Body, face and hair.</summary>
    public string Person { get; init; } = "";

    public string Clothes { get; init; } = "";

    /// <summary>What is on them for a while, such as mud or a bandage.</summary>
    public string Marks { get; init; } = "";

    /// <summary>Of the portrait, such as "close-up". Asked for only to keep it out of the other parts.</summary>
    public string Framing { get; init; } = "";

    /// <summary>Of the portrait. Asked for only to keep it out of the other parts.</summary>
    public string Expression { get; init; } = "";

    /// <summary>Of the portrait.</summary>
    public string Background { get; init; } = "";

    /// <summary>The kind of picture, which scenes share with the portrait unless the user wishes for another one.</summary>
    public string Style { get; init; } = "";
}

/// <summary>
/// Follows how the looks change in the story. The question about the moment used to do that too: it was told what the
/// character wore at the beginning, and to keep to that unless something else was said. So it went on with the old clothes
/// whenever nobody said in so many words that the new ones were put on.
/// </summary>
public static partial class ScenePrompter
{
    /// <summary>
    /// So many parts of the conversation are read at most. That is only needed for the first picture of a very long one; what
    /// happened before is then taken from the notes.
    /// </summary>
    private const int MostLookSteps = 3;

    private const string NowSchema = """
        {
          "type": "object",
          "properties": {
            "changed": { "type": "string", "maxLength": 300 },
            "later": { "type": "string", "maxLength": 200 },
            "person": { "type": "string", "maxLength": 200 },
            "clothes": { "type": "string", "maxLength": 200 },
            "marks": { "type": "string", "maxLength": 200 }
          },
          "required": ["changed", "later", "person", "clothes", "marks"], "additionalProperties": false
        }
        """;

    private const string NowInstructions = """
        You keep track of what {{char}} looks like in a story. You get what {{char}} looked like before, and what was said since then. Write JSON in English with short phrases, separated by commas, no full sentences and no names.
        - changed: what happened to the looks of {{char}}, in the order in which it happened, in a few words, such as "bought a red coat, had the hair cut, got wet". Empty when nothing did.
        - later: clothes that {{char}} has got but does not wear yet, because they are for another day or stay in the bag or the wardrobe. Else empty.
        - person: body, face and hair at the end. Copy the old phrases word for word and replace only those that something happened to: a haircut or a dye replaces the hair.
        - clothes: what {{char}} wears at the end, also glasses, hats and jewellery, each piece with its colour. Never empty: {{char}} is always dressed.
        - marks: what else can be seen on {{char}} for a while, such as wet hair, mud, paint, make-up, a bandage or a bruise. Empty when there is nothing, when it has dried, was washed off or has healed, or when it went with the clothes that were taken off.
        New clothes that {{char}} bought or was given are worn as soon as {{char}} has left the shop or is at home, also when nobody says so. Only those under "later" are not. They take the place of the old ones of the same kind: a dress takes the place of shirt and trousers. What they do not replace is still worn: a coat goes over the old clothes.
        When it is said that {{char}} has new clothes, a new haircut or a new look, but not which, choose something definite, with colours, that suits {{char}} and clearly differs from the old. Otherwise never invent anything.
        What was only planned, looked at, offered or refused does not count, and neither does what others wear or look like.
        """;

    /// <summary>What the character looks like after everything that was said.</summary>
    /// <param name="looks">What the character looks like, as written for portraits; may be empty.</param>
    /// <param name="notes">What happened before; only used when the conversation is too long to be read.</param>
    /// <param name="messages">The whole conversation, oldest first.</param>
    /// <param name="known">The look an earlier picture found, if any.</param>
    /// <param name="contextSize">Of the chat model, in tokens.</param>
    /// <exception cref="EngineException">The model failed, or did not finish its answer.</exception>
    public static async Task<KnownLook> FindLookAsync(ILlmEngine engine, SamplerSettings sampler, Character character, string userName, string looks, ConversationNotes notes,
        IReadOnlyList<ChatMessage> messages, KnownLook? known, int contextSize, CancellationToken ct)
    {
        var origin = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', [looks, .. string.IsNullOrWhiteSpace(looks) ? new[] { character.Persona } : [], .. character.Changes]))));
        var look = known?.Origin == origin && known.Count <= messages.Count ? WithoutPortrait(known)
            : await SortLookAsync(engine, sampler, character, userName, looks, ct).ConfigureAwait(false) with { Origin = origin };

        // Before the user has said anything, nothing has happened.
        if (look.Count == messages.Count || !messages.Any(m => m.Role == ChatRole.User))
        {
            return look;
        }

        var most = MostToRead(contextSize);
        var lines = messages.Skip(look.Count).Select(m => Cut(ToLine(character.Name, userName, m), most)).ToList();
        var (from, room) = (lines.Count, MostLookSteps * most);
        while (from > 0 && (room -= lines[from - 1].Length) >= 0)
        {
            from--;
        }

        var before = from > 0 && !notes.IsEmpty ? $"What happened meanwhile: {Cut(notes.ToString(), MostNotesCharacters)}\n\n" : "";
        for (var next = from; next < lines.Count;)
        {
            var part = new List<string>();
            for (var length = 0; next < lines.Count && (part.Count == 0 || length + lines[next].Length <= most); next++)
            {
                part.Add(lines[next]);
                length += lines[next].Length;
            }

            look = await FollowAsync(engine, sampler, character, userName, look, before, part, ct).ConfigureAwait(false);
            before = "";
        }

        return look with { Count = messages.Count };
    }

    private static async Task<KnownLook> FollowAsync(ILlmEngine engine, SamplerSettings sampler, Character character, string userName, KnownLook look, string before, IReadOnlyList<string> lines, CancellationToken ct)
    {
        static string Or(string text) => Clean(text, []) is { Length: > 0 } named ? named : "(nothing)";
        var asked = $"About {{{{char}}}}: {Cut(character.Persona, MostNotesCharacters, keepsEnd: false)}\n\nWhat {{{{char}}}} looked like before:\nperson: {Or(look.Person)}\nclothes: {Or(look.Clothes)}\nmarks: {Or(look.Marks)}\n\n"
            + $"{before}Then this was said:\n{string.Join('\n', lines)}\n\nWhat does {{{{char}}}} look like now?";
        var now = await AskAsync<Now>(engine, [new(ChatRole.System, Fill(NowInstructions, character, userName)), new(ChatRole.User, Fill(asked, character, userName))], NowSchema,
            sampler with { Temperature = 0 }, ct).ConfigureAwait(false);

        // Small models change a word here and there, although nothing has happened.
        return Clean(now.Changed, []).Length == 0 ? look : look with
        {
            Person = FirstNamed(LongestAnswer.TakePhrases(now.Person, MostOfPart), look.Person),
            Clothes = FirstNamed(LongestAnswer.TakePhrases(now.Clothes, MostOfPart), look.Clothes),
            Marks = Clean(now.Marks, []),
        };
    }

    /// <summary>The character's looks after a part of the conversation.</summary>
    private sealed record Now
    {
        /// <summary>Asked for first, so that the other parts follow from it.</summary>
        public string Changed { get; init; } = "";

        /// <summary>Asked for only to keep it out of the clothes: without a place of its own, a dress for a wedding in June was put on at once.</summary>
        public string Later { get; init; } = "";

        public string Person { get; init; } = "";

        public string Clothes { get; init; } = "";

        public string Marks { get; init; } = "";
    }
}
