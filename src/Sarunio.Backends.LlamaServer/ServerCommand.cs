using System.Globalization;
using System.Text.RegularExpressions;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;
using Sarunio.Core.Recall;

namespace Sarunio.Backends.LlamaServer;

/// <summary>Chooses the llama-server build for a GPU and the arguments to start it with.</summary>
internal static partial class ServerCommand
{
    private const string ServerFile = "llama-server.exe";

    /// <summary>
    /// Finds the builds for the GPU under tools/llama-server: "cuda", "vulkan" or "cpu". Every build can also run
    /// on the processor, so any of them will do when there is no GPU.
    /// </summary>
    /// <param name="folders">The tools/llama-server folders. A better build counts more than an earlier folder.</param>
    /// <returns>Full paths of the server programs that are installed and suitable, the best first.</returns>
    public static IReadOnlyList<string> FindServers(IReadOnlyList<string> folders, GpuInfo? gpu)
    {
        string[] builds = gpu switch
        {
            null => ["cpu", "vulkan", "cuda"],
            { SupportsOfferedCuda: true } => ["cuda", "vulkan"],
            _ => ["vulkan"],
        };
        return [.. builds.SelectMany(b => folders.Select(f => Path.Combine(f, b, ServerFile))).Where(File.Exists)];
    }

    /// <summary>Every build that is installed, whether it suits this PC or not.</summary>
    public static IReadOnlyList<string> ListServers(IReadOnlyList<string> folders) =>
        [.. folders.Where(Directory.Exists).SelectMany(Directory.EnumerateDirectories).Select(f => Path.Combine(f, ServerFile)).Where(File.Exists)];

    /// <summary>The kind of build, for example "cuda".</summary>
    public static string BuildOf(string serverPath) => Path.GetFileName(Path.GetDirectoryName(serverPath)) ?? "";

    /// <param name="device">llama.cpp's name for the GPU, for example "Vulkan0", or null for the processor.</param>
    public static IReadOnlyList<string> BuildArguments(LlmOptions options, string? device, int port)
    {
        var cacheType = options.Settings.KvCacheType.ToString().ToLowerInvariant();
        var extra = EngineArguments.Read(options.Settings.EngineArguments).Arguments;
        return
        [
            "--model", options.ModelPath,
            "--ctx-size", Number(options.ContextSize),
            "--device", device ?? "none",
            "--gpu-layers", Number(device is null ? 0 : options.GpuLayers),

            // Both options name parts of the model, and only one can count, so whoever places parts by hand does all of it.
            // Without the second option the GPU fetches all these experts for each piece of a prompt, however short. With
            // Gemma 4 26B A4B, 17 of its 30 layers and an RX 6700 XT, answers then begin after 2.4 seconds instead of 1.1. For
            // whole layers in RAM it is the other way around.
            .. device is not null && options.ExpertLayersInRam > 0 && !extra.Any(a => a is "-ot" or "--override-tensor" or "--override_tensor")
                ? ["--n-cpu-moe", Number(options.ExpertLayersInRam), "--no-op-offload"] : Array.Empty<string>(),

            // The app has already decided what goes where, from the memory other programs leave free.
            "--fit", "off",
            "--flash-attn", options.Settings.FlashAttention ? "on" : "off",
            "--cache-type-k", cacheType,
            "--cache-type-v", cacheType,
            "--parallel", "1",

            // Enforced by the server, because some models think first whatever the request says.
            "--reasoning-budget", Number(options.ThinkingTokens),

            // Without a template the server writes as for ChatML, which many models do not know.
            .. options is { NeedsFormat: true, Format: { } format } && !HasOwnTemplate(options) ? ["--chat-template", format.Template] : Array.Empty<string>(),

            // In MiB. The server would take up to 8 GB for it, whatever is free.
            "--cache-ram", Number((int)(options.ConversationCopyBytes >> 20)),

            // Waiting threads keep their cores busy. With one, writing is as fast and the voice starts sooner.
            .. options.IsEntirelyOnGpu ? ["--threads", "1", "--threads-batch", "1"] : Array.Empty<string>(),

            // The last value of an option counts: the user's before the app's, except for what comes after this.
            .. extra,

            // Reachable from this PC only, without web pages, monitoring or downloads.
            "--host", "127.0.0.1",
            "--port", Number(port),
            "--no-ui",
            "--no-slots",
            "--offline",
            "--log-colors", "off",
        ];
    }

    /// <summary>The user said in the extra engine options how a conversation is written.</summary>
    public static bool HasOwnTemplate(LlmOptions options) =>
        EngineArguments.Read(options.Settings.EngineArguments).Arguments.Any(a => a.Replace('_', '-') is "--chat-template" or "--chat-template-file" or "--no-jinja");

    /// <summary>
    /// Arguments for an embedding model on the processor. A text has to fit into one batch, which llama.cpp needs to make
    /// one vector of it.
    /// </summary>
    public static IReadOnlyList<string> BuildEmbeddingArguments(EmbeddingOptions options, int port)
    {
        var context = Number(options.ContextSize);
        return
        [
            "--model", options.ModelPath,
            "--embeddings",

            // The average of all words, as most of those do that do not say it.
            .. options.NeedsPooling ? ["--pooling", "mean"] : Array.Empty<string>(),
            "--ctx-size", context,
            "--batch-size", context,
            "--ubatch-size", context,
            "--device", "none",
            "--gpu-layers", "0",
            "--fit", "off",
            "--parallel", "1",
            "--cache-ram", "0",
            "--host", "127.0.0.1",
            "--port", Number(port),
            "--no-ui",
            "--no-slots",
            "--offline",
            "--log-colors", "off",
        ];
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Finds a GPU in the output of --list-devices, which has lines like
    /// "  Vulkan0: AMD Radeon Graphics (12272 MiB, 11474 MiB free)". Of two cards with the same name, the one with more free memory,
    /// because that is the one the app has counted with.
    /// </summary>
    public static string? FindDevice(IEnumerable<string> output, string gpuName) => ListDevices(output)
        .Select(line => line.Split(": ", 2))
        .Where(parts => parts[1].StartsWith($"{gpuName} (", StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(parts => FreeMemory().Match(parts[1]) is { Success: true } free && long.TryParse(free.Groups[1].ValueSpan, out var size) ? size : 0)
        .Select(parts => parts[0])
        .FirstOrDefault();

    /// <summary>The lines of --list-devices that name a GPU.</summary>
    public static IEnumerable<string> ListDevices(IEnumerable<string> output) => output.Select(line => line.Trim()).Where(line => DeviceLine().IsMatch(line));

    [GeneratedRegex(@"^\S+: .+ \(\d+ MiB, \d+ MiB free\)$")]
    private static partial Regex DeviceLine();

    [GeneratedRegex(@"(\d+) MiB free\)$")]
    private static partial Regex FreeMemory();
}
