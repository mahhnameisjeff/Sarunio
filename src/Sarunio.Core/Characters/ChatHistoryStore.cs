using System.Globalization;
using Microsoft.Data.Sqlite;
using Sarunio.Core.Images;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Characters;

/// <summary>A conversation as it was stored.</summary>
public sealed record SavedConversation(long Id, IReadOnlyList<ChatMessage> Messages)
{
    /// <summary>What happened in the first <see cref="SummarizedCount"/> messages.</summary>
    public ConversationNotes Notes { get; init; } = new();

    public int SummarizedCount { get; init; }

    /// <summary>What the character remembers from other conversations, as it is stored.</summary>
    public IReadOnlyList<string> Memory { get; init; } = [];

    /// <summary>What the user wants the character never to forget, as it is stored.</summary>
    public IReadOnlyList<string> Pinned { get; init; } = [];

    /// <summary>How the character feels about the user, from other conversations.</summary>
    public Relationship Relationship { get; init; } = Relationship.None;

    /// <summary>In a scene: what each character in it brings along, by their id.</summary>
    public IReadOnlyDictionary<string, Knowledge> Members { get; init; } = new Dictionary<string, Knowledge>();

    /// <summary>Pictures drawn during the conversation, in the order they were drawn.</summary>
    public IReadOnlyList<SavedPicture> Pictures { get; init; } = [];

    /// <summary>How the user directs the character in this conversation only, oldest first; see <see cref="Conversation.OutOfCharacter"/>.</summary>
    public IReadOnlyList<string> Directions { get; init; } = [];

    /// <summary>What the character looked like when it was last drawn; null when it was not.</summary>
    public KnownLook? Look { get; init; }

    /// <summary>When each message was said, in the order of <see cref="Messages"/>; null where that is not known.</summary>
    public IReadOnlyList<DateTimeOffset?> SaidAt { get; init; } = [];
}

/// <summary>A picture that belongs to a conversation, but not to its messages.</summary>
/// <param name="Position">How many messages came before it.</param>
/// <param name="FileName">The name among the character's pictures; see <see cref="CharacterStore.FindPicture"/>.</param>
/// <param name="Shows">What is in it, when the character noticed that the user took it or can be shown it; null otherwise.</param>
/// <param name="SeenAt">The position of the user's words that let the character see it; null while it has not seen it.</param>
/// <param name="SentWith">The position of the answer with which the character sent it, and then it knows what it shows; null when the user drew it.</param>
/// <param name="IsOther">It is not of the moment in which it was drawn, such as an old photo. The character knows nothing of it until it is shown.</param>
public sealed record SavedPicture(int Position, string FileName, string? Shows = null, int? SeenAt = null, int? SentWith = null, bool IsOther = false);

/// <summary>One line in a list of conversations.</summary>
/// <param name="FirstWords">What the user said first, to recognise the conversation by.</param>
/// <param name="IsCurrent">The character goes on with this one.</param>
public sealed record ConversationSummary(long Id, DateTimeOffset LastSaidAt, int MessageCount, string FirstWords, bool IsCurrent);

/// <summary>
/// Keeps every conversation in history.db, message by message, so nothing is lost when the app ends in any way.
/// Problems are reported as <see cref="IOException"/> with a message for the user.
/// </summary>
public sealed partial class ChatHistoryStore(string dataFolder)
{
    private const string FileName = "history.db";

    /// <summary>
    /// Goes up when a version of the app changes what earlier ones have stored, so those do not open the file and spoil it.
    /// Another table beside the others is no such change. Files from 0.2.2 and before say 0, and have the same tables.
    /// </summary>
    private const long SchemaVersion = 1;

    private readonly string _path = Path.Combine(dataFolder, FileName);

    /// <summary>The conversation the character goes on with: the one the user went back to, else the newest, else a new one.</summary>
    public Task<SavedConversation> OpenAsync(string characterId, CancellationToken ct = default) => RunAsync(connection => Open(connection, characterId), ct);

    /// <summary>The same, only to look at it: null instead of a new one when there is none.</summary>
    public Task<SavedConversation?> FindAsync(string characterId, CancellationToken ct = default) => RunAsync(connection => Find(connection, characterId), ct);

    private static SavedConversation Open(SqliteConnection connection, string characterId) => Find(connection, characterId) ?? Create(connection, characterId);

