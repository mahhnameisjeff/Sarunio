using Sarunio.Core;
using Sarunio.Core.Llm;
using Sarunio.Core.Models;

namespace Sarunio.Backends.LlamaServer;

/// <summary>Chat models (GGUF) through the llama-server process bundled with the app.</summary>
public sealed class LlamaServerBackend : ILlmBackendFactory
{
    /// <summary>Builds of the server that did not start on this PC although another one did. Tried last until the app is started again.</summary>
    private readonly HashSet<string> _failed = [];

    public ModelRole Role => ModelRole.Chat;

    public string Id => "llama-server";

    public string DisplayName => "llama.cpp server";

    public IReadOnlyList<ModelSourceKind> SourceKinds { get; } = [ModelSourceKind.File];

    public string FileTypes => "GGUF chat models (.gguf)";

    public bool UsesGpu => true;

    public string? FindProblem(ModelFileInfo file, ModelSettings settings) => EngineArguments.Read(settings.EngineArguments).Problem;

    public bool CanLoad(ModelFileInfo file) => file is { Format: ModelFileFormat.Gguf, Chat: not null };

    /// <summary>A driver that hangs must not keep the report from being made.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    public async Task<IReadOnlyList<string>> ListCardsAsync(CancellationToken ct)
    {
        var lines = new List<string>();
        foreach (var server in ServerCommand.ListServers(AppFolders.ListTools("llama-server")))
        {
            var build = ServerCommand.BuildOf(server);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Patience);
            try
            {
                var (output, exitCode) = await ServerProcess.AskForDevicesAsync(server, limit.Token).ConfigureAwait(false);
                var devices = ServerCommand.ListDevices(output).ToList();
                lines.AddRange(devices.Select(d => $"{build}: {d}"));
                if (devices.Count == 0)
                {
                    lines.Add(exitCode == 0 ? $"{build}: no graphics card" : $"{build}: ended with code 0x{exitCode:X8}");
                }
            }
            catch (EngineException e)
            {
                lines.Add($"{build}: {e.Message}");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                lines.Add($"{build}: no answer within {Patience.TotalSeconds:F0} seconds");
            }
        }

        return lines;
    }

    public ILlmEngine CreateEngine() => new LlamaServerEngine(AppFolders.ListTools("llama-server"), _failed);
}
