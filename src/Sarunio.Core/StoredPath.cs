namespace Sarunio.Core;

/// <summary>
/// Files inside the app's own folder are stored relative to the data folder, so the whole folder can be moved or copied
/// to another PC. Other files are stored with their full path.
/// </summary>
internal static class StoredPath
{
    /// <returns>The path to store; the same one when the file is outside the app's folder.</returns>
    public static string Shorten(string path, string dataFolder)
    {
        var data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataFolder));
        var app = Path.GetDirectoryName(data);
        return app is not null && Path.GetPathRoot(app) != app && path.StartsWith(app + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? Path.GetRelativePath(data, path).Replace('\\', '/')
            : path;
    }

    /// <returns>The full path.</returns>
    public static string Resolve(string path, string dataFolder) => Path.GetFullPath(path, Path.GetFullPath(dataFolder));
}
