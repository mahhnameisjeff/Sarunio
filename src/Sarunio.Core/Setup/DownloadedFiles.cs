namespace Sarunio.Core.Setup;

/// <summary>
/// The models the app has downloaded itself, stored in downloaded.json. Only these may it delete again: whatever is not
/// listed may belong to the user, also when it has the name of a file the app knows. Files that only were moved by the app
/// are listed apart, so it can move them again.
/// </summary>
public sealed class DownloadedFiles
{
    private const string FileName = "downloaded.json";

    private static readonly SemaphoreSlim Storing = new(1, 1);

    private readonly string _dataFolder;
    private Content _content = new();

    private DownloadedFiles(string dataFolder) => _dataFolder = dataFolder;

    private string ListPath => Path.Combine(_dataFolder, FileName);

    /// <exception cref="InvalidDataException">The list has a mistake; the message says where.</exception>
    public static async Task<DownloadedFiles> LoadAsync(string dataFolder, CancellationToken ct = default)
    {
        var downloaded = new DownloadedFiles(dataFolder);
        downloaded._content = await downloaded.ReadAsync(ct).ConfigureAwait(false);
        return downloaded;
    }

    /// <summary>
    /// Whether the app has downloaded this file. Another one that has taken its place since then does not count; it is
    /// told by its size. Looks at the disk.
    /// </summary>
    public bool Contains(string path) => new FileInfo(path) is { Exists: true } file && _content.Files.Any(f => Is(f, path, file.Length));

    /// <summary>The folder for models that this file was put into by the app, downloaded or moved. Null when the user put it where it is. Looks at the disk.</summary>
    public string? FindFolder(string path) => Contains(path) ? Path.GetDirectoryName(Path.GetFullPath(path))
        : new FileInfo(path) is { Exists: true } file && _content.Moved.FirstOrDefault(f => Is(f, path, file.Length)) is { Folder: { } folder } ? StoredPath.Resolve(folder, _dataFolder)
        : null;

    /// <summary>Notes a file that has just been downloaded.</summary>
    public Task AddAsync(string path, CancellationToken ct = default) => ChangeAsync(
        c => new Content { Files = [.. Without(c.Files, path), new(Shorten(path), new FileInfo(path).Length)], Moved = Without(c.Moved, path) }, ct);

    /// <summary>Forgets a file that is gone, so nothing that gets its name later counts as downloaded.</summary>
    public Task RemoveAsync(string path, CancellationToken ct = default) => ChangeAsync(c => new Content { Files = Without(c.Files, path), Moved = Without(c.Moved, path) }, ct);

    /// <summary>
    /// Notes that a file has moved. It stays what it was: downloaded, or the user's. Doing it again changes nothing. One that
    /// was at the new place before is not listed, because somebody else has put it there.
    /// </summary>
    /// <param name="isGone">False when the old one stays, because something still uses it.</param>
    internal Task NoteMoveAsync(MovedFile file, bool isGone, CancellationToken ct) => ChangeAsync(
        c =>
        {
            var (files, moved) = (c.Files, c.Moved);
            if (file.IsNew && !files.Concat(moved).Any(f => Is(f, file.To, file.SizeBytes)))
            {
                var isDownloaded = files.Any(f => Is(f, file.From, file.SizeBytes));
                (files, moved) = (Without(files, file.To), Without(moved, file.To));
                (isDownloaded ? files : moved).Add(new(Shorten(file.To), file.SizeBytes) { Folder = isDownloaded ? null : Shorten(file.ToFolder) });
            }

            return isGone ? new Content { Files = Without(files, file.From), Moved = Without(moved, file.From) } : new Content { Files = files, Moved = moved };
        },
        ct);

    private string Shorten(string path) => StoredPath.Shorten(Path.GetFullPath(path), _dataFolder);

    private List<DownloadedFile> Without(List<DownloadedFile> files, string path) => [.. files.Where(f => !IsAt(f, path))];

    private bool Is(DownloadedFile file, string path, long size) => file.SizeBytes == size && IsAt(file, path);

    private bool IsAt(DownloadedFile file, string path) =>
        string.Equals(StoredPath.Resolve(file.Path, _dataFolder), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);

    private async Task<Content> ReadAsync(CancellationToken ct) => await JsonStore.LoadAsync<Content>(ListPath, ct).ConfigureAwait(false) ?? new Content();

    /// <summary>Applies a change to what is in the file now, because Setup and the Settings screen both download.</summary>
    private async Task ChangeAsync(Func<Content, Content> change, CancellationToken ct)
    {
        await Storing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var content = change(await ReadAsync(ct).ConfigureAwait(false));
            await JsonStore.SaveAsync(ListPath, content, ct).ConfigureAwait(false);
            _content = content;
        }
        finally
        {
            Storing.Release();
        }
    }

    /// <param name="Path">Relative to the data folder when it is in the folder of the app.</param>
    private sealed record DownloadedFile(string Path, long SizeBytes)
    {
        /// <summary>For a moved file, the folder for models it is in; it may be in a folder inside that. Null for a downloaded one, which is always right in it.</summary>
        public string? Folder { get; init; }
    }

    private sealed record Content
    {
        public int Version { get; init; } = 1;

        public List<DownloadedFile> Files { get; init; } = [];

        public List<DownloadedFile> Moved { get; init; } = [];
    }
}
