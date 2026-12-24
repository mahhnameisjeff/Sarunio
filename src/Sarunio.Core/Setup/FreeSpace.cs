using System.Runtime.InteropServices;

namespace Sarunio.Core.Setup;

/// <summary>What is free on the drive of a folder. Works for network folders too, and for drives that Windows shows as a folder.</summary>
/// <param name="Root">Such as D:\ or \\server\share\.</param>
/// <param name="FreeBytes">Null when it cannot be measured, for example because the drive is not connected.</param>
public sealed partial record DriveSpace(string Root, long? FreeBytes)
{
    /// <summary>Left free, because Windows needs some room.</summary>
    private const long ReserveBytes = 500L << 20;

    /// <summary>In words for the user.</summary>
    public string Name => Root is [var letter, ':', ..] ? $"drive {letter}:" : Path.TrimEndingDirectorySeparator(Root);

    /// <summary>Asks Windows. A network folder may answer slowly, so not for the UI thread.</summary>
    /// <param name="folder">Need not be there yet; then the one it would be in counts.</param>
    public static DriveSpace Of(string folder)
    {
        var path = Path.GetFullPath(folder);
        var root = Path.GetPathRoot(path) ?? "";
        while (!Directory.Exists(path))
        {
            if (Path.GetDirectoryName(path) is not { } parent)
            {
                return new DriveSpace(root, null);
            }

            path = parent;
        }

        // Windows wants the last backslash for network folders.
        path = Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;
        var volume = new char[Math.Max(path.Length, 260) + 1];
        return new DriveSpace(
            GetVolumePathName(path, volume, volume.Length) ? new string(volume, 0, Array.IndexOf(volume, '\0')) : root,
            GetDiskFreeSpaceEx(path, out var free, out _, out _) ? (long)Math.Min(free, long.MaxValue) : null);
    }

    /// <summary>Whether this much fits. True when nobody can tell; writing it will show.</summary>
    public bool Fits(long bytes) => FreeBytes is not { } free || free >= bytes + ReserveBytes;

    /// <exception cref="IOException">There is not enough room.</exception>
    public void Check(long bytes)
    {
        if (!Fits(bytes))
        {
            throw new IOException(FormattableString.CurrentCulture(
                $"This needs {(bytes + ReserveBytes) / (double)(1L << 30):F1} GB of free space on {Name}, but there is only {FreeBytes / (double)(1L << 30):F1} GB."));
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceEx(string folder, out ulong freeForUser, out ulong total, out ulong free);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumePathName(string path, [Out] char[] volume, int length);
}

/// <summary>Room that something takes while it is installed.</summary>
/// <param name="ModelBytes">In the folder for models.</param>
/// <param name="PartBytes">In the folder of the app, where parts are downloaded and unpacked.</param>
public readonly record struct SpaceNeeds(long ModelBytes, long PartBytes)
{
    public long TotalBytes => ModelBytes + PartBytes;
}

/// <summary>Free space where downloads go. Models may go to another drive than the app and its parts.</summary>
public sealed record FreeSpace(DriveSpace Models, DriveSpace App)
{
    /// <summary>Asks Windows, so not for the UI thread.</summary>
    public static FreeSpace Look(string modelFolder, string appFolder) => new(DriveSpace.Of(modelFolder), DriveSpace.Of(appFolder));

    /// <summary>For a PC with everything on one drive that has this much room.</summary>
    public static FreeSpace OnOneDrive(long freeBytes) => new(new DriveSpace("", freeBytes), new DriveSpace("", freeBytes));

    /// <summary>What each drive has to take; only one when both are the same, because then they share the room. Leaves out a drive that gets nothing.</summary>
    public IReadOnlyList<(DriveSpace Drive, long Bytes)> Divide(SpaceNeeds needs)
    {
        (DriveSpace Drive, long Bytes)[] shares = string.Equals(Models.Root, App.Root, StringComparison.OrdinalIgnoreCase)
            ? [(Models, needs.TotalBytes)] : [(Models, needs.ModelBytes), (App, needs.PartBytes)];
        return [.. shares.Where(s => s.Bytes > 0)];
    }

    /// <returns>A drive that has too little room, and what it would have to take; null when everything fits.</returns>
    public (DriveSpace Drive, long Bytes)? FindShortage(SpaceNeeds needs) =>
        Divide(needs).Where(s => !s.Drive.Fits(s.Bytes)).Select(s => ((DriveSpace, long)?)s).FirstOrDefault();
}
