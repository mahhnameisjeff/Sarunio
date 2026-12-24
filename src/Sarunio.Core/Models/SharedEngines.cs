using Sarunio.Core.Setup;

namespace Sarunio.Core.Models;

/// <summary>What everything in a program that runs models shares: the engines, the only ModelManager, and the hardware.</summary>
public class SharedEngines : IAsyncDisposable
{
    private readonly Task<BackendRegistry> _backends;
    private Task<HardwareInfo> _hardware;
    private readonly Lazy<Task<ModelManager>> _models;

    public SharedEngines()
        : this(Task.Run(() => BackendRegistry.Discover(AppContext.BaseDirectory)), HardwareInfo.DetectAsync())
    {
    }

    /// <summary>With stand-ins for tests.</summary>
    protected internal SharedEngines(Task<BackendRegistry> backends, Task<HardwareInfo> hardware)
    {
        (_backends, _hardware) = (backends, hardware);
        _models = new(async () =>
        {
            // An engine only learns which graphics card to use when its library is loaded, so that has to wait for the choice.
            await _hardware.ConfigureAwait(false);
            return new ModelManager(await _backends.ConfigureAwait(false), async ct => await (await _hardware.ConfigureAwait(false)).RefreshAsync(ct).ConfigureAwait(false));
        });
    }

    /// <summary>Makes every engine use the same graphics card. Only once, before anything asks for the hardware or an engine.</summary>
    /// <param name="name">From <see cref="GraphicsCard.List"/>; null leaves it to the app.</param>
    public void UseGraphicsCard(string? name)
    {
        var detected = _hardware;
        _hardware = Task.Run(async () => GraphicsCard.Use(await detected.ConfigureAwait(false), name));
    }

    public Task<BackendRegistry> GetBackendsAsync() => _backends;

    public Task<ModelManager> GetModelsAsync() => _models.Value;

    /// <summary>The hardware with the memory that is free right now.</summary>
    public async Task<HardwareInfo> MeasureAsync(CancellationToken ct = default) =>
        await (await _hardware.WaitAsync(ct).ConfigureAwait(false)).RefreshAsync(ct).ConfigureAwait(false);

    /// <summary>Keeps right what Setup has chosen. Looks at the disk, so not for the UI thread.</summary>
    /// <exception cref="InvalidDataException">The settings or the list of suggested models cannot be read.</exception>
    public async Task<SetupKeeper> GetSetupKeeperAsync(CancellationToken ct = default)
    {
        var folder = await ModelsFolder.LoadAsync(AppFolders.Data, ct).ConfigureAwait(false);
        return new SetupKeeper(AppFolders.Data, folder, await StarterCatalog.LoadAsync(AppFolders.Starter, ct).ConfigureAwait(false), new PartInstaller(AppFolders.Root),
            await _hardware.WaitAsync(ct).ConfigureAwait(false), FreeSpace.Look(folder.FullPath, AppFolders.Root));
    }

    /// <summary>Unloads every model.</summary>
    public async ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        if (_models.IsValueCreated)
        {
            await (await _models.Value.ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false);
        }
    }
}
