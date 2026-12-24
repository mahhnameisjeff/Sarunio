using System.Runtime.InteropServices;
using Microsoft.Win32;
using Sarunio.Core.Audio;
using Sarunio.Core.Models;

namespace Sarunio.Core.Setup;

public enum CheckLevel
{
    Good,

    /// <summary>The app works, but something could be better.</summary>
    Hint,

    /// <summary>Something does not work until this is solved.</summary>
    Problem,
}

/// <param name="Detail">What was found and what it means, in words for anyone.</param>
public sealed record CheckResult(string Title, CheckLevel Level, string Detail)
{
    /// <summary>What to open to solve it: a page of the Windows settings or of a manufacturer. Null when there is none.</summary>
    public Uri? Solution { get; init; }

    public string SolutionText { get; init; } = "";
}

/// <summary>What the checks look at.</summary>
/// <param name="Build">Build number of Windows; Windows 11 starts at 22000.</param>
/// <param name="Disk">The drive models go to.</param>
public sealed record PcFacts(
    int Build, Architecture Architecture, HardwareInfo Hardware, int Microphones, bool IsMicrophoneAllowed, bool CanWrite, string Folder, DriveSpace Disk)
{
    /// <summary>The user has chosen another folder for models.</summary>
    public bool KeepsModelsElsewhere { get; init; }

    /// <summary>See <see cref="ModelsFolder.FindProblem"/>.</summary>
    public string? ModelsProblem { get; init; }

    /// <summary>See <see cref="AppFolders.IsInstalled"/>: the folder is not the one of the program, and has its fixed place.</summary>
    public bool IsInstalled { get; init; }
}

/// <summary>Looks whether this PC has what the app needs. Changes nothing, except that the folder of the app is there afterwards.</summary>
public static class PcCheck
{
    private const int Windows11 = 22000;

    /// <summary>The smallest set of models, with some room.</summary>
    private const long LowDiskBytes = 3L << 30;

    private const string MicrophoneConsent = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    /// <summary>Asks Windows. Takes a moment, so not for the UI thread.</summary>
    /// <param name="folder">The folder of the app.</param>
    public static PcFacts Look(HardwareInfo hardware, string folder, ModelsFolder models)
    {
        int microphones;
        try
        {
            microphones = AudioDevices.ListMicrophones().Count;
        }
        catch (COMException)
        {
            // The sound service of Windows is not running.
            microphones = 0;
        }

        return new PcFacts(
            Environment.OSVersion.Version.Build, RuntimeInformation.OSArchitecture, hardware, microphones, IsMicrophoneAllowed(), CanMake(folder) && CanWrite(folder), folder, DriveSpace.Of(models.FullPath))
        {
            IsInstalled = AppFolders.IsInstalled,
            KeepsModelsElsewhere = models.IsChosen,
            ModelsProblem = models.FindProblem(),
        };
    }

    public static IReadOnlyList<CheckResult> Run(PcFacts facts) =>
        [CheckWindows(facts), CheckGraphics(facts.Hardware), CheckMicrophone(facts), CheckFolder(facts), CheckDisk(facts)];

    private static CheckResult CheckWindows(PcFacts facts) =>
        facts.Architecture != Architecture.X64 ? new("Windows", CheckLevel.Hint, "This PC has another kind of processor than the app was made for. It may run slowly or not at all.")
        : facts.Build < Windows11 ? new("Windows", CheckLevel.Hint, "The app was made for Windows 11. It may work on this version, but was not tried there.")
        : new("Windows", CheckLevel.Good, "Windows 11. Nothing has to be installed in Windows: what the app needs is in its own folder.");

    private static CheckResult CheckGraphics(HardwareInfo hardware)
    {
        const string title = "Graphics card";
        if (MemoryBudget.ChooseGpu(hardware) is { } gpu)
        {
            return !MemoryBudget.HasUsefulGpu(hardware)
                ? new(title, CheckLevel.Hint, $"{gpu.Name}. It has too little memory of its own, so the processor does most of the work. Talking works, but answers take longer.")
                : gpu.IsIntegrated
                ? new(title, CheckLevel.Hint, $"{gpu.Name}. It is a part of the processor and helps with the work. Talking works, but answers take longer than with a separate graphics card.")
                : new(title, CheckLevel.Good, $"{gpu.Name}. It does most of the work, so answers come quickly.");
        }

        return hardware.Gpus.Count == 0
            ? new(title, CheckLevel.Hint, "None that can help, so the processor does the work. Talking works, but answers take longer.")
            : new(title, CheckLevel.Hint, $"{hardware.Gpus[0].Name} has no Vulkan driver, so the processor does the work and answers take longer. A new driver from the manufacturer usually solves this.")
            {
                Solution = DriverPage(hardware.Gpus[0]),
                SolutionText = "Get the driver",
            };
    }

