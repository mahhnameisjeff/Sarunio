using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace Sarunio.Core.Privacy;

/// <summary>Whether the private files of a data folder are protected, and the key for them when this Windows user has it.</summary>
/// <param name="Key">Null when nothing is protected, or it is and the key is not there.</param>
/// <param name="IsOn">New files are sealed. False with a key while the protection is being taken off.</param>
/// <param name="IsLocked">There are sealed files, and no key to open them.</param>
public sealed record Vault(DataKey? Key, bool IsOn, bool IsLocked)
{
    /// <summary>In the data folder. Says how this Windows user opens the files.</summary>
    public const string FileName = "key.json";

    private static readonly Vault Off = new(null, false, false);

    /// <summary>By data folder. Each is read once: only the app itself changes it, and it says so here.</summary>
    private static readonly ConcurrentDictionary<string, Vault> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads files the first time, so not for the UI thread.</summary>
    public static Vault Of(string dataFolder) => Known.GetOrAdd(NameOf(dataFolder), Read);

    /// <summary>For the next question to look again.</summary>
    internal static void Forget(string dataFolder) => Known.TryRemove(NameOf(dataFolder), out _);

    /// <summary>Keeps the key for this Windows user.</summary>
    internal static async Task SaveAsync(string dataFolder, DataKey key, bool isOn, CancellationToken ct)
    {
        var stored = new Stored { IsOn = isOn, KeyId = key.Id, Windows = Convert.ToBase64String(WindowsSeal.Seal(Encoding.ASCII.GetBytes(key.RecoveryKey))) };
        await JsonStore.SaveAsync(Path.Combine(dataFolder, FileName), stored, ct).ConfigureAwait(false);
        Known[NameOf(dataFolder)] = new Vault(key, isOn, false);
    }

    /// <summary>Which recovery key fits; null when that is not known.</summary>
    internal static string? ReadKeyId(string dataFolder) => ReadStored(dataFolder) is { KeyId.Length: > 0 } stored ? stored.KeyId : PrivateFiles.FindKeyId(dataFolder);

    private static string NameOf(string dataFolder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataFolder));

    private static Vault Read(string dataFolder)
    {
        if (ReadStored(dataFolder) is { } stored)
        {
            return OpenKey(stored.Windows) is { } key ? new Vault(key, stored.IsOn, false) : new Vault(null, stored.IsOn, true);
        }

        // Without the file, for example after somebody deleted it, the recovery key still opens everything.
        return PrivateFiles.FindKeyId(dataFolder) is null ? Off : new Vault(null, true, true);
    }

    private static DataKey? OpenKey(string text)
    {
        try
        {
            return WindowsSeal.Open(Convert.FromBase64String(text)) is { } recoveryKey ? DataKey.FromRecoveryKey(Encoding.ASCII.GetString(recoveryKey)) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static Stored? ReadStored(string dataFolder)
    {
        var path = Path.Combine(dataFolder, FileName);
        try
        {
            return BusyFile.Exists(path) ? JsonStore.Deserialize<Stored>(BusyFile.ReadText(path)) : null;
        }
        catch (JsonException)
        {
            // As good as deleted.
            return null;
        }
    }

    private sealed record Stored
    {
        /// <summary>For whoever opens the file and wonders.</summary>
        public string About { get; init; } =
            "Sarunio opens your protected files with this, on this PC and for you only. If it is lost, your recovery key still opens them.";

        public bool IsOn { get; init; }

        /// <summary>Tells which recovery key is the right one.</summary>
        public string KeyId { get; init; } = "";

        /// <summary>The recovery key, sealed by Windows for this user.</summary>
        public string Windows { get; init; } = "";
    }
}
