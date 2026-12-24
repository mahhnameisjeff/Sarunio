using System.Text.RegularExpressions;

namespace Sarunio.Core;

/// <summary>
/// Takes out of a message what says something about the user: folders, names of files, and the names of the PC and its user.
/// For lines of engines and Windows that go into a report others get to read.
/// </summary>
internal static partial class PrivateWords
{
    /// <summary>Shorter names are parts of ordinary words.</summary>
    private const int ShortestName = 3;

    public static string Remove(string text) => Remove(text, Environment.UserName, Environment.MachineName);

    internal static string Remove(string text, params string[] names)
    {
        // Where in the engine's own source something failed says a lot, and comes from the PC it was made on.
        text = SourceFile().Replace(text, "$1");
        text = QuotedFolder().Replace(text, "$1(a file)$1");
        text = Folder().Replace(text, "(a file)");
        text = QuotedModelFile().Replace(text, "$1(a file)$1");
        text = ModelFile().Replace(text, "(a file)");
        foreach (var name in names.Where(n => n.Length >= ShortestName))
        {
            text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(name)}(?!\w)", "(a name)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        return text;
    }

    [GeneratedRegex(@"(?:[A-Za-z]:|(?<!\S))[\\/](?:[^\s'""\\/]+[\\/])*([\w.-]+\.(?:cpp|cuh?|cc?|hpp|h|comp)\b)")]
    private static partial Regex SourceFile();

    [GeneratedRegex(@"(['""])(?:[A-Za-z]:[\\/]|\\\\)[^'""\r\n]*\1")]
    private static partial Regex QuotedFolder();

    /// <summary>Folders may have spaces in their names, so what follows on the line goes too.</summary>
    [GeneratedRegex(@"(?:(?<![A-Za-z])[A-Za-z]:[\\/]|\\\\)[^'""\r\n]*")]
    private static partial Regex Folder();

    [GeneratedRegex(@"(['""])[^'""\r\n]*\.(?:gguf|ggml|bin|onnx|safetensors|json|jinja|txt)\1", RegexOptions.IgnoreCase)]
    private static partial Regex QuotedModelFile();

    [GeneratedRegex(@"[^\s'""]+\.(?:gguf|ggml|bin|onnx|safetensors|jinja)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ModelFile();
}
