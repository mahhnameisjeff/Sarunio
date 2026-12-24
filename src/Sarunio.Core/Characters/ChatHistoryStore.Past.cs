using Microsoft.Data.Sqlite;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Characters;

/// <content>Everything between one character and the user, to take it along to another PC; see <see cref="CharacterPack"/>.</content>
public sealed partial class ChatHistoryStore
{
    /// <summary>
    /// The character's past as it is at one moment. Scenes stay out, because they belong to the others in them too; what the
    /// character learned there is part of its memory.
    /// </summary>
    /// <param name="userName">See <see cref="CharacterPast.UserName"/>.</param>
    public Task<CharacterPast> LoadPastAsync(string characterId, string userName, CancellationToken ct = default) => RunAsync(connection =>
    {
        // The two may be talking, and then nothing new gets in halfway.
        using var reading = connection.BeginTransaction(deferred: true);
        var current = FindCurrent(connection, characterId);
        var conversations = new List<PastConversation>();
        foreach (var row in Read(connection, """
            SELECT c.id, c.started_at, COALESCE(l.message_count, 0), COALESCE(f.message_count, 0) FROM conversations c
            LEFT JOIN learned l ON l.conversation_id = c.id LEFT JOIN forgotten f ON f.conversation_id = c.id
            WHERE c.character_id = $character ORDER BY c.id
            """, ("$character", characterId)).ToList())
        {
            ct.ThrowIfCancellationRequested();
            var (id, startedAt) = ((long)row[0], ToTime((string)row[1]) ?? default);
            if (Find(connection, characterId, id) is not { } saved || (saved.Messages.Count == 0 && id != current))
            {
                continue;
            }

            conversations.Add(new PastConversation
            {
                StartedAt = startedAt,
                IsCurrent = id == current,
                Messages = [.. saved.Messages.Zip(saved.SaidAt, (message, saidAt) => new PastMessage(message.Role, message.Text, saidAt ?? startedAt))],
                Notes = saved.Notes,
                SummarizedCount = saved.SummarizedCount,
                LearnedCount = (int)(long)row[2],
                ForgottenCount = (int)(long)row[3],
                Directions = saved.Directions,
                Look = saved.Look,
                Pictures = saved.Pictures,
            });
        }

        return new CharacterPast
        {
            UserName = userName,
            Memory = ReadMemory(connection, characterId),
            Pinned = ReadMemory(connection, characterId, Pinned),
            Relationship = ReadRelationship(connection, characterId),
            Conversations = conversations,
        };
    }, ct);

    /// <summary>Gives a new character its past: all of it, or nothing when that fails or is cancelled.</summary>
    internal Task AddPastAsync(string characterId, CharacterPast past, CancellationToken ct = default) => RunAsync(connection =>
    {
        using var change = connection.BeginTransaction();
        WriteMemory(connection, characterId, past.Memory);
        WriteMemory(connection, characterId, past.Pinned, Pinned);
        WriteRelationship(connection, characterId, past.Relationship);
        long? current = null;
        foreach (var conversation in past.Conversations)
        {
            ct.ThrowIfCancellationRequested();
            var id = AddConversation(connection, characterId, conversation);
            current = conversation.IsCurrent ? id : current;
        }

        if (current is { } goesOn)
        {
            using var mark = Command(connection, "INSERT INTO current_conversations (character_id, conversation_id) VALUES ($character, $id)",
                ("$character", characterId), ("$id", goesOn));
            mark.ExecuteNonQuery();
        }

        change.Commit();
        return true;
    }, ct);

    private static long AddConversation(SqliteConnection connection, string characterId, PastConversation conversation)
    {
        using var create = Command(connection, """
            INSERT INTO conversations (character_id, started_at, notes, summarized_count) VALUES ($character, $started, $notes, $count);
            SELECT last_insert_rowid()
            """, ("$character", characterId), ("$started", ToText(conversation.StartedAt)), ("$notes", JsonStore.Serialize(conversation.Notes)), ("$count", conversation.SummarizedCount));
        var id = (long)create.ExecuteScalar()!;
        for (var i = 0; i < conversation.Messages.Count; i++)
        {
            AddMessage(connection, id, i, new ChatMessage(conversation.Messages[i].Role, conversation.Messages[i].Text), ToText(conversation.Messages[i].SaidAt));
        }

        for (var i = 0; i < conversation.Pictures.Count; i++)
        {
            // Only their order counts.
            var picture = conversation.Pictures[i];
            AddPicture(connection, id, picture, ToText(conversation.StartedAt.AddTicks(i)));
            if (picture is { Shows: not null, SeenAt: { } seenAt })
            {
                SetPictureSeen(connection, id, picture.FileName, seenAt);
            }
        }

        AddDirections(connection, id, conversation.Directions);
        if (conversation.Look is { } look)
        {
            WriteLook(connection, id, look);
        }

        MarkLearned(connection, id, conversation.LearnedCount);
        if (conversation.ForgottenCount > 0)
        {
            MarkForgotten(connection, id, conversation.ForgottenCount);
        }

        return id;
    }
}
