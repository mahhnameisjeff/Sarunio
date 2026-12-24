using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Sarunio.Bridge;

/// <summary>
/// The connection between a game and Sarunio, for either end: a named pipe with one JSON object per line. It is no network
/// port, so nothing outside of this PC can reach it.
/// </summary>
public sealed class BridgeConnection(PipeStream pipe) : IAsyncDisposable
{
    /// <summary>Goes up when an older game or an older Sarunio would misunderstand the messages.</summary>
    public const int Version = 1;

    /// <summary>The pipe of a host that somebody has started by hand.</summary>
    public const string PipeName = "Sarunio-game";

    private readonly StreamReader _reader = new(pipe, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
    private readonly SemaphoreSlim _writing = new(1, 1);

    /// <summary>Connects a game to a host that is already there.</summary>
    /// <exception cref="TimeoutException">There is none.</exception>
    public static async Task<BridgeConnection> ConnectAsync(string pipeName, TimeSpan timeout, CancellationToken ct = default)
    {
        // Only to a host of the same Windows user: what the player says is nobody else's business.
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(timeout, ct).ConfigureAwait(false);
            return new BridgeConnection(pipe);
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>From any thread.</summary>
    /// <exception cref="IOException">The other side is gone.</exception>
    public Task SendAsync(GameMessage message, CancellationToken ct = default) => SendAsync(message, MessageJson.Default.GameMessage, ct);

    /// <inheritdoc cref="SendAsync(GameMessage, CancellationToken)"/>
    public Task SendAsync(HostMessage message, CancellationToken ct = default) => SendAsync(message, MessageJson.Default.HostMessage, ct);

    /// <summary>For the game: what Sarunio says next. One at a time.</summary>
    /// <returns>Null when Sarunio is gone.</returns>
    /// <exception cref="JsonException">This is no message of this version.</exception>
    public Task<HostMessage?> ReadFromHostAsync(CancellationToken ct = default) => ReadAsync(MessageJson.Default.HostMessage, ct);

    /// <summary>For Sarunio: what the game says next. One at a time.</summary>
    /// <returns>Null when the game is gone.</returns>
    /// <exception cref="JsonException">This is no message of this version.</exception>
    public Task<GameMessage?> ReadFromGameAsync(CancellationToken ct = default) => ReadAsync(MessageJson.Default.GameMessage, ct);

    private async Task SendAsync<T>(T message, JsonTypeInfo<T> type, CancellationToken ct)
    {
        // A line break inside of a text is written as \n, so there is only one at the end.
        byte[] line = [.. JsonSerializer.SerializeToUtf8Bytes(message, type), (byte)'\n'];
        await _writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await pipe.WriteAsync(line, ct).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    private async Task<T?> ReadAsync<T>(JsonTypeInfo<T> type, CancellationToken ct)
        where T : class
    {
        string? line;
        try
        {
            line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return null;
        }

        return line is null ? null : JsonSerializer.Deserialize(line, type) ?? throw new JsonException("The line is empty.");
    }

    public ValueTask DisposeAsync() => pipe.DisposeAsync();
}
