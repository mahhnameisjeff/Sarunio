using System.Text;
using Sarunio.Core.Characters;
using Sarunio.Core.Speech;

namespace Sarunio.Core.Llm;

/// <summary>Turns a character and the conversation so far into the messages a chat model gets.</summary>
public static class PromptBuilder
{
    /// <summary>
    /// Stands in for the user's first turn when the character speaks first. Many chat templates refuse a
    /// conversation that starts with the assistant.
    /// </summary>
    private const string OpeningTurn = "(The scene begins.)";

    /// <summary>The same when older messages were left out.</summary>
    private const string ContinuingTurn = "(The conversation goes on.)";

    /// <param name="history">Everything said so far, oldest first, including the greeting and the user's latest words.</param>
    public static IReadOnlyList<ChatMessage> Build(Character character, IReadOnlyList<ChatMessage> history, string userName)
    {
        var lore = new ActiveLore(character);
        foreach (var message in history)
        {
            lore.Add(message.Text);
        }

        return Build(BuildInstructions(character, userName, lore.GetTexts(), ""), history, isContinued: false);
    }

    /// <param name="recent">The messages the model gets word for word, oldest first.</param>
    /// <param name="isContinued">True when there were others before them.</param>
    public static IReadOnlyList<ChatMessage> Build(string instructions, IReadOnlyList<ChatMessage> recent, bool isContinued)
    {
        var messages = new List<ChatMessage> { new(ChatRole.System, instructions) };
        if (recent.Count > 0 && recent[0].Role == ChatRole.Assistant)
        {
            messages.Add(new ChatMessage(ChatRole.User, isContinued ? ContinuingTurn : OpeningTurn));
        }

        foreach (var said in recent.Where(m => !string.IsNullOrWhiteSpace(m.Text)))
        {
            // In a scene, the way the model is to write it.
            var message = said.By is { } by ? said with { Text = $"{by.Name}: {said.Text}", By = null } : said;

            // Templates also expect the roles to alternate, which an interrupted reply would break.
            if (messages[^1].Role == message.Role)
            {
                messages[^1] = messages[^1] with { Text = $"{messages[^1].Text}\n{message.Text}" };
            }
            else
            {
                messages.Add(message);
            }
        }

        return messages;
    }

    /// <summary>Asks the character to speak first. Stands in for the user's turn and is not kept.</summary>
    public static ChatMessage Opening(Character character, string userName, bool remembers)
    {
        var text = "(The scene begins, and {{user}} is there. Speak first: one or two short sentences that fit the scene and who you are."
            + (remembers ? " You have met {{user}} before. Let it show, if it fits, with at most one thing you remember." : "")
            + (string.IsNullOrWhiteSpace(character.Greeting) ? "" : $" For example, but in your own new words: {character.Greeting.Trim()}") + ")";
        return new ChatMessage(ChatRole.User, FillNames(text, character, userName));
    }

    /// <summary>
    /// Tells the character that the user took a picture, but not what it shows, because a small model talks about
    /// whatever it knows, also when it is asked not to. It goes before the user's words.
    /// </summary>
    /// <param name="isEarlier">Taken before the messages the model gets word for word.</param>
    public static string PictureTaken(Character character, string userName, bool isEarlier) => FillNames(
        (isEarlier ? "(Earlier {{user}} took a picture, and you noticed. " : "({{user}} has just taken a picture of this moment, and you noticed. ")
        + "You have not seen the picture, so you cannot know how it turned out. If it fits, you may ask to see it.)", character, userName);

    /// <summary>Tells the character what is in the picture, once the user has let it look.</summary>
    /// <param name="shows">What is in the picture, in a few words.</param>
    /// <param name="isEarlier">Shown before the messages the model gets word for word.</param>
    public static string PictureShown(Character character, string userName, string shows, bool isEarlier) => FillNames(
        (isEarlier ? "(Earlier {{user}} took a picture and let you see it." : "({{user}} lets you see the picture that was taken.") + $" It shows: {shows})", character, userName);

