using System.Text.RegularExpressions;
using Sarunio.Core.Conversation;
using Sarunio.Core.Models;

namespace Sarunio.Core.Setup;

/// <summary>What one of the models in use does, in words for someone who does not choose models.</summary>
/// <param name="Text">How well it does it, or what is wrong with it.</param>
/// <param name="SizeBytes">What it takes on the disk, with the files it needs beside it; 0 when it is not there.</param>
/// <param name="Works">False when its file or the part it needs is gone, or there is none.</param>
public sealed record ModelInUse(ModelRole Role, string Title, string Text, long SizeBytes, bool Works);

/// <summary>The short list of what the characters use. The names of the models are in the full one.</summary>
public static partial class ModelsInUse
{
    /// <summary>Looks at files, so not for the UI thread.</summary>
    public static IReadOnlyList<ModelInUse> List(ModelLibrary library, Profiles profiles, StarterCatalog catalog)
    {
        var used = TalkModels.ListInUse(library, profiles);
        var list = new List<ModelInUse>();
        foreach (var role in new[] { ModelRole.Chat, ModelRole.Stt, ModelRole.Tts, ModelRole.Image, ModelRole.Embedding })
        {
            var title = PlainWords.TitleOf(role);
            if (used.FirstOrDefault(e => e.Role == role) is { } entry)
            {
                list.Add(!library.IsUsable(entry) ? new(role, title, "Something is missing for this.", 0, false)
                    : new(role, title, $"{NameOf(entry, catalog)}.", entry.ListFiles().Select(f => new FileInfo(f)).Where(f => f.Exists).Sum(f => f.Length), true));
            }
            else if (StarterSetup.NeededRoles.Contains(role))
            {
                list.Add(new(role, title, "There is nothing for this yet.", 0, false));
            }
        }

        return list;
    }

    /// <summary>What a model is like, without its name. Only one the user has added is called by its name, because nothing else is known about it.</summary>
    public static string NameOf(ModelEntry entry, StarterCatalog catalog) =>
        catalog.Find(entry) is { Plain.Length: > 0 } known ? known.Plain : $"Added by you: {ShortNameOf(entry)}";

    /// <summary>The name of the file without what it says about its format.</summary>
    public static string ShortNameOf(ModelEntry entry)
    {
        var name = Path.GetFileNameWithoutExtension(entry.Source.Path) ?? entry.Id;
        return Format().Replace(name, "") is { Length: > 0 } shorter ? shorter : name;
    }

    /// <summary>Such as "-Q4_K_M", ".i1-IQ3_XS" or "-fp16", and whatever follows.</summary>
    [GeneratedRegex(@"[-_. ](i1[-_.])?(I?Q\d|(B?F|FP)(8|16|32)(?![0-9A-Za-z])).*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Format();
}
