using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sarunio.Bridge;

/// <summary>What a game says to Sarunio.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Start), "start")]
[JsonDerivedType(typeof(PressTalk), "press")]
[JsonDerivedType(typeof(ReleaseTalk), "release")]
[JsonDerivedType(typeof(Say), "say")]
[JsonDerivedType(typeof(Interrupt), "interrupt")]
[JsonDerivedType(typeof(Abilities), "abilities")]
[JsonDerivedType(typeof(Surroundings), "surroundings")]
[JsonDerivedType(typeof(Happened), "happened")]
[JsonDerivedType(typeof(VoicePlace), "voice")]
public abstract record GameMessage;

/// <summary>
/// The first message. Loading the models then takes a while; see <see cref="Loading"/> and <see cref="Ready"/>. Sent again, the player
/// turns to somebody else: the conversation before ends and is stored, and models that both use stay loaded, so it goes much faster.
/// What Sarunio says until the next <see cref="Ready"/> may still belong to the one before. <see cref="Abilities"/> and
/// <see cref="Surroundings"/> count for one conversation, so send them again.
/// </summary>
/// <param name="Character">Id of the character, which is the name of its folder in Sarunio.</param>
/// <param name="Version">Of these messages: <see cref="BridgeConnection.Version"/>.</param>
/// <param name="IsShort">Answers of about two sentences. Otherwise they are as long as the player has set in Sarunio, which may be long for a game.</param>
public sealed record Start(string Character, int Version, bool IsShort = false) : GameMessage;

/// <summary>The player holds the talk button: a character who speaks stops, and the microphone listens.</summary>
public sealed record PressTalk : GameMessage;

/// <summary>The player lets go of the talk button, and the character answers.</summary>
public sealed record ReleaseTalk : GameMessage;

/// <summary>The player says something in writing.</summary>
public sealed record Say(string Text) : GameMessage;

/// <summary>The character stops talking.</summary>
public sealed record Interrupt : GameMessage;

/// <summary>
/// What the character can do in the game besides talking, when the player asks for it or when it wants to; see
/// <see cref="Act"/>. It does not refuse what is on this list, so leave out what it must not do. Send it right after <see cref="Start"/>, and again only when it changes: each time the character has to read its whole part again.
/// </summary>
/// <param name="Actions">All of them, instead of what was sent before.</param>
public sealed record Abilities(IReadOnlyList<GameAction> Actions) : GameMessage
{
    public const int MostActions = 40;
}

/// <param name="Id">Comes back in <see cref="Act"/>. A word or two in English that say what it is, such as "pond" or "follow".</param>
/// <param name="Text">A request in English, such as "go to the pond" or "follow {{user}}". {{user}} is the player's name, and {{char}} the character's.</param>
public sealed record GameAction(string Id, string Text)
{
    public const int LongestId = 40;
    public const int LongestText = 100;
}

/// <summary>
/// What the character sees and does right now, in a few English sentences to it: "You stand at the pond. {{user}} is next to you."
/// It counts for the next answer, so send it before the player says something, and whenever it changes. It stays until the next one.
/// </summary>
public sealed record Surroundings(string Text) : GameMessage
{
    public const int LongestText = 1000;
}

/// <summary>
/// Something has happened, and the character says something about it: "{{char}} arrives at the pond." It becomes a part of the
/// conversation. After a few times without a word from the player the character only remembers it.
/// </summary>
public sealed record Happened(string Text) : GameMessage
{
    public const int LongestText = 300;
}

/// <summary>
/// From where the player hears the character. Sarunio plays the sound, so the game says how it arrives. Send it whenever it changes,
/// but not more than about 20 times a second. It stays until the next one, and in the beginning the voice is close and in the middle.
/// </summary>
/// <param name="Volume">From 0, not to be heard, to 1, close by.</param>
/// <param name="Side">From -1, all the way to the left, over 0, in front, to 1, all the way to the right.</param>
public sealed record VoicePlace(double Volume, double Side = 0) : GameMessage;

/// <summary>What Sarunio says to a game.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Loading), "loading")]
[JsonDerivedType(typeof(Ready), "ready")]
[JsonDerivedType(typeof(StateChanged), "state")]
[JsonDerivedType(typeof(Words), "words")]
[JsonDerivedType(typeof(WordsRemoved), "removed")]
[JsonDerivedType(typeof(Sentence), "sentence")]
[JsonDerivedType(typeof(Act), "act")]
[JsonDerivedType(typeof(Note), "note")]
[JsonDerivedType(typeof(Problem), "problem")]
public abstract record HostMessage;

/// <summary>What is being loaded, in words for the player.</summary>
public sealed record Loading(string Text) : HostMessage;

/// <summary>The conversation begins, or goes on where it ended last time.</summary>
/// <param name="Name">Of the character.</param>
/// <param name="SpeaksFirst">Nothing was said yet, so the character begins, unless the player is faster.</param>
public sealed record Ready(string Name, bool SpeaksFirst) : HostMessage;

public sealed record StateChanged(TalkState State) : HostMessage;

/// <summary>Somebody said something, or the words with the same id have grown.</summary>
/// <param name="IsComplete">False while the character is still writing or speaking.</param>
public sealed record Words(int Id, bool IsPlayer, string Text, bool IsComplete) : HostMessage;

/// <summary>The character was interrupted before anybody heard a word of it.</summary>
public sealed record WordsRemoved(int Id) : HostMessage;

/// <summary>The character begins to say this sentence out loud. Sarunio plays the sound.</summary>
/// <param name="Seconds">How long it takes, with the pause after it. It ends early when <see cref="StateChanged"/> comes.</param>
/// <param name="Loudness">From 0 to 1, the loudest moment of the sentence; so many values per second as <see cref="LoudnessPerSecond"/>.</param>
/// <param name="Mood">How the character feels, in a few words of its own such as "warm, teasing". Null when it did not say.</param>
/// <param name="IsNarration">A narrator reads it, so the mouth of the character stays closed.</param>
public sealed record Sentence(string Text, double Seconds, float[] Loudness, string? Mood = null, bool IsNarration = false) : HostMessage
{
    public const int LoudnessPerSecond = 30;
}

/// <summary>
/// The character does one of its <see cref="Abilities"/> now. What the player asks for comes before the character answers, and what it wants
/// to do itself comes while it says so. It always comes before nobody talks any more.
/// </summary>
/// <param name="Action">The <see cref="GameAction.Id"/>.</param>
public sealed record Act(string Action) : HostMessage;

/// <summary>Something the player should know. The conversation goes on.</summary>
public sealed record Note(string Text) : HostMessage;

/// <summary>Why there is no conversation, or no more. The last message.</summary>
public sealed record Problem(string Text) : HostMessage;

public enum TalkState
{
    /// <summary>Nobody talks.</summary>
    [JsonStringEnumMemberName("idle")]
    Idle,

    /// <summary>The player talks.</summary>
    [JsonStringEnumMemberName("listening")]
    Listening,

    /// <summary>What the player said is written down.</summary>
    [JsonStringEnumMemberName("transcribing")]
    Transcribing,

    /// <summary>The character thinks of an answer.</summary>
    [JsonStringEnumMemberName("thinking")]
    Thinking,

    /// <summary>The character talks.</summary>
    [JsonStringEnumMemberName("speaking")]
    Speaking,
}

/// <summary>Made when it is built: an engine that loads the code of a game anew, such as Godot, could not let go of it otherwise.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(GameMessage))]
[JsonSerializable(typeof(HostMessage))]
internal sealed partial class MessageJson : JsonSerializerContext;