    /// <summary>
    /// Shows the character a picture that is not of the conversation, such as an old photo. Told that it was just taken, a
    /// character asked the user to put the camera away.
    /// </summary>
    /// <param name="shows">What is in the picture, in a few words.</param>
    /// <param name="isEarlier">Shown before the messages the model gets word for word.</param>
    public static string OtherPictureShown(Character character, string userName, string shows, bool isEarlier) => FillNames(
        (isEarlier ? "(Earlier {{user}} showed you a picture that was not made then, but at another time. You saw on it: " : "({{user}} shows you a picture. It was not made now, but at another time. You see on it: ")
        + (shows.Contains(character.Name, StringComparison.OrdinalIgnoreCase) ? shows.TrimEnd('…') + ". {{char}} in it is you.)" : shows + ")"), character, userName);

    /// <summary>Reminds the character of a picture it sent to the user, and of what is in it.</summary>
    /// <param name="isEarlier">Sent before the messages the model gets word for word.</param>
    public static string PictureSent(Character character, string userName, string shows, bool isEarlier) => FillNames(
        (isEarlier ? "(Earlier {{user}} asked you for a picture and you sent one." : "({{user}} now has the picture you sent.") + $" It shows: {shows})", character, userName);

    /// <summary>
    /// Says where they are now, when that is no longer the scene in the instructions; see <see cref="Conversation.PlaceTracker"/>.
    /// It goes right before the user's words and is not kept: further up, or as a general reminder, it did not help.
    /// </summary>
    /// <param name="names">Everybody who is there.</param>
    public static string PlaceNow(string names, string place) => $"(Where {names} are now: {place}.)";

    /// <summary>What a game shows around the character right now. It goes where <see cref="PlaceNow"/> would, for the same reasons.</summary>
    public static string SurroundingsNow(Character character, string userName, string surroundings) => FillNames($"(What you see and do right now: {surroundings.Trim()})", character, userName);

    /// <summary>
    /// Tells the character what happens, which nobody says; see <see cref="Conversation.Happening"/>. It takes the place of
    /// the user's words, always in the same way, so what the engine has read stays valid.
    /// </summary>
    public static string Happens(string what, string userName) => $"(This happens now. {userName} tells it, but does not say it out loud: {what})";

    /// <summary>
    /// Goes after <see cref="Happens"/> while the character is to react, and is not kept. Whoever sees a glass fall may just
    /// catch it, also a character that otherwise only speaks.
    /// </summary>
    public static string Reaction(Character character) => FillNames(
        "(React to it as {{char}}. Often a short action is enough, and nothing has to be said. When words fit better, say something, or do both. "
        + "An action stands inside single asterisks, for example *catches the glass*.)", character, "");

    /// <summary>The same in a game, which shows what the character does. Described actions would be something else than what is seen.</summary>
    public static string ReactionInWords(Character character) => FillNames("(React to it as {{char}} with one or two short spoken sentences.)", character, "");

    /// <summary>Goes after a request that the character fulfils already, and is not kept. What it says then fits what is seen.</summary>
    /// <param name="action">See <see cref="Conversation.CharacterAction.Text"/>.</param>
    public static string DoesIt(Character character, string userName, string action) => FillNames(
        $"(You do what {{{{user}}}} wants, and have just begun: {action.Trim()}. Say something short that fits, in your own way. You may grumble about it, but do not refuse it.)", character, userName);

    /// <summary>Goes after the user's words when no request was found in them, and is not kept. Characters liked to run off in the middle of a conversation.</summary>
    public static string MayDo(Character character, string userName) => FillNames(
        "(When {{user}} asks for something from the list of what you can do here, you say that you do it now. When {{user}} only talks, just answer, and do not go anywhere else.)", character, userName);

    /// <summary>
    /// Stands between two messages of the only character, when the user said nothing after the first. Always the same words,
    /// so what the engine has read stays valid, and the model sees that it was quiet.
    /// </summary>
    public static string Silence(string userName) => $"({userName} says nothing.)";

