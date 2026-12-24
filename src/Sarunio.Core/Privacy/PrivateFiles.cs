using System.Text.RegularExpressions;

namespace Sarunio.Core.Privacy;

/// <summary>
/// Reads and writes the files that are nobody else's business: what is in the folders of the characters. Reading takes
/// plain and sealed files, so any mix of them works; writing seals when the user wants that. See <see cref="FileProtection"/>.
/// </summary>
public static partial class PrivateFiles
{
    private const string CharactersFolder = "characters";

    /// <summary>From the folder of the characters down to a picture: characters/emma/pictures/1.png.</summary>
    private const int Levels = 3;

    private const FileShare Sharing = FileShare.ReadWrite | FileShare.Delete;

    private static readonly string[] Kinds = [".json", ".png", ".wav"];

    /// <summary>Nothing may be saved between reading a file and putting its sealed twin in its place.</summary>
    private static readonly SemaphoreSlim Writing = new(1, 1);

    /// <returns>What is in the file, whether it is sealed or not. A file from elsewhere is read as it is.</returns>
    /// <exception cref="LockedFilesException">The file is sealed, and the key is not there.</exception>
    /// <exception cref="InvalidDataException">The file is sealed and damaged, or belongs to another key.</exception>
    public static byte[] Read(string path) => Open(path, ReadAsIs(path));

    /// <inheritdoc cref="Read"/>
    public static async Task<byte[]> ReadAsync(string path, CancellationToken ct = default) =>
        Open(path, await ReadAsIsAsync(path, ct).ConfigureAwait(false));

    /// <summary>How long the content of a file is, without reading it.</summary>
    internal static long LengthOf(string path) => new FileInfo(path).Length - (IsSealed(path) ? DataKey.Overhead : 0);

