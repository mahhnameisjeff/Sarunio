using System.Runtime.InteropServices;
using Sarunio.Core.Models;
using Sarunio.Core.Models.Files;

namespace Sarunio.Core.Setup;

/// <summary>What would move to the folder for models.</summary>
/// <param name="ModelCount">Models of which at least one file would move.</param>
/// <param name="Folders">Where they are now.</param>
public sealed record ModelMove(int ModelCount, long TotalBytes, IReadOnlyList<string> Folders)
{
    internal IReadOnlyList<MoveStep> Steps { get; init; } = [];
}

/// <summary>What did not go as wished. Everything else has moved.</summary>
/// <param name="NameTaken">Names of files in the new folder that are something else than the ones to move there. The models they belong to stay.</param>
/// <param name="InUse">Full paths of old files that another program holds open. The models use the new ones already, and these are deleted later.</param>
public sealed record MoveResult(IReadOnlyList<string> NameTaken, IReadOnlyList<string> InUse);

/// <summary>Files that change their place together, because an engine finds some of them by their place next to the others.</summary>
internal sealed record MoveStep(IReadOnlyList<MovedFile> Files);

/// <param name="FromFolder">The folder for models it was in. Folders inside it that become empty are deleted.</param>
/// <param name="ToFolder">The folder for models it goes to.</param>
internal sealed record MovedFile(string From, string FromFolder, string To, string ToFolder, long SizeBytes)
{
    /// <summary>The move makes it. False when the same file was in the new folder before.</summary>
    public bool IsNew { get; init; }
}

/// <summary>
/// Moves models to the folder for models, on the same drive or another one. It can be stopped at any moment, also by a
/// power cut: a file is first complete at its new place, then the library points there, and only then the old one is
/// deleted. What is under way is noted in moving.json, so what was interrupted is cleaned up at the next start.
/// </summary>
/// <remarks>
/// Only what the app has put somewhere is moved: everything in its own folder for models, and in other folders the files
/// it has downloaded or moved there. Models the user keeps elsewhere stay. Unload the models first.
/// </remarks>
public sealed partial class ModelMover(ModelLibrary library, StarterCatalog catalog)
{
    private const string JournalName = "moving.json";
    private const string LockName = "moving.lock";

    /// <summary>A copy that is not complete.</summary>
    private const string PartialEnding = ".moving";

    /// <summary>An old file that is about to be deleted.</summary>
    private const string AsideEnding = ".moved";

    private const int BlockBytes = 1 << 20;

    /// <summary>Written to the drive this often. Otherwise Windows collects gigabytes in memory, and stopping has to wait for them.</summary>
    private const int FlushBytes = 64 << 20;

    private static readonly SemaphoreSlim Moving = new(1, 1);

    private string JournalPath => Path.Combine(library.DataFolder, JournalName);

    /// <summary>For tests, which have only one drive: false copies as if there were two.</summary>
    internal bool UsesLinks { get; init; } = true;

    /// <summary>Whether an earlier move has left something to clean up.</summary>
    public static bool IsUnfinished(string dataFolder) => File.Exists(Path.Combine(dataFolder, JournalName));

    /// <summary>Changes nothing. Looks at the disk, so not for the UI thread.</summary>
    public async Task<ModelMove> PlanAsync(ModelsFolder folder, CancellationToken ct = default)
    {
        await library.RefreshAsync(ct).ConfigureAwait(false);
        return Plan(folder, await DownloadedFiles.LoadAsync(library.DataFolder, ct).ConfigureAwait(false));
    }

