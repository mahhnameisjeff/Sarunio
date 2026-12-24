using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Sarunio.Core.Llm;
using Sarunio.Core.Privacy;
using Sarunio.Core.Voice;

namespace Sarunio.Core.Characters;

/// <summary>
/// A whole character in one ZIP file, to take along to another PC: the card, every picture and the character's own voice,
/// with the names they have in its folder. Conversations and what the character remembers about the user are only in it when
/// the user asks for that. Packs come from strangers too, so nothing in them is trusted.
/// </summary>
public static class CharacterPack
{
    public const string FileType = ".zip";

    private const string CardName = "card.json";
    private const string PastName = "history.json";

    /// <summary>The conversations once more, for people. They are not read back.</summary>
    private const string TextsFolder = "conversations";

    private const int MaxCardBytes = 16 << 20;
    private const int MaxFileBytes = 64 << 20;

    /// <summary>No camera takes larger pictures, and a small file can unpack to one that fills the memory.</summary>
    private const long MostPixels = 120_000_000;

    private const string Damaged = "This character file is damaged. Copy it again from where you have it.";

    /// <summary>Whether a file may be a pack. A card is a picture or a text, and never begins like this.</summary>
    public static bool IsPack(string path)
    {
        using var file = BusyFile.OpenRead(path);
        var start = new byte[4];
        return file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && start.AsSpan().SequenceEqual("PK\u0003\u0004"u8);
    }

