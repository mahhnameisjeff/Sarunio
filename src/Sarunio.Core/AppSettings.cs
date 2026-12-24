using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sarunio.Core.Content;
using Sarunio.Core.Privacy;
using Sarunio.Core.Setup;
using Sarunio.Core.Speech;

namespace Sarunio.Core;

public enum AppTheme
{
    /// <summary>Light or dark, whatever Windows uses.</summary>
    System,
    Light,
    Dark,
}

/// <summary>How long the characters' answers are.</summary>
public enum AnswerLength
{
    Short,
    Medium,
    Long,
}

/// <summary>Where the window was, in the units WPF uses.</summary>
public sealed record WindowPlace(double Left, double Top, double Width, double Height, bool IsMaximized);

/// <summary>The user's choices for the whole app, stored in settings.json.</summary>
public sealed record AppSettings
{
    private const string FileName = "settings.json";

    /// <summary>Several screens change settings, and none may undo what another has just stored.</summary>
    private static readonly SemaphoreSlim Storing = new(1, 1);

    /// <summary>Part of the microphone's name; null for the Windows default.</summary>
    public string? Microphone { get; init; }

    /// <summary>Part of the name of the speakers or headphones; null for the Windows default.</summary>
    public string? Speaker { get; init; }

    /// <summary>Loudness of the characters, from 0 to 1.</summary>
    public float Volume { get; init; } = 1;

    /// <summary>What characters call the user.</summary>
    public string UserName { get; init; } = "Friend";

    /// <summary>The most characters <see cref="AboutUser"/> may have, about 160 words. It takes room in every prompt.</summary>
    public const int LongestAboutUser = 1000;

    /// <summary>
    /// What the user wants every character to know about them, in their own words; empty for nothing. A character can
    /// be told not to know it; see <see cref="Characters.Character.KnowsAboutUser"/>.
    /// </summary>
    public string AboutUser { get; init; } = "";

    /// <summary>Shows how long a reply took, and which models are in use.</summary>
    public bool ShowsDetails { get; init; }

    /// <summary>
    /// The user chooses the models, and sees their names and settings. For all others the app speaks of what a model does.
    /// True in a file from before there was this choice, so nobody misses a screen they know; see <see cref="Fresh"/>.
    /// </summary>
    public bool ChoosesModels { get; init; } = true;

    /// <summary>Name of the graphics card models run on, from <see cref="Models.GraphicsCard.List"/>; null for the one that suits best.</summary>
    public string? GraphicsCard { get; init; }

    /// <summary>Records what the models get and answer; see <see cref="DebugLog"/>.</summary>
    public bool KeepsDebugLog { get; init; }

    /// <summary>The characters that come with the app were added once. Whoever deletes them does not want them back.</summary>
    public bool HasStarterCharacters { get; init; }

    /// <summary>Language the user speaks, as a two-letter code or "auto"; null for the one of the speech recognition model.</summary>
    public string? Language { get; init; }

    /// <summary>Where downloaded models go; empty for the folder next to the data folder. Read and changed through <see cref="Setup.ModelsFolder"/>.</summary>
    public string ModelsFolder { get; init; } = "";

    /// <summary>The answers given in Setup, and what they were given on; null before the first conversation.</summary>
    public SetupMemory? Setup { get; init; }

    /// <summary>How long a pause has to be to end the user's turn when talking hands-free.</summary>
    public double PauseSeconds { get; init; } = 0.8;

    public AnswerLength AnswerLength { get; init; } = AnswerLength.Medium;

    /// <summary>About how many sentences an answer has.</summary>
    public int AnswerSentences => AnswerLength switch
    {
        AnswerLength.Short => 2,
        AnswerLength.Long => 8,
        _ => 4,
    };

    /// <summary>How much new characters describe besides what they say. Each can have its own; see <see cref="Characters.Character.NarrationAmount"/>.</summary>
    public Characters.NarrationAmount Narration { get; init; }

    /// <summary>After so many seconds without a word a character goes on by itself; 0 waits for the user. See <see cref="Conversation.ConversationLoop.GoesOnAfter"/>.</summary>
    public int SilenceSeconds { get; init; }

