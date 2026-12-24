namespace Sarunio.Core;

/// <summary>
/// Where the app keeps its files. Usually everything is in one folder, which can be moved or copied as a whole. An app that
/// was installed only reads the folder of the program, and saves everything in one of the user's own.
/// </summary>
public static class AppFolders
{
    /// <summary>
    /// An installer puts this file next to the program. That it is there says where to save; what is in it is only for
    /// people who wonder.
    /// </summary>
    public const string InstalledMark = "installed.txt";

    private const string OwnName = "Sarunio";

    private static (string Program, string Root) _places =
        Find(AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify));

    /// <summary>
    /// The program and what ships with it, or the repository when running from a build output inside it. Never written to
    /// when <see cref="IsInstalled"/>.
    /// </summary>
    public static string Program => _places.Program;

    /// <summary>The folder of the app: whatever it saves is in here. Not there yet when an installed app starts for the first time.</summary>
    public static string Root => _places.Root;

    /// <summary>What the app saves is apart from the program.</summary>
    public static bool IsInstalled => !string.Equals(Program, Root, StringComparison.OrdinalIgnoreCase);

    /// <summary>For tests, which must not touch the data of the app.</summary>
    /// <param name="program">Null when both are the same.</param>
    internal static void UseRoot(string folder, string? program = null) => _places = (program ?? folder, folder);

    /// <summary>Default home of models.json, profiles.json and the characters.</summary>
    public static string Data => Path.Combine(Root, "data");

    /// <summary>Parts the user has added. Those that ship with the app are here too, unless it was installed; see <see cref="ListTools"/>.</summary>
    public static string Tools => Path.Combine(Root, "tools");

    /// <summary>What ships with the app and cannot be added or removed.</summary>
    public static string ShippedTools => Path.Combine(Program, "tools");

    /// <summary>The folders a program such as llama-server may be in: the one of an added part first, then the one that ships with the app.</summary>
    /// <param name="name">Of its folder inside "tools".</param>
    public static IReadOnlyList<string> ListTools(string name) =>
        IsInstalled ? [Path.Combine(Tools, name), Path.Combine(ShippedTools, name)] : [Path.Combine(Tools, name)];

    /// <summary>Where downloaded models go until the user chooses another folder; see <see cref="Setup.ModelsFolder.LoadAsync"/>. Models the user adds stay where they are.</summary>
    public static string Models => Setup.ModelsFolder.DefaultFor(Data).FullPath;

    /// <summary>Archives on their way to becoming a part of the app. Empty most of the time.</summary>
    public static string Downloads => Path.Combine(Root, "downloads");

    /// <summary>Suggested models and a first character, for a fresh start.</summary>
    public static string Starter => Path.Combine(Program, "starter");

    /// <param name="exeFolder">Where the running program is.</param>
    /// <param name="userFolder">Where Windows wants the files of apps for this user, on this PC only.</param>
    internal static (string Program, string Root) Find(string exeFolder, string userFolder)
    {
        var program = Path.TrimEndingDirectorySeparator(FindProgram(exeFolder));
        return (program, userFolder.Length > 0 && File.Exists(Path.Combine(exeFolder, InstalledMark)) ? Path.Combine(userFolder, OwnName) : program);
    }

    private static string FindProgram(string start)
    {
        for (var folder = new DirectoryInfo(start); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Sarunio.sln")))
            {
                return folder.FullName;
            }
        }

        return start;
    }
}
