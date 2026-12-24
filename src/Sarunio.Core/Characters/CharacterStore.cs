using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Sarunio.Core.Privacy;

namespace Sarunio.Core.Characters;

/// <summary>Reads and writes characters, each in its own folder: characters/&lt;id&gt;/character.json.</summary>
public sealed partial class CharacterStore(string dataFolder)
{
    private const string FileName = "character.json";
    private const string PortraitName = "portrait.png";
    private const string PicturesName = "pictures";

    public string Folder { get; } = Path.Combine(dataFolder, "characters");

    /// <summary>Ids of all characters, in alphabetical order.</summary>
    public IReadOnlyList<string> ListIds() => !Directory.Exists(Folder)
        ? []
        : [.. Directory.EnumerateDirectories(Folder)
            .Where(d => BusyFile.Exists(Path.Combine(d, FileName)))
            .Select(d => Path.GetFileName(d))
            .Where(IsValidId)
            .Order(StringComparer.OrdinalIgnoreCase)];

    /// <returns>Null when there is no such character.</returns>
    /// <exception cref="InvalidDataException">The file has a mistake; the message says where.</exception>
    public async Task<Character?> LoadAsync(string id, CancellationToken ct = default)
    {
        if (!IsValidId(id))
        {
            return null;
        }

        var character = await JsonStore.LoadAsync<Character>(PathOf(id), ct).ConfigureAwait(false);

        // The folder decides, so a copied folder is a new character even when its file still has the old id.
        return character is null ? null : character with { Id = id };
    }

    public Task SaveAsync(Character character, CancellationToken ct = default) => IsValidId(character.Id)
        ? JsonStore.SaveAsync(PathOf(character.Id), character, ct)
        : throw new ArgumentException($"'{character.Id}' cannot be a character id. Use letters, digits, '-' and '_'.", nameof(character));

    /// <summary>Turns "Old Smith" into "old-smith", numbered when there already is one.</summary>
    /// <param name="taken">More ids to avoid: scenes still know a deleted character by its id, and nobody else may take its place there.</param>
    public string CreateId(string name, IReadOnlySet<string>? taken = null)
    {
        var id = new StringBuilder();
        foreach (var c in name.ToLowerInvariant().Take(60))
        {
            if (char.IsLetter(c) || char.IsAsciiDigit(c))
            {
                id.Append(c);
            }
            else if (id.Length > 0 && id[^1] != '-')
            {
                id.Append('-');
            }
        }

        var wanted = id.ToString().Trim('-') is { Length: > 0 } usable ? usable : "character";
        var free = wanted;
        for (var number = 2; Directory.Exists(Path.Combine(Folder, free)) || taken?.Contains(free) == true; number++)
        {
            free = $"{wanted}-{number}";
        }

        return free;
    }

    /// <summary>Where the character's files are: its description, picture and own voice.</summary>
    public string FolderOf(string id)
    {
        ThrowIfInvalid(id);
        return Path.Combine(Folder, id);
    }

    /// <summary>The names of the character's files beside its description, as <see cref="FindPlace"/> takes them.</summary>
    internal IReadOnlyList<string> ListFiles(string id)
    {
        var pictures = ListPictures(id).Select(p => $"{PicturesName}/{Path.GetFileName(p)}");
        return [.. new[] { PortraitName, OwnVoice.FileName }.Where(name => File.Exists(Path.Combine(FolderOf(id), name))), .. pictures];
    }

    /// <param name="name">Inside the character's folder, for example "pictures/20261223-101500-000.png".</param>
    /// <returns>Where that file belongs. Null for a name the app does not use, so one from elsewhere can never point outside the folder.</returns>
    internal string? FindPlace(string id, string name) =>
        name is PortraitName or OwnVoice.FileName ? Path.Combine(FolderOf(id), name)
        : name.StartsWith(PicturesName + "/", StringComparison.Ordinal) && name[(PicturesName.Length + 1)..] is var picture && IsPictureName(picture) ? Path.Combine(PicturesOf(id), picture)
        : null;

    /// <returns>Path of the character's picture, or null when it has none.</returns>
    public string? FindPortrait(string id) => IsValidId(id) && Path.Combine(Folder, id, PortraitName) is var path && File.Exists(path) ? path : null;

