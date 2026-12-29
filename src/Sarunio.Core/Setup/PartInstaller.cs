using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.IO.Enumeration;
using Sarunio.Core.Models;

namespace Sarunio.Core.Setup;

public enum SetupPhase
{
    Downloading,
    Unpacking,
    Moving,
    Done,
}

/// <param name="Id">Of the model or part it is about.</param>
/// <param name="DoneBytes">Of everything together.</param>
public sealed record SetupProgress(string Id, string Name, SetupPhase Phase, long DoneBytes, long TotalBytes);

/// <summary>
/// Adds and removes optional parts of the app. They contain programs, so nothing is unpacked before its checksum was
/// verified, nothing is installed in Windows, and a part is either there completely or not at all.
/// </summary>
/// <param name="root">The folder of the app.</param>
public sealed class PartInstaller(string root)
{
    private const string TrashPrefix = ".removed-";

    /// <summary>Files Microsoft lets apps ship. Programs and libraries in their own folder need their own copy.</summary>
    private static readonly string[] RuntimePatterns = ["vcruntime140.dll", "vcruntime140_1.dll", "msvcp140*.dll", "concrt140.dll", "vcomp140.dll"];

    /// <summary>The folder of the app, in which parts are downloaded and unpacked.</summary>
    public string Root => root;

    private string Tools => Path.Combine(root, "tools");

    private string Downloads => Path.Combine(root, "downloads");

    public string FolderOf(AppPart part) => Path.GetFullPath(Path.Combine(root, part.Folder));

    /// <summary>Whether its files are there. A part that is only models has none; see <see cref="StarterSetup.IsInstalled"/>.</summary>
    public bool IsInstalled(AppPart part) => !part.IsOnlyModels && File.Exists(Path.Combine(FolderOf(part), part.Proof));

    /// <summary>Why the part is of no use on this PC, in words for the user. Null when it is of use.</summary>
    public static string? ExplainUnsuitable(AppPart part, HardwareInfo hardware) => part.Needs switch
    {
        PartNeed.Cuda => MemoryBudget.ChooseGpuForSetup(hardware) switch
        {
            { SupportsOfferedCuda: true } => null,
            { SupportsCuda: true } => "Your NVIDIA driver is too old for this. After an update you can add it.",
            _ when hardware.Gpus.Any(g => g.SupportsCuda) => "The NVIDIA card of this PC is not the one that is used.",
            _ => "Only for NVIDIA graphics cards.",
        },
        PartNeed.Rocm => MemoryBudget.ChooseGpuForSetup(hardware) switch
        {
            { IsRdna4: true } when hardware.Rocm is not null => null,
            { IsRdna4: true } => "Needs AMD's HIP SDK. Sarunio does not install it: you get it from AMD's website.",
            _ when hardware.Gpus.Any(g => g.IsRdna4) => "The Radeon RX 9000 card of this PC is not the one that is used.",
            _ => "Only for graphics cards of the Radeon RX 9000 series.",
        },
        PartNeed.Vulkan when !hardware.Gpus.Any(g => g.SupportsVulkan) => "Needs a graphics card with a Vulkan driver.",
        _ => null,
    };

