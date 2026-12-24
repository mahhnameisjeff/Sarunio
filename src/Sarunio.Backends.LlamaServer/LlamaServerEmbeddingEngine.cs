using System.Net.Http.Json;
using System.Text.Json;
using Sarunio.Core;
using Sarunio.Core.Recall;

namespace Sarunio.Backends.LlamaServer;

/// <summary>Runs an embedding model in its own llama-server process, on the processor, reachable from this PC only.</summary>
/// <param name="serverFolders">The folders with one subfolder per build; see <see cref="ServerCommand.FindServers"/>.</param>
internal sealed class LlamaServerEmbeddingEngine(IReadOnlyList<string> serverFolders) : IEmbeddingEngine
{
    private const string Area = "Embedding engine";

    /// <summary>The port may be taken between finding it and using it.</summary>
    private const int StartAttempts = 3;

    private int _contextSize;
    private ServerProcess? _server;
    private HttpClient? _client;

    public bool IsAlive => _server is { HasExited: false };

    public async Task LoadAsync(EmbeddingOptions options, CancellationToken ct)
    {
        if (_server is not null)
        {
            throw new InvalidOperationException("This engine already holds a model.");
        }

        _contextSize = options.ContextSize;

        // Every build can run on the processor; without a GPU the plain one is preferred.
        var serverPath = ServerCommand.FindServers(serverFolders, null).FirstOrDefault()
            ?? throw new EngineException($"The chat engine is not installed. {serverFolders[0]} needs a llama-server build for your hardware.");
        for (var attempt = 1; ; attempt++)
        {
            _server = await Task.Run(() => ServerProcess.Start(serverPath, port => ServerCommand.BuildEmbeddingArguments(options, port), Area), ct).ConfigureAwait(false);
            _client = LlamaServerEngine.CreateClient(_server.Address, _server.ApiKey, new SocketsHttpHandler { UseProxy = false }, Area);
            try
            {
                await LlamaServerEngine.WaitUntilReadyAsync(_server, _client, ct).ConfigureAwait(false);
                DebugLog.Write(Area, "Started", string.Join('\n', _server.ReadLog()), isKnown: true);
                return;
            }
            catch (EngineException e) when (Record(e, _server))
            {
                throw;
            }
            catch (EngineException) when (attempt < StartAttempts && LlamaServerEngine.IsPortTaken(_server.ReadLog()))
            {
                await DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                await DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
    }

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        if (texts.Count == 0)
        {
            return [];
        }

        var client = _server is null || _client is null ? throw new InvalidOperationException("No model is loaded.") : _client;
        var input = new string[texts.Count];
        for (var i = 0; i < input.Length; i++)
        {
            input[i] = await ShortenAsync(client, texts[i], _contextSize, ct).ConfigureAwait(false);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/embeddings") { Content = JsonContent.Create(new { input, encoding_format = "float" }) };
        using var response = await LlamaServerEngine.SendAsync(client, request, ct).ConfigureAwait(false);
        try
        {
            return ReadVectors(await response.Content.ReadFromJsonAsync<JsonElement>(ct).ConfigureAwait(false), texts.Count);
        }
        catch (Exception e) when (LlamaServerEngine.IsBrokenAnswer(e))
        {
            throw LlamaServerEngine.Stopped(e);
        }
    }

    /// <summary>Leaves out the end of a text the model cannot read at once. The server would refuse it.</summary>
    internal static async Task<string> ShortenAsync(HttpClient client, string text, int contextSize, CancellationToken ct)
    {
        // A token is at least one byte, so most texts need no counting. Room is left for the marks around a text.
        const int marks = 8;
        while (System.Text.Encoding.UTF8.GetByteCount(text) > contextSize - marks)
        {
            using var response = await client.PostAsJsonAsync("tokenize", new { content = text }, ct).ConfigureAwait(false);
            var answer = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<JsonElement>(ct).ConfigureAwait(false) : default;
            var count = answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("tokens", out var tokens) ? tokens.GetArrayLength() : throw LlamaServerEngine.Stopped(null);
            if (count <= contextSize - marks)
            {
                break;
            }

            // Always shorter than before, and never in the middle of a character that takes two places.
            var length = Math.Min(text.Length - 1, (int)((long)text.Length * (contextSize - marks) / count));
            text = text[..(length > 0 && char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
        }

        return text;
    }

    /// <summary>Takes the vectors out of an answer in the OpenAI format, in the order of the texts.</summary>
    internal static float[][] ReadVectors(JsonElement answer, int count)
    {
        var vectors = new float[count][];
        foreach (var item in answer.GetProperty("data").EnumerateArray())
        {
            var index = item.TryGetProperty("index", out var i) ? i.GetInt32() : Array.IndexOf(vectors, null);
            vectors[index] = [.. item.GetProperty("embedding").EnumerateArray().Select(v => v.GetSingle())];
        }

        return vectors.Any(v => v is null) ? throw new InvalidOperationException("Some vectors are missing from the answer.") : vectors;
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _client = null;
        if (_server is { } server)
        {
            _server = null;
            await server.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <returns>Always false, so the exception goes on.</returns>
    private static bool Record(EngineException problem, ServerProcess server)
    {
        DebugLog.Write(Area, problem.Message, string.Join('\n', server.ReadLog()), isKnown: true);
        return false;
    }
}
