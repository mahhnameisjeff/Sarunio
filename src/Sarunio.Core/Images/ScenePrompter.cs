using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sarunio.Core.Characters;
using Sarunio.Core.Content;
using Sarunio.Core.Conversation;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Images;

/// <param name="Prompt">For the image model: about 60 words; more is cut off by many image models.</param>
/// <param name="Shows">What can be seen, in a few plain words, without the framing and the kind of picture.</param>
/// <param name="HasCharacter">The character is in it. Otherwise its portrait must not be used: that would put its face into a picture of a cake.</param>
/// <param name="IsCloseUp">Framed like a portrait, so a portrait can be where drawing starts; see <see cref="FaceKeeping.Apply"/>.</param>
public sealed record SceneDescription(string Prompt, string Shows, bool HasCharacter, bool IsCloseUp);

/// <summary>
/// Lets the chat model describe a moment of the conversation as a picture, in the words image models understand.
/// Not a portrait: the place and what happens come first, the character's looks only keep them recognisable.
/// The text for the portrait also names a place, clothes and an expression, which were true when it was written. Small models
/// copied them into every scene, wherever the conversation had gone. So one question takes that text apart, one follows how
/// the looks have changed since (see <see cref="FindLookAsync"/>), another asks for the moment, and all is put together here.
/// </summary>
public static partial class ScenePrompter
{
    /// <summary>What scenes should not have. Unlike portraits, other people may be in them.</summary>
    public const string NegativePrompt = "text, watermark, signature, frame, speech bubble, blurry, lowres, deformed face, bad anatomy, extra fingers, extra limbs, nudity, cleavage, revealing clothes";

    /// <summary>
    /// The newest messages it reads, in characters: enough for a dozen spoken replies, little enough for any context. Notes are
    /// only written once the context fills up, so before that a place they went to earlier is nowhere but in the messages.
    /// </summary>
    private const int FewestRecentCharacters = 4000;

    /// <summary>With room in the context. More would take too long to read, and a small model would lose the thread.</summary>
    private const int MostRecentCharacters = 12_000;

    /// <summary>What the instructions, the notes and the answer need.</summary>
    private const int OtherTokens = 2000;

    /// <summary>Low, because languages other than English need more tokens for a word.</summary>
    private const int CharactersPerToken = 2;

    private const int MostNotesCharacters = 1500;

    /// <summary>The character may have to keep it in mind for long, so it stays short.</summary>
    private const int MostShownCharacters = 400;

    private const string PortraitStart = "portrait, head and shoulders, ";

