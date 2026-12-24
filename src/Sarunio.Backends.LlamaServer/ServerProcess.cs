using Sarunio.Core;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Sarunio.Core.Llm;

namespace Sarunio.Backends.LlamaServer;

/// <summary>One hidden llama-server process and the last lines of its log.</summary>
internal sealed class ServerProcess : IAsyncDisposable
{
    private static readonly TimeSpan MaxCleanupTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CleanupCheckInterval = TimeSpan.FromMilliseconds(20);

    private readonly Process _process;
    private readonly string _name;
    private readonly ServerLog _log;

    private ServerProcess(Process process, int port, string apiKey, string area)
    {
        (_process, _log) = (process, new ServerLog(area));
        _name = Path.GetFileNameWithoutExtension(process.StartInfo.FileName);
        ApiKey = apiKey;
        Address = new Uri($"http://127.0.0.1:{port}/");
    }

    public Uri Address { get; }

    /// <summary>Random for every start, so other programs and web pages on this PC cannot use the server.</summary>
    public string ApiKey { get; }

    public bool HasExited => _process.HasExited;

    public static ServerProcess Start(string serverPath, LlmOptions options, string? device) =>
        Start(serverPath, port => ServerCommand.BuildArguments(options, device, port));

    /// <param name="arguments">Builds the arguments for a free port.</param>
    /// <param name="area">What it is called in <see cref="DetailLog"/>.</param>
    public static ServerProcess Start(string serverPath, Func<int, IReadOnlyList<string>> arguments, string area = "Chat engine")
    {
        var port = FindFreePort();
        var apiKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var process = new Process { StartInfo = CreateStartInfo(serverPath, arguments(port)) };

        // Not on the command line, where every program could read it.
        process.StartInfo.Environment["LLAMA_API_KEY"] = apiKey;
        if (DetailLog.IsOn)
        {
            // Everything it can tell, unless whoever started the app chose a level: 3 is the usual one, 5 the highest.
            process.StartInfo.Environment.TryAdd("LLAMA_ARG_LOG_VERBOSITY", "5");
        }

        var server = new ServerProcess(process, port, apiKey, area);
        DetailLog.Write(area, "Starting", $"{serverPath} {string.Join(' ', process.StartInfo.ArgumentList)}");
        process.OutputDataReceived += (_, e) => server._log.Add(e.Data);
        process.ErrorDataReceived += (_, e) => server._log.Add(e.Data);
        StartInJob(process);
        GiveWayToVoice(process);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return server;
    }

    public static async Task<string?> FindDeviceAsync(string serverPath, string gpuName, CancellationToken ct) =>
        ServerCommand.FindDevice((await AskForDevicesAsync(serverPath, ct).ConfigureAwait(false)).Output, gpuName);

    /// <summary>What the server says when it is asked which GPUs it can use.</summary>
    public static async Task<(IReadOnlyList<string> Output, int ExitCode)> AskForDevicesAsync(string serverPath, CancellationToken ct)
    {
        using var process = new Process { StartInfo = CreateStartInfo(serverPath, ["--list-devices"]) };
        StartInJob(process);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var errors = process.StandardError.ReadToEndAsync(ct);
            var text = await output.ConfigureAwait(false) + "\n" + await errors.ConfigureAwait(false);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            DetailLog.Write("Chat engine", "Graphics cards it sees", $"{serverPath}\n{text.Trim()}");
            return (text.Split('\n'), process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    /// <summary>Waits until the process has ended and its whole log has arrived.</summary>
    public Task WaitForExitAsync(CancellationToken ct) => _process.WaitForExitAsync(ct);

    /// <inheritdoc cref="ServerLog"/>
    public IReadOnlyList<string> ReadLog() => _log.Read();

    public async ValueTask DisposeAsync()
    {
        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            // It has already ended.
        }

        var id = _process.Id;
        await _process.WaitForExitAsync().ConfigureAwait(false);
        _process.Dispose();

        // Windows calls a process exited before the driver has taken back its GPU memory. Until then it stays in
        // the process list, and the next model would be measured against memory that only looks occupied.
        var waiting = Stopwatch.StartNew();
        while (waiting.Elapsed < MaxCleanupTime && IsListed(id, _name))
        {
            await Task.Delay(CleanupCheckInterval).ConfigureAwait(false);
        }
    }

    private static bool IsListed(int id, string name)
    {
        var processes = Process.GetProcessesByName(name);
        try
        {
            return processes.Any(p => p.Id == id);
        }
        finally
        {
            Array.ForEach(processes, p => p.Dispose());
        }
    }

    private static ProcessStartInfo CreateStartInfo(string serverPath, IEnumerable<string> arguments) => new(serverPath, arguments)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
        WorkingDirectory = Path.GetDirectoryName(serverPath)!,
    };

    private static void StartInJob(Process process)
    {
        try
        {
            process.Start();
        }
        catch (Win32Exception e)
        {
            throw new EngineException($"The chat engine could not be started: {e.Message}", e);
        }

        try
        {
            ChildProcessJob.Add(process);
        }
        catch (Win32Exception) when (process.HasExited)
        {
            // It failed at once. The log says why.
        }
    }

    /// <summary>
    /// The voice is synthesized on the processor while the model writes or summarises. A gap in speech is heard at once,
    /// a slower summary is not, so the voice gets the processor first.
    /// </summary>
    private static void GiveWayToVoice(Process process)
    {
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            // It failed at once. The log says why.
        }
    }

    private static int FindFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
