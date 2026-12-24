using System.Text.Json;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Characters;

/// <summary>
/// What is between a character and the user: every conversation the two had alone, and what the character remembers. A
/// <see cref="CharacterPack"/> takes it along when the user wants that.
/// </summary>
public sealed record CharacterPast
{
    /// <summary>What the user was called there. The notes hold that name too.</summary>
    public string UserName { get; init; } = "";

    /// <summary>What the character learned about the user, as it is stored.</summary>
    public IReadOnlyList<string> Memory { get; init; } = [];

    /// <summary>What the user wants the character never to forget, as it is stored.</summary>
    public IReadOnlyList<string> Pinned { get; init; } = [];

    public Relationship Relationship { get; init; } = Relationship.None;

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<PastConversation> Conversations { get; init; } = [];

    /// <summary>
    /// Reads what <see cref="JsonStore"/> wrote. The file may come from a stranger or be damaged, so whatever the rest of the app
    /// relies on is put right: nothing points outside its conversation, and nothing was said in the future.
    /// </summary>
    /// <exception cref="JsonException">It is something else.</exception>
    internal static CharacterPast Read(ReadOnlySpan<byte> json, DateTimeOffset now)
    {
        var past = JsonStore.DeserializeStrictly<CharacterPast>(json);
        return past with
        {
            Memory = Facts(past.Memory),
            Pinned = Facts(past.Pinned),
            Relationship = Relationship.Of(past.Relationship.Level, past.Relationship.Feeling),
            Conversations = [.. Present(past.Conversations).Select(c => c.Check(now)).Where(c => c.Messages.Count > 0 || c.IsCurrent)],
        };
    }

    /// <summary>Lists can hold null, whatever their type says.</summary>
    internal static IEnumerable<T> Present<T>(IEnumerable<T> items)
        where T : class => items.Where(i => i is not null);

    internal static IReadOnlyList<string> Texts(IEnumerable<string> texts) => [.. Present(texts).Where(t => !string.IsNullOrWhiteSpace(t))];

    /// <summary>What is remembered is one line each, and nothing twice.</summary>
    private static IReadOnlyList<string> Facts(IEnumerable<string> facts) => [.. Texts(facts).Select(f => f.ReplaceLineEndings(" ")).Distinct()];
}

/// <summary>One conversation in a <see cref="CharacterPast"/>, without the number it has in the database.</summary>
public sealed record PastConversation
{
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>The character goes on with this one.</summary>
    public bool IsCurrent { get; init; }

    public IReadOnlyList<PastMessage> Messages { get; init; } = [];

    /// <summary>See <see cref="SavedConversation.Notes"/>.</summary>
    public ConversationNotes Notes { get; init; } = new();

    /// <summary>So many messages are in the notes.</summary>
    public int SummarizedCount { get; init; }

    /// <summary>The character has learned from so many messages.</summary>
    public int LearnedCount { get; init; }

    /// <summary>So many messages are never recalled again.</summary>
    public int ForgottenCount { get; init; }

    /// <summary>See <see cref="SavedConversation.Directions"/>.</summary>
    public IReadOnlyList<string> Directions { get; init; } = [];

    /// <summary>See <see cref="SavedConversation.Look"/>.</summary>
    public KnownLook? Look { get; init; }

    /// <summary>In the order they were drawn.</summary>
    public IReadOnlyList<SavedPicture> Pictures { get; init; } = [];

    internal PastConversation Check(DateTimeOffset now)
    {
        DateTimeOffset NotLater(DateTimeOffset time) => time > now ? now : time;
        IReadOnlyList<PastMessage> messages = [.. CharacterPast.Present(Messages).Select(m => m with { SaidAt = NotLater(m.SaidAt) })];
        int Count(int count) => Math.Clamp(count, 0, messages.Count);
        int? Position(int? position) => position is { } p && p >= 0 && p < messages.Count ? p : null;
        return this with
        {
            StartedAt = NotLater(StartedAt),
            Messages = messages,
            Notes = Notes with { Facts = CharacterPast.Texts(Notes.Facts), Events = CharacterPast.Texts(Notes.Events) },
            SummarizedCount = Count(SummarizedCount),
            LearnedCount = Count(LearnedCount),
            ForgottenCount = Count(ForgottenCount),
            Directions = [.. CharacterPast.Texts(Directions).TakeLast(Conversation.OutOfCharacter.MostDirections)],
            Look = Look is { Count: >= 0 } look && look.Count <= messages.Count ? look : null,
            Pictures =
            [
                .. CharacterPast.Present(Pictures).DistinctBy(p => p.FileName)
                    .Select(p => p with { Position = Count(p.Position), SeenAt = Position(p.SeenAt), SentWith = Position(p.SentWith) }),
            ],
        };
    }
}

/// <param name="Role">Anybody but the user is the character.</param>
public sealed record PastMessage(ChatRole Role, string Text, DateTimeOffset SaidAt);
