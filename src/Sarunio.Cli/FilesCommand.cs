using System.CommandLine;
using System.Text;
using Sarunio.Core.Privacy;

namespace Sarunio.Cli;

/// <summary>The "files" commands: whether other programs can read the user's files, and a copy that they can.</summary>
internal static class FilesCommand
{
    private static readonly Option<string> DataOption = Commands.CreateDataOption();

    public static Command Create()
    {
        var status = new Command("status", "Say whether the characters, pictures and conversations are protected.");
        status.SetSafeAction((result, _) =>
        {
            Console.WriteLine(Describe(Folder(result)));
            return Task.FromResult(0);
        });

        var protect = new Command("protect", "Let only Sarunio open the files, for this Windows user. Shows the recovery key.");
        protect.SetSafeAction(async (result, ct) =>
        {
            var folder = Folder(result);
            var problems = await FileProtection.TurnOnAsync(folder, DataKey.Create(), new Progress(), ct);
            Show(folder, problems);
            Console.WriteLine($"Recovery key: {Vault.Of(folder).Key!.RecoveryKey}");
            Console.WriteLine("Write it down. It opens the files on another PC, or when Windows was installed anew.");
            return problems.Count == 0 ? 0 : 1;
        });

        var open = new Command("unprotect", "Turn the protection off and bring back the plain files.");
        open.SetSafeAction(async (result, ct) =>
        {
            var folder = Folder(result);
            var problems = await FileProtection.TurnOffAsync(folder, new Progress(), ct);
            Show(folder, problems);
            return problems.Count == 0 ? 0 : 1;
        });

        var key = new Argument<string>("recovery-key") { Description = "The recovery key, with or without the dashes." };
        var unlock = new Command("unlock", "Open protected files from another PC with their recovery key.") { key };
        unlock.SetSafeAction(async (result, ct) =>
        {
            await FileProtection.UnlockAsync(Folder(result), result.GetValue(key)!, ct);
            Console.WriteLine(Describe(Folder(result)));
            return 0;
        });

        var target = new Argument<string>("folder") { Description = "Where to put the new folder." };
        var export = new Command("export", "Copy everything into a folder where any program can open it.") { target };
        export.SetSafeAction(async (result, ct) =>
        {
            Console.OutputEncoding = Encoding.UTF8;
            var folder = await FileExport.ExportAsync(Folder(result), Path.GetFullPath(result.GetValue(target)!), new Progress(), ct);
            Console.WriteLine($"\nWrote {folder}");
            return 0;
        });
        return new Command("files", "Protect your files, open them again, or take everything out.") { DataOption, status, protect, open, unlock, export };
    }

    private static string Folder(ParseResult result) => Path.GetFullPath(result.GetValue(DataOption)!);

    private static string Describe(string folder) => (Vault.Of(folder) switch
    {
        { IsLocked: true } => "Protected, but this PC cannot open the files. Use: files unlock <recovery key>",
        { IsOn: true } => "Protected: only Sarunio opens the files, for you on this PC.",
        { Key: not null } => "Not protected, but some files are still sealed. Use: files unprotect",
        _ => "Not protected: any program can open the files.",
    }) + (FileProtection.HasUnprotectedCopy(folder) ? "\nAn unprotected copy of the conversations from before is still there." : "");

    private static void Show(string folder, IReadOnlyList<string> problems)
    {
        Console.WriteLine();
        foreach (var problem in problems)
        {
            Console.WriteLine($"Stays as it is: {problem}");
        }

        Console.WriteLine(Describe(folder));
    }

    private sealed class Progress : IProgress<ProtectionProgress>
    {
        public void Report(ProtectionProgress value) => Console.Write($"\r{value.Done} of {value.Total} files ");
    }
}
