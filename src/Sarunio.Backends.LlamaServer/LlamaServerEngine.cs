using Sarunio.Core;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;

namespace Sarunio.Backends.LlamaServer;

/// <summary>Runs a chat model in a llama-server process and talks to it over the PC's own loopback address.</summary>
/// <param name="serverFolders">The folders with one subfolder per build; see <see cref="ServerCommand.FindServers"/>.</param>
/// <param name="failed">See <see cref="StartFirstThatWorksAsync"/>; shared by all engines, of which only one loads at a time.</param>
internal sealed class LlamaServerEngine(IReadOnlyList<string> serverFolders, ISet<string> failed) : ILlmEngine
{
    private static readonly TimeSpan HealthCheckInterval = TimeSpan.FromMilliseconds(100);

    private ServerProcess? _server;
    private HttpClient? _client;
    private int _thinkingTokens;
    private DryReach _dry = new(null, false);

    /// <summary>For the report about this PC, for example "The chat engine (cuda)". Empty until it has started.</summary>
    private string _started = "";

    /// <summary>What the server said before it gave up; empty when it did not get that far.</summary>
    private IReadOnlyList<string> _failedLog = [];

    /// <summary>The port may be taken between finding it and using it.</summary>
    private const int StartAttempts = 3;

    /// <summary>A server that is loading answers "not yet" at once. Silence means that something else listens there.</summary>
    private static readonly TimeSpan HealthCheckTimeout = TimeSpan.FromSeconds(5);

    public bool IsAlive => _server is { HasExited: false };