    /// <summary>Goes after <see cref="Silence"/> while the character is to go on by itself, and is not kept.</summary>
    public static string GoesOn(Character character, string userName) => FillNames(
        "(Go on by yourself as {{char}}. Say something new that fits the moment: tell more, bring up something else, or ask {{user}} a question. Do not repeat what was said.)", character, userName);

    /// <summary>For a character that narrates only now and then, when it just did. It is not kept; see <see cref="Conversation.PlainAnswers"/>.</summary>
    public static string PlainAnswer(Character character) => FillNames("(This time write only the words {{char}} speaks, and describe nothing.)", character, "");

    /// <summary>The character's first words as they were written, or null when there are none.</summary>
    public static ChatMessage? Greeting(Character character, string userName) => string.IsNullOrWhiteSpace(character.Greeting)
        ? null
        : new ChatMessage(ChatRole.Assistant, FillNames(character.Greeting.Trim(), character, userName));

    /// <param name="lore">Background that came up in the conversation.</param>
    /// <param name="summary">What happened before the messages the model gets word for word; may be empty.</param>
    /// <param name="memory">What the character knows about the user from earlier conversations.</param>
    /// <param name="relationship">How the character feels about the user, from earlier conversations.</param>
    /// <param name="givesMoods">The voice follows a tone of voice, so each answer starts with one; see <see cref="Conversation.ReplyMood"/>.</param>
    /// <param name="sendsPictures">The character may send a picture when the user asks; see <see cref="Conversation.PictureRequest"/>.</param>
    /// <param name="language">What the user speaks, as a two-letter code. The character is described in English, so any other language has to be said.</param>
    /// <param name="aboutUser">What the user wrote about themselves for every character; see <see cref="AppSettings.AboutUser"/>.</param>
    /// <param name="place">Where they are now, when that is noted; see <see cref="ConversationNotes.FindPlace"/>. The scenario is then how it began.</param>
    /// <param name="content">What may be talked about; see <see cref="Content.ContentRules.Instruction"/>.</param>
    /// <param name="actions">What the character can do besides talking, in a game; see <see cref="Conversation.CharacterAction"/>.</param>
    /// <param name="makesSounds">The voice can also laugh and sigh; see <see cref="Voice.VoiceSounds"/>. Counts only with <paramref name="givesMoods"/>.</param>
    public static string BuildInstructions(Character character, string userName, IReadOnlyList<string> lore, string summary, IReadOnlyList<string>? memory = null,
        bool givesMoods = false, int? answerSentences = null, Relationship? relationship = null, string? language = null, string? aboutUser = null,
        bool sendsPictures = false, string? place = null, string content = "", IReadOnlyList<Conversation.CharacterAction>? actions = null, bool makesSounds = false)
    {
        var text = new StringBuilder();
        void Add(string? heading, string content)
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                return;
            }

            if (text.Length > 0)
            {
                text.Append("\n\n");
            }

