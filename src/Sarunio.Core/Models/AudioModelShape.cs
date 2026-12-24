using System.Globalization;
using System.Text.Json;
using Sarunio.Core.Speech;

namespace Sarunio.Core.Models;

/// <summary>A setting an audio model takes.</summary>
/// <param name="Default">As text; null when the model has none.</param>
/// <param name="Values">The only ones it takes; empty when it takes others too.</param>
public sealed record AudioModelOption(string Name, string? Default, IReadOnlyList<string> Values);

/// <summary>What a model for audio.cpp says about itself. Its file holds a description that its makers and those of audio.cpp wrote.</summary>
/// <param name="Family">The kind of model, for example "chatterbox".</param>
/// <param name="Name">For people, for example "Chatterbox".</param>
public sealed record AudioModelShape(string Family, string Name)
{
    /// <summary>The ability to speak with the voice of a sample.</summary>
    public const string SampleAbility = "speaker_reference";

    /// <summary>What the family can do: "tts", "clone", "design", "asr" and others.</summary>
    public IReadOnlyList<string> Tasks { get; init; } = [];

    /// <summary>What it says it can do while it speaks, such as "speaker_reference" and "style_control".</summary>
    public IReadOnlyList<string> Abilities { get; init; } = [];

    /// <summary>It takes the sample of a voice also while it does "tts", and not only as the task "clone".</summary>
    public bool SpeaksLikeSample { get; init; }

    /// <summary>In the model's own spelling: "en", "en-us", "eng" or "English".</summary>
    public IReadOnlyList<string> Languages { get; init; } = [];

    /// <summary>Settings for one text or one recording, by name.</summary>
    public IReadOnlyDictionary<string, AudioModelOption> Request { get; init; } = new Dictionary<string, AudioModelOption>();

    /// <summary>Settings for as long as the model is loaded, by name.</summary>
    public IReadOnlyDictionary<string, AudioModelOption> Session { get; init; } = new Dictionary<string, AudioModelOption>();

    /// <summary>Which of the different models of one family this is, for example "custom_voice". Empty when they are all alike.</summary>
    public string Kind { get; init; } = "";

    public bool Speaks => Tasks.Any(t => t is "tts" or "clone" or "design");

    public bool Hears => Tasks.Contains("asr");

    /// <summary>The voices it was made with, by their ids.</summary>
    public IReadOnlyList<string> Voices => Request.TryGetValue("voice_id", out var voices) ? voices.Values : [];

    /// <param name="language">Two-letter code, for example "lv".</param>
    /// <returns>True also for a model that does not list its languages one by one, because it knows very many.</returns>
    public bool Knows(string language) => FindLanguage(language) is not null || !Languages.Any(l => CodeOf(l) is not null);

    /// <returns>What this model calls the language; null when it does not name it.</returns>
    public string? FindLanguage(string language)
    {
        var named = Languages.Concat(Request.TryGetValue("language", out var option) ? option.Values : []).ToList();
        return named.Find(l => l.Equals(language, StringComparison.OrdinalIgnoreCase)) ?? named.Find(l => CodeOf(l) == language);
    }

    /// <summary>Reads the description. What is missing or of another kind than expected is left out.</summary>
    /// <param name="kind">See <see cref="Kind"/>.</param>
    /// <returns>Null when it is no description of a model.</returns>
    public static AudioModelShape? Parse(string? description, string kind = "")
    {
        try
        {
            using var json = JsonDocument.Parse(description ?? "{}");
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "family") is not { Length: > 0 } family)
            {
                return null;
            }

            var options = root.TryGetProperty("options", out var all) && all.ValueKind == JsonValueKind.Object ? all : default;
            return new AudioModelShape(family, Text(root, "display_name") is { Length: > 0 } name ? name : family)
            {
                Kind = kind,
                Tasks = Texts(root, "tasks"),
                Abilities = [.. ListAbilities(root, "tts").Concat(ListAbilities(root, "clone")).Distinct()],
                SpeaksLikeSample = ListAbilities(root, "tts").Contains(SampleAbility),
                Languages = Texts(root, "languages"),
                Request = Options(options, "request"),
                Session = Options(options, "session"),
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The two-letter code of a language in any spelling; null for words such as "auto" and "50+ languages".</summary>
    public static string? CodeOf(string language)
    {
        var first = language.Split('-', '_')[0].ToLowerInvariant();
        return Codes.TryGetValue(first, out var code) || Codes.TryGetValue(language.ToLowerInvariant(), out code) ? code : null;
    }

    private static readonly Dictionary<string, string> Codes = ListCodes();

    private static Dictionary<string, string> ListCodes()
    {
        var codes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var language in Speech.Languages.All.Where(l => l.Code != Speech.Languages.Automatic))
        {
            codes.TryAdd(language.Code, language.Code);
            codes.TryAdd(language.Name.ToLowerInvariant(), language.Code);
            if (language.Code.Length == 2)
            {
                codes.TryAdd(CultureInfo.GetCultureInfo(language.Code).ThreeLetterISOLanguageName, language.Code);
            }
        }

        // Other codes for the same languages.
        foreach (var (other, code) in new[] { ("nb", "no"), ("nob", "no"), ("fil", "tl"), ("tgl", "tl"), ("jv", "jw"), ("iw", "he"), ("jp", "ja"), ("cmn", "zh"), ("mandarin", "zh"), ("filipino", "tl") })
        {
            codes.TryAdd(other, code);
        }

        return codes;
    }

    private static string? Text(JsonElement parent, string name) => parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IReadOnlyList<string> Texts(JsonElement parent, string name) => parent.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
        ? [.. list.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).Where(v => v.Length > 0)] : [];

    private static IReadOnlyList<string> ListAbilities(JsonElement root, string task) =>
        root.TryGetProperty("capabilities", out var all) && all.ValueKind == JsonValueKind.Object ? Texts(all, task) : [];

    private static Dictionary<string, AudioModelOption> Options(JsonElement options, string scope)
    {
        var found = new Dictionary<string, AudioModelOption>(StringComparer.Ordinal);
        if (options.ValueKind == JsonValueKind.Object && options.TryGetProperty(scope, out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var option in list.EnumerateArray().Where(o => o.ValueKind == JsonValueKind.Object))
            {
                if (Text(option, "name") is { Length: > 0 } name)
                {
                    found[name] = new AudioModelOption(name, option.TryGetProperty("default", out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : null, Texts(option, "values"));
                }
            }
        }

        return found;
    }
}
