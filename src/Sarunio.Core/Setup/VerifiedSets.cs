using Sarunio.Core.Models;

namespace Sarunio.Core.Setup;

/// <summary>A model file as it is everywhere: its exact size, and its name as it was when checked.</summary>
public sealed record ModelFingerprint(string File, long SizeBytes)
{
    /// <returns>Null when the model's file is not there.</returns>
    public static ModelFingerprint? Of(ModelEntry entry) =>
        entry.Source.Path is { } path && new FileInfo(path) is { Exists: true } file ? new ModelFingerprint(file.Name, file.Length) : null;

    /// <summary>
    /// The size alone decides: people rename files, while two different models of exactly the same size in bytes are
    /// practically unheard of. The name stays in the list for people to read.
    /// </summary>
    public bool Matches(ModelEntry entry) => Of(entry) is { } other && other.SizeBytes == SizeBytes;
}

/// <summary>Models that went through the combination check together; see <see cref="Conversation.CombinationCheck"/>.</summary>
public sealed record VerifiedSet
{
    public required string Name { get; init; }

    public required ModelFingerprint Chat { get; init; }

    public required ModelFingerprint SpeechToText { get; init; }

    public required ModelFingerprint Voice { get; init; }

    /// <summary>When, as yyyy-MM-dd.</summary>
    public required string VerifiedOn { get; init; }

    /// <summary>The graphics card it ran on.</summary>
    public string Gpu { get; init; } = "";

    /// <summary>What was measured, in a line or two.</summary>
    public string Results { get; init; } = "";

    /// <summary>False for a set that was checked and did not pass: it is known not to work well.</summary>
    public bool Passed { get; init; } = true;

    /// <summary>What did not pass, in a line; empty when all passed.</summary>
    public string Problems { get; init; } = "";
}

/// <summary>
/// The combinations of chat model, speech recognition and voice that were checked together and work, from
/// starter/verified-sets.json. Anything else is unverified: it may work, but nobody has made sure.
/// </summary>
public sealed class VerifiedSets
{
    private const string FileName = "verified-sets.json";

    private VerifiedSets(IReadOnlyList<VerifiedSet> sets) => All = sets;

    public IReadOnlyList<VerifiedSet> All { get; }

    /// <summary>An empty list when the file is missing, so nothing counts as verified.</summary>
    /// <exception cref="InvalidDataException">The file has a mistake.</exception>
    public static async Task<VerifiedSets> LoadAsync(string starterFolder, CancellationToken ct = default) =>
        new((await JsonStore.LoadAsync<Content>(Path.Combine(starterFolder, FileName), ct).ConfigureAwait(false))?.Sets ?? []);

    public IReadOnlyList<VerifiedSet> Verified => [.. All.Where(s => s.Passed)];

    /// <returns>The result of the check for these models, passed or not; null when they were never checked together.</returns>
    public VerifiedSet? Find(ModelEntry chat, ModelEntry speechToText, ModelEntry voice) =>
        ModelFingerprint.Of(chat) is { } c && ModelFingerprint.Of(speechToText) is { } s && ModelFingerprint.Of(voice) is { } v ? Find(c.SizeBytes, s.SizeBytes, v.SizeBytes) : null;

    /// <summary>The same for models that are not downloaded yet, by the sizes the download list gives.</summary>
    public VerifiedSet? Find(long chatBytes, long speechToTextBytes, long voiceBytes) =>
        All.FirstOrDefault(s => s.Chat.SizeBytes == chatBytes && s.SpeechToText.SizeBytes == speechToTextBytes && s.Voice.SizeBytes == voiceBytes);

    /// <summary>Adds the result of a check, or replaces the earlier result for the same models, and saves the file.</summary>
    public static async Task<VerifiedSets> RecordAsync(string starterFolder, VerifiedSet set, CancellationToken ct = default)
    {
        var sets = (await LoadAsync(starterFolder, ct).ConfigureAwait(false)).All
            .Where(s => s.Chat != set.Chat || s.SpeechToText != set.SpeechToText || s.Voice != set.Voice).Append(set).ToList();
        await JsonStore.SaveAsync(Path.Combine(starterFolder, FileName), new Content { Sets = sets }, ct).ConfigureAwait(false);
        return new VerifiedSets(sets);
    }

    private sealed record Content
    {
        public int Version { get; init; } = 1;

        public IReadOnlyList<VerifiedSet> Sets { get; init; } = [];
    }
}