    private static SavedConversation? Find(SqliteConnection connection, string characterId) => Find(connection, characterId, FindCurrent(connection, characterId));

    private static SavedConversation? Find(SqliteConnection connection, string characterId, long id)
    {
        using var find = Command(connection, "SELECT notes, summarized_count FROM conversations WHERE id = $id", ("$id", id));
        using var found = find.ExecuteReader();
        if (!found.Read())
        {
            return null;
        }

        var messages = ReadMessages(connection, id, 0);
        return new SavedConversation(id, messages)
        {
            Notes = ToNotes(found.GetString(0)),
            SummarizedCount = Math.Clamp(found.GetInt32(1), 0, messages.Count),
            Memory = ReadMemory(connection, characterId),
            Pinned = ReadMemory(connection, characterId, Pinned),
            Relationship = ReadRelationship(connection, characterId),
            Pictures = ReadPictures(connection, id),
            Directions = ReadDirections(connection, id),
            Look = ReadLook(connection, id),
            SaidAt = ReadTimes(connection, id),
        };
    }

    /// <summary>Starts over. The conversations before stay in the file.</summary>
    public Task<SavedConversation> StartNewAsync(string characterId, CancellationToken ct = default) => RunAsync(connection =>
    {
        using var change = connection.BeginTransaction();
        var created = Create(connection, characterId);
        change.Commit();
        return created;
    }, ct);

    /// <summary>The character's conversations, latest first. Those in which the user never said anything are left out.</summary>
    public Task<IReadOnlyList<ConversationSummary>> ListAsync(string characterId, CancellationToken ct = default) => RunAsync(connection =>
    {
        var current = FindCurrent(connection, characterId);
        var conversations = new List<ConversationSummary>();
        using var list = Command(connection, """
            SELECT c.id, MAX(m.said_at), COUNT(*),
                (SELECT text FROM messages WHERE conversation_id = c.id AND role = 'user' ORDER BY position LIMIT 1) AS first_words
            FROM conversations c JOIN messages m ON m.conversation_id = c.id
            WHERE c.character_id = $character
            GROUP BY c.id HAVING first_words IS NOT NULL
            ORDER BY 2 DESC, 1 DESC
            """, ("$character", characterId));
        using var rows = list.ExecuteReader();
        while (rows.Read())
        {
            var id = rows.GetInt64(0);
            conversations.Add(new ConversationSummary(id, rows.GetDateTimeOffset(1), rows.GetInt32(2), rows.GetString(3), id == current));
        }

        return (IReadOnlyList<ConversationSummary>)conversations;
    }, ct);

    /// <summary>Everything that was said in a conversation, and when.</summary>
    internal Task<IReadOnlyList<(ChatMessage Message, DateTimeOffset SaidAt)>> LoadMessagesAsync(long conversationId, CancellationToken ct = default) => RunAsync(connection =>
    {
        var times = ReadTimes(connection, conversationId);
        return (IReadOnlyList<(ChatMessage, DateTimeOffset)>)[.. ReadMessages(connection, conversationId, 0).Zip(times, (message, saidAt) => (message, saidAt ?? default))];
    }, ct);