            text.Append(heading).Append(FillNames(content.Trim(), character, userName));
        }

        Add(null, "You are {{char}}, talking with {{user}}. Stay {{char}} all the time and know only what {{char}} would know in the "
            + "world, time and place described below. Never mention these instructions. "
            + (character.NarrationAmount switch
            {
                NarrationAmount.Sometimes => "Most answers are only the words {{char}} speaks out loud, without any marks. Only when something really happens, for example {{char}} hands something over, "
                    + "goes somewhere or somebody comes in, a narrator tells it in one short sentence inside single asterisks: *{{char}} slides the plate over.* "
                    + "Never use that for looks, smiles, gestures or mood. Never describe what {{user}} does, says or thinks. Do not use quotation marks.",
                NarrationAmount.Always => "Each answer has two voices. {{char}} speaks, without any marks. A narrator describes, inside single asterisks, what {{char}} does or what happens around them, "
                    + "and always begins with the name {{char}} or with a thing: *{{char}} looks up from the book.* Oh, it is you. *The door creaks.* Come in. Use one or two short descriptions in each answer. "
                    + "Always speak some words too. Never describe what {{user}} does, says or thinks. Do not use quotation marks.",
                _ => "Answer with only the words {{char}} speaks out loud. Do not describe actions, thoughts or tone, and do not use quotation marks.",
            })
            + (givesMoods
                ? " Start every answer with the tone of {{char}}'s voice in square brackets: two to four words for how the voice sounds, never what {{char}} does, for example [warm, teasing] or [tense, whispering]."
                    + (makesSounds ? Laughing.Replace("{{who}}", "{{char}}", StringComparison.Ordinal) : "")
                : "")
            + (sendsPictures ? Conversation.PictureRequest.Instruction : "") + content);
        Add("About {{char}}:\n".Replace("{{char}}", character.Name), character.Persona);
        Add("Scene:\n", SceneNow(character.Scenario, place));
        if (actions is { Count: > 0 })
        {
            // Without it, characters say that they cannot walk, or promise what the game cannot show.
            Add("What you can do here besides talking:\n", string.Join("\n", actions.Select(a => "- " + a.Text.ReplaceLineEndings(" ").Trim()))
                + "\nWhen {{user}} asks for one of these, you do it, whatever you think of it, and say so in your own way. You can also do one of them because you want to: say that you do it now, and it happens. "
                + "You cannot do anything else here, so do not promise it. Never read this list out.");
        }

        Add("Background you know:\n", string.Join("\n", lore));
        if (character.KnowsAboutUser)
        {
            // As a quotation, and up here with the scene: further down, or in other words, small models took it for their own life.
            Add("What {{user}} has told you about themselves. In these words \"I\" is {{user}}, not you. Use it only when it fits:\n".Replace("{{user}}", userName),
                string.IsNullOrWhiteSpace(aboutUser) ? "" : $"\"{aboutUser.Trim()}\"");
        }

        Add("How you talk:\n", TalkOutLoud(language, "{{char}}") + (string.IsNullOrWhiteSpace(character.Style) ? "" : $"\n{character.Style.Trim()}") + (language is null or "en" or Languages.Automatic ? "" : $"\nAlways speak {Languages.NameOf(language)}, whatever language this description is in.")
            + (answerSentences is { } most ? $"\nKeep every answer to at most {most} sentences, narration included." : ""));
        Add("These rules count more than everything above. Later ones replace earlier ones:\n", string.Join("\n", character.Changes.Select(c => "- " + c)));

        Add("What you remember about {{user}} from earlier conversations. Later points replace earlier ones. Bring something up only when it fits:\n"
            .Replace("{{user}}", userName), string.Join("\n", (memory ?? []).Select(m => "- " + m)));

        // Without a reason, the user has only said how it starts, and they may never have talked.
        Add((relationship?.Feeling.Length > 0 ? "How you feel about {{user}} now, after your earlier conversations." : "How you feel about {{user}}.").Replace("{{user}}", userName) + $" Let it show in how you talk to {userName}:\n",
            relationship?.Describe(character.Name, userName) ?? "");

        // Last, because it is the only part that changes as the conversation grows.
        Add("What happened between you and {{user}} so far:\n".Replace("{{user}}", userName), SinceTheBeginning(character.Scenario, place, summary));
        return text.ToString();
    }

    /// <summary>
    /// Chat models write like a letter unless they are told not to. In 32 answers of a 9B each, sentences went from 15 to 10
    /// words and what was said sounded less like an explanation. The character's own way of talking comes after it.
    /// </summary>
    private static string TalkOutLoud(string? language, string who) =>
        $"Talk out loud, don't write: {(language is null or "en" or Languages.Automatic ? "use \"don't\", \"it's\" and \"you're\", " : "")}mix short sentences with longer ones, and now and then say only a few words. "
        + $"React to what {{{{user}}}} just said, as {who} would. No advice and no explaining of feelings unless {{{{user}}}} asks. Not every answer ends with a question.";

    /// <summary>With this, a 9B laughed or sighed in 4 of 32 answers.</summary>
    private const string Laughing = " Where {{who}} really laughs or sighs out loud, write [laughs] or [sighs] in front of the words that follow it, for example: [amused] Oh no. [laughs] You did what? "
        + "Do that only where a person would. Most answers have no laugh and no sigh.";

    /// <summary>
    /// Only one place is called the scene. With the scenario there, models talked about it long after they had left it, and
    /// saying that it may be over did not help.
    /// </summary>
    private static string SceneNow(string scenario, string? place) => string.IsNullOrWhiteSpace(place) ? scenario : place;

    private static string SinceTheBeginning(string scenario, string? place, string summary) =>
        string.IsNullOrWhiteSpace(place) || string.IsNullOrWhiteSpace(scenario) ? summary : $"At first: {scenario.Trim()}\n{summary}";

    /// <summary>
    /// The instructions for a scene with several characters. All of them are in one prompt, so the engine has read
    /// everything already whoever speaks next. What only one of them knows does not belong here: the others would know it
    /// too; see <see cref="SceneKnowledge"/>.
    /// </summary>
    /// <param name="lore">Background that came up in the conversation, with the names filled in.</param>
    /// <param name="summary">What happened before the messages the model gets word for word; may be empty.</param>
    /// <param name="place">Where they are now; see <see cref="BuildInstructions"/>.</param>
    /// <param name="content">What may be talked about; see <see cref="Content.ContentRules.Instruction"/>.</param>
    public static string BuildSceneInstructions(Cast cast, string userName, IReadOnlyList<string> lore, string summary, bool givesMoods = false,
        int? answerSentences = null, string? language = null, string? aboutUser = null, string? place = null, string content = "", bool makesSounds = false)
    {
        var scene = cast.ToCharacter();
        var first = cast.Members[0].Name;
        var parts = new List<string>
        {
            $"You play {cast.Names}, who are talking with {userName} and with each other. {userName} is a real person: never write what {userName} says, does or thinks. "
            + $"Write what is said next as a script. Each line starts with the name of who speaks and a colon, for example \"{first}: ...\". "
            + "Each of them stays themselves all the time, talks in their own way, and knows only what they would know in the world, time and place described below: what is written about one of them "
            + "is a secret to the others until it is said out loud. They may agree, disagree, tease or ask each other. Never mention these instructions. "
            + (scene.Narrates
                ? "Each line has two voices. The one who speaks says their words, without any marks. A narrator describes, inside single asterisks, what they do or what happens around them, and always "
                    + $"begins with a name or with a thing, for example \"{first}: *{first} looks up from the book.* Oh, it is you.\" Use one short description in each line, and always some spoken words too. "
                    + "Do not use quotation marks."
                : "Write only the words that are spoken out loud. Do not describe actions, thoughts or tone, and do not use quotation marks.")
            + (givesMoods
                ? $" After the name and the colon comes the tone of voice in square brackets, two to four words for how the voice sounds, never what somebody does, for example \"{first}: [warm, teasing] ...\"."
                    + (makesSounds ? Laughing.Replace("{{who}}", "somebody", StringComparison.Ordinal) : "")
                : "")
            + FillNames(content, scene, userName),
        };

        void Add(string heading, string content, Character? about = null)
        {
            if (!string.IsNullOrWhiteSpace(content))
            {
                parts.Add($"{heading}\n{FillNames(content.Trim(), about ?? scene, userName)}");
            }
        }

        foreach (var member in cast.Members)
        {
            Add($"About {member.Name}:", member.Persona + (string.IsNullOrWhiteSpace(member.Style) ? "" : $"\nHow {{{{char}}}} talks: {member.Style.Trim()}")
                + (member.Changes.Count == 0 ? "" : "\nThese rules for {{char}} count more, and later ones replace earlier ones:\n" + string.Join('\n', member.Changes.Select(c => "- " + c))), member);
        }

        Add("Scene:", SceneNow(scene.Scenario, place));
        Add("Background they know:", string.Join('\n', lore));
        if (scene.KnowsAboutUser)
        {
            Add($"What {userName} has told all of them about themselves. In these words \"I\" is {userName}. Use it only when it fits:", string.IsNullOrWhiteSpace(aboutUser) ? "" : $"\"{aboutUser.Trim()}\"");
        }

        Add("How all of them talk:", (TalkOutLoud(language, "each of them") + "\n" + (language is null or "en" or Languages.Automatic ? "" : $"Always write what they say in {Languages.NameOf(language)}, whatever language this description is in.\n")
            + (answerSentences is { } most ? $"Keep every line to at most {most} sentences, narration included." : "")).Trim());

        // Last, because it is the only part that changes as the conversation grows.
        Add("What happened so far:", SinceTheBeginning(scene.Scenario, place, summary));
        return string.Join("\n\n", parts);
    }

    /// <summary>
    /// What one character in a scene knows about the user and the others do not. It goes before the user's words, and only
    /// when this character is about to speak. Standing so close to what is asked, it easily comes up in every answer: with
    /// "brings it up only when it fits" the 9B did so in 15 of 20 answers that had nothing to do with it, and with these
    /// words in 3. The price is that it is left out now and then when the user does ask, in about one of four.
    /// </summary>
    /// <returns>Empty when there is nothing.</returns>
    public static string SceneKnowledge(Character member, string userName, IReadOnlyList<string> memory, Relationship relationship)
    {
        var known = string.Join(' ', memory.Append(relationship.Describe(member.Name, userName)).Select(m => m.Trim()).Where(m => m.Length > 0).Select(m => m[^1] is '.' or '!' or '?' or '"' ? m : m + "."));
        return known.Length == 0 ? "" : FillNames($"(In the back of {{{{char}}}}'s mind, unknown to the others: {known} None of it has to be mentioned, unless {{{{user}}}} asks about it.)", member, userName);
    }

    /// <summary>Says who speaks now, in a scene. It goes after the user's words and is not kept.</summary>
    /// <param name="speakers">See <see cref="Conversation.SceneTurns"/>.</param>
    /// <param name="isAnswer">The user has said something; otherwise they talk among themselves.</param>
    /// <param name="isReaction">The user has told what happens instead; see <see cref="Happens"/>.</param>
    public static string SceneTurn(IReadOnlyList<Character> speakers, string userName, bool isAnswer, bool isReaction = false)
    {
        var names = speakers.Select(s => s.Name).ToList();
        var first = isReaction ? $"{names[0]} reacts to what just happened, with words, with an action inside single asterisks, or with both." : isAnswer ? $"{names[0]} answers {userName}." : $"{names[0]} speaks first.";
        return names.Count switch
        {
            1 => $"({first} Write only the line of {names[0]}.)",
            2 => $"({first} Then {names[1]} adds something short, to {names[0]} or to {userName}. Write only these two lines, first {names[0]}, then {names[1]}.)",
            _ => $"({first} Then {Cast.Join(names[1..])} each add something short. Write only these {names.Count} lines, one for each of them, in this order.)",
        };
    }

    /// <summary>Stands in for the user's turn when they go on among themselves, and is not kept.</summary>
    /// <param name="isOpening">Nothing has been said yet.</param>
    public static string SceneGoesOn(string userName, bool isOpening) => isOpening
        ? $"(The scene begins, and {userName} is there.)"
        : $"({userName} says nothing and listens. The others go on talking with each other.)";

    internal static string FillNames(string text, Character character, string userName) => text
        .Replace("{{char}}", character.Name, StringComparison.OrdinalIgnoreCase)
        .Replace("{{user}}", userName, StringComparison.OrdinalIgnoreCase);
}
