namespace Sarunio.Core.Content;

/// <summary>What the user agrees to at the end of Help before the app allows uncensored models and explicit talk.</summary>
public static class UsageTerms
{
    public const int AdultAge = 18;

    /// <summary>Goes up when the terms change in what they ask of the user. Whoever accepted older ones is asked again.</summary>
    public const int Version = 1;

    /// <summary>The languages in which the limits can be kept, as codes. In others nothing explicit is allowed.</summary>
    public static IReadOnlyList<string> Languages => ContentWords.Languages;

    /// <summary>Where the user finds them.</summary>
    public const string Place = "“Terms of use” at the end of Help";
}
