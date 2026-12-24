namespace Sarunio.Core.Models;

/// <summary>A named set of models that are loaded together, for example "Talk" or "Portraits".</summary>
public sealed record ModelProfile
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public IReadOnlyList<ProfileModel> Models { get; init; } = [];
}

/// <param name="Id">Id of a model in the library.</param>
/// <param name="ContextSize">Replaces the model's own context size while this profile is active.</param>
public sealed record ProfileModel(string Id, int? ContextSize = null);

/// <summary>The user's profiles, stored in profiles.json. Not safe for use from several threads at once.</summary>
public sealed class Profiles
{
    private const string FileName = "profiles.json";

    private static readonly SemaphoreSlim Storing = new(1, 1);

    private readonly string _path;
    private readonly List<ModelProfile> _profiles;

    private string? _activeId;

    private Profiles(string path, List<ModelProfile> profiles, string? activeId)
    {
        _path = path;
        _profiles = profiles;
        _activeId = activeId;
    }

    /// <summary>The profile whose models are used, or null when none was chosen.</summary>
    public ModelProfile? Active => _activeId is { } id ? Find(id) : null;

    public IReadOnlyList<ModelProfile> All => _profiles;

    public static async Task<Profiles> LoadAsync(string dataFolder, CancellationToken ct = default)
    {
        var path = Path.Combine(dataFolder, FileName);
        var content = await JsonStore.LoadAsync<Content>(path, ct).ConfigureAwait(false);
        return new Profiles(path, content?.Profiles ?? [], content?.Active);
    }

    public ModelProfile? Find(string id) => _profiles.Find(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds the profile, or replaces the one with the same id.</summary>
    public Task SaveAsync(ModelProfile profile, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Id);
        return ChangeAsync(
            () =>
            {
                var index = _profiles.FindIndex(p => p.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    _profiles.Add(profile);
                }
                else
                {
                    _profiles[index] = profile;
                }

                return true;
            },
            ct);
    }

    /// <exception cref="ArgumentException">There is no such profile.</exception>
    public Task SetActiveAsync(string id, CancellationToken ct = default) => ChangeAsync(
        () =>
        {
            _activeId = (Find(id) ?? throw new ArgumentException($"There is no profile '{id}'.", nameof(id))).Id;
            return true;
        },
        ct);

    public Task<bool> RemoveAsync(string id, CancellationToken ct = default) => ChangeAsync(
        () =>
        {
            if (Find(id) is not { } profile)
            {
                return false;
            }

            _activeId = profile == Active ? null : _activeId;
            return _profiles.Remove(profile);
        },
        ct);

    /// <summary>The profiles that load a model, so it is not removed from the library by surprise.</summary>
    public IReadOnlyList<ModelProfile> Using(string modelId) =>
        [.. _profiles.Where(p => p.Models.Any(m => m.Id.Equals(modelId, StringComparison.OrdinalIgnoreCase)))];

    /// <summary>Looks up a profile's models with its own settings applied. Models that are no longer in the library are left out.</summary>
    public static IReadOnlyList<ModelEntry> Resolve(ModelProfile profile, ModelLibrary library) =>
        [.. profile.Models.Select(m => library.Find(m.Id) is { } entry && m.ContextSize is { } context
            ? entry with { Settings = entry.Settings with { ContextSize = context } } : library.Find(m.Id)).OfType<ModelEntry>()];

    /// <summary>Applies a change to what is in the file now, because several screens change profiles, and stores it.</summary>
    /// <param name="change">Returns false when there is nothing to store.</param>
    private async Task<bool> ChangeAsync(Func<bool> change, CancellationToken ct)
    {
        await Storing.WaitAsync(ct).ConfigureAwait(false);
        var before = (Profiles: _profiles.ToList(), Active: _activeId);
        try
        {
            var content = await JsonStore.LoadAsync<Content>(_path, ct).ConfigureAwait(false);
            _profiles.Clear();
            _profiles.AddRange(content?.Profiles ?? []);
            _activeId = content?.Active;
            if (!change())
            {
                return false;
            }

            await JsonStore.SaveAsync(_path, new Content { Active = _activeId, Profiles = _profiles }, ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            _profiles.Clear();
            _profiles.AddRange(before.Profiles);
            _activeId = before.Active;
            throw;
        }
        finally
        {
            Storing.Release();
        }
    }

    private sealed record Content
    {
        public int Version { get; init; } = 1;

        /// <summary>Id of the profile in use.</summary>
        public string? Active { get; init; }

        public List<ModelProfile> Profiles { get; init; } = [];
    }
}
