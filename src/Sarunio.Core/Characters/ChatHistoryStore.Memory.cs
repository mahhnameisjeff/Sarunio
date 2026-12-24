using Microsoft.Data.Sqlite;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Characters;

/// <summary>A conversation the character has not learned from yet.</summary>
/// <param name="From">So many of its messages were learned from before.</param>
/// <param name="NotedFacts">Facts from the notes about the part that comes before the messages.</param>
/// <param name="FirstMessage">Position of the first message.</param>
/// <param name="Known">What the character remembers now.</param>
/// <param name="Felt">How the character feels about the user now.</param>
public sealed record UnlearnedConversation(
    long Id, int From, IReadOnlyList<string> NotedFacts, int FirstMessage, IReadOnlyList<ChatMessage> Messages, IReadOnlyList<string> Known,
    Relationship Felt)
{
    /// <summary>What the user wants the character never to forget, so it need not be learned again.</summary>
    public IReadOnlyList<string> Pinned { get; init; } = [];

    /// <summary>Others were there too; see <see cref="Scene"/>.</summary>
    public bool IsScene { get; init; }
}

/// <content>What characters remember from one conversation to the next; see <see cref="LastingMemory"/>.</content>
public sealed partial class ChatHistoryStore
{
    private const string MemoryTables = """
        CREATE TABLE IF NOT EXISTS memories (
            character_id TEXT PRIMARY KEY,
            facts TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS pinned_memories (
            character_id TEXT PRIMARY KEY,
            facts TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS relationships (
            character_id TEXT PRIMARY KEY,
            level INTEGER NOT NULL,
            feeling TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS learned (
            conversation_id INTEGER PRIMARY KEY REFERENCES conversations (id) ON DELETE CASCADE,
            message_count INTEGER NOT NULL);
        """;

    private const string Learnt = "memories";

    private const string Pinned = "pinned_memories";

    /// <returns>The facts the character learned as they are stored, oldest first.</returns>
    public Task<IReadOnlyList<string>> LoadMemoryAsync(string characterId, CancellationToken ct = default) =>
        RunAsync(connection => ReadMemory(connection, characterId), ct);

    /// <returns>The facts the user wants the character never to forget, oldest first. They are not among the learned ones.</returns>
    public Task<IReadOnlyList<string>> LoadPinnedAsync(string characterId, CancellationToken ct = default) =>
        RunAsync(connection => ReadMemory(connection, characterId, Pinned), ct);

    /// <summary>
    /// Pins a fact, which learning then never merges, changes or drops, or lets it go back to the learned ones. A fact the
    /// character did not know yet is added.
    /// </summary>
    public Task SetPinnedAsync(string characterId, string fact, bool isPinned, CancellationToken ct = default) => RunAsync(connection =>
    {
        OverwriteDeleted(connection);
        using var change = connection.BeginTransaction();
        var (from, to) = isPinned ? (Learnt, Pinned) : (Pinned, Learnt);
        WriteMemory(connection, characterId, [.. ReadMemory(connection, characterId, from).Where(f => f != fact)], from);
        if (ReadMemory(connection, characterId, to) is var known && !known.Contains(fact))
        {
            WriteMemory(connection, characterId, [.. known, fact], to);
        }

        change.Commit();
        return true;
    }, ct);

    /// <summary>How the character feels about the user; <see cref="Relationship.None"/> when they never met.</summary>
    public Task<Relationship> LoadRelationshipAsync(string characterId, CancellationToken ct = default) =>
        RunAsync(connection => ReadRelationship(connection, characterId), ct);

    /// <summary>A change by the user, which counts more than what is being learned meanwhile.</summary>
    public Task ChangeRelationshipAsync(string characterId, Relationship relationship, CancellationToken ct = default) => RunAsync(connection =>
    {
        OverwriteDeleted(connection);
        WriteRelationship(connection, characterId, relationship);
        return true;
    }, ct);

    /// <summary>How much all characters together remember.</summary>
    public Task<(int Facts, int Characters)> CountMemoriesAsync(CancellationToken ct = default) => RunAsync(connection =>
    {
        using var count = Command(connection, """
            SELECT character_id, facts FROM memories
            UNION ALL SELECT character_id, facts FROM pinned_memories
            UNION ALL SELECT character_id, '[]' FROM relationships
            """);
        using var rows = count.ExecuteReader();
        var facts = 0;
        var characters = new HashSet<string>(StringComparer.Ordinal);
        while (rows.Read())
        {
            characters.Add(rows.GetString(0));
            facts += JsonStore.Deserialize<List<string>>(rows.GetString(1)).Count;
        }

        return (facts, characters.Count);
    }, ct);