    /// <summary>The shortest and longest <see cref="SilenceSeconds"/>. Any shorter, and the character would talk into every thought.</summary>
    private const int ShortestSilence = 5, LongestSilence = 600;

    [JsonIgnore]
    public TimeSpan? GoesOnAfter => SilenceSeconds > 0 ? TimeSpan.FromSeconds(SilenceSeconds) : null;

    /// <summary>Narration is read aloud, by <see cref="Narrator"/>. Each character can have it otherwise; see <see cref="Voice.NarratorVoice.Of(AppSettings, Characters.Character)"/>.
    public bool ReadsNarration { get; init; }

    /// <summary>Who reads narration when it is read aloud; null for a voice that sounds unlike the character. Kept while nobody reads.</summary>
    public Voice.NarratorVoice? Narrator { get; init; }

    /// <summary>The narrator reads in the mood of the moment, with voices that can be told one, and not always calmly.</summary>
    public bool NarratorFollowsMood { get; init; }

    /// <summary>Waits longer when a pause sounds like thinking and not like the end.</summary>
    public bool WaitsWhileThinking { get; init; } = true;

    /// <summary>How easily a voice is noticed, from 0 to 1. Higher hears quieter voices, but more noise too.</summary>
    public double Sensitivity { get; init; } = 0.5;

    public AppTheme Theme { get; init; }

    /// <summary>How much time and memory pictures may take.</summary>
    public Images.ImageQuality ImageQuality { get; init; } = Images.ImageQuality.Balanced;

    /// <summary>The shape of pictures drawn in the chat. Portraits are always square.</summary>
    public Images.PictureShape SceneShape { get; init; } = Images.PictureShape.Wide;

    /// <summary>Pictures of a character keep the face of its portrait, as well as the image model can; see <see cref="Images.FaceKeeping"/>.</summary>
    public bool KeepsFace { get; init; } = true;

    /// <summary>A character may send a picture when the user asks for one in the conversation; see <see cref="Conversation.PictureRequest"/>.</summary>
    public bool CharactersSendPictures { get; init; } = true;

    /// <summary>How large the text of the conversation is.</summary>
    public TextSize TextSize { get; init; } = TextSize.Normal;

    /// <summary>How much room there is between the lines of a message.</summary>
    public LineSpacing LineSpacing { get; init; } = LineSpacing.Normal;

    /// <summary>Less room around messages and a smaller portrait, so more of the conversation fits.</summary>
    public bool IsCompact { get; init; }

    /// <summary>Each message shows when it was said.</summary>
    public bool ShowsTimes { get; init; }

    /// <summary>How the voice says names and made-up words, for every character; a character's own list wins.</summary>
    public IReadOnlyList<Voice.Pronunciation> Pronunciations
    {
        get;

        // Compared by its entries, so settings with the same list are the same settings.
        init => field = Voice.PronunciationList.From(value);
    } = Voice.PronunciationList.Empty;

    /// <summary>A picture request with the user's choices; the shape only for scenes.</summary>
    /// <param name="model">Its words are added to both, and never take the place of what the app leaves out by itself.</param>
    public Images.ImageRequest ToImageRequest(string prompt, string negativePrompt, Images.ImageSettings? model, bool isScene) => new(Join(model?.Words, prompt))
    {
        NegativePrompt = Join(negativePrompt, model?.Unwanted),
        Settings = model ?? new Images.ImageSettings(),
        Quality = ImageQuality,
        Shape = isScene ? SceneShape : Images.PictureShape.Square,
    };

    private static string Join(string? first, string? second) => string.Join(", ", new[] { first, second }.Select(w => w?.Trim().TrimEnd(',')).Where(w => !string.IsNullOrEmpty(w)));

    /// <summary>Null before the app was closed for the first time.</summary>
    public WindowPlace? Window { get; init; }

    /// <summary>Id of the character to talk to; null for the first one.</summary>
    public string? Character { get; init; }

    /// <summary><see cref="Input.TalkKey.Id"/> of the key that talks while another app is in front; null for none.</summary>
    public string? TalkKey { get; init; }

