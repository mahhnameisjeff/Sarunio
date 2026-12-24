using System.CommandLine;
using System.Text;
using Sarunio.Core;
using Sarunio.Core.Setup;

namespace Sarunio.Cli;

/// <summary>The "folders" command: where the program is, and where it saves.</summary>
internal static class FoldersCommand
{
    public static Command Create()
    {
        var command = new Command("folders", $"Show where the app is and where it saves. With a file named {AppFolders.InstalledMark} next to the program, that is a folder of the user's own.");
        command.SetSafeAction(async (_, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var models = await ModelsFolder.LoadAsync(AppFolders.Data, ct);
            foreach (var (name, folder) in new[]
            {
                ("Program", AppFolders.Program),
                ("Ships with it", AppFolders.ShippedTools),
                ("Data", AppFolders.Data),
                (models.IsChosen ? "Models (chosen)" : "Models", models.FullPath),
                ("Added parts", AppFolders.Tools),
            })
            {
                Console.WriteLine($"{name,-17} {folder}{(Directory.Exists(folder) ? "" : "  (not there yet)")}");
            }

            Console.WriteLine(AppFolders.IsInstalled ? "Installed: the folder of the program is only read." : "Everything is in one folder, which can be moved or copied.");
            return 0;
        });
        return command;
    }
}