    /// <summary>One change by the user. Only this fact is touched, because the character may be learning others meanwhile.</summary>
    /// <param name="old">The stored fact to change; null adds one.</param>
    /// <param name="replacement">Null removes the fact.</param>
    public Task ChangeMemoryAsync(string characterId, string? old, string? replacement, CancellationToken ct = default) => RunAsync(connection =>
    {
        OverwriteDeleted(connection);
        using var change = connection.BeginTransaction();
        var table = old is not null && ReadMemory(connection, characterId, Pinned).Contains(old) ? Pinned : Learnt;
        var facts = ReadMemory(connection, characterId, table).ToList();
        var index = old is null ? -1 : facts.IndexOf(old);
        if (index >= 0)
        {
            facts.RemoveAt(index);
            DeleteMeaning(connection, characterId, FactKind, old!);
        }

        if (replacement is not null)
        {
            facts.Insert(index >= 0 ? index : facts.Count, replacement);
        }

        WriteMemory(connection, characterId, facts, table);
        change.Commit();
        return true;
    }, ct);

    /// <summary>Forgets what was learned, and what was pinned. Nothing said up to now is learned again; the conversations themselves stay.</summary>
    /// <param name="characterId">Null for every character, also deleted ones.</param>
    public Task ClearMemoryAsync(string? characterId, CancellationToken ct = default) => RunAsync(connection =>
    {
        OverwriteDeleted(connection);
        using var change = connection.BeginTransaction();
        using var clear = Command(connection, """
            DELETE FROM memories WHERE $character IS NULL OR character_id = $character;
            DELETE FROM pinned_memories WHERE $character IS NULL OR character_id = $character;
            DELETE FROM relationships WHERE $character IS NULL OR character_id = $character;
            INSERT OR REPLACE INTO learned (conversation_id, message_count)
            SELECT m.conversation_id, MAX(m.position) + 1 FROM messages m JOIN conversations c ON c.id = m.conversation_id
            WHERE $character IS NULL OR c.character_id = $character
            GROUP BY m.conversation_id;
            INSERT OR REPLACE INTO learned_in_scenes (conversation_id, character_id, message_count)
            SELECT s.conversation_id, s.character_id, (SELECT MAX(position) + 1 FROM messages WHERE conversation_id = s.conversation_id) FROM speakers s
            WHERE $character IS NULL OR s.character_id = $character
            GROUP BY s.conversation_id, s.character_id;
            """, ("$character", (object?)characterId ?? DBNull.Value));
        clear.ExecuteNonQuery();
        Forget(connection, characterId);
        change.Commit();
        return true;
    }, ct);

    /// <summary>
    /// The oldest conversation in which the user said something the character has not learned from yet: its own ones, and
    /// scenes in which it said something too.
    /// </summary>
    /// <param name="exceptId">The conversation that goes on: the character still knows that one word for word.</param>
    /// <returns>Null when there is none.</returns>
    public Task<UnlearnedConversation?> FindUnlearnedAsync(string characterId, long exceptId, CancellationToken ct = default) => RunAsync(connection =>
    {
        using var find = Command(connection, """
            WITH own AS (
                SELECT c.id, c.notes, c.summarized_count, COALESCE(l.message_count, 0) AS learned, 0 AS is_scene
                FROM conversations c LEFT JOIN learned l ON l.conversation_id = c.id WHERE c.character_id = $character
                UNION ALL
                SELECT c.id, c.notes, c.summarized_count, COALESCE(l.message_count, 0), 1
                FROM conversations c LEFT JOIN learned_in_scenes l ON l.conversation_id = c.id AND l.character_id = $character
                WHERE c.id IN (SELECT conversation_id FROM speakers WHERE character_id = $character))
            SELECT id, notes, summarized_count, learned, is_scene FROM own
            WHERE id <> $except AND EXISTS (SELECT 1 FROM messages WHERE conversation_id = own.id AND role = 'user' AND position >= own.learned)
            ORDER BY id LIMIT 1
            """, ("$character", characterId), ("$except", exceptId));
        using var found = find.ExecuteReader();
        if (!found.Read())
        {
            return null;
        }

        var (id, summarized, from) = (found.GetInt64(0), found.GetInt32(2), found.GetInt32(3));

        // The notes hold the facts of the older part already, so nobody has to read all of it again.
        var noted = from < summarized && found.GetString(1) is { Length: > 0 } notes ? JsonStore.Deserialize<ConversationNotes>(notes).Facts : [];
        var first = Math.Max(from, summarized);
        return new UnlearnedConversation(
            id, from, noted, first, ReadMessages(connection, id, first), ReadMemory(connection, characterId), ReadRelationship(connection, characterId))
        {
            Pinned = ReadMemory(connection, characterId, Pinned),
            IsScene = found.GetInt32(4) == 1,
        };
    }, ct);

