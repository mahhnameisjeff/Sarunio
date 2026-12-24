using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using Sarunio.Core.Recall;

namespace Sarunio.Core.Characters;

/// <summary>A passage of an earlier conversation, with its vector when one was made by the model in use.</summary>
/// <param name="SaidAt">When its first message was said; null when that is not known.</param>
public sealed record StoredPassage(long ConversationId, Passage Passage, DateTimeOffset? SaidAt, float[]? Vector);

/// <summary>What a character can recall by meaning, as it is stored.</summary>
/// <param name="Passages">From every conversation but the one that goes on.</param>
/// <param name="Facts">Vectors of lasting facts, by their text.</param>
/// <param name="Lore">Vectors of lore, by its text.</param>
public sealed record StoredRecall(IReadOnlyList<StoredPassage> Passages, IReadOnlyDictionary<string, float[]> Facts, IReadOnlyDictionary<string, float[]> Lore)
{
    /// <summary>In the conversation that goes on, messages before this position are forgotten and never recalled.</summary>
    public int CurrentForgottenCount { get; init; }
}

/// <content>Vectors for remembering by meaning; see <see cref="RecallIndex"/>.</content>
public sealed partial class ChatHistoryStore
{
    public const string FactKind = "fact";
    public const string LoreKind = "lore";

    private const string RecallTables = """
        CREATE TABLE IF NOT EXISTS passages (
            conversation_id INTEGER NOT NULL REFERENCES conversations (id) ON DELETE CASCADE,
            first_message INTEGER NOT NULL,
            message_count INTEGER NOT NULL,
            model TEXT NOT NULL,
            vector BLOB NOT NULL,
            PRIMARY KEY (conversation_id, first_message)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS meaning_vectors (
            character_id TEXT NOT NULL,
            kind TEXT NOT NULL,
            text TEXT NOT NULL,
            model TEXT NOT NULL,
            vector BLOB NOT NULL,
            PRIMARY KEY (character_id, kind, text)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS forgotten (
            conversation_id INTEGER PRIMARY KEY REFERENCES conversations (id) ON DELETE CASCADE,
            message_count INTEGER NOT NULL);
        """;

    /// <summary>Everything the character could recall, with the vectors <paramref name="model"/> made.</summary>
    /// <param name="currentId">The conversation that goes on; its passages come from what is said in it.</param>
    public Task<StoredRecall> LoadRecallAsync(string characterId, long currentId, string model, string userName, string characterName, CancellationToken ct = default) =>
        RunAsync(connection =>
        {
            var vectors = new Dictionary<(long, int), (int Count, float[] Vector)>();
            using (var read = Command(connection, """
                SELECT p.conversation_id, p.first_message, p.message_count, p.vector FROM passages p JOIN conversations c ON c.id = p.conversation_id
                WHERE c.character_id = $character AND p.model = $model
                """, ("$character", characterId), ("$model", model)))
            using (var rows = read.ExecuteReader())
            {
                while (rows.Read())
                {
                    vectors[(rows.GetInt64(0), rows.GetInt32(1))] = (rows.GetInt32(2), ToVector((byte[])rows[3]));
                }
            }

            var conversations = new List<(long Id, int Forgotten)>();
            using (var list = Command(connection, """
                SELECT c.id, COALESCE(f.message_count, 0) FROM conversations c LEFT JOIN forgotten f ON f.conversation_id = c.id
                WHERE c.character_id = $character ORDER BY c.id
                """, ("$character", characterId)))
            using (var rows = list.ExecuteReader())
            {
                while (rows.Read())
                {
                    conversations.Add((rows.GetInt64(0), rows.GetInt32(1)));
                }
            }

            var passages = new List<StoredPassage>();
            foreach (var (id, forgotten) in conversations.Where(c => c.Id != currentId))
            {
                var messages = ReadMessages(connection, id, forgotten);
                var times = ReadTimes(connection, id).Skip(forgotten).ToList();
                foreach (var passage in Passages.Cut(messages, userName, characterName, includeOpen: true, offset: forgotten))
                {
                    var vector = vectors.TryGetValue((id, passage.FirstMessage), out var stored) && stored.Count == passage.MessageCount ? stored.Vector : null;
                    var index = passage.FirstMessage - forgotten;
                    passages.Add(new StoredPassage(id, passage, index < times.Count ? times[index] : null, vector));
                }
            }

            return new StoredRecall(passages, ReadMeaning(connection, characterId, FactKind, model), ReadMeaning(connection, characterId, LoreKind, model))
            {
                CurrentForgottenCount = conversations.FirstOrDefault(c => c.Id == currentId).Forgotten,
            };
        }, ct);