    /// <summary>What models write for a part they leave empty; an image model would try to draw it.</summary>
    private static readonly HashSet<string> Nothing = new(["empty", "none", "nobody", "no one", "n/a", "-", "nothing", "none specified", "not specified", "unspecified", "not mentioned"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Longest answers for a part, in characters. The engine stops there, also within a word; see <see cref="Clean"/>.</summary>
    private const int MostOfPart = 200;

    private const int MostOfShot = 80;

    private const int MostOfLooks = 700;

    private const string LookSchema = """
        {
          "type": "object",
          "properties": {
            "framing": { "type": "string", "maxLength": 200 },
            "background": { "type": "string", "maxLength": 200 },
            "expression": { "type": "string", "maxLength": 200 },
            "clothes": { "type": "string", "maxLength": 200 },
            "person": { "type": "string", "maxLength": 200 },
            "style": { "type": "string", "maxLength": 200 }
          },
          "required": ["framing", "background", "expression", "clothes", "person", "style"], "additionalProperties": false
        }
        """;

    private const string LookInstructions = """
        You sort the description of a character into parts, for an image generator. Write JSON with short phrases in English, separated by commas, no full sentences and no names. Keep the words of the description, and put each phrase into one part only.
        - framing: how the picture is framed and taken, such as "portrait", "close-up", "head and shoulders", "from the side", "looking at the viewer" or "studio background". It was for that one picture, so leave it out of all other parts. Else empty.
        - background: the place, the things around them, the time of day and the light.
        - expression: their expression, mood and pose, such as "slight smile".
        - clothes: what they wear.
        - person: what stays the same wherever they are and however they feel: gender, age, build, hair, eyes, skin, distinguishing marks. For a creature, say what it is.
        - style: the kind of picture, such as "natural photo" or "digital painting", never "portrait".
        Where it says nothing about the person, the clothes or the style, choose what fits the character. Leave the background empty when no place is named.
        """;

    private const string ChangedSchema = """
        {
          "type": "object",
          "properties": { "looks": { "type": "string", "maxLength": 700 } },
          "required": ["looks"], "additionalProperties": false
        }
        """;

    private const string ChangedInstructions = """
        You get what a character looks like, and what was changed since. Write as JSON what they look like now: the same phrases in the same order, separated by commas, in English. Replace each phrase that a change is about, for example the hair or the clothes, so that the old one is gone. Keep all other phrases word for word. Leave out changes that cannot be seen, such as how they talk.
        """;

    /// <summary>The place comes first: what is written first guides the rest.</summary>
    private const string Schema = """
        {
          "type": "object",
          "properties": {
            "place": { "type": "string", "maxLength": 200 },
            "action": { "type": "string", "maxLength": 200 },
            "clothes": { "type": "string", "maxLength": 200 },
            "others": { "type": "string", "maxLength": 200 },
            "shot": { "type": "string", "maxLength": 80 }
          },
          "required": ["place", "action", "clothes", "others", "shot"], "additionalProperties": false
        }
        """;

    /// <summary>With wishes. Without them there is nothing to ask for, and small models would fill these parts with something.</summary>
    private const string WishedSchema = """
        {
          "type": "object",
          "properties": {
            "wished": { "type": "string", "maxLength": 200 },
            "withoutCharacter": { "type": "boolean" },
            "place": { "type": "string", "maxLength": 200 },
            "action": { "type": "string", "maxLength": 200 },
            "clothes": { "type": "string", "maxLength": 200 },
            "others": { "type": "string", "maxLength": 200 },
            "shot": { "type": "string", "maxLength": 80 },
            "style": { "type": "string", "maxLength": 120 }
          },
          "required": ["wished", "withoutCharacter", "place", "action", "clothes", "others", "shot", "style"], "additionalProperties": false
        }
        """;

    private const string Instructions = """
        You turn the latest moment of a conversation into a description for an image generator. It is a scene, not a portrait: show where they are and what is happening right now. Write JSON with short phrases in English, separated by commas, no full sentences and no names.
        You get the story in the order in which it happened. The beginning may be long over: when they have gone somewhere else since, or changed, only the latest counts, and nothing of the earlier place is left.
        - place: where they are after the last message, the things around, the time of day and the light.
        - action: what {{char}} is doing at this moment, their pose and expression, from the newest messages.
        - clothes: what {{char}} wears now, copied word for word from below, unless the wishes ask for something else. Never invent other clothes because of the place, and leave out what is covered, such as a shirt under a coat.
        - others: other people or creatures that are visibly there, described by looks, never by name; {{user}} only when the conversation or the wishes put them in view, else empty. Nobody is the viewer.
        - shot: the framing, usually "wide shot" or "medium shot, full body" so that the place shows. A close-up only when the user's wishes ask for it.
        Only things one can see, nothing that happened earlier. People are always dressed, and nothing sexual is shown.
        """;

    /// <summary>Goes after <see cref="Instructions"/> when there are wishes.</summary>
    private const string WishedInstructions = """

        The user has wishes for the picture. They count more than everything else, so let nothing in the other parts contradict them.
        - wished: everything the wishes ask to see, complete and with its colours: things, animals, clothes, weather, light. Leave out the framing, which belongs in shot. Do not repeat it in the other parts.
        - shot: when the wishes say how much is seen, or from where, such as "full body", "from behind" or "from above", exactly that.
        - withoutCharacter: true only when the wishes ask for a picture in which {{char}} is not to be seen, else false.
        - style: the kind of picture, such as "pencil drawing", only when the wishes name one, else empty.
        """;

    /// <summary>Goes after <see cref="WishedInstructions"/>, and changes what a scene is.</summary>
    private const string SentInstructions = """

        This time it is not a scene but a picture that {{char}} sends to {{user}} because {{user}} asked for one. Show only what was asked for, as {{char}} would take or draw it:
        - For a photo of {{char}}, the shot is a "selfie, medium close-up" or a photo that fits, and {{char}} looks at the camera.
        - For anything else, such as a place, a thing or a drawing, withoutCharacter is true unless {{char}} belongs in it, action and place describe that thing, and the shot fits it.
        """;

    /// <param name="look">What the character looks like now; see <see cref="FindLookAsync"/>.</param>
    /// <param name="notes">What happened before the recent messages; may be empty.</param>
    /// <param name="recent">The conversation so far, oldest first; only the newest messages are read.</param>
    /// <param name="wishes">What the user wants in the picture, such as "at night" or "close-up"; may be empty.</param>
    /// <param name="aboutUser">What the user wrote about themselves, for when they are in the picture; may be empty.</param>
    /// <param name="contextSize">Of the chat model, in tokens. With more room, more messages are read.</param>
    /// <param name="isSent">The character sends it to the user, who asked for it; the wishes then say what was asked.</param>
    /// <exception cref="EngineException">The model failed, or did not finish its answer.</exception>
    public static async Task<SceneDescription> WriteAsync(ILlmEngine engine, SamplerSettings sampler, Character character, string userName,
        KnownLook look, ConversationNotes notes, IReadOnlyList<ChatMessage> recent, string wishes, int contextSize, CancellationToken ct, string aboutUser = "", bool isSent = false)
    {
        ContentRules.CheckPicture(wishes);
        var hasWishes = isSent || !string.IsNullOrWhiteSpace(wishes);
        var scene = await AskAsync<Scene>(engine, BuildRequest(character, userName, look, notes, recent, wishes, contextSize, aboutUser, isSent), hasWishes ? WishedSchema : Schema,
            sampler with { Temperature = Math.Min(sampler.Temperature, 0.7) }, ct).ConfigureAwait(false);

        // Whoever asks a character for a photo means any picture, so one that is painted stays painted.
        string Named(string part) => isSent ? Keep(part, p => AnyPicture().Replace(p, "")) : part;

        var said = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var shot = Clean(scene.Shot, said, MostOfShot);
        var wished = Clean(Named(LongestAnswer.TakePhrases(scene.Wished, MostOfPart)), said);
        var clothes = scene.WithoutCharacter ? "" : Clean(FirstNamed(scene.Clothes, look.Clothes), said);
        var person = scene.WithoutCharacter ? "" : Join(Clean(look.Person, [.. said]), clothes, Clean(look.Marks, said));
        var action = Clean(scene.Action, said);
        var others = Clean(string.Join(',', scene.Others.Split(',').Where(p => !Nobody().IsMatch(p))), said);

        // The place of the portrait is only for a moment that names none. A wished place is among the wishes, and must not get another one beside it.
        var place = Clean(scene.WithoutCharacter || wished.Length > 0 ? scene.Place : FirstNamed(scene.Place, look.Background), said);
        var happens = Join(action, others, place);
        if (Join(wished, happens).Length == 0)
        {
            throw NotFinished(null);
        }

        // Models leave a wished kind of picture among the wishes now and then. What the character said is no wish.
        var style = FirstNamed(Named(scene.Style), NamesPicture(isSent ? "" : wishes, wished, Named(scene.Shot)) ? "" : FirstNamed(look.Style, scene.Style));

        // Image models follow the first words most, and what the user asked for must not get lost.
        var prompt = Join(shot, wished, person, happens, Clean(style, said));

        // With the name, so the character recognises itself. When it gets long, what happens matters more than what it knows of itself.
        string Show(string looks) => Join(looks.Length > 0 ? $"{character.Name} ({looks})" : "", wished, happens);
        var shows = Show(person);
        if (shows.Length > MostShownCharacters)
        {
            shows = Show(clothes);
        }

        return new SceneDescription(prompt, Cut(shows, MostShownCharacters, keepsEnd: false), !scene.WithoutCharacter, IsCloseUp(scene.Shot) && !OtherSide().IsMatch(wished));
    }

    /// <summary>What the character looks like in the portrait, part by part, with what the user has changed out of character.</summary>
    private static async Task<KnownLook> SortLookAsync(ILlmEngine engine, SamplerSettings sampler, Character character, string userName, string looks, CancellationToken ct)
    {
        // Sorting needs no imagination. Asked to apply the changes in the same step, small models kept the old hair beside the new.
        var exact = sampler with { Temperature = 0 };
        if (character.Changes.Count > 0 && !string.IsNullOrWhiteSpace(looks))
        {
            var changed = await AskAsync<Changed>(engine, BuildChangedRequest(character, userName, looks), ChangedSchema, exact, ct).ConfigureAwait(false);
            looks = FirstNamed(LongestAnswer.TakePhrases(changed.Looks, MostOfLooks), looks);
        }

        return WithoutPortrait(await AskAsync<KnownLook>(engine, BuildLookRequest(character, userName, looks), LookSchema, exact, ct).ConfigureAwait(false));
    }

    private static async Task<T> AskAsync<T>(ILlmEngine engine, IReadOnlyList<ChatMessage> request, string schema, SamplerSettings sampler, CancellationToken ct)
    {
        var json = await engine.WriteJsonAsync(request, schema, sampler with { MaxReplyTokens = 500, RepeatPenalty = 1, Dry = 0 }, ct).ConfigureAwait(false);
        try
        {
            return JsonStore.Deserialize<T>(json);
        }
        catch (JsonException e)
        {
            throw NotFinished(e);
        }
    }

    private static EngineException NotFinished(Exception? e) =>
        new("The chat model did not finish describing the scene. Try again.", e) { Plain = "What is happening could not be described. Try again." };

    /// <summary>
    /// Whether a shot shows about as much of a person as a portrait does, and the same side. "Medium close-up" does, "full body
    /// portrait" and "close-up from behind" do not.
    /// </summary>
    public static bool IsCloseUp(string shot) => CloseShot().IsMatch(shot) && !FarShot().IsMatch(shot) && !OtherSide().IsMatch(shot);

    [GeneratedRegex(@"\b(?:close[- ]?up|portrait|head[- ]?shot|head and shoulders|bust|selfie)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CloseShot();

    [GeneratedRegex(@"\b(?:full[- ]?(?:body|length|figure)|whole body|head to toe|wide|long shot|far|distan(?:t|ce)|knees?|waist)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FarShot();

    [GeneratedRegex(@"\b(?:from (?:the )?(?:behind|back|side)(?=\s*(?:[,.;]|\z))|(?:back|rear|side|profile) view|side profile|in profile|over[- ]the[- ]shoulder (?:shot|view)|back of (?:the |her |his |their )?head)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherSide();

    private static string FirstNamed(string first, string second) => Clean(first, []).Length > 0 ? first : second;

    private static string Join(params string[] parts) => string.Join(", ", parts.Where(p => p.Length > 0));

    /// <summary>Leaves out what says nothing, what was said before, and the word in which the engine stopped at the longest answer.</summary>
    /// <param name="said">The phrases so far; the new ones are added.</param>
    /// <param name="most">The longest answer the engine could give.</param>
    private static string Clean(string part, HashSet<string> said, int most = MostOfPart)
    {
        part = LongestAnswer.TakePhrases(part, most);
        return string.Join(", ", Split(part).Where(p => !Nothing.Contains(p) && said.Add(p)));
    }

    private static IEnumerable<string> Split(string part) => part.Split(',').Select(p => Same().Replace(p.Trim().TrimEnd('.'), "")).Where(p => p.Length > 0);

    /// <summary>"Same as before" says nothing to an image model, alone or in front of what it is.</summary>
    [GeneratedRegex(@"\A(?:(?:still )?(?:the )?same(?: clothes)?(?: as (?:before|at the beginning|earlier))?|unchanged)(?::\s*|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Same();

    /// <summary>Small models explain that nobody else is there; an image model would draw the words.</summary>
    [GeneratedRegex(@"\A\W*(?:nobody|no[- ]one|none|nothing|no others?|empty)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Nobody();

    /// <summary>Without the framing, which was written for a portrait and would turn the scene into one.</summary>
    private static string WithoutFraming(string looks)
    {
        looks = looks.Trim();
        return looks.StartsWith(PortraitStart, StringComparison.OrdinalIgnoreCase) ? looks[PortraitStart.Length..] : looks;
    }

    /// <summary>Applies what the user has changed out of character, such as "{{char}} has short hair", to the text for the portrait.</summary>
    internal static IReadOnlyList<ChatMessage> BuildChangedRequest(Character character, string userName, string looks) =>
    [
        new(ChatRole.System, ChangedInstructions),
        new(ChatRole.User, Fill($"Looks of {{{{char}}}}: {WithoutFraming(looks)}\n\nChanged since:\n{string.Join('\n', character.Changes.Select(c => "- " + c))}", character, userName)),
    ];

    /// <summary>Takes the text for the portrait apart, or the description of the character when there is none.</summary>
    internal static IReadOnlyList<ChatMessage> BuildLookRequest(Character character, string userName, string looks)
    {
        looks = WithoutFraming(looks);
        return
        [
            new(ChatRole.System, LookInstructions),
            new(ChatRole.User, Fill(looks.Length > 0 ? $"Looks of {{{{char}}}}: {looks}" : $"About {{{{char}}}}: {Cut(character.Persona, MostNotesCharacters, keepsEnd: false)}{PortraitPrompter.DescribeChanges(character)}", character, userName)),
        ];
    }

    private static string Fill(string text, Character character, string userName) =>
        text.Replace("{{char}}", character.Name, StringComparison.OrdinalIgnoreCase).Replace("{{user}}", userName, StringComparison.OrdinalIgnoreCase);

    /// <summary>What the chat model is asked, without the conversation's own instructions: it only has to see.</summary>
    /// <param name="look">What the character looks like now. The place in the portrait is for characters without a scenario.</param>
    internal static IReadOnlyList<ChatMessage> BuildRequest(Character character, string userName, KnownLook look, ConversationNotes notes, IReadOnlyList<ChatMessage> recent, string wishes,
        int contextSize, string aboutUser = "", bool isSent = false)
    {
        var request = new StringBuilder();
        request.Append($"{{{{char}}}} is {character.Name}. {{{{user}}}} is {userName}.\n");
        if (character.KnowsAboutUser && !string.IsNullOrWhiteSpace(aboutUser))
        {
            request.Append($"{{{{user}}}} about themselves, only for their looks if they are in the picture: \"{aboutUser.Trim().ReplaceLineEndings(" ")}\"\n");
        }

        var beginning = FirstNamed(character.Scenario, look.Background);
        if (!string.IsNullOrWhiteSpace(beginning))
        {
            request.Append($"\nHow it began, before all messages: {Cut(beginning, MostNotesCharacters, keepsEnd: false)}\n");
        }

        if (!notes.IsEmpty)
        {
            request.Append($"\nWhat happened after that: {Cut(notes.ToString(), MostNotesCharacters)}\n");
        }

        if (notes.FindPlace(character.Scenario) is { Length: > 0 } place)
        {
            request.Append($"\nWhere they were then: {place}\n");
        }

        if (character.Changes.Count > 0)
        {
            request.Append(PortraitPrompter.DescribeChanges(character)).Append('\n');
        }

        request.Append("\nThe newest messages, the last one is now:\n")
            .Append(DescribeRecent(character.Name, userName, recent, MostToRead(contextSize)));

        // Late, so that it counts more than old clothes that were spoken of.
        if (Join(Clean(look.Clothes, []), Clean(look.Marks, [])) is { Length: > 0 } seen)
        {
            request.Append($"\nWhat {{{{char}}}} wears now: {seen}\n");
        }

        var hasWishes = isSent || !string.IsNullOrWhiteSpace(wishes);
        if (hasWishes)
        {
            request.Append($"\nThe user's wishes for the picture: {wishes.Trim()}\n");
        }

        request.Append("\nDescribe the moment of the last message. Where are they now?");
        return
        [
            new(ChatRole.System, Fill(Instructions + (hasWishes ? WishedInstructions : "") + (isSent ? SentInstructions : ""), character, userName)),
            new(ChatRole.User, Fill(request.ToString(), character, userName)),
        ];
    }

    /// <summary>How much of a conversation goes into one question, in characters.</summary>
    private static int MostToRead(int contextSize) => Math.Clamp((contextSize - OtherTokens) * CharactersPerToken, FewestRecentCharacters, MostRecentCharacters);

    /// <summary>A message as a line of a script, with the tone of voice left out: it cannot be seen.</summary>
    private static string ToLine(string characterName, string userName, ChatMessage message)
    {
        var text = message.Role == ChatRole.Assistant ? ReplyMood.Remove(message.Text) : message.Text;
        return Happening.ToLine(message.Role == ChatRole.User ? userName : message.By?.Name ?? characterName, message with { Text = text.Trim().ReplaceLineEndings(" ") });
    }

    /// <summary>The newest messages that fit.</summary>
    private static string DescribeRecent(string characterName, string userName, IReadOnlyList<ChatMessage> recent, int most)
    {
        var lines = new List<string>();
        var length = 0;
        foreach (var message in recent.Reverse())
        {
            var line = ToLine(characterName, userName, message);
            if (lines.Count > 0 && length + line.Length > most)
            {
                break;
            }

            line = Cut(line, most);
            lines.Insert(0, line);
            length += line.Length;
        }

        return lines.Count == 0 ? "(Nothing has been said yet.)\n" : string.Join('\n', lines) + "\n";
    }

    /// <param name="keepsEnd">For what grows at the end, where the newest part is. Descriptions keep their start.</param>
    private static string Cut(string text, int most, bool keepsEnd = true) =>
        text.Length <= most ? text.Trim() : keepsEnd ? "…" + text[^most..].Trim() : text[..most].Trim() + "…";

    private sealed record Changed
    {
        public string Looks { get; init; } = "";
    }

    /// <summary>What the conversation says about this moment.</summary>
    private sealed record Scene
    {
        public string Shot { get; init; } = "";

        public string Wished { get; init; } = "";

        public string Action { get; init; } = "";

        public string Clothes { get; init; } = "";

        public string Others { get; init; } = "";

        public string Place { get; init; } = "";

        public string Style { get; init; } = "";

        /// <summary>Only asked with wishes. Asked the other way round, whether the character is seen, small models often said no.</summary>
        public bool WithoutCharacter { get; init; }
    }
}
