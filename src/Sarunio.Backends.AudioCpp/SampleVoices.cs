using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Sarunio.Core;
using Sarunio.Core.Models;
using Sarunio.Core.Voice;

namespace Sarunio.Backends.AudioCpp;

/// <summary>A recording that ships with the app, for models that have no voices but can copy one.</summary>
/// <param name="Id">Also the name of its sound file.</param>
/// <param name="Description">What the voice was made from.</param>
/// <param name="Text">What it says, word for word.</param>
internal sealed record SampleVoice(string Id, string Name, VoiceGender Gender, string Description, string Text)
{
    /// <summary>It can speak every language its model knows.</summary>
    public VoiceInfo Info => new(Id, Name, "", Gender);
}

/// <summary>What the makers of a model say about a voice that its file only names.</summary>
/// <param name="Language">Its own language, for example "en-US".</param>
internal sealed record KnownVoice(string Id, string Name, string Language, VoiceGender Gender);

/// <summary>The list of voices that ships with the app, so none is named in the code.</summary>
internal sealed partial record SampleVoices
{
    private const string FileName = "voices.json";

    private static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>The language of the recordings.</summary>
    public string Language { get; init; } = "en";

    public IReadOnlyList<SampleVoice> Samples { get; init; } = [];

    /// <summary>By family of the model.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<KnownVoice>> Known { get; init; } = new Dictionary<string, IReadOnlyList<KnownVoice>>();

    public static string DefaultFolder => Path.Combine(AppFolders.Starter, "voices");

    /// <exception cref="EngineException">The list is missing or damaged.</exception>
    public static SampleVoices Load(string folder)
    {
        try
        {
            return JsonSerializer.Deserialize<SampleVoices>(File.ReadAllBytes(Path.Combine(folder, FileName)), Format) ?? new SampleVoices();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new EngineException("The voices that come with Sarunio are missing or damaged. Install Sarunio again.", e);
        }
    }

    /// <summary>The voices of a model and what it can do.</summary>
    public VoiceModelInfo Describe(AudioModelShape shape)
    {
        var habits = VoiceHabits.Of(shape);
        return new VoiceModelInfo(ListFor(shape, habits))
        {
            FollowsManner = habits.Mood != MoodWay.None,
            Sounds = VoiceMarks.SoundsOf(shape.Family),
            CopiesVoices = habits.Copies,
            DesignsVoices = habits.Copies && habits.Design != DesignWay.None,
        };
    }

    /// <summary>English voices come first, because the first one is what a character gets that chose none.</summary>
    private IReadOnlyList<VoiceInfo> ListFor(AudioModelShape shape, VoiceHabits habits) => habits.Voices.Count > 0
        ? [.. habits.Voices.Select(id => Describe(id, shape)).OrderBy(v => v.Language.Length == 0 || v.Language.StartsWith("en", StringComparison.Ordinal) ? 0 : 1)]
        : habits.Copies || habits.IsAlwaysDescribed ? [.. Samples.Select(s => s.Info)]
        : [new VoiceInfo("default", shape.Name, "")];

    /// <summary>Many models say in the id what the voice is like, for example "pt_female".</summary>
    private VoiceInfo Describe(string id, AudioModelShape shape)
    {
        if (Known.GetValueOrDefault(shape.Family)?.FirstOrDefault(v => v.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } known)
        {
            return new VoiceInfo(id, known.Name, known.Language, known.Gender) { SpeaksOthers = true };
        }

        var parts = id.ToLowerInvariant().Split('_', '-');
        var language = parts.Length > 1 && parts[0].Length == 2 && shape.Languages.Any(l => AudioModelShape.CodeOf(l) == parts[0]) ? parts[0] : "";
        VoiceGender? gender = parts.Any(p => p is "female" or "woman" or "girl") || Female().IsMatch(id) ? VoiceGender.Female
            : parts.Any(p => p is "male" or "man" or "boy") || Male().IsMatch(id) ? VoiceGender.Male : null;
        return new VoiceInfo(id, id.Replace('_', ' '), language, gender) { SpeaksOthers = true };
    }

    /// <summary>"F1", or "af_bella" as in Kokoro.</summary>
    [GeneratedRegex(@"^(F\d+$|[a-z]f_)")]
    private static partial Regex Female();

    [GeneratedRegex(@"^(M\d+$|[a-z]m_)")]
    private static partial Regex Male();
}
