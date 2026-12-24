using System.Text.RegularExpressions;
using Sarunio.Core.Models;

namespace Sarunio.Core.Content;

/// <summary>
/// Models that were changed so that they refuse nothing. Their makers say so in the name of the file, and nothing else in it
/// tells, so one with another name is taken for a usual model.
/// </summary>
public static partial class UncensoredModels
{
    /// <summary>Goes by the model and what was added to it.</summary>
    public static bool Is(ModelEntry entry) => (entry.Settings.AddOns ?? []).Select(a => a.Path).Prepend(entry.Source.Path).Select(Path.GetFileNameWithoutExtension).Append(entry.Id).Any(n => n is not null && Is(n));

    public static bool Is(string name) => Names().IsMatch(name);

    /// <summary>Why a model cannot be used now; null when it can.</summary>
    public static string? FindProblem(ModelEntry entry, bool isAllowed) => !Is(entry) ? null
        : entry.Role == ModelRole.Image ? "This model is made for explicit pictures, which Sarunio does not draw."
        : isAllowed ? null : $"This is an uncensored model. To use it, read and accept the {UsageTerms.Place}.";

    [GeneratedRegex("uncensor|decensor|unfiltered|abliterat|(?<![a-z])heretic|derestrict|nsfw|porn|hentai|erotic", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Names();
}
