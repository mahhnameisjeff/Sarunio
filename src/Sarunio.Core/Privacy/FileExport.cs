using System.Globalization;
using System.Text;
using Sarunio.Core.Characters;
using Sarunio.Core.Llm;

namespace Sarunio.Core.Privacy;

/// <summary>Copies everything private into a folder where any program can open it, whether it is protected here or not.</summary>
public static class FileExport
{
    /// <summary>
    /// The folder gets the characters with their pictures and voices, every conversation as text, and the settings and the
    /// database, so it is also a complete backup of the data folder's private part.
    /// </summary>
    /// <param name="parent">Where to put the new folder.</param>
    /// <returns>The new folder.</returns>
    /// <exception cref="LockedFilesException">This PC cannot open the files.</exception>
    public static async Task<string> ExportAsync(string dataFolder, string parent, IProgress<ProtectionProgress>? progress = null, CancellationToken ct = default)
    {
        var folder = FindFreeFolder(parent);
        Directory.CreateDirectory(folder);
        try
        {
            var files = PrivateFiles.List(dataFolder);
            for (var i = 0; i < files.Count; i++)
            {
                progress?.Report(new ProtectionProgress(i, files.Count + 1));
                var target = Path.Combine(folder, Path.GetRelativePath(dataFolder, files[i]));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await File.WriteAllBytesAsync(target, await PrivateFiles.ReadAsync(files[i], ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(files[i]));
            }

            progress?.Report(new ProtectionProgress(files.Count, files.Count + 1));
            await AppSettings.ExportAsync(dataFolder, folder, ct).ConfigureAwait(false);
            await new ChatHistoryStore(dataFolder).ExportAsync(folder, ct).ConfigureAwait(false);
            await WriteConversationsAsync(dataFolder, Path.Combine(folder, "conversations"), ct).ConfigureAwait(false);
            progress?.Report(new ProtectionProgress(files.Count + 1, files.Count + 1));
            return folder;
        }
        catch
        {
            // Half of it is worth nothing, and lies around for everybody to read.
            Directory.Delete(folder, recursive: true);
            throw;
        }
    }

    private static async Task WriteConversationsAsync(string dataFolder, string folder, CancellationToken ct)
    {
        var (characters, history) = (new CharacterStore(dataFolder), new ChatHistoryStore(dataFolder));
        var userName = (await AppSettings.LoadAsync(dataFolder, ct).ConfigureAwait(false)).UserName;
        foreach (var id in await history.ListCharactersAsync(ct).ConfigureAwait(false))
        {
            var name = Scene.IsScene(id) ? "?" : await FindNameAsync(characters, id, ct).ConfigureAwait(false) ?? id;
            foreach (var conversation in await history.ListAsync(id, ct).ConfigureAwait(false))
            {
                var text = new StringBuilder();
                foreach (var (message, saidAt) in await history.LoadMessagesAsync(conversation.Id, ct).ConfigureAwait(false))
                {
                    text.AppendLine(CultureInfo.InvariantCulture, $"{(message.Role == ChatRole.User ? userName : message.By?.Name ?? name)}, {saidAt.LocalDateTime:yyyy-MM-dd HH:mm}").AppendLine(message.Text).AppendLine();
                }

                // By the id, because it is a file name already and names are not unique.
                var path = Path.Combine(folder, id.Replace(':', ' '), string.Create(CultureInfo.InvariantCulture, $"{conversation.LastSaidAt.LocalDateTime:yyyy-MM-dd HHmm} ({conversation.Id}).txt"));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, text.ToString(), ct).ConfigureAwait(false);
            }
        }
    }

    /// <returns>Null for a deleted character, and for one whose file has a mistake: its conversations are fine all the same.</returns>
    private static async Task<string?> FindNameAsync(CharacterStore characters, string id, CancellationToken ct)
    {
        try
        {
            return (await characters.LoadAsync(id, ct).ConfigureAwait(false))?.Name;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static string FindFreeFolder(string parent)
    {
        var wanted = Path.Combine(parent, string.Create(CultureInfo.InvariantCulture, $"Sarunio {DateTime.Now:yyyy-MM-dd}"));
        var free = wanted;
        for (var number = 2; Path.Exists(free); number++)
        {
            free = $"{wanted} ({number})";
        }

        return free;
    }
}
