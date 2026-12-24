using Microsoft.Data.Sqlite;

namespace Sarunio.Core.Characters;

/// <summary>What a character brings into a scene from other conversations.</summary>
public sealed record Knowledge(IReadOnlyList<string> Memory, IReadOnlyList<string> Pinned, Relationship Relationship)
{
    public static Knowledge None { get; } = new([], [], Relationship.None);
}

/// <content>Scenes with several characters, who said what in them, and what each of them learned there.</content>
public sealed partial class ChatHistoryStore
{
    private const string SceneTables = """
        CREATE TABLE IF NOT EXISTS scenes (
            id TEXT PRIMARY KEY,
            scene TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS speakers (
            conversation_id INTEGER NOT NULL,
            position INTEGER NOT NULL,
            character_id TEXT NOT NULL,
            name TEXT NOT NULL,
            PRIMARY KEY (conversation_id, position),
            FOREIGN KEY (conversation_id, position) REFERENCES messages (conversation_id, position) ON DELETE CASCADE) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS speakers_by_character ON speakers (character_id);
        CREATE TABLE IF NOT EXISTS learned_in_scenes (
            conversation_id INTEGER NOT NULL REFERENCES conversations (id) ON DELETE CASCADE,
            character_id TEXT NOT NULL,
            message_count INTEGER NOT NULL,
            PRIMARY KEY (conversation_id, character_id)) WITHOUT ROWID;
        """;

    /// <summary>All scenes, by the time they were made.</summary>
    public Task<IReadOnlyList<Scene>> ListScenesAsync(CancellationToken ct = default) => RunAsync(connection =>
    {
        var scenes = new List<Scene>();
        using var list = Command(connection, "SELECT scene FROM scenes");
        using var rows = list.ExecuteReader();
        while (rows.Read())
        {
            scenes.Add(JsonStore.Deserialize<Scene>(rows.GetString(0)));
        }

        return (IReadOnlyList<Scene>)[.. scenes.OrderBy(s => s.MadeAt)];
    }, ct);

    public Task<Scene?> LoadSceneAsync(string id, CancellationToken ct = default) => RunAsync(connection =>
    {
        using var find = Command(connection, "SELECT scene FROM scenes WHERE id = $id", ("$id", id));
        return find.ExecuteScalar() is string scene ? JsonStore.Deserialize<Scene>(scene) : null;
    }, ct);

    /// <summary>Stores a new scene, or a changed one.</summary>
    public Task SaveSceneAsync(Scene scene, CancellationToken ct = default) => RunAsync(connection =>
    {
        OverwriteDeleted(connection);
        using var save = Command(connection, "INSERT OR REPLACE INTO scenes (id, scene) VALUES ($id, $scene)", ("$id", scene.Id), ("$scene", JsonStore.Serialize(scene)));
        return save.ExecuteNonQuery();
    }, ct);

    /// <summary>Deletes a scene and what was said in it for good. What the characters learned there stays.</summary>
    public Task DeleteSceneAsync(string id, CancellationToken ct = default) => RunAsync(connection =>
    {
        OverwriteDeleted(connection);
        using var change = connection.BeginTransaction();
        using var delete = Command(connection, "DELETE FROM conversations WHERE character_id = $id; DELETE FROM scenes WHERE id = $id", ("$id", id));
        delete.ExecuteNonQuery();
        change.Commit();
        return true;
    }, ct);

    /// <summary>The conversation a scene goes on with, and what everybody in it knows from elsewhere.</summary>
    public Task<SavedConversation> OpenSceneAsync(Cast cast, CancellationToken ct = default) => RunAsync(connection =>
        Open(connection, cast.Scene.Id) with
        {
            Members = cast.Members.ToDictionary(m => m.Id, m => new Knowledge(ReadMemory(connection, m.Id), ReadMemory(connection, m.Id, Pinned), ReadRelationship(connection, m.Id))),
        }, ct);

    /// <summary>For those in a scene who do not remember: what was said while that was so is never learned later either.</summary>
    public Task SkipLearningInSceneAsync(long conversationId, IReadOnlyList<string> characterIds, int messageCount, CancellationToken ct = default) => RunAsync(connection =>
    {
        foreach (var id in characterIds)
        {
            MarkLearnedInScene(connection, conversationId, id, messageCount);
        }

        return true;
    }, ct);

    private static void MarkLearnedInScene(SqliteConnection connection, long conversationId, string characterId, int messageCount)
    {
        using var mark = Command(connection, "INSERT OR REPLACE INTO learned_in_scenes (conversation_id, character_id, message_count) VALUES ($id, $character, $count)",
            ("$id", conversationId), ("$character", characterId), ("$count", messageCount));
        mark.ExecuteNonQuery();
    }
}
