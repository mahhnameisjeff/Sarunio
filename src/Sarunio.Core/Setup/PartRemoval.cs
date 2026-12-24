using Sarunio.Core.Models;

namespace Sarunio.Core.Setup;

/// <summary>
/// What happens to the models of a part when the part goes, so the user can be told before anything is deleted. A file is
/// deleted only when the app has downloaded it itself and no other model uses it.
/// </summary>
/// <param name="Models">Leave the library.</param>
/// <param name="Deleted">Full paths of the files that go: models, and what came along with them.</param>
/// <param name="Shared">Files that stay because another model uses them.</param>
/// <param name="Unlisted">
/// Files that stay because they are not in <see cref="DownloadedFiles"/>: the user put them there, or the app downloaded
/// them before it kept that list. Nobody can tell which, so they are treated as the user's.
/// </param>
public sealed record PartRemoval(IReadOnlyList<ModelEntry> Models, IReadOnlyList<string> Deleted, IReadOnlyList<string> Shared, IReadOnlyList<string> Unlisted)
{
    /// <summary>Changes nothing. Looks at the disk, so not for the UI thread.</summary>
    /// <param name="modelFolder">Where downloaded models go now. Earlier ones may be in another folder, and are found there too.</param>
    /// <param name="isFree">Whether a model may go; false for one the user has chosen for something.</param>
    public static PartRemoval Plan(AppPart part, StarterCatalog catalog, ModelLibrary library, DownloadedFiles downloaded, string modelFolder, Func<ModelEntry, bool> isFree)
    {
        // A model the user keeps somewhere else is theirs, also when it has the name of one of the part.
        string[] folders = [modelFolder, ModelsFolder.DefaultFor(library.DataFolder).FullPath];
        bool CameWith(StarterModel model, string path) => string.Equals(Path.GetFileName(path), model.FileName, StringComparison.OrdinalIgnoreCase)
            && (folders.Any(f => string.Equals(path, Path.GetFullPath(Path.Combine(f, model.FileName)), StringComparison.OrdinalIgnoreCase)) || downloaded.FindFolder(path) is not null);
        var going = catalog.ModelsOf(part)
            .SelectMany(m => library.Entries.Where(e => e.Source.Path is { } path && CameWith(m, path) && isFree(e)).Select(e => (Model: m, Entry: e, Folder: Path.GetDirectoryName(e.Source.Path)!)))
            .ToList();
        var used = FindUsed(catalog, library.Entries.Where(e => !going.Any(g => g.Entry.Id == e.Id)));
        var files = going.SelectMany(g => g.Model.ListFiles().Select(f => Path.Combine(g.Folder, f.FileName))).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists)
            .ToLookup(f => used.Contains(f) ? Fate.Shared : downloaded.Contains(f) ? Fate.Deleted : Fate.Unlisted);
        return new PartRemoval([.. going.Select(g => g.Entry)], [.. files[Fate.Deleted]], [.. files[Fate.Shared]], [.. files[Fate.Unlisted]]);
    }

    /// <summary>Does it. Unload the models first.</summary>
    /// <exception cref="IOException">A file is in use.</exception>
    public async Task ApplyAsync(StarterCatalog catalog, ModelLibrary library, DownloadedFiles downloaded, CancellationToken ct = default)
    {
        foreach (var model in Models)
        {
            await library.RemoveAsync(model.Id, ct).ConfigureAwait(false);
        }

        // Looked at again, because both may have changed while the user was reading the question.
        var used = FindUsed(catalog, library.Entries);
        foreach (var file in Deleted.Where(f => !used.Contains(f) && downloaded.Contains(f)))
        {
            File.Delete(file);
            await downloaded.RemoveAsync(file, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Every file these models need. Some name their companions in their settings; the engine finds others by their place next to the model.</summary>
    private static HashSet<string> FindUsed(StarterCatalog catalog, IEnumerable<ModelEntry> entries) => entries
        .SelectMany(e => e.ListFiles().Concat(Path.GetDirectoryName(e.Source.Path) is { } folder
            ? (catalog.Find(e)?.Companions ?? []).Select(c => Path.Combine(folder, c.FileName)) : []))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private enum Fate
    {
        Deleted,
        Shared,
        Unlisted,
    }
}