    /// <summary>Writes the pack in one step: when it fails or is cancelled, no half pack stays and an older one is still there.</summary>
    /// <param name="past">From <see cref="ChatHistoryStore.LoadPastAsync"/>; null keeps to the character, for a pack that others may have.</param>
    /// <exception cref="LockedFilesException">The character's files are sealed, and the key is not there.</exception>
    /// <exception cref="IOException">It could not be written, or the past is larger than <see cref="ReadAsync"/> takes.</exception>
    public static async Task WriteAsync(CharacterStore store, Character character, string path, CharacterPast? past = null, CancellationToken ct = default)
    {
        var temporary = PrivateFiles.TemporaryNameFor(path);
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                await using var zip = await ZipArchive.CreateAsync(file, ZipArchiveMode.Create, leaveOpen: true, null, ct).ConfigureAwait(false);
                await AddAsync(zip, CardName, TavernCard.WriteWhole(character), ct).ConfigureAwait(false);
                foreach (var name in store.ListFiles(character.Id))
                {
                    await AddAsync(zip, name, await PrivateFiles.ReadAsync(store.FindPlace(character.Id, name)!, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                }

                if (past is not null)
                {
                    await AddPastAsync(zip, character.Name, past, ct).ConfigureAwait(false);
                }
            }

            await BusyFile.ReplaceAsync(temporary, path, mayReplace: true, ct).ConfigureAwait(false);
        }
        catch
        {
            await BusyFile.TryDeleteAsync(temporary).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Makes a new character from a pack, beside any that has the same name. When it fails, nothing of it stays.</summary>
    /// <param name="history">Gets the character's past, when that is in the pack.</param>
    /// <exception cref="InvalidDataException">The file is no pack, or damaged; the message is meant for the user.</exception>
    public static async Task<Character> ReadAsync(string path, CharacterStore store, ChatHistoryStore history, CancellationToken ct = default)
    {
        string? folder = null;
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
            await using var zip = await OpenAsync(file, ct).ConfigureAwait(false);
            var card = zip.GetEntry(CardName) ?? throw new InvalidDataException("There is no character from Sarunio in this file.");

            // Pictures and sounds hardly get smaller in a ZIP file. One that unpacks to much more is made to fill the disk.
            var room = (3 * file.Length) + MaxFileBytes;
            var character = TavernCard.ReadWhole(await UnpackAsync(card, MaxCardBytes, ct).ConfigureAwait(false));
            var past = zip.GetEntry(PastName) is { } entryOfPast ? ReadPast(await UnpackAsync(entryOfPast, MaxFileBytes, ct).ConfigureAwait(false)) : null;
            character = character with { Id = store.CreateId(character.Name, await history.ListCharactersAsync(ct).ConfigureAwait(false)) };
            folder = store.FolderOf(character.Id);
            foreach (var entry in zip.Entries)
            {
                if (store.FindPlace(character.Id, entry.FullName) is not { } place)
                {
                    continue;
                }

                var content = await UnpackAsync(entry, Math.Min(room, MaxFileBytes), ct).ConfigureAwait(false);
                room -= content.Length;
                if (!(entry.Name == OwnVoice.FileName ? IsVoice(content) : IsPicture(content)))
                {
                    throw new InvalidDataException(Damaged);
                }

                await PrivateFiles.WriteAsync(place, content, mayReplace: false, ct).ConfigureAwait(false);
            }

            // After the files, because a folder without it is no character yet.
            await store.SaveAsync(character, ct).ConfigureAwait(false);
            if (past is not null)
            {
                // Last, because it is stored as a whole or not at all, and the folder can still go when it is not.
                bool IsHere(SavedPicture picture) => store.FindPicture(character.Id, picture.FileName) is not null;
                await history.AddPastAsync(character.Id, past with { Conversations = [.. past.Conversations.Select(c => c with { Pictures = [.. c.Pictures.Where(IsHere)] })] }, ct).ConfigureAwait(false);
            }

            return character;
        }
        catch when (folder is not null)
        {
            TryDelete(folder);
            throw;
        }
    }

    private static async Task<ZipArchive> OpenAsync(Stream file, CancellationToken ct)
    {
        try
        {
            var zip = await ZipArchive.CreateAsync(file, ZipArchiveMode.Read, leaveOpen: true, null, ct).ConfigureAwait(false);
            _ = zip.Entries;
            return zip;
        }
        catch (InvalidDataException e)
        {
            throw new InvalidDataException(Damaged, e);
        }
    }

    private static async Task AddPastAsync(ZipArchive zip, string characterName, CharacterPast past, CancellationToken ct)
    {
        var content = Encoding.UTF8.GetBytes(JsonStore.Serialize(past));
        if (content.Length > MaxFileBytes)
        {
            throw new IOException($"The conversations with {characterName} are too long for one file. Delete some of them, or use Export everything in Settings.");
        }

        await AddAsync(zip, PastName, content, ct).ConfigureAwait(false);
        foreach (var (number, conversation) in past.Conversations.Index().Where(c => c.Item.Messages.Count > 0))
        {
            var text = ConversationText.Write(conversation.Messages.Select(m => (new ChatMessage(m.Role, m.Text), m.SaidAt)), characterName, past.UserName);
            await AddAsync(zip, $"{TextsFolder}/{ConversationText.FileName(conversation.Messages[^1].SaidAt, number + 1)}", Encoding.UTF8.GetBytes(text), ct).ConfigureAwait(false);
        }
    }

    private static CharacterPast ReadPast(byte[] content)
    {
        try
        {
            return CharacterPast.Read(content, DateTimeOffset.UtcNow);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException(Damaged, e);
        }
    }

    private static async Task AddAsync(ZipArchive zip, string name, byte[] content, CancellationToken ct)
    {
        // A PNG file is as small as it gets.
        var entry = zip.CreateEntry(name, name.EndsWith(".png", StringComparison.Ordinal) ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
        await using var to = await entry.OpenAsync(ct).ConfigureAwait(false);
        await to.WriteAsync(content, ct).ConfigureAwait(false);
    }

    /// <summary>What the file says about its size can be a lie, so this stops at the limit.</summary>
    private static async Task<byte[]> UnpackAsync(ZipArchiveEntry entry, long most, CancellationToken ct)
    {
        using var to = new MemoryStream();
        try
        {
            await using var from = await entry.OpenAsync(ct).ConfigureAwait(false);
            var part = new byte[1 << 16];
            while (to.Length <= most && await from.ReadAsync(part, ct).ConfigureAwait(false) is > 0 and var length)
            {
                to.Write(part, 0, length);
            }
        }
        catch (InvalidDataException e)
        {
            throw new InvalidDataException(Damaged, e);
        }

        return to.Length <= most ? to.ToArray() : throw new InvalidDataException("This file is too large for a character.");
    }

    /// <summary>Looks at the first lines only. A picture that is broken further on is shown as none.</summary>
    private static bool IsPicture(ReadOnlySpan<byte> file) => TavernCard.IsPng(file) && file.Length >= 24 && file[12..16].SequenceEqual("IHDR"u8)
        && (long)BinaryPrimitives.ReadUInt32BigEndian(file[16..]) * BinaryPrimitives.ReadUInt32BigEndian(file[20..]) is > 0 and <= MostPixels;

    /// <summary>A sample is a sentence or two. Every engine goes through all of it before it speaks.</summary>
    private static bool IsVoice(byte[] file)
    {
        try
        {
            return WavFile.Parse(file, OwnVoice.FileName) is { SampleRate: >= 8000 and <= 192_000, Duration.TotalSeconds: > 0.5 and < 60 };
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>The folder was made a moment ago, for this pack alone.</summary>
    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The user should read about the first problem. Without its description the folder is no character.
        }
    }
}
