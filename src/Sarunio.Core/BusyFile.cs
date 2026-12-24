using System.Diagnostics;

namespace Sarunio.Core;

/// <summary>
/// Tries again while somebody else has a file open. Virus scanners, OneDrive and other parts of the app hold a file only for
/// a moment, but until then Windows does not let anyone replace it.
/// </summary>
internal static class BusyFile
{
    private const int SharingViolation = unchecked((int)0x80070020);

    private const int LockViolation = unchecked((int)0x80070021);

    /// <summary>Held only while a file gets its new content.</summary>
    private static readonly Lock Moving = new();

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    /// <summary>Always the same: with pauses that grow, a file that is read all the time is rarely free when it is tried.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(10);

    /// <exception cref="IOException">The file stayed in use, or something else is wrong with it.</exception>
    /// <exception cref="UnauthorizedAccessException">The file stayed in use, or may not be changed.</exception>
    public static async Task<T> WhenFreeAsync<T>(Func<T> action, CancellationToken ct)
    {
        var since = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return action();
            }
            catch (Exception e) when (MayBeBusy(e) && Stopwatch.GetElapsedTime(since) < Patience)
            {
                await Task.Delay(Pause, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>For the few places that cannot await. Never for the UI thread.</summary>
    /// <inheritdoc cref="WhenFreeAsync"/>
    public static T WhenFree<T>(Func<T> action)
    {
        var since = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return action();
            }
            catch (Exception e) when (MayBeBusy(e) && Stopwatch.GetElapsedTime(since) < Patience)
            {
                Thread.Sleep(Pause);
            }
        }
    }

    /// <summary>Opens a file so that others can go on writing and replacing it.</summary>
    public static FileStream OpenRead(string path) =>
        WhenFree(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1));

    public static string ReadText(string path)
    {
        using var reader = new StreamReader(OpenRead(path));
        return reader.ReadToEnd();
    }

    /// <summary>Replaces a file in one step: others find the old one or the new one, never none and never half of one.</summary>
    /// <param name="mayReplace">False fails when there is a file with that name already.</param>
    public static Task ReplaceAsync(string from, string to, bool mayReplace, CancellationToken ct) => WhenFreeAsync(() => Move(from, to, mayReplace), ct);

    /// <inheritdoc cref="ReplaceAsync"/>
    public static void Replace(string from, string to) => WhenFree(() => Move(from, to, mayReplace: true));

    /// <summary>For cleaning up after a problem. Does not throw, because the user should read about that problem and not about this one.</summary>
    public static async Task TryDeleteAsync(string path)
    {
        try
        {
            await WhenFreeAsync(
                () =>
                {
                    File.Delete(path);
                    return true;
                },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // In use for longer than anyone should wait.
        }
    }

    /// <summary>
    /// Whether a file is there. In the moment in which it is replaced, Windows can say that it is not. Whoever believes that
    /// starts with nothing, and may then save that over what the user has.
    /// </summary>
    public static bool Exists(string path)
    {
        if (File.Exists(path))
        {
            return true;
        }

        lock (Moving)
        {
            return File.Exists(path);
        }
    }

    private static bool Move(string from, string to, bool mayReplace)
    {
        lock (Moving)
        {
            File.Move(from, to, mayReplace);
            return true;
        }
    }

    /// <summary>Windows says "access denied" both for a file that is open and for one that may never be replaced.</summary>
    private static bool MayBeBusy(Exception e) => e is UnauthorizedAccessException || (e is FileNotFoundException { FileName: { } path } && Exists(path)) || e.HResult is SharingViolation or LockViolation;
}
