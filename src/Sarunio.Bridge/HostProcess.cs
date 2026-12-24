using System.ComponentModel;
using System.Diagnostics;

namespace Sarunio.Bridge;

/// <summary>For a game: starts Sarunio without a window and connects to it. Sarunio ends by itself when the game goes away, also when it crashes.</summary>
public sealed class HostProcess : IAsyncDisposable
{
    public const string FileName = "Sarunio.Host.exe";

    /// <summary>Only until it answers. The models are loaded later.</summary>
    private static readonly TimeSpan LongestStart = TimeSpan.FromSeconds(30);

    /// <summary>Unloading the models takes a moment.</summary>
    private static readonly TimeSpan LongestEnd = TimeSpan.FromSeconds(20);

    private readonly Process _process;

    private HostProcess(Process process, BridgeConnection connection) => (_process, Connection) = (process, connection);

    public BridgeConnection Connection { get; }

    public int Id => _process.Id;

    /// <param name="path">Of <see cref="FileName"/>.</param>
    /// <exception cref="IOException">It could not be started; the message says why.</exception>
    public static async Task<HostProcess> StartAsync(string path, CancellationToken ct = default)
    {
        // A pipe of its own, so nobody else is in the way.
        var pipeName = $"{BridgeConnection.PipeName}-{Guid.NewGuid():N}";
        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo(path, ["--once", "--pipe", pipeName]) { UseShellExecute = false, CreateNoWindow = true })!;
        }
        catch (Win32Exception e)
        {
            throw new IOException($"Sarunio could not be started from {path}. {e.Message}", e);
        }

        try
        {
            return new HostProcess(process, await BridgeConnection.ConnectAsync(pipeName, LongestStart, ct).ConfigureAwait(false));
        }
        catch (TimeoutException e)
        {
            End(process);
            throw new IOException($"Sarunio was started from {path}, but does not answer.", e);
        }
        catch
        {
            End(process);
            throw;
        }
    }

    /// <summary>Ends the conversation and waits until the memory of the graphics card is free again.</summary>
    public async ValueTask DisposeAsync()
    {
        await Connection.DisposeAsync().ConfigureAwait(false);
        try
        {
            await _process.WaitForExitAsync().WaitAsync(LongestEnd).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // What it has started ends with it.
        }

        End(_process);
    }

    private static void End(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
        }

        process.Dispose();
    }
}
