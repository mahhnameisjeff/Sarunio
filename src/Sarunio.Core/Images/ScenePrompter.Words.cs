using System.Text.RegularExpressions;
using Sarunio.Core.Characters;
using Sarunio.Core.Content;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Images;

/// <summary>
/// Pictures that are not of this moment: "old photo of you", "blood", "a cat". Whoever asks for them says it in a few words,
/// so the chat model thinks up the rest.
/// </summary>
public static partial class ScenePrompter
{
    private const int MostOfAction = 260;

    private const int MostOfPerson = 300;

    /// <summary>Of a persona or a scenario, to tell the period by.</summary>
    private const int MostWorldCharacters = 1000;

    private const string PeriodSchema = """
        {
          "type": "object",
          "properties": { "period": { "type": "string", "maxLength": 80 } },
          "required": ["period"], "additionalProperties": false
        }
        """;

    private const string PeriodInstructions = """
        Say in at most eight words in which period and kind of world a story plays, for example "Rome, first century" or "present day, large city". Go by the clothes and things that are named. Name no room, no person and no job. Write JSON in English.
        """;

    /// <summary>The subject comes first: what is written first guides the rest.</summary>
    private const string WordsSchema = """
        {
          "type": "object",
          "properties": {
            "subject": { "type": "string", "maxLength": 200 },
            "kind": { "type": "string", "maxLength": 200 },
            "shot": { "type": "string", "maxLength": 80 },
            "hasCharacter": { "type": "boolean" },
            "hasUser": { "type": "boolean" },
            "action": { "type": "string", "maxLength": 260 },
            "character": { "type": "string", "maxLength": 300 },
            "user": { "type": "string", "maxLength": 200 },
            "others": { "type": "string", "maxLength": 200 },
            "place": { "type": "string", "maxLength": 200 },
            "light": { "type": "string", "maxLength": 200 }
          },
          "required": ["subject", "kind", "shot", "hasCharacter", "hasUser", "action", "character", "user", "others", "place", "light"], "additionalProperties": false
        }
        """;

    private const string WordsInstructions = """
        The user wants a picture and says it in a few basic words, because they do not know how to describe pictures. You turn these words into a full description for an image generator. Write JSON with short phrases in English, separated by commas, no full sentences and no names. Describe only what is to be seen, never what is missing. Take the words literally: blood is blood, not wine or paint. Never make them milder or turn them into something else, with one exception: people are always dressed, and nothing sexual is shown.
        First find out what the words are about. That is the subject: it is large and clear in the picture, and everything else is chosen to go with it. What the user leaves open, you choose, concrete and interesting, not the most ordinary thing.
        "You", "she", "he" and {{char}}'s name mean {{char}}; "I" and "me" mean {{user}}; "we" and "us" mean both.
        - subject: what the words ask for, as one sees it, with its colours and details.
        - kind: only when the words name a kind of picture, such as an old photo, a drawing or a painting: what such a thing looks like, its colours, its wear and its age. Else empty.
        - shot: the framing that shows the subject best, in at most six words. A person is seen at least from the knees up, so that the clothes and the place show, unless the words ask for a face or a close-up.
        - hasCharacter: true when the words mean {{char}}, or when a mood or an event is asked for that needs a person. False when they ask only for a thing, an animal or a place.
        - hasUser: true only when the words mean {{user}}.
        - action: what happens, with pose, hands, face and mood. It shows the subject at its strongest moment.
        - character: only when seen: {{char}}'s body, hair and face from the looks below, and clothes that you choose for this picture, each piece by its name and colour. An old photo shows them younger, on a day worth remembering, in the clothes of that day.
        - user: only when seen: how {{user}} looks, clearly another person than {{char}}.
        - others: other people, animals or things that belong to the subject, else empty.
        - place: where it is, with a few things around. Choose the place where the subject is most at home, in the period named below.
        - light: the light, the time of day and the weather.
        """;