    /// <summary>Tap the talk key to start and tap again to send, instead of holding it. Stream Deck buttons only tap.</summary>
    public bool TalkKeyTaps { get; init; }

    /// <summary>Where the small window was last; null puts it in the bottom right corner.</summary>
    public WindowPlace? SmallWindow { get; init; }

    /// <summary>The user was shown the recovery key of their protected files. Until then the app reminds them.</summary>
    public bool HasSeenRecoveryKey { get; init; }

    /// <summary>Which version of the <see cref="UsageTerms"/> the user has accepted; 0 for none.</summary>
    public int AcceptedTerms { get; init; }

    /// <summary>Uncensored chat models and explicit talk between adults are possible. Off until the user has accepted the terms that hold now.</summary>
    [JsonIgnore]
    public bool AllowsUncensored => AcceptedTerms == UsageTerms.Version;

    /// <summary>
    /// <see cref="PrivatePart"/> while the user's files are protected. All else stays readable, because the app needs it
    /// before it can open anything.
    /// </summary>
    [JsonInclude]
    internal string? Sealed { get; init; }

    /// <summary>For someone who starts the app for the first time.</summary>
    public static AppSettings Fresh { get; } = new() { ChoosesModels = false };

    /// <exception cref="InvalidDataException">The file has a mistake; the message says where.</exception>
    public static async Task<AppSettings> LoadAsync(string dataFolder, CancellationToken ct = default)
    {
        var settings = OpenPrivate(dataFolder, await JsonStore.LoadAsync<AppSettings>(Path.Combine(dataFolder, FileName), ct).ConfigureAwait(false) ?? Fresh);
        return settings with
        {
            Volume = Math.Clamp(settings.Volume, 0, 1),
            PauseSeconds = Math.Clamp(settings.PauseSeconds, 0.3, 3),
            SilenceSeconds = settings.SilenceSeconds <= 0 ? 0 : Math.Clamp(settings.SilenceSeconds, ShortestSilence, LongestSilence),
            Sensitivity = Math.Clamp(settings.Sensitivity, 0.1, 0.9),
            UserName = string.IsNullOrWhiteSpace(settings.UserName) ? new AppSettings().UserName : settings.UserName.Trim(),
            ModelsFolder = settings.ModelsFolder?.Trim() ?? "",
            AboutUser = settings.AboutUser is { Length: > LongestAboutUser } about ? about[..LongestAboutUser] : settings.AboutUser ?? "",
        };
    }

    /// <summary>For the start of the app: a damaged file is set aside, so it can still be repaired by hand, and the app goes on with defaults.</summary>
    /// <returns>The settings, and where the damaged file is now; null when there was none.</returns>
    public static async Task<(AppSettings Settings, string? Damaged)> LoadOrResetAsync(string dataFolder, CancellationToken ct = default)
    {
        try
        {
            return (await LoadAsync(dataFolder, ct).ConfigureAwait(false), null);
        }
        catch (InvalidDataException)
        {
            var path = Path.Combine(dataFolder, FileName);
            File.Move(path, path + ".bad", overwrite: true);
            return (Fresh, path + ".bad");
        }
    }

