namespace Sarunio.Core.Models;

/// <summary>
/// AMD's toolkit for programs that calculate on its cards (HIP SDK, a part of ROCm). The user installs it, never the app. Engines
/// made for it need libraries that come neither with them nor with the driver.
/// </summary>
public static class RocmToolkit
{
    /// <summary>Its installer sets this for the whole PC.</summary>
    private const string Variable = "HIP_PATH";

    /// <summary>For small whole numbers. The name has changed between versions; what is in it has not.</summary>
    public static IReadOnlyList<string> SmallNumberLibraries { get; } = ["libhipblaslt.dll", "hipblaslt.dll"];

    /// <returns>The folder with its libraries, or null when it is not there or lacks one that is needed.</returns>
    public static string? Find() =>

        // Installed while the app is running, it is not among the variables of the app yet.
        Find([Environment.GetEnvironmentVariable(Variable), Environment.GetEnvironmentVariable(Variable, EnvironmentVariableTarget.Machine)]);

    internal static string? Find(IEnumerable<string?> places) => places.Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p)).Select(p => Path.Combine(p!, "bin"))
        .FirstOrDefault(bin => File.Exists(Path.Combine(bin, "hipblas.dll")) && SmallNumberLibraries.Any(name => File.Exists(Path.Combine(bin, name))));
}
