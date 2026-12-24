using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sarunio.Core;

namespace Sarunio.Backends.LlamaServer;

/// <summary>
/// Tells <see cref="DetailLog"/> what is sent to a server and what it answers, word for word and as it arrives. The key is in
/// a header, which is left out. Changes nothing, and does nothing while nobody listens.
/// </summary>
/// <param name="area">Which engine it is, for example "Chat engine".</param>
internal sealed class TracedHttp(string area, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private static int _count;

    private static string Since(long started) => string.Create(CultureInfo.InvariantCulture, $"{Stopwatch.GetElapsedTime(started).TotalSeconds:F2} s");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        // While a model loads, the app asks ten times a second whether it is ready.
        var path = request.RequestUri?.AbsolutePath;
        if (!DetailLog.IsOn || path == "/health")
        {
            return await base.SendAsync(request, ct).ConfigureAwait(false);
        }

        var name = $"#{Interlocked.Increment(ref _count)}";
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        DetailLog.Write(area, $"{name} >> {request.Method} {path}", body);
        var started = Stopwatch.GetTimestamp();
        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            DetailLog.Write(area, $"{name} << nothing after {Since(started)}: {e.Message}");
            throw;
        }

        var type = response.Content.Headers.ContentType?.MediaType;
        DetailLog.Write(area, $"{name} << {(int)response.StatusCode} {response.StatusCode} after {Since(started)}, {type ?? "no content"}");
        var content = new StreamContent(new Tap(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), area, name, started, type == "text/event-stream"));
        foreach (var (header, values) in response.Content.Headers)
        {
            content.Headers.TryAddWithoutValidation(header, values);
        }

        response.Content = content;
        return response;
    }

    /// <summary>Passes an answer on, and tells about it: each event at once, anything else when it is complete.</summary>
    private sealed class Tap(Stream inner, string area, string name, long started, bool isEvents) : Stream
    {
        private readonly MemoryStream _seen = new();
        private int _events;
        private bool _isDone;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Note(buffer.AsSpan(offset, count), inner.Read(buffer, offset, count));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            return Note(buffer.Span, count);
        }

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // The app has heard enough: the user interrupted, or something failed.
                End("stopped by the app");
                inner.Dispose();
            }

            base.Dispose(disposing);
        }

        private int Note(ReadOnlySpan<byte> buffer, int count)
        {
            if (count == 0)
            {
                End("complete");
                return count;
            }

            foreach (var part in buffer[..count])
            {
                if (part != '\n' || !isEvents)
                {
                    _seen.WriteByte(part);
                    continue;
                }

                var line = TakeSeen().Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                _events++;
                DetailLog.Write(area, $"{name} << {line}");
                if (line == "data: [DONE]")
                {
                    End("complete");
                }
            }

            return count;
        }

        private void End(string how)
        {
            if (!_isDone)
            {
                _isDone = true;
                DetailLog.Write(area, $"{name} << {how} after {Since(started)}{(isEvents ? $", {_events} events" : "")}", TakeSeen());
            }
        }

        private string TakeSeen()
        {
            var text = Encoding.UTF8.GetString(_seen.GetBuffer(), 0, (int)_seen.Length);
            _seen.SetLength(0);
            return text;
        }
    }
}
