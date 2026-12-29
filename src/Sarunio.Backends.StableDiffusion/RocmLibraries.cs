using Sarunio.Core.Models;

namespace Sarunio.Backends.StableDiffusion;

/// <summary>Lets an engine made for AMD's toolkit find what it needs of it; see <see cref="RocmToolkit"/>.</summary>
internal static class RocmLibraries
{
    /// <summary>Where the library for small whole numbers looks for its programs for the card.</summary>
    private const string ProgramsVariable = "HIPBLASLT_TENSILE_LIBPATH";

    /// <summary>
    /// The engine asks for the newer name of one library. A toolkit with the older name has the same functions in it, so the engine
    /// gets a copy under the newer name, which is made again when the toolkit changes. The toolkit itself stays as it is.
    /// </summary>
    /// <param name="engine">The folder of the engine, which is a part of the app.</param>
    /// <param name="toolkit">See <see cref="RocmToolkit.Find()"/>.</param>
    /// <returns>Variables for the program that draws.</returns>
    /// <exception cref="IOException">The copy could not be made.</exception>
    public static IReadOnlyDictionary<string, string> Prepare(string engine, string toolkit)
    {
        // The toolkit's libraries load others by name while they work.
        var variables = new Dictionary<string, string> { ["PATH"] = $"{toolkit};{Environment.GetEnvironmentVariable("PATH")}" };
        var (wanted, older) = (RocmToolkit.SmallNumberLibraries[0], RocmToolkit.SmallNumberLibraries[1]);
        var copy = new FileInfo(Path.Combine(engine, wanted));
        if (File.Exists(Path.Combine(toolkit, wanted)))
        {
            // Of an older toolkit. The engine would find it first.
            copy.Delete();
            return variables;
        }

        var original = new FileInfo(Path.Combine(toolkit, older));
        if (!copy.Exists || copy.Length != original.Length || copy.LastWriteTimeUtc != original.LastWriteTimeUtc)
        {
            original.CopyTo(copy.FullName, overwrite: true);
        }

        variables[ProgramsVariable] = Path.Combine(toolkit, "hipblaslt", "library");
        return variables;
    }
}