    /// <summary>Ids of all characters and scenes in which something was ever said or remembered, and of everyone in a scene. Some may be deleted.</summary>
    public Task<IReadOnlySet<string>> ListCharactersAsync(CancellationToken ct = default) => RunAsync(connection =>
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var list = Command(connection,
            "SELECT character_id FROM conversations c WHERE EXISTS (SELECT 1 FROM messages WHERE conversation_id = c.id) UNION SELECT character_id FROM memories "
            + "UNION SELECT character_id FROM pinned_memories UNION SELECT character_id FROM relationships UNION SELECT character_id FROM speakers "
            + "UNION SELECT member.value FROM scenes, json_each(scenes.scene, '$.characterIds') member");
        using var rows = list.ExecuteReader();
        while (rows.Read())
        {
            ids.Add(rows.GetString(0));
        }

        return (IReadOnlySet<string>)ids;
    }, ct);

    /// <summary>How many conversations there are with all characters, also deleted ones. Those without a word by the user do not count.</summary>
    public Task<int> CountConversationsAsync(CancellationToken ct = default) => RunAsync(connection =>
    {
        using var count = Command(connection, "SELECT COUNT(DISTINCT conversation_id) FROM messages WHERE role = 'user'");
        return (int)(long)count.ExecuteScalar()!;
    }, ct);

    /// <summary>Deletes every conversation with every character for good. What the characters remember stays.</summary>
    public Task DeleteAllAsync(CancellationToken ct = default) => RunAsync(connection =>
    {
        OverwriteDeleted(connection);
        using var delete = Command(connection, "DELETE FROM conversations");
        return delete.ExecuteNonQuery();
    }, ct);

    /// <summary>
    /// Deletes a character for good: what was said with it, what it remembers, and its files; all of it, or nothing when
    /// something fails. What was said in scenes stays, because the others were there too.
    /// </summary>
    /// <param name="deleteFiles">See <see cref="CharacterStore.Delete"/>. Comes last, because it cannot be taken back here.</param>
    public Task DeleteCharacterAsync(string characterId, Action deleteFiles, CancellationToken ct = default) => RunAsync(connection =>
    {
        OverwriteDeleted(connection);
        using var change = connection.BeginTransaction();
        using var delete = Command(connection, """
            DELETE FROM conversations WHERE character_id = $character;
            DELETE FROM memories WHERE character_id = $character;
            DELETE FROM pinned_memories WHERE character_id = $character;
            DELETE FROM relationships WHERE character_id = $character;
            DELETE FROM meaning_vectors WHERE character_id = $character;
            DELETE FROM learned_in_scenes WHERE character_id = $character;
            """, ("$character", characterId));
        delete.ExecuteNonQuery();
        deleteFiles();
        change.Commit();
        return true;
    }, ct);

    /// <summary>The character goes on with an earlier conversation. The others stay as they are.</summary>
    /// <exception cref="IOException">The character has no such conversation.</exception>
    public Task ReopenAsync(string characterId, long conversationId, CancellationToken ct = default) => RunAsync(connection =>
    {
        using var reopen = Command(connection, """
            INSERT OR REPLACE INTO current_conversations (character_id, conversation_id)
            SELECT character_id, id FROM conversations WHERE id = $id AND character_id = $character
            """, ("$id", conversationId), ("$character", characterId));
        return reopen.ExecuteNonQuery() > 0 ? true : throw new IOException("This conversation is no longer there.");
    }, ct);

    /// <summary>Deletes a conversation for good. If the character was in the middle of it, a new one begins.</summary>
    /// <returns>False when the character has no such conversation.</returns>
    public Task<bool> DeleteAsync(string characterId, long conversationId, CancellationToken ct = default) => RunAsync(connection =>
    {
        OverwriteDeleted(connection);
        using var change = connection.BeginTransaction();
        var wasCurrent = FindCurrent(connection, characterId) == conversationId;
        using var delete = Command(connection, "DELETE FROM conversations WHERE id = $id AND character_id = $character",
            ("$id", conversationId), ("$character", characterId));
        var isDeleted = delete.ExecuteNonQuery() > 0;
        if (isDeleted && wasCurrent)
        {
            Create(connection, characterId);
        }

        change.Commit();
        return isDeleted;
    }, ct);

    /// <param name="position">How many messages came before this one.</param>
    public Task AddMessageAsync(long conversationId, int position, ChatMessage message, CancellationToken ct = default) => RunAsync(connection =>
    {
        using var change = connection.BeginTransaction();
        AddMessage(connection, conversationId, position, message, Now());
        change.Commit();
        return true;
    }, ct);

    private static void AddMessage(SqliteConnection connection, long conversationId, int position, ChatMessage message, string saidAt)
    {
        using var add = Command(connection, """
            INSERT INTO messages (conversation_id, position, role, text, said_at) VALUES ($id, $position, $role, $text, $said);
            INSERT INTO speakers (conversation_id, position, character_id, name) SELECT $id, $position, $speaker, $name WHERE $speaker IS NOT NULL;
            """, ("$id", conversationId), ("$position", position), ("$role", message.Role == ChatRole.User ? "user" : "assistant"), ("$text", message.Text), ("$said", saidAt),
            ("$speaker", (object?)message.By?.Id ?? DBNull.Value), ("$name", (object?)message.By?.Name ?? DBNull.Value));
        add.ExecuteNonQuery();
    }

    public Task AddPictureAsync(long conversationId, SavedPicture picture, CancellationToken ct = default) => RunAsync(connection =>
    {
        using var change = connection.BeginTransaction();
        AddPicture(connection, conversationId, picture, Now());
        change.Commit();
        return true;
    }, ct);

    private static void AddPicture(SqliteConnection connection, long conversationId, SavedPicture picture, string drawnAt)
    {
        using var add = Command(connection, """
            INSERT OR REPLACE INTO pictures (conversation_id, file_name, position, drawn_at) VALUES ($id, $file, $position, $drawn);
            INSERT INTO noticed_pictures (conversation_id, file_name, shows) SELECT $id, $file, $shows WHERE $shows IS NOT NULL;
            INSERT INTO sent_pictures (conversation_id, file_name, position) SELECT $id, $file, $sent WHERE $sent IS NOT NULL;
            INSERT INTO other_pictures (conversation_id, file_name) SELECT $id, $file WHERE $other;
            """, ("$id", conversationId), ("$file", picture.FileName), ("$position", picture.Position), ("$drawn", drawnAt), ("$shows", (object?)picture.Shows ?? DBNull.Value),
            ("$sent", (object?)picture.SentWith ?? DBNull.Value), ("$other", picture.IsOther));
        add.ExecuteNonQuery();
    }

    /// <summary>The character got to see a picture it had noticed.</summary>
    /// <param name="position">Which words of the user let it.</param>
    public Task SetPictureSeenAsync(long conversationId, string fileName, int position, CancellationToken ct = default) =>
        RunAsync(connection => SetPictureSeen(connection, conversationId, fileName, position), ct);

    private static int SetPictureSeen(SqliteConnection connection, long conversationId, string fileName, int position)
    {
        using var set = Command(connection, "UPDATE noticed_pictures SET seen_at = $position WHERE conversation_id = $id AND file_name = $file",
            ("$id", conversationId), ("$file", fileName), ("$position", position));
        return set.ExecuteNonQuery();
    }

    /// <summary>Stores how the user directs the character in this conversation, in place of what was stored before.</summary>
    public Task SaveDirectionsAsync(long conversationId, IReadOnlyList<string> directions, CancellationToken ct = default) => RunAsync(connection =>
    {
        OverwriteDeleted(connection);
        using var change = connection.BeginTransaction();
        using var clear = Command(connection, "DELETE FROM directions WHERE conversation_id = $id", ("$id", conversationId));
        clear.ExecuteNonQuery();
        AddDirections(connection, conversationId, directions);
        change.Commit();
        return true;
    }, ct);

    private static void AddDirections(SqliteConnection connection, long conversationId, IReadOnlyList<string> directions)
    {
        for (var i = 0; i < directions.Count; i++)
        {
            using var add = Command(connection, "INSERT INTO directions (conversation_id, position, direction) VALUES ($id, $position, $direction)",
                ("$id", conversationId), ("$position", i), ("$direction", directions[i]));
            add.ExecuteNonQuery();
        }
    }

    /// <summary>Stores what the character looks like now, in place of what was stored before.</summary>
    public Task SaveLookAsync(long conversationId, KnownLook look, CancellationToken ct = default) => RunAsync(connection =>
    {
        OverwriteDeleted(connection);
        return WriteLook(connection, conversationId, look);
    }, ct);

    private static int WriteLook(SqliteConnection connection, long conversationId, KnownLook look)
    {
        using var save = Command(connection, "INSERT OR REPLACE INTO looks (conversation_id, message_count, look) VALUES ($id, $count, $look)",
            ("$id", conversationId), ("$count", look.Count), ("$look", JsonStore.Serialize(look)));
        return save.ExecuteNonQuery();
    }

    /// <summary>Takes messages back, from a position to the end, with the pictures drawn after them.</summary>
    public Task DeleteFromAsync(long conversationId, int position, CancellationToken ct = default) => RunAsync(connection =>
    {
        OverwriteDeleted(connection);
        using var delete = Command(connection, """
            DELETE FROM messages WHERE conversation_id = $id AND position >= $position;
            DELETE FROM pictures WHERE conversation_id = $id AND position > $position;
            DELETE FROM looks WHERE conversation_id = $id AND message_count > $position;
            UPDATE noticed_pictures SET seen_at = NULL WHERE conversation_id = $id AND seen_at >= $position;
            UPDATE learned SET message_count = MIN(message_count, $position) WHERE conversation_id = $id;
            UPDATE learned_in_scenes SET message_count = MIN(message_count, $position) WHERE conversation_id = $id;
            DELETE FROM passages WHERE conversation_id = $id AND first_message + message_count >= $position;
            UPDATE forgotten SET message_count = MIN(message_count, $position) WHERE conversation_id = $id;
            """, ("$id", conversationId), ("$position", position));
        return delete.ExecuteNonQuery();
    }, ct);

    /// <param name="before">The notes the new ones were made from.</param>
    /// <returns>False when the user corrected the notes meanwhile. Then nothing is stored, because the user's words count.</returns>
    public Task<bool> SaveNotesAsync(long conversationId, ConversationNotes before, ConversationNotes notes, int summarizedCount, CancellationToken ct = default) =>
        RunAsync(connection =>
        {
            using var change = connection.BeginTransaction();
            if (ReadNotes(connection, conversationId) is { } stored && !(stored.Facts.SequenceEqual(before.Facts) && stored.Events.SequenceEqual(before.Events) && stored.Place == before.Place))
            {
                return false;
            }

            using var save = Command(connection, "UPDATE conversations SET notes = $notes, summarized_count = $count WHERE id = $id",
                ("$id", conversationId), ("$notes", JsonStore.Serialize(notes)), ("$count", summarizedCount));
            save.ExecuteNonQuery();
            change.Commit();
            return true;
        }, ct);

    /// <summary>What the character noted in the conversation it goes on with, once that got long.</summary>
    /// <returns>Null when there is no conversation. The notes may be empty.</returns>
    public Task<(long ConversationId, ConversationNotes Notes)?> LoadCurrentNotesAsync(string characterId, CancellationToken ct = default) =>
        RunAsync<(long, ConversationNotes)?>(connection => FindCurrent(connection, characterId) is > 0 and var id ? (id, ReadNotes(connection, id) ?? new ConversationNotes()) : null, ct);

    public Task<ConversationNotes?> LoadNotesAsync(long conversationId, CancellationToken ct = default) => RunAsync(connection => ReadNotes(connection, conversationId), ct);

    /// <summary>One correction by the user, in the facts or the events of the notes. The rest stays, because it may be written meanwhile.</summary>
    /// <param name="replacement">Null removes the note.</param>
    public Task ChangeNoteAsync(long conversationId, string old, string? replacement, CancellationToken ct = default) => RunAsync(connection =>
    {
        OverwriteDeleted(connection);
        using var change = connection.BeginTransaction();
        if (ReadNotes(connection, conversationId) is { } notes)
        {
            IReadOnlyList<string> Correct(IReadOnlyList<string> texts) =>
                [.. texts.Select(t => t == old ? replacement : t).OfType<string>()];
            using var save = Command(connection, "UPDATE conversations SET notes = $notes WHERE id = $id",
                ("$id", conversationId), ("$notes", JsonStore.Serialize(notes with { Facts = Correct(notes.Facts), Events = Correct(notes.Events), Place = Correct([notes.Place]) is [var place] ? place : "" })));
            save.ExecuteNonQuery();
        }

        change.Commit();
        return true;
    }, ct);

    private static ConversationNotes? ReadNotes(SqliteConnection connection, long conversationId)
    {
        using var read = Command(connection, "SELECT notes FROM conversations WHERE id = $id", ("$id", conversationId));
        return read.ExecuteScalar() is string notes ? ToNotes(notes) : null;
    }

    private static ConversationNotes ToNotes(string stored) => stored.Length > 0 ? JsonStore.Deserialize<ConversationNotes>(stored) : new ConversationNotes();

    /// <returns>The id of the conversation the character goes on with, or 0 when there is none.</returns>
    private static long FindCurrent(SqliteConnection connection, string characterId)
    {
        using var find = Command(connection, """
            SELECT COALESCE(
                (SELECT conversation_id FROM current_conversations WHERE character_id = $character),
                (SELECT MAX(id) FROM conversations WHERE character_id = $character), 0)
            """, ("$character", characterId));
        return (long)find.ExecuteScalar()!;
    }

    private static SavedConversation Create(SqliteConnection connection, string characterId)
    {
        // Without an entry there, the newest one counts.
        using var forget = Command(connection, "DELETE FROM current_conversations WHERE character_id = $character", ("$character", characterId));
        forget.ExecuteNonQuery();

        // Not with RETURNING: then it is only saved when the reader closes, and that fails now and then while somebody else reads.
        using var create = Command(connection, "INSERT INTO conversations (character_id, started_at) VALUES ($character, $now); SELECT last_insert_rowid()",
            ("$character", characterId), ("$now", Now()));
        return new SavedConversation((long)create.ExecuteScalar()!, []) 
        {
            Memory = ReadMemory(connection, characterId),
            Pinned = ReadMemory(connection, characterId, Pinned),
            Relationship = ReadRelationship(connection, characterId),
        };
    }

    /// <param name="from">Position of the first message.</param>
    private static List<ChatMessage> ReadMessages(SqliteConnection connection, long conversationId, int from)
    {
        var messages = new List<ChatMessage>();
        using var read = Command(connection, """
            SELECT m.role, m.text, s.character_id, s.name FROM messages m LEFT JOIN speakers s ON s.conversation_id = m.conversation_id AND s.position = m.position
            WHERE m.conversation_id = $id AND m.position >= $from ORDER BY m.position
            """, ("$id", conversationId), ("$from", from));
        using var rows = read.ExecuteReader();
        while (rows.Read())
        {
            messages.Add(new ChatMessage(rows.GetString(0) == "user" ? ChatRole.User : ChatRole.Assistant, rows.GetString(1))
            {
                By = rows.IsDBNull(2) ? null : new Participant(rows.GetString(2), rows.GetString(3)),
            });
        }

        return messages;
    }

    private static List<DateTimeOffset?> ReadTimes(SqliteConnection connection, long conversationId)
    {
        var times = new List<DateTimeOffset?>();
        using var read = Command(connection, "SELECT said_at FROM messages WHERE conversation_id = $id ORDER BY position", ("$id", conversationId));
        using var rows = read.ExecuteReader();
        while (rows.Read())
        {
            times.Add(ToTime(rows.GetString(0)));
        }

        return times;
    }

    private static List<SavedPicture> ReadPictures(SqliteConnection connection, long conversationId)
    {
        var pictures = new List<SavedPicture>();
        using var read = Command(connection, """
            SELECT p.position, p.file_name, n.shows, n.seen_at, s.position, o.file_name IS NOT NULL
            FROM pictures p LEFT JOIN noticed_pictures n ON n.conversation_id = p.conversation_id AND n.file_name = p.file_name
            LEFT JOIN sent_pictures s ON s.conversation_id = p.conversation_id AND s.file_name = p.file_name
            LEFT JOIN other_pictures o ON o.conversation_id = p.conversation_id AND o.file_name = p.file_name
            WHERE p.conversation_id = $id ORDER BY p.drawn_at, p.file_name
            """, ("$id", conversationId));
        using var rows = read.ExecuteReader();
        while (rows.Read())
        {
            pictures.Add(new SavedPicture(rows.GetInt32(0), rows.GetString(1), rows.IsDBNull(2) ? null : rows.GetString(2), rows.IsDBNull(3) ? null : rows.GetInt32(3), rows.IsDBNull(4) ? null : rows.GetInt32(4),
                IsOther: rows.GetBoolean(5)));
        }

        return pictures;
    }

    private static List<string> ReadDirections(SqliteConnection connection, long conversationId)
    {
        var directions = new List<string>();
        using var read = Command(connection, "SELECT direction FROM directions WHERE conversation_id = $id ORDER BY position", ("$id", conversationId));
        using var rows = read.ExecuteReader();
        while (rows.Read())
        {
            directions.Add(rows.GetString(0));
        }

        return directions;
    }

    private static KnownLook? ReadLook(SqliteConnection connection, long conversationId)
    {
        using var read = Command(connection, "SELECT look FROM looks WHERE conversation_id = $id", ("$id", conversationId));
        return read.ExecuteScalar() is string look ? JsonStore.Deserialize<KnownLook>(look) : null;
    }

    private static string Now() => ToText(DateTimeOffset.UtcNow);

    /// <summary>Always the same length and in UTC, so the database can sort by it.</summary>
    private static string ToText(DateTimeOffset time) => time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    /// <returns>Null when it is no time.</returns>
    private static DateTimeOffset? ToTime(string stored) =>
        DateTimeOffset.TryParse(stored, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time) ? time : null;

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object Value)[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }

    private static long ReadVersion(SqliteConnection connection)
    {
        using var command = Command(connection, "PRAGMA user_version");
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>SQLite has no real asynchronous calls, so each job runs on another thread with its own connection.</summary>
    private Task<T> RunAsync<T>(Func<SqliteConnection, T> job, CancellationToken ct) => Task.Run(() =>
    {
        InUse.EnterReadLock();
        try
        {
            Directory.CreateDirectory(dataFolder);
            using var connection = Connect(_path, FindKey());
            var version = ReadVersion(connection);
            if (version > SchemaVersion)
            {
                throw new IOException($"Your conversations in {_path} were saved by a newer version of Sarunio. Install the newest version to open them. Nothing was changed.");
            }

            using var prepare = Command(connection, """
                PRAGMA foreign_keys = ON;
                PRAGMA temp_store = MEMORY;
                CREATE TABLE IF NOT EXISTS conversations (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    character_id TEXT NOT NULL,
                    started_at TEXT NOT NULL,
                    notes TEXT NOT NULL DEFAULT '',
                    summarized_count INTEGER NOT NULL DEFAULT 0);
                CREATE INDEX IF NOT EXISTS conversations_by_character ON conversations (character_id);
                CREATE TABLE IF NOT EXISTS messages (
                    conversation_id INTEGER NOT NULL REFERENCES conversations (id) ON DELETE CASCADE,
                    position INTEGER NOT NULL,
                    role TEXT NOT NULL,
                    text TEXT NOT NULL,
                    said_at TEXT NOT NULL,
                    PRIMARY KEY (conversation_id, position)) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS current_conversations (
                    character_id TEXT PRIMARY KEY,
                    conversation_id INTEGER NOT NULL REFERENCES conversations (id) ON DELETE CASCADE) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS pictures (
                    conversation_id INTEGER NOT NULL REFERENCES conversations (id) ON DELETE CASCADE,
                    file_name TEXT NOT NULL,
                    position INTEGER NOT NULL,
                    drawn_at TEXT NOT NULL,
                    PRIMARY KEY (conversation_id, file_name)) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS noticed_pictures (
                    conversation_id INTEGER NOT NULL,
                    file_name TEXT NOT NULL,
                    shows TEXT NOT NULL,
                    seen_at INTEGER,
                    PRIMARY KEY (conversation_id, file_name),
                    FOREIGN KEY (conversation_id, file_name) REFERENCES pictures (conversation_id, file_name) ON DELETE CASCADE) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS sent_pictures (
                    conversation_id INTEGER NOT NULL,
                    file_name TEXT NOT NULL,
                    position INTEGER NOT NULL,
                    PRIMARY KEY (conversation_id, file_name),
                    FOREIGN KEY (conversation_id, file_name) REFERENCES pictures (conversation_id, file_name) ON DELETE CASCADE) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS other_pictures (
                    conversation_id INTEGER NOT NULL,
                    file_name TEXT NOT NULL,
                    PRIMARY KEY (conversation_id, file_name),
                    FOREIGN KEY (conversation_id, file_name) REFERENCES pictures (conversation_id, file_name) ON DELETE CASCADE) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS directions (
                    conversation_id INTEGER NOT NULL REFERENCES conversations (id) ON DELETE CASCADE,
                    position INTEGER NOT NULL,
                    direction TEXT NOT NULL,
                    PRIMARY KEY (conversation_id, position)) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS looks (
                    conversation_id INTEGER PRIMARY KEY REFERENCES conversations (id) ON DELETE CASCADE,
                    message_count INTEGER NOT NULL,
                    look TEXT NOT NULL);

                """ + MemoryTables + RecallTables + SceneTables);
            prepare.ExecuteNonQuery();
            if (version < SchemaVersion)
            {
                using var mark = Command(connection, $"PRAGMA user_version = {SchemaVersion}");
                mark.ExecuteNonQuery();
            }

            return job(connection);
        }
        catch (Exception e) when (e is SqliteException or System.Text.Json.JsonException)
        {
            throw new IOException($"The conversation could not be read or saved in {_path}: {e.Message}", e);
        }
        finally
        {
            InUse.ExitReadLock();
        }
    }, ct);
}
