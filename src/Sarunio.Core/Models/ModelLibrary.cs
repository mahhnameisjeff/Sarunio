using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Sarunio.Core.Content;
using Sarunio.Core.Llm;
using Sarunio.Core.Models.Files;

namespace Sarunio.Core.Models;

/// <summary>A model could not be added or changed. The message is meant for the user.</summary>
public class ModelLibraryException(string message) : Exception(message), IPlainProblem
{
    public string? Plain { get; init; }

    /// <summary>A model or its file is not there. Trying again does not help before it is.</summary>
    public bool IsMissing { get; init; }
}

/// <summary>The file does not say what it is for, so the user has to pick the engine.</summary>
public sealed class ModelChoiceNeededException(string message, IReadOnlyList<IBackendFactory> choices) : ModelLibraryException(message)
{
    public IReadOnlyList<IBackendFactory> Choices { get; } = choices;
}

/// <summary>
/// The models the user added, stored in models.json. Several screens hold one of these, so every change starts from what
/// is in the file now. One object is not safe for use from several threads at once.
/// </summary>
public sealed class ModelLibrary
{
    private const string FileName = "models.json";

    private static readonly SemaphoreSlim Storing = new(1, 1);

    /// <summary>Where files have gone while the app was running. A screen may still hold an entry from before.</summary>
    private static readonly ConcurrentDictionary<string, string> Moved = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _path;
    private readonly BackendRegistry _backends;
    private readonly List<ModelEntry> _entries;

    private readonly bool _allowsUncensored;

    private ModelLibrary(string path, BackendRegistry backends, List<ModelEntry> entries, bool allowsUncensored)
    {
        _allowsUncensored = allowsUncensored;
        _path = path;
        _backends = backends;
        _entries = entries;
    }

    public IReadOnlyList<ModelEntry> Entries => _entries;

    /// <summary>Where models.json is, and everything else that is stored about the models.</summary>
    internal string DataFolder => Path.GetDirectoryName(Path.GetFullPath(_path))!;

    public static async Task<ModelLibrary> LoadAsync(string dataFolder, BackendRegistry backends, CancellationToken ct = default)
    {
        var path = Path.Combine(dataFolder, FileName);
        return new ModelLibrary(path, backends, await ReadAsync(path, ct).ConfigureAwait(false), await AllowsUncensoredAsync(dataFolder, ct).ConfigureAwait(false));
    }

    private static async Task<bool> AllowsUncensoredAsync(string dataFolder, CancellationToken ct)
    {
        try
        {
            return (await AppSettings.LoadAsync(dataFolder, ct).ConfigureAwait(false)).AllowsUncensored;
        }
        catch (InvalidDataException)
        {
            // Whoever reads the settings for themselves says what is wrong with them.
            return false;
        }
    }

    /// <summary>Why the user may not use a model now, although it could be loaded; null when they may.</summary>
    public string? FindRefusal(ModelEntry entry) => UncensoredModels.FindProblem(entry, _allowsUncensored);

    private static async Task<List<ModelEntry>> ReadAsync(string path, CancellationToken ct)
    {
        var content = await JsonStore.LoadAsync<Content>(path, ct).ConfigureAwait(false);
        var repeated = content?.Models.GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return repeated is null
            ? [.. (content?.Models ?? []).Select(m => Resolve(m, folder))]
            : throw new InvalidDataException($"{path} contains the id '{repeated.Key}' twice. Rename one of them.");
    }