    /// <summary>Keeps vectors of passages. One that was stored for the same start before is replaced.</summary>
    public Task SavePassageVectorsAsync(long conversationId, IReadOnlyList<(Passage Passage, float[] Vector)> vectors, string model, CancellationToken ct = default) =>
        RunAsync(connection =>
        {
            using var change = connection.BeginTransaction();
            foreach (var (passage, vector) in vectors)
            {
                // A conversation that was deleted or cut meanwhile gets none.
                using var save = Command(connection, """
                    INSERT OR REPLACE INTO passages (conversation_id, first_message, message_count, model, vector)
                    SELECT $id, $first, $count, $model, $vector
                    WHERE (SELECT COUNT(*) FROM messages WHERE conversation_id = $id AND position >= $first AND position < $first + $count) = $count
                        AND $first >= COALESCE((SELECT message_count FROM forgotten WHERE conversation_id = $id), 0)
                    """, ("$id", conversationId), ("$first", passage.FirstMessage), ("$count", passage.MessageCount), ("$model", model), ("$vector", ToBytes(vector)));
                save.ExecuteNonQuery();
            }

            change.Commit();
            return true;
        }, ct);

    /// <summary>Keeps vectors of facts or lore, and forgets those of texts that are no longer there.</summary>
    /// <param name="kind"><see cref="FactKind"/> or <see cref="LoreKind"/>.</param>
    /// <param name="current">All texts of this kind there are now.</param>
    public Task SaveMeaningVectorsAsync(string characterId, string kind, IReadOnlyList<(string Text, float[] Vector)> vectors, IReadOnlyCollection<string> current,
        string model, CancellationToken ct = default) => RunAsync(connection =>
        {
            OverwriteDeleted(connection);
            using var change = connection.BeginTransaction();
            var stale = new List<string>();
            using (var list = Command(connection, "SELECT text FROM meaning_vectors WHERE character_id = $character AND kind = $kind", ("$character", characterId), ("$kind", kind)))
            using (var rows = list.ExecuteReader())
            {
                while (rows.Read())
                {
                    if (!current.Contains(rows.GetString(0)))
                    {
                        stale.Add(rows.GetString(0));
                    }
                }
            }

            foreach (var text in stale)
            {
                DeleteMeaning(connection, characterId, kind, text);
            }

            // Facts the user deleted or changed meanwhile get none.
            var facts = kind == FactKind ? ReadMemory(connection, characterId).Concat(ReadMemory(connection, characterId, Pinned)).ToHashSet() : null;
            foreach (var (text, vector) in vectors.Where(v => current.Contains(v.Text) && facts?.Contains(v.Text) != false))
            {
                using var save = Command(connection, "INSERT OR REPLACE INTO meaning_vectors (character_id, kind, text, model, vector) VALUES ($character, $kind, $text, $model, $vector)",
                    ("$character", characterId), ("$kind", kind), ("$text", text), ("$model", model), ("$vector", ToBytes(vector)));
                save.ExecuteNonQuery();
            }

            change.Commit();
            return true;
        }, ct);

    /// <summary>How many passages and other texts of all characters have vectors.</summary>
    public Task<(int Passages, int Others)> CountVectorsAsync(CancellationToken ct = default) => RunAsync(connection =>
    {
        using var count = Command(connection, "SELECT (SELECT COUNT(*) FROM passages), (SELECT COUNT(*) FROM meaning_vectors)");
        using var row = count.ExecuteReader();
        row.Read();
        return (row.GetInt32(0), row.GetInt32(1));
    }, ct);

    /// <summary>What was said up to now in these conversations is never recalled again, and its vectors go.</summary>
    /// <param name="characterId">Null for every character.</param>
    private static void Forget(SqliteConnection connection, string? characterId)
    {
        using var forget = Command(connection, """
            INSERT OR REPLACE INTO forgotten (conversation_id, message_count)
            SELECT m.conversation_id, MAX(m.position) + 1 FROM messages m JOIN conversations c ON c.id = m.conversation_id
            WHERE $character IS NULL OR c.character_id = $character
            GROUP BY m.conversation_id;
            DELETE FROM passages WHERE conversation_id IN (SELECT id FROM conversations WHERE $character IS NULL OR character_id = $character);
            DELETE FROM meaning_vectors WHERE kind = 'fact' AND ($character IS NULL OR character_id = $character);
            """, ("$character", (object?)characterId ?? DBNull.Value));
        forget.ExecuteNonQuery();
    }

    private static void DeleteMeaning(SqliteConnection connection, string characterId, string kind, string text)
    {
        using var delete = Command(connection, "DELETE FROM meaning_vectors WHERE character_id = $character AND kind = $kind AND text = $text",
            ("$character", characterId), ("$kind", kind), ("$text", text));
        delete.ExecuteNonQuery();
    }

    private static Dictionary<string, float[]> ReadMeaning(SqliteConnection connection, string characterId, string kind, string model)
    {
        var vectors = new Dictionary<string, float[]>(StringComparer.Ordinal);
        using var read = Command(connection, "SELECT text, vector FROM meaning_vectors WHERE character_id = $character AND kind = $kind AND model = $model",
            ("$character", characterId), ("$kind", kind), ("$model", model));
        using var rows = read.ExecuteReader();
        while (rows.Read())
        {
            vectors[rows.GetString(0)] = ToVector((byte[])rows[1]);
        }

        return vectors;
    }

    private static byte[] ToBytes(float[] vector) => MemoryMarshal.AsBytes(vector.AsSpan()).ToArray();

    private static float[] ToVector(byte[] bytes) => MemoryMarshal.Cast<byte, float>(bytes).ToArray();
}