    /// <summary>Moves one model after the other. Those that are done when it is stopped stay at the new place, the others at the old one.</summary>
    /// <exception cref="IOException">There is no room, or a drive is gone. The message is for the user, and every model still works.</exception>
    public async Task<MoveResult> MoveAsync(ModelsFolder folder, IProgress<SetupProgress>? progress = null, CancellationToken ct = default)
    {
        if (folder.FindProblem() is { } problem)
        {
            throw new IOException(problem);
        }

        await Moving.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var held = Lock() ?? throw new IOException("Another Sarunio is moving models at the moment. Wait until it is done.");
            var open = await SettleAsync(await ReadJournalAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            var move = await PlanAsync(folder, ct).ConfigureAwait(false);
            var target = DriveSpace.Of(folder.FullPath);
            if (move.Steps.SelectMany(s => s.Files).Where(f => !File.Exists(f.To) && !IsOn(target, f.From)).Sum(f => f.SizeBytes) is > 0 and var needed)
            {
                target.Check(needed);
            }

            var (done, taken) = (0L, new List<string>());
            foreach (var planned in move.Steps)
            {
                var name = Path.GetFileName(planned.Files[0].From);
                void Report(long bytes) => progress?.Report(new SetupProgress(name, name, SetupPhase.Moving, done + bytes, move.TotalBytes));
                Report(0);
                if (folder.FindProblem() is { } away)
                {
                    // Before anything makes the folder again, on a drive that has got the letter meanwhile.
                    throw new IOException(away);
                }

                var (step, conflict) = await CheckTargetsAsync(planned, ct).ConfigureAwait(false);
                if (conflict is null)
                {
                    open = await MoveAsync(step, open, target, Report, ct).ConfigureAwait(false);
                }
                else
                {
                    taken.Add(conflict);
                }

                done += planned.Files.Sum(f => f.SizeBytes);
            }

            var used = FindUsed();
            return new MoveResult(taken, [.. open.SelectMany(s => s.Files).Where(f => used.Contains(f.To) && !used.Contains(f.From) && File.Exists(f.From)).Select(f => f.From)]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && folder.FindProblem() is { } gone)
        {
            // Its drive was unplugged meanwhile, which Windows describes in words nobody understands.
            throw new IOException(gone, e);
        }
        finally
        {
            Moving.Release();
        }
    }

    /// <summary>Cleans up after a move that was interrupted, or that could not delete an old file. For the start of the app.</summary>
    public async Task FinishAsync(CancellationToken ct = default)
    {
        await Moving.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var held = Lock();
            if (held is not null)
            {
                await SettleAsync(await ReadJournalAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            }
        }
        finally
        {
            Moving.Release();
        }
    }

    /// <summary>
    /// The app and the command line tool can run at the same time, and one would take what the other is copying for a leftover.
    /// </summary>
    /// <returns>Null when another process is moving.</returns>
    private FileStream? Lock()
    {
        try
        {
            return new FileStream(Path.Combine(library.DataFolder, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private ModelMove Plan(ModelsFolder folder, DownloadedFiles downloaded)
    {
        var standard = ModelsFolder.DefaultFor(library.DataFolder);
        string? FolderOf(string? file) => file is null || folder.Holds(file) || !File.Exists(file) ? null
            : standard.Holds(file) ? standard.FullPath : downloaded.FindFolder(file);

        var steps = new List<MoveStep>();
        void Add(IEnumerable<string> files, string from)
        {
            var together = files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!together.All(f => ModelsFolder.IsInside(f, from)))
            {
                // It would leave the new folder again, so this model can only stay.
                return;
            }

            // Two models may need the same file next to them.
            var shared = steps.Where(s => s.Files.Any(f => together.Contains(f.From, StringComparer.OrdinalIgnoreCase))).ToList();
            steps.RemoveAll(shared.Contains);
            steps.Add(new MoveStep([.. shared.SelectMany(s => s.Files).Concat(together.Select(f =>
                new MovedFile(f, from, Path.Combine(folder.FullPath, Path.GetRelativePath(from, f)), folder.FullPath, new FileInfo(f).Length))).DistinctBy(f => f.From, StringComparer.OrdinalIgnoreCase)]));
        }

        foreach (var entry in library.Entries)
        {
            if (FolderOf(entry.Source.Path) is { } from)
            {
                Add(ListFilesBeside(entry).Prepend(Path.GetFullPath(entry.Source.Path!)), from);
            }
        }

        // Files that settings name, such as a VAE, are found wherever they are, so each can go alone.
        foreach (var file in library.Entries.SelectMany(e => e.ListFiles()).Where(f => !steps.Any(s => s.Files.Any(m => IsSame(m.From, f)))).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            if (!library.Entries.Any(e => IsSame(e.Source.Path, file)) && FolderOf(file) is { } from)
            {
                Add(ListOtherParts(file).Prepend(file), from);
            }
        }

        var moving = steps.SelectMany(s => s.Files).ToList();
        return new ModelMove(library.Entries.Count(e => e.ListFiles().Any(f => moving.Any(m => IsSame(m.From, f)))), moving.Sum(f => f.SizeBytes),
            [.. moving.Select(f => f.FromFolder).Distinct(StringComparer.OrdinalIgnoreCase)]) { Steps = steps };
    }

    private async Task<List<MoveStep>> MoveAsync(MoveStep step, List<MoveStep> open, DriveSpace target, Action<long> report, CancellationToken ct)
    {
        List<MoveStep> all = [.. open, step];
        await SaveJournalAsync(all, ct).ConfigureAwait(false);
        try
        {
            var before = 0L;
            foreach (var file in step.Files)
            {
                if (file.IsNew)
                {
                    await CopyAsync(file, UsesLinks && IsOn(target, file.From), done => report(before + done), ct).ConfigureAwait(false);
                }

                before += file.SizeBytes;
                report(before);
            }

            await library.RepointAsync(step.Files.ToDictionary(f => f.From, f => f.To, StringComparer.OrdinalIgnoreCase), ct).ConfigureAwait(false);
        }
        catch
        {
            await SettleAsync(all, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        return await SettleAsync(all, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes what is not needed any more: the old file when the library points at the new one, and the new one when it
    /// does not. Never the only one there is, and never one that a model uses.
    /// </summary>
    /// <returns>Steps that could not be cleaned up yet, because a file is in use or a drive is not connected. They stay in the journal.</returns>
    private async Task<List<MoveStep>> SettleAsync(IReadOnlyList<MoveStep> steps, CancellationToken ct)
    {
        if (steps.Count == 0)
        {
            return [];
        }

        await library.RefreshAsync(ct).ConfigureAwait(false);
        var downloaded = await DownloadedFiles.LoadAsync(library.DataFolder, ct).ConfigureAwait(false);
        var used = FindUsed();
        var open = new List<MoveStep>();
        foreach (var step in steps)
        {
            var isSettled = true;
            foreach (var file in step.Files)
            {
                if (used.Contains(file.To))
                {
                    var isLeft = !used.Contains(file.From);
                    await downloaded.NoteMoveAsync(file, isLeft, ct).ConfigureAwait(false);
                    isSettled &= !isLeft || TryDelete(file.From, file.FromFolder, file.To, file.SizeBytes);
                }
                else if (file.IsNew)
                {
                    isSettled &= TryDeletePartial(file.To + PartialEnding) && TryDelete(file.To, file.ToFolder, file.From, file.SizeBytes);
                }
            }

            if (!isSettled)
            {
                open.Add(step);
            }
        }

        await SaveJournalAsync(open, ct).ConfigureAwait(false);
        return open;
    }

    private HashSet<string> FindUsed() => library.Entries.SelectMany(e => e.ListFiles().Concat(e.ListFiles().SelectMany(ListOtherParts)).Concat(ListFilesBeside(e))).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>A text encoder may be split into parts too, of which its model names the first.</summary>
    private static IEnumerable<string> ListOtherParts(string file) => ModelFileInspector.ListOtherParts(file).Where(File.Exists);

    /// <summary>Files that are found by their place next to the model, as opposed to those its settings name.</summary>
    private IEnumerable<string> ListFilesBeside(ModelEntry entry) => library.ListFilesBeside(entry).Concat(Path.GetDirectoryName(entry.Source.Path) is { Length: > 0 } folder
        ? (catalog.Find(entry)?.Companions ?? []).Where(c => c.Setting.Length == 0).Select(c => Path.GetFullPath(Path.Combine(folder, c.FileName))).Where(File.Exists) : []);

    /// <returns>Also the name of a file that is there and is something else, or null.</returns>
    private static async Task<(MoveStep Step, string? Conflict)> CheckTargetsAsync(MoveStep step, CancellationToken ct)
    {
        var files = new List<MovedFile>();
        foreach (var file in step.Files)
        {
            var isThere = File.Exists(file.To);
            if (isThere && !await HaveSameContentAsync(file.From, file.To, ct).ConfigureAwait(false))
            {
                return (step, Path.GetRelativePath(file.ToFolder, file.To));
            }

            files.Add(file with { IsNew = !isThere });
        }

        return (new MoveStep(files), null);
    }

    private static async Task<bool> HaveSameContentAsync(string first, string second, CancellationToken ct)
    {
        await using var one = Open(first);
        await using var other = Open(second);
        if (one.Length != other.Length)
        {
            return false;
        }

        var (left, right) = (new byte[BlockBytes], new byte[BlockBytes]);
        while (await one.ReadAtLeastAsync(left, BlockBytes, throwOnEndOfStream: false, ct).ConfigureAwait(false) is > 0 and var count)
        {
            await other.ReadExactlyAsync(right.AsMemory(0, count), ct).ConfigureAwait(false);
            if (!left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Makes the new file. It only gets its name once it is complete and on the drive.</summary>
    private static async Task CopyAsync(MovedFile file, bool isSameDrive, Action<long> report, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(file.To)!);

        // On the same drive, a second name for the same content takes no time and no room. Some drives cannot do that.
        if (isSameDrive && new FileInfo(file.From).LinkTarget is null && CreateHardLink(file.To, file.From, 0))
        {
            FlushName(file.To);
            return;
        }

        DriveSpace.Of(file.ToFolder).Check(file.SizeBytes);
        var partial = file.To + PartialEnding;
        await using (var source = Open(file.From))
        await using (var target = new FileStream(partial, new FileStreamOptions
        {
            Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.Read, Options = FileOptions.Asynchronous, BufferSize = 0, PreallocationSize = file.SizeBytes,
        }))
        {
            var buffer = new byte[BlockBytes];
            var (done, flushed) = (0L, 0L);
            while (await source.ReadAsync(buffer, ct).ConfigureAwait(false) is > 0 and var count)
            {
                await target.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                done += count;
                if (done - flushed >= FlushBytes)
                {
                    target.Flush(flushToDisk: true);
                    flushed = done;
                }

                report(done);
            }

            target.Flush(flushToDisk: true);
            if (done != file.SizeBytes)
            {
                throw new IOException($"{Path.GetFileName(file.From)} was changed while it was moved, so it stays where it is. Try again.");
            }
        }

        File.Move(partial, file.To);
        FlushName(file.To);
    }

    /// <summary>
    /// Has Windows write the name of a new file to the drive too. The old file may be on another drive, and after a power cut
    /// that one could be gone and this one not there yet.
    /// </summary>
    private static void FlushName(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            file.Flush(flushToDisk: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Somebody is reading it, or it is write-protected. Windows then writes the name a little later.
        }
    }

    private static FileStream Open(string path) => new(path, new FileStreamOptions
    {
        Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.Read, Options = FileOptions.Asynchronous | FileOptions.SequentialScan, BufferSize = 0,
    });

    /// <summary>
    /// Deletes a file whose content is elsewhere too. It is renamed first, and only deleted when the other one is still
    /// there after that: one file can have two paths, for example when its folder is also reached over the network or
    /// through a link, and deleting it would lose the model.
    /// </summary>
    /// <returns>False when it has to be tried again later.</returns>
    private static bool TryDelete(string path, string folder, string twin, long size)
    {
        if (!Directory.Exists(Path.GetPathRoot(path)))
        {
            return false;
        }

        var aside = path + AsideEnding;
        try
        {
            // It is there already when an earlier attempt was interrupted.
            if (!File.Exists(aside))
            {
                if (new FileInfo(path) is not { Exists: true } file || file.Length != size)
                {
                    // Gone, or something else has its name by now.
                    DeleteEmptyFolders(path, folder);
                    return true;
                }

                File.Move(path, aside);
            }

            if (!IsWhole(twin, size))
            {
                File.Move(aside, path);

                // With its old name back it is there again when both are the same file, and then there is nothing to delete.
                return IsWhole(twin, size);
            }

            File.SetAttributes(aside, FileAttributes.Normal);
            File.Delete(aside);
            DeleteEmptyFolders(path, folder);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            RestoreName(aside, path);
            return false;
        }
    }

    private static void RestoreName(string aside, string path)
    {
        try
        {
            if (File.Exists(aside) && !File.Exists(path))
            {
                File.Move(aside, path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The next attempt finds it under this name.
        }
    }

    private static bool TryDeletePartial(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Opens it, because what Windows remembers about files on a network can be some seconds old.</summary>
    private static bool IsWhole(string path, long size)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return file.Length == size;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>For models that had a folder of their own.</summary>
    private static void DeleteEmptyFolders(string path, string folder)
    {
        try
        {
            for (var parent = Path.GetDirectoryName(path); parent is not null && ModelsFolder.IsInside(parent, folder) && !IsSame(parent, folder); parent = Path.GetDirectoryName(parent))
            {
                if (Directory.Exists(parent))
                {
                    if (Directory.EnumerateFileSystemEntries(parent).Any())
                    {
                        return;
                    }

                    Directory.Delete(parent);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // An empty folder is in nobody's way.
        }
    }

    private static bool IsOn(DriveSpace drive, string file) => IsSame(DriveSpace.Of(Path.GetDirectoryName(file)!).Root, drive.Root);

    private static bool IsSame(string? one, string? other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    private async Task<IReadOnlyList<MoveStep>> ReadJournalAsync(CancellationToken ct)
    {
        string Full(string path) => StoredPath.Resolve(path, library.DataFolder);
        return [.. ((await JsonStore.LoadAsync<Journal>(JournalPath, ct).ConfigureAwait(false))?.Steps ?? []).Select(s => WithPaths(s, Full))];
    }

    private async Task SaveJournalAsync(IReadOnlyList<MoveStep> steps, CancellationToken ct)
    {
        if (steps.Count == 0)
        {
            File.Delete(JournalPath);
            return;
        }

        string Short(string path) => StoredPath.Shorten(path, library.DataFolder);
        await JsonStore.SaveAsync(JournalPath, new Journal { Steps = [.. steps.Select(s => WithPaths(s, Short))] }, ct).ConfigureAwait(false);
    }

    private static MoveStep WithPaths(MoveStep step, Func<string, string> change) => new([.. step.Files.Select(f => f with
    {
        From = change(f.From), FromFolder = change(f.FromFolder), To = change(f.To), ToFolder = change(f.ToFolder),
    })]);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLink(string newName, string existing, nint security);

    private sealed record Journal
    {
        public int Version { get; init; } = 1;

        public List<MoveStep> Steps { get; init; } = [];
    }
}