    /// <summary>Stores what the character learned from a part of a conversation.</summary>
    /// <param name="conversation">What <see cref="FindUnlearnedAsync"/> returned.</param>
    /// <param name="messageCount">So many of its messages are learned from now.</param>
    /// <returns>False when the user changed or cleared the memory meanwhile. Then nothing is stored, because the user's change counts.</returns>
    public Task<bool> SaveLearnedAsync(string characterId, UnlearnedConversation conversation, int messageCount, LastingMemory.Learned learned,
        CancellationToken ct = default) => RunAsync(connection =>
    {
        using var change = connection.BeginTransaction();
        using var check = Command(connection, conversation.IsScene
            ? "SELECT COALESCE((SELECT message_count FROM learned_in_scenes WHERE conversation_id = c.id AND character_id = $character), 0) FROM conversations c WHERE c.id = $id"
            : "SELECT COALESCE((SELECT message_count FROM learned WHERE conversation_id = c.id), 0) FROM conversations c WHERE c.id = $id",
            ("$id", conversation.Id), ("$character", characterId));
        if (check.ExecuteScalar() is not long from || from != conversation.From || !ReadMemory(connection, characterId).SequenceEqual(conversation.Known)
            || ReadRelationship(connection, characterId) != conversation.Felt)
        {
            return false;
        }

        WriteMemory(connection, characterId, learned.Facts);
        WriteRelationship(connection, characterId, learned.Relationship);
        if (conversation.IsScene)
        {
            MarkLearnedInScene(connection, conversation.Id, characterId, messageCount);
        }
        else
        {
            MarkLearned(connection, conversation.Id, messageCount);
        }

        change.Commit();
        return true;
    }, ct);

    /// <summary>For characters that do not remember: what was said while that was so is never learned or recalled later either.</summary>
    public Task SkipLearningAsync(long conversationId, int messageCount, CancellationToken ct = default) => RunAsync(connection =>
    {
        MarkLearned(connection, conversationId, messageCount);
        MarkForgotten(connection, conversationId, messageCount);
        return true;
    }, ct);

    private static void MarkForgotten(SqliteConnection connection, long conversationId, int messageCount)
    {
        using var forget = Command(connection, """
            INSERT INTO forgotten (conversation_id, message_count) VALUES ($id, $count)
            ON CONFLICT (conversation_id) DO UPDATE SET message_count = MAX(message_count, excluded.message_count);
            DELETE FROM passages WHERE conversation_id = $id AND first_message < $count;
            """, ("$id", conversationId), ("$count", messageCount));
        forget.ExecuteNonQuery();
    }

    private static void MarkLearned(SqliteConnection connection, long conversationId, int messageCount)
    {
        using var mark = Command(connection, "INSERT OR REPLACE INTO learned (conversation_id, message_count) VALUES ($id, $count)",
            ("$id", conversationId), ("$count", messageCount));
        mark.ExecuteNonQuery();
    }

    /// <param name="table"><see cref="Learnt"/> or <see cref="Pinned"/>.</param>
    private static IReadOnlyList<string> ReadMemory(SqliteConnection connection, string characterId, string table = Learnt)
    {
        using var read = Command(connection, $"SELECT facts FROM {table} WHERE character_id = $character", ("$character", characterId));
        return read.ExecuteScalar() is string facts ? JsonStore.Deserialize<List<string>>(facts) : [];
    }

    private static void WriteMemory(SqliteConnection connection, string characterId, IReadOnlyList<string> facts, string table = Learnt)
    {
        using var write = facts.Count == 0
            ? Command(connection, $"DELETE FROM {table} WHERE character_id = $character", ("$character", characterId))
            : Command(connection, $"INSERT OR REPLACE INTO {table} (character_id, facts) VALUES ($character, $facts)",
                ("$character", characterId), ("$facts", JsonStore.Serialize(facts)));
        write.ExecuteNonQuery();
    }

    private static Relationship ReadRelationship(SqliteConnection connection, string characterId)
    {
        using var read = Command(connection, "SELECT level, feeling FROM relationships WHERE character_id = $character", ("$character", characterId));
        using var row = read.ExecuteReader();
        return row.Read() ? Relationship.Of(row.GetInt32(0), row.GetString(1)) : Relationship.None;
    }

    private static void WriteRelationship(SqliteConnection connection, string characterId, Relationship relationship)
    {
        using var write = relationship.IsNone
            ? Command(connection, "DELETE FROM relationships WHERE character_id = $character", ("$character", characterId))
            : Command(connection, "INSERT OR REPLACE INTO relationships (character_id, level, feeling) VALUES ($character, $level, $feeling)",
                ("$character", characterId), ("$level", relationship.Level), ("$feeling", relationship.Feeling));
        write.ExecuteNonQuery();
    }

    /// <summary>Otherwise deleted words would stay readable in the unused parts of the file. Call it before a transaction.</summary>
    private static void OverwriteDeleted(SqliteConnection connection)
    {
        using var overwrite = Command(connection, "PRAGMA secure_delete = ON");
        overwrite.ExecuteNonQuery();
    }
}
