using Sarunio.Core.Characters;

namespace Sarunio.Core.Privacy;

/// <param name="Done">Files that are as they should be.</param>
public sealed record ProtectionProgress(int Done, int Total);

/// <summary>
/// Turns the protection of the private files on and off. Stopping or a crash loses nothing: every file is either plain or
/// sealed, both can be read, and <see cref="FinishAsync"/> goes on where it was.
/// </summary>
public static class FileProtection
{
    /// <summary>Seals everything that is there, and from now on whatever is saved.</summary>
    /// <param name="key">A new key, whose recovery key the user has seen. Files that are still sealed from last time keep their old one.</param>
    /// <exception cref="LockedFilesException">There are files that this PC cannot open.</exception>
    /// <inheritdoc cref="FinishAsync"/>
    public static async Task<IReadOnlyList<string>> TurnOnAsync(string dataFolder, DataKey key, IProgress<ProtectionProgress>? progress = null, CancellationToken ct = default)
    {
        var vault = ThrowIfLocked(dataFolder);
        await Vault.SaveAsync(dataFolder, vault.Key ?? key, isOn: true, ct).ConfigureAwait(false);
        return await FinishAsync(dataFolder, progress, ct).ConfigureAwait(false);
    }

    /// <summary>Brings back the plain files.</summary>
    /// <exception cref="LockedFilesException">There are files that this PC cannot open.</exception>
    /// <inheritdoc cref="FinishAsync"/>
    public static async Task<IReadOnlyList<string>> TurnOffAsync(string dataFolder, IProgress<ProtectionProgress>? progress = null, CancellationToken ct = default)
    {
        if (ThrowIfLocked(dataFolder).Key is not { } key)
        {
            return [];
        }

        await Vault.SaveAsync(dataFolder, key, isOn: false, ct).ConfigureAwait(false);
        return await FinishAsync(dataFolder, progress, ct).ConfigureAwait(false);
    }

    /// <summary>Does what is left of turning it on or off. For every start of the app; usually there is nothing to do.</summary>
    /// <returns>Files that could not be changed, for example because they are damaged. They stay as they are.</returns>
    public static async Task<IReadOnlyList<string>> FinishAsync(string dataFolder, IProgress<ProtectionProgress>? progress = null, CancellationToken ct = default)
    {
        if (Vault.Of(dataFolder) is not { Key: { } key } vault)
        {
            return [];
        }

        await PrivateFiles.DeleteLeftoversAsync(dataFolder, ct).ConfigureAwait(false);
        var files = PrivateFiles.List(dataFolder);
        var problems = new List<string>();
        await TryAsync("settings.json", () => AppSettings.ConvertAsync(dataFolder, ct)).ConfigureAwait(false);
        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ProtectionProgress(i, files.Count + 1));
            await TryAsync(files[i], () => PrivateFiles.ConvertAsync(files[i], key, vault.IsOn, ct)).ConfigureAwait(false);
        }

        await TryAsync("history.db", () => new ChatHistoryStore(dataFolder).ConvertAsync(key, vault.IsOn, ct)).ConfigureAwait(false);
        progress?.Report(new ProtectionProgress(files.Count + 1, files.Count + 1));
        if (!vault.IsOn && problems.Count == 0)
        {
            // Nothing needs the key any more.
            File.Delete(Path.Combine(dataFolder, Vault.FileName));
            Vault.Forget(dataFolder);
        }

        return problems;

        async Task TryAsync(string file, Func<Task> convert)
        {
            try
            {
                await convert().ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                DebugLog.Write("Files", $"{file} stays as it is", e.Message);
                problems.Add(file);
            }
        }
    }

    /// <summary>Whether the conversations from before they were protected are still there, for everybody to read.</summary>
    public static bool HasUnprotectedCopy(string dataFolder) => File.Exists(Path.Combine(dataFolder, ChatHistoryStore.UnprotectedCopyName));

    /// <summary>For good, and not into the recycle bin: there everybody could read them again.</summary>
    public static void DeleteUnprotectedCopy(string dataFolder) => File.Delete(Path.Combine(dataFolder, ChatHistoryStore.UnprotectedCopyName));

    /// <summary>For files from another PC, another user or an earlier Windows: opens them, and keeps the key for this user.</summary>
    /// <param name="recoveryKey">As the user types it.</param>
    /// <exception cref="InvalidDataException">It is not the right one; the message says what is wrong.</exception>
    public static async Task UnlockAsync(string dataFolder, string recoveryKey, CancellationToken ct = default)
    {
        var key = DataKey.FromRecoveryKey(recoveryKey)
            ?? throw new InvalidDataException("There is a typing mistake in the recovery key. It has 28 letters and digits.");
        if (Vault.ReadKeyId(dataFolder) is { } id && id != key.Id)
        {
            throw new InvalidDataException("This recovery key belongs to other files.");
        }

        await Vault.SaveAsync(dataFolder, key, Vault.Of(dataFolder).IsOn, ct).ConfigureAwait(false);
    }

    /// <summary>For files whose recovery key is lost: puts them into a folder of their own, so the app can start without them. Plain files stay.</summary>
    /// <returns>That folder. It opens as before, should the recovery key turn up.</returns>
    public static async Task<string> SetAsideAsync(string dataFolder, CancellationToken ct = default)
    {
        var folder = Path.Combine(dataFolder, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"locked {DateTime.Now:yyyy-MM-dd HHmmss}"));
        Directory.CreateDirectory(folder);
        await AppSettings.SetAsideAsync(dataFolder, folder, ct).ConfigureAwait(false);
        new ChatHistoryStore(dataFolder).SetAside(folder);
        foreach (var character in PrivateFiles.List(dataFolder).Where(PrivateFiles.IsSealed).Select(f => Path.GetRelativePath(dataFolder, f).Split(Path.DirectorySeparatorChar)[1]).Distinct().ToList())
        {
            Directory.CreateDirectory(Path.Combine(folder, "characters"));
            Directory.Move(Path.Combine(dataFolder, "characters", character), Path.Combine(folder, "characters", character));
        }

        // Last: should anything above fail, the files are still known to be locked at the next start.
        if (File.Exists(Path.Combine(dataFolder, Vault.FileName)))
        {
            File.Move(Path.Combine(dataFolder, Vault.FileName), Path.Combine(folder, Vault.FileName));
        }

        Vault.Forget(dataFolder);
        return folder;
    }

    /// <summary>Nothing private was ever saved here, as when the app starts for the first time.</summary>
    public static bool IsFresh(string dataFolder) =>
        !new[] { "characters", "history.db", "settings.json", Vault.FileName }.Any(n => Path.Exists(Path.Combine(dataFolder, n)));

    private static Vault ThrowIfLocked(string dataFolder) => Vault.Of(dataFolder) is { IsLocked: false } vault ? vault : throw new LockedFilesException();
}