    /// <summary>Applies a change to the newest state and stores it. Nothing changes when it throws.</summary>
    private async Task<T> ChangeAsync<T>(Func<List<ModelEntry>, T> change, CancellationToken ct)
    {
        await Storing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var entries = await ReadAsync(_path, ct).ConfigureAwait(false);
            var before = entries.ToList();
            _entries.Clear();
            _entries.AddRange(entries);
            var result = change(entries);
            if (!entries.SequenceEqual(before))
            {
                await SaveAsync(entries, ct).ConfigureAwait(false);
                _entries.Clear();
                _entries.AddRange(entries);
            }

            return result;
        }
        finally
        {
            Storing.Release();
        }
    }

    public ModelEntry? Find(string id) => _entries.Find(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether the file and the engine of a model are there and the user may use it, so it can be loaded. Looks at files, so not for the UI thread.</summary>
    public bool IsUsable(ModelEntry entry) => FindRefusal(entry) is null && File.Exists(entry.Source.Path) && _backends.TryGet(entry.Role, entry.Backend, out var backend) && backend.IsInstalled;

    /// <summary>Whether a model is here that cannot run before an optional part is added. Looks at files, so not for the UI thread.</summary>
    /// <param name="partName">See <see cref="IBackendFactory.PartName"/>.</param>
    public bool IsWaitingFor(string partName) =>
        Entries.Any(e => _backends.TryGet(e.Role, e.Backend, out var backend) && backend.PartName == partName && !backend.IsInstalled && File.Exists(e.Source.Path));

    /// <summary>Inspects a file, picks the engine that can run it and stores it. The file itself stays where it is.</summary>
    /// <param name="role">Needed only when the file does not say what it is for.</param>
    /// <param name="backendId">Needed only when several engines can run the file.</param>
    /// <exception cref="ModelLibraryException">The file cannot be used, or the user has to choose an engine.</exception>
    /// <exception cref="InvalidDataException">The file is damaged or incomplete.</exception>
    public async Task<ModelEntry> AddAsync(string path, ModelRole? role = null, string? backendId = null, CancellationToken ct = default)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path))
        {
            throw new ModelLibraryException($"There is no file at {path}.");
        }

        void ThrowIfKnown(IEnumerable<ModelEntry> entries)
        {
            if (entries.FirstOrDefault(e => string.Equals(e.Source.Path, path, StringComparison.OrdinalIgnoreCase)) is { } existing)
            {
                throw new ModelLibraryException($"This file is already in the library as '{existing.Id}'.");
            }
        }

        ThrowIfKnown(_entries);
        var file = await ModelFileInspector.InspectAsync(path, ct).ConfigureAwait(false);
        var backend = ChooseBackend(file, role, backendId);
        ModelEntry Create() => new()
        {
            Id = CreateId(Path.GetFileNameWithoutExtension(path)),
            Role = backend.Role,
            Backend = backend.Id,
            Source = new ModelSource { Kind = ModelSourceKind.File, Path = path },
            Settings = new ModelSettings
            {
                ContextSize = file.Chat is { } chat ? Math.Min(FitEstimator.DefaultContextSize, chat.MaxContext) : null,
            },
            Sampler = backend.Role == ModelRole.Chat ? CreateSampler(file.Advice) : null,
        };

        return await ChangeAsync(
            entries =>
            {
                ThrowIfKnown(entries);
                var entry = Create();
                entries.Add(entry);
                return entry;
            },
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts with what the maker of the model has written into its file. The engine takes the rest from there by itself.
    /// What would be unusable in a conversation does not count: with a very low temperature some models only repeat themselves.
    /// </summary>
    private static SamplerSettings CreateSampler((double? Temperature, double? RepeatPenalty) advice)
    {
        var usual = new SamplerSettings();
        return usual with
        {
            Temperature = advice.Temperature is >= 0.4 and <= 1.5 and var temperature ? Math.Round(temperature, 2) : usual.Temperature,
            RepeatPenalty = advice.RepeatPenalty is > 1 and <= 1.3 and var penalty ? Math.Round(penalty, 2) : usual.RepeatPenalty,
        };
    }

    /// <summary>Points a model at its file again, after that was moved or renamed. Its id and settings stay.</summary>
    /// <exception cref="ModelLibraryException">The file is of another kind.</exception>
    /// <exception cref="InvalidDataException">The file is damaged or incomplete.</exception>
    public async Task<ModelEntry> RelocateAsync(string id, string path, CancellationToken ct = default)
    {
        path = Path.GetFullPath(path);
        var entry = Find(id) ?? throw new ModelLibraryException($"There is no model '{id}' in the library.");
        ChooseBackend(await ModelFileInspector.InspectAsync(path, ct).ConfigureAwait(false), entry.Role, entry.Backend);
        var moved = entry with { Source = entry.Source with { Path = path } };
        await UpdateAsync(moved, ct).ConfigureAwait(false);
        return moved;
    }

    /// <summary>Stores changed settings of a model that is already in the library.</summary>
    /// <exception cref="ModelLibraryException">The model is no longer in the library.</exception>
    public Task UpdateAsync(ModelEntry entry, CancellationToken ct = default) => ChangeAsync(
        entries =>
        {
            var index = entries.FindIndex(e => e.Id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase));
            return index >= 0 ? entries[index] = FindAgain(entry) : throw new ModelLibraryException($"There is no model '{entry.Id}' in the library.");
        },
        ct);

    /// <summary>Reads what is stored now.</summary>
    internal Task RefreshAsync(CancellationToken ct) => ChangeAsync(_ => true, ct);

    /// <summary>Points every model at the new places of files that were moved, all in one step.</summary>
    /// <param name="moved">Full paths, old and new.</param>
    internal async Task RepointAsync(IReadOnlyDictionary<string, string> moved, CancellationToken ct)
    {
        try
        {
            await ChangeAsync(
                entries =>
                {
                    foreach (var (from, to) in moved)
                    {
                        Moved.TryRemove(to, out _);
                        Moved[from] = to;
                    }

                    for (var i = 0; i < entries.Count; i++)
                    {
                        entries[i] = Repoint(entries[i], path => moved.TryGetValue(path, out var to) ? to : path);
                    }

                    return true;
                },
                ct).ConfigureAwait(false);
        }
        catch
        {
            // Nothing was stored, so the files stay where they were.
            foreach (var from in moved.Keys)
            {
                Moved.TryRemove(from, out _);
            }

            throw;
        }
    }

    /// <summary>
    /// Files the engine of a model finds by their place, seen from the model file. They have to go wherever it goes. Looks at
    /// the disk, and leaves out what is not there.
    /// </summary>
    internal IEnumerable<string> ListFilesBeside(ModelEntry entry) => entry.Source.Path is not { Length: > 0 } path ? []
        : ModelFileInspector.ListOtherParts(path).Concat(_backends.TryGet(entry.Role, entry.Backend, out var backend) ? backend.FindCompanions(path) : [])
            .Select(Path.GetFullPath).Where(File.Exists);

    /// <summary>The same model, with its files where they are now if they were moved since the entry was read.</summary>
    internal static ModelEntry FindAgain(ModelEntry entry) => Moved.IsEmpty ? entry : Repoint(entry, FindMoved);

    private static string FindMoved(string path)
    {
        while (Moved.TryGetValue(path, out var to) && !File.Exists(path))
        {
            path = to;
        }

        return path;
    }

    /// <param name="find">Gets a full path and gives the one to store.</param>
    private static ModelEntry Repoint(ModelEntry entry, Func<string, string> find) => WithPaths(
        entry,
        path => find(Path.GetFullPath(path)),
        (value, _) => Path.IsPathFullyQualified(value) && Path.GetFullPath(value) is var path && find(path) is var to && to != path ? to : value);

    /// <summary>Forgets a model. The model file is not deleted.</summary>
    public Task<bool> RemoveAsync(string id, CancellationToken ct = default) =>
        ChangeAsync(entries => entries.RemoveAll(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) > 0, ct);

    private IBackendFactory ChooseBackend(ModelFileInfo file, ModelRole? role, string? backendId)
    {
        if (file.Problem is { } problem)
        {
            throw new ModelLibraryException(problem);
        }

        if (role is not null && file.Role is not null && role != file.Role)
        {
            throw new ModelLibraryException($"This is {Describe(file)}, so it cannot be used for the role '{NameOf(role.Value)}'.");
        }

        role ??= file.Role;
        var choices = _backends.All
            .Where(b => b.CanLoad(file) && (role is null || b.Role == role)
                && (backendId is null || b.Id.Equals(backendId, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        return choices.Count switch
        {
            1 => choices[0],
            0 => throw new ModelLibraryException(ExplainNoBackend(file, role, backendId)),
            _ => throw new ModelChoiceNeededException("This file does not say what it is for. Choose the engine that should run it.", choices),
        };
    }

    private string ExplainNoBackend(ModelFileInfo file, ModelRole? role, string? backendId)
    {
        if (file.Format == ModelFileFormat.Unknown)
        {
            return "This is not a kind of model file Sarunio knows.";
        }

        var engines = (role is { } known ? _backends.ForRole(known) : _backends.All)
            .Where(b => backendId is null || b.Id.Equals(backendId, StringComparison.OrdinalIgnoreCase))
            .Select(b => $"{b.DisplayName} needs {b.FileTypes}")
            .ToList();
        return engines.Count == 0
            ? $"This is {Describe(file)}, but there is no engine for it in this version."
            : $"This is {Describe(file)}, but no engine in this version can run it: {string.Join("; ", engines)}.";
    }

    private static string Describe(ModelFileInfo file)
    {
        var what = file.Role switch
        {
            ModelRole.Chat => "a chat model",
            ModelRole.Stt => "a speech-to-text model",
            ModelRole.Vad => "a voice activity model",
            ModelRole.Tts => "a voice model",
            ModelRole.Image => "an image model",
            ModelRole.Embedding => "an embedding model",
            _ => "a model file of unknown purpose",
        };
        var format = file.Format switch
        {
            ModelFileFormat.Gguf => "GGUF",
            ModelFileFormat.WhisperGgml => "whisper.cpp format",
            ModelFileFormat.Onnx => "ONNX",
            _ => file.Format.ToString().ToLowerInvariant(),
        };
        return file.Family is null ? $"{what} ({format})" : $"{what} ({file.Family}, {format})";
    }

    private static string NameOf(ModelRole role) => role.ToString().ToLowerInvariant();

    /// <summary>Turns "Rocinante-X-12B-v1b-Q4_K_M" into "rocinante-x-12b-v1b-q4-k-m", numbered when taken.</summary>
    private string CreateId(string name)
    {
        var slug = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c == '.')
            {
                slug.Append(c);
            }
            else if (slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }

        var id = slug.ToString().Trim('-', '.');
        id = id.Length == 0 ? "model" : id;
        var unique = id;
        for (var number = 2; Find(unique) is not null; number++)
        {
            unique = $"{id}-{number}";
        }

        return unique;
    }

    private Task SaveAsync(List<ModelEntry> entries, CancellationToken ct) =>
        JsonStore.SaveAsync(_path, new Content { Models = [.. entries.Select(m => Shorten(m, DataFolder))] }, ct);

    /// <summary>For the file: see <see cref="StoredPath"/>.</summary>
    private static ModelEntry Shorten(ModelEntry entry, string folder) => WithPaths(
        entry,
        path => StoredPath.Shorten(path, folder),
        (value, _) =>
        {
            if (!Path.IsPathFullyQualified(value))
            {
                return value;
            }

            // A short one always starts with a dot, which tells it from settings that are no paths.
            var path = Path.GetFullPath(value);
            var shorter = StoredPath.Shorten(path, folder);
            return shorter == path ? value : shorter.StartsWith("../", StringComparison.Ordinal) ? shorter : "./" + shorter;
        });

    /// <summary>From the file: every path is a full one from here on. Looks at the disk for the files that settings name.</summary>
    private static ModelEntry Resolve(ModelEntry entry, string folder) => WithPaths(
        entry,
        path => StoredPath.Resolve(path, folder),
        (value, model) =>
        {
            var isRelative = value.StartsWith("../", StringComparison.Ordinal) || value.StartsWith("./", StringComparison.Ordinal);
            if (!isRelative && !Path.IsPathFullyQualified(value))
            {
                return value;
            }

            // Earlier versions stored these in full, so they are wrong once the folder of the app was moved. The model itself was found.
            var path = isRelative ? StoredPath.Resolve(value, folder) : value;
            return !File.Exists(path) && Path.GetDirectoryName(model) is { } place && Path.Combine(place, Path.GetFileName(path)) is var beside && File.Exists(beside) ? beside : path;
        });

    /// <param name="change">For the model file.</param>
    /// <param name="changeSetting">For each add-on, and each text among the engine settings, which may be a path, with the changed path of the model file.</param>
    private static ModelEntry WithPaths(ModelEntry entry, Func<string, string> change, Func<string, string?, string> changeSetting)
    {
        entry = entry.Source.Path is { Length: > 0 } path ? entry with { Source = entry.Source with { Path = change(path) } } : entry;
        if (entry.Settings.AddOns is { } addOns)
        {
            entry = entry with { Settings = entry.Settings with { AddOns = [.. addOns.Select(a => a with { Path = changeSetting(a.Path, entry.Source.Path) })] } };
        }

        if (entry.Settings.EngineSettings is not { } settings || !settings.Values.Any(v => v.ValueKind == JsonValueKind.String))
        {
            return entry;
        }

        var changed = settings.ToDictionary(s => s.Key, s => s.Value.ValueKind == JsonValueKind.String
            ? JsonSerializer.SerializeToElement(changeSetting(s.Value.GetString()!, entry.Source.Path)) : s.Value);
        return entry with { Settings = entry.Settings with { EngineSettings = changed } };
    }

    private sealed record Content
    {
        public int Version { get; init; } = 1;

        public List<ModelEntry> Models { get; init; } = [];
    }
}
