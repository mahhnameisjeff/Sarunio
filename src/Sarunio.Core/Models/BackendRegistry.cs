using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Sarunio.Core.Models;

/// <summary>The engines available to the app, keyed by role and backend id.</summary>
public sealed class BackendRegistry
{
    private const string BackendAssemblyPattern = "Sarunio.Backends.*.dll";

    private readonly Dictionary<(ModelRole Role, string Id), IBackendFactory> _factories = [];

    /// <summary>All backends, ordered by role and then id.</summary>
    public IReadOnlyList<IBackendFactory> All =>
        [.. _factories.Values.OrderBy(f => f.Role).ThenBy(f => f.Id, StringComparer.Ordinal)];

    /// <summary>
    /// Registers every backend assembly found in <paramref name="directory"/>, so a new engine needs
    /// a new project but no change to Core, the Cli or the app.
    /// </summary>
    public static BackendRegistry Discover(string directory)
    {
        var registry = new BackendRegistry();
        foreach (var path in Directory.EnumerateFiles(directory, BackendAssemblyPattern).Order(StringComparer.OrdinalIgnoreCase))
        {
            registry.RegisterAssembly(Assembly.LoadFrom(path));
        }

        return registry;
    }

    public void Register(IBackendFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentException.ThrowIfNullOrWhiteSpace(factory.Id);

        if (!_factories.TryAdd(Key(factory.Role, factory.Id), factory))
        {
            throw new InvalidOperationException($"A {factory.Role} backend with id '{factory.Id}' is already registered.");
        }
    }

    public void RegisterAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var factoryTypes = assembly.GetExportedTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(IBackendFactory)));
        foreach (var type in factoryTypes)
        {
            Register((IBackendFactory)Activator.CreateInstance(type)!);
        }
    }

    public IReadOnlyList<IBackendFactory> ForRole(ModelRole role) => [.. All.Where(f => f.Role == role)];

    public bool TryGet(ModelRole role, string id, [NotNullWhen(true)] out IBackendFactory? factory) =>
        _factories.TryGetValue(Key(role, id), out factory);

    private static (ModelRole, string) Key(ModelRole role, string id) => (role, id.ToLowerInvariant());
}
