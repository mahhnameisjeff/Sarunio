using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Sarunio.Core.Setup;

/// <summary>A download that did not work. The message is for the user.</summary>
public sealed class DownloadException(string message, Exception? inner = null) : IOException(message, inner), IPlainProblem
{
    public string? Plain { get; init; }
}

/// <summary>
/// Downloads a file the user asked for: the only part of the app that uses the internet. The speed of the large model
/// servers differs a lot from one connection to the next, so a file comes in parts over several at once, and a slow one is
/// replaced. A download that was stopped goes on where it was, and a file only gets its real name once its checksum is right.
/// Problems are reported as <see cref="IOException"/> with a message for the user.
/// </summary>
public sealed class ModelDownloader(HttpMessageHandler? handler = null, TimeSpan? patience = null, int partBytes = 32 << 20) : IDisposable
{
    private const int Connections = 6;
    private const int Attempts = 5;

    private readonly HttpClient _client = new(handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>A connection that delivers nothing for this long counts as broken.</summary>
    private readonly TimeSpan _patience = patience ?? TimeSpan.FromSeconds(30);

    /// <param name="progress">Bytes of this model that are on the disk. Called from several threads, one at a time.</param>
    /// <returns>Full path of the file.</returns>
    public async Task<string> DownloadAsync(RemoteFile model, string folder, IProgress<long>? progress, CancellationToken ct)
    {
        model = model.Name.Length > 0 ? model : model with { Name = model.FileName };
        Directory.CreateDirectory(folder);
        var path = Path.GetFullPath(Path.Combine(folder, model.FileName));
        if (File.Exists(path))
        {
            if (await IsCompleteAsync(path, model, ct).ConfigureAwait(false))
            {
                progress?.Report(model.SizeBytes);
                return path;
            }

            throw NameTaken(model, folder);
        }

        var (partial, notes) = UnfinishedPaths(path);
        var known = ReadNotes(notes, partial, model);
        DriveSpace.Of(folder).Check(model.SizeBytes - (known.LongCount(p => p == 1) * partBytes));
        var parts = new Parts(model, partBytes, known, progress);
        using (var file = File.OpenHandle(partial, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, FileOptions.Asynchronous))
        using (var done = new FileStream(notes, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, bufferSize: 0))
        {
            if (known.Length == 0)
            {
                // Notes about a file that is gone would make the new one look complete.
                done.SetLength(0);
            }

            // One failure ends the others, and is the one that is reported.
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            async Task WorkAsync()
            {
                try
                {
                    while (parts.Take() is { } part)
                    {
                        await FetchPartAsync(model, part, parts, file, stop.Token).ConfigureAwait(false);
                        lock (done)
                        {
                            done.Position = part;
                            done.WriteByte(1);
                        }
                    }
                }
                catch
                {
                    await stop.CancelAsync().ConfigureAwait(false);
                    throw;
                }
            }

            var workers = Enumerable.Range(0, Connections).Select(_ => WorkAsync()).ToList();
            await ((Task)Task.WhenAll(workers)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            ct.ThrowIfCancellationRequested();
            if (workers.FirstOrDefault(w => w.IsFaulted) is { } failed)
            {
                await failed.ConfigureAwait(false);
            }
        }

        var isComplete = await IsCompleteAsync(partial, model, ct).ConfigureAwait(false);
        File.Delete(notes);
        if (!isComplete)
        {
            File.Delete(partial);
            throw new DownloadException($"{model.Name} arrived damaged. Try the download again.") { Plain = "A file arrived damaged. Try the download again." };
        }

        File.Move(partial, path);
        return path;
    }

    public void Dispose() => _client.Dispose();

    /// <summary>Space on the disk that downloads take which were stopped and not finished.</summary>
    /// <param name="files">What may have been downloaded. Browsers and other programs use the same ending for theirs.</param>
    public static long MeasureUnfinished(string folder, IEnumerable<RemoteFile> files) => FindUnfinished(folder, files).Sum(f => SizeOf(f.Partial));

    /// <summary>Deletes what is left of stopped downloads.</summary>
    /// <param name="files">See <see cref="MeasureUnfinished"/>.</param>
    /// <exception cref="IOException">One of them is in use.</exception>
    public static void DeleteUnfinished(string folder, IEnumerable<RemoteFile> files)
    {
        foreach (var (partial, notes) in Directory.Exists(folder) ? FindUnfinished(folder, files) : [])
        {
            File.Delete(partial);
            File.Delete(notes);
        }
    }

    /// <summary>Where a file is while it is downloaded, and the notes about how far it is.</summary>
    private static (string Partial, string Notes) UnfinishedPaths(string path) => (path + ".part", path + ".part.done");

    /// <summary>Several models may need the same file, which is there only once.</summary>
    private static IEnumerable<(string Partial, string Notes)> FindUnfinished(string folder, IEnumerable<RemoteFile> files) =>
        files.Select(f => f.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Select(name => UnfinishedPaths(Path.Combine(folder, name)));

    /// <returns>One byte per part, 1 for those that are complete.</returns>
    private static byte[] ReadNotes(string notes, string partial, RemoteFile model) =>
        File.Exists(notes) && SizeOf(partial) is > 0 and var size && size <= model.SizeBytes ? File.ReadAllBytes(notes) : [];

    private async Task FetchPartAsync(RemoteFile model, int part, Parts parts, SafeFileHandle file, CancellationToken ct)
    {
        var (position, end) = parts.RangeOf(part);
        for (var attempt = 1; position < end; attempt++)
        {
            var before = position;
            try
            {
                await FetchAsync().ConfigureAwait(false);
            }
            catch (ConnectionException e)
            {
                // A long download over a poor connection may break often, as long as it gets further each time.
                attempt = position > before ? 1 : attempt;
                if (attempt >= Attempts)
                {
                    const string advice = "Check the internet connection and try again; what is there is kept.";
                    throw new DownloadException($"{model.Name} could not be downloaded: {e.Message} {advice}", e) { Plain = $"A file could not be downloaded: {e.Message} {advice}" };
                }

                await Task.Delay(_patience / 15 * (position > before ? 0 : attempt), ct).ConfigureAwait(false);
            }
        }

        async Task FetchAsync()
        {
            using var stalled = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stalled.CancelAfter(_patience);
            DetailLog.Write("Download", $">> GET {model.Url}, bytes {position} to {end - 1}");
            using var request = new HttpRequestMessage(HttpMethod.Get, model.Url) { Headers = { Range = new RangeHeaderValue(position, end - 1) } };
            using var response = await OnlineAsync(() => _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stalled.Token), ct).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange is not { } range || range.From != position)
            {
                throw new ConnectionException(response.IsSuccessStatusCode ? "the server does not send files in parts." : $"the server answered {(int)response.StatusCode}.", null);
            }

            if (range.Length is { } length && length != model.SizeBytes)
            {
                throw new DownloadException($"{model.Name} has another size than expected, so it is not the file the app knows.")
                {
                    Plain = "A file has another size than expected, so it is not the one the app knows.",
                };
            }

            await using var source = await OnlineAsync(() => response.Content.ReadAsStreamAsync(stalled.Token), ct).ConfigureAwait(false);
            var buffer = new byte[1 << 18];
            var (started, first) = (Stopwatch.GetTimestamp(), position);
            while (position < end)
            {
                stalled.CancelAfter(_patience);
                var count = await OnlineAsync(() => source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, end - position)), stalled.Token).AsTask(), ct).ConfigureAwait(false);
                if (count == 0)
                {
                    throw new ConnectionException("the connection ended too early.", null);
                }

                await RandomAccess.WriteAsync(file, buffer.AsMemory(0, count), position, ct).ConfigureAwait(false);
                position += count;
                parts.Add(count);

                // Much slower than the others on average: a new connection is most likely better.
                if (Stopwatch.GetElapsedTime(started) is var time && time > _patience / 6 && (position - first) / time.TotalSeconds < parts.BytesPerSecond / Connections / 4)
                {
                    throw new ConnectionException("the connection was too slow.", null);
                }
            }
        }
    }

    /// <summary>Which parts of a file are still to come, and how far all of them together are.</summary>
    private sealed class Parts
    {
        private readonly RemoteFile _model;
        private readonly int _partBytes;
        private readonly IProgress<long>? _progress;
        private readonly Queue<int> _waiting;
        private readonly Lock _lock = new();
        private readonly long _started = Stopwatch.GetTimestamp();
        private readonly long _before;

        public Parts(RemoteFile model, int partBytes, byte[] done, IProgress<long>? progress)
        {
            (_model, _partBytes, _progress) = (model, partBytes, progress);
            var count = (int)((model.SizeBytes + partBytes - 1) / partBytes);
            bool IsDone(int part) => part < done.Length && done[part] == 1;
            _waiting = new Queue<int>(Enumerable.Range(0, count).Where(p => !IsDone(p)));
            DoneBytes = _before = Enumerable.Range(0, count).Where(IsDone).Select(RangeOf).Sum(r => r.End - r.Start);
        }

        public long DoneBytes { get; private set; }

        public double BytesPerSecond
        {
            get
            {
                lock (_lock)
                {
                    return (DoneBytes - _before) / Stopwatch.GetElapsedTime(_started).TotalSeconds;
                }
            }
        }

        public (long Start, long End) RangeOf(int part) => ((long)part * _partBytes, Math.Min(_model.SizeBytes, (part + 1L) * _partBytes));

        public int? Take()
        {
            lock (_lock)
            {
                return _waiting.TryDequeue(out var part) ? part : null;
            }
        }

        public void Add(int bytes)
        {
            lock (_lock)
            {
                DoneBytes += bytes;
                _progress?.Report(DoneBytes);
            }
        }
    }

    /// <summary>Tells trouble with the connection, which is worth another try, from trouble with the disk.</summary>
    private static async Task<T> OnlineAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new ConnectionException("the connection was lost.", e);
        }
    }

    private static async Task<bool> IsCompleteAsync(string path, RemoteFile model, CancellationToken ct)
    {
        if (SizeOf(path) != model.SizeBytes)
        {
            return false;
        }

        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false)).Equals(model.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <exception cref="IOException">Another file has the name of this one.</exception>
    public static void CheckName(RemoteFile model, string folder)
    {
        var path = Path.Combine(folder, model.FileName);
        if (File.Exists(path) && SizeOf(path) != model.SizeBytes)
        {
            throw NameTaken(model, folder);
        }
    }

    private static IOException NameTaken(RemoteFile model, string folder) =>
        new($"There already is another file called {model.FileName} in {folder}. Move or rename it first.");

    private static long SizeOf(string path) => new FileInfo(path) is { Exists: true } file ? file.Length : 0;

    private sealed class ConnectionException(string message, Exception? inner) : Exception(message, inner);
}