    /// <summary>Downloads and unpacks a part. What was there before is replaced only when the new one is complete.</summary>
    /// <param name="progress">Bytes downloaded, and whether it is being unpacked.</param>
    /// <exception cref="IOException">It did not work; the message is for the user.</exception>
    public async Task InstallAsync(AppPart part, ModelDownloader downloader, IProgress<(long Bytes, SetupPhase Phase)>? progress, CancellationToken ct)
    {
        if (part.IsOnlyModels)
        {
            // Its models come with it; there is nothing to unpack.
            return;
        }

        var files = new List<(PartArchive Archive, string Path)>();
        long before = 0;
        foreach (var archive in part.Archives)
        {
            var offset = before;
            var bytes = new Relay(done => progress?.Report((offset + done, SetupPhase.Downloading)));
            files.Add((archive, await downloader.DownloadAsync(archive with { Name = part.Name }, Downloads, bytes, ct).ConfigureAwait(false)));
            before += archive.SizeBytes;
        }

        progress?.Report((before, SetupPhase.Unpacking));
        await Task.Run(() => Unpack(part, files, ct), CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Takes a part out of the app. Unload the models that use it first.</summary>
    /// <exception cref="IOException">A program of the part is still running.</exception>
    public void Remove(AppPart part)
    {
        // Never the app's own folder: a part without files of its own has none to remove.
        var folder = FolderOf(part);
        if (part.IsOnlyModels || part.Folder.Length == 0 || !Directory.Exists(folder))
        {
            return;
        }

        // Windows does not delete a library that is loaded, nor move its folder, but it lets the file itself be moved.
        // What is still in use goes at the next start.
        var trash = Path.Combine(Tools, TrashPrefix + Guid.NewGuid().ToString("N"));
        var moved = new List<(string From, string To)>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToList())
            {
                var target = Path.Combine(trash, Path.GetRelativePath(folder, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(file, target);
                moved.Add((file, target));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // All or nothing.
            moved.ForEach(m => File.Move(m.To, m.From));
            TryDelete(trash);
            throw new IOException($"'{part.Name}' is still in use. Close the app, start it again, and try once more.", e);
        }

        TryDelete(folder);
        TryDelete(trash);
    }

    /// <summary>Deletes what stopped downloads of parts have left, and archives that wait to be unpacked. Other files in that folder stay.</summary>
    /// <exception cref="IOException">One of them is in use.</exception>
    public void DeleteDownloads(IEnumerable<AppPart> parts)
    {
        if (!Directory.Exists(Downloads))
        {
            return;
        }

        var archives = parts.SelectMany(p => p.Archives).ToList();
        ModelDownloader.DeleteUnfinished(Downloads, archives);
        foreach (var archive in archives)
        {
            if (new FileInfo(Path.Combine(Downloads, archive.FileName)) is { Exists: true } file && file.Length == archive.SizeBytes)
            {
                file.Delete();
            }
        }

        DeleteEmptyDownloads();
    }

    /// <summary>Deletes what could not be deleted while it was in use, and what an interrupted installation left.</summary>
    public void CleanUp()
    {
        if (Directory.Exists(Tools))
        {
            foreach (var trash in Directory.EnumerateDirectories(Tools, TrashPrefix + "*").ToList())
            {
                TryDelete(trash);
            }
        }
    }

    private void Unpack(AppPart part, List<(PartArchive Archive, string Path)> files, CancellationToken ct)
    {
        // In the trash from the start, so a crash leaves nothing that looks like a part.
        var work = Path.Combine(Tools, TrashPrefix + "new-" + Guid.NewGuid().ToString("N"));
        var staging = Path.Combine(work, "part");
        try
        {
            Directory.CreateDirectory(staging);
            foreach (var (archive, path) in files)
            {
                if (path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                {
                    UnpackInstaller(path, archive.Root, Path.Combine(work, "layout"), staging, ct);
                }
                else
                {
                    UnpackZip(path, archive.Take, staging, ct);
                }
            }

            if (!File.Exists(Path.Combine(staging, part.Proof)))
            {
                throw new IOException($"The download for '{part.Name}' does not contain what was expected.");
            }

            CopyRuntime(staging);
            ct.ThrowIfCancellationRequested();
            Remove(part);
            var target = FolderOf(part);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (Directory.Exists(target))
            {
                // Empty by now, but something holds it open, for example an Explorer window.
                foreach (var file in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
                {
                    var copy = Path.Combine(target, Path.GetRelativePath(staging, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Move(file, copy);
                }
            }
            else
            {
                Directory.Move(staging, target);
            }
        }
        catch (Exception e) when (e is InvalidDataException or UnauthorizedAccessException or Win32Exception)
        {
            throw new IOException($"'{part.Name}' could not be unpacked: {e.Message}", e);
        }
        finally
        {
            TryDelete(work);
        }

        // Only now: after a problem, the next attempt need not download everything again.
        files.ForEach(f => File.Delete(f.Path));
        DeleteEmptyDownloads();
    }

    private void DeleteEmptyDownloads()
    {
        if (!Directory.EnumerateFileSystemEntries(Downloads).Any())
        {
            TryDelete(Downloads);
        }
    }

    private static void UnpackZip(string path, IReadOnlyList<string> take, string target, CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(path);
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            if (!name.EndsWith('/') && take.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, name)))
            {
                // The bare name only, so no entry can point outside the folder.
                entry.ExtractToFile(Path.Combine(target, Path.GetFileName(name)), overwrite: true);
            }
        }
    }

    /// <summary>
    /// Lets Windows lay out the files of an installer in a folder ("administrative installation"). That installs and
    /// registers nothing, and needs no administrator.
    /// </summary>
    private static void UnpackInstaller(string path, string root, string layout, string target, CancellationToken ct)
    {
        // Written as one text, because msiexec wants the quotation marks inside TARGETDIR="...".
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), $"/a \"{path}\" /qn TARGETDIR=\"{layout}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new IOException("Windows Installer could not be started.");
        while (!process.WaitForExit(200))
        {
            if (ct.IsCancellationRequested)
            {
                process.Kill();
                process.WaitForExit();
                ct.ThrowIfCancellationRequested();
            }
        }

        var source = Path.Combine(layout, root);
        if (process.ExitCode != 0 || !Directory.Exists(source))
        {
            throw new IOException($"Windows could not unpack {Path.GetFileName(path)} (error {process.ExitCode}).");
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Move(file, copy);
        }
    }

    private static void CopyRuntime(string folder)
    {
        foreach (var file in RuntimePatterns.SelectMany(p => Directory.EnumerateFiles(AppContext.BaseDirectory, p)))
        {
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: true);
        }
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Still in use; see CleanUp.
        }
    }

    /// <summary>Reports at once; the usual class would go through the thread pool and mix up the order.</summary>
    private sealed class Relay(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
