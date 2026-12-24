namespace Sarunio.Core.Setup;

/// <summary>
/// Where downloaded models go: the folder next to the data folder, or one the user has chosen, for example on a larger
/// drive. Models from before stay where they are and keep working, because the library knows each file by its own path.
/// </summary>
/// <param name="FullPath">The folder itself.</param>
/// <param name="IsChosen">The user has chosen it, so it has to be there. The other one is made when it is needed.</param>
public sealed record ModelsFolder(string FullPath, bool IsChosen)
{
    private static readonly string[] OneDriveVariables = ["OneDrive", "OneDriveConsumer", "OneDriveCommercial"];

    /// <summary>OneDrive would upload every model, and may leave only a placeholder of it on this PC.</summary>
    public bool IsInOneDrive => OneDriveVariables.Select(Environment.GetEnvironmentVariable).Any(d => !string.IsNullOrWhiteSpace(d) && IsInside(FullPath, d));

    /// <summary>The folder that is used as long as the user has not chosen another one.</summary>
    public static ModelsFolder DefaultFor(string dataFolder) => new(Path.Combine(FindAppFolder(dataFolder), "models"), false);

    /// <exception cref="InvalidDataException">The settings cannot be read.</exception>
    public static async Task<ModelsFolder> LoadAsync(string dataFolder, CancellationToken ct = default)
    {
        var stored = (await AppSettings.LoadAsync(dataFolder, ct).ConfigureAwait(false)).ModelsFolder;
        return Find(stored.Length == 0 ? null : StoredPath.Resolve(stored, dataFolder), dataFolder);
    }

    /// <summary>From now on, models go to another folder. Nothing is moved.</summary>
    /// <param name="folder">Null for the one next to the data folder.</param>
    /// <exception cref="IOException">The app cannot use it. The message is for the user, and nothing has changed.</exception>
    public static async Task<ModelsFolder> ChooseAsync(string dataFolder, string? folder, CancellationToken ct = default)
    {
        var chosen = Find(folder, dataFolder);
        if (chosen.IsChosen)
        {
            if (chosen.FindProblem() is { } problem)
            {
                throw new IOException(problem);
            }

            // Whoever removes a part of the app deletes its whole folder, and would lose the models with it.
            var app = FindAppFolder(dataFolder);
            if (new[] { dataFolder, Path.Combine(app, "tools"), Path.Combine(app, "downloads") }.Any(own => IsInside(chosen.FullPath, own)))
            {
                throw new IOException($"The app keeps its own files in {chosen.FullPath} and may delete them. Choose another folder.");
            }

            if (AppFolders.IsInstalled && IsInside(chosen.FullPath, AppFolders.Program))
            {
                throw new IOException($"The program itself is in {AppFolders.Program}, and what else is there may be lost with a new version. Choose another folder.");
            }

            if (!PcCheck.CanWrite(chosen.FullPath))
            {
                throw new IOException($"The app may not save anything in {chosen.FullPath}. Choose another folder.");
            }
        }

        await AppSettings.UpdateAsync(dataFolder, s => s with { ModelsFolder = chosen.IsChosen ? StoredPath.Shorten(chosen.FullPath, dataFolder) : "" }, ct).ConfigureAwait(false);
        return chosen;
    }

    /// <summary>
    /// Whether models can be there at the moment. A chosen folder that is gone is not made again: most likely its drive is
    /// not connected, and another one may have got its letter. Asks the disk, and a network folder may answer slowly.
    /// </summary>
    /// <returns>What is wrong, in one sentence for the user; null when nothing is.</returns>
    public string? FindProblem() => IsChosen && !Directory.Exists(FullPath)
        ? $"The folder for models, {FullPath}, cannot be found, so connect its drive or choose another folder." : null;

    /// <summary>Whether a file lies in this folder, or would if its drive were connected.</summary>
    public bool Holds(string? file) => file is not null && IsInside(file, FullPath);

    private static ModelsFolder Find(string? folder, string dataFolder)
    {
        var standard = DefaultFor(dataFolder);
        var path = folder is null ? standard.FullPath : Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return string.Equals(path, standard.FullPath, StringComparison.OrdinalIgnoreCase) ? standard : new ModelsFolder(path, true);
    }

    private static string FindAppFolder(string dataFolder)
    {
        var data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataFolder));
        return Path.GetDirectoryName(data) ?? data;
    }

    internal static bool IsInside(string path, string folder)
    {
        static string Close(string p) => Path.EndsInDirectorySeparator(p) ? p : p + Path.DirectorySeparatorChar;
        return Close(Path.GetFullPath(path)).StartsWith(Close(Path.GetFullPath(folder)), StringComparison.OrdinalIgnoreCase);
    }
}
