using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Sarunio.Core;
using Sarunio.Core.Models;
using Sarunio.Drawing;

namespace Sarunio.Backends.StableDiffusion;

/// <summary>The program said that it could not do something.</summary>
internal sealed class DrawingFailedException(string message, bool isOutOfMemory, Exception? inner = null) : Exception(message, inner)
{
    public bool IsOutOfMemory => isOutOfMemory;
}

/// <summary>
/// The program sarunio-drawing, with one image model. The engine in it ends its whole process on some problems, so it does not
/// run inside the app. Ending the program also stops a picture at once, and gives back all memory of the graphics card.
/// Not for use in parallel.
/// </summary>
internal sealed class DrawingProcess : IDisposable
{
    public const string FileName = "sarunio-drawing.exe";

    private readonly Process _process;
    private readonly BinaryWriter _requests;
    private readonly BinaryReader _answers;
    private readonly Task<string> _errors;

    /// <param name="folder">The folder with the program.</param>
    /// <param name="library">The folder with the library, which looks for its other parts where the program was started.</param>
    /// <param name="variables">For the program alone, in addition to those of the app.</param>
    /// <exception cref="Win32Exception">The program is missing, or Windows refused.</exception>
    public DrawingProcess(string folder, string library, IReadOnlyDictionary<string, string>? variables = null)
    {
        _process = new Process
        {
            StartInfo = new ProcessStartInfo(Path.Combine(folder, FileName), [Protocol.Start])
            {
                WorkingDirectory = library,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8,
            },
        };
        foreach (var (name, value) in variables ?? new Dictionary<string, string>())
        {
            _process.StartInfo.Environment[name] = value;
        }

        try
        {
            _process.Start();
            try
            {
                ChildProcessJob.Add(_process);
            }
            catch (Win32Exception) when (_process.HasExited)
            {
                // It failed at once. The first answer that does not come says so.
            }
        }
        catch
        {
            Stop();
            _process.Dispose();
            throw;
        }

        _requests = new BinaryWriter(new BufferedStream(_process.StandardInput.BaseStream), Encoding.UTF8);
        _answers = new BinaryReader(new BufferedStream(_process.StandardOutput.BaseStream), Encoding.UTF8);
        _errors = _process.StandardError.ReadToEndAsync();
    }

    /// <summary>Of the process; for tests.</summary>
    internal int Id => _process.Id;

    /// <summary>False once it has stopped, by itself or because it was cancelled. Then it takes a new one.</summary>
    public bool IsAlive => !_process.HasExited;

    /// <param name="rocm">The card and the toolkit for an engine that needs them; null for the usual one.</param>
    /// <exception cref="DrawingFailedException">The model could not be loaded.</exception>
    public Task LoadAsync(string library, RocmCard? rocm, IReadOnlyDictionary<string, object> options, CancellationToken ct) => AskAsync(writer =>
    {
        writer.Write((byte)MessageKind.Load);
        writer.Write(library);
        writer.Write(rocm?.Folder ?? "");
        writer.Write(rocm?.Name ?? "");
        writer.WriteOptions(options);
    }, null, ct);

    /// <exception cref="DrawingFailedException">The picture could not be drawn.</exception>
    public async Task<Picture> DrawAsync(IReadOnlyDictionary<string, object> options, IProgress<double>? progress, CancellationToken ct) =>
        await AskAsync(writer =>
        {
            writer.Write((byte)MessageKind.Draw);
            writer.WriteOptions(options);
        }, progress, ct).ConfigureAwait(false) ?? throw new DrawingFailedException("It answered without a picture.", isOutOfMemory: false);

    public void Dispose()
    {
        Stop();
        _process.Dispose();
    }

    /// <summary>Cancelling ends the program: the engine cannot be relied on to stop soon.</summary>
    private async Task<Picture?> AskAsync(Action<BinaryWriter> request, IProgress<double>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var stop = ct.Register(Kill);
        try
        {
            return await Task.Run(() =>
            {
                request(_requests);
                _requests.Flush();
                return ReadAnswer(progress, ct);
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            ct.ThrowIfCancellationRequested();

            // Its last words are the reason more often than not.
            Stop();
            var said = await _errors.ConfigureAwait(false);
            throw new DrawingFailedException($"The program that draws has stopped. {LastLine(said)}".TrimEnd(), Protocol.IsAboutMemory(said), e);
        }
    }

    private Picture? ReadAnswer(IProgress<double>? progress, CancellationToken ct)
    {
        while (true)
        {
            switch ((MessageKind)_answers.ReadByte())
            {
                case MessageKind.Progress:
                    var done = _answers.ReadDouble();
                    if (!ct.IsCancellationRequested)
                    {
                        progress?.Report(done);
                    }

                    break;
                case MessageKind.Loaded:
                    return null;
                case MessageKind.Drawn:
                    return _answers.ReadPicture();
                case MessageKind.Failed:
                    var isOutOfMemory = _answers.ReadBoolean();
                    throw new DrawingFailedException(_answers.ReadString(), isOutOfMemory);
                case var other:
                    throw new InvalidDataException($"It answered with {other}.");
            }
        }
    }

    /// <summary>Does not wait, because whoever cancels may be the window.</summary>
    private void Kill()
    {
        try
        {
            _process.Kill();
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            // It was never started, or has ended.
        }
    }

    /// <summary>The memory of the graphics card is free when the process is gone, not before.</summary>
    private void Stop()
    {
        Kill();
        try
        {
            _process.WaitForExit(TimeSpan.FromSeconds(10));
        }
        catch (InvalidOperationException)
        {
            // It was never started.
        }
    }

    private static string LastLine(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
}
