using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Sarunio.Core;

namespace Sarunio.Backends.Kokoro;

/// <summary>
/// Turns text into the sounds of Kokoro with the program kokoro-pronunciation. It runs as a separate process because its
/// GPL licence does not allow it inside the app, and only lines of text go back and forth. It keeps running, since
/// loading its dictionary takes a moment. Not for use in parallel.
/// </summary>
/// <param name="folder">The folder with the program.</param>
internal sealed class PronunciationProgram(string folder) : IDisposable
{
    public const string FileName = "kokoro-pronunciation.exe";

    /// <summary>A line takes milliseconds, and the first one of a language a second or two.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private Process? _process;
    private Task<string>? _errors;

    /// <summary>
    /// Starts the program when it is not running. Cannot be cancelled: the answer would then be taken for that of the
    /// next line.
    /// </summary>
    /// <param name="language">A language tag such as "en-US".</param>
    /// <param name="line">Text without line breaks.</param>
    /// <exception cref="EngineException">The program is missing, or stopped at this line. The next line starts it again.</exception>
    public async Task<string> SoundOutAsync(string language, string line)
    {
        if (_process is not { HasExited: false })
        {
            Start();
        }

        try
        {
            await _process!.StandardInput.WriteLineAsync($"{language} {line}").ConfigureAwait(false);
            await _process.StandardInput.FlushAsync().ConfigureAwait(false);
            var sounds = await _process.StandardOutput.ReadLineAsync().WaitAsync(LongestWait).ConfigureAwait(false)
                ?? throw new IOException($"{FileName} stopped: {await _errors!.ConfigureAwait(false)}");
            DetailLog.Write("Voice", "Pronunciation", $">> {language} {line}\n<< {sounds}");
            return sounds;
        }
        catch (Exception e) when (e is IOException or TimeoutException)
        {
            Dispose();
            throw new EngineException("The voice engine could not say this sentence.", e);
        }
    }

    public void Dispose()
    {
        if (_process is null)
        {
            return;
        }

        if (!_process.HasExited)
        {
            _process.Kill();
        }

        _process.Dispose();
        _process = null;
    }

    private void Start()
    {
        Dispose();
        var process = new Process
        {
            StartInfo = new ProcessStartInfo(Path.Combine(folder, FileName))
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = Utf8,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8,
            },
        };
        try
        {
            process.Start();
        }
        catch (Win32Exception e)
        {
            process.Dispose();
            throw new EngineException($"Kokoro voices need {FileName}, which could not be started from {folder}. Install the app again.", e);
        }

        try
        {
            ChildProcessJob.Add(process);
        }
        catch (Win32Exception) when (process.HasExited)
        {
            // It failed at once. Its first line says why.
        }

        _process = process;
        _errors = process.StandardError.ReadToEndAsync();
    }
}