    /// <summary>
    /// Writes to a temporary file first, so a crash never leaves a half-written one. The content reaches the disk before
    /// the file gets its name, or a power cut could leave an empty one. Waits a moment for whoever is reading the old file.
    /// </summary>
    /// <param name="mayReplace">False fails when the file is there already.</param>
    /// <exception cref="LockedFilesException">The user's other files are sealed, and the key is not there.</exception>
    public static async Task WriteAsync(string path, ReadOnlyMemory<byte> content, bool mayReplace = true, CancellationToken ct = default)
    {
        await Writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (FindDataFolder(path) is { } folder && Vault.Of(folder) is { IsOn: true } vault)
            {
                content = (vault.Key ?? throw new LockedFilesException()).Seal(content.Span);
            }

            await ReplaceAsync(path, content, mayReplace, null, ct).ConfigureAwait(false);
        }
        finally
        {
            Writing.Release();
        }
    }

    /// <summary>All private files of a data folder, whether they are sealed or not.</summary>
    internal static IReadOnlyList<string> List(string dataFolder) => Path.Combine(dataFolder, CharactersFolder) is var folder && Directory.Exists(folder)
        ? [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => FindDataFolder(f) is not null)]
        : [];

    /// <summary>
    /// Which key the files of a data folder need, when nothing else tells. Looks at the settings and at what describes the
    /// characters: those are few, and always there.
    /// </summary>
    /// <returns>Null when nothing is sealed.</returns>
    internal static string? FindKeyId(string dataFolder) => AppSettings.FindKeyId(dataFolder)
        ?? (Path.Combine(dataFolder, CharactersFolder) is var folder && Directory.Exists(folder)
            ? Directory.EnumerateDirectories(folder).Select(d => Path.Combine(d, "character.json")).Where(BusyFile.Exists).Select(ReadKeyId).FirstOrDefault(id => id is not null)
            : null);

    internal static bool IsSealed(string path) => ReadKeyId(path) is not null;

    /// <summary>Seals a file that is there, or makes it plain again. It keeps its date, and is complete at any moment.</summary>
    internal static async Task ConvertAsync(string path, DataKey key, bool seals, CancellationToken ct)
    {
        await Writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!BusyFile.Exists(path) || IsSealed(path) == seals)
            {
                return;
            }

            var before = await ReadAsIsAsync(path, ct).ConfigureAwait(false);
            var after = seals ? key.Seal(before) : key.Open(before, path);
            if (seals && !key.Open(after).AsSpan().SequenceEqual(before))
            {
                throw new InvalidDataException($"{path} could not be protected.");
            }

            await ReplaceAsync(path, after, true, File.GetLastWriteTimeUtc(path), ct).ConfigureAwait(false);
        }
        finally
        {
            Writing.Release();
        }
    }

    /// <summary>Removes what a crash left half-written. Such a file may hold plainly what is to be protected.</summary>
    internal static async Task DeleteLeftoversAsync(string dataFolder, CancellationToken ct)
    {
        var folder = Path.Combine(dataFolder, CharactersFolder);
        if (!Directory.Exists(folder))
        {
            return;
        }

        await Writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.tmp", SearchOption.AllDirectories).Where(IsTemporary))
            {
                File.Delete(file);
            }
        }
        finally
        {
            Writing.Release();
        }
    }

    internal static string TemporaryNameFor(string path) => $"{path}.{Guid.NewGuid():N}.tmp";

    /// <summary>Also for the journal of a temporary database.</summary>
    internal static bool IsTemporary(string path) => TemporaryName().IsMatch(path);

    private static byte[] Open(string path, byte[] content)
    {
        if (!DataKey.IsSealed(content))
        {
            return content;
        }

        var key = FindDataFolder(path) is { } folder ? Vault.Of(folder).Key : null;
        return key?.Open(content, path) ?? throw new LockedFilesException();
    }

    private static byte[] ReadAsIs(string path)
    {
        using var file = BusyFile.OpenRead(path);
        var content = new byte[file.Length];
        file.ReadExactly(content);
        return content;
    }

    private static async Task<byte[]> ReadAsIsAsync(string path, CancellationToken ct)
    {
        await using var file = await BusyFile.WhenFreeAsync(() => new FileStream(path, FileMode.Open, FileAccess.Read, Sharing, 1, useAsync: true), ct).ConfigureAwait(false);
        var content = new byte[file.Length];
        await file.ReadExactlyAsync(content, ct).ConfigureAwait(false);
        return content;
    }

    private static string? ReadKeyId(string path)
    {
        using var file = BusyFile.OpenRead(path);
        var start = new byte[DataKey.HeaderSize];
        return DataKey.IdOf(start.AsSpan(0, file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false)));
    }

    private static async Task ReplaceAsync(string path, ReadOnlyMemory<byte> content, bool mayReplace, DateTime? writtenAt, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = TemporaryNameFor(path);
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, useAsync: true))
            {
                await file.WriteAsync(content, ct).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }

            if (writtenAt is { } time)
            {
                File.SetLastWriteTimeUtc(temporary, time);
            }

            await BusyFile.ReplaceAsync(temporary, path, mayReplace, ct).ConfigureAwait(false);
        }
        catch
        {
            await BusyFile.TryDeleteAsync(temporary).ConfigureAwait(false);
            throw;
        }
    }

    /// <returns>The folder that holds the folder of the characters the file belongs to; null for any other file.</returns>
    private static string? FindDataFolder(string path)
    {
        if (!Kinds.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        // The file has to be in the folder of a character, and not beside those.
        var folder = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(path)));
        for (var level = 1; level < Levels && folder is not null; level++, folder = Path.GetDirectoryName(folder))
        {
            if (string.Equals(Path.GetFileName(folder), CharactersFolder, StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetDirectoryName(folder);
            }
        }

        return null;
    }

    [GeneratedRegex(@"\.[0-9a-f]{32}\.tmp(-journal)?\z")]
    private static partial Regex TemporaryName();
}
