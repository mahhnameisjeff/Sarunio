using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace Sarunio.Core.Tests;

/// <summary>Serves files from memory, in parts like the real servers do.</summary>
internal sealed class FileServer : HttpMessageHandler
{
    private readonly Dictionary<string, byte[]> _contents = [];

    public Uri Add(string name, byte[] content)
    {
        _contents["/" + name] = content;
        return new Uri("https://example.test/" + name);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var content = _contents[request.RequestUri!.AbsolutePath];
        var range = request.Headers.Range!.Ranges.Single();
        var (from, to) = ((int)range.From!, (int)Math.Min(range.To!.Value, content.Length - 1));
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(content[from..(to + 1)]) };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, content.Length);
        return Task.FromResult(response);
    }
}
