namespace Sarunio.Core;

/// <summary>
/// Writes unexpected errors to data/crash.log, so a problem on somebody else's PC can be explained. Stays on this PC.
/// </summary>
public static class CrashLog
{
    private const long MaxBytes = 1 << 20;

    private static readonly Lock Writing = new();

    public static string PathIn(string dataFolder) => Path.Combine(dataFolder, "crash.log");

    /// <summary>Never throws: it is called when something has already gone wrong.</summary>
    /// <param name="where">What the app was doing.</param>
    public static void Write(string dataFolder, string where, Exception problem)
    {
        DebugLog.Write("Problem", where, problem.ToString());
        try
        {
            lock (Writing)
            {
                Directory.CreateDirectory(dataFolder);
                var path = PathIn(dataFolder);
                if (new FileInfo(path) is { Exists: true, Length: > MaxBytes })
                {
                    File.Move(path, path + ".old", overwrite: true);
                }

                var version = typeof(CrashLog).Assembly.GetName().Version?.ToString(3);
                File.AppendAllText(path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}  version {version}, {Environment.OSVersion.VersionString}\n{where}\n{problem}\n\n");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Nowhere to write to.
        }
    }
}