    /// <summary>Keeps the picture in the character's pictures and makes it the portrait.</summary>
    public async Task SavePortraitAsync(string id, byte[] png, CancellationToken ct = default)
    {
        var path = await AddPictureAsync(id, png, ct).ConfigureAwait(false);
        await UseAsPortraitAsync(id, path, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// All pictures of the character, newest first. One of them is the portrait, as a copy in portrait.png, which every
    /// other part of the app knows. A portrait from before there were pictures becomes the first one.
    /// </summary>
    public IReadOnlyList<string> ListPictures(string id)
    {
        KeepOldPortrait(id);
        var folder = PicturesOf(id);
        return Directory.Exists(folder)
            ? [.. Directory.EnumerateFiles(folder, "*.png").Where(f => IsPictureName(Path.GetFileName(f))).Order(StringComparer.Ordinal).Reverse()]
            : [];
    }

    /// <returns>Where the picture is now.</returns>
    public async Task<string> AddPictureAsync(string id, byte[] png, CancellationToken ct = default)
    {
        KeepOldPortrait(id);
        var folder = PicturesOf(id);
        for (var time = DateTime.UtcNow; ; time = time.AddMilliseconds(1))
        {
            var path = Path.Combine(folder, time.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture) + ".png");
            try
            {
                // Two pictures in the same millisecond never overwrite each other.
                await PrivateFiles.WriteAsync(path, png, mayReplace: false, ct).ConfigureAwait(false);
                return path;
            }
            catch (IOException) when (File.Exists(path))
            {
            }
        }
    }

    /// <returns>Path of a picture by its file name, as a conversation stores it, or null when it is no longer there.</returns>
    public string? FindPicture(string id, string fileName) =>
        IsValidId(id) && IsPictureName(fileName) && Path.Combine(PicturesOf(id), fileName) is var path && File.Exists(path) ? path : null;

    /// <exception cref="ArgumentException">The file is not one of the character's pictures.</exception>
    public async Task UseAsPortraitAsync(string id, string picture, CancellationToken ct = default)
    {
        var path = CheckPicture(id, picture);
        await PrivateFiles.WriteAsync(Path.Combine(Folder, id, PortraitName), await PrivateFiles.ReadAsync(path, ct).ConfigureAwait(false), ct: ct).ConfigureAwait(false);
    }

    /// <summary>True when the picture is the one shown as the portrait.</summary>
    public bool IsPortrait(string id, string picture)
    {
        var path = CheckPicture(id, picture);
        var portrait = Path.Combine(Folder, id, PortraitName);
        return File.Exists(portrait) && PrivateFiles.LengthOf(portrait) == PrivateFiles.LengthOf(path)
            && PrivateFiles.Read(portrait).AsSpan().SequenceEqual(PrivateFiles.Read(path));
    }

    /// <summary>
    /// Moves a picture to the Windows recycle bin. When it was the portrait, the newest other picture takes its place,
    /// and without one the character has no portrait any more.
    /// </summary>
    /// <exception cref="IOException">Windows could not move it.</exception>
    public async Task DeletePictureAsync(string id, string picture, CancellationToken ct = default)
    {
        var path = CheckPicture(id, picture);
        var wasPortrait = IsPortrait(id, path);
        Recycle(path);
        if (!wasPortrait)
        {
            return;
        }

        if (ListPictures(id).FirstOrDefault() is { } next)
        {
            await UseAsPortraitAsync(id, next, ct).ConfigureAwait(false);
        }
        else
        {
            Recycle(Path.Combine(Folder, id, PortraitName));
        }
    }

    /// <summary>A portrait from before there were pictures becomes the first picture, once.</summary>
    private void KeepOldPortrait(string id)
    {
        var folder = PicturesOf(id);
        var portrait = Path.Combine(Folder, id, PortraitName);
        if (!Directory.Exists(folder) && File.Exists(portrait))
        {
            Directory.CreateDirectory(folder);
            File.Copy(portrait, Path.Combine(folder, File.GetLastWriteTimeUtc(portrait).ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture) + ".png"));
        }
    }

    private string PicturesOf(string id)
    {
        ThrowIfInvalid(id);
        return Path.Combine(Folder, id, PicturesName);
    }

    /// <summary>Only the app's own names, so a path from elsewhere can never point outside the folder.</summary>
    private static bool IsPictureName(string name) => PictureName().IsMatch(name);

    [GeneratedRegex(@"\A\d{8}-\d{6}-\d{3}\.png\z")]
    private static partial Regex PictureName();

    private string CheckPicture(string id, string picture)
    {
        var path = Path.GetFullPath(picture);
        return Path.GetDirectoryName(path) is { } folder && string.Equals(folder, Path.GetFullPath(PicturesOf(id)), StringComparison.OrdinalIgnoreCase)
            && IsPictureName(Path.GetFileName(path)) && File.Exists(path)
            ? path
            : throw new ArgumentException($"'{picture}' is not one of the character's pictures.", nameof(picture));
    }

    /// <summary>Moves the character's files to the Windows recycle bin. See <see cref="ChatHistoryStore.DeleteCharacterAsync"/> for the rest.</summary>
    /// <exception cref="IOException">Windows could not move it.</exception>
    public void Delete(string id)
    {
        ThrowIfInvalid(id);
        Recycle(Path.Combine(Folder, id));
    }

    private static void Recycle(string path)
    {
        var operation = new FileOperation { Function = 3, From = Path.GetFullPath(path) + "\0\0", Flags = RecycleSilently };
        if (SHFileOperationW(ref operation) is not 0 and var error)
        {
            throw new IOException($"Windows could not move {Path.GetFileName(path)} to the recycle bin (error {error}).");
        }
    }

    private static void ThrowIfInvalid(string id)
    {
        if (!IsValidId(id))
        {
            throw new ArgumentException($"'{id}' cannot be a character id.", nameof(id));
        }
    }

    private string PathOf(string id) => Path.Combine(Folder, id, FileName);

    /// <summary>Ids become folder names, so nothing that could point outside the characters folder is allowed.</summary>
    private static bool IsValidId(string id) => ValidId().IsMatch(id);

    [GeneratedRegex(@"\A[\p{L}\p{Nd}][\p{L}\p{Nd}_-]{0,99}\z")]
    private static partial Regex ValidId();

    /// <summary>Undo, no questions, no progress window, no error boxes.</summary>
    private const ushort RecycleSilently = 0x40 | 0x10 | 0x4 | 0x400;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref FileOperation operation);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public nint Window;
        public uint Function;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string From;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? To;
        public ushort Flags;
        public int AnyAborted;
        public nint NameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? ProgressTitle;
    }
}