    /// <summary>Makes a whole picture of a few plain words. The conversation stays out of it.</summary>
    /// <param name="looks">What the character looks like, as written for portraits; may be empty.</param>
    /// <param name="words">What the user wants to see.</param>
    /// <param name="aboutUser">What the user wrote about themselves, for when they are in the picture; may be empty.</param>
    /// <exception cref="EngineException">The model failed, or did not finish its answer.</exception>
    public static async Task<SceneDescription> WriteFromWordsAsync(ILlmEngine engine, SamplerSettings sampler, Character character, string userName, string looks, string words, CancellationToken ct,
        string aboutUser = "")
    {
        ContentRules.CheckPicture(words);
        var look = await SortLookAsync(engine, sampler, character, userName, looks, ct).ConfigureAwait(false);
        var world = await AskAsync<World>(engine, BuildPeriodRequest(character, userName, look), PeriodSchema, sampler with { Temperature = 0 }, ct).ConfigureAwait(false);
        var picture = await AskAsync<Imagined>(engine, BuildWordsRequest(character, userName, look, world.Period, words, aboutUser), WordsSchema,
            sampler with { Temperature = Math.Min(sampler.Temperature, 0.7) }, ct).ConfigureAwait(false);

        var said = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kind = CleanSeen(picture.Kind, said);
        var shot = CleanSeen(picture.Shot, said, MostOfShot);
        var subject = CleanSeen(picture.Subject, said);
        var action = CleanSeen(picture.Action, said, MostOfAction);
        var person = picture.HasCharacter ? CleanSeen(FirstNamed(picture.Character, look.Person), said, MostOfPerson) : "";
        var user = picture.HasUser ? CleanSeen(picture.User, said) : "";
        var others = CleanSeen(picture.Others, said);
        var place = CleanSeen(picture.Place, said);
        if (Join(subject, action, person).Length == 0)
        {
            throw NotFinished(null);
        }

        // The portrait's own style would make a painting of an old photo.
        var prompt = Join(kind, shot, subject, person, action, person.Length > 0 && user.Length > 0 ? "beside a second person: " + user : user, others, place, CleanSeen(picture.Light, said),
            kind.Length > 0 || NamesPicture(words, picture.Subject, picture.Shot) ? "" : Clean(look.Style, said));

        // Who is in it comes early: after a long list of scratches and stains, the character did not recognise itself.
        string Show(string looks) => Join(kind.Split(',')[0], picture.HasCharacter ? looks.Length > 0 ? $"{character.Name} ({looks})" : character.Name : "", picture.HasUser ? userName : "", action, subject, others, place);
        var shows = Show(person);
        return new SceneDescription(prompt, Cut(shows.Length > MostShownCharacters ? Show("") : shows, MostShownCharacters, keepsEnd: false), picture.HasCharacter, IsCloseUp(picture.Shot));
    }

    /// <summary>For users who write for image models themselves: their words, as they are.</summary>
    /// <exception cref="EngineException">The picture would be explicit.</exception>
    public static SceneDescription UseWords(string words)
    {
        words = words.Trim();
        ContentRules.CheckPicture(words);
        return new SceneDescription(words, Cut(words, MostShownCharacters, keepsEnd: false), HasCharacter: true, IsCloseUp(words));
    }

    /// <summary>
    /// The scenario goes only into this question. When the model that thinks up the picture saw it, every picture was there.
    /// </summary>
    private static IReadOnlyList<ChatMessage> BuildPeriodRequest(Character character, string userName, KnownLook look)
    {
        // Clothes and things tell the period best: a tavern and a debt may be of any time.
        var seen = Join(Clean(look.Clothes, []), Clean(look.Background, []));
        string[] parts = [character.Persona, character.Scenario, seen.Length > 0 ? $"What one sees there: {seen}" : "", string.Join('\n', character.Lore.Select(l => l.Text))];
        var world = string.Join('\n', parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => Cut(p, MostWorldCharacters, keepsEnd: false)));
        return [new(ChatRole.System, PeriodInstructions), new(ChatRole.User, Fill(world, character, userName))];
    }

    private static IReadOnlyList<ChatMessage> BuildWordsRequest(Character character, string userName, KnownLook look, string period, string words, string aboutUser)
    {
        var user = character.KnowsAboutUser && !string.IsNullOrWhiteSpace(aboutUser) ? $"\"{aboutUser.Trim().ReplaceLineEndings(" ")}\"" : "not known";
        return
        [
            new(ChatRole.System, Fill(WordsInstructions, character, userName)),
            new(ChatRole.User, Fill($"Period: {FirstNamed(period, "present day")}\nLooks of {{{{char}}}}: {look.Person}\nLooks of {{{{user}}}}: {user}\n\nThe user asks for this picture: \"{words.Trim().ReplaceLineEndings(" ")}\"", character, userName)),
        ];
    }

    /// <summary>As <see cref="Clean"/>, and without what is said not to be there: an image model draws the cat of "no cat in sight".</summary>
    private static string CleanSeen(string part, HashSet<string> said, int most = MostOfPart) =>
        Clean(string.Join(',', LongestAnswer.TakePhrases(part, most).Split(',', ';').Where(p => !Absent().IsMatch(p))), said, int.MaxValue);

    [GeneratedRegex(@"\A\W*(?:no|not|nobody|none|nothing|nowhere)\b|\b(?:not|no longer) (?:visible|present|seen|shown|in (?:the )?(?:frame|picture|sight|view))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Absent();

    private sealed record World
    {
        public string Period { get; init; } = "";
    }

    /// <summary>A picture that the chat model thought up, part by part.</summary>
    private sealed record Imagined
    {
        public string Subject { get; init; } = "";

        public string Kind { get; init; } = "";

        public string Shot { get; init; } = "";

        public bool HasCharacter { get; init; }

        public bool HasUser { get; init; }

        public string Action { get; init; } = "";

        public string Character { get; init; } = "";

        public string User { get; init; } = "";

        public string Others { get; init; } = "";

        public string Place { get; init; } = "";

        public string Light { get; init; } = "";
    }
}