    /// <summary>Changes some settings and leaves the others as they are in the file now.</summary>
    /// <returns>All settings after the change.</returns>
    /// <exception cref="InvalidDataException">The file has a mistake. It is left as it is.</exception>
    public static async Task<AppSettings> UpdateAsync(string dataFolder, Func<AppSettings, AppSettings> change, CancellationToken ct = default)
    {
        await Storing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var changed = change(await LoadAsync(dataFolder, ct).ConfigureAwait(false));
            await JsonStore.SaveAsync(Path.Combine(dataFolder, FileName), SealPrivate(dataFolder, changed), ct).ConfigureAwait(false);
            return changed;
        }
        finally
        {
            Storing.Release();
        }
    }

    /// <returns>Which key the settings need; null when nothing in them is sealed.</returns>
    internal static string? FindKeyId(string dataFolder)
    {
        var path = Path.Combine(dataFolder, FileName);
        try
        {
            return BusyFile.Exists(path) && JsonStore.Deserialize<AppSettings>(BusyFile.ReadText(path)).Sealed is { } part ? DataKey.IdOf(Convert.FromBase64String(part)) : null;
        }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Stores the settings again when the user has turned the protection on or off.</summary>
    internal static async Task ConvertAsync(string dataFolder, CancellationToken ct)
    {
        if (BusyFile.Exists(Path.Combine(dataFolder, FileName)) && FindKeyId(dataFolder) is not null != Vault.Of(dataFolder).IsOn)
        {
            await UpdateAsync(dataFolder, s => s, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The settings into another folder, with nothing sealed.</summary>
    internal static async Task ExportAsync(string dataFolder, string folder, CancellationToken ct)
    {
        if (BusyFile.Exists(Path.Combine(dataFolder, FileName)))
        {
            await JsonStore.SaveAsync(Path.Combine(folder, FileName), await LoadAsync(dataFolder, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Copies the settings into another folder, and here forgets the part that nobody can open.</summary>
    internal static async Task SetAsideAsync(string dataFolder, string folder, CancellationToken ct)
    {
        if (BusyFile.Exists(Path.Combine(dataFolder, FileName)))
        {
            File.Copy(Path.Combine(dataFolder, FileName), Path.Combine(folder, FileName));
            await UpdateAsync(dataFolder, s => s with { Sealed = null, HasSeenRecoveryKey = false }, ct).ConfigureAwait(false);
        }
    }

    /// <summary>What is about the user. How the app looks and sounds is not.</summary>
    private sealed record PrivatePart(string UserName, string AboutUser, IReadOnlyList<Voice.Pronunciation> Pronunciations);

    private static AppSettings SealPrivate(string dataFolder, AppSettings settings)
    {
        // What could not be opened stays as it is, so nothing is lost while the user looks for the recovery key.
        if (settings.Sealed is not null || Vault.Of(dataFolder) is not { IsOn: true, Key: { } key })
        {
            return settings;
        }

        var part = JsonStore.Serialize(new PrivatePart(settings.UserName, settings.AboutUser, settings.Pronunciations));
        return settings with
        {
            Sealed = Convert.ToBase64String(key.Seal(Encoding.UTF8.GetBytes(part))),
            UserName = Fresh.UserName,
            AboutUser = Fresh.AboutUser,
            Pronunciations = Fresh.Pronunciations,
        };
    }

    private static AppSettings OpenPrivate(string dataFolder, AppSettings settings)
    {
        if (settings.Sealed is not { } text || Vault.Of(dataFolder).Key is not { } key)
        {
            return settings;
        }

        try
        {
            var part = JsonStore.Deserialize<PrivatePart>(Encoding.UTF8.GetString(key.Open(Convert.FromBase64String(text), Path.Combine(dataFolder, FileName))));
            return settings with { Sealed = null, UserName = part.UserName, AboutUser = part.AboutUser, Pronunciations = part.Pronunciations };
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            throw new InvalidDataException($"{Path.Combine(dataFolder, FileName)} has a mistake in its protected part.", e);
        }
    }

    public ListeningSettings ToListeningSettings() => new()
    {
        Threshold = (float)(1 - Sensitivity),
        EndOfSpeechDelay = TimeSpan.FromSeconds(PauseSeconds),
    };

    /// <summary>True when a conversation that was started with the other settings needs no new start.</summary>
    public bool IsSameForConversation(AppSettings other)
    {
        static AppSettings Relevant(AppSettings s) => s with { Character = null, Theme = default, Window = null, ShowsDetails = false, KeepsDebugLog = false, HasStarterCharacters = false, HasSeenRecoveryKey = false, Setup = null, ModelsFolder = "",
            TextSize = default, LineSpacing = default, IsCompact = false, ShowsTimes = false,

            // Only new characters get it.
            Narration = default,

            // A running conversation never looks at these: they are read when a picture is drawn, or belong to the app.
            SmallWindow = null, TalkKey = null, TalkKeyTaps = false, GraphicsCard = null, ImageQuality = default, SceneShape = default,

            // A running conversation takes these at once.
            Pronunciations = Voice.PronunciationList.Empty, SilenceSeconds = 0 };
        return Relevant(this) == Relevant(other);
    }
}