    private static CheckResult CheckMicrophone(PcFacts facts)
    {
        const string title = "Microphone";
        return !facts.IsMicrophoneAllowed
            ? new(title, CheckLevel.Problem, "Windows does not let apps like this one use the microphone. Switch on \"Microphone access\" and \"Let desktop apps access your microphone\". Until then you can type.")
            {
                Solution = new Uri("ms-settings:privacy-microphone"),
                SolutionText = "Open Windows settings",
            }
            : facts.Microphones == 0
            ? new(title, CheckLevel.Hint, "None is connected. You can type instead, and plug in a microphone or a headset at any time.") { Solution = new Uri("ms-settings:sound"), SolutionText = "Open Windows settings" }
            : new(title, CheckLevel.Good, facts.Microphones == 1 ? "Connected. You can test it in the settings." : $"{facts.Microphones} are connected. You can choose and test one in the settings.");
    }

    private static CheckResult CheckFolder(PcFacts facts)
    {
        const string title = "Folder of the app";
        return facts.CanWrite
            ? new(title, CheckLevel.Good, $"{facts.Folder}. {(facts.KeepsModelsElsewhere ? "Everything but the models" : "Everything")} is kept here, "
                + (facts.IsInstalled ? "apart from the program itself." : "and you can move the folder at any time."))
            : new(title, CheckLevel.Problem, $"The app may not save anything in {facts.Folder}. "
                + (facts.IsInstalled ? "Look whether the folder is write-protected, or whether a security program blocks the app." : "Close it and move the whole folder to another place, for example Documents."));
    }

    private static CheckResult CheckDisk(PcFacts facts)
    {
        const string title = "Free disk space";
        if (facts.ModelsProblem is { } problem)
        {
            return new("Folder for models", CheckLevel.Problem, problem);
        }

        return facts.Disk.FreeBytes switch
        {
            null => new(title, CheckLevel.Good, "Could not be measured here. The app needs 2 to 25 GB, depending on what you choose."),
            < LowDiskBytes and var few => new(title, CheckLevel.Problem, $"Only {few / (double)(1L << 30):F1} GB ({facts.Disk.Name}). The app needs at least 2 GB, and Windows needs some room too. "
                + "On the next page you can choose a folder on another drive.")
            {
                Solution = new Uri("ms-settings:storagesense"),
                SolutionText = "Make room",
            },
            var free => new(title, CheckLevel.Good, $"{free / (double)(1L << 30):F0} GB ({facts.Disk.Name}). The app needs 2 to 25 GB, depending on what you choose."),
        };
    }

    private static Uri? DriverPage(GpuInfo gpu)
    {
        bool Is(params string[] names) => names.Any(n => gpu.Name.Contains(n, StringComparison.OrdinalIgnoreCase));
        return Is("NVIDIA", "GeForce") ? new("https://www.nvidia.com/drivers")
            : Is("AMD", "Radeon") ? new("https://www.amd.com/en/support/download/drivers.html")
            : Is("Intel") ? new("https://www.intel.com/content/www/us/en/download-center/home.html")
            : null;
    }

    /// <summary>Windows has one switch for the whole PC, one for the user, and one for desktop apps.</summary>
    private static bool IsMicrophoneAllowed()
    {
        static bool IsDenied(RegistryKey hive, string path)
        {
            using var key = hive.OpenSubKey(path);
            return key?.GetValue("Value") as string == "Deny";
        }

        return !IsDenied(Registry.LocalMachine, MicrophoneConsent) && !IsDenied(Registry.CurrentUser, MicrophoneConsent)
            && !IsDenied(Registry.CurrentUser, MicrophoneConsent + @"\NonPackaged");
    }

    /// <summary>An installed app saves in a folder that is not there before its first start.</summary>
    private static bool CanMake(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool CanWrite(string folder)
    {
        try
        {
            using var probe = new FileStream(Path.Combine(folder, $".probe-{Guid.NewGuid():N}"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