    public async Task LoadAsync(LlmOptions options, CancellationToken ct)
    {
        if (_server is not null)
        {
            throw new InvalidOperationException("This engine already holds a model.");
        }

        if (EngineArguments.Read(options.Settings.EngineArguments).Problem is { } problem)
        {
            throw new EngineException(problem);
        }

        var servers = ServerCommand.FindServers(serverFolders, options.Gpu);
        if (servers.Count == 0)
        {
            throw new EngineException($"The chat engine is not installed. {serverFolders[0]} needs a llama-server build for your hardware.");
        }

        _thinkingTokens = options.ThinkingTokens;
        _dry = DryReach.For(options);
        await StartFirstThatWorksAsync(servers, failed, async server =>
        {
            _failedLog = [];
            try
            {
                await StartAsync(server, options, ct).ConfigureAwait(false);
            }
            catch (EngineException e)
            {
                RunNotes.AddFailedStart(NameOf(server), _failedLog.Count > 0 ? _failedLog : [e.Message]);
                throw;
            }
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// A build made for one kind of card may not start on this PC, for example because of its driver. Then the next one gets
    /// its turn, and that failed build comes last from now on. Too little memory is no such reason: the app loads less then.
    /// </summary>
    /// <exception cref="EngineException">None of them starts; from the last one, which is the usual engine.</exception>
    internal static async Task StartFirstThatWorksAsync(IReadOnlyList<string> servers, ISet<string> failed, Func<string, Task> start)
    {
        servers = [.. servers.OrderBy(failed.Contains)];
        for (var i = 0; ; i++)
        {
            try
            {
                await start(servers[i]).ConfigureAwait(false);

                // The model is fine, so the others were at fault.
                failed.UnionWith(servers.Take(i));
                return;
            }
            catch (EngineException e) when (!e.IsOutOfMemory && i + 1 < servers.Count)
            {
                DebugLog.Write("Chat engine", $"{servers[i]} did not start, so {servers[i + 1]} is tried", e.Message);
            }
        }
    }

    private static string NameOf(string serverPath) => $"The chat engine ({ServerCommand.BuildOf(serverPath)})";

    private async Task StartAsync(string serverPath, LlmOptions options, CancellationToken ct)
    {
        string? device = null;
        if (options is { Gpu: { } gpu, GpuLayers: > 0 })
        {
            device = await ServerProcess.FindDeviceAsync(serverPath, gpu.Name, ct).ConfigureAwait(false)
                ?? throw new EngineException($"The chat engine cannot use {gpu.Name}. Update the graphics driver, or set GPU layers to 0.")
                {
                    Plain = $"The graphics card {gpu.Name} cannot be used. Update its driver, then start Sarunio again.",
                };
        }

        for (var attempt = 1; ; attempt++)
        {
            _server = await Task.Run(() => ServerProcess.Start(serverPath, options, device), ct).ConfigureAwait(false);
            _client = CreateClient(_server.Address, _server.ApiKey, new SocketsHttpHandler { UseProxy = false });
            try
            {
                await WaitUntilReadyAsync(_server, _client, ct).ConfigureAwait(false);
                DebugLog.Write("Chat engine", "Started", string.Join('\n', _server.ReadLog()), isKnown: true);
                _started = NameOf(serverPath);
                return;
            }
            catch (EngineException e)
            {
                var log = _server.ReadLog();
                DebugLog.Write("Chat engine", e.Message, string.Join('\n', log), isKnown: true);
                _failedLog = log;
                await DisposeAsync().ConfigureAwait(false);
                if (options is { NeedsFormat: false, Format: { } format } && IsTemplateBroken(log) && !ServerCommand.HasOwnTemplate(options))
                {
                    DebugLog.Write("Chat engine", $"The chat template in the model file cannot be read, so the {format.Name} format is used");
                    options = options with { NeedsFormat = true };
                    continue;
                }

                if (attempt == StartAttempts || !IsPortTaken(log))
                {
                    throw;
                }
            }
        }
    }

    public IAsyncEnumerable<string> StreamReplyAsync(IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, CancellationToken ct) =>
        StreamReplyAsync(Client, messages, sampler, _thinkingTokens, _dry, ct);

    public Task<string> WriteJsonAsync(IReadOnlyList<ChatMessage> messages, string schema, SamplerSettings sampler, CancellationToken ct) =>
        WriteJsonAsync(Client, messages, schema, sampler, ct);

    internal static async Task<string> WriteJsonAsync(
        HttpClient client, IReadOnlyList<ChatMessage> messages, string schema, SamplerSettings sampler, CancellationToken ct)
    {
        using var format = JsonDocument.Parse(schema);
        var body = new
        {
            messages = messages.Select(Write),
            max_tokens = sampler.MaxReplyTokens,
            temperature = sampler.Temperature,
            repeat_penalty = sampler.RepeatPenalty,
            dry_multiplier = sampler.Dry,
            min_p = sampler.MinP,
            top_p = sampler.TopP,
            top_k = sampler.TopK,
            reasoning_effort = "none",
            chat_template_kwargs = NoThinking,

            // Thoughts would take the place of the answer. This counts before what the server was started with.
            reasoning_budget_tokens = 0,
            response_format = new { type = "json_schema", json_schema = new { name = "answer", strict = true, schema = format.RootElement } },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions") { Content = JsonContent.Create(body, options: RequestOptions) };
        using var response = await SendAsync(client, request, ct).ConfigureAwait(false);
        try
        {
            var answer = await response.Content.ReadFromJsonAsync<JsonElement>(ct).ConfigureAwait(false);
            return TurnMarkers.Remove(answer.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "");
        }
        catch (Exception e) when (IsBrokenAnswer(e))
        {
            throw Stopped(e);
        }
    }

    public async Task<int> CountTokensAsync(string text, CancellationToken ct)
    {
        try
        {
            using var response = await Client.PostAsJsonAsync("tokenize", new { content = text }, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct).ConfigureAwait(false);
            return result.GetProperty("tokens").GetArrayLength();
        }
        catch (Exception e) when (IsBrokenAnswer(e))
        {
            throw Stopped(e);
        }
    }

    /// <summary>
    /// Another program may have taken the port in the moment before the server did. It must not get to hear what the
    /// user says, so first it has to list its models, which the server does only for whoever has the key.
    /// </summary>
    internal static async Task<bool> IsOursAsync(HttpClient client, CancellationToken ct)
    {
        try
        {
            var answer = await client.GetFromJsonAsync<JsonElement>("v1/models", ct).ConfigureAwait(false);
            return answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("data", out var models) && models.ValueKind == JsonValueKind.Array;
        }
        catch (Exception e) when (IsBrokenAnswer(e))
        {
            return false;
        }
    }

    internal static bool IsPortTaken(IReadOnlyList<string> log) =>
        log.Any(l => l.Contains("couldn't bind", StringComparison.OrdinalIgnoreCase) || l.Contains("failed to bind", StringComparison.OrdinalIgnoreCase)
            || l.Contains("address already in use", StringComparison.OrdinalIgnoreCase));

    /// <summary>The engine loads no model with a chat template that has a mistake in it, or that needs what the engine does not have.</summary>
    internal static bool IsTemplateBroken(IReadOnlyList<string> log) =>
        log.Any(l => l.Contains("chat template parsing error", StringComparison.OrdinalIgnoreCase) || l.Contains("failed to initialize chat template", StringComparison.OrdinalIgnoreCase));

    /// <summary>The connection broke, or what came is not what this server sends.</summary>
    internal static bool IsBrokenAnswer(Exception e) =>
        e is HttpRequestException or IOException or JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException;

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _client = null;
        if (_server is { } server)
        {
            _server = null;
            if (_started.Length > 0 && server.HasExited)
            {
                RunNotes.AddBreakdown(_started, server.ReadLog());
            }

            _started = "";
            await server.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal static HttpClient CreateClient(Uri address, string apiKey, HttpMessageHandler handler, string area = "Chat engine") => new(new TracedHttp(area, handler))
    {
        BaseAddress = address,
        DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer", apiKey) },

        // A long answer on a slow PC may take minutes; callers cancel when they no longer want it.
        Timeout = Timeout.InfiniteTimeSpan,
    };

    internal static IAsyncEnumerable<string> StreamReplyAsync(
        HttpClient client, IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, int thinkingTokens, DryReach dry, CancellationToken ct) =>
        TurnMarkers.LeaveOutAsync(ReadReplyAsync(client, messages, sampler, thinkingTokens, dry, ct), ct);

    private static async IAsyncEnumerable<string> ReadReplyAsync(
        HttpClient client, IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, int thinkingTokens, DryReach dry,
        [EnumeratorCancellation] CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions") { Content = JsonContent.Create(CreateRequest(messages, sampler, thinkingTokens, dry), options: RequestOptions) };
        using var response = await SendAsync(client, request, ct).ConfigureAwait(false);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false));
        while (await ReadLineAsync(reader, ct).ConfigureAwait(false) is { } line)
        {
            // Server-sent events: "data: {json}" lines, separated by blank lines, until "data: [DONE]".
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            var data = line.AsMemory(5).Trim();
            if (data.Span is "[DONE]")
            {
                yield break;
            }

            string? piece;
            try
            {
                piece = ReadPiece(data);
            }
            catch (Exception e) when (IsBrokenAnswer(e))
            {
                throw Stopped(e);
            }

            if (piece is { Length: > 0 })
            {
                yield return piece;
            }
        }

        // Without the final line the connection broke, so the reply is not complete.
        throw Stopped(null);
    }

    /// <summary>Explains a failed start from the server's log.</summary>
    internal static EngineException ExplainFailure(IReadOnlyList<string> log)
    {
        bool Mentions(params string[] phrases) => log.Any(l => phrases.Any(p => l.Contains(p, StringComparison.OrdinalIgnoreCase)));

        if (Mentions("unknown model architecture"))
        {
            return new EngineException("This model is newer than the chat engine in this version of the app and cannot be loaded.");
        }

        if (Mentions("OutOfDeviceMemory", "OutOfHostMemory", "out of memory", "failed to allocate", "unable to allocate"))
        {
            return new EngineException("There is not enough memory to load this model. Lower its context size or GPU layers, or close other programs.")
            {
                IsOutOfMemory = true,
                Plain = PlainWords.NoMemoryFor(ModelRole.Chat),
            };
        }

        var reason = log.LastOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)) ?? log.LastOrDefault(l => l.Length > 0);
        return new EngineException(reason is null
            ? "The chat engine stopped while loading the model."
            : $"The chat engine stopped while loading the model: {reason.Trim()}")
        {
            Plain = "The conversation could not be started. Try again, or start the PC again when that does not help.",
        };
    }

    private HttpClient Client => _server is null || _client is null ? throw new InvalidOperationException("No model is loaded.") : _client;

    internal static async Task WaitUntilReadyAsync(ServerProcess server, HttpClient client, CancellationToken ct)
    {
        // No time limit: a large model on a slow disk can take minutes. A server that fails ends by itself.
        while (true)
        {
            if (server.HasExited)
            {
                await server.WaitForExitAsync(ct).ConfigureAwait(false);
                throw ExplainFailure(server.ReadLog());
            }

            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(HealthCheckTimeout);
                using var response = await client.GetAsync("health", limit.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode && await IsOursAsync(client, limit.Token).ConfigureAwait(false))
                {
                    return;
                }
            }
            catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                // Not listening yet.
            }

            await Task.Delay(HealthCheckInterval, ct).ConfigureAwait(false);
        }
    }

    /// <summary>What is not sent stays as the engine has it, from its command line or the model file.</summary>
    private static readonly JsonSerializerOptions RequestOptions = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>
    /// How far DRY looks back. By itself the engine takes the last 64 tokens, less than one reply, so what a character
    /// had said before could come again and again.
    /// </summary>
    /// <param name="Tokens">Null leaves it to the engine, which refuses the -1 that other programs use for everything.</param>
    /// <param name="StopsAtNames">Also start over at <see cref="SamplerSettings.Names"/>.</param>
    internal sealed record DryReach(int? Tokens, bool StopsAtNames)
    {
        public static DryReach For(LlmOptions options) => new(
            EngineArguments.Sets(options.Settings.EngineArguments, "--dry-penalty-last-n") ? null : options.ContextSize,
            !EngineArguments.Sets(options.Settings.EngineArguments, "--dry-sequence-breaker"));
    }

    /// <summary>Where the engine starts over by itself. Names of its own replace these, so they have to be sent along.</summary>
    private static readonly string[] DryBreakers = ["\n", ":", "\"", "*"];

    /// <summary>
    /// How some templates want to be told, besides what the server makes of "reasoning_effort". Others never look at it.
    /// Tried with the 86 templates that llama.cpp b13368 tests with: three more models stop thinking, and none of the others
    /// reads anything different.
    /// </summary>
    private static readonly object NoThinking = new { thinking = false, thinking_mode = "disabled", thinking_budget = 0 };

    /// <summary>
    /// Marks in a text would count as the real ones. They come with character cards from elsewhere, and with answers that were
    /// saved before they were left out.
    /// </summary>
    private static object Write(ChatMessage message) => new
    {
        role = message.Role.ToString().ToLowerInvariant(),
        content = message.Role == ChatRole.Assistant ? TurnMarkers.Clean(message.Text) : TurnMarkers.Remove(message.Text),
    };

    private static object CreateRequest(IReadOnlyList<ChatMessage> messages, SamplerSettings sampler, int thinkingTokens, DryReach dry) => new
    {
        messages = messages.Select(Write),
        stream = true,
        max_tokens = sampler.MaxReplyTokens + thinkingTokens,
        temperature = sampler.Temperature,
        repeat_penalty = sampler.RepeatPenalty,
        dry_multiplier = sampler.Dry,
        dry_penalty_last_n = sampler.Dry > 0 ? dry.Tokens : null,
        dry_sequence_breakers = sampler.Dry > 0 && dry.StopsAtNames && sampler.Names.Count > 0 ? DryBreakers.Concat(sampler.Names) : null,
        min_p = sampler.MinP,
        top_p = sampler.TopP,
        top_k = sampler.TopK,

        reasoning_effort = thinkingTokens > 0 ? "low" : "none",
        chat_template_kwargs = thinkingTokens > 0 ? null : NoThinking,
    };

    internal static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw Stopped(e);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw Refused(body, response.StatusCode);
        }
    }

    private static async Task<string?> ReadLineAsync(StreamReader reader, CancellationToken ct)
    {
        try
        {
            return await reader.ReadLineAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or HttpRequestException)
        {
            throw Stopped(e);
        }
    }

    /// <summary>Takes the new text out of one event. Thoughts arrive in a separate field and are left out.</summary>
    private static string? ReadPiece(ReadOnlyMemory<char> json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.TryGetProperty("error", out _))
        {
            throw Refused(root.GetRawText(), HttpStatusCode.InternalServerError);
        }

        return root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0
            && choices[0].TryGetProperty("delta", out var delta)
            && delta.TryGetProperty("content", out var content)
            ? content.GetString()
            : null;
    }

    private static EngineException Refused(string body, HttpStatusCode status)
    {
        string? type = null, message = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            var error = document.RootElement.GetProperty("error");
            type = error.TryGetProperty("type", out var t) ? t.GetString() : null;
            message = error.TryGetProperty("message", out var m) ? m.GetString() : null;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // Not the usual error format; the status has to do.
        }

        return type == "exceed_context_size_error"
            ? new EngineException("The conversation has become longer than the model's context. Start a new one, or raise the model's context size.")
            {
                Plain = "The conversation has become too long to go on. Press Start over to begin a new one.",
            }
            : new EngineException($"The chat engine could not answer: {message ?? status.ToString()}") { Plain = "There was no answer this time. Try again." };
    }

    internal static EngineException Stopped(Exception? inner) => new("The chat engine stopped unexpectedly. Load the model again.", inner);
}
